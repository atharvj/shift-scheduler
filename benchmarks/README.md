# Scheduling benchmark

The same problems were passed to the greedy baseline and CP-SAT. Six synthetic datasets use two independent seeds at each size. Their generator plants a feasible assignment, then adds randomized qualifications, availability and preferences. The four hand-written examples include two infeasible problems and a feasible greedy trap.

Each dataset ran three times per algorithm, for 60 recorded runs. The first example warmed up both code paths before measurement. Algorithm order alternated across trials. CP-SAT used one worker, seed 1 and a 1.5-second native search limit. Elapsed times include building the model, searching and independently validating any returned schedule. They exclude startup, data generation and JSON output.

## Results

Apple M2 Pro, 10 CPU cores, 16 GB RAM, macOS 27.2.1 Arm64. .NET SDK 10.0.404, .NET runtime 10.0.15 and OR-Tools 9.15.6755. These measurements came from the Dec. 4, 2026 local run.

| Members × shifts | Seed | Greedy coverage | CP-SAT coverage and status | Median ms, greedy / CP-SAT | Median workload range in minutes, greedy / CP-SAT | Median preference points, greedy / CP-SAT |
| --- | ---: | ---: | --- | ---: | ---: | ---: |
| 10 × 20 | 1729 | 40/40 | 40/40, optimal | 0.258 / 95.065 | 240 / 180 | 70 / 70 |
| 10 × 20 | 52487 | 40/40 | 40/40, optimal | 0.278 / 124.817 | 180 / 105 | 69 / 73 |
| 30 × 60 | 1729 | 120/120 | 120/120, feasible | 0.873 / 1,504.987 | 135 / 120 | 188 / 299 |
| 30 × 60 | 52487 | 120/120 | 120/120, feasible | 0.571 / 1,504.564 | 105 / 120 | 171 / 262 |
| 100 × 200 | 1729 | 400/400 | 400/400, feasible | 10.810 / 1,542.605 | 120 / 210 | 840 / 1,190 |
| 100 × 200 | 52487 | 400/400 | 0/400 returned, unknown | 4.602 / 1,533.045 | 75 / — | 846 / — |

All complete schedules passed independent validation. CP-SAT proved optimality on both 10 × 20 datasets. At the time limit, greedy produced a smaller workload range and consequently a better weighted objective on seeds 30 × 60 / 52487 and 100 × 200 / 1729. CP-SAT found no schedule on 100 × 200 / 52487, although the generator and greedy both supplied complete assignments. Greedy ran faster on every dataset in this run.

| Example | Greedy | CP-SAT |
| --- | --- | --- |
| Event | Covered 3/3, with 9 preference points and a zero-minute workload range | Same objective of −9, proven optimal |
| Greedy trap | Covered 2/3 with one coverage violation | Covered 3/3, proven optimal |
| Qualified staff shortage | Covered 1/2 with one coverage violation | Proven infeasible, identified the unfilled role and the qualified headcount |
| Simultaneous staffing shortage | Covered 1/2 with one coverage violation | Proven infeasible, identified competing shifts and their shared eligible member |

[Raw results](milestone-1-results.json) include each schedule status, required and filled positions, validation issue count where a candidate was checked, preference points, workload range and elapsed time. Feasible CP-SAT runs also include the solver objective and lower bound. The same weighted objective is calculated from validated assignments for comparison with greedy. Partial schedules have no comparable objective. Preference points range from 0 to three times the number of required positions and summarize preferences in the supplied data. They do not measure participant satisfaction.

This initial benchmark uses a single machine, synthetic inputs and a fixed short wall-clock limit. Timing and the incumbent returned at that limit can change with system load. The results support investigating a validated greedy incumbent as a CP-SAT starting point, especially for larger inputs.

## Reproduce

From the repository root:

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore --disable-build-servers -m:1
dotnet run --project benchmarks -c Release --no-build -- benchmarks/settings.json > benchmark-results.json
```

The [configuration](settings.json) pins trial counts, problem sizes, fixture paths, seeds and the time limit. [SyntheticProblems.cs](SyntheticProblems.cs) defines the generator. A run writes JSON to standard output so new measurements can be saved without overwriting the reference results.

## Milestone 2 hybrid and backend results

A second run reused the same datasets, seeds, and three trials per algorithm. Four modes produced 120 observations. The original CP-SAT mode retained its 1.5-second native search limit. The overall-budget CP-SAT and hybrid modes both deducted model preparation from the same 1.5-second budget. Hybrid also deducted the greedy pass. Timings include cleanup and result validation, so the recorded wall time can slightly exceed the search budget. Algorithm order rotated across trials.

Across the 24 runs of feasible inputs per mode, hybrid returned 24 complete validated schedules. Greedy and each standalone CP-SAT mode returned 21 each. Greedy missed one position in all three greedy-trap trials. Both standalone CP-SAT modes returned unknown in all three trials of seed 52487 at 100 × 200. Hybrid retained a validated 400/400 greedy solution on that dataset. All three CP-SAT modes proved infeasibility on both impossible fixtures.

The objective is minimized. The table shows medians, with an em dash where no complete candidate was returned. Hybrid improved the objective over the equally budgeted CP-SAT mode on 30 × 60 seed 1729. It kept the greedy objective on 30 × 60 seed 52487 even though the hinted search found a feasible result. On both 100 × 200 seeds the hinted search itself returned unknown in every trial. Unhinted CP-SAT found a feasible result on seed 1729, and hybrid kept the better greedy schedule. Greedy produced the same outcome as hybrid on three of the six seeded datasets and ran faster throughout. On the two small datasets hybrid and both CP-SAT baselines proved the same optima.

### Synthetic scheduling objective

| Members × shifts | Seed | Greedy | CP-SAT | CP-SAT, overall budget | Hybrid | Hybrid selected source |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 10 × 20 | 1729 | 28,970 | 21,710 | 21,710 | 21,710 | CP-SAT 3/3 |
| 10 × 20 | 52487 | 21,711 | 12,632 | 12,632 | 12,632 | CP-SAT 3/3 |
| 30 × 60 | 1729 | 48,547 | 43,021 | 15,950 | 5,113 | CP-SAT 3/3 |
| 30 × 60 | 52487 | 37,734 | 43,058 | 43,058 | 37,734 | Greedy 3/3 |
| 100 × 200 | 1729 | 143,280 | 251,020 | 251,020 | 143,280 | Greedy 3/3 |
| 100 × 200 | 52487 | 89,229 | — | — | 89,229 | Greedy 3/3 |

### Median scheduling latency in milliseconds

| Members × shifts | Seed | Greedy | CP-SAT | CP-SAT, overall budget | Hybrid |
| --- | ---: | ---: | ---: | ---: | ---: |
| 10 × 20 | 1729 | 0.801 | 94.922 | 94.788 | 70.092 |
| 10 × 20 | 52487 | 0.110 | 124.188 | 123.207 | 106.570 |
| 30 × 60 | 1729 | 0.379 | 1,502.325 | 1,501.784 | 1,501.611 |
| 30 × 60 | 52487 | 0.356 | 1,501.720 | 1,503.095 | 1,507.666 |
| 100 × 200 | 1729 | 4.157 | 1,525.725 | 1,511.578 | 1,508.783 |
| 100 × 200 | 52487 | 4.242 | 1,527.387 | 1,509.147 | 1,509.147 |

### SQLite API measurements

| Submission pattern | Jobs | Median HTTP submission, ms | Median observed completion, ms | Median queue wait, ms | Median worker time, ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| sequential | 3 | 6.83 | 165.25 | 132.00 | 16.00 |
| concurrent | 4 | 390.84 | 818.59 | 625.00 | 20.50 |

The workload report took a median of **0.989 ms over HTTP**. A direct SQLite query took a median of **0.028 ms**. Both paths ran 30 times. The direct query plan used indexes for the period roster, members, draft assignments and shifts, and a temporary B-tree for report sorting.

The API measurements used loopback Kestrel and SQLite on the same Apple M2 Pro, with 10 registrants and 20 shifts per period, two positions per shift, and a 500 ms scheduling budget. A warmup preceded three sequential submissions and one four-request burst across different periods. All seven jobs filled 40/40 positions and the persisted worker time intervals did not overlap. Completion was observed by polling at 20 ms intervals. The burst increased both submission and queueing time. These measurements describe this one local workload. These timings cover SQLite. SQL Server workload reporting was verified in CI, and its performance remains unmeasured.

### Reproduce Milestone 2

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore --disable-build-servers -m:1
dotnet run --project benchmarks -c Release --no-build -- benchmarks/settings.json --hybrid > /tmp/shift-scheduler-hybrid.json
python3 scripts/measure-backend.py > /tmp/shift-scheduler-backend.json
```

The [scheduler results](milestone-2-scheduling-results.json) preserve coverage, constraint issues, fairness, preferences, both solver and selection statuses, objective bounds and runtime. The [backend results](milestone-2-backend-results.json) preserve timing and state for each synthetic job, 60 workload-query timings, and the SQLite query plan.

## v1.0.0 release benchmark

The release run repeated the 120 observations above on an Apple M2 Pro (10 CPU cores, 16 GB RAM, macOS 27.2.1 Arm64) with .NET SDK 10.0.404, runtime 10.0.15, and OR-Tools 9.15.6755. The configuration used two fixed seeds at each synthetic size, three trials per mode, and a 1.5-second search budget.

| Mode | Valid schedules on feasible inputs | Proven optimal | Proven infeasible on impossible inputs |
| --- | ---: | ---: | ---: |
| Greedy | 21/24 | 0 | 0/6 |
| CP-SAT | 21/24 | 12 | 6/6 |
| CP-SAT, overall budget | 21/24 | 12 | 6/6 |
| Hybrid | 24/24 | 12 | 6/6 |

All complete schedules passed independent validation. Greedy was faster on every dataset and matched hybrid's objective on both 100-member datasets and one 30-member dataset. On the two 100-member, 200-shift datasets combined, median times were 4.354 ms for greedy and 1,508.941 ms for hybrid. Hybrid kept a complete greedy schedule for all six trials at that size. On the greedy-trap fixture, hybrid filled all three positions in every trial and greedy filled two.

The [release JSON](v1.0.0-scheduling-results.json) includes per-run execution time, coverage, validation, workload range, preference points and solver outcomes. Repeat the [Milestone 2 scheduling command](#reproduce-milestone-2) with `--hybrid` for a comparable run.
