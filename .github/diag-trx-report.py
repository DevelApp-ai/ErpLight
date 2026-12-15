import glob
import xml.etree.ElementTree as ET

NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def esc(text):
    return text.replace("%", "%25").replace("\r", "").replace(chr(10), "%0A")


found = 0
for path in sorted(glob.glob("**/test-results.trx", recursive=True)):
    try:
        tree = ET.parse(path)
    except Exception as ex:
        print("::error title=TEMP-DIAG::TRX parse failed for " + path + ": " + esc(str(ex)))
        continue
    for result in tree.getroot().iter(NS + "UnitTestResult"):
        if result.get("outcome") != "Failed":
            continue
        found += 1
        name = result.get("testName", "?")
        output = result.find(NS + "Output")
        error = output.find(NS + "ErrorInfo") if output is not None else None
        message = ""
        stack = ""
        if error is not None:
            msg = error.find(NS + "Message")
            if msg is not None and msg.text:
                message = msg.text
            stk = error.find(NS + "StackTrace")
            if stk is not None and stk.text:
                stack = stk.text
        lines = ["FAILED: " + name]
        if message:
            lines.append("Error Message: " + message.strip())
        if stack:
            for line in stack.strip().splitlines():
                lines.append("  " + line.strip())
        body = esc(chr(10).join(lines[:24]))
        print("::error title=FAILED TEST::" + body)

if found == 0:
    print("::error title=TEMP-DIAG::No failed UnitTestResult entries found in any TRX file")
