import pathlib
import sys
import xml.etree.ElementTree as ET

SPACE = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
PER_ANNOTATION = 6


def place(trace):
    return next((line.rsplit("/", 1)[-1].rsplit("\\", 1)[-1] for line in trace.splitlines() if ":line " in line), "")


failures = []
for report in pathlib.Path(sys.argv[1]).glob("*.trx"):
    for result in ET.parse(report).iter(f"{SPACE}UnitTestResult"):
        if result.get("outcome") == "Failed":
            message = result.findtext(f".//{SPACE}Message") or ""
            trace = result.findtext(f".//{SPACE}StackTrace") or ""
            failures.append(f"{result.get('testName')}: {message[:900]} | {place(trace)}")

for sequence in pathlib.Path(sys.argv[1]).rglob("Sequence_*.xml"):
    for test in ET.parse(sequence).iter("Test"):
        if test.get("Completed") == "False":
            failures.append(f"{test.get('DisplayName') or test.get('Name')}: never finished")

for i in range(0, len(failures), PER_ANNOTATION):
    text = "\n".join(failures[i:i + PER_ANNOTATION])
    print("::error title=Failed tests::" + text.replace("%", "%25").replace("\r", "").replace("\n", "%0A"))
