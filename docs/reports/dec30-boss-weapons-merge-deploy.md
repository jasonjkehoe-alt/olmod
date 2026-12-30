# Dec 30 boss + HUD-solid + weapons merge — DEPLOYED 92E5225E, NOT flight-proven

**Live now:** `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll`
SHA-256 `92E5225EA3CD524FD0B9FACCF2755AEC313CC2EFB86A9A98938E2FAECF79EB5D`
(**92E5225E**, 12,938,240 B), independently re-hashed on disk after deploy
(staged == live). Backup/rollback:
`D:\dec30-bosshudweapons-merge-backup\GameMod-8BF4939E.dll`
(re-hash `8BF4939E5CA7A558250F58910E85200F9B6DD6EF031AEA3A45CED7B949AB753E`).
Deploy script `D:\dec30-bosshudweapons-merge-staged\deploy_dec30_bosshudweapons_merge.py`
pinned live==8BF4939E + staged==92E5225E, refuses while game running
(proven: REFUSED PID 31820, live untouched; then Jason closed, rerun
DEPLOYED rc0 in the closed gap; game relaunched after, PID 61964, so the
new session is on 92E5225E — quit/relaunch once if unsure).

**Branch:** `dec30-boss-hudweapons-merge-2026-12-30` @ merge `f99f165`
(worktree `D:\dec30-bosshudweapons-merge-olmod-wt`, staged
`D:\dec30-bosshudweapons-merge-staged`), pushed private `olmod-d3` only,
upstream/origin untouched. Ancestry verified on disk
(`merge-base --is-ancestor`, all OK): HUD arms `e90777f`, weapons
`59f33cd`/`c60f0b8` (live 62DB4505), HUD-solid `ee3a979`/`af916bc`/
report `57dfbf4` (live 8BF4939E), boss-disappear `b10bbaa`
(staged 0182E0A4). Merge clean, no conflicts; diff vs 57dfbf4 = boss
files only (CircularDoor, ClutterAnimation, D3Difficulty, D3Reactors,
boss harness + report). BotWeapons/bot bolts untouched. Note: an earlier
boss+weapons-only merge (6cb8652, staged E121D51C, pinned 62DB4505) was
superseded when HUD-solid deployed 8BF4939E — E121D51C must NOT deploy
(it lacks HUD-solid); this DLL supersedes it.

## Verification (all on staged, then gates/smoke/dual-root again on deployed live DLL)
- Build: `dotnet build GameMod\GameMod.csproj -c Release` exit 0,
  0 errors, 21 warnings (pre-existing).
- Harnesses staged **FAILS 0**: bossdisappear, weaponqueue, hud_solid,
  hud_arms, hud, bossrevive2, bossrevive. Bad controls discriminate:
  live 8BF4939E bossdisappear **FAILS 27** (boss fix absent);
  boss-only 0182E0A4 weaponqueue **FAILS 50**, hud_solid **FAILS 6**,
  hud_arms FAILS 4, hud FAILS 1 (weapons/HUD-solid absent).
  Py verifiers weaponqueue + hud **FAILS 0**.
- Gates **FAILS 0** (81 checks, 13 warns) pre + post deploy.
- Smoke L1–L15 + Weapon Museum **FAILS 0** pre + post deploy.
- Dual-root **FAILS 0** (tracked=122, shadows=0, diverged=0) pre + post.
- Saves manifest 33 files identical before/after/post-deploy,
  6 Slot-1 files (Jason's original L3 dome save) untouched.
  Poc `79D9B9CE…81E8E` unchanged both roots. DLL-only deploy;
  no .sp/sidecar/poc/save change.

## Flight brief (Jason, relaunch if needed, load pre-boss L6 save)
1. **L6 boss:** reveal door visibly slides open over ~8 s (not vanish/
   snap), boss rises, combat ~14 s; ONE boss, no ghost double; boss bar
   top-centre drains; first kill (Vauss fine): fake death visible,
   Phoenix/escape forcefields drop, tug descends/grabs Phoenix, boss
   revives at 20 shields and charges; second kill real; tug escapes,
   level ends. Fail: door snaps, ghost double, boss disappears at first
   kill, fields stay up, no tug/end.
2. **HUD (F3 on):** framing/arm/hose SOLID, no holes/speckle; inner
   LASER/CONCUSSN window grey translucent (not clear); FPS fixed label
   just above red afterburner 0; no duplicate stock HUD clutter.
3. **Weapons (museum):** Homing ONE missile; Cyclone visible swarm, no
   purple; Black Shark wall-hit gravity well pulls; Guided gyro/mouse
   steer; Vauss/MassDriver tracer colour clean; Fusion charge ramp;
   Mega speed; mines shootable; F7 wheel highlight incl down+right.

## Action split
- **You:** fly L6 boss + HUD + museum per brief; note any fail sign.
- **Coding agent:** done, deployed 92E5225E; do not deploy E121D51C or
  0182E0A4 raw over this; poc/Slot1/saves/bot-bolts/upstream untouched.
- **Muse:** read flight log for `SetPosition drive f=0 -> 1 over 8s`,
  clutter boss owned/skipped, `lethal blow clamped ... stockScale=`,
  guard 210, script57 fields DOWN, follow_path TugPathIn, REVIVED 20,
  end_level; HUD `backdrop keyed monitorhousing: 1953/16384`,
  `transpiler gated 18`; weapons suppressed_duplicates, gravity well,
  FULL CHARGE. Not flight-proven until Jason flies.
