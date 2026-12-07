# Workforce capacity planning

Open an organizer workspace and choose **Capacity planning**. Edit the reference scenarios or add another case, then run the comparison. The browser compares up to 96 simulated weeks per run. Export the exact trial rows as CSV or the study, results and runtime as JSON.

## Model

The simulation represents a synthetic operation with five days and two four-hour work waves per day. General demand starts at four morning positions and three afternoon positions. Wednesday adds one general position per wave, and each forecast wave has a 25% chance of one extra. Demand is scaled and probabilistically rounded. At least one general position remains. One lead is required per wave, with a second lead on both Wednesday waves when the demand factor is 125% or higher. Lead-qualified staff can also fill general positions. One in three synthetic workers has that qualification.

Each person's planned availability is drawn per wave. Unexpected absence is drawn per person and day and can remove both waves. A surprise general position is added to the morning wave on 20% of days. The same seed and keyed random draws pair scenario inputs across policies. Adding staff keeps the existing workers' draws. Scenarios and simulated weeks start with zero carried work.

- **Hybrid** uses the existing greedy and CP-SAT model. The planning variant first maximizes filled positions, then minimizes the spread in scheduled hours. Greedy supplies a feasible starting assignment and a fallback if the solver reaches its limit.
- **Greedy** uses the existing scarcity-first, least-loaded scheduler with the weekly limit.
- **Regular-first** fills shifts in time order, prioritizes scarce roles within a wave, then favors regular hours and preserves lead-qualified staff when possible.

All three plans keep surviving assignments and use the same regular-first response to fill open work after absences or demand spikes. The independent validator checks qualifications, availability, non-overlap, staffing ceilings and weekly workload limits. Capacity planning can measure unfilled positions. Publication still requires complete coverage.

Paid hours are hours worked. The model pays lead-qualified workers the lead rate even when filling general positions. Hours above the scenario's regular threshold get the overtime multiplier. The combined regular and extra allowance is rounded down to whole four-hour shifts. Costs exclude benefits, fixed staffing costs and paid time off.

Coverage is filled positions divided by demand. Utilization is hours worked divided by usable capped hours after absences. Fairness is the highest minus lowest hours worked across the full roster. Recovery is the share of planned positions lost to absence that were filled in the same wave and role. A blank rate indicates no denominator. P90 unmet is the nearest-rank 90th-percentile count per week. Search-limited weeks count feasible and unknown solver statuses.

## Reproduce

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet run --project src/Cli -c Release --no-restore -- capacity examples/capacity.json > capacity.json
dotnet run --project src/Cli -c Release --no-restore -- capacity examples/capacity.json --csv > capacity.csv
```

The example varies demand, availability, headcount, overtime allowance and absence independently. Results are planning evidence for the stated synthetic assumptions. The simulation uses a fixed deterministic search budget and a 400 ms wall-clock limit for each CP-SAT run. Heavy contention can change the incumbent returned at that wall-clock limit.
