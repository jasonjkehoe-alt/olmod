# Dec30 boss+weapons merge — staged E121D51C, deploy PIN ABORT (live moved to hud-solid 8BF4939E)

Status: **MERGED + BUILT + VERIFIED + STAGED `E121D51CC8570F91EA703E97B64ABFC42781F43E2B026FD684F4367328F306AA`, NOT deployed, NOT flight-proven.**
Deploy pin was live weapons `62DB4505`; during gates/smoke a parallel hud-solid merge (af916bc = ee3a979 on weapons c60f0b8) deployed `8BF4939E5CA7A558250F58910E85200F9B6DD6EF031AEA3A45CED7B949AB753E` and the game relaunched (olmod PID 31820). Per pin rule this staged DLL was NOT deployed over it — it lacks hud-solid ee3a979. Next merge: b10bbaa (or this branch 6cb8652) onto af916bc/live 8BF4939E, re-verify, deploy only game-closed with that pin.

## Merge
- Boss: b10bbaa (staged 0182E0A4, on HUD-arms e90777f/788E0C5F) — CircularDoor, ClutterAnimation, D3Difficulty, D3Reactors.
- Weapons live: c60f0b8 (59f33cd merged with e90777f, live 62DB4505) — D3Countermeasures, D3GuidedPilot, D3Sidecar, PlayerSecondaries, PlayerWeapons.
- Merge commit 6cb8652 in D:\dec30-bossweapons-merge-olmod-wt, branch dec30-boss-weapons-merge-2026-12-30. Clean, no conflicts (disjoint files). Ancestors verified: b10bbaa, c60f0b8, e90777f all ancestors of HEAD. Diff vs weapons = boss files only; diff vs boss = weapon files only. No bot-bolt files in either diff.

## Verification (staged E121D51C, 12,937,728 B, build 0 errors)
- Harness FAILS 0: bossdisappear, weaponqueue, hud_arms, hud, bossrevive2, bossrevive.
- Controls: live62DB bossdisappear FAILS 27 (weapons/hud PASS); boss0182 weaponqueue FAILS 50 (boss/hud PASS). So staged is the union.
- verify_py weaponqueue FAILS 0; hud FAILS 0.
- Gates FAILS 0 (81 checks, 13 warns); smoke L1-L15 + museum FAILS 0; dual-root FAILS 0 (tracked=122 shadows=0 diverged=0).
- Poc before: both roots 79D9B9CE2C658753A075553CAED02CB8256CFEF1D9C29AB21AE2F418D3381E8E. Saves/Slot1 manifest in staged dir; DLL-only job, no poc/sidecar/.sp writes.

## Deploy
- Script: D:\dec30-bossweapons-merge-staged\deploy_dec30_bossweapons_merge.py — refuses game running, aborts unless live==62DB4505 and staged==E121D51C, backs up live hash-named.
- Run result: REFUSED/ABORT (game running, live 8BF4939E != pin). Live untouched by this job.
