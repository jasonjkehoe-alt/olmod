#!/usr/bin/env python3
"""Verifier: J-C2 bnode validator relaxation (Dec 11, 2026).

Drives the SHIPPED GuidebotBnodes.ParseBnodes in two DLLs over the
live bnodes file plus generated mutations:
  - staged DLL (fix): editor add/delete node+edge accepted, chains
    optional, corrupt files rejected loudly (REJECT, not exception,
    for every consistency failure);
  - live DLL a7eadc84 (failing control): add/delete + chains-dropped
    REJECTED by the strict 390/1214 + canonical-chain validation,
    corrupt files also rejected, live file accepted identically
    (graph checksum equal to staged).

Also: source checks (no strict constants left), GuidebotSteering.cs
diff vs base empty (perfect-run control), diff scope allowlist.

Usage (on DarkCort):
  python tools/verify_bnode_validator_relaxation.py
      [--staged DLL] [--live DLL] [--bnodes JSON] [--repo DIR]
      [--base 7105327]
"""
import argparse
import copy
import hashlib
import json
import os
import subprocess
import sys
import tempfile

CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
LIVE_BNODES_SHA256 = (
    "06e0a994d6b43d1b54dcbb99cfef6cfd22225faca029e1a428c4d41955d05468")

PASS = []
FAIL = []


def check(name, ok, detail=""):
    (PASS if ok else FAIL).append(name)
    print(("PASS " if ok else "FAIL ") + name +
          ((" -- " + detail) if detail else ""))


def recount(d):
    d["total_nodes"] = sum(len(v) for v in d["slots"].values())
    d["total_edges"] = sum(len(n.get("edges", []))
                            for v in d["slots"].values() for n in v)
    return d


def mutations(base):
    """name -> (doc_or_raw_text, staged_expect, live_expect).
    Expect: ACCEPT / REJECT / ANY_REJECT (REJECT or EXCEPTION)."""
    out = {}

    def add(name, fn, staged, live):
        d = copy.deepcopy(base)
        fn(d)
        out[name] = (d, staged, live)

    out["live_unmutated"] = (copy.deepcopy(base), "ACCEPT", "ACCEPT")

    def add_node(d):
        # Editor E2 shape: new outdoor node + reciprocal edges,
        # header recounted.
        room = d["slots"]["103"]
        new_idx = len(room)
        room.append({"pos": [700.0, 60.0, 400.0],
                     "edges": [{"to_room": 103, "to_index": 0, "cost": 25}]})
        room[0]["edges"].append(
            {"to_room": 103, "to_index": new_idx, "cost": 25})
        recount(d)
    add("add_node", add_node, "ACCEPT", "REJECT")

    def delete_node(d):
        # Editor E2 shape: delete an unprotected node (not in any
        # chain/handoff), drop incoming edges to it, renumber
        # same-room references past it, recount the header.
        protected = {(r, i) for c in d["chains"].values()
                     for r, i in c["nodes"]}
        protected |= {(h[s]["room"], h[s]["index"])
                      for h in d["handoffs"] for s in ("indoor", "outdoor")}
        room_s, idx = next(
            (r, i) for r in sorted(d["slots"], key=int)
            for i in range(len(d["slots"][r]))
            if (int(r), i) not in protected and len(d["slots"][r]) > 1)
        room = int(room_s)
        del d["slots"][room_s][idx]
        for v in d["slots"].values():
            for n in v:
                n["edges"] = [
                    e for e in n.get("edges", [])
                    if not (e["to_room"] == room and e["to_index"] == idx)]
                for e in n["edges"]:
                    if e["to_room"] == room and e["to_index"] > idx:
                        e["to_index"] -= 1
        for c in d["chains"].values():
            c["nodes"] = [[r, i - 1 if (r == room and i > idx) else i]
                          for r, i in c["nodes"]]
        for h in d["handoffs"]:
            for s in ("indoor", "outdoor"):
                if h[s]["room"] == room and h[s]["index"] > idx:
                    h[s]["index"] -= 1
        recount(d)
    add("delete_node", delete_node, "ACCEPT", "REJECT")

    def delete_edge(d):
        # An edge no chain traverses.
        chain_pairs = set()
        for c in d["chains"].values():
            ns = [tuple(x) for x in c["nodes"]]
            chain_pairs |= set(zip(ns, ns[1:]))
        for room_s in sorted(d["slots"], key=int):
            for i, n in enumerate(d["slots"][room_s]):
                for j, e in enumerate(n.get("edges", [])):
                    if ((int(room_s), i),
                            (e["to_room"], e["to_index"])) not in chain_pairs:
                        del n["edges"][j]
                        recount(d)
                        return
        raise AssertionError("no deletable edge found")
    add("delete_edge", delete_edge, "ACCEPT", "REJECT")

    def add_edge(d):
        room = d["slots"]["103"]
        existing = {(e["to_room"], e["to_index"])
                    for e in room[0].get("edges", [])}
        for idx in range(len(room)):
            if (103, idx) not in existing and idx != 0:
                room[0]["edges"].append(
                    {"to_room": 103, "to_index": idx, "cost": 40})
                recount(d)
                return
        raise AssertionError("no addable edge found")
    add("add_edge", add_edge, "ACCEPT", "REJECT")

    add("chains_dropped", lambda d: d.pop("chains"), "ACCEPT", "REJECT")
    add("chains_empty", lambda d: d.update(chains={}), "ACCEPT", "REJECT")

    def chain_cost_changed(d):
        d["chains"]["exit_to_room46"]["cost"] = 561
    add("chain_cost_changed", chain_cost_changed, "ACCEPT", "REJECT")

    def chain_extended(d):
        c = d["chains"]["exit_to_room46"]
        c["nodes"].append(c["nodes"][-1])
        c["hops"] += 1
        c["cost"] += 1
    add("chain_extended", chain_extended, "ACCEPT", "REJECT")

    # Corrupt: rejected by BOTH (control) -- relaxation must not
    # turn malformed into silently-accepted.
    add("corrupt_header_nodes",
        lambda d: d.update(total_nodes=d["total_nodes"] + 609),
        "REJECT", "REJECT")
    add("corrupt_header_edges",
        lambda d: d.update(total_edges=d["total_edges"] + 1),
        "REJECT", "REJECT")

    def dangling_edge(d):
        for v in d["slots"].values():
            for n in v:
                if n.get("edges"):
                    n["edges"][0]["to_room"] = 9999
                    return
    add("dangling_edge", dangling_edge, "REJECT", "REJECT")
    add("dangling_handoff",
        lambda d: d["handoffs"][0]["outdoor"].update(index=999),
        "REJECT", "REJECT")
    add("dangling_chain_node",
        lambda d: d["chains"]["exit_to_room46"]["nodes"].__setitem__(
            1, [103, 999]),
        "REJECT", "REJECT")
    add("chain_hops_mismatch",
        lambda d: d["chains"]["exit_to_room46"].update(hops=99),
        "REJECT", "REJECT")
    add("chain_cost_zero",
        lambda d: d["chains"]["exit_to_room46"].update(cost=0),
        "REJECT", "REJECT")
    add("bad_format", lambda d: d.update(format="NOPE"),
        "REJECT", "REJECT")
    add("bad_version", lambda d: d.update(version=2), "REJECT", "REJECT")
    add("tag_mismatch", lambda d: d.update(tag="d3_sp_level99"),
        "REJECT", "REJECT")

    # Tightenings: malformed shapes the OLD validator silently
    # accepted; the relaxed one must refuse loudly.
    def edge_cost_zero(d):
        for v in d["slots"].values():
            for n in v:
                if n.get("edges"):
                    n["edges"][0]["cost"] = 0
                    return
    add("edge_cost_zero", edge_cost_zero, "REJECT", "ACCEPT")

    def nonobject_edge(d):
        for v in d["slots"].values():
            for n in v:
                if n.get("edges"):
                    n["edges"][0] = 42
                    d["total_edges"] -= 1  # header adjusted to match drop
                    return
    # (Old validator's second pass already rejects this; kept as a
    # both-reject corrupt case.)
    add("nonobject_edge", nonobject_edge, "REJECT", "REJECT")

    add("missing_total_nodes", lambda d: d.pop("total_nodes"),
        "REJECT", "ANY_REJECT")
    out["truncated_json"] = (
        json.dumps(base)[:500], "ANY_REJECT", "ANY_REJECT")
    return out


def run_harness(exe, dll, files):
    args = [exe, dll]
    for name, path in files:
        args += [name, path]
    r = subprocess.run(args, capture_output=True, text=True, timeout=300)
    results = {}
    for line in r.stdout.splitlines():
        parts = line.split()
        if len(parts) >= 3 and parts[0] == "RESULT":
            results[parts[1]] = parts[2:]
    return r, results


def verdict_ok(expect, got):
    if got is None:
        return False
    if expect == "ANY_REJECT":
        return got[0] in ("REJECT", "EXCEPTION")
    return got[0] == expect


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", default=r"D:\jc2-bnode-validator-wt")
    ap.add_argument("--staged", default=None)
    ap.add_argument("--live", default=(
        r"C:\Program Files (x86)\Steam\steamapps\common\Overload"
        r"\olmod-0.5.14\GameMod.dll"))
    ap.add_argument("--bnodes", default=(
        r"C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json"))
    ap.add_argument("--base", default="7105327")
    a = ap.parse_args()
    staged = a.staged or os.path.join(
        a.repo, "GameMod", "bin", "Release", "GameMod.dll")

    raw = open(a.bnodes, "rb").read()
    sha = hashlib.sha256(raw).hexdigest()
    check("live bnodes is 06e0a994 (190666 B)",
          sha == LIVE_BNODES_SHA256 and len(raw) == 190666, sha[:8])
    base = json.loads(raw.decode("utf-8"))
    check("live bnodes header 390/1214/4 chains/3 handoffs",
          (base["total_nodes"], base["total_edges"],
           len(base["chains"]), len(base["handoffs"])) == (390, 1214, 4, 3))

    muts = mutations(base)
    tmp = tempfile.mkdtemp(prefix="jc2-bnode-")
    files = []
    for name, (doc, _s, _l) in muts.items():
        p = os.path.join(tmp, name + ".json")
        with open(p, "w") as f:
            f.write(doc if isinstance(doc, str) else json.dumps(doc))
        files.append((name, p))

    harness_src = os.path.join(
        a.repo, "tools", "verify_bnode_validator_harness.cs")
    exe = os.path.join(tmp, "harness.exe")
    r = subprocess.run([CSC, "/nologo", "/out:" + exe, harness_src],
                       capture_output=True, text=True, timeout=300)
    check("harness compiles", r.returncode == 0,
          (r.stdout + r.stderr).strip()[:200])

    runs = {}
    for label, dll in (("staged", staged), ("live", a.live)):
        check(label + " DLL exists", os.path.exists(dll), dll)
        r, results = run_harness(exe, dll, files)
        runs[label] = results
        check(label + " harness ran all %d files" % len(files),
              r.returncode == 0 and len(results) == len(files),
              "rc=%d results=%d" % (r.returncode, len(results)))

    for name, (_doc, staged_expect, live_expect) in muts.items():
        for label, expect in (("staged", staged_expect),
                              ("live", live_expect)):
            got = runs[label].get(name)
            check("%s %s -> %s" % (label, name, expect),
                  verdict_ok(expect, got),
                  "got " + (" ".join(got) if got else "MISSING"))

    # Live file loads identically: same counts AND same graph checksum.
    s_live = runs["staged"].get("live_unmutated", [])
    l_live = runs["live"].get("live_unmutated", [])
    check("live file identical staged vs live DLL (counts+checksum)",
          s_live == l_live and s_live[:1] == ["ACCEPT"],
          "staged=%s live=%s" % (" ".join(s_live), " ".join(l_live)))
    check("live load line values 390/1214/4/3",
          "nodes=390" in s_live and "edges=1214" in s_live
          and "chains=4" in s_live and "handoffs=3" in s_live)
    # Checksum sensitivity control: a mutated graph must differ.
    s_add = runs["staged"].get("add_node", [])
    check("checksum control: add_node graph differs from live graph",
          s_add[:1] == ["ACCEPT"] and s_add != s_live,
          " ".join(s_add))
    check("add_node counts 391 nodes",
          "nodes=391" in s_add)
    check("chains_dropped loads with 0 chains",
          "chains=0" in runs["staged"].get("chains_dropped", []))

    # Source checks: strict constants gone from the validator.
    src = open(os.path.join(a.repo, "GameMod", "GuidebotBnodes.cs"),
               encoding="utf-8", errors="replace").read()
    for pat in ("!= 390", "!= 1214", "ExpectedChain", "kChainNames",
                "expected 390", "cost = 560", "cost = 1195",
                "missing chain"):
        check("source has no %r" % pat, pat not in src)
    for pat in ("recount mismatch", "Chains are optional",
                "non-positive cost", "dangling edge",
                "unresolvable node key"):
        check("source has loud reject %r" % pat, pat in src)
    # Every ParseBnodes reject (return null) is immediately preceded
    # by a Debug.Log reason -- the in-game loudness the harness
    # cannot observe directly (Debug.Log throws outside Unity).
    import re
    body = src[src.index("internal static BNodeGraph ParseBnodes"):]
    body = body[:body.index("internal static bool TryGetChain")]
    returns = list(re.finditer(r"return null;", body))
    unlogged = [m.start() for m in returns
                if "Debug.Log" not in body[max(0, m.start() - 400):m.start()]]
    check("every ParseBnodes reject logs its reason (%d rejects)"
          % len(returns), bool(returns) and not unlogged,
          "unlogged at %s" % unlogged)

    # Perfect-run control: GuidebotSteering.cs untouched vs base,
    # diff confined to GuidebotBnodes.cs + verifier + report.
    def git(*args):
        return subprocess.run(["git", "-C", a.repo] + list(args),
                              capture_output=True, text=True, timeout=120)
    r = git("diff", "--name-only", a.base, "--",
            "GameMod/GuidebotSteering.cs")
    check("GuidebotSteering.cs diff vs %s empty" % a.base,
          r.returncode == 0 and r.stdout.strip() == "",
          r.stdout.strip())
    r = git("diff", "--name-only", a.base)
    changed = [ln.strip() for ln in r.stdout.splitlines() if ln.strip()]
    r = git("status", "--porcelain")
    changed += [ln[3:].strip() for ln in r.stdout.splitlines()
                if ln.startswith("?? ")]
    allowed_prefixes = ("GameMod/GuidebotBnodes.cs",
                        "tools/verify_bnode_validator",
                        "docs/reports/")
    bad = [c for c in changed
           if not any(c.startswith(p) for p in allowed_prefixes)]
    check("diff scope confined (GuidebotBnodes+verifier+report)",
          not bad, "changed=%s bad=%s" % (changed, bad))

    # Staged DLL strings: reject reasons in, canonical gate out.
    dll_bytes = open(staged, "rb").read()
    for pat in (b"loaded bnodes for level", b"recount mismatch",
                b"chains is not an object", b"malformed edge"):
        check("staged DLL contains %r" % pat.decode(),
              pat in dll_bytes or
              pat.decode().encode("utf-16le") in dll_bytes)
    check("staged DLL has no 'expected 390' gate string",
          b"expected 390" not in dll_bytes and
          "expected 390".encode("utf-16le") not in dll_bytes)

    print("\n%d/%d PASS, %d FAIL" % (len(PASS), len(PASS) + len(FAIL),
                                     len(FAIL)))
    if FAIL:
        print("FAILURES: " + ", ".join(FAIL))
    return 1 if FAIL else 0


if __name__ == "__main__":
    sys.exit(main())
