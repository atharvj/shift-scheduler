# Shift Scheduler

Turn member availability into staffed shifts for student organizations, volunteer groups and small teams. Shift Scheduler's scheduling engine checks role coverage and double-booking, balances assigned time, and explains common staffing conflicts.

The current version includes a C# scheduling CLI and an ASP.NET Core API. An organizer can register volunteers, collect availability, submit a scheduling job, and retrieve a validated draft saved in a relational database. The examples use synthetic data. The browser interface is planned.

## Run a CLI example

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for your platform. The repository selects SDK 10.0.404 or a newer patch in the same feature band. Native CP-SAT execution was verified on macOS Arm64.

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore --disable-build-servers -m:1
dotnet test --solution ShiftScheduler.slnx -c Release --no-build --no-restore

dotnet run --project src/Cli -c Release --no-build -- solve examples/event.json
dotnet run --project src/Cli -c Release --no-build -- solve examples/short-staffed.json
dotnet run --project src/Cli -c Release --no-build -- solve examples/overlap.json
dotnet run --project src/Cli -c Release --no-build -- greedy examples/greedy-trap.json
dotnet run --project src/Cli -c Release --no-build -- solve examples/greedy-trap.json
dotnet run --project src/Cli -c Release --no-build -- validate examples/event.json examples/invalid-assignments.json
```

The event returns an independently checked schedule. The two shortage examples produce a proof of infeasibility with advice about adding availability, revising staffing, or staggering work. The greedy trap illustrates incomplete coverage even though CP-SAT can fill every position. The validation example reports a double-booking and an ineligible assignment.

## Run the organizer API locally

From the repository root, restore and build using the commands above. Start the API on loopback in Development mode:

```sh
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Api -c Release --no-build -- --urls http://127.0.0.1:5080
```

The server applies the SQLite migrations on startup in Development. [The backend guide](docs/backend.md) includes a complete request sequence, the endpoint reference, and reproduction steps for the SQLite and SQL Server test suites. The OpenAPI document is available at `http://127.0.0.1:5080/openapi/v1.json`.

SQLite integration was validated on macOS Arm64. The SQL Server migration snapshot and SQL generation checks run locally, and the [prepared workflow](.github/workflows/backend.yml) targets SQL Server Developer on Linux x64. See the backend guide for SQL Server execution status.

## CLI input and results

Start with [examples/event.json](examples/event.json). Use unique, case-sensitive member and shift IDs. Each shift has a full start and end timestamp and at least one role requirement with a positive headcount. A member supplies roles, availability windows, and optional preference points by shift from 0 to 3. Zero is the default.

Use whole-minute ISO 8601 timestamps with `Z` or explicit offsets such as `-06:00`. Shifts and availability are half-open time intervals. A shift may touch the next shift and contiguous availability counts as one continuous span. Overnight work and daylight-saving transitions are evaluated using elapsed time between the supplied instants. Converting recurring local times or resolving ambiguous wall-clock times belongs to a future interface.

| Status | Meaning |
| --- | --- |
| `optimal` | CP-SAT proved optimality and the assignment validator passed. |
| `feasible` | The validator passed. CP-SAT did not prove optimality, or greedy filled every position. |
| `infeasible` | CP-SAT proved that no schedule satisfies the hard constraints. |
| `unknown` | The solver stopped without a schedule or a proof of infeasibility. |
| `incomplete` | Greedy returned a partial schedule with open positions. |
| `invalidInput` | The input or solver limit is invalid. |
| `solverError` | The solver model or the independent output check failed. |

Successful complete schedules and valid assignment files return exit code 0. Infeasible, unknown, incomplete, and rejected assignment results return 1. Invalid input returns 2 and solver errors return 3. The default CP-SAT search limit is five seconds. Set another positive limit up to 300 seconds with `--seconds`. Building the model and checking its output take additional time.

See the [architecture and platform decisions](docs/architecture.md) for the model, objective and diagnostic limits. The [benchmark report](benchmarks/README.md) includes reproduction commands and raw results for the original algorithms, hybrid solver and local API timings.

## License

[Apache License 2.0](LICENSE).
