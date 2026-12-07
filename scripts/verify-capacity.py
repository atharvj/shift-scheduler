#!/usr/bin/env python3
"""Reconcile the public trial rows, report aggregates, and Excel's saved values."""

import csv
import json
import math
from collections import defaultdict
from decimal import Decimal as D
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[1] / "benchmarks" / "capacity"
CELLS = {"x": "http://schemas.openxmlformats.org/spreadsheetml/2006/main"}
CHARTS = {"c": "http://schemas.openxmlformats.org/drawingml/2006/chart"}


def equal(actual, expected):
    if expected is None:
        assert actual in (None, "—"), (actual, expected)
    else:
        assert abs(D(str(actual)) - D(str(expected))) < D("0.0000001"), (actual, expected)


def read_cells(book, number):
    sheet = ElementTree.fromstring(book.read(f"xl/worksheets/sheet{number}.xml"))
    cells = {cell.attrib["r"]: cell for cell in sheet.findall(".//x:c", CELLS)}
    assert not [address for address, node in cells.items() if node.get("t") == "e"], number
    return cells


def saved_value(cells, address):
    if address in cells:
        return cells[address].findtext("x:v", namespaces=CELLS)
    return None


def summarize(rows):
    weeks = len(rows)

    def total(field):
        return sum(row[field] for row in rows)

    capacity = total("AvailableHours")
    lost = total("LostAssignments")
    unmet = sorted(row["Unmet"] for row in rows)
    return {
        "trials": weeks,
        "coverage": total("Filled") / total("Demand"),
        "meanUnmet": total("Unmet") / weeks,
        "p90Unmet": unmet[math.ceil(weeks * .9) - 1],
        "meanLaborCost": total("LaborCost") / weeks,
        "meanOvertimeCost": total("OvertimeCost") / weeks,
        "meanOvertimeHours": (total("GeneralOvertimeHours") + total("LeadOvertimeHours")) / weeks,
        "utilization": total("WorkedHours") / capacity if capacity else None,
        "meanFairnessRangeHours": total("FairnessRangeHours") / weeks,
        "shortageWeekRate": sum(row["Unmet"] > 0 for row in rows) / D(weeks),
        "absenceRecovery": total("RecoveredAssignments") / lost if lost else None,
        "meanLeadShortage": total("LeadShortage") / weeks,
        "searchLimitedWeeks": sum(row["SearchStatus"] in ("Feasible", "Unknown") for row in rows),
    }


def verify():
    report = json.loads((ROOT / "summary.json").read_text(), parse_float=D)
    settings = report["study"]
    groups = defaultdict(list)
    paired = defaultdict(dict)
    with (ROOT / "trials.csv").open(newline="") as file:
        for source in csv.DictReader(file):
            row = {key: (value if key in ("Scenario", "Policy", "SearchStatus") else D(value))
                   for key, value in source.items()}
            overtime = settings["overtimeMultiplier"] * (
                row["GeneralOvertimeHours"] * settings["generalHourly"] +
                row["LeadOvertimeHours"] * settings["leadHourly"])
            pay = (row["GeneralRegularHours"] * settings["generalHourly"] +
                   row["LeadRegularHours"] * settings["leadHourly"] + overtime)
            assert row["LaborCost"] == pay and row["OvertimeCost"] == overtime
            assert row["Demand"] == row["Filled"] + row["Unmet"]
            assert row["Unmet"] == row["GeneralShortage"] + row["LeadShortage"]
            assert row["WorkedHours"] == row["Filled"] * 4 <= row["AvailableHours"]
            assert row["WorkedHours"] == sum(row[f"{grade}{kind}Hours"]
                                             for grade in ("General", "Lead") for kind in ("Regular", "Overtime"))
            assert 0 <= row["RecoveredAssignments"] <= row["LostAssignments"]
            assert 0 <= row["ShortWaves"] <= 10 and row["ShortWaves"] <= row["Unmet"]
            group = row["Scenario"], row["Policy"]
            groups[group].append(row)
            policies = paired[(row["Scenario"], row["Trial"])]
            assert row["Policy"] not in policies
            policies[row["Policy"]] = row["Demand"]

    expected_policies = {"Hybrid", "Greedy", "Regular-first"}
    for demand in paired.values():
        assert set(demand) == expected_policies and len(set(demand.values())) == 1
    assert len(groups) == len(report["summary"]) == len(settings["scenarios"]) * 3
    assert all(len(rows) == settings["trials"] for rows in groups.values())
    expected = {key: summarize(rows) for key, rows in groups.items()}
    columns = {"C": "trials", "F": "coverage", "G": "meanUnmet", "H": "p90Unmet", "I": "meanLaborCost",
               "J": "meanOvertimeCost", "K": "utilization", "L": "meanFairnessRangeHours", "M": "shortageWeekRate",
               "N": "absenceRecovery", "O": "meanLeadShortage", "P": "searchLimitedWeeks"}
    with ZipFile(ROOT / "capacity-planning.xlsx") as workbook:
        overview, comparison, trials, shortages, lead_gaps = (read_cells(workbook, i) for i in range(1, 6))
        for index, summary in enumerate(report["summary"], 5):
            metrics = expected[(summary["scenario"], summary["policy"])]
            for name, value in metrics.items():
                equal(summary.get(name), value)
            for column, name in columns.items():
                address = f"{column}{index}"
                equal(saved_value(comparison, address), metrics[name])
                if column != "H":
                    assert comparison[address].find("x:f", CELLS) is not None, address
        first = expected[(settings["scenarios"][0]["name"], "Hybrid")]
        equal(saved_value(overview, "B15"), first["coverage"])
        equal(saved_value(overview, "E15"), first["meanLaborCost"])
        equal(saved_value(overview, "F15"), first["meanOvertimeCost"])
        assert len([key for key in trials if key.startswith("A") and key[1:].isdigit()]) == len(paired) * 3 + 1
        assert len([name for name in workbook.namelist()
                    if name.startswith("xl/pivotTables/pivotTable") and name.endswith(".xml")]) == 2
        scenario_names = sorted(scenario["name"] for scenario in settings["scenarios"])
        for index, scenario in enumerate(scenario_names, 7):
            for column, policy in zip("BCD", sorted(expected_policies)):
                address = f"{column}{index}"
                equal(saved_value(shortages, address), expected[scenario, policy]["meanUnmet"])
                equal(saved_value(lead_gaps, address), expected[scenario, policy]["meanLeadShortage"])
        charts = [ElementTree.fromstring(workbook.read(name)) for name in workbook.namelist()
                  if name.startswith("xl/charts/chart") and name.endswith(".xml")]
        assert len(charts) == 2
        for chart in charts:
            assert any(D(scale.get("val")) == 0 for scale in chart.findall(".//c:min", CHARTS))
    print(f"Reconciled {len(paired) * 3} trials and {len(groups)} scenario-policy summaries with the Excel workbook.")


if __name__ == "__main__":
    verify()
