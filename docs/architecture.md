# Scheduling engine architecture

Shift Scheduler is intended for student organizations and volunteer teams coordinating recurring events. The first use case is an event lead who needs to turn member availability into a staffed draft for one event or week. A role shortage should identify the shift, the required headcount and the number of eligible people before the organizer revises staffing or asks for more availability.

[SignUpGenius](https://www.signupgenius.com/features/volunteer-management) covers low-friction volunteer self-signup. [When I Work](https://help.wheniwork.com/articles/auto-assign-shifts/) and [WhenToWork](https://www3.whentowork.com/automatic-employee-scheduling.htm) already automate assignment using availability and preferences. Shift Scheduler will focus on gathering availability before assignment, letting small volunteer teams inspect workload balance, and explaining why an organizer cannot cover specific work. This is a proposed combination for a specific audience. Competitor documentation establishes feature overlap and provides no evidence of demand for this project.

## First milestone

- A .NET 10 command-line application reads a JSON problem from a file and returns machine-readable scheduling outcomes.
- A dependency-free core owns scheduling records, JSON input, input validation and independent assignment validation. The optimization project implements CP-SAT and the deterministic greedy baseline. The CLI composes both. These are in-process boundaries intended to carry over to a modular ASP.NET Core monolith.
- CP-SAT uses one binary choice per eligible member, shift and role. It must cover every role count exactly and prevent member overlaps across all selected choices. It minimizes the difference between the highest and lowest assigned minutes, with supported preferences breaking fairness ties.
- Exact staffing, complete availability, role eligibility and overlap checks are independently applied to every returned schedule. An intentionally invalid assignment and a small exhaustive objective oracle must exercise the validator.
- Demonstrate one proven optimal result, an infeasible staffing shortage and an overlap bottleneck on native macOS Arm64. A bounded run must distinguish an unknown result from a proof of infeasibility. Compare the greedy baseline on identical inputs and publish the measured results with the generator and seeds.
- Verify Node and Angular CLI tooling without creating a frontend. Use one reproducible command to build and run the tests from a clean checkout.

## Platform decisions

- The project targets .NET 10 LTS and C# 14, with the macOS Arm64 SDK. OR-Tools 9.15.6755 is the stable release with a NuGet runtime for macOS Arm64. CP-SAT runs locally through the packaged C++ bindings. [Microsoft SDK downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [OR-Tools release](https://github.com/google/or-tools/releases/tag/v9.15) · [Arm64 package](https://www.nuget.org/packages/Google.OrTools.runtime.osx-arm64/9.15.6755)
- Angular 22 is in active support. Angular CLI 22.3.0 supports Node 24.15 or later in the 24.x line, and Angular 22 uses TypeScript 6.0.x. Node 24 LTS is already present as a native macOS binary. Choose and lock current patches when starting the frontend. [Angular compatibility](https://angular.dev/reference/versions) · [Angular support schedule](https://angular.dev/reference/releases) · [Node release schedule](https://nodejs.org/en/about/previous-releases)
- Use SQLite with EF Core 10 for future local development. Exercise common business rules on both providers and scaffold migrations separately. SQLite has limitations around database-generated concurrency tokens and migration scripting, so SQL Server needs its own test lane. [EF Core providers](https://learn.microsoft.com/en-us/ef/core/providers/) · [SQLite limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations) · [Multi-provider migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/providers)
- The preferred zero-cost SQL Server lane is an authorized public repository running GitHub Actions on a standard Ubuntu x64 runner with an isolated, version-pinned SQL Server Developer container. That edition is free for development and testing. The suite should verify fresh installation and upgrade, constraints, rollback, optimistic concurrency, isolation and real query behavior. A machine with supported x86-64 Linux already available to a contributor is an equivalent local option. Private hosted runners have quota and billing considerations. Microsoft supports SQL Server containers on Linux x86-64 and excludes emulation. Azure SQL Edge was retired in 2025. [SQL Server container support](https://learn.microsoft.com/en-us/sql/linux/containers/deploy?view=sql-server-ver17) · [Developer edition](https://learn.microsoft.com/en-us/sql/sql-server/what-s-new-in-sql-server-2025?view=sql-server-ver17) · [GitHub runner pricing and architecture](https://docs.github.com/en/actions/how-tos/write-workflows/choose-where-workflows-run/choose-the-runner-for-a-job) · [Azure SQL Edge retirement](https://learn.microsoft.com/lifecycle/announcements/azure-products-retirement-september-2025)
- Apache-2.0 provides a permissive license with an express patent grant. OR-Tools is Apache-2.0, Protobuf is BSD-3-Clause, and the .NET and xUnit test tooling is permissively licensed. Dependencies retain their original license terms. Review the notices shipped with native solver binaries before redistributing bundled executables. [OR-Tools license](https://github.com/google/or-tools/blob/v9.15/LICENSE) · [Protobuf license](https://github.com/protocolbuffers/protobuf/blob/main/LICENSE) · [xUnit license](https://github.com/xunit/xunit/blob/main/LICENSE)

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

## Backend boundary for a later milestone

ASP.NET Core can translate a period snapshot into the scheduling input and queue a bounded in-process worker job. The immutable snapshot and its revision identifier will let the application detect stale results before persisting a draft. Organization authorization, EF Core migrations, transactional updates and durable job lifecycle belong in the backend milestone. Working-hour limits, locks, minimum rest, schedule revisions and publishing will need matching model and validator changes.
