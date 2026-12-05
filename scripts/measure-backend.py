#!/usr/bin/env python3
"""Measure local HTTP submission, queueing and SQLite workload reads."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import platform
import socket
import sqlite3
import subprocess
import tempfile
import threading
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen


API_DLL = "src/Api/bin/Release/net10.0/ShiftScheduler.Api.dll"
MEMBERS = 10
SHIFTS = 20
SEQUENTIAL_TRIALS = 3
CONCURRENT_JOBS = 4
QUERY_TRIALS = 30
BUDGET_MS = 500
WORKLOAD_QUERY = """
SELECT r.MemberId, m.Name, CAST(COUNT(a.ShiftId) AS bigint) AS AssignmentCount,
    COALESCE(SUM(s.EndMinute - s.StartMinute), CAST(0 AS bigint)) AS AssignedMinutes
FROM PeriodMembers r
JOIN Members m ON m.OrganizationId = r.OrganizationId AND m.Id = r.MemberId
LEFT JOIN Assignments a ON a.OrganizationId = r.OrganizationId AND a.PeriodId = r.PeriodId
    AND a.MemberId = r.MemberId AND a.JobId = ?
LEFT JOIN Shifts s ON s.OrganizationId = a.OrganizationId AND s.PeriodId = a.PeriodId AND s.Id = a.ShiftId
WHERE r.OrganizationId = ? AND r.PeriodId = ?
GROUP BY r.MemberId, m.Name
ORDER BY m.Name, r.MemberId
"""


def elapsed_ms(start):
    return (time.perf_counter() - start) * 1000


def request(base, path, method="GET", body=None, etag=None):
    data = json.dumps(body).encode() if body is not None else None
    headers = {"X-Development-Organizer": "measurement"}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if etag is not None:
        headers["If-Match"] = etag
    with urlopen(Request(f"{base}{path}", data=data, headers=headers, method=method), timeout=10) as response:
        content = response.read()
        return json.loads(content) if content else None, response.headers


def create_period(base, org, members, name):
    period, headers = request(base, f"{org}/periods", "POST", {"name": name})
    path = f"{org}/periods/{period['id']}"
    revision = headers["ETag"]
    shifts = []
    start = datetime(2027, 2, 6, 15, tzinfo=timezone.utc)
    for index in range(SHIFTS):
        begins = start + timedelta(minutes=45 * index)
        shift, headers = request(base, f"{path}/shifts", "POST", {
            "name": f"Shift {index + 1}", "start": begins.isoformat(), "end": (begins + timedelta(hours=1)).isoformat(),
            "requirements": [{"role": "check-in", "count": 2}],
        }, revision)
        shifts.append(shift["id"])
        revision = headers["ETag"]

    for index, member in enumerate(members):
        _, headers = request(base, f"{path}/members/{member}/availability", "PUT", {
            "windows": [{"start": start.isoformat(), "end": (start + timedelta(days=1)).isoformat()}],
            "preferences": [{"shiftId": shift, "points": (index + position) % 4}
                            for position, shift in enumerate(shifts)],
        }, revision)
        revision = headers["ETag"]
    return path, revision


def measure_job(base, spec, group, trial, barrier=None):
    path, revision = spec
    if barrier:
        barrier.wait(timeout=10)
    start = time.perf_counter()
    _, headers = request(base, f"{path}/jobs", "POST", {"budgetMilliseconds": BUDGET_MS}, revision)
    submit_ms = elapsed_ms(start)
    deadline = start + 30
    while time.perf_counter() < deadline:
        job, _ = request(base, headers["Location"])
        if job["state"] in ("completed", "failed", "cancelled"):
            break
        time.sleep(0.02)
    else:
        raise RuntimeError(f"Job timed out: {headers['Location']}")
    observed_ms = elapsed_ms(start)
    if not job["draftUrl"]:
        raise RuntimeError(f"Expected a complete synthetic schedule: {job}")
    draft, _ = request(base, job["draftUrl"])
    return {
        "group": group, "trial": trial, "submissionMs": submit_ms, "observedCompletionMs": observed_ms,
        "queuedAt": job["queuedAt"], "startedAt": job["startedAt"], "finishedAt": job["finishedAt"],
        "resultStatus": job["resultStatus"], "solverStatus": job["solverStatus"], "source": job["source"],
        "filledPositions": len(draft["assignments"]), "jobId": job["id"],
    }


def measure_report(base, db_path, spec, job):
    path = f"{spec[0]}/draft/workload"
    warmed, _ = request(base, path)
    http = []
    for _ in range(QUERY_TRIALS):
        start = time.perf_counter()
        report, _ = request(base, path)
        http.append(elapsed_ms(start))
        if report != warmed:
            raise RuntimeError("Workload response changed during measurement.")

    with sqlite3.connect(db_path) as database:
        ids = database.execute(
            "SELECT JobId, OrganizationId, PeriodId FROM Drafts WHERE lower(JobId) = ?", (job["jobId"],)
        ).fetchone()
        plan = database.execute("EXPLAIN QUERY PLAN " + WORKLOAD_QUERY, ids).fetchall()
        direct = []
        for _ in range(QUERY_TRIALS):
            start = time.perf_counter()
            rows = database.execute(WORKLOAD_QUERY, ids).fetchall()
            direct.append(elapsed_ms(start))
            if len(rows) != MEMBERS or sum(row[2] for row in rows) != SHIFTS * 2:
                raise RuntimeError("Direct database report did not contain the expected coverage.")
    return {"httpMilliseconds": http, "sqliteMilliseconds": direct, "queryPlan": plan}


def measure(base, db_path):
    org, _ = request(base, "/api/organizations", "POST", {"name": "Synthetic workload"})
    org_path = f"/api/organizations/{org['id']}"
    members = []
    for index in range(MEMBERS):
        member, _ = request(base, f"{org_path}/members", "POST", {
            "name": f"Volunteer {index + 1:02}", "roles": ["check-in"],
        })
        members.append(member["id"])

    warmup = create_period(base, org_path, members, "Warmup")
    measure_job(base, warmup, "warmup", 0)
    sequential = [create_period(base, org_path, members, f"Sequential {index + 1}")
                  for index in range(SEQUENTIAL_TRIALS)]
    concurrent = [create_period(base, org_path, members, f"Concurrent {index + 1}")
                  for index in range(CONCURRENT_JOBS)]
    runs = [measure_job(base, spec, "sequential", index + 1) for index, spec in enumerate(sequential)]
    barrier = threading.Barrier(CONCURRENT_JOBS)
    with ThreadPoolExecutor(max_workers=CONCURRENT_JOBS) as pool:
        requests = [pool.submit(measure_job, base, spec, "concurrent", index + 1, barrier)
                    for index, spec in enumerate(concurrent)]
        runs.extend(task.result() for task in requests)

    ordered = sorted(runs, key=lambda row: row["startedAt"])
    return {
        "platform": {"system": platform.system(), "cpu": platform.machine(), "release": platform.mac_ver()[0] or platform.release(),
                     "python": platform.python_version(), "pythonSqlite": sqlite3.sqlite_version},
        "settings": {"membersPerPeriod": MEMBERS, "shiftsPerPeriod": SHIFTS, "positionsPerShift": 2, "budgetMs": BUDGET_MS,
                     "sequentialTrials": SEQUENTIAL_TRIALS, "concurrentRequests": CONCURRENT_JOBS, "workloadQueryTrials": QUERY_TRIALS},
        "jobs": runs,
        "jobsDidNotOverlap": all(a["finishedAt"] <= b["startedAt"] for a, b in zip(ordered, ordered[1:])),
        "workloadReport": measure_report(base, db_path, sequential[-1], runs[SEQUENTIAL_TRIALS - 1]),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet", help="Path to the .NET host.")
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    base = f"http://127.0.0.1:{port}"

    with tempfile.TemporaryDirectory(prefix="shift-scheduler-measure-") as directory:
        db_path = Path(directory) / "scheduling.db"
        log_path = Path(directory) / "api.log"
        settings = os.environ | {
            "ASPNETCORE_ENVIRONMENT": "Development", "DOTNET_ENVIRONMENT": "Development",
            "Database__Provider": "Sqlite", "Database__AutoMigrate": "true",
            "Authentication__EnableDevelopmentHeader": "true", "Jobs__Enabled": "true",
            "ConnectionStrings__Scheduling": f"Data Source={db_path}",
        }
        with log_path.open("w+") as log:
            server = subprocess.Popen([args.dotnet, str(root / API_DLL), "--urls", base],
                                      cwd=root / "src/Api", env=settings, stdout=log, stderr=subprocess.STDOUT)
            try:
                for _ in range(200):
                    if server.poll() is not None:
                        raise RuntimeError(log_path.read_text())
                    try:
                        request(base, "/openapi/v1.json")
                        break
                    except HTTPError:
                        raise
                    except URLError:
                        time.sleep(0.05)
                else:
                    raise RuntimeError("The local API never became ready.")

                print(json.dumps(measure(base, db_path), indent=2))
            except HTTPError as error:
                raise RuntimeError(f"{error.code} {error.url}: {error.read().decode()}") from error
            finally:
                if server.poll() is None:
                    server.terminate()
                    try:
                        server.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        server.kill()
                        server.wait()


if __name__ == "__main__":
    main()
