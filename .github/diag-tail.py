"""TEMP CI diagnostics (M17 PR #101, round 2): structured failure blocks of
the captured test console log as annotations.

Not for merge: deleted before the squash merge. This time failed-test
blocks are extracted as contiguous blocks (header + error message + first
stack frames), so nothing hides behind the 10-annotation page truncation:
each failure arrives as one dense annotation.
"""
import re

PATTERNS = [
    r"Test Run ",
    r"^Failed! ",
    r"error\(s\) occurred",
    r"exit code",
    r"test host",
    r"crashed",
    r"abnormal",
]


def esc(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


blocks = []
with open("test-diag.log", "r", errors="replace") as handle:
    lines = [line.rstrip("\n") for line in handle]

for index, line in enumerate(lines):
    stripped = line.strip()
    # One contiguous block per failed test: header, error message, stack.
    if re.match(r"^Failed \S+\[", stripped):
        block = [stripped]
        for follow in lines[index + 1 : index + 13]:
            follow = follow.rstrip()
            if follow == "":
                break
            block.append(follow[:300])
        blocks.append(" | ".join(block[:9]))
    elif any(re.search(pattern, stripped, re.IGNORECASE) for pattern in PATTERNS):
        blocks.append(stripped[:900])

for block in blocks[:35]:
    print("::error::" + esc(block[:3000]))
if len(blocks) > 35:
    print("::warning::" + esc("%d more diagnostic blocks suppressed" % (len(blocks) - 35)))
if not blocks:
    print("::warning::no failure blocks found in test-diag.log")
