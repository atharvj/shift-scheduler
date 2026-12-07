
namespace ShiftScheduler.Optimization.Capacity;

public sealed record CapacityScenario(string Name, int Headcount, int DemandPercent, int AvailabilityPercent,
    int AbsencePercent, int RegularHours, int OvertimeHours);

public sealed record CapacityStudy(int Seed, int Trials, IReadOnlyList<CapacityScenario> Scenarios,
    decimal GeneralHourly = 22, decimal LeadHourly = 29, decimal OvertimeMultiplier = 1.5m)
{
    public static CapacityStudy Example() => new(1729, 12,
    [
        new("Reference", 12, 100, 80, 7, 24, 8),
        new("Demand surge", 12, 125, 80, 7, 24, 8),
        new("Lower availability", 12, 100, 65, 7, 24, 8),
        new("Two more staff", 14, 100, 80, 7, 24, 8)
    ]);

    public string? Validate(int maxTrials = 300, int maxScenarios = 12)
    {
        if (Trials < 1 || Trials > maxTrials || Scenarios is null || Scenarios.Count < 1 || Scenarios.Count > maxScenarios)
            return $"Use 1–{maxTrials} trials per scenario and 1–{maxScenarios} scenarios.";
        if (GeneralHourly is < 0 or > 500 || LeadHourly is < 0 or > 500 || OvertimeMultiplier is < 1 or > 3)
            return "Use hourly rates from 0 to 500 and an overtime multiplier from 1 to 3.";

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scenario in Scenarios)
        {
            if (scenario?.Name is not { Length: >= 1 and <= 48 } name || !char.IsAsciiLetter(name[0]) ||
                name != name.Trim() || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-') || !names.Add(name))
                return "Use unique scenario names of 1–48 letters, numerals, spaces or hyphens. Start with a letter.";
            if (scenario.Headcount is < 1 or > 30 || scenario.DemandPercent is < 25 or > 200 ||
                scenario.AvailabilityPercent is < 0 or > 100 || scenario.AbsencePercent is < 0 or > 100 ||
                scenario.RegularHours is < 0 or > 40 || scenario.OvertimeHours is < 0 or > 16)
                return "Use 1–30 staff, 25–200% demand, 0–100% availability and absences, 0–40 regular hours, and 0–16 overtime hours.";
        }
        return null;
    }
}

public sealed record CapacityTrial(string Scenario, int Trial, string Policy, int DemandPositions,
    int FilledPositions, int GeneralShortage, int LeadShortage, int ShortWaves, int AvailableHours, int WorkedHours,
    int GeneralRegularHours, int LeadRegularHours, int GeneralOvertimeHours, int LeadOvertimeHours, decimal LaborCost,
    decimal OvertimeCost, int FairnessRangeHours, int LostAssignments, int RecoveredAssignments, string SearchStatus)
{
    public int UnmetPositions => DemandPositions - FilledPositions;
    public int OvertimeHours => GeneralOvertimeHours + LeadOvertimeHours;
}

public sealed record CapacitySummary(string Scenario, string Policy, int Trials, double Coverage, double MeanUnmet,
    int P90Unmet, decimal MeanLaborCost, decimal MeanOvertimeCost, double MeanOvertimeHours, double? Utilization,
    double MeanFairnessRangeHours, double ShortageWeekRate, double? AbsenceRecovery, double MeanLeadShortage,
    int SearchLimitedWeeks);

public sealed record CapacityReport(CapacityStudy Study, IReadOnlyList<CapacitySummary> Summary,
    IReadOnlyList<CapacityTrial> Rows, double ElapsedMilliseconds)
{
    public const string CsvHeader =
        "Scenario,Trial,Policy,Demand,Filled,Unmet,GeneralShortage,LeadShortage,ShortWaves,AvailableHours,WorkedHours," +
        "GeneralRegularHours,LeadRegularHours,GeneralOvertimeHours,LeadOvertimeHours,LaborCost,OvertimeCost,FairnessRangeHours," +
        "LostAssignments,RecoveredAssignments,SearchStatus";

    public string ToCsv() => CsvHeader + "\n" + string.Join('\n', Rows.Select(x => FormattableString.Invariant(
        $"{x.Scenario},{x.Trial},{x.Policy},{x.DemandPositions},{x.FilledPositions},{x.UnmetPositions},{x.GeneralShortage},{x.LeadShortage},{x.ShortWaves},{x.AvailableHours},{x.WorkedHours},{x.GeneralRegularHours},{x.LeadRegularHours},{x.GeneralOvertimeHours},{x.LeadOvertimeHours},{x.LaborCost},{x.OvertimeCost},{x.FairnessRangeHours},{x.LostAssignments},{x.RecoveredAssignments},{x.SearchStatus}"))) + "\n";
}
