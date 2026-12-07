"""
In-game check: a copy's `Cuts` take the given boxes out of its drawn parts (MapExpansions Api/ShopDefinitions.cs
CopyDefinition.Cuts, World/MainCopies.cs, World/MeshCarver.cs).

Uses Based's Motel Room annex as the host: its last state copies the motel room's unit, the motel's end cap and the
room's interior one unit further south and cuts out what would stand in Donna's office and in the breakthrough. Needs
Debug builds of MapExpansions, Based and the ScheduleMCP bridge in the slot, with a loaded save.

The test sets a stage without the copies (`annex:annex-foundation`), applies the state with
`baseddiag site=motelroom phase annex:complete`, then reads the copies lines of the
log: every copy with cuts reports how many triangles of how many parts the cuts took, and nothing may report a failed
cut or a cut that reaches no drawn part. Last, every cut copy must still draw.

    python _wt-MapExpansions-copycut/Tests/copy-cuts.py [--slot mptest] [--timeout 90]
"""
import argparse
import json
import os
import re
import sys
import time


def _bridge():
    folder = os.path.dirname(os.path.abspath(__file__))
    for _ in range(6):
        candidate = os.path.join(folder, "Workspace", "tools", "bridge")
        if os.path.isfile(os.path.join(candidate, "s1.py")):
            return candidate
        folder = os.path.dirname(folder)
    raise SystemExit("[copy-cuts] Workspace/tools/bridge/s1.py not found above " + os.path.dirname(os.path.abspath(__file__)))


BRIDGE = _bridge()
sys.path.insert(0, BRIDGE)
from s1 import Game  # noqa: E402

EXPANSION = "based_motel_annex"
BEFORE = "baseddiag site=motelroom phase annex:annex-foundation"
COMMAND = "baseddiag site=motelroom phase annex:complete"
# Copy id -> number of cuts the Based definition gives it (Based Content/MotelRoom/MotelAnnex.cs, UnitCopies).
EXPECTED = {"annex-unit": 2, "annex-end": 1, "annex-interior": 1}
# The templates of the cut copies, as their copies are named under the expansion's Copies root.
TEMPLATES = ("Motel_Unit1", "Motel_Side_Left", "Interior")
CUT_LINE = re.compile(r"copies: '%s' .*copy '([\w-]+)': (\d+) cuts? took (\d+) triangles out of (\d+) parts" % EXPANSION)
BAD_LINE = re.compile(r"cutting '[^']*' failed|reaches no drawn part|parts drawn from a static batch are not cut")


class Run:
    def __init__(self, slot):
        for stream in (sys.stdout, sys.stderr):
            stream.reconfigure(encoding="utf-8", errors="replace")
        self.g = Game(slot)
        self.results = []

    def check(self, name, ok, detail=""):
        self.results.append((name, "PASS" if ok else "FAIL", detail))
        print("%s  %s%s" % ("PASS" if ok else "FAIL", name, ("  - " + str(detail)) if detail else ""), flush=True)
        return ok

    def summary(self):
        failed = [r for r in self.results if r[1] != "PASS"]
        print("\n===== %d PASS, %d FAIL" % (len(self.results) - len(failed), len(failed)))
        for name, verdict, detail in failed:
            print("%s  %s  - %s" % (verdict, name, detail))
        return 1 if failed else 0


def read_from(path, offset):
    with open(path, "rb") as f:
        f.seek(offset)
        return f.read().decode("utf-8", errors="replace").splitlines()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--slot", default="mptest")
    parser.add_argument("--timeout", type=float, default=90.0, help="seconds to wait for the cut lines")
    args = parser.parse_args()
    run = Run(args.slot)

    # Latest.log is the running game's log; the dated files under Logs/ can carry clock times older than it.
    log = os.path.join(run.g.root, "MelonLoader", "Latest.log")
    if not log or not os.path.isfile(log):
        print("[copy-cuts] no log file for slot %s (%s)" % (args.slot, log), flush=True)
        return 2
    # Copies a state shares with the one before stay as they are; the test starts from a stage without them.
    answer = run.g.run(BEFORE, until="construction moved to", max_wait_ms=30000)
    if not answer.get("ok"):
        print("[copy-cuts] %s: the bridge answered %s" % (BEFORE, json.dumps(answer)[:300]), flush=True)
    time.sleep(5)
    offset = os.path.getsize(log)
    answer = run.g.run(COMMAND, max_wait_ms=20000)
    if not answer.get("ok"):
        print("[copy-cuts] %s: the bridge answered %s" % (COMMAND, json.dumps(answer)[:300]), flush=True)

    # The state builds over several frames after the command returns; wait for the last cut copy's line.
    deadline = time.time() + args.timeout
    lines = []
    while time.time() < deadline:
        lines = read_from(log, offset)
        if any("copy 'annex-interior'" in l and "took" in l for l in lines):
            break
        time.sleep(1)

    found = {}
    for line in lines:
        m = CUT_LINE.search(line)
        if m:
            found[m.group(1)] = (int(m.group(2)), int(m.group(3)), int(m.group(4)))
    for copy, cuts in EXPECTED.items():
        got = found.get(copy)
        run.check("%s cuts" % copy, got is not None and got[0] == cuts and got[1] > 0 and got[2] > 0,
                  "%d cuts took %d triangles out of %d parts" % got if got else "no cut line in the log")
    bad = [l.strip()[-220:] for l in lines if BAD_LINE.search(l)]
    run.check("no failed cut", not bad, "; ".join(bad[:3]) if bad else "")

    # A cut overwrites triangles in place and keeps the mesh's bounds, so the bounds say nothing about the cut; a failed
    # cut switches its renderer off instead, so every cut template must still draw.
    answer = run.g.call("find_world_objects", {"kind": "renderer", "under": "MapExpansions." + EXPANSION,
                                               "limit": 400}, timeout_ms=30000)
    objects = (answer.get("result") or {}).get("objects") or []
    for template in TEMPLATES:
        drawn = [o for o in objects if "/Copies/%s" % template in o.get("path", "") and o.get("enabled")]
        run.check("%s still drawn" % template, bool(drawn), "%d drawn parts" % len(drawn))
    return run.summary()


if __name__ == "__main__":
    sys.exit(main())
