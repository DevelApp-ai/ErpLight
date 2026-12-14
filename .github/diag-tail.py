#!/usr/bin/env python3
# TEMP CI diagnostic (M17 PR 4): grep the captured test console log for
# failed-test blocks, error context and run summaries, emitted as
# annotations. Emitted only on failure; removed before merge.
import re
import sys


def esc(value: str) -> str:
    return value.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


try:
    with open("test-diag.log", encoding="utf-8", errors="replace") as handle:
        lines = handle.read().splitlines()
except FileNotFoundError:
    print("::warning title=test-diag::no test-diag.log captured")
    sys.exit(0)

failed_start = re.compile(r"^\s*Failed\s+[A-Za-z0-9_.]+\s*\[")
context = re.compile(
    r"error message|exception|stack trace|at erp\.|Test Run |Finished:|Failed!|Passed!|Skipped!",
    re.IGNORECASE,
)

kept = []
index = 0
while index < len(lines):
    if failed_start.match(lines[index]):
        kept.append(lines[index])
        follow = index + 1
        taken = 0
        while follow < len(lines) and taken < 14 and not failed_start.match(lines[follow]):
            if context.search(lines[follow]) or lines[follow].startswith("   "):
                kept.append(lines[follow])
                taken += 1
            follow += 1
        index = follow
    elif context.search(lines[index]):
        kept.append(lines[index])
        index += 1
    else:
        index += 1

if not kept:
    kept = lines[-40:]

for line in kept[:60]:
    print("::error title=test-diag::" + esc(line[:500]))
