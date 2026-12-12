#!/usr/bin/env python3
"""TEMP CI diagnostics (M17 PR1): parse TRX test results and emit one
error annotation per failed test plus a per-file summary so a missing
or partial test project is visible in the checks view."""
import glob
import xml.etree.ElementTree as ET

MAX_DETAIL = 800


def main():
    files = sorted(glob.glob("**/test-results.trx", recursive=True))
    print("::warning title=TRX DIAGNOSTICS::TRX files found: %d" % len(files))
    failed = 0
    for path in files:
        try:
            tree = ET.parse(path)
        except ET.ParseError as error:
            print("::error title=TRX UNREADABLE::%s: %s" % (path, error))
            continue

        total = 0
        passed = 0
        for result in tree.iter("UnitTestResult"):
            total += 1
            if result.get("outcome") == "Passed":
                passed += 1
        print(
            "::warning title=TRX DIAGNOSTICS::%s: results=%d passed=%d"
            % (path, total, passed))

        for result in tree.iter("UnitTestResult"):
            if result.get("outcome") != "Failed":
                continue
            failed += 1
            name = result.get("testName", "unknown test")
            message = None
            stack = None
            output = result.find("Output")
            if output is not None:
                error_info = output.find("ErrorInfo")
                if error_info is not None:
                    node = error_info.find("Message")
                    if node is not None and node.text:
                        message = node.text.strip()
                    node = error_info.find("StackTrace")
                    if node is not None and node.text:
                        stack = node.text.strip()
                if message is None:
                    node = output.find("StdOut")
                    if node is not None and node.text:
                        message = node.text.strip()
            if message is None:
                message = "see the TRX artifacts for details"
            detail = message + "\n" + stack if stack else message
            if len(detail) > MAX_DETAIL:
                detail = detail[:MAX_DETAIL]
            safe = detail.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
            print("::error title=FAILED TEST::" + name + "\n" + safe)
    print("::warning title=TRX DIAGNOSTICS::failed results: %d" % failed)


if __name__ == "__main__":
    main()
