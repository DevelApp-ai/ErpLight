"""TEMP CI diagnostics (M17 PR #101): failure lines of the captured test
console log as annotations.

Not for merge: deleted before the squash merge, together with the
temporary ci-cd.yml change. This is the reliable source when the test
host crashes mid-run and the TRX files report zero results.
"""
import re

PATTERNS = [
    r"^\s*failed\s",
    r"error message",
    r"exception",
    r"stack trace",
    r"at erp\.",
    r"^Test Run ",
    r"^Finished:",
    r"^\s*Failed\b",
    r"errors? occurred",
    r"test host",
    r"crashed",
    r"abnormal exit",
    r"exit code",
]


def esc(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


hits = []
try:
    with open("test-diag.log", "r", errors="replace") as handle:
        for line in handle:
            stripped = line.rstrip("\n")
            if any(re.search(pattern, stripped, re.IGNORECASE) for pattern in PATTERNS):
                hits.append(stripped)
except FileNotFoundError:
    print("::warning::test-diag.log not found")

for hit in hits[:40]:
    print("::error::" + esc(hit[:900]))
if len(hits) > 40:
    print("::warning::" + esc("%d more diagnostic hits suppressed" % (len(hits) - 40)))
if not hits:
    print("::warning::no failure lines found in test-diag.log")
