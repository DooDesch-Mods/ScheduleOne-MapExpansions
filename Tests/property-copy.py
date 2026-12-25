"""
Every copied property of the loaded expansions is built.

Reads the slot's MelonLoader log for "prepared N/M properties" and failed copies.
Needs a slot with a save loaded and an expansion that copies a property (Serena Flats).
Usage: python Tests/property-copy.py [--slot mptest4]
"""
import re
import sys
from pathlib import Path

ROOT = Path(r"F:\Projects\Mods\Schedule1")
SLOT = sys.argv[sys.argv.index("--slot") + 1] if "--slot" in sys.argv else "mptest4"
log_path = ROOT / ("_MPTest" + SLOT[len("mptest"):]) / "Schedule I" / "MelonLoader" / "Latest.log"

text = log_path.read_text(encoding="utf-8", errors="replace")
prepared = re.findall(r"properties: '([^']+)' prepared (\d+)/(\d+) properties", text)
failed = re.findall(r"properties: '[^']+' property '[^']+' failed: .+", text)
for expansion, made, wanted in prepared:
    print("%s  %s: %s/%s properties" % ("PASS" if made == wanted else "FAIL", expansion, made, wanted))
for line in failed:
    print("FAIL  " + line)
ok = bool(prepared) and not failed and all(made == wanted for _, made, wanted in prepared)
print("RESULT:", "PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
