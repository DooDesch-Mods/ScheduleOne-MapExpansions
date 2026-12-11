"""
A copied building's for-sale sign keeps its board and its texts together.

The Serena Flats laundromat's sign has a batched board that cannot follow the sign's transform. The texts are
expected to stay at the height of the template's sign, not to drop to the copy's floor under the board.

Usage: python tests/sign-batched.py [--slot mptest4]   (the game runs with the Serena Flats save loaded)
"""
import json
import re
import subprocess
import sys

S1 = r"F:\Projects\Mods\Schedule1\Workspace\tools\bridge\s1.py"
SLOT = sys.argv[sys.argv.index("--slot") + 1] if "--slot" in sys.argv else "mptest4"
LOG = r"F:\Projects\Mods\Schedule1\_MPTest4\Schedule I\MelonLoader\Latest.log"
results = []


def s1(*args):
    p = subprocess.run(["python", S1, "--slot", SLOT, *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    return (p.stdout or "") + (p.stderr or "")


def check(name, ok, detail):
    results.append(ok)
    print("%s  %s - %s" % ("PASS" if ok else "FAIL", name, detail))


log = open(LOG, encoding="utf-8", errors="replace").read()
line = re.findall(r"properties: 'serenaflatslaundromat' for-sale sign has \d+ batched renderer\(s\) that cannot move[^\n]*", log)
check("the batched sign is left where it is", bool(line), line[-1] if line else "no 'keeps the template's height' line")
moved = re.findall(r"properties: 'serenaflatslaundromat' for-sale sign moved by[^\n]*", log)
check("the sign is not dropped to the floor", not moved, moved[-1] if moved else "no 'moved by' line")

objs = json.loads(s1("find", "Name", "--under", "Serena Flats Laundromat", "-n", "10")).get("objects", [])
live = [o for o in objs if o.get("active") and "Property Templates" not in o["path"]]
y = live[0]["position"][1] if live else None
check("the sign's name text hangs at window height", y is not None and 1.45 <= y <= 1.85, "name text at y %s" % y)

print("RESULT:", "PASS" if all(results) else "FAIL")
sys.exit(0 if all(results) else 1)
