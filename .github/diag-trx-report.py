"""TEMP CI diagnostics (M17 PR #101): per-TRX counters as annotations.

Not for merge: deleted before the squash merge, together with the
temporary ci-cd.yml change. TRX files can report zero results when the
test host crashes mid-run, so the captured console log (diag-tail.py)
is the reliable source.
"""
import glob
import xml.etree.ElementTree as ET


def esc(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


files = sorted(glob.glob("**/*.trx", recursive=True))
if not files:
    print("::warning::No TRX files produced by the test run")
else:
    for path in files:
        try:
            root = ET.parse(path).getroot()
        except Exception as error:
            print("::warning::" + esc("TRX %s unreadable: %s" % (path, error)))
            continue
        counters = root.find(".//Counters")
        if counters is None:
            print("::warning::" + esc("TRX %s has no Counters" % path))
            continue
        passed = counters.get("passed", "?")
        failed = counters.get("failed", "?")
        total = counters.get("total", "?")
        message = "TRX %s: passed=%s failed=%s total=%s" % (path, passed, failed, total)
        if failed not in ("0", "?"):
            print("::error::" + esc(message))
        else:
            print("::warning::" + esc(message))
