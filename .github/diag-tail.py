#!/usr/bin/env python3
# TEMP CI diagnostic (M17 PR 4): emit each failed test and its error
# details as one compact annotation. Emitted only on failure; removed
# before merge.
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
boundary = re.compile(r"^\s*(Passed|Skipped|Failed)\s+[A-Za-z0-9_.]+\s*\[|^\[xUnit\.net|^\s*Test run for|Test Run |^Total tests")


def collect_matches(reg):
    out = []
    for line in lines:
        if reg.search(line):
            out.append(line)
    return out


blocks = []
current = None
for line in lines:
    if failed_start.match(line):
        if current:
            blocks.append(current)
        current = [line]
    elif current is not None:
        if boundary.match(line) or len(current) >= 22:
            blocks.append(current)
            current = None
        else:
            current.append(line)
if current:
    blocks.append(current)

emitted = 0
for block in blocks:
    name = block[0].strip()[:200]
    payload = esc(" | ".join(part.strip()[:180] for part in block[1:22]))
    print("::error title=test-diag::" + esc(name) + " :: " + payload)
    emitted += 1
    if emitted >= 25:
        break

for line in collect_matches(re.compile(r"Test Run Failed|Failed!|error message|exception was thrown", re.IGNORECASE))[:10]:
    print("::error title=test-diag::" + esc(line.strip()[:400]))
    emitted += 1

if emitted == 0:
    for line in lines[-12:]:
        print("::error title=test-diag::" + esc(line[:400]))
