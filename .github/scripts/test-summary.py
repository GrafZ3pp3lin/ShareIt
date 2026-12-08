#!/usr/bin/env python3
"""Render test result files as a GitHub Actions job summary.

Reads VSTest TRX files (backend, `dotnet test --logger trx`) and JUnit XML
files (frontend, Vitest's junit reporter) and prints Markdown to stdout, so
both test jobs get the same layout: a status headline, one row per group
(test project or source area), the failures with their messages, and the
slowest tests.

With --annotate, failures are also emitted as `::error` workflow commands so
they show up inline on the pull request diff. --source-root names the folder
that relative paths in failure output (Vitest's) are relative to.

Usage: test-summary.py --title "Backend tests" [--annotate] [--source-root DIR] FILE...
"""

from __future__ import annotations

import argparse
import html
import os
import re
import sys
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import PurePosixPath

MAX_FAILURES_SHOWN = 30
MAX_DETAIL_CHARS = 4000
SLOWEST_SHOWN = 10


@dataclass
class TestResult:
    group: str
    name: str
    outcome: str  # passed | failed | skipped
    seconds: float
    details: str = ""


def parse_trx(root: ET.Element) -> list[TestResult]:
    ns = {"t": root.tag[1:].split("}")[0]} if root.tag.startswith("{") else {"t": ""}
    prefix = "t:" if ns["t"] else ""

    # Test definitions carry the assembly and class; results only the test id.
    definitions: dict[str, tuple[str, str]] = {}
    for unit_test in root.iterfind(f".//{prefix}UnitTest", ns):
        method = unit_test.find(f"{prefix}TestMethod", ns)
        code_base = method.get("codeBase", "") if method is not None else ""
        class_name = method.get("className", "") if method is not None else ""
        group = PurePosixPath(code_base.replace("\\", "/")).stem or "tests"
        definitions[unit_test.get("id", "")] = (group, class_name.rsplit(".", 1)[-1])

    results = []
    for result in root.iterfind(f".//{prefix}UnitTestResult", ns):
        group, class_name = definitions.get(result.get("testId", ""), ("tests", ""))
        outcome = {"Passed": "passed", "Failed": "failed", "Error": "failed", "Timeout": "failed"}.get(
            result.get("outcome", ""), "skipped"
        )
        message = result.findtext(f".//{prefix}ErrorInfo/{prefix}Message", "", ns).strip()
        stack = result.findtext(f".//{prefix}ErrorInfo/{prefix}StackTrace", "", ns).strip()
        name = result.get("testName", "?")
        results.append(
            TestResult(
                group=group,
                name=f"{class_name} › {name}" if class_name else name,
                outcome=outcome,
                seconds=parse_timespan(result.get("duration", "")),
                details="\n\n".join(part for part in (message, stack) if part),
            )
        )
    return results


def parse_junit(root: ET.Element) -> list[TestResult]:
    results = []
    for case in root.iter("testcase"):
        path = case.get("classname", "") or case.get("file", "")
        failure = case.find("failure")
        if failure is None:
            failure = case.find("error")
        if failure is not None:
            outcome = "failed"
            details = "\n\n".join(
                part.strip() for part in (failure.get("message", ""), failure.text or "") if part and part.strip()
            )
        else:
            outcome = "skipped" if case.find("skipped") is not None else "passed"
            details = ""
        results.append(
            TestResult(
                group=source_area(path),
                name=f"{PurePosixPath(path).name} › {case.get('name', '?').replace(' > ', ' › ')}",
                outcome=outcome,
                seconds=float(case.get("time") or 0),
                details=details,
            )
        )
    return results


def source_area(path: str) -> str:
    """`src/features/auth/x.test.ts` -> `features/auth`; `src/app/x.test.tsx` -> `app`."""
    parts = PurePosixPath(path).parent.parts
    if parts[:1] == ("src",):
        parts = parts[1:]
    return "/".join(parts[:2]) or "(root)"


def parse_timespan(value: str) -> float:
    match = re.fullmatch(r"(\d+):(\d+):(\d+(?:\.\d+)?)", value)
    if not match:
        return 0.0
    hours, minutes, seconds = match.groups()
    return int(hours) * 3600 + int(minutes) * 60 + float(seconds)


def load(paths: list[str]) -> list[TestResult]:
    results = []
    for path in paths:
        # A missing file means the tests never ran (e.g. lint failed first, or an
        # unmatched glob); render() reports that instead of crashing.
        if not os.path.isfile(path):
            continue
        root = ET.parse(path).getroot()
        results.extend(parse_trx(root) if root.tag.endswith("TestRun") else parse_junit(root))
    return results


def fmt_time(seconds: float) -> str:
    if seconds < 1:
        return f"{seconds * 1000:.0f} ms"
    if seconds < 60:
        return f"{seconds:.1f} s"
    return f"{int(seconds // 60)} m {seconds % 60:.0f} s"


def cell(text: str) -> str:
    return html.escape(text).replace("|", "&#124;")


def count(results: list[TestResult], outcome: str) -> int:
    return sum(1 for r in results if r.outcome == outcome)


def render(title: str, results: list[TestResult]) -> str:
    passed, failed, skipped = (count(results, o) for o in ("passed", "failed", "skipped"))
    lines = []

    if not results:
        return f"## ⚠️ {title}\n\nNo test results were found.\n"

    icon = "❌" if failed else "✅"
    status = [f"**{failed} failed**"] if failed else []
    status.append(f"{passed} passed")
    if skipped:
        status.append(f"{skipped} skipped")
    lines.append(f"## {icon} {title}")
    lines.append("")
    lines.append(" · ".join(status) + f" · {len(results)} total")
    lines.append("")

    groups: dict[str, list[TestResult]] = {}
    for result in results:
        groups.setdefault(result.group, []).append(result)

    lines.append("| | Group | Passed | Failed | Skipped | Test time |")
    lines.append("|:-:|:--|--:|--:|--:|--:|")
    for group in sorted(groups, key=lambda g: (-count(groups[g], "failed"), g)):
        items = groups[group]
        g_failed, g_skipped = count(items, "failed"), count(items, "skipped")
        lines.append(
            f"| {'❌' if g_failed else '✅'} | `{cell(group)}` | {count(items, 'passed')} "
            f"| {g_failed or '–'} | {g_skipped or '–'} | {fmt_time(sum(r.seconds for r in items))} |"
        )
    lines.append("")

    failures = [r for r in results if r.outcome == "failed"]
    if failures:
        lines.append("### Failures")
        lines.append("")
        for result in failures[:MAX_FAILURES_SHOWN]:
            details = result.details or "(no message)"
            if len(details) > MAX_DETAIL_CHARS:
                details = details[:MAX_DETAIL_CHARS] + "\n… (truncated)"
            lines.append(
                f"<details><summary>❌ <code>{html.escape(result.group)}</code> › {html.escape(result.name)}</summary>"
            )
            lines.append("")
            lines.append("```text")
            lines.append(details.replace("```", "ˋˋˋ"))
            lines.append("```")
            lines.append("")
            lines.append("</details>")
            lines.append("")
        if len(failures) > MAX_FAILURES_SHOWN:
            lines.append(f"…and {len(failures) - MAX_FAILURES_SHOWN} more; see the job log.")
            lines.append("")

    slowest = sorted((r for r in results if r.outcome != "skipped"), key=lambda r: r.seconds, reverse=True)
    lines.append(f"<details><summary>🐢 Slowest {min(SLOWEST_SHOWN, len(slowest))} tests</summary>")
    lines.append("")
    lines.append("| Test | Group | Time |")
    lines.append("|:--|:--|--:|")
    for result in slowest[:SLOWEST_SHOWN]:
        lines.append(f"| {cell(result.name)} | `{cell(result.group)}` | {fmt_time(result.seconds)} |")
    lines.append("")
    lines.append("</details>")
    lines.append("")
    return "\n".join(lines)


def annotate(results: list[TestResult], source_root: str) -> None:
    for result in results:
        if result.outcome != "failed":
            continue
        properties = [f"title={escape_property(result.group + ' › ' + result.name)}"]
        location = failure_location(result.details, source_root)
        if location:
            properties += [f"file={escape_property(location[0])}", f"line={location[1]}"]
        message = result.details.split("\n\n", 1)[0] or "Test failed"
        print(f"::error {','.join(properties)}::{escape_data(message)}", file=sys.stderr)


def failure_location(details: str, source_root: str) -> tuple[str, str] | None:
    """The first stack frame in the repository, as a workspace-relative (path, line)."""
    workspace = os.environ.get("GITHUB_WORKSPACE", os.getcwd())
    # .NET: "at Ns.Class.Method() in /abs/path/File.cs:line 42"
    for path, line in re.findall(r" in (\S+\.cs):line (\d+)", details):
        if path.startswith(workspace):
            return os.path.relpath(path, workspace), line
    # Vitest: " ❯ src/shared/x.test.ts:12:5", relative to the frontend folder
    for path, line in re.findall(r"❯ (\S+?):(\d+):\d+", details):
        if "node_modules" not in path and not os.path.isabs(path):
            return os.path.normpath(os.path.join(source_root, path)), line
    return None


def escape_data(value: str) -> str:
    return value.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


def escape_property(value: str) -> str:
    return escape_data(value).replace(":", "%3A").replace(",", "%2C")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--title", required=True)
    parser.add_argument("--annotate", action="store_true", help="emit ::error commands for failures")
    parser.add_argument("--source-root", default=".", help="folder relative failure paths start from")
    parser.add_argument("files", nargs="*")
    args = parser.parse_args()

    results = load(args.files)
    if args.annotate:
        annotate(results, args.source_root)
    print(render(args.title, results))
    return 0


if __name__ == "__main__":
    sys.exit(main())
