#!/usr/bin/env python3
"""TEMP CI diagnostics (M17 PR1): surface the interesting parts of the
captured test log as annotations: error-ish lines, per-project summaries
and the tail of the log."""
import re
import sys

ERR_RE = re.compile(
    r"(?i)(^\s*failed\s|error message|exception|crash|killed|fatal|"
    r"out of memory|test host|failed!|passed!|skipped!|abort|"
    r"stack trace|at erp\.)")
SUMMARY_RE = re.compile(r"(Finished:|Passed!|Failed!|Skipped!|Test Run )")


def chunked(title, text, chunk=1200, max_chunks=3):
    safe = text.replace("%", "%25").replace("\r", "%0D")
    lines = safe.split("\n")
    chunks = []
    current = []
    size = 0
    for line in lines:
        encoded = line.replace("\n", "%0A")
        if size + len(encoded) + 1 > chunk and current:
            chunks.append("%0A".join(current))
            current = []
            size = 0
            if len(chunks) >= max_chunks:
                break
        current.append(encoded)
        size += len(encoded) + 1
    if current and len(chunks) < max_chunks:
        chunks.append("%0A".join(current))
    for index, body in enumerate(chunks, start=1):
        print("::error title=%s %d/%d::%s" % (title, index, len(chunks), body))


def main():
    if len(sys.argv) < 2:
        print("::error title=DIAG::usage: diag-tail.py <logfile>")
        return
    data = open(sys.argv[1], "rb").read().decode("utf-8", "replace")
    lines = data.split("\n")
    print("::warning title=TEST LOG SIZE::%d bytes, %d lines captured" % (len(data), len(lines)))

    # Report A: error-ish lines across the whole log.
    errors = [line for line in lines if ERR_RE.search(line)][:120]
    chunked("LOG ERRORS", "\n".join(errors), max_chunks=5)

    # Report B: project summary lines across the whole log.
    summaries = [line for line in lines if SUMMARY_RE.search(line)][:40]
    chunked("LOG SUMMARIES", "\n".join(summaries), max_chunks=2)

    # Report C: the tail of the log.
    chunked("LOG TAIL", data[-2600:], max_chunks=2)


if __name__ == "__main__":
    main()
