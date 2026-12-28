"""
In-game check: a world state whose cut reaches an unreadable mesh applies on a game without a graphics device, as on a
dedicated server, and saving stays on. The case is the roof of Based's Sweatshop expansion.

Needs a Debug build of Based (`baseddiag`) and this MapExpansions in a test slot started without graphics, with save 5
of template `played` (the player owns the Sweatshop):

    pwsh -File Workspace/tools/session/session.ps1 -Build _wt-MapExpansions-<topic>,_wt-Based-<topic> -NoApp \
        "-GameArgs:-batchmode -nographics" -Check _wt-MapExpansions-<topic>/Tests/headless-state-cut.py

Checks, each PASS or FAIL:
  headless   the game has no graphics device
  roof       the third night's roof state applies, with the roof cut left as it is
  no-fail    no world state failed and no save was blocked
  saved      the game saves
"""
import os
import re
import sys
import time

_here = os.path.dirname(os.path.abspath(__file__))


def _bridge():
    folder = _here
    for _ in range(6):
        candidate = os.path.join(folder, "Workspace", "tools", "bridge")
        if os.path.isfile(os.path.join(candidate, "s1.py")):
            return candidate
        folder = os.path.dirname(folder)
    raise SystemExit("[headless-state-cut] Workspace/tools/bridge/s1.py not found above " + _here)


sys.path.insert(0, _bridge())
from s1 import Game  # noqa: E402

FAILED = r"world state '[^']*' failed|Save blocked|construction unchanged because of an earlier failure"
LEFT = r"state cut: 'based_ming_upper' 'old-roof-inner-rim' left \d+ renderers and \d+ colliders as they are"
FAILURES = []


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + (": " + str(detail) if detail != "" else ""), flush=True)
    if not ok:
        FAILURES.append(name)


def text(game):
    with open(game.log_path(), encoding="utf-8", errors="replace") as handle:
        return handle.read().splitlines()


def run(game, command, until=None, timeout=40):
    start = len(text(game))
    game.call("run_console_command", {"command": command, "capture": False})
    end = time.time() + timeout
    while True:
        time.sleep(1.5)
        lines = text(game)[start:]
        if until is None or any(re.search(until, l) for l in lines) or time.time() > end:
            return lines


def first(lines, pattern):
    return next((l.strip()[-260:] for l in lines if re.search(pattern, l)), "")


def main():
    game = Game(os.environ.get("S1_SLOT") or sys.argv[1])
    run(game, "baseddiag phase ordered", "construction moved to ordered")
    run(game, "baseddiag packdoorway", "marked walls are clear")
    for night in range(1, 4):
        lines = run(game, "baseddiag advance", r"sleep cycle \d+ applied|Sleep skipped|held in sleep cycle|" + FAILED)
        print("      night %d: %s" % (night, first(lines, r"sleep cycle|held|skipped|" + FAILED)), flush=True)
    log = text(game)
    check("headless", bool(first(log, "no graphics device")), "no 'no graphics device' line: start the slot with -nographics"
          if not first(log, "no graphics device") else "")
    left = first(log, LEFT)
    check("roof", bool(left), left or "no line for the roof cut")
    bad = first(log, FAILED)
    check("no-fail", not bad, bad)
    start = len(log)
    answer = game.call("save_now", {}, timeout_ms=60000)
    time.sleep(5)
    bad = first(text(game)[start:], FAILED)
    check("saved", bool(answer and answer.get("ok")) and not bad, bad or ("" if answer and answer.get("ok") else answer))
    print("%s headless-state-cut: %d failed" % ("PASS" if not FAILURES else "FAIL", len(FAILURES)))
    return 1 if FAILURES else 0


if __name__ == "__main__":
    sys.exit(main())
