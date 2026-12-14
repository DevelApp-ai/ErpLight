#!/usr/bin/env python3
# TEMP CI diagnostic (M17 PR 4): per-TRX outcome counts as annotations.
# Emitted only on failure; removed before merge.
import glob
import os
import sys
import xml.etree.ElementTree as ET


def esc(value: str) -> str:
    return value.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


files = sorted(glob.glob("**/test-results.trx", recursive=True))
if not files:
    print("::warning title=test-diag::no TRX files found in the worktree")
    sys.exit(0)

for path in files:
    try:
        root = ET.parse(path).getroot()
    except Exception as error:  # noqa: BLE001
        print("::warning title=test-diag::could not parse " + esc(path) + ": " + esc(str(error)))
        continue

    total = 0
    failed = []
    for node in root.iter():
        tag = node.tag.split("}")[-1]
        if tag != "UnitTestResult":
            continue
        total += 1
        if node.get("outcome") == "Failed":
            failed.append(node.get("testName") or node.get("executionId") or "unknown test")

    label = os.path.basename(os.path.dirname(path))
    print("::error title=test-diag::TRX " + esc(label) + " total=" + str(total) + " failed=" + str(len(failed)))
    for name in failed[:10]:
        print("::error title=test-diag::FAILED " + esc(name[:500]))
