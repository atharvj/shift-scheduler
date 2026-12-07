using System.Diagnostics;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Optimization.Capacity;

public static class CapacitySimulator
{
    private const int WaveHours = 4;
    private const string Lead = "lead";
    private const string General = "general";
    private static readonly DateTimeOffset WeekStart = new(2030, 1, 7, 8, 0, 0, TimeSpan.Zero);

    public static CapacityReport Run(CapacityStudy study, CancellationToken token = default)
    {
        if (study.Validate() is { } error) throw new ArgumentException(error, nameof(study));
        var start = Stopwatch.GetTimestamp();
        var results = new List<CapacityTrial>(study.Trials * study.Scenarios.Count * 3);
        foreach (var scenario in study.Scenarios)
        {
            for (var trial = 1; trial <= study.Trials; trial++)
            {
                token.ThrowIfCancellationRequested();
                var (forecast, actual) = Generate(scenario, study.Seed, trial);
                var greedy = GreedyScheduler.SolveCancellable(forecast, token).Assignments;
                var search = CpSatScheduler.SolveCapacity(forecast, TimeSpan.FromMilliseconds(400), greedy, token);
                if (search.Status is ScheduleStatus.SolverError or ScheduleStatus.InvalidInput or ScheduleStatus.Infeasible)
                    throw new InvalidOperationException("The capacity solver rejected a generated model with optional coverage.");
                var hybrid = Prefer(search.Assignments, greedy, forecast) ? search.Assignments : greedy;

                results.Add(Evaluate(study, scenario, trial, "Hybrid", actual, hybrid, search.Status.ToString()));
                results.Add(Evaluate(study, scenario, trial, "Greedy", actual, greedy, "Not run"));
                results.Add(Evaluate(study, scenario, trial, "Regular-first", actual,
                    Fill(forecast, [], scenario.RegularHours), "Not run"));
            }
        }

        return new(study, results.GroupBy(x => (x.Scenario, x.Policy)).Select(group => Summarize(group.ToArray())).ToArray(),
            results, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    private static bool Prefer(IReadOnlyList<Assignment> candidate, IReadOnlyList<Assignment> baseline, SchedulingProblem problem)
    {
        var a = ScheduleValidator.ValidateCapacity(problem, candidate);
        var b = ScheduleValidator.ValidateCapacity(problem, baseline);
        if (!b.IsValid) throw new InvalidOperationException("The planning baseline violated a hard constraint.");
        if (!a.IsValid) throw new InvalidOperationException("The capacity solver violated a hard constraint.");
        return a.Quality!.FilledPositions > b.Quality!.FilledPositions ||
            (a.Quality.FilledPositions == b.Quality.FilledPositions &&
            (a.Quality.WorkloadRangeMinutes < b.Quality.WorkloadRangeMinutes ||
            (a.Quality.WorkloadRangeMinutes == b.Quality.WorkloadRangeMinutes && a.Quality.PreferencePoints >= b.Quality.PreferencePoints)));
    }

    internal static (SchedulingProblem Forecast, SchedulingProblem Actual) Generate(CapacityScenario scenario, int seed, int trial)
    {
        var forecast = new List<Shift>();
        var actual = new List<Shift>();
        for (var wave = 0; wave < 10; wave++)
        {
            var day = wave / 2;
            var start = WeekStart.AddDays(day).AddHours(wave % 2 * WaveHours);
            var expected = (wave % 2 == 0 ? 4 : 3) + (day == 2 ? 1 : 0) + (Draw(seed, trial, wave, 0, 1) < .25 ? 1 : 0);
            var scaled = expected * scenario.DemandPercent / 100d;
            var general = Math.Max(1, (int)scaled + (Draw(seed, trial, wave, 0, 2) < scaled % 1 ? 1 : 0));
            var lead = scenario.DemandPercent >= 125 && day == 2 ? 2 : 1;
            var shift = new Shift($"W{wave + 1}", start, start.AddHours(WaveHours), [new(Lead, lead), new(General, general)]);
            forecast.Add(shift);
            var spike = Draw(seed, trial, day, 0, 3) < .2 && wave % 2 == 0 ? 1 : 0;
            actual.Add(shift with { Requirements = [new(Lead, lead), new(General, general + spike)] });
        }

        var workers = new List<Member>();
        var present = new List<Member>();
        for (var person = 0; person < scenario.Headcount; person++)
        {
            var available = new List<TimeWindow>();
            var attended = new List<TimeWindow>();
            for (var wave = 0; wave < forecast.Count; wave++)
            {
                if (Draw(seed, trial, person, wave, 4) >= scenario.AvailabilityPercent / 100d) continue;
                var window = new TimeWindow(forecast[wave].Start, forecast[wave].End);
                available.Add(window);
                if (Draw(seed, trial, person, wave / 2, 5) >= scenario.AbsencePercent / 100d) attended.Add(window);
            }

            var member = new Member($"E{person + 1:D2}", person % 3 == 0 ? [Lead, General] : [General],
                available, MaximumMinutes: (scenario.RegularHours + scenario.OvertimeHours) / WaveHours * WaveHours * 60);
            workers.Add(member);
            present.Add(member with { Availability = attended });
        }

        return (new(workers, forecast), new(present, actual));
    }

    internal static CapacityTrial Evaluate(CapacityStudy study, CapacityScenario scenario, int trial, string policy,
        SchedulingProblem actual, IReadOnlyList<Assignment> planned, string searchStatus)
    {
        var staffing = StaffingDemand.FromProblem(actual, CancellationToken.None);
        var candidates = staffing.ToDictionary(x => (x.Shift.Id, x.Requirement.Role),
            x => x.Candidates.Select(person => person.Id).ToHashSet());
        var survivors = planned.Where(x => candidates[(x.ShiftId, x.Role)].Contains(x.MemberId)).ToArray();
        var lost = planned.Count - survivors.Length;

        // Use the same recovery rule for every plan. Keep all commitments that survived and fill gaps.
        var picked = Fill(actual, survivors, scenario.RegularHours);
        var validation = ScheduleValidator.ValidateCapacity(actual, picked);
        if (!validation.IsValid) throw new InvalidOperationException("The dispatch violated a hard constraint.");
        var byDemand = picked.ToLookup(x => (x.ShiftId, x.Role));
        var deficits = staffing.Select(demand =>
            (demand.Shift.Id, demand.Requirement.Role,
                Count: demand.Requirement.Count - byDemand[(demand.Shift.Id, demand.Requirement.Role)].Count())).ToArray();

        var hours = picked.ToLookup(x => x.MemberId);
        var roster = actual.Members.Select(member =>
        {
            var worked = hours[member.Id].Count() * WaveHours;
            return (member, worked, Regular: Math.Min(scenario.RegularHours, worked), Overtime: Math.Max(0, worked - scenario.RegularHours));
        }).ToArray();
        var regular = roster.GroupBy(row => row.member.Roles.Contains(Lead)).ToDictionary(group => group.Key, group => group.Sum(x => x.Regular));
        var overtime = roster.GroupBy(row => row.member.Roles.Contains(Lead)).ToDictionary(group => group.Key, group => group.Sum(x => x.Overtime));
        var regularGeneral = regular.GetValueOrDefault(false);
        var regularLead = regular.GetValueOrDefault(true);
        var overtimeGeneral = overtime.GetValueOrDefault(false);
        var overtimeLead = overtime.GetValueOrDefault(true);
        var overtimeCost = (overtimeGeneral * study.GeneralHourly + overtimeLead * study.LeadHourly) * study.OvertimeMultiplier;
        var cost = regularGeneral * study.GeneralHourly + regularLead * study.LeadHourly + overtimeCost;
        var coveredHours = roster.Sum(row => Math.Min(row.member.MaximumMinutes!.Value / 60, row.member.Availability.Sum(window => (int)(window.End - window.Start).TotalHours)));
        // Give credit for at most one substitute per lost position, ignoring fills for unrelated surprise demand.
        var recovered = planned.Except(survivors).GroupBy(row => (row.ShiftId, row.Role)).Sum(group =>
            Math.Min(group.Count(), byDemand[group.Key].Count() - survivors.Count(row => (row.ShiftId, row.Role) == group.Key)));
        return new(scenario.Name, trial, policy, staffing.Sum(x => x.Requirement.Count), picked.Count,
            deficits.Where(x => x.Role == General).Sum(x => x.Count), deficits.Where(x => x.Role == Lead).Sum(x => x.Count),
            deficits.Where(x => x.Count > 0).Select(x => x.Id).Distinct().Count(), coveredHours, roster.Sum(x => x.worked),
            regularGeneral, regularLead, overtimeGeneral, overtimeLead, cost, overtimeCost,
            roster.Max(x => x.worked) - roster.Min(x => x.worked), lost, recovered, searchStatus);
    }

    private static IReadOnlyList<Assignment> Fill(SchedulingProblem problem, IReadOnlyList<Assignment> retained, int regularHours)
    {
        var chosen = retained.ToList();
        var load = problem.Members.ToDictionary(x => x.Id, x => retained.Count(row => row.MemberId == x.Id) * WaveHours);
        foreach (var demand in StaffingDemand.FromProblem(problem, CancellationToken.None)
            .OrderBy(x => x.Shift.Start).ThenBy(x => x.Candidates.Count - x.Requirement.Count).ThenBy(x => x.Requirement.Role, StringComparer.Ordinal))
        {
            var shift = demand.Shift.Id;
            var role = demand.Requirement.Role;
            var open = demand.Requirement.Count - chosen.Count(x => x.ShiftId == shift && x.Role == role);
            var available = demand.Candidates.Where(member => (load[member.Id] + WaveHours) * 60 <= member.MaximumMinutes &&
                !chosen.Any(x => x.ShiftId == shift && x.MemberId == member.Id))
                .OrderBy(member => Math.Clamp(load[member.Id] + WaveHours - regularHours, 0, WaveHours))
                .ThenBy(member => member.Roles.Contains(Lead))
                .ThenBy(member => member.Id, StringComparer.Ordinal);
            foreach (var member in available.Take(open))
            {
                chosen.Add(new(member.Id, shift, role));
                load[member.Id] += WaveHours;
            }
        }
        return chosen;
    }

    private static CapacitySummary Summarize(CapacityTrial[] rows)
    {
        var sorted = rows.Select(row => row.UnmetPositions).Order().ToArray();
        var capacity = rows.Sum(row => row.AvailableHours);
        var lost = rows.Sum(row => row.LostAssignments);
        return new(rows[0].Scenario, rows[0].Policy, rows.Length,
            (double)rows.Sum(row => row.FilledPositions) / rows.Sum(row => row.DemandPositions),
            rows.Average(row => row.UnmetPositions), sorted[(int)Math.Ceiling(.9 * rows.Length) - 1],
            rows.Average(row => row.LaborCost), rows.Average(row => row.OvertimeCost), rows.Average(row => row.OvertimeHours),
            capacity == 0 ? null : (double)rows.Sum(row => row.WorkedHours) / capacity,
            rows.Average(row => row.FairnessRangeHours), (double)rows.Count(row => row.UnmetPositions > 0) / rows.Length,
            lost == 0 ? null : (double)rows.Sum(row => row.RecoveredAssignments) / lost,
            rows.Average(row => row.LeadShortage), rows.Count(row => row.SearchStatus is "Feasible" or "Unknown"));
    }

    private static double Draw(int seed, int trial, int person, int slot, int stream)
    {
        // Key the random variates so adding staff or changing one factor keeps existing draws paired.
        unchecked
        {
            var value = ((ulong)(uint)seed << 32) | ((ulong)trial << 17) | ((ulong)person << 10) | ((ulong)slot << 3) | (uint)stream;
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return ((value ^ (value >> 31)) >> 11) * (1d / (1UL << 53));
        }
    }
}
