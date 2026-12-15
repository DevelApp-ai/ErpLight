import re

BLOCK_START = re.compile(r"^\s*Failed [A-Za-z0-9_.]+\s*\[")
BLOCK_END = re.compile(r"^\s*(Passed|Skipped)\s+[A-Za-z0-9_.]+\s*\[|^Total tests:|^Failed!|^Passed!|^Skipped!|^Test Run |^X ")


def esc(text):
    return text.replace("%", "%25").replace("\r", "").replace(chr(10), "%0A")


try:
    with open("test-diag.log", "r", errors="replace") as handle:
        lines = handle.read().splitlines()
except OSError:
    print("::error title=TEMP-DIAG::test-diag.log not found")
    raise SystemExit(0)

blocks = []
current = None
for line in lines:
    if BLOCK_START.match(line):
        if current is not None:
            blocks.append(current)
        current = [line]
    elif current is not None:
        if BLOCK_END.match(line):
            blocks.append(current)
            current = None
        else:
            current.append(line)
if current is not None:
    blocks.append(current)

if blocks:
    for block in blocks[:10]:
        body = esc(chr(10).join(l[:180] for l in block[:24]))
        print("::error title=FAILED BLOCK::" + body)
else:
    summary = [l for l in lines if re.match(r"^(Total tests:|     Failed:|Failed!|Passed!|Skipped!|Test Run)", l)]
    if summary:
        print("::error title=TEMP-DIAG SUMMARY::" + esc(chr(10).join(summary[:12])))
    else:
        tail = lines[-80:] if len(lines) > 80 else lines
        print("::error title=TEMP-DIAG TAIL::" + esc(chr(10).join(l[:180] for l in tail)))
