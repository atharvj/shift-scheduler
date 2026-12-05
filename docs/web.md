# Web application

## Run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) selected by [global.json](../global.json) and Node.js 24.15 or newer in the 24.x line. From the repository root:

```sh
npm --prefix src/web ci
npm --prefix src/web run build
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Api -c Release --no-build -- \
  --urls http://127.0.0.1:5080 --webroot "$PWD/src/web/dist/shift-scheduler-web/browser"
```

Open `http://127.0.0.1:5080` and create an account. Use **Open demo** to try the labeled synthetic food-pantry workspace, or create a workspace for your own team. The local backend uses SQLite and applies migrations in Development. For live reload, run the API on port 5080 and `npm --prefix src/web start`. Angular proxies API requests on the same origin.

## Organize and publish

Create a period, define shifts and staffing roles, then register your members with their qualifications. Manage invitations from the roster. Invitation links expire after three days, can be used once, and are revocable. Share a link privately with its intended member. Members sign in to submit their availability and preferences and to see their own published assignments.

Generate a draft from the weekly calendar or its accessible list view. The job panel reports actual solver results and staffing explanations. It also reports whether a feasible schedule used the greedy fallback. Review coverage, preference points, and workload. Use **Edit assignments** to replace people or lock assignments for future runs. Editing saves a new draft, and **Revision history** lets you review earlier drafts and publications. The API independently revalidates each draft before publication and rejects outdated revisions. Members continue seeing the last published schedule until a new draft is published. Organizers can download an organization calendar, and members can download their own assignments as an iCalendar file.

## Tests

```sh
dotnet test --solution ShiftScheduler.slnx -c Release --no-build --no-restore
npm --prefix src/web test
cd src/web
npx playwright install --only-shell chromium
npm run test:e2e
```

Build the API in Release and rebuild the Angular bundle before running Playwright. The browser suite starts the API on loopback with a fresh SQLite database. To save demo screenshots, set `SHIFT_SCHEDULER_SCREENSHOTS` to an output folder when running the suite. The [backend guide](backend.md) documents SQL Server testing and migrations.

## Production configuration

Serve the Angular bundle and API from the same HTTPS origin. Point the API web root at the built `browser` folder. Configure persisted ASP.NET Core Data Protection keys and apply the EF Core migration for your database provider before starting the app. Browser sessions use ASP.NET Core Identity with secure cookies and antiforgery validation. The optional development header is disabled by default and is unavailable in Production. Keep a single scheduling worker per database.

Scheduling status uses bounded polling. Calendar views follow the browser time zone. Calendar downloads are point-in-time files.
