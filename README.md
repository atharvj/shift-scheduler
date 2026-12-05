# Shift Scheduler

Turn member availability into staffed shifts for student organizations, volunteer groups, and small teams. Shift Scheduler balances workloads, prevents double-booking, and explains staffing shortfalls.

The project currently offers a scheduling CLI and an organizer API. The browser interface is planned.

## Quick start

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) selected by [global.json](global.json), then run the synthetic event example.

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet run --project src/Cli -c Release --no-restore -- solve examples/event.json
```

## Documentation

- [CLI examples and input format](docs/cli.md)
- [Run and test the organizer API](docs/backend.md)
- [Architecture and scheduling model](docs/architecture.md)
- [Benchmarks and reproduction commands](benchmarks/README.md)

[Apache License 2.0](LICENSE)
