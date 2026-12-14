"""
Co-op join check for the world-state join barrier (Lifecycle/WorldStateReplication.cs, JoinWindow.cs).

The host holds a joining peer's native replication tasks until that peer acknowledged the world-state snapshot. Vanilla's
client finishes loading 45 s after its replication began, done or not; when the hold plus the normal replication run past
that, the client stands in a half-replicated world (Nexus report: stations throw in Hovered, the host player is missing,
other mods' join handshakes go nowhere). With the fix the host sends a keepalive task while it holds, and the client
restarts its window on each one.

Needs a co-op lease of two slots from `duo.ps1 -Build <MapExpansions worktree>,Based`: the host (--host) in a loaded save,
the client (--client) in the menu or in the world. The client is restarted with LocalLobby's --join and Unity's -logFile,
because vanilla writes its "Local player replication timed out" warning only to the player log.

--hold N runs `mxjoin hold N` on the host first (Debug build of this branch): the join's acknowledgement counts only N s
after the join began, as on a slow client. --window off starts the client with MX_JOIN_WINDOW=off, which keeps vanilla's
fixed 45 s limit: the before case of the same build. --expect-timeout turns the timeout checks around for that case.
--build-motel builds the motel's three upgrades on the host first, so the client applies a built site.

--stall N blocks the client's main thread N s when the host's snapshot is applied (MX_JOIN_STALL, Debug build), as a large
mod list does while it registers its items; --quiet 25 sets the host's limit without word back to the value before 1.8.7,
and --expect-kick checks that the host drops the client in that before case.

    python -I Tests/join-window.py --host mptest --client mptest2 [--build-motel] [--hold 70] [--window off --expect-timeout]
    python -I Tests/join-window.py --build-motel --stall 40 --quiet 25 --expect-kick   (before)
    python -I Tests/join-window.py --build-motel --stall 40                            (after)
"""
import argparse
import importlib.util
import os
import re
import subprocess
import sys
import time
from datetime import datetime


def _root():
    folder = os.path.dirname(os.path.abspath(__file__))
    for _ in range(6):
        if os.path.isfile(os.path.join(folder, "Workspace", "tools", "bridge", "s1.py")):
            return folder
        folder = os.path.dirname(folder)
    raise SystemExit("[join-window] Workspace/tools/bridge/s1.py not found above " + os.path.dirname(os.path.abspath(__file__)))


ROOT = _root()
_spec = importlib.util.spec_from_file_location("folder_join", os.path.join(ROOT, "Based", "Tests", "folder-join.py"))
folder_join = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(folder_join)
Log, Run = folder_join.Log, folder_join.Run

STAMP = re.compile(r"^\[(\d\d:\d\d:\d\d\.\d+)\]")
WITHHOLD = r"world state replication: withholding peer (\d+)'s native tasks"
RELEASED = r"world state replication: peer (\d+) confirmed revision \d+; native replication released"
KEEPALIVE = r"world state replication: peer \d+'s loading screen waits for its snapshot ACK"
KICKED = r"world state replication: disconnecting peer"
TIMED_OUT = "Local player replication timed out"
LOADED = "Game loaded as client"
WINDOW = r"join window: replication still running after"
STALLED = r"join stall: MX_JOIN_STALL blocks the main thread"
HOVER_NRE = r"NullReferenceException[\s\S]{0,400}?\.Hovered|\.Hovered[\s\S]{0,200}?NullReferenceException"


def stamp(line):
    m = STAMP.match(line or "")
    return datetime.strptime(m.group(1)[:12], "%H:%M:%S.%f") if m else None


def build_motel(run):
    """folder-join.py's build_motel, with a pattern that does not stop at the "needs nothing" line before the move."""
    built = True
    for phase in folder_join.MOTEL_PHASES:
        log = Log(run.host)
        run.host.call("run_console_command", {"command": "baseddiag site=motelroom phase " + phase, "capture": False})
        line = log.wait(r"baseddiag: construction moved to|baseddiag: (unknown|no )|Exception|baseddiag [a-z]+ usage: ", 60)
        built = run.check("host builds motel %s" % phase, bool(line and "construction moved to" in line), line or "no answer in 60 s") and built
        time.sleep(8)
    return built


def restart_client(run, log_file, window, timeout, stall=0, expect_stuck=False):
    """LocalLobby's own join (folder-join.py join_locallobby) with Unity's -logFile and the window switch."""
    host_file = os.path.join(run.host.root, "UserData", "LocalLobby", "lobby.txt")
    if not os.path.isfile(host_file):
        return run.check("host has a lobby id", False, "no " + host_file + " (start the pair with duo.ps1)")
    lobby = open(host_file, encoding="utf-8").read().strip()
    client_dir = os.path.join(run.client.root, "UserData", "LocalLobby")
    os.makedirs(client_dir, exist_ok=True)
    with open(os.path.join(client_dir, "lobby.txt"), "w", encoding="utf-8") as handle:
        handle.write(lobby)
    exe = os.path.join(run.client.root, "Schedule I.exe")
    stop = ("Get-CimInstance Win32_Process -Filter \"Name='Schedule I.exe'\" | Where-Object { $_.ExecutablePath -eq '%s' } "
            "| ForEach-Object { Stop-Process -Id $_.ProcessId -Force; 'stopped ' + $_.ProcessId }") % exe.replace("'", "''")
    stopped = subprocess.run(["pwsh", "-NoProfile", "-Command", stop], capture_output=True, text=True)
    print("      client restart: %s" % (stopped.stdout.strip() or "was not running"), flush=True)
    time.sleep(3)
    if os.path.exists(log_file):
        os.remove(log_file)
    env = dict(os.environ)
    if window == "off":
        env["MX_JOIN_WINDOW"] = "off"
    else:
        env.pop("MX_JOIN_WINDOW", None)
    if stall:
        env["MX_JOIN_STALL"] = "%g" % stall
    else:
        env.pop("MX_JOIN_STALL", None)
    subprocess.Popen([exe, "--join", "-logFile", log_file], cwd=run.client.root, env=env)
    print("      client launched with --join for lobby %s, window %s, player log %s" % (lobby, window, log_file), flush=True)
    ready, last = run.client.wait_ready(timeout=timeout, say=lambda s: None)
    if expect_stuck:
        return run.check("client stays on the loading screen after the drop (before case)", not ready,
                         "reached the world" if ready else "last log line: %s" % last)
    return run.check("client finishes the join", ready, "stuck after %d s; last log line: %s" % (timeout, last) if not ready else "")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="mptest")
    parser.add_argument("--client", default="mptest2")
    parser.add_argument("--build-motel", action="store_true")
    parser.add_argument("--hold", type=float, default=0, help="mxjoin hold seconds on the host (Debug build of this branch)")
    parser.add_argument("--window", choices=("on", "off"), default="on")
    parser.add_argument("--expect-timeout", action="store_true", help="the before case: vanilla's limit must close the join")
    parser.add_argument("--stall", type=float, default=0,
                        help="client: block the main thread this long when the host's snapshot is applied (MX_JOIN_STALL, Debug)")
    parser.add_argument("--quiet", type=float, default=0, help="host: mxjoin quiet seconds (Debug); 25 = the limit before 1.8.7")
    parser.add_argument("--expect-kick", action="store_true", help="the before case: the host must drop the stalled client")
    parser.add_argument("--timeout", type=int, default=360)
    parser.add_argument("--settle", type=int, default=20, help="seconds to watch the client's log after it is in the world")
    args = parser.parse_args()
    run = Run(args.host, args.client)
    if not run.same_packs():
        sys.exit(run.summary())
    if args.build_motel and not build_motel(run):
        sys.exit(run.summary())
    if args.hold:
        mark = Log(run.host)
        run.host.call("run_console_command", {"command": "mxjoin hold %g" % args.hold, "capture": False})
        line = mark.wait(r"mxjoin: a join's acknowledgement counts", 10)
        if not run.check("host takes mxjoin hold %g" % args.hold, bool(line), line or "no answer in 10 s (Release build or old MapExpansions?)"):
            sys.exit(run.summary())

    if args.quiet:
        mark = Log(run.host)
        run.host.call("run_console_command", {"command": "mxjoin quiet %g" % args.quiet, "capture": False})
        line = mark.wait(r"mxjoin: a joining peer is dropped after", 10)
        if not run.check("host takes mxjoin quiet %g" % args.quiet, bool(line), line or "no answer in 10 s (Release build or old MapExpansions?)"):
            sys.exit(run.summary())

    host_log = Log(run.host)
    client_log = Log(run.client)
    player_log = os.path.join(run.client.root, "join-window-player.log")
    began = time.time()
    joined = restart_client(run, player_log, args.window, args.timeout, args.stall, args.expect_kick)
    print("      client in the world after %d s" % (time.time() - began), flush=True)
    time.sleep(args.settle)
    if args.hold:
        run.host.call("run_console_command", {"command": "mxjoin hold 0", "capture": False})
    if args.quiet:
        run.host.call("run_console_command", {"command": "mxjoin quiet 0", "capture": False})

    hlines = host_log.lines()
    _, held = host_log.first(WITHHOLD, hlines)
    _, released = host_log.first(RELEASED, hlines)
    _, keepalive = host_log.first(KEEPALIVE, hlines)
    _, kicked = host_log.first(KICKED, hlines)
    hold = (stamp(released) - stamp(held)).total_seconds() if held and released and stamp(held) and stamp(released) else None
    run.check("host holds the joining peer's native tasks", bool(held), held or "no 'withholding' line")
    if args.stall:
        _, stalled = client_log.first(STALLED, client_log.lines())
        run.check("client stalls %g s on the snapshot" % args.stall, bool(stalled), stalled or "no MX_JOIN_STALL line (Release build?)")
    if args.expect_kick:
        run.check("host drops the stalled peer (before case)", bool(kicked), kicked.strip() if kicked else "no 'disconnecting peer' line")
        sys.exit(run.summary())
    run.check("host releases them after the snapshot ACK", bool(released), "after %.1f s" % hold if hold is not None else "no release line")
    run.check("host keeps the peer", not kicked, kicked or "")
    if args.window == "on":
        run.check("host sends the keepalive while it holds", bool(keepalive), keepalive or "no keepalive line (old MapExpansions?)")

    try:
        player = open(player_log, encoding="utf-8", errors="replace").read()
    except OSError as e:
        player = ""
        run.check("client wrote its player log", False, str(e))
    timed_out = TIMED_OUT in player
    detail = next((l.strip() for l in player.splitlines() if TIMED_OUT in l), "")
    if args.expect_timeout:
        run.check("client's load runs into vanilla's 45 s limit (before case)", timed_out, detail or "no timeout warning")
    else:
        run.check("client's load waits for its whole world", joined and not timed_out and LOADED in player,
                  detail or ("no '%s' line" % LOADED if LOADED not in player else ""))

    clines = client_log.lines()
    text = "\n".join(clines)
    nres = len(re.findall(HOVER_NRE, text))
    _, window_line = client_log.first(WINDOW, clines)
    if window_line:
        print("      " + window_line.strip(), flush=True)
    if args.expect_timeout:
        print("      client Hovered errors: %d" % nres, flush=True)
    else:
        run.check("client throws no Hovered errors", nres == 0, "%d NullReferenceException in Hovered" % nres if nres else "")
    sys.exit(run.summary())


if __name__ == "__main__":
    main()
