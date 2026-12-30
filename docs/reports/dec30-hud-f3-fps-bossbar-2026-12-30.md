# Dec 30 HUD: F3 duplicates hidden, FPS top-right, soft-matte transparency, boss health bar — STAGED, deploy REFUSED (game running), NOT flight-proven

**Staged:** GameMod.dll `41773435B43F866E9E874E60B8170D052D8C0203C0ECFE3E9D3A54722CD57A28`
(12,931,584 B) at `D:\dec30-hud-staged\GameMod.dll`, Release build rc0.
**Live unchanged:** `17FA2E05652175436AA2ADB77DAEDF94396EFE9C48D43D40A8ACFC41224B8BD7`
(boss-revive), game running PID 78940 since 09:57 CST — never deployed under it.
**Branch:** `dec30-hud-f3-fps-2026-12-30` off boss-revive HEAD `05a13fa`,
worktree `D:\dec30-hud-olmod-wt`, pushed private `olmod-d3` only.
**Deploy (Jason closes Overload first):**
`python D:\dec30-hud-staged\deploy_dec30_hud.py`
Refuses while running (proven: REFUSED PID 78940, rc2, live untouched),
aborts unless live==17FA2E05 and staged==41773435, backs up to
`D:\dec30-hud-backup\GameMod-17FA2E05.dll`, verifies deployed hash.
**Render proof:** `dec30-hud-work/dec30-hud-render.png` (real embedded D3
art, offline — not flight proof).

## Diagnosis header
- **Log/artifact verified:** live DLL hash on disk 17FA2E05 (above);
  stock `UIElement.DrawHUD` IL dumped from the shipped
  Assembly-CSharp.dll (probe in staged dir): call census primary/
  secondary/armor/energy/reticle/indicators x1, mini backdrop x2,
  digits x3, sprite x3, quad-bar x7, banner text x1, `FPS: `/`Hits: `
  ldstr anchors. Embedded `d3hud_data.bin` alpha census: 77 textures;
  housing/icons/keys 100% opaque, gauge/reticle binary alpha.
- **Trigger anchor:** Jason Dec 30 — F3 D3 HUD up, Overload duplicates
  clutter; FPS centre-screen; HUD transparency scraped/arms wrong;
  boss health/progress visible (L6 Homunculus, general boss class).
- **Control check:** new harness staged **FAILS 0** (53 checks) vs bad
  control live 17FA2E05 **FAILS 37**; verifier py staged FAILS 0 vs
  live+source FAILS 22; old `verify_d3_hud.py` FAILS 0; boss-revive,
  weapon-template, missiles, bot-behavior harnesses FAILS 0 on staged.
  Gates **FAILS 0** (81 checks, 13 warns), smoke L1–L15 + museum
  **FAILS 0**, dual-root **FAILS 0** (no sidecar/.sp touched, sky N/A).
  Saves manifest 33 files identical before/after (6 Slot-1 files =
  Jason's original L3 dome save, untouched). Poc `79D9B9CE…81E8E`
  unchanged both roots. Bot bolts untouched (diff: D3Hud.cs,
  D3Reactors.cs, D3Reticle.cs + 2 tool files + this report).
- **Proven vs open:** proven on disk — DrawHUD duplicate census, FPS
  x=0 centre, hard-key scrape counts (housing 100 px/10 pieces incl.
  77 px hose), soft-matte window/body preservation (sim + harness),
  boss phase/max logic incl. revive reset. Open — flight feel:
  banner hidden while F3 open (panel label is the feedback), boss bar
  placement/size, RAPIDFIRE bar, matte edge look at his resolution,
  FPS/XP spacing top-right.

## Root causes (general, no level literals)
1. **Duplicates:** the five gated stock calls were not the whole set.
   Still drawing over the D3 HUD: `DrawHUDIndicators` (boost bar =
   burn-arc duplicate), inline ±200 mini-bars (ammo/energy/missile
   digits+icons = panel/gauge duplicates), weapon-select banner
   (panel-label duplicate), centre `Hits: <shield>` (gauge duplicate).
2. **FPS centre:** stock DrawHUD never moves pos.x off 0 for the
   `FPS: n` string — centre column, under the reticle.
3. **Transparency scraped:** hard flood-key (housing backdrop ±20,
   icon black ≤24) cut shadow/glow at a binary edge, then
   keep-largest-component deleted disconnected art (housing 100 px,
   77 px hose piece — the "arms"). Transparent texels kept backdrop
   RGB, so bilinear upscale fringed dark. Procedural gauge well disc
   (0.67 alpha) read as an opaque circle D3 never draws.
4. **No boss progress:** boss shields lived only in the ScriptState
   store / log; nothing on screen (stock reactor HP is a different
   entity class).

## Fixes (DLL-only, poc/saves/sidecars untouched)
- **Transpiler 18 retargets** in `D3Hud_UIElement_DrawHUD`, logged at
  runtime (`transpiler gated 18 …`, warning if not 18): 5 existing
  panel/armor/energy/reticle gates + Indicators + FPS + Hits +
  8 mini-bar draws (every DrawOutlineBackdrop/DrawDigitsThree/
  DrawSpriteUI call in DrawHUD is the mini-bar block) + 2 banner
  draws (bar identified by WEAPON_SELECT_NAME load within 32 instrs;
  lock/reactor/cores/guidebot bars untouched). All duplicate gates
  call stock unless `SuppressStock` (F3 open/animating + bound D3
  level + not failed): **F3 closed/off/non-D3 = stock whole.**
- **FPS always top-right:** `DrawFpsGate` repositions to
  `(UI_RIGHT-20, UI_TOP+38)`, right-aligned, one line above stock
  XP/score (UI_TOP+70) — every HUD state, it is a debug readout.
- **Kept unique stock info:** messages, countdown, speedrun timers,
  !LOCK!, missile-lock reticle, damage indicators, guidebot/
  countermeasure wheels, reactor HP, cores, hologuide status,
  XP/score. Overdrive timer (unique half of Indicators) preserved as
  a **RAPIDFIRE bar** above the gauge while F3 open.
- **Soft matte** (`FloodKeyBackdrop` rewritten): minimax/watershed —
  a pixel keys only when its border path never crosses brighter art,
  so enclosed housing window and dark weapon bodies survive; alpha
  ramps with backdrop distance (housing 8–56, icon glow 6–72), RGB
  un-matted, components ≥4 px kept (speckle only dropped).
  `BleedTransparentRgb` on every HUD texture + gauge/reticle/
  element-reticle canvases (bilinear fringe gone). Gauge well disc
  removed. Real D3 art only, existing embedded bin unchanged.
- **Boss health bar** (`D3Reactors.BossBarVisible/Max/Frac/Snapshot`
  + `D3Hud.DrawBossBar`): top-centre bar (36% width, y 8.5%),
  label + cur/max shields, D3 HUD alpha, housing-dark frame/red fill.
  Visible intro/combat/revive phases regardless of F3 (like stock
  reactor HP); **revive max resets to revived pool 20** (`BOSS -
  REVIVED 20 / 20`), never stale 6000. Hides idle/dead/death-anim/
  unbound/stale. General boss class (anim-guard entity), store
  shields are truth, log line on phase/bucket change.

## Earmarks (named, open)
- Weapon-select banner hidden while F3 open — if Jason wants the
  banner back over the D3 HUD, ungate 2 calls (one-line).
- Full-bleed key plaques (PASSKEY/Builders/Collectors/Priest's)
  still draw as cards in the key strip (art-correct card, square).
- HUDVelocity Vel/Max (opt-in menu debug) still centre when enabled;
  Debugging seg text top-left opt-in. Neither is default clutter.
- Boss bar label is sidecar Name upper-cased (`BOSS`); no D3 boss
  bar exists to copy — placement/feel is Jason's flight call.
- Matte thresholds (56/72) tuned on embedded art sim; flight judges.

## Flight brief (after deploy + relaunch, Jason)
1. Any D3 level, F3 on: panels/gauge/reticle only — no stock
   armor/energy bars, no mini ammo/energy/missile digits, no centre
   Hits, no boost bar, no weapon banner (panel name changes instead).
   F3 off: full stock HUD back. FPS top-right either way, above XP.
2. Panels: housing shadow/hose edges fade soft, weapon glow fades,
   window still gray semi-transparent, gauge has no dark disc.
   Pick up rapidfire: RAPIDFIRE bar above gauge while it runs.
3. L6 boss (save before boss door): bar top-centre `BOSS 6000/6000`
   at wake, drains as you hit it, hides at fake death, returns
   `BOSS - REVIVED 20 / 20` full, drains to second kill, then gone.
Fail signs: centre FPS, duplicate digits/bars with F3 on, stock
missing with F3 off, boss bar stale 6000 after revive or stuck on
after death — note which. Log: `transpiler gated 18`, backdrop
keyed lines, `[D3Reactors] boss bar …`.

## Action split
- **You:** close Overload, say deploy (or run the one command), fly
  F3 on/off + L6 boss per brief.
- **Coding agent:** staged 41773435, branch dec30-hud-f3-fps-2026-12-30;
  do not touch poc, Slot 1/saves, bot bolts, upstream.
- **Muse:** after deploy verify live hash 41773435, dual-root/smoke
  post, read flight log for gated-18 + boss bar phase lines.
