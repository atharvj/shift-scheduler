export interface CapacityScenario {
  name: string;
  headcount: number;
  demandPercent: number;
  availabilityPercent: number;
  absencePercent: number;
  regularHours: number;
  overtimeHours: number;
}

export interface CapacityStudy {
  seed: number;
  trials: number;
  scenarios: CapacityScenario[];
  generalHourly: number;
  leadHourly: number;
  overtimeMultiplier: number;
}

export interface CapacitySummary {
  scenario: string;
  policy: string;
  trials: number;
  coverage: number;
  meanUnmet: number;
  p90Unmet: number;
  meanLaborCost: number;
  meanOvertimeCost: number;
  meanOvertimeHours: number;
  utilization: number | null;
  meanFairnessRangeHours: number;
  shortageWeekRate: number;
  absenceRecovery: number | null;
  meanLeadShortage: number;
  searchLimitedWeeks: number;
}

export type CapacityRow = Record<string, string | number>;

export interface CapacityReport {
  study: CapacityStudy;
  summary: CapacitySummary[];
  rows: CapacityRow[];
  elapsedMilliseconds: number;
}

export function capacityCsv(rows: CapacityRow[]) {
  const keys = Object.keys(rows[0] ?? {});
  const cell = (value: string | number) => typeof value === 'number' ? String(value) :
    '"' + (/^\s*[=+\-@\t\r\n]/.test(value) ? "'" : '') + value.replaceAll('"', '""') + '"';
  return [keys.join(','), ...rows.map(row => keys.map(key => cell(row[key])).join(','))].join('\r\n') + '\r\n';
}
