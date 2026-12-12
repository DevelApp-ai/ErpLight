#!/usr/bin/env python3
"""TEMP CI diagnostics (M17 PR1): emit the tail of the captured test log
as a small number of error annotations so the actual failing command
output is visible in the checks view without log access."""
import sys

CHUNK = 1400
MAX_CHUNKS = 5


def main():
    if len(sys.argv) < 2:
        print("::error title=DIAG::usage: diag-tail.py <logfile>")
        return
    data = open(sys.argv[1], "rb").read().decode("utf-8", "replace")
    print("::warning title=TEST LOG SIZE::%d bytes captured" % len(data))
    tail = data[-CHUNK * MAX_CHUNKS:]
    safe = tail.replace("%", "%25").replace("\r", "%0D")
    lines = safe.split("\n")
    chunks = []
    current = []
    size = 0
    for line in lines:
        encoded = line.replace("\n", "%0A")
        if size + len(encoded) + 1 > CHUNK and current:
            chunks.append("%0A".join(current))
            current = []
            size = 0
            if len(chunks) >= MAX_CHUNKS:
                break
        current.append(encoded)
        size += len(encoded) + 1
    if current and len(chunks) < MAX_CHUNKS:
        chunks.append("%0A".join(current))
    for index, chunk in enumerate(chunks, start=1):
        print("::error title=TEST LOG TAIL %d/%d::%s" % (index, len(chunks), chunk))


if __name__ == "__main__":
    main()
