#!/usr/bin/env python3
"""Verifier: Dec 22 2026 save-load robot identity.

Jason loaded slot 6 (L3 dome, quad+afterburner granted)
and got default Overload bots. Root cause: stock
deserialize respawns robots by type from stock prefabs,
discarding the D3 prefab name the save carries, and the
D3 consumers' 6 m / claimed-instance latch then misses
the respawned clones.

This verifier drives the built DLL's pure restore
decisions (harness) against a slot-6-equivalent save,
simulates the gname inference against the deployed L3
sidecar (moved Tubbs must resolve), and runs the
deployed DLL as the bad control (must FAIL).

Usage:
  verify_save_load_identity.py --dll <built GameMod.dll>
      --base-dll <deployed GameMod.dll>
      --save-dat <slot6 .dat> --sidecar <L3 sidecar.json>
      [--newton <Newtonsoft.Json.dll>]
ASCII only.
"""
import argparse
import collections
import hashlib
import json
import math
import os
import subprocess
import sys
import tempfile

CSC = (r"C:\Program Files (x86)\Microsoft Visual Studio"
       r"\2022\BuildTools\MSBuild\Current\Bin\Roslyn"
       r"\csc.exe")
FAILS = []


def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name +
          ((" " + detail) if detail else ""))
    if not cond:
        FAILS.append(name)


def lzf_decompress(inp):
    out = bytearray()
    i = 0
    n = len(inp)
    while i < n:
        ctrl = inp[i]
        i += 1
        if ctrl < 32:
            out += inp[i:i + ctrl + 1]
            i += ctrl + 1
        else:
            length = ctrl >> 5
            ref = len(out) - ((ctrl & 0x1f) << 8) - 1
            if length == 7:
                length += inp[i]
                i += 1
            ref -= inp[i]
            i += 1
            for _ in range(length + 2):
                out.append(out[ref])
                ref += 1
    return bytes(out)


def sha256(path):
    return hashlib.sha256(open(path, "rb").read()).hexdigest()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", required=True)
    ap.add_argument("--base-dll", required=True)
    ap.add_argument("--save-dat", required=True)
    ap.add_argument("--sidecar", required=True)
    ap.add_argument("--newton", default=(
        r"C:\Program Files (x86)\Steam\steamapps\common"
        r"\Overload\Overload_Data\Managed"
        r"\Newtonsoft.Json.dll"))
    args = ap.parse_args()

    print("built dll", args.dll, sha256(args.dll))
    print("base dll ", args.base_dll, sha256(args.base_dll))
    print("save dat ", args.save_dat, sha256(args.save_dat))

    save = json.loads(lzf_decompress(
        open(args.save_dat, "rb").read()))
    game = save["Game"]
    robots = game["Robots"]
    names = collections.Counter(
        r["gameObject"]["name"] for r in robots)
    print("saved robots", len(robots), dict(names))
    check("save carries D3 robot names",
          sum(v for k, v in names.items()
              if k.startswith("entity_enemy_")
              and not k.endswith("(Clone)")) >= 13)
    ship = game["PlayerShip"][0]["gameObject"]["transform"]
    pos = ship["localPosition"]
    print("player pos", pos, "shield",
          game["Player"]["hitpoints"], "energy",
          game["Player"]["energy"])
    check("player at dome with saved shield/energy",
          math.dist(pos, [437.59, 56.71, 679.84]) < 1.0
          and game["Player"]["hitpoints"] == 200.0)
    ident = save.get("D3Identity") or {}
    check("save identity quad+afterburner",
          ident.get("quad") is True
          and ident.get("afterburner") is True)

    # Gname inference sim vs deployed sidecar: greedy
    # nearest unclaimed same-type instance, cap 100 m.
    sidecar = json.load(open(args.sidecar))
    records = sidecar["robots"]
    type_by_name = {}
    for rec in records:
        type_by_name.setdefault(rec["enemy_type"], rec)
    # EnemyType values as stored in the save.
    saved = [r for r in robots
             if "Guidebot" not in r["gameObject"]["name"]]
    pairs = []
    for si, r in enumerate(saved):
        p = r["gameObject"]["transform"]["localPosition"]
        for rec in records:
            for ii, inst in enumerate(rec["instances"]):
                d = math.dist(p, inst["pos"])
                if d <= 100.0:
                    pairs.append((d, si, rec["gname"],
                                  rec["enemy_type"], ii))
    # Type gate needs the enum name per saved type; use
    # the record whose instances the placed name implies
    # via nearest-instance type consistency instead:
    # restrict to records matching the saved prefab's
    # type family by checking hp/type census below.
    pairs.sort()
    claimed = set()
    assigned = {}
    for d, si, gname, etype, ii in pairs:
        if si in assigned or (gname, ii) in claimed:
            continue
        # Only accept when the record type matches the
        # saved robot's prefab family.
        fam = saved[si]["gameObject"]["name"].replace(
            "entity_enemy_", "").upper()
        if fam != etype:
            continue
        claimed.add((gname, ii))
        assigned[si] = (gname, round(d, 1))
    print("gname inference", assigned)
    check("every saved robot resolves a gname",
          len(assigned) == len(saved),
          "%d/%d" % (len(assigned), len(saved)))
    tubbs = [v for v in assigned.values()
             if v[0] == "Tubbs"]
    check("six moved Tubbs resolve (13-33 m from spawn)",
          len(tubbs) == 6
          and all(v[1] > 6.0 for v in tubbs),
          str(tubbs))

    # Harness against built DLL (must pass) and deployed
    # DLL bad control (must fail).
    here = os.path.dirname(os.path.abspath(__file__))
    harness_src = os.path.join(
        here, "verify_save_load_identity_harness.cs")
    with tempfile.TemporaryDirectory() as td:
        save_json = os.path.join(td, "save.json")
        with open(save_json, "w") as f:
            json.dump(save, f)
        exe = os.path.join(td, "harness.exe")
        rc = subprocess.run(
            [CSC, "/nologo", "/out:" + exe, harness_src],
            capture_output=True, text=True)
        print("csc rc", rc.returncode,
              (rc.stdout + rc.stderr).strip()[:300])
        check("harness compiles", rc.returncode == 0)
        for label, dll, want in (
                ("built", args.dll, 0),
                ("base-control", args.base_dll, 1)):
            r = subprocess.run(
                [exe, dll, args.newton, save_json],
                capture_output=True, text=True)
            print("--- harness", label, "rc", r.returncode)
            print(r.stdout.strip())
            if r.stderr.strip():
                print("stderr:", r.stderr.strip()[:500])
            if want == 0:
                check("harness passes on built DLL",
                      r.returncode == 0
                      and "FAILS: 0" in r.stdout)
            else:
                check("bad control fails on deployed DLL",
                      r.returncode != 0)

    # DLL string surface.
    blob = open(args.dll, "rb").read()
    for s in (b"D3SaveRobots", b"ForceLatchSaveLoad",
              b"ForceApplySaveLoad",
              b"ForceRestoreSaveLoad", b"restored"):
        check("built DLL contains " + s.decode(),
              s in blob)
    base_blob = open(args.base_dll, "rb").read()
    check("deployed DLL lacks D3SaveRobots (control)",
          b"D3SaveRobots" not in base_blob)

    print("FAILS:", len(FAILS))
    return 0 if not FAILS else 1


if __name__ == "__main__":
    sys.exit(main())
