# Shift Scheduler

Collect volunteer availability, fill shifts fairly, and publish a weekly schedule your team can use. Shift Scheduler shows which roles are short of qualified people and gives members a calendar they can download.

![The organizer's weekly calendar with filled shifts, publication status, and each volunteer's workload](docs/images/desktop.png)

[Watch the demo](https://github.com/atharvj/shift-scheduler/releases/download/v1.1.0/shift-scheduler-demo.mp4) · [Member availability](docs/images/member-availability.png) · [Published shifts on mobile](docs/images/mobile.png)

## Run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) pinned in [global.json](global.json) and Node.js 24.15 or newer in the 24.x line. Then run:

```sh
./scripts/start
```

Open [localhost:5080](http://127.0.0.1:5080) and select **Open demo** to schedule a sample food pantry without creating an account. To schedule your own team, create an account and start a workspace.

## Capacity planning

From an organizer workspace, choose **Capacity planning** to compare coverage, pay, overtime and absence recovery under different staffing assumptions. Run seeded synthetic scenarios in the app, export the trial data, or reprice the example study in Excel.

[Capacity planning screenshot](docs/images/capacity.png) · [Excel workbook](benchmarks/capacity/capacity-planning.xlsx) · [Methods and measured results](docs/capacity.md)

[Setup and tests](docs/web.md) · [Architecture and benchmarks](docs/architecture.md) · [CLI](docs/cli.md) · [Apache 2.0 license](LICENSE)
