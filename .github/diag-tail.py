#!/usr/bin/env python3
"""TEMP CI diagnostics (M17 part 3): emit test-run failure blocks from the
captured console log as workflow annotations, because a crashed or failing
vstest run produces TRX files with zero results and hides the real
failures. Reverted before merge.
"""
import os
import re
import sys

path = sys.argv[1] if len(sys.argv) > 1 else 'test-diag.log'
if not os.path.exists(path):
    print('::error::No captured test log at %s; the run failed before tests.' % path)
    sys.exit(0)

with open(path, encoding='utf-8', errors='replace') as handle:
    lines = handle.read().splitlines()

failed_starts = [i for i, line in enumerate(lines) if re.match(r'^\s*Failed [A-Za-z0-9_.]+\s*\[', line)]
blocks = []
for start in failed_starts[:20]:
    block = lines[start:start + 15]
    blocks.append('\n'.join(block))

summary = [line for line in lines if re.match(r'^\s*Test Run (Failed|Successful|Aborted)', line)]
counts = [line for line in lines if re.match(r'^\s*(Passed|Failed|Skipped|Total tests|Passed:)', line)]

emitted = 0
for text in blocks + counts[:6] + summary + ['--- raw tail ---'] + lines[-25:]:
    if not text.strip() and text != '--- raw tail ---':
        continue
    message = text.replace('%', '%25').replace('\r', '%0D').replace('\n', '%0A')
    print('::error::' + message[:700])
    emitted += 1
    if emitted >= 45:
        break
