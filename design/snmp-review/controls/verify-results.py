#!/usr/bin/env python3
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
"""Compare a Fathom control run with the selected tests in checks.csv."""
import argparse
import csv
from collections import Counter, defaultdict
from pathlib import Path
import xml.etree.ElementTree as ET


def baseline(path):
    groups = defaultdict(dict)
    with path.open(encoding="utf-8", newline="") as stream:
        for row in csv.DictReader(stream):
            group = row["test_project_suffix"], row["framework"], row["selector_type"]
            selector = row["selector"]
            if selector in groups[group]:
                raise ValueError(f"Duplicate selector {group} {selector}")
            minimum = int(row["passed"])
            if minimum < 1 or int(row["failed"]) or int(row["skipped"]):
                raise ValueError(f"Baseline must contain only passing cases for {group} {selector}")
            groups[group][selector] = minimum
    if not groups:
        raise ValueError("No test selectors in the baseline")
    return groups


def outcomes(path, group, selectors):
    project, _, kind = group
    namespace = "Secrets" if project.startswith("Secrets.") else project
    prefix = f"Fathom.{namespace}.Tests."
    xml = ET.parse(path)
    methods = {
        test.attrib["id"]: test.find("{*}TestMethod").attrib
        for test in xml.findall(".//{*}UnitTest")
    }
    totals = defaultdict(Counter)
    for result in xml.findall(".//{*}UnitTestResult"):
        method = methods.get(result.get("testId"), {})
        cls = method.get("className", "").split(",")[0]
        name = method.get("name", "").split("(")[0]
        display = result.get("testName", "").split("(")[0]
        # TRX variants store the qualified method in either metadata or the label.
        for full_name in (f"{cls}.{name}", display):
            if not full_name.startswith(prefix):
                continue
            key = full_name.removeprefix(prefix)
            if kind == "class":
                key = key.split(".")[0]
            if key in selectors:
                totals[key][result.get("outcome", "Unknown")] += 1
                break
        else:
            raise ValueError(f"Unexpected test in {path.name}")
    return totals


def report_coverage(root, groups):
    """Count distinct product lines across test processes, including both runtimes."""
    src = Path(__file__).resolve().parents[3] / "src"
    files = {
        path.relative_to(src).as_posix()
        for path in src.glob("Fathom.Snmp.*/**/*.cs")
        if not {"bin", "obj"}.intersection(path.relative_to(src).parts)
    }
    lines = defaultdict(set)
    for group in groups:
        folder = root / "-".join(group)
        reports = list(folder.glob("*.cobertura.xml"))
        if len(reports) != 1:
            raise ValueError(f"{folder.name} expected one coverage report, found {len(reports)}")
        for _, node in ET.iterparse(reports[0]):
            if node.tag != "class":
                continue
            # A build and its report reader can have different checkout roots.
            filename = "/" + node.get("filename", "").replace("\\", "/")
            _, marker, relative = filename.rpartition("/src/")
            if marker and relative in files:
                lines[relative].update(
                    int(line.attrib["number"]) for line in node.findall("lines/line")
                    if int(line.attrib["hits"]) > 0
                )
            node.clear()

    if not any(lines.values()):
        raise ValueError("No executed source paths matched the checkout")
    print("Project,Source files,Files with records,Files reached,Lines reached")
    for project in sorted({name.split("/")[0] for name in files}):
        paths = [name for name in files if name.startswith(project + "/")]
        print(project, len(paths), sum(name in lines for name in paths),
              sum(bool(lines.get(name)) for name in paths),
              sum(len(lines.get(name, ())) for name in paths), sep=",")
    print("Total", len(files), len(lines), sum(map(bool, lines.values())),
          sum(map(len, lines.values())), sep=",")


def verify(root, coverage):
    groups = baseline(Path(__file__).resolve().with_name("checks.csv"))
    passed = 0
    matched = 0
    expected = sum(len(group) for group in groups.values())
    for group, selectors in groups.items():
        folder = root / "-".join(group)
        files = list(folder.glob("*.trx"))
        if len(files) != 1:
            print(f"{folder.name} expected one TRX, found {len(files)}")
            continue
        counts = outcomes(files[0], group, selectors)
        for key, minimum in selectors.items():
            actual = counts[key]
            passed += actual["Passed"]
            if actual["Passed"] < minimum or sum(actual.values()) != actual["Passed"]:
                print(f"{folder.name} {key} expected at least {minimum} passes, got {dict(actual)}")
                continue
            matched += 1
    print(f"{matched} of {expected} selector and framework combinations matched. {passed} cases passed.")
    if matched != expected:
        return 1
    if coverage:
        report_coverage(root, groups)
    return 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path)
    parser.add_argument("--coverage", action="store_true", help="Summarize product coverage by project")
    args = parser.parse_args()
    raise SystemExit(verify(args.results, args.coverage))
