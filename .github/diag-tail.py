#!/usr/bin/env python3
# TEMP CI diagnostic (M17 PR 4): grep the captured test console log for
# failed-test blocks and failure summaries only, emitted as annotations.
# Emitted only on failure; removed before merge.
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
summary = re.compile(r"Test Run Failed|Failed!|error message|stack trace|exception was thrown", re.IGNORECASE)

blocks = []
current = []
for line in lines:
    if failed_start.match(line):
        if current:
            blocks.append(current)
        current = [line]
    elif current is not None and len(current) < 16:
        if line.strip():
            current.append(line)
    elif current and len(current) >= 16:
        blocks.append(current)
        current = []
if current:
    blocks.append(current)

emitted = 0
for block in blocks:
    for line in block:
        print("::error title=test-diag::" + esc(line[:500]))
        emitted += 1
    if emitted > 60:
        break

for line in lines:
    if summary.search(line) and not failed_start.match(line):
        print("::error title=test-diag::" + esc(line[:500]))
        emitted += 1
        if emitted > 80:
            break

if emitted == 0:
    for line in lines[-15:]:
        print("::error title=test-diag::" + esc(line[:500]))
