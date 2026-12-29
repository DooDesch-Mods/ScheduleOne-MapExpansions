"""Checks that a load which leaves saved items of a property extension out blocks saving, and that a whole load does not.

Two save templates, both from "ghille-stuck" with a filled Packing Station Mk1 on the motel annex grid:
"guard-good" as it is, "guard-bare" without any Motel Room upgrade, so the annex and back room grids are not built.
The game starts on "guard-bare"; the check then returns to the menu, puts "guard-good" into save 5 and loads it.
Needs Based and MapExpansions. Run from the workspace root:

    python -I _wt-MapExpansions-<topic>/Tests/saved-item-guard.py --make-template
    pwsh -File Workspace/tools/session/session.ps1 -Build _wt-Based-<topic>,_wt-MapExpansions-<topic> \
        -Template guard-bare -Check _wt-MapExpansions-<topic>/Tests/saved-item-guard.py

--dry reads the templates and parses sample log lines without a game. Prints PASS/FAIL per step; exit 1 on any FAIL.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
import urllib.request

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
S1 = os.path.join(ROOT, "Workspace", "tools", "bridge", "s1.py")
SAVES = os.path.join(ROOT, "Workspace", "tools", "slots", "saves")
GOOD, BARE = os.path.join(SAVES, "guard-good"), os.path.join(SAVES, "guard-bare")
ANNEX = "b6cf06b9-f9a7-bd02-c18e-fcd6fdf3e150"
BACKROOM = "396650e1-162e-2bb2-dd9a-b5649af0243d"
MISSING = re.compile(r"saved items: '(\w+)' \([0-9a-f-]+\) of 'motelroom' is missing; grid '([0-9a-f-]+)', expansion '([\w/-]+)'")
SUMMARY = re.compile(r"saved items: (?:(\d+) of \d+ saved items on property extensions are missing|all (\d+) saved items)")
results = []


def read(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def base_of(obj):
    return json.loads(obj.get("BaseData") or "{}")


def item_id(obj):
    return json.loads(base_of(obj).get("ItemString") or "{}").get("ID", "")


def check(name, ok, detail):
    results.append(ok)
    print("%s  %s - %s" % ("PASS" if ok else "FAIL", name, detail), flush=True)


def make_templates():
    for target in (GOOD, BARE):
        if os.path.exists(target):
            shutil.rmtree(target)
    shutil.copytree(os.path.join(SAVES, "ghille-stuck"), GOOD)
    room = os.path.join(GOOD, "Properties", "Motel Room.json")
    data = read(room)
    donor = read(os.path.join(SAVES, "dylan-bsb", "Properties", "Bungalow.json"))
    station = next(o for o in donor["Objects"] if item_id(o) == "packagingstation")
    index = next(i for i, o in enumerate(data["Objects"])
                 if base_of(o).get("GridGUID") == ANNEX and item_id(o) == "largestoragecloset")
    old, new = base_of(data["Objects"][index]), base_of(station)
    for key in ("GridGUID", "OriginCoordinate", "Rotation"):
        new[key] = old[key]
    station["BaseData"] = json.dumps(new)
    data["Objects"][index] = station
    with open(room, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=4)
    shutil.copytree(GOOD, BARE)
    state_file = os.path.join(BARE, "Modded", "Saveables", "BasedSave", "based_state.json")
    saved = read(state_file)
    saved["State"]["Upgrades"] = [u for u in saved["State"]["Upgrades"] if not u["BaseId"].startswith("donna.")]
    with open(state_file, "w", encoding="utf-8") as f:
        json.dump(saved, f, indent=2)
    print("templates written: %s, %s" % (GOOD, BARE))


def room_objects(folder, name="Motel Room.json"):
    return read(os.path.join(folder, "Properties", name))["Objects"]


def expected_missing():
    return sum(1 for o in room_objects(BARE) if base_of(o).get("GridGUID") in (ANNEX, BACKROOM))


class Game:
    def __init__(self, slot):
        sys.path.insert(0, os.path.join(ROOT, "Workspace", "tools", "slots"))
        from slots import SLOTS
        self.slot = slot
        self.log = os.path.join(SLOTS[slot]["root"], "MelonLoader", "Latest.log")
        self.save = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow", "TVGS", "Schedule I", "Saves",
                                 SLOTS[slot]["steamid"], "SaveGame_5")
        self.seen = 0

    def new_log(self):
        with open(self.log, encoding="utf-8", errors="replace") as f:
            return f.read()[self.seen:]

    def forget_log(self):
        self.seen += len(self.new_log())

    def wait_log(self, pattern, seconds):
        deadline = time.time() + seconds
        while time.time() < deadline:
            m = re.search(pattern, self.new_log())
            if m:
                return m
            time.sleep(1)
        return None

    def bridge(self, command, args=None):
        body = json.dumps({"command": command, "args": args or {}}).encode()
        request = urllib.request.Request("http://127.0.0.1:%s/command" % os.environ["S1_PORT"], data=body,
                                         headers={"Content-Type": "application/json"}, method="POST")
        try:
            answer = urllib.request.urlopen(request, timeout=20).read().decode()
        except OSError as e:
            # The bridge answers on the main thread and can give up while it works; the log shows what happened.
            answer = "no answer: %s" % e
        print("%s: %s" % (command, answer[:200]), flush=True)
        return answer

    def s1(self, *args):
        p = subprocess.run([sys.executable, S1, "--slot", self.slot, *args], capture_output=True, text=True,
                           encoding="utf-8", errors="replace")
        if p.returncode:
            print("s1 %s -> %d" % (" ".join(args), p.returncode), flush=True)
        return p.stdout + p.stderr

    def property_files(self):
        folder = os.path.join(self.save, "Properties")
        hashes = {}
        for name in sorted(os.listdir(folder)):
            with open(os.path.join(folder, name), "rb") as f:
                hashes[name] = hashlib.sha256(f.read()).hexdigest()
        return hashes


def blocked_case(game):
    want = expected_missing()
    summary = game.wait_log(SUMMARY, 40)
    text = game.new_log()
    named = MISSING.findall(text)
    check("bare-finds-missing", summary is not None and summary.group(1) == str(want) and len(named) == want,
          "%s; %d lines name item, grid and expansion (want %d)" % (summary.group(0) if summary else "no summary line", len(named), want))
    for line in named:
        print("  " + " / ".join(line), flush=True)
    check("bare-station-named", any(n[0] == "packagingstation" and n[1] == ANNEX for n in named), "packing station on the annex grid")
    shown = game.wait_log(r"saved items: notice 'saving is off' shown", 30)
    check("bare-notice", shown is not None, "notice sent" if shown else "no notice line")
    time.sleep(2)
    print("screenshot: " + game.s1("shot").strip()[-300:], flush=True)
    before = game.property_files()
    game.bridge("save_now")
    refused = game.wait_log(r"save blocked: %d saved items" % want, 30)
    time.sleep(10)
    after = game.property_files()
    changed = sorted(k for k in set(before) | set(after) if before.get(k) != after.get(k))
    check("bare-save-refused", refused is not None, "refusal logged" if refused else "no 'save blocked' line")
    check("bare-files-unchanged", not changed, "%d property files, changed: %s" % (len(before), ", ".join(changed) or "none"))


def whole_case(game):
    game.forget_log()
    game.bridge("return_to_menu")
    deadline = time.time() + 90
    while time.time() < deadline and '"inGame":false' not in game.bridge("get_current_save").replace(" ", ""):
        time.sleep(3)
    time.sleep(5)
    shutil.rmtree(game.save)
    shutil.copytree(GOOD, game.save)
    game.forget_log()
    # The game counts as busy loading while the menu is still coming up.
    deadline = time.time() + 60
    while "BUSY" in game.bridge("load_save", {"slot": 5}) and time.time() < deadline:
        time.sleep(3)
    print(game.s1("wait-ready", "--timeout", "200").strip()[-200:], flush=True)
    summary = game.wait_log(SUMMARY, 60)
    check("good-nothing-missing", summary is not None and summary.group(2) is not None,
          summary.group(0) if summary else "no summary line")
    game.bridge("save_now")
    written = os.path.join(game.save, "Properties", "motelroom.json")
    deadline = time.time() + 60
    while time.time() < deadline and not os.path.exists(written):
        time.sleep(1)
    time.sleep(10)
    objects = read(written)["Objects"] if os.path.exists(written) else []
    annex = [item_id(o) for o in objects if base_of(o).get("GridGUID") == ANNEX]
    total = len(room_objects(GOOD))
    jar = any(item_id(o) == "packagingstation" and "jar" in json.dumps(o) for o in objects)
    text = game.new_log()
    check("good-no-block", "save blocked" not in text and "notice 'saving is off'" not in text, "no refusal and no notice")
    check("good-saves", len(objects) == total and len(annex) == 6 and jar,
          "motelroom.json written with %d of %d objects, %d on the annex grid, station holds a jar: %s" % (len(objects), total, len(annex), jar))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--slot", default=os.environ.get("S1_SLOT", "mptest9"))
    parser.add_argument("--make-template", action="store_true")
    parser.add_argument("--dry", action="store_true")
    args = parser.parse_args()
    if args.make_template:
        make_templates()
        return
    if args.dry:
        state = read(os.path.join(BARE, "Modded", "Saveables", "BasedSave", "based_state.json"))["State"]
        check("bare-has-no-motel-upgrade", not any(u["BaseId"].startswith("donna.") for u in state["Upgrades"]),
              "%d other upgrades" % len(state["Upgrades"]))
        check("expected-missing", expected_missing() == 9, "%d items on the annex and back room grids" % expected_missing())
        sample = ("saved items: 'packagingstation' (39255e6c-4e3a-482e-a540-24a70a1614a3) of 'motelroom' is missing; grid '%s', "
                  "expansion 'based_motel_annex/motel-annex'\nsaved items: 9 of 40 saved items on property extensions are missing" % ANNEX)
        check("parser", len(MISSING.findall(sample)) == 1 and SUMMARY.search(sample).group(1) == "9", "sample log lines")
        game = Game(args.slot)
        check("slot-paths", os.path.isdir(os.path.dirname(game.log)) and os.path.isdir(os.path.dirname(game.save)), game.save)
    else:
        game = Game(args.slot)
        blocked_case(game)
        whole_case(game)
    print("===== %d PASS, %d FAIL" % (sum(results), len(results) - sum(results)), flush=True)
    sys.exit(0 if all(results) else 1)


if __name__ == "__main__":
    main()
