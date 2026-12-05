# Shift Scheduler

Turn member availability into staffed shifts for student organizations, volunteer groups, and small teams. Generate a fair draft, see where you're short on qualified people, and publish a schedule members can view and export.

![Weekly organizer calendar for the synthetic Maple Street Pantry demo, with coverage and workload summaries](docs/images/desktop.png)

[Mobile schedule view](docs/images/mobile.png)

## Run locally

Install [.NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) at the version in [global.json](global.json) and Node.js 24.15 or newer in the 24.x line.

```sh
npm --prefix src/web ci
npm --prefix src/web run build
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Api -c Release --no-build -- \
  --urls http://127.0.0.1:5080 --webroot "$PWD/src/web/dist/shift-scheduler-web/browser"
```

Open [localhost:5080](http://127.0.0.1:5080), create an account, and select **Open demo** to try the full workflow with synthetic data.

## Architecture and results

Angular serves the organizer and member workflows. The ASP.NET Core API uses Identity for authentication, EF Core with SQLite or SQL Server for persistence, and a background worker for scheduling. A C# validator checks manual and generated assignments and rechecks the draft before publication.

In the v1.0.0 synthetic benchmark on Apple M2 Pro, hybrid scheduling returned complete, validated schedules in **24 of 24** trials with feasible inputs. Greedy and both standalone CP-SAT modes each completed **21 of 24**. Greedy ran faster on every dataset. [Raw results and reproduction](benchmarks/README.md#v100-release-benchmark)

- [Web setup and production configuration](docs/web.md)
- [Architecture and scheduling model](docs/architecture.md)
- [API, database migrations, and SQL Server tests](docs/backend.md)
- [CLI examples and input format](docs/cli.md)

[Apache License 2.0](LICENSE)
