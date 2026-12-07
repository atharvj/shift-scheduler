# Workforce capacity planning

Open an organizer workspace and choose **Capacity planning**. Edit the reference scenarios or add another case, then run the comparison. The browser compares up to 96 simulated weeks per run. Export the exact trial rows as CSV or the study, results and runtime as JSON.

![A capacity study comparing coverage, pay and shortages for three staffing policies](images/capacity.png)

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
dotnet build ShiftScheduler.slnx -c Release --no-restore
dotnet run --project src/Cli -c Release --no-build -- capacity examples/capacity.json > capacity.json
dotnet run --project src/Cli -c Release --no-build -- capacity examples/capacity.json --csv > capacity.csv
python3 scripts/verify-capacity.py
```

The example varies demand, availability, headcount, overtime allowance and absence independently. Results are planning evidence for the stated synthetic assumptions. The simulation uses a fixed deterministic search budget and a 400 ms wall-clock limit for each CP-SAT run. Heavy contention can change the incumbent returned at that wall-clock limit.

## What the synthetic study found

Seed 1729 produced 80 paired weeks per scenario and 1,440 policy observations. The reference week used 12 staff, 80% availability, 7% daily absence, 24 regular hours and an eight-hour overtime allowance per person. Rates were $22 general and $29 lead, with a 1.5× overtime multiplier.

| Change from reference | Hybrid coverage | Greedy coverage | Regular-first coverage | Hybrid P90 unmet | Hybrid utilization |
| --- | ---: | ---: | ---: | ---: | ---: |
| Reference | 99.68% | 99.63% | 99.78% | 1 | 58.5% |
| Demand to 125% | 98.18% | 98.16% | 98.26% | 3 | 71.1% |
| Availability to 65% | 97.28% | 97.28% | 97.36% | 4 | 67.4% |
| Two more staff | 99.93% | 99.95% | 99.98% | 0 | 50.4% |
| No overtime | 99.58% | 99.60% | 99.09% | 1 | 71.4% |
| Daily absence to 25% | 97.08% | 96.96% | 97.45% | 3 | 68.5% |

- **Pay and workload trade off.** At reference staffing, regular-first averaged $4,789 in modeled labor and a 23.3-hour spread. Hybrid averaged $4,890 and a 12.4-hour spread. Regular-first had slightly higher coverage and averaged $60 in overtime pay compared with $2 for hybrid. The staffing objective prioritizes coverage and workload balance, and the model has no fixed cost per hire.
- **Usable hours alone obscure role and timing gaps.** Cutting availability from 80% to 65% raised hybrid utilization from 58.5% to 67.4%, while its P90 shortage went from one position to four. Mean unfilled lead positions rose from 0.10 to 0.49 per week. The model's aggregate hours can appear adequate while some shifts lack a qualified worker.
- **Added staff reduced shortages with more unused capacity.** Adding one general and one lead-qualified worker raised hybrid coverage to 99.93%, lowered utilization to 50.4% and moved P90 unmet to zero. Greedy and regular-first both achieved higher coverage in that case. With a higher absence rate, hybrid recovered 90.1% of lost assignments compared with 96.7% at reference.

The same study ran three times on an Apple M2 Pro with 10 cores and 16 GB RAM, macOS 27.2.1 Arm64, .NET SDK 10.0.404, and OR-Tools 9.15.6755. Whole-study elapsed times were 17.24–17.93 seconds, with a 17.70-second median. Each run used one native solver worker. All 1,440 trial rows matched across runs. Results describe this synthetic scenario grid and the tested search limits.

## Excel workbook

Open the [capacity planning workbook](../benchmarks/capacity/capacity-planning.xlsx). On **Overview**, select a simulated scenario. Edit either hourly rate or the overtime multiplier to reprice all three staffing policies. The staffing overrides update a separate aggregate hours screen, using selected demand and capped expected available hours. It does not reallocate shifts. Run fresh scenarios in Shift Scheduler for new headcount, availability, demand or overtime policies.

The **Trials** sheet contains the simulated weeks. The **Comparison** sheet calculates policy measures from those rows. The **Pivots** and **Lead gaps** tabs compare overall and lead-only shortages in two native PivotTables. Use **Data → Refresh All** after editing values in the supplied trial range.

Verified in Microsoft Excel 16.115.3 on Mac. The scenario, pay rates and staffing overrides recalculated. Both PivotTables also refreshed from an edited trial row. The defaults were restored and the final workbook reopened successfully.

[Raw trial rows](../benchmarks/capacity/trials.csv) · [Summary and timings](../benchmarks/capacity/summary.json)
