#!/usr/bin/env python3
"""Granted copy of Jason's L3 dome save (Dec 22 2026).

Copy-only edit of the backed-up slot-1 save: remove the
uncollected quad + afterburner item entities and set
unlock_boost, embed D3Identity {quad, afterburner}. On
load, world derivation (placed vs present) AND identity
merge both grant quad + afterburner. Original untouched.
ASCII only.
"""
import hashlib
import json
import math
import sys

QUAD_POS = (190.4376, 41.5429, 343.8974)
AB_POS = (426.1664, -17.6277, 517.6601)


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


def lzf_compress_literal(inp):
    # Valid LZF: literal runs only (ctrl = len-1 < 32).
    out = bytearray()
    i = 0
    while i < len(inp):
        chunk = inp[i:i + 32]
        out.append(len(chunk) - 1)
        out += chunk
        i += len(chunk)
    return bytes(out)


def item_pos(e):
    go = e["gameObject"]
    t = go.get("transform", {})
    return t.get("localPosition") or go.get("position")


def main(src, dst):
    raw = open(src, "rb").read()
    print("src sha256", hashlib.sha256(raw).hexdigest())
    j = json.loads(lzf_decompress(raw))
    g = j["Game"]
    assert g["LevelInfo"]["LevelFileName"] == "d3_sp_level03"
    ship = g["PlayerShip"][0]["gameObject"]["transform"]
    print("player pos", ship["localPosition"])
    print("shield", g["Player"]["hitpoints"],
          "energy", g["Player"]["energy"],
          "unlock_boost", g["Player"]["unlock_boost"])
    before = len(g["Items"])
    removed = []
    kept = []
    for e in g["Items"]:
        p = item_pos(e)
        hit = None
        if p and math.dist(p, QUAD_POS) < 0.01:
            hit = "quad"
        if p and math.dist(p, AB_POS) < 0.01:
            hit = "afterburner"
        if hit:
            removed.append((hit, e["gameObject"]["name"], p))
        else:
            kept.append(e)
    print("items", before, "->", len(kept), "removed", removed)
    assert sorted(r[0] for r in removed) == [
        "afterburner", "quad"], removed
    g["Items"] = kept
    g["Player"]["unlock_boost"] = True
    j["D3Identity"] = {
        "schema": 1,
        "level": "d3_sp_level03",
        "prim_owned": [True] + [False] * 9,
        "prim_ammo": [0] * 10,
        "prim_selected": -1,
        "quad": True,
        "gunboy": 0,
        "sec_owned": [False] * 10,
        "sec_ammo": [0] * 10,
        "sec_selected": -1,
        "afterburner": True,
        "counters": [0, 0, 0, 0],
    }
    text = json.dumps(j, separators=(",", ":")).encode()
    # Round-trip: decompress(compress(text)) == text, and
    # re-parsed JSON differs from source only as intended.
    comp = lzf_compress_literal(text)
    assert lzf_decompress(comp) == text
    j2 = json.loads(lzf_decompress(comp))
    assert j2["Game"]["Player"]["unlock_boost"] is True
    assert len(j2["Game"]["Items"]) == before - 2
    assert j2["Game"]["PlayerShip"] == g["PlayerShip"]
    assert j2["D3Identity"]["quad"] is True
    open(dst, "wb").write(comp)
    print("dst", dst, len(comp), "B sha256",
          hashlib.sha256(comp).hexdigest())
    # Derivation sim (PlayerWeapons.DeriveOwned /
    # AfterburnerPickup.DecideStartUnlock semantics):
    quad_present = sum(
        1 for e in kept
        if item_pos(e) and math.dist(item_pos(e), QUAD_POS) < 6)
    ab_present = sum(
        1 for e in kept
        if item_pos(e) and math.dist(item_pos(e), AB_POS) < 6)
    print("derivation sim: quad placed=1 present=%d -> "
          "derived=%s; afterburner present=%s -> unlock=%s"
          % (quad_present, quad_present < 1,
             bool(ab_present), not ab_present))
    assert quad_present == 0 and ab_present == 0
    print("GRANTED COPY OK")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
