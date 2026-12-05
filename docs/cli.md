# Scheduling CLI

Run the CLI from the repository root with the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) selected by [global.json](../global.json).

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet run --project src/Cli -c Release --no-restore -- solve examples/event.json
dotnet run --project src/Cli -c Release --no-build -- solve examples/short-staffed.json
dotnet run --project src/Cli -c Release --no-build -- solve examples/overlap.json
dotnet run --project src/Cli -c Release --no-build -- greedy examples/greedy-trap.json
dotnet run --project src/Cli -c Release --no-build -- solve examples/greedy-trap.json
dotnet run --project src/Cli -c Release --no-build -- validate examples/event.json examples/invalid-assignments.json
```

The event returns a validated schedule. The shortage examples explain why the available volunteers cannot meet staffing demand. The greedy trap demonstrates an open position that CP-SAT can fill, and the validation example reports a double-booking and an ineligible assignment.

## Input and results

Start with [examples/event.json](../examples/event.json). Use unique, case-sensitive member and shift IDs. Each shift has a full start and end timestamp and at least one role requirement with a positive headcount. A member supplies roles, availability windows, and optional preference points by shift from 0 to 3. Zero is the default.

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
