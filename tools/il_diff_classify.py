"""Classifier: every IL-differing method between live and staged GameMod.dll
must be either a FireDamage change or a proven compiler codegen artifact.

Background (measured Dec 3): the live DLL was built with an older C# compiler
than the dotnet SDK 7/8 Roslyn available on DarkCort now (VS Build Tools 2017
is gone; MSBuild 15.0 dir holds only FileTracker). The old compiler emits, in
compiler-generated iterator/Transpiler state machines (types containing d__):
  * Dispose bodies that null the state machine's fields and store -2 to
    <>1__state (new Roslyn emits bare ret / a shortened epilogue), and
  * MoveNext bodies that skip the explicit initobj of struct fields the new
    Roslyn emits (zeroing an already-zero field -- a no-op).
Both are semantically identical; the control proves it: a baseline rebuild of
2e85b4f with the SDK 8 toolchain shows the same 188 differing methods with
ZERO FireDamage methods among them.

Rule (strict, token-level): after normalizing branch-target operands to X, a
differing method is a compiler artifact iff difflib alignment of the two
normalized token streams shows ONLY:
  * deleted/inserted tokens from the cleanup vocabulary
    {ldarg.0:, ldnull:, stfld:*, ldc.i4*, ldflda:*, FE.initobj:*}, or
  * br.s/br <-> ret: swaps (the epilogue shrank, so branches to it become
    direct returns).
Any other token in a diff hunk (a game-logic call, field load, string, ...)
fails the method. FireDamage methods are allowed only as exactly
{FireDamagePatch::ApplyTickDamage, FireDamagePatch::ScanJets} differing, plus (Dec 4 zone job) exactly
{FireDamagePatch::ComputeZone, FireDamagePatch::IsInZone} only-in-staged.

Usage: il_diff_classify.py <live_txt_dump> <staged_txt_dump> [allow_only_in_live]
  allow_only_in_live: optional comma-separated substrings; a method that
  exists only in the live DLL is allowed iff its key contains one of them.
  Used when live carries a temporary additive test build (e.g. the Dec 3
  door-removal test: live d1ae3130 = 1dcc8854 + 9 DoorRemoveTestPatch
  methods, 0 modified methods -- pass "DoorRemoveTestPatch").
Exit 0 iff every differing method is FireDamage (exactly the 2) or artifact,
and every only-in-live method is allowlisted.
Text dumps come from verify_fire_damage_nilhash.ps1 <dll> "" (filter arg).
"""
import difflib
import re
import sys

BRANCH_RE = re.compile(r'^(br|brfalse|brtrue|beq|bne|bgt|blt|bge|ble|leave|switch)([^:]*):.*$')

ALLOWED = ('ldarg.0:', 'ldnull:')
ALLOWED_PREFIX = ('stfld:', 'ldc.i4', 'FE.initobj:', 'ldflda:')


def parse(path):
    d = {}
    key = None
    for line in open(path, encoding='utf-8', errors='ignore'):
        line = line.rstrip('\n')
        if line.startswith('== '):
            key = line[3:].split(' [')[0]
            d[key] = ''
        elif key is not None:
            d[key] = line
    return d


def norm_token(tok):
    m = BRANCH_RE.match(tok)
    if m:
        return m.group(1) + m.group(2) + ':X'
    return tok


def tokens(text):
    return [norm_token(t) for t in text.split(';') if t]


def allowed_tok(tok):
    if tok in ALLOWED:
        return True
    if any(tok.startswith(p) for p in ALLOWED_PREFIX):
        return True
    if tok in ('ret:', 'br.s:X', 'br:X'):
        return True
    return False


def classify(live_text, staged_text):
    """Return (is_artifact, reason)."""
    a = tokens(live_text)
    b = tokens(staged_text)
    sm = difflib.SequenceMatcher(a=a, b=b, autojunk=False)
    for tag, i1, i2, j1, j2 in sm.get_opcodes():
        if tag == 'equal':
            continue
        # Any token touched by a non-equal hunk must be cleanup vocabulary
        # (or a br/ret swap).
        for tok in a[i1:i2] + b[j1:j2]:
            if not allowed_tok(tok):
                return False, f"non-vocabulary token in {tag} hunk: {tok}"
        # A replace hunk must be br/ret only (both sides branch/return).
        if tag == 'replace':
            side_a = a[i1:i2]
            side_b = b[j1:j2]
            brret = ('br.s:X', 'br:X', 'ret:')
            if not (all(t in brret for t in side_a) and all(t in brret for t in side_b)):
                return False, f"replace hunk not br/ret: live={side_a} staged={side_b}"
    return True, "compiler artifact"


def main():
    live = parse(sys.argv[1])
    staged = parse(sys.argv[2])
    allow = [s for s in (sys.argv[3].split(',') if len(sys.argv) > 3 else []) if s]
    only_live = set(live) - set(staged)
    only_staged = set(staged) - set(live)
    diff = [k for k in live if k in staged and live[k] != staged[k]]
    print(f"methods live={len(live)} staged={len(staged)}")
    print(f"only-in-live={len(only_live)} only-in-staged={len(only_staged)}")
    print(f"IL-differing={len(diff)}")
    fails = []
    unallowed_live = [k for k in only_live if not any(a in k for a in allow)]
    if unallowed_live:
        fails.append(f"methods only-in-live (not allowlisted): {sorted(unallowed_live)[:5]}")
    elif only_live:
        print(f"only-in-live all allowlisted ({sorted(only_live)})")
    # Dec 4 (fire-room job): the single-zone change ADDS two FireDamage
    # methods (ComputeZone + IsInZone). Only-in-staged is allowed iff it
    # is exactly those two -- any other new method still fails.
    new_fire = [k for k in only_staged
                if 'FireDamagePatch::ComputeZone' in k or 'FireDamagePatch::IsInZone' in k]
    if len(new_fire) != len(only_staged):
        fails.append(f"methods only-in-staged: {sorted(only_staged)[:5]}")
    elif only_staged:
        print(f"only-in-staged all new FireDamage zone methods ({sorted(only_staged)})")
    fire = []
    artifacts = []
    for k in sorted(diff):
        if 'FireDamagePatch::ApplyTickDamage' in k or 'FireDamagePatch::ScanJets' in k:
            fire.append(k)
            continue
        ok, reason = classify(live[k], staged[k])
        if ok:
            artifacts.append(k)
        else:
            fails.append(f"{k}: {reason}")
    print(f"FireDamage differing (expected exactly ApplyTickDamage + ScanJets): {len(fire)}")
    for k in fire:
        print("   " + k)
    print(f"compiler-artifact differing: {len(artifacts)}")
    names = sorted(k.split('::')[-1].split(' [')[0] for k in fire)
    if names != ['ApplyTickDamage', 'ScanJets']:
        fails.append(f"FireDamage differing set is not exactly ApplyTickDamage+ScanJets: {names}")
    if fails:
        print("CLASSIFIER: FAIL")
        for f in fails:
            print("  FAIL: " + f)
        return 1
    print("CLASSIFIER: PASS")
    return 0


if __name__ == '__main__':
    sys.exit(main())
