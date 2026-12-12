"""TEMP CI diagnostics (M17 PR #101, round 3): structured failure blocks of
the captured test console log as annotations.

Not for merge: deleted before the squash merge. Emits each failed-test
block (header + error message + first stack frames), the run summaries,
and the raw tail of the log so nothing hides behind truncation.
"""
import re

SUMMARY_PATTERNS = [
    r"Test Run (Failed|Successful|Aborted)",
    r"^Failed! ",
    r"^Passed! ",
    r"error\(s\) occurred",
    r"exit code",
    r"test host",
    r"crashed",
    r"aborted",
    r"Data collection",
    r"coverage",
]


def esc(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


with open("test-diag.log", "r", errors="replace") as handle:
    lines = [line.rstrip("\n") for line in handle]

blocks = []
for index, line in enumerate(lines):
    stripped = line.strip()
    # One contiguous block per failed test: xUnit prints
    # "Failed Full.Name [12 ms]" (space before the bracket).
    if re.match(r"^Failed\s+\S+", stripped):
        block = [stripped[:250]]
        for follow in lines[index + 1 : index + 13]:
            follow = follow.rstrip()
            if follow == "":
                break
            block.append(follow[:250])
        blocks.append(" | ".join(block[:10]))
    elif any(re.search(pattern, stripped, re.IGNORECASE) for pattern in SUMMARY_PATTERNS):
        blocks.append(stripped[:800])

# The raw tail catches anything the patterns missed, including the
# vstest failure summaries.
tail = lines[-40:]
if tail:
    blocks.append("RAW TAIL: " + " | ".join(part.strip()[:200] for part in tail))

for block in blocks[:35]:
    print("::error::" + esc(block[:1000]))
if len(blocks) > 35:
    print("::warning::" + esc("%d more diagnostic blocks suppressed" % (len(blocks) - 35)))
if not blocks:
    print("::warning::no failure blocks found in test-diag.log")
