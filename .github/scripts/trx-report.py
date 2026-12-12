"""Temporary CI diagnostics (M16 PR 5/5): parse the TRX test results and
emit one ::error annotation per failed test so the failed assertions are
readable anonymously on the job page. This file and the workflow change
that calls it are reverted before the merge."""
import glob
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def text_of(node):
    return (node.text or "") if node is not None else ""


def main():
    failed = 0
    for path in glob.glob("**/test-results.trx", recursive=True):
        try:
            root = ET.parse(path).getroot()
        except ET.ParseError as error:
            print("::error title=FAILED TEST::malformed TRX {} ({})".format(path, error))
            continue
        for result in root.findall(".//t:UnitTestResult", NS):
            if result.get("outcome") != "Failed":
                continue
            failed += 1
            name = result.get("testName", "unknown test")
            message = text_of(result.find("t:Output/t:ErrorInfo/t:Message", NS))
            stack = text_of(result.find("t:Output/t:ErrorInfo/t:StackTrace", NS))
            if not message:
                message = text_of(result.find("t:Output/t:Message", NS))
            detail = "{} | {} | {}".format(name, message.strip(), stack.strip()[:800])
            detail = detail.replace("%", "%25")
            print("::error title=FAILED TEST::{}".format(
                detail.replace("\r", " ").replace("\n", " ")))
    if failed == 0:
        print("::error title=FAILED TEST::no failed UnitTestResult entries in the TRX files")


if __name__ == "__main__":
    main()
