# Dec 30 boss-revive3 + HUD arms2 merge onto live 92E5225E -- staged 39E4732F

Jason explicitly: close game if running and deploy. Neither staged DLL
deployed raw over the other; source merged and rebuilt.

- Live before: 92E5225EA3CD524FD0B9FACCF2755AEC313CC2EFB86A9A98938E2FAECF79EB5D
  (226dbea boss+HUD-solid+weapons), game running olmod PID 3116.
- Boss-revive3: branch dec30-bossrevive3-2026-12-30 @ d6bec4c, staged
  8496BA2F (ScriptState.cs counter-poisoning fix + harness + report).
- HUD arms2: branch dec30-hud-arms2-2026-12-30 @ fc2a448, staged 118BFFC4
  (WaveB e057873/WaveC 3b22527 + live 226dbea merge b6a82eb + mesh arms).
- Merge: branch dec30-bossarms-merge-2026-12-30, worktree
  D:\dec30-bossarms-merge-olmod-wt, merge commit ac6b93f (clean ort
  auto-merge of ScriptState.cs; diff vs arms2 = revive3 3 files exactly,
  diff vs revive3 = arms2/Wave file set). Report commit on top (docs only).
- Ancestry verified rc0: live 226dbea, boss b10bbaa + 6a52239, weapons
  c60f0b8, HUD-solid 57dfbf4/ee3a979, HUD-arms2 fc2a448, boss-revive3
  d6bec4c, WaveB e057873, WaveC 3b22527.
- Rebuilt merged DLL: D:\dec30-bossarms-merge-staged\GameMod.dll
  39E4732FFC77795FFC700F7FB912379122584B55E37159B1FA30CC4AD6E4AE4F
  (12,966,400 B), Release rc0, 0 errors, 21 pre-existing warnings.
- Harnesses staged FAILS 0 (11): bossrevive3, hud_arms2, hud_solid,
  hud_arms, hud, bossdisappear, bossrevive2, bossrevive, weaponqueue,
  waveb, wavec. Bad control live 92E5225E: bossrevive3 FAILS 13,
  hud_arms2 FAILS 30, waveb FAILS 10, wavec FAILS 15, bossrevive2 FAILS 2,
  hud/hud_arms/hud_solid FAILS 1 each; bossdisappear/bossrevive/
  weaponqueue FAILS 0 on live (already in live, expected).
  Py hud staged FAILS 0 vs live FAILS 4; py d3_hud FAILS 0.
  Note: first harness run lacked UnityEngine.Networking etc in staged dir
  (revive3 FAILS 12 CALLFAIL, HUD compile CS1070); full dep set copied
  from boss-revive3 staged + CoreModule reference, rerun clean above.
- Gates FAILS 0 (81 checks, 13 warns), smoke L1-L15 + museum FAILS 0,
  dual-root FAILS 0 (tracked=122, shadows=0, diverged=0).
- Saves manifest 33 files identical before/after verify, 6 Slot-1 files
  (Jason original L3 dome save) untouched. Poc 79D9B9CE both roots
  before/after. Bot bolts/BotWeapons not in diff vs live. No .sp/sidecar
  touched, sky N/A.
- Private push olmod-d3 only; origin/upstream untouched.
- Deploy: close Overload (Jason authorized), pin live==92E5225E and
  staged==39E4732F, backup D:\dec30-bossarms-merge-backup\GameMod-92E5225E.dll,
  re-hash live post-deploy, dual-root/smoke post. NOT flight-proven.

Flight brief: (1) F3 HUD: solid mesh arms/framing to both edges, grey
inner windows only, FPS fixed above red 0; log cockpit assembly
rasterized 8 submodels/330 tris, transpiler gated 18. (2) L6 boss from
pre-boss save: door opens ~8s, boss rises, first kill drops fields, tug
grabs Phoenix (attached under tug), boss revives 20/20, second kill one
burst, bar hides, corpse anim, tug escapes WITH Phoenix, escape2,
cinematic, level ends. Fail: tug leaves Phoenix, arms missing/ghosted,
window clear/opaque, jagged edges, FPS shake/clip, no end.
