"""
Every active opening hours board in a copied map shows its hours text.

A copy that lost the text component leaves the sign's "Name" mesh empty (bounds of size 0).
Needs a running slot with a save loaded and an expansion with a source map (Serena Flats).
Usage: python Tests/hours-sign-text.py [--slot mptest4]
"""
import json
import subprocess
import sys

S1 = r"F:\Projects\Mods\Schedule1\Workspace\tools\bridge\s1.py"
SLOT = sys.argv[sys.argv.index("--slot") + 1] if "--slot" in sys.argv else "mptest4"

p = subprocess.run(["python", S1, "--slot", SLOT, "find", "Name", "--under", "OpeningHoursSign", "--kind", "renderer", "-n", "300"],
                   capture_output=True, text=True, encoding="utf-8", errors="replace")
data = json.loads(p.stdout)
signs = [o for o in data["objects"] if o["active"] and o["path"].startswith("MapExpansions.")]
empty = [o["path"] for o in signs if max(o["bounds"]["size"]) <= 0.001]
for o in signs:
    print("%s  %s size=%s" % ("FAIL" if o["path"] in empty else "PASS", o["path"], o["bounds"]["size"]))
ok = len(signs) > 0 and not empty
print("copied signs found: %d, empty: %d" % (len(signs), len(empty)))
print("RESULT:", "PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
