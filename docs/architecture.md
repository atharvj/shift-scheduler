# Scheduling engine architecture

Shift Scheduler is intended for student organizations and volunteer teams coordinating recurring events. The first use case is an event lead who needs to turn member availability into a staffed draft for one event or week. A role shortage should identify the shift, the required headcount and the number of eligible people before the organizer revises staffing or asks for more availability.

## Application boundaries

- The core owns scheduling records, JSON input, and independent assignment validation.
- The optimizer implements CP-SAT and the greedy baseline. The CLI and the API use the same solver and validator.
- The ASP.NET Core API owns authentication, organization-scoped access, persistence, background jobs, and publication.
- Angular uses the same-origin API to organize shifts, collect availability, review drafts, and display published schedules.

SQLite supports local development on Apple Silicon. CI also runs the API integration suite on SQL Server 2025 Developer on Linux x64. Both providers use EF Core with separate migrations. The optimizer runs in the API process using the native OR-Tools runtime. See the [backend guide](backend.md) and [reproducible benchmarks](../benchmarks/README.md).

## Model and independent validation

An assignment variable exists only for a member with the required role whose availability covers the entire shift. The sum of those variables for each shift and role equals its requested headcount. Each assignment activates a fixed optional interval. A no-overlap constraint per member prevents overlapping shifts and prevents one person from counting toward two roles in the same shift. Time coordinates are elapsed minutes from the first shift start.

A member's workload is the sum of durations of assigned shifts. With D required positions and P summed preference points, the solver minimizes the following expression.

```text
(3 × D + 1) × (max(L) − min(L)) − P
```

Preference totals range from 0 to 3D. Reducing the workload range by one minute therefore takes priority over every possible preference gain. Preference points select among schedules with the same spread. The objective includes the full roster, including members assigned zero minutes. If one member has no eligible work, the minimum stays zero and the objective minimizes the peak load. The range ignores distributions among members with intermediate workloads, and it treats a minute equally regardless of availability, role, or desirability. Individual targets and configurable policy belong in a later iteration.

The independent validator reads the original problem and the selected assignments. It resolves IDs, checks qualification and continuous availability, counts roles, and scans actual interval overlaps without calling OR-Tools or reusing its candidate lists. The optimization boundary suppresses any candidate schedule that fails validation. The same checker can validate JSON assignments independently of either algorithm.

The greedy baseline processes requirements with fewer candidates first, then uses time and stable IDs to break ties. It selects available candidates by current workload, preference points and member ID. It never revisits a choice, so it can leave open positions even when a complete solution exists. Both algorithms use the same input schema and availability rules.

Candidate generation checks member availability per shift and qualification per demand. The optimization model then grows with the number of eligible member, shift and role choices. The worst-case search is combinatorial. The independent overlap check sorts each member's assigned intervals and scans them in start-time order.

## Infeasibility

The solver must return an infeasibility proof before the optimizer labels a problem infeasible. A post-solve pass reports role shortages and checks whether concurrently active demand exceeds the union of eligible members. Both are sufficient explanations for infeasibility when detected. The second check can miss shortages affecting a subset of roles, and conflicts spanning successive intervals can evade both checks. Those cases receive a general explanation and concrete questions for the organizer to investigate.

A future diagnostic can use reified coverage constraints and solver assumptions to obtain a sufficient conflicting subset, followed by optional deletion checks within a separate time budget. A sufficient subset can include redundant requirements. Identifying a smallest conflicting subset would require a stronger algorithm and a guarantee about its termination.

## Backend and database

The API, EF Core mappings and hosted worker run in one process. ASP.NET Core authenticates a request, checks the organizer policy, binds a DTO, and calls the endpoint with a scoped EF Core context. Each organization has an owner and can grant scoped access to roster members through a time-limited invitation. Tenant queries filter by the authenticated owner and organization ID. Composite foreign keys make it impossible to link another organization's member, period or shift accidentally at the database layer. Period enrollment starts with the organizer's first availability submission for a registered member.

The scheduler receives a snapshot built from normalized period, staffing, roster, window and preference rows. The period input revision is an application-managed GUID. An input write must supply the period ETag, then update the matching revision in a transaction alongside the changed rows. An enqueue reads and serializes a snapshot, then takes a matching revision lock before inserting the job. If an edit happened while assembling the snapshot, the request can fetch the latest data and retry.

A hosted background service uses separate dependency-injection scopes to claim jobs, read snapshots and persist results. It runs one job at a time. A filtered unique index admits one active job per period. A version check arbitrates terminal-state updates with cancellation. On restart, queued rows remain eligible for execution and previously running jobs become failed with an interruption diagnostic. This recovery policy assumes one active API process per database.

The final write independently checks any returned assignments against the stored input. A compare-and-update statement locks the matching period revision until the transaction commits. The job state, draft header and assignments commit together. Current draft queries also match the current input revision, so an edit removes the prior draft from the current API view while preserving its historical rows.

The hybrid algorithm uses a validated complete greedy schedule as the incumbent and a CP-SAT hint. The remaining execution budget covers native model preparation and search. The selected feasible schedule is the better validated candidate by workload range and preference score. An equal CP-SAT candidate with a proof of optimality takes priority. Solver status, selected source and proven optimality are reported separately. The budget is cooperative and can be exceeded by a bounded amount of cleanup or output validation.

The two EF Core providers use separate migration snapshots. Both store shift boundaries as UTC epoch minutes and use application-managed concurrency tokens. SQLite serializes writers and requires foreign key enforcement on each connection. The API uses async EF Core calls across providers, although Microsoft.Data.Sqlite executes database I/O synchronously. SQL Server uses its own row-locking and relational engine, including SQL Server-specific migration DDL. The read-only workload query uses parameterized T-SQL through EF Core and works on SQLite as well. The API already owns the connection and mapping, and one report does not justify a separate Dapper dependency. The [backend guide](backend.md) describes reproduction and the status of live provider validation. [Microsoft.Data.Sqlite async limitations](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async)

Organizers save manual changes as new drafts. The save takes the period lock, checks that both the input revision and base draft still match, and validates staffing, qualifications, availability, overlaps, and pinned assignments before committing. Locked assignments become hard constraints for the next solve. Each published revision points at a draft with its original shift times, roles, and name. Editing or regenerating leaves that schedule intact. Retired staffing roles remain in storage so existing assignments keep their foreign keys. Access-scoped iCalendar endpoints export the latest publications as point-in-time files.

The Angular app uses the same-origin API with Identity cookies and antiforgery tokens. Member grants link an account to one roster record per organization. Invitation secrets are stored only as hashes. Publication rechecks the input revision and assignment validity while holding the period lock, and member queries return only assignments belonging to the linked roster record.
