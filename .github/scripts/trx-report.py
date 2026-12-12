#!/usr/bin/env python3
"""TEMP CI diagnostics (M17 PR1): parse TRX test results and emit one
error annotation per failed test so the checks view names the failure."""
import glob
import xml.etree.ElementTree as ET

MAX_DETAIL = 800


def main():
    failed = 0
    for path in sorted(glob.glob("**/test-results.trx", recursive=True)):
        try:
            tree = ET.parse(path)
        except ET.ParseError:
            continue
        for result in tree.iter("UnitTestResult"):
            if result.get("outcome") != "Failed":
                continue
            failed += 1
            name = result.get("testName", "unknown test")
            message = None
            stack = None
            output = result.find("Output")
            if output is not None:
                error = output.find("ErrorInfo")
                if error is not None:
                    node = error.find("Message")
                    if node is not None and node.text:
                        message = node.text.strip()
                    node = error.find("StackTrace")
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
    if failed == 0:
        print("::warning::TRX parsed, no failed tests found")


if __name__ == "__main__":
    main()
