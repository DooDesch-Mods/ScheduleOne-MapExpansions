"""
In-game check that walking in and out of a house with an applied world state leaves the weather as it is: the rain and
cloud renderers are never switched off, and the rain mask holds a roof above every room, so no rain falls indoors.
Runs on Based's Bungalow with its storey and sunroom, in clear weather and in heavy rain.

Needs Debug builds of MapExpansions (`mxcover`) and Based (`baseddiag`) in a running test slot and a save where the
player owns the Bungalow (`setowned bungalow`).

    python Tests/rain-indoors.py --slot mptest3 [--shots <folder>]
"""
import argparse
import pathlib
import re
import shutil
import subprocess
import sys
import time

S1 = pathlib.Path(__file__).resolve().parents[2] / "Workspace" / "tools" / "bridge" / "s1.py"
# name: (player's feet, camera, target, under a roof)
SPOTS = {
    "ground-floor": ((-173, -3.5, 112), (-172, -2.1, 111.5), (-180, -2.4, 111.5), True),
    "upper-floor": ((-173, 0, 112), (-171.5, 1, 111.4), (-181, .4, 111.4), True),
    "sunroom": ((-180, -3.6, 114), (-179, -2.1, 114), (-184, -2.3, 112), True),
    "outside": ((-160, -3.8, 105), (-160, -2.2, 105), (-170, -2, 111), False),
}
FAILED = []


def s1(slot, *args):
    proc = subprocess.run([sys.executable, str(S1), "--slot", slot, *args], capture_output=True, text=True,
                          encoding="utf-8", errors="replace")
    return proc.stdout + proc.stderr


def check(name, ok, detail=""):
    print("%s %s%s" % ("PASS" if ok else "FAIL", name, " | %s" % detail if detail else ""), flush=True)
    if not ok:
        FAILED.append(name)


def line(out, marker):
    return next((l.split("] ", 1)[-1].strip() for l in out.splitlines() if marker in l), "")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--slot", default="mptest3")
    ap.add_argument("--shots")
    ap.add_argument("--rounds", type=int, default=3)
    a = ap.parse_args()
    for suffix in ("", " storey", " sunroom"):
        out = s1(a.slot, "run", "baseddiag site=bungalow phase complete" + suffix)
        check("build%s complete" % suffix, not re.search(r"baseddiag:[^\n]*failed", out), out.strip()[-200:])
    s1(a.slot, "time", "1200")
    time.sleep(10)

    for weather in ("clear", "heavyrain"):
        s1(a.slot, "run", "setweather " + weather)
        time.sleep(15)
        for round_ in range(1, a.rounds + 1):
            for name, (feet, eye, target, roofed) in SPOTS.items():
                s1(a.slot, "tp", *map(str, feet))
                s1(a.slot, "cam", "set", "--eye", *map(str, eye), "--target", *map(str, target), "--sight", "off")
                time.sleep(3)
                cover = line(s1(a.slot, "run", "mxcover"), " at (")
                want = ", under a roof;" if roofed else ", open sky;"
                check("%s round %d %s: %s, rain and clouds stay on" % (weather, round_, name, want[2:-1]),
                      want in cover and "camera effects on" in cover, cover[:240])
                if roofed and weather == "heavyrain" and round_ == 1:
                    mask = line(s1(a.slot, "run", "mxcover mask %s %s" % (eye[0], eye[2])), "rain mask: x ")
                    found = re.search(r"R [\d.]+ \((-?[\d.]+) m\)", mask)
                    check("%s: the rain mask holds a roof above the camera" % name,
                          bool(found) and float(found.group(1)) > eye[1], mask[:240])
                if a.shots and round_ == 1:
                    folder = pathlib.Path(a.shots)
                    folder.mkdir(parents=True, exist_ok=True)
                    out = s1(a.slot, "cam", "shot", "--eye", *map(str, eye), "--target", *map(str, target), "--hud",
                             "hide", "--settle", "30", "--sight", "off", "--keep")
                    found = re.search(r'"path":\s*"([^"]+)"', out)
                    if found:
                        shutil.copyfile(found.group(1).replace("\\\\", "\\"), folder / ("%s-%s.png" % (weather, name)))
                    else:
                        check("shot %s %s" % (weather, name), False, out.strip()[-200:])
                s1(a.slot, "cam", "release")
    s1(a.slot, "run", "setweather clear")

    print("%s rain-indoors: %d failed" % ("FAIL" if FAILED else "PASS", len(FAILED)))
    sys.exit(1 if FAILED else 0)


if __name__ == "__main__":
    main()
