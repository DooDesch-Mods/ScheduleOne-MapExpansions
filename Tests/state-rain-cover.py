"""
In-game check: the roof a world state adds keeps the rain out and muffles its sound (MapExpansions
World/WeatherCover.cs, state areas and the sound blend).
Uses a finished Based expansion as the host; the game's own rain mask knows nothing of its roof.

Drives a running test slot over the ScheduleMCP bridge (Workspace/tools/bridge/s1.py). Needs Debug builds of
MapExpansions (`mxtp`, `mxcover`) and Based (`baseddiag phase`) in the slot. Leaves the weather on heavy rain. Prints one
PASS or FAIL line per check and exits 0 only when all pass.

    --site sweatshop   Based's Sweatshop wing: area checks, the sound grid over the wing, the roof probe (default)
    --site motelroom   the Motel Room: one point under the annex roof, one under the porch overhang, one under the
                       back-room roof, each with the world state area, the roof, the rain off, the sound and an
                       open-sky probe above it
    --areas LIST       motelroom only: comma list of annex, porch, backroom (default all three)
    --points LIST      "x,y,z;x,y,z": check these points instead of the site's presets. Each gets the world state area,
                       roof and rain-off checks and the muffled-sound check; no probe above it.
    --enter / --no-enter
                       complete the expansion through `baseddiag phase` first (default for sweatshop). The motel's stage
                       runner enters the stages itself, so the default there is --no-enter: annex and porch need the
                       annex complete, backroom needs the back room complete.

    python Tests/state-rain-cover.py --slot mptest [--shots DIR]
    python Tests/state-rain-cover.py --slot mptest --site motelroom --areas annex,porch
    python Tests/state-rain-cover.py --slot mptest --points "-70.9,0.85,78.3;-66.8,0.8,78.5"
"""
import argparse
import os
import re
import shutil
import sys
import time


def _bridge():
    folder = os.path.dirname(os.path.abspath(__file__))
    for _ in range(6):
        candidate = os.path.join(folder, "Workspace", "tools", "bridge")
        if os.path.isfile(os.path.join(candidate, "s1.py")):
            return candidate
        folder = os.path.dirname(folder)
    raise SystemExit("[state-rain-cover] Workspace/tools/bridge/s1.py not found above " + os.path.dirname(os.path.abspath(__file__)))


sys.path.insert(0, _bridge())
from s1 import Game  # noqa: E402

# Sweatshop: inside the new wing, beside navigation probe 2, and above its roof.
INSIDE = "-57.5 0 140"
ABOVE = "-57.5 9 140"
# The wing's cover rectangle is x -66..-54, z 135..146.
GRID_X = (-64, -61, -58, -55.5)
GRID_Z = (136.5, 139.5, 142.5, 145)

# Motel Room points, from Content/MotelRoom/MotelAnnex.cs and MotelBackRoom.cs. y is the floor (0.72) plus a hand.
# annex: inner faces x -73.89..-67.893, z 75.94..80.69, ceiling 3.52, under the copied unit's roof.
# porch: the deck x -68.13..-65.53, z 75.58..81.30, under the motel's eave on the annex's east side.
# backroom: inner faces x -80.893..-74.24, z 81.66..86.66, ceiling 3.30, under the flat roof cut from the neighbour unit.
# Each point's above probe stands 9 m over the same x, z, higher than the motel's ridge (6 m).
MOTEL = {
    "annex": {"inside": (-70.9, 0.85, 78.3), "phase": "annex:complete", "sound": True},
    "porch": {"inside": (-66.8, 0.8, 78.5), "phase": "annex:complete", "sound": False},
    "backroom": {"inside": (-77.6, 0.85, 84.1), "phase": "backroom:complete", "sound": True},
}


class Run:
    def __init__(self, slot):
        for stream in (sys.stdout, sys.stderr):
            stream.reconfigure(encoding="utf-8", errors="replace")
        self.g = Game(slot)
        self.results = []

    def check(self, name, ok, detail=""):
        verdict = "PASS" if ok else "FAIL"
        self.results.append((name, verdict, detail))
        print("%s %s%s" % (verdict, name, (": " + str(detail)) if detail != "" else ""), flush=True)
        return ok

    def summary(self):
        failed = [r for r in self.results if r[1] != "PASS"]
        print("%s state-rain-cover: %d checks, %d failed" % ("FAIL" if failed else "PASS", len(self.results), len(failed)), flush=True)
        return 1 if failed else 0

    def mark(self):
        path = self.g.log_path()
        return (path, os.path.getsize(path) if path else 0)

    def lines(self, mark):
        path, offset = mark
        now = self.g.log_path()
        if now != path:
            offset = 0
        if not now:
            print("INFO no game log to read the command's answer from", flush=True)
            return []
        with open(now, "rb") as handle:
            handle.seek(offset)
            return handle.read().decode("utf-8", errors="replace").splitlines()

    def cmd(self, command, wait=0.6):
        mark = self.mark()
        self.g.call("run_console_command", {"command": command, "capture": False})
        time.sleep(wait + 0.4)
        return self.lines(mark)

    def cover(self):
        line = next((l for l in self.cmd("mxcover", wait=0.4) if "weather cover:" in l and " at (" in l), "")
        if not line:
            print("INFO mxcover answered no 'weather cover:' line", flush=True)
        return line

    def shot(self, folder, name):
        if not folder:
            return
        try:
            path = self.g.shot()
            if not path or not os.path.isfile(path):
                print("INFO screenshot %s: the game returned no file (%s)" % (name, path), flush=True)
                return
            shutil.copyfile(path, os.path.join(folder, name))
            print("INFO screenshot %s from %s" % (name, path), flush=True)
        except Exception as e:  # noqa: BLE001 - a missing picture is reported, the checks go on
            print("INFO screenshot %s failed: %s" % (name, e), flush=True)

    def enter(self, command, label):
        log = self.cmd(command, wait=4.0)
        return self.check("expansion complete (%s)" % label, any("construction moved to complete" in l for l in log),
                          "" if any("construction moved to complete" in l for l in log) else "no 'construction moved to complete' line after: " + command)

    def point(self, name, point, sound_check, above, shots):
        """Area, roof and rain checks at one point, the muffled-sound check, and the open-sky probe over it."""
        x, y, z = point
        self.cmd("mxtp %s %s %s" % (x, y, z), wait=3.0)
        line = self.cover()
        self.check("%s: a world state area" % name, "in a world state area" in line, line[-200:])
        self.check("%s: under a roof" % name, roofed(line), line[-200:] if not roofed(line) else "")
        self.check("%s: rain off around the camera" % name, "camera effects off" in line, line[-200:] if "camera effects off" not in line else "")
        self.shot(shots, "rain-%s.png" % name)
        if sound_check:
            # The muffled rain: the game's enclosure blend follows the covered spot and the rain is quieter than unmuffled.
            self.cmd("mxcover sound off", wait=0.5)
            off = sound(self.cover())
            self.cmd("mxcover sound on", wait=0.5)
            on = sound(self.cover())
            self.check("%s: the game's enclosure blend follows the roof" % name, on["game"] is not None and on["game"] > 0.9, on)
            self.check("%s: the rain is quieter than unmuffled" % name,
                       on["volume"] is not None and off["volume"] is not None and on["volume"] < off["volume"] * 0.8,
                       "volume %s muffled, %s unmuffled" % (on["volume"], off["volume"]))
        if above:
            self.cmd("mxtp %s %s %s" % (x, above, z), wait=2.5)
            line = self.cover()
            self.check("%s: above the roof, open sky" % name, not roofed(line) and ", open sky;" in line, line[-200:])
            self.check("%s: above the roof, rain on" % name, "camera effects on" in line, line[-200:] if "camera effects on" not in line else "")
            s = sound(line)
            self.check("%s: above the roof, the rain sounds as outside" % name, s["game"] is not None and s["game"] < 0.1, s)


def parse_points(text):
    """The points of "x,y,z;x,y,z" as float triples; a malformed entry stops the run with a message naming it."""
    points = []
    for part in text.split(";"):
        if not part.strip():
            continue
        try:
            x, y, z = (float(v) for v in part.split(","))
        except ValueError:
            raise SystemExit('[state-rain-cover] --points entry "%s" is not x,y,z' % part)
        points.append((x, y, z))
    if not points:
        raise SystemExit("[state-rain-cover] --points holds no point")
    return points


def sweatshop(run, shots):
    run.enter("baseddiag phase complete", "sweatshop")
    run.cmd("setweather heavyrain", wait=2.0)
    run.cmd("settime 1200", wait=1.0)

    run.cmd("mxtp " + INSIDE, wait=3.0)
    line = run.cover()
    run.check("inside the wing: a world state area", "in a world state area" in line, line[-200:])
    run.check("inside the wing: under a roof", roofed(line), "")
    run.check("inside the wing: rain off around the camera", "camera effects off" in line, "")
    run.shot(shots, "rain-inside.png")

    # The sound: the game muffles the weather by its enclosure blend, from its own enclosure boxes only. A grid over the
    # wing finds the covered spots none of them reaches; there the rain played as outside before the fix.
    run.cmd("mxcover enclosures", wait=0.5)
    run.cmd("mxcover sound off", wait=0.5)
    bare = []
    for x in GRID_X:
        for z in GRID_Z:
            run.cmd("mxtp %s 0 %s" % (x, z), wait=2.5)
            line = run.cover()
            s = sound(line)
            covered = "in a world state area" in line and roofed(line)
            print("INFO %s %s: %s, %s" % (x, z, "covered" if covered else "not covered", s), flush=True)
            if covered and s["own"] is not None and s["own"] < 0.1:
                bare.append((x, z, s))
    run.check("muffling off: covered spots in the wing without a game enclosure", len(bare) > 0,
              "%d spots: %s" % (len(bare), [(x, z) for x, z, _ in bare]))
    run.cmd("mxcover sound on", wait=0.5)
    for x, z, off in bare[:3]:
        run.cmd("mxtp %s 0 %s" % (x, z), wait=2.5)
        on = sound(run.cover())
        run.check("%s %s: the game's enclosure blend follows the roof" % (x, z), on["game"] is not None and on["game"] > 0.9, on)
        run.check("%s %s: the rain is quieter than unmuffled" % (x, z),
                  on["volume"] is not None and off["volume"] is not None and on["volume"] < off["volume"] * 0.8,
                  "volume %s muffled, %s unmuffled" % (on["volume"], off["volume"]))

    run.cmd("mxtp " + ABOVE, wait=2.5)
    line = run.cover()
    run.check("above the roof: open sky", not roofed(line) and ", open sky;" in line, line[-200:])
    run.check("above the roof: rain on", "camera effects on" in line, "")
    above = sound(line)
    run.check("above the roof: the rain sounds as outside", above["game"] is not None and above["game"] < 0.1, above)


def motelroom(run, areas, enter, shots):
    if enter:
        for phase in dict.fromkeys(MOTEL[a]["phase"] for a in areas):
            run.enter("baseddiag site=motelroom phase " + phase, phase)
    run.cmd("setweather heavyrain", wait=2.0)
    run.cmd("settime 1200", wait=1.0)
    for area in areas:
        spec = MOTEL[area]
        run.point(area, spec["inside"], spec["sound"], 9, shots)


def roofed(line):
    """Whether the camera spot itself is under a roof; the entity query count later in the line says "under a roof" too."""
    return ", under a roof;" in line


def sound(line):
    """The sound part of an mxcover line: our blend, the game's enclosure blend and the rain's volume."""
    def number(pattern):
        m = re.search(pattern, line)
        return float(m.group(1)) if m else None
    return {"ours": number(r"sound blend ([0-9.]+)"),
            "game": number(r"game enclosure blend ([0-9.]+)"),
            "own": number(r"its own enclosures ([0-9.]+)"),
            "volume": number(r"rain volume ([0-9.]+)")}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--slot", default="mptest")
    ap.add_argument("--shots", default="")
    ap.add_argument("--site", choices=("sweatshop", "motelroom"), default="sweatshop")
    ap.add_argument("--areas", default=",".join(MOTEL), help="motelroom: comma list of " + ", ".join(MOTEL))
    ap.add_argument("--points", default="", help='"x,y,z;x,y,z": check these points instead of the site presets')
    ap.add_argument("--enter", dest="enter", action="store_true", default=None, help="complete the expansion first")
    ap.add_argument("--no-enter", dest="enter", action="store_false", help="the expansion is complete already")
    args = ap.parse_args()
    areas = [a.strip() for a in args.areas.split(",") if a.strip()]
    unknown = [a for a in areas if a not in MOTEL]
    if unknown:
        raise SystemExit("[state-rain-cover] unknown area %s, known: %s" % (", ".join(unknown), ", ".join(MOTEL)))
    points = parse_points(args.points) if args.points else None
    enter = args.enter if args.enter is not None else (args.site == "sweatshop" and points is None)

    run = Run(args.slot)
    if args.shots:
        os.makedirs(args.shots, exist_ok=True)

    if points:
        if enter:
            run.enter("baseddiag phase complete" if args.site == "sweatshop" else "baseddiag site=motelroom phase annex:complete", args.site)
        run.cmd("setweather heavyrain", wait=2.0)
        run.cmd("settime 1200", wait=1.0)
        for i, point in enumerate(points, 1):
            run.point("point %d (%s, %s, %s)" % ((i,) + point), point, True, None, args.shots)
    elif args.site == "motelroom":
        motelroom(run, areas, enter, args.shots)
    else:
        sweatshop(run, args.shots)
    return run.summary()


if __name__ == "__main__":
    sys.exit(main())
