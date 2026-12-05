# Backend guide

The ASP.NET Core API lets an organizer define a scheduling problem, queue a solve, inspect its outcome and retrieve the current persisted draft. It uses the same C# scheduling rules as the command-line application.

## Local setup

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore --disable-build-servers -m:1
ASPNETCORE_ENVIRONMENT=Development Authentication__EnableDevelopmentHeader=true dotnet run --project src/Api -c Release --no-build -- --urls http://127.0.0.1:5080
```

Development applies the SQLite migrations and creates an ignored `src/Api/shift-scheduler.db` file. Set `ConnectionStrings__Scheduling='Data Source=/path/to/scheduling.db'` to use another file. The browser uses ASP.NET Core Identity with secure session cookies and antiforgery checks. The command enables an optional Development-only header for the curl examples below. The header is disabled by default and only accepted on loopback in Development. To support external bearer tokens, configure an HTTPS `Authentication__Authority` and an `Authentication__Audience`. The development OpenAPI document is at `/openapi/v1.json`.

## Requests

Paths below start with `/api`. Organization-scoped endpoints only return data owned by the authenticated organizer. Organization, member and period listings accept `offset` and `limit`. All period input writes and job submissions require the most recent strong `If-Match` value returned by a period read or write. A missing revision returns 428, a stale one returns 412, and a second active job for a period returns 409.

| Method | Path | Purpose |
| --- | --- | --- |
| GET, POST | `/organizations` | List or create owned organizations. |
| GET | `/organizations/{organizationId}` | Read one owned organization. |
| GET, POST | `/organizations/{organizationId}/members` | List or register members and their role eligibility. |
| GET | `/organizations/{organizationId}/members/{memberId}` | Read a member and their roles. |
| GET, POST | `/organizations/{organizationId}/periods` | List or create periods. |
| GET | `…/periods/{periodId}` | Read the shifts, respondent IDs and current period revision as an organizer. |
| POST | `…/periods/{periodId}/shifts` | Define a shift and staffing requirements. |
| GET, PUT | `…/periods/{periodId}/shifts/{shiftId}` | Read or edit a shift and staffing requirements. Published revisions keep their original details. |
| GET, PUT | `…/periods/{periodId}/members/{memberId}/availability` | Read or replace availability and preferences. The first submission enrolls the member in the period. |
| POST | `…/periods/{periodId}/jobs` | Queue work and return 202 with a status URL. |
| GET | `…/periods/{periodId}/jobs/{jobId}` | Read job state, solver status, source, proof status, diagnostics and current draft URL. |
| POST | `…/periods/{periodId}/jobs/{jobId}/cancel` | Cancel a queued or running job. |
| GET | `…/periods/{periodId}/draft` | Read the latest draft for the current input revision. |
| GET | `…/periods/{periodId}/jobs/{jobId}/draft` | Read that job's draft while its input revision is current. |
| GET | `…/periods/{periodId}/draft/workload` | Report per-member assigned minutes and shift counts, including members with zero assignments. |
| PUT | `…/periods/{periodId}/draft` | Save a validated manual revision with the current input ETag and base draft ID. |
| GET | `…/periods/{periodId}/revisions` | List generated and manual revisions with publication state. |
| GET | `…/periods/{periodId}/locks` | List locked assignments for future solves. |

A completed job can have a validated draft, a proof of infeasibility, or an unknown outcome at the deadline. Poll the status URL returned in `Location`. Follow `draftUrl` when the job supplies one. The worker publishes neither partial assignments nor results from a superseded input revision. For member invitations, self-service availability and publication through the browser, see the [web application guide](web.md).

## Complete synthetic example

With the API running, paste the following into a Bash-compatible shell with `curl` and `jq`. The shift names and volunteer names are synthetic.

```sh
api=http://127.0.0.1:5080/api
request() { curl -fsS -H 'X-Development-Organizer: sample-organizer' "$@"; }
org_id=$(request --json '{"name":"Robotics Club"}' "$api/organizations" | jq -r .id)
org="$api/organizations/$org_id"
member=$(request --json '{"name":"Casey Example","roles":["check-in"]}' "$org/members" | jq -r .id)
period=$(request --json '{"name":"Open house"}' "$org/periods" | jq -r .id)
period_url="$org/periods/$period"

revision() { request "$period_url" | jq -r '.revision | @json'; }
shift=$(request -H "If-Match: $(revision)" --json '{
  "name":"Check-in","start":"2027-02-06T09:00:00-06:00","end":"2027-02-06T10:00:00-06:00",
  "requirements":[{"role":"check-in","count":1}]
}' "$period_url/shifts" | jq -r .id)
availability=$(jq -n --arg shift "$shift" '{
  windows:[{start:"2027-02-06T08:30:00-06:00",end:"2027-02-06T11:00:00-06:00"}],
  preferences:[{shiftId:$shift,points:3}]
}')
request -X PUT -H "If-Match: $(revision)" --json "$availability" \
  "$period_url/members/$member/availability"

job=$(request -H "If-Match: $(revision)" --json '{"budgetMilliseconds":1500}' "$period_url/jobs" | jq -r .id)
request "$period_url/jobs/$job" | jq
```

Repeat the final request until the job is terminal, then retrieve the assignment and workload:

```sh
request "$period_url/jobs/$job/draft" | jq
request "$period_url/draft/workload" | jq
sqlite3 src/Api/shift-scheduler.db 'SELECT State, ResultStatus, BudgetMilliseconds FROM Jobs;'
sqlite3 src/Api/shift-scheduler.db 'SELECT MemberId, ShiftId, Role FROM Assignments;'
```


## Database verification

Run the default suite against a fresh SQLite database per test:

```sh
dotnet test --solution ShiftScheduler.slnx -c Release --no-build --no-restore
```

Each provider has migration files and a model snapshot. These commands validate snapshots and generate SQL Server DDL without requiring a database connection:

```sh
dotnet tool restore
dotnet ef migrations has-pending-model-changes --project src/Api --context SqliteSchedulingDbContext --configuration Release --no-build
dotnet ef migrations has-pending-model-changes --project src/Api --context SqlServerSchedulingDbContext --configuration Release --no-build
dotnet ef migrations script --project src/Api --context SqlServerSchedulingDbContext --configuration Release --no-build
```

To repeat the live SQL Server checks, run the [backend workflow](../.github/workflows/backend.yml) on a standard GitHub-hosted Ubuntu x64 runner. It starts a SQL Server 2025 Developer container, verifies the edition, and runs the integration suite against separate test databases it creates and drops. On a supported Linux x64 environment with a Developer instance available, set `SHIFT_SCHEDULER_SQLSERVER_TEST_CONNECTION` to that test instance using an account that can create and drop databases, then run:

```sh
SHIFT_SCHEDULER_TEST_PROVIDER=SqlServer dotnet test --project tests/Api.Tests/ShiftScheduler.Api.Tests.csproj -c Release --no-build --no-restore
```

The SQLite suite passed on macOS Arm64 and Ubuntu x64. All 16 API integration tests also passed on Ubuntu x64 against SQL Server 2025 Enterprise Developer Edition 17.0.5015.4. Both providers exercised empty-database migration, independent reads, constraints, rollback, concurrent mutations, workload reporting and restart recovery. [Successful GitHub Actions run](https://github.com/atharvj/shift-scheduler/actions/runs/47452957875) [Microsoft's container support and architecture requirements](https://learn.microsoft.com/en-us/sql/linux/containers/deploy?view=sql-server-ver17) · [EF Core migrations for multiple providers](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/providers)
