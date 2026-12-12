"""TEMP CI diagnostics (M17 PR #101, round 4): failed-test blocks of the
captured test console log as annotations.

Not for merge: deleted before the squash merge. Emits ONLY the failed
test blocks (xUnit header ends in "[time]"), the run summaries and the
raw tail, so all failures fit within GitHub's annotation display limit.
"""
import re

SUMMARY_PATTERNS = [
    r"^Test Run (Failed|Successful|Aborted)",
    r"^Failed! ",
    r"^Passed! ",
]


def esc(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


with open("test-diag.log", "r", errors="replace") as handle:
    lines = [line.rstrip("\n") for line in handle]

blocks = []
for index, line in enumerate(lines):
    stripped = line.strip()
    # One contiguous block per failed test: the xUnit header ends with
    # "[12 ms]"; unrelated "Failed to ..." console lines do not.
    if re.match(r"^Failed [A-Za-z0-9_.]+\[", stripped):
        block = [stripped[:250]]
        for follow in lines[index + 1 : index + 13]:
            follow = follow.rstrip()
            if follow == "":
                break
            block.append(follow[:250])
        blocks.append(" | ".join(block[:10]))
    elif any(re.match(pattern, stripped) for pattern in SUMMARY_PATTERNS):
        blocks.append(stripped[:600])

# The raw tail catches anything the patterns missed.
tail = lines[-40:]
if tail:
    blocks.append("RAW TAIL: " + " | ".join(part.strip()[:180] for part in tail))

for block in blocks[:20]:
    print("::error::" + esc(block[:1000]))
if len(blocks) > 20:
    print("::warning::" + esc("%d more diagnostic blocks suppressed" % (len(blocks) - 20)))
if not blocks:
    print("::warning::no failure blocks found in test-diag.log")
