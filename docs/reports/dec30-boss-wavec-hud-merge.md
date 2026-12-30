# Dec30 boss+WaveC onto hud-solid merge — staged 33AB9F01, deploy PIN ABORT (live moved 8BF4939E -> 92E5225E)

Status: **MERGED + BUILT + VERIFIED + STAGED
`33AB9F01DE86F852A91BF5D7ED8188F6360F943D170F1CD722BA027BB24C6D3F`
(12,945,920 B) at `D:\dec30-bosswavec-hud-merge-staged\GameMod.dll`,
NOT deployed, NOT flight-proven.**
Deploy pin was live hud-solid `8BF4939E` (af916bc), game-closed only.
Game was running (olmod PID 31820) through verification; in the deploy
window a parallel boss+hud merge (branch
dec30-boss-hudweapons-merge-2026-12-30 f99f165 = b10bbaa onto
57dfbf4/af916bc, staged D:\dec30-bosshudweapons-merge-staged) deployed
`92E5225EA3CD524FD0B9FACCF2755AEC313CC2EFB86A9A98938E2FAECF79EB5D`
and relaunched (PID 61964). Deploy script aborted on pin mismatch;
live untouched by this job. 92E5225E lacks WaveC a3bffdc (merge-base
with 3b22527 = c60f0b8); this staged 33AB9F01 is its exact superset
(diff vs f99f165 = WaveC files + CLUTTER harness + reports only).
Coordinator: re-pin deploy script EXPECT_LIVE to 92E5225E, deploy
33AB9F01 only game-closed, or merge this branch forward first.

## Merge
- Base: hud-solid 57dfbf4 (report commit on af916bc = ee3a979 HUD
  solid + weaponqueue c60f0b8, live 8BF4939E at start, hash-verified).
- Boss: 6a52239 (b10bbaa boss-disappear on weapons) merged 13b15f7,
  clean. WaveC: 3b22527 (a3bffdc save/load+attach on weapons) merged
  9b29bfc, clean. All disjoint files; ancestors af916bc/6a52239/
  3b22527/b10bbaa/a3bffdc/ee3a979 verified in HEAD.
- Branch dec30-boss-wavec-hud-merge-2026-12-30, worktree
  D:\dec30-bosswavec-hud-merge-olmod-wt. Pushed private olmod-d3 only.
- CLUTTER harness control updated (2fd0f60): bossrevive2
  follow.clutter now expects physical=true (WaveC escort identity,
  L15 lava planes scripted-actor), plus follow.propclutter=true.
  Was "clutter lava plane not physical" control.

## Verification (staged 33AB9F01, build 0 errors, rebuild hash-stable)
- Harness staged FAILS 0: bossdisappear, wavec, hud_solid, hud_arms,
  hud, weaponqueue, bossrevive2 (updated CLUTTER), bossrevive,
  dec28 saveload, dec28 unit2 checkpoint, dec29 turret, dec29 botbeh.
- Controls on live-at-start 8BF4939E: bossdisappear FAILS 27, wavec
  FAILS 15, bossrevive2 FAILS 2 (CLUTTER+PROP_CLUTTER), hud/weapon
  FAILS 0. Staged is the union.
- verify_py hud FAILS 0; weaponqueue FAILS 0.
- Gates FAILS 0 (81 checks, 13 warns); smoke L1-L15 + Weapon Museum
  FAILS 0; dual-root FAILS 0 (tracked=122 shadows=0 diverged=0).
- Poc both roots 79D9B9CE...81E8E before/after. Saves manifest
  33 files identical before/after (6 Slot-1 original L3 dome save
  untouched). Bot bolts untouched (no BotWeapons/Laser diff vs
  af916bc). DLL-only job, no poc/sidecar/.sp writes.

## Deploy
- Script: D:\dec30-bosswavec-hud-merge-staged\deploy_dec30_bosswavec_hud_merge.py
  — refuses game running, aborts unless live==8BF4939E and
  staged==33AB9F01, backs up live hash-named to
  D:\dec30-bosswavec-hud-merge-backup.
- Run result: ABORT live 92E5225E != pin 8BF4939E. Live untouched.

## Flight brief (after re-pinned deploy, quit/relaunch)
L6 boss kill: Phoenix drops, fields drop, revive killable, reveal
door opens at D3 timing, no ghost/double. HUD F3 solid framing +
grey window. Weapons queue behaviours. WaveC: L9 stabilizer seismic
attach + Covert pickup flies-then-carries, L2 shuttle detach/land +
chemical pickup, L6 tug pickup, L15 lava planes move, Lance turret
base solid, bot speed variety/no stacking, scratch save-reload
skins+doors+forcefields+thief, no double bodies/attach children.

## Action split
- You: nothing until coordinator re-pins + deploys game-closed; then flight above.
- Coding agent: staged 33AB9F01 branch above; do not touch poc, Slot 1/saves, bot bolts, upstream.
- Muse: verify live hash after deploy, read flight log boss/attach/pickup lines.
