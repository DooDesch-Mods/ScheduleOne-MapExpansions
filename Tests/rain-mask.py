"""
In-game check: a world state's roofs are written into the game's rain mask, so the rain stops at the new roof also when
seen from outside the state's area (MapExpansions World/RainMask.cs, Based#156).
Host: Based's Sweatshop wing (world state 'based_ming_upper' complete). The game's baked mask holds the old
restaurant roof there (about -0.4 m); the wing's roof is at about 3 m.

Drives a running test slot over the ScheduleMCP bridge (Workspace/tools/bridge/s1.py). Needs Debug builds of
MapExpansions (`mxcover mask`) and Based (`baseddiag phase`). Leaves the weather on heavy rain and the wing complete.
Prints one PASS or FAIL line per check and exits 0 only when all pass.

Checks:
- the write: the log line of the write with its texel rectangle and count, and the read-back of a written texel
- the mask at points: wing raised to its roof, the game's CPU copy agrees, vanilla room and street untouched
- the rain seen from the vanilla room toward the wing: moving rain pixels between two frames in the wing, with the
  state's roofs out of the mask (`mxcover mask off`) and in it, the wing's windows left out; with the roofs, rain still
  moving behind those windows and over the street outside
- shots: the view from the vanilla room and from inside the wing are taken
- removal: `baseddiag phase none` copies the baked mask back (wing at its old height), `phase complete` writes again

    python Tests/rain-mask.py --slot mptest5 [--shots DIR] [--no-enter]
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
    raise SystemExit("[rain-mask] Workspace/tools/bridge/s1.py not found above " + os.path.dirname(os.path.abspath(__file__)))


sys.path.insert(0, _bridge())
from s1 import Game  # noqa: E402

try:
    from PIL import Image, ImageChops
except ImportError:  # the motion checks need Pillow; they report FAIL with the reason
    Image = None

OWNER = "based_ming_upper"
WING = (-55.0, 139.5)        # inside the new wing, under its roof; west of x -58 the old bay keeps its baked 3 m roof
VANILLA = (-63.0, 138.0)     # the vanilla upstairs room, baked roof 3.0 m
STREET = (-67.0, 137.0)      # open street west of the building, baked -4.1 m
ROOF_MIN = 2.5               # the wing's roof is about 2.9..3.0 m
BAKED_WING_MAX = 0.5         # the baked mask over the wing is about -0.4 m

# Camera in the vanilla room looking east into the wing, and the regions of a 1920x1080 shot it sees.
EYE = (-64.0, 1.3, 138.0)
TARGET = (-55.0, 1.0, 139.5)
WING_REGION = (620, 450, 1230, 640)     # the wing's walls, windows and grow tents, below its ceiling fans
# The wing's north and east windows in that shot: rain outside them keeps falling.
WINDOWS = ((715, 475, 805, 545), (1060, 465, 1170, 545))
# Camera on the street west of the building looking at it, and the open air above the street in that shot.
STREET_EYE = (-72.0, -2.4, 130.0)
STREET_TARGET = (-58.0, 0.0, 140.0)
STREET_REGION = (0, 0, 1920, 200)
PLAYER_SPOT = "-62.5 0 138"             # the player waits in the vanilla room, out of harm's way
MOVING = 150                            # changed pixels from falling rain in a region
STILL = 60                              # changed pixels a still region shows from noise and flicker
WINDOW_MOVING = 20                      # changed pixels from the few drops behind two small windows
INSIDE_EYE = (-55.0, 1.3, 140.5)
INSIDE_TARGET = (-60.5, 1.0, 138.5)


class Run:
    def __init__(self, slot, shots):
        for stream in (sys.stdout, sys.stderr):
            stream.reconfigure(encoding="utf-8", errors="replace")
        self.g = Game(slot)
        self.shots = shots
        self.results = []

    def check(self, name, ok, detail=""):
        verdict = "PASS" if ok else "FAIL"
        self.results.append((name, verdict, detail))
        print("%s %s%s" % (verdict, name, (": " + str(detail)) if detail != "" else ""), flush=True)
        return ok

    def summary(self):
        failed = [r for r in self.results if r[1] != "PASS"]
        print("%s rain-mask: %d checks, %d failed" % ("FAIL" if failed else "PASS", len(self.results), len(failed)), flush=True)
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

    def mask(self, x, z):
        """The mask's height and the game's CPU height at x, z from `mxcover mask x z`."""
        line = next((l for l in self.cmd("mxcover mask %s %s" % (x, z), wait=0.4) if "rain mask: x " in l), "")
        m = re.search(r"R [0-9.\-]+ \(([0-9.\-]+) m\).*game CPU copy ([0-9.\-]+) m", line)
        if not m:
            print("INFO mxcover mask %s %s answered: %s" % (x, z, line or "nothing"), flush=True)
            return None, None, line
        return float(m.group(1)), float(m.group(2)), line

    def shot(self, name, eye, target, keep=False):
        """A camera shot from eye to target; the path of the copy in --shots, or the game's path."""
        args = {"eye": list(eye), "target": list(target), "hideHud": True, "settleFrames": 20, "sight": "check"}
        if keep:
            args["keep"] = True
        try:
            result = self.g.call("camera_shot", args, timeout_ms=15000)
        except Exception as e:  # noqa: BLE001 - a missing picture is reported by its check
            print("INFO shot %s failed: %s" % (name, e), flush=True)
            return None
        path = (result.get("result") or {}).get("path") if isinstance(result, dict) else None
        if not path or not os.path.isfile(path):
            print("INFO shot %s: the game returned no file (%s)" % (name, result), flush=True)
            return None
        if self.shots:
            dest = os.path.join(self.shots, name)
            shutil.copyfile(path, dest)
            path = dest
        print("INFO shot %s: %s" % (name, path), flush=True)
        return path

    def release(self):
        try:
            self.g.call("camera_release", {}, timeout_ms=8000)
        except Exception as e:  # noqa: BLE001
            print("INFO camera release failed: %s" % e, flush=True)

    def motion(self, label, eye, target):
        """Three shots of the same view a moment apart, as greyscale frames, and their paths; None when one is missing."""
        paths = []
        for frame in "abc":
            paths.append(self.shot("rain-%s-%s.png" % (label, frame), eye, target, keep=True))
            time.sleep(0.3)
        self.release()
        if not all(paths) or Image is None:
            print("INFO motion %s: shots %s; Pillow %s" % (label, paths, "missing" if Image is None else "present"), flush=True)
            return None, ", ".join(str(p) for p in paths)
        return [Image.open(p).convert("L") for p in paths], ", ".join(paths)


def moving(frames, box, holes=()):
    """Pixels in box, outside the holes, that changed between consecutive frames, summed. The scene stands still, so
    what moves there is rain."""
    if frames is None:
        return None
    return sum(changed(frames[i], frames[i + 1], box, holes) for i in range(len(frames) - 1))


def changed(a, b, box, holes=()):
    """Pixels in box, outside the holes, whose brightness differs by more than 10 between the two frames."""
    diff = ImageChops.difference(a, b).point(lambda v: 255 if v > 10 else 0)
    for hole in holes:
        diff.paste(0, hole)
    return sum(1 for v in diff.crop(box).getdata() if v)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--slot", default="mptest5")
    ap.add_argument("--shots", default="")
    ap.add_argument("--no-enter", dest="enter", action="store_false", default=True)
    args = ap.parse_args()
    if args.shots:
        os.makedirs(args.shots, exist_ok=True)
    run = Run(args.slot, args.shots)

    run.cmd("mxtp " + PLAYER_SPOT, wait=2.0)
    log = run.cmd("baseddiag phase complete", wait=5.0) if args.enter else []
    if args.enter:
        run.check("expansion complete", any("construction moved to complete" in l for l in log))
    run.cmd("setweather heavyrain", wait=1.0)
    run.cmd("settime 1200", wait=1.0)
    time.sleep(3.0)

    # The write and its read-back, from the whole log of this session.
    path = run.g.log_path()
    text = open(path, "rb").read().decode("utf-8", errors="replace").splitlines() if path else []
    writes = [l for l in text if "rain mask: '%s' world state complete written" % OWNER in l]
    raised = [int(m.group(1)) for m in (re.search(r"(\d+) raised to the roofs", l) for l in writes) if m]
    run.check("write logged with texel rectangle and count", bool(raised) and max(raised) > 0, writes[-1].split("] ", 1)[-1] if writes else "no write line")
    for line in [l for l in text if "rain mask: the game copied" in l or "rain mask: SetModificationState" in l][:4]:
        print("INFO hook: " + line.split("] ", 1)[-1], flush=True)
    reads = [l for l in text if "rain mask: '%s' world state complete read back" % OWNER in l]
    run.check("read-back of a written texel matches", bool(reads) and reads[-1].endswith("match"), reads[-1].split("] ", 1)[-1] if reads else "no read-back line")

    wing, wing_cpu, line = run.mask(*WING)
    run.check("wing texel raised to the roof", wing is not None and wing >= ROOF_MIN, line.split("] ", 1)[-1])
    run.check("game CPU copy over the wing agrees", wing_cpu is not None and wing_cpu >= ROOF_MIN, "CPU %s m" % wing_cpu)
    vanilla, _, line = run.mask(*VANILLA)
    run.check("vanilla room texel unchanged (baked roof about 3 m)", vanilla is not None and 2.7 <= vanilla <= 3.3, line.split("] ", 1)[-1])
    street, _, line = run.mask(*STREET)
    run.check("street texel unchanged (baked about -4.1 m)", street is not None and street < -3.0, line.split("] ", 1)[-1])

    # The rain seen from the vanilla room: with the baked mask only, then with the state's roofs written.
    run.cmd("mxcover mask off", wait=1.5)
    frames, files_off = run.motion("mask-off", EYE, TARGET)
    off_wing = moving(frames, WING_REGION, WINDOWS)
    run.cmd("mxcover mask on", wait=1.5)
    frames, files_on = run.motion("mask-on", EYE, TARGET)
    on_wing = moving(frames, WING_REGION, WINDOWS)
    on_windows = None if frames is None else sum(moving(frames, w) for w in WINDOWS)
    frames, files_street = run.motion("street", STREET_EYE, STREET_TARGET)
    street = moving(frames, STREET_REGION)
    print("INFO moving pixels: wing %s with the baked mask, %s with the roofs; behind the wing's windows %s; street air %s"
          % (off_wing, on_wing, on_windows, street), flush=True)
    run.check("baked mask: rain moves inside the wing", off_wing is not None and off_wing >= MOVING, "%s px (%s)" % (off_wing, files_off))
    run.check("roofs written: no rain inside the wing", on_wing is not None and on_wing < STILL, "%s px (%s)" % (on_wing, files_on))
    run.check("roofs written: rain still falls behind the wing's windows", on_windows is not None and on_windows >= WINDOW_MOVING, "%s px" % on_windows)
    run.check("roofs written: rain still falls on the street outside", street is not None and street >= MOVING, "%s px (%s)" % (street, files_street))

    inside = run.shot("rain-inside-wing.png", INSIDE_EYE, INSIDE_TARGET)
    run.release()
    run.check("shot from inside the wing taken", inside is not None, inside or "")

    # Removal: the state goes, the baked mask comes back; the state again, the roofs again.
    log = run.cmd("baseddiag phase none", wait=5.0)
    restore = [l for l in log if "rain mask: '%s' world state complete removed" % OWNER in l]
    run.check("removal restores the baked mask", any("baked mask copied back" in l for l in restore), restore[-1].split("] ", 1)[-1] if restore else "no removal line")
    hook = [l for l in log if "rain mask: the game copied its baked mask (UpdateMaskMap)" in l]
    print("INFO UpdateMaskMap hook lines during the removal: %d" % len(hook), flush=True)
    time.sleep(1.0)
    wing, _, line = run.mask(*WING)
    run.check("after removal the wing texel is baked again", wing is not None and wing <= BAKED_WING_MAX, line.split("] ", 1)[-1])
    log = run.cmd("baseddiag phase complete", wait=6.0)
    time.sleep(1.0)
    wing, _, line = run.mask(*WING)
    run.check("complete again: the wing texel is raised again", wing is not None and wing >= ROOF_MIN, line.split("] ", 1)[-1])
    return run.summary()


if __name__ == "__main__":
    sys.exit(main())
