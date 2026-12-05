# Run and test Shift Scheduler

## Local development

From the repository root, run `./scripts/start` with the SDKs listed in the [README](../README.md). It installs locked dependencies, builds Angular and ASP.NET Core, applies SQLite migrations, and listens on loopback. Local data lives in `.local/scheduling.db`. Set `SHIFT_SCHEDULER_PORT` to pick a different port. The default port is 5080.

The script enables a synthetic guest demo on loopback in Development. Use a regular account for your own organization. For Angular live reload, keep the API running on port 5080 and run `npm --prefix src/web start`. Angular proxies API requests to the local server.

## Organizer and member workflow

Create a period, add shifts from the weekly calendar, and add members with the roles they can cover. Send each member their own invitation link. A link expires after three days, can be used once, and can be revoked from the roster.

Members can select shifts they can work, mark preferences, or enter custom hours. The organizer can see who has responded, generate and review a draft, and edit or lock people from the shift details. A locked shift must be unlocked before its time or staffing changes. The published view stays available while you work on a new draft. Calendar downloads contain the latest published assignments.

## Tests

Build both projects before starting the browser suite. Run these commands from the repository root:

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore
dotnet test --solution ShiftScheduler.slnx -c Release --no-build --no-restore
npm --prefix src/web ci
npm --prefix src/web run build
npm --prefix src/web test
(cd src/web && npx playwright install --only-shell chromium && npm run test:e2e)
```

Playwright starts its own API and uses a temporary SQLite database. Set `SHIFT_SCHEDULER_SCREENSHOTS` to an absolute output directory to capture the synthetic workflows. To record the organizer-to-member test, set `SHIFT_SCHEDULER_DEMO_VIDEO` to an absolute output directory and run `npm --prefix src/web run test:e2e -- --grep 'organizer plans and publishes'`. The [backend guide](backend.md) has the SQL Server commands and API examples.

## Self-hosting

Serve the Angular bundle and API from the same HTTPS origin. Set the API web root to the built `browser` folder, persist ASP.NET Core Data Protection keys, and apply the EF Core migration for your provider before starting the app. Use one scheduling worker per database. Browser sessions use ASP.NET Core Identity and antiforgery validation. Guest demo accounts and the development authentication header are unavailable in Production.

Scheduling jobs use bounded polling. Calendar views use the browser's time zone. Calendar exports are point-in-time files.
