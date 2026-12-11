# GuideBot fresh-eyes analysis — Dec 7, 2026

## Flight / Bug Diagnosis Header

- **Log verified:**
  - **Flight 9 (current failure):** `D:\flight-logs\output_log-2026-12-07-guidebot-flight9.txt` (2,297,775 B, 25,014 lines, SHA-256 `19802f7350e098e7…`, 0 NREs). Counts verified directly on disk: `[GuidebotBnodes]` 2,383; `re-entry grace reset` 0; `re-entry grace released` 5; `saved pre-chain goal` 5; `restored pre-chain goal` 5; `chain exit_to_room13 selected` 5 (`exit_to_room46` 0, `room13_to_exit` 0, `room46_to_exit` 0); `GO_TO_KEY` 157; `GO_TO_SURFACE` 2,371; `GO_TO_EXIT` 0; `re-creating path to 0` 8; `re-creating path to 752` 10; `kept path to 752` 25; `no-progress recovery: bot stalled in terrain` 5.
  - **Cross-checked flights:** Flight 3 `output_log-2026-12-06-guidebot-flight3.txt` (26,229 lines), Flight 6 `output_log-2026-12-07-guidebot-flight6.txt` (30,000 lines), Flight 7 `output_log-2026-12-07-guidebot-flight7.txt` (6,784,060 B), Flight 8 `output_log-2026-12-07-guidebot-flight8.txt` (25,529 lines).
  - **Live binaries / data verified on disk (untouched):** Live DLL `C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14\GameMod.dll` (2,116,608 B, SHA-256 `c63fcfb1ba32433d…`, commit `dc6f302`, repo `C:\Users\admin\olmod` HEAD `39efefd`); Live `.sp` `C:\ProgramData\Revival\Overload\d3_sp_level01.sp` (28,540,568 B, SHA-256 `aac15204e3343711…`); Sidecar `C:\ProgramData\Revival\Overload\d3_sp_level01-bnodes.json` (190,666 B, SHA-256 `3aa2c27a212a4e4c…`); Converter intermediate `D:\grunta-outside-wt\output\d3_sp_level01\d3_sp_level01_sp.overload` (1,754 segments, 421 entities); Stock decompile `Assembly-CSharp.dll` (`Robot.cs`, `Overload.Pathfinding`, `Forcefield`).
- **Trigger anchor:**
  - Initial Forcefield #1 drop & exit from Building A: Flight 9 L16633 (`[SwitchRotateOnce] mine_31 switch activated ... fired 2 on-destroy link(s)`), L16642 (`t=39.3s`, bot exits `1706 -> 1707` at `(538.4, 54.1, 569.3)`), L16873–L16948 (bot wedges in `seg 1252` at `(536.0, 66.9, 531.8)` on `leg=1252->1247`, `goal=GO_TO_KEY/752`).
  - Five identical wrong-building capture cycles: Cycle 1 L16948–L17601 (`1252 -> exit_to_room13 -> release seg 1707`), Cycle 2 L21146–L21989 (`1433 -> exit_to_room13 -> release seg 33`), Cycle 3 L22286–L22934 (`1252 -> exit_to_room13 -> release seg 1707`), Cycle 4 L23213–L23846 (`1252 -> exit_to_room13 -> release seg 1707`), Cycle 5 L24143–L24754 (`1252 -> exit_to_room13 -> release seg 1707`).
  - Immediate return to the `1252` wedge after every release: Cycle 2 L21998–L22214 (`seg 32 -> 33 -> 28 -> 1706 -> 1707 -> 1258 -> 1252`), Cycle 3 L22949–L23152 (`1706 -> 1707 -> 1258 -> 1252`), Cycle 4 L23893–L24086 (`1706 -> 1707 -> 1257 -> 1258 -> 1252`), Cycle 5 L24755–L24934 (`1707 -> 1258 -> 1252`).
- **Control check:**
  - Graph connected-component & exact stock BFS audit on `d3_sp_level01_sp.overload` (1,754 segments: 1,285 `All`, 469 `None`; 596 terrain cubes):
    - Non-terrain (indoor) geometry splits into **two completely disconnected buildings**: **Building A (West, 312 segs)** containing `PLAYER_START (220)`, `BOT_SPAWN (216)`, `Room 13 (22–33, 28, 1706, 1707)`, `Door #9 (68)`, `Switch (18)`, and `Forcefield #1 (E#332, seg 28)` with **1** terrain portal (`1707 <-> 1257`); and **Building B (East, 708 segs)** containing **`SECURITY_KEY (E#314, seg 752)`**, `End Switch (755)`, `OM_EXIT (E#28, seg 775)`, `Forcefields #2/#3 (E#333 seg 775, E#334 seg 779)`, and **2** terrain portals (`Room 96/Exit: 1709/1708 <-> 1613` and `Room 46/Valley: 1711/1710 <-> 1414`).
    - Indoor-only BFS (no terrain cubes): `216 -> 752`: **NO PATH**; `68 (Door #9) -> 752`: **NO PATH**; `1706 -> 752`: **NO PATH**; `1708 -> 752`: **41 hops** (through active `E#333` & `E#334`); `1710 (Room 46) -> 752`: **113 hops** (zero forcefields, zero locked doors).
    - Stock BFS (respecting `pf=None`, forcefields passable via `GUIDEBOT_ONLY`): `1707 -> 752` = **60 hops via `1252 -> 1247 -> 1613 -> 1709 -> 1708 -> 775(FF2) -> 779(FF3)`**; even from inside Room 46 (`1710 -> 752`) = **57 hops** by **leaving Building B back outside** to `1708 -> 775`!
    - Forcefield-free BFS (blocking active `775, 779`): `1707 -> 752` = **128 hops via `1257 -> 1322 -> 1387 -> 1447 -> 1442 -> 1437 -> 1432 -> 1427 -> 1423 -> 1422 -> 1421 -> 1415 -> 1414 -> 1711 -> 1710 (Room 46) -> 263 -> 268/269/270 -> 42/807 -> 801/802 -> 799/800 -> 752`** — **0 visits to `1252`, `1613`, `1708`, or `775`**; and from `1710 -> 752` = **113 hops staying indoors**.
    - `BuildBNodeRoute(exit_to_room46)` simulated against the untouched sidecar `d3_sp_level01-bnodes.json`: from `1252`, `1433`, or `1707`, Dijkstra over Room 103 already produces a continuous valley route ending at `[46,0]` (`seg 1710`, Room 46) with max `Y = 56.4–56.9 m` (>10 m below the `Y = 67.5` chunk-11 slab).
- **Proven vs. Open:**
  - **Proven:**
    1. **The team's mental map of D3 Level 1 has been inverted since Flight 6.** Door #9 (`seg 68`) is a **66-segment dead-end switch wing inside Building A** — it does **not** lead to the key (`seg 752`). `Room 13` (`seg 1706/1707`, `[13,1]`) is **Building A's Forcefield #1 exit** (where the bot comes *out*), not a re-entry door toward the key. `seg 1708` is **Building B's end-of-level exit tube (`OM_EXIT`)**, sealed by two active forcefields (`E#333` seg 775, `E#334` seg 779) that only drop at `seg 755` deep inside Building B. **Building B's real, open re-entry door is Room 46 (`seg 1711/1710`, `[46,0]`, `(580.5, 30.4, 444.0)`)** — the exact valley entrance the team already built `TryDescentDestination` (`1355 -> 1711`) and `TryTowerMazeDestination` (`268 -> 270`) for on Nov 29–Dec 2.
    2. **Flight 9's 5-cycle loop is caused directly by `exit_to_room13` flying the bot backwards to Building A's own exit (`1706/1707`)**, after which restored `GO_TO_KEY/752` immediately routes back out `1706 -> 1707 -> 1257 -> 1258 -> 1252` toward Building B.
    3. **Stock Overload's `Forcefield.UpdateSegmentsForForcefields()` is the deeper root cause of BOTH the `1252` wedge and the Room 46 turn-back trap.** Because stock marks active forcefields (`seg 775`, `seg 779`) as `PathfindingType.GUIDEBOT_ONLY` (passable to GuideBot BFS), stock BFS always prefers the **60-hop shortcut through the sealed exit tube (`1708 -> 775 -> 779`, via `1252`)** over the **128-hop open Room 46 entrance (`1711 -> 1710`)** — and even from inside Room 46 (`seg 1710`), stock BFS turns around and leaves Building B (57 hops vs 113 hops).
    4. **Flight 3 ("PASS") never reached the key and never completed an outdoor bnode chain** — both Flight 3 bnode engagements (and Flight 7 & 8's early engagements) were **indoor false triggers** at a geometry gap between `seg 213` and `seg 850` near spawn (`(387.0, 54.8, 455.6)`).
    5. **Flight 9's Cycle 1 brief eastward escape and 21 s `seg 1433` stall** were caused by (a) not invalidating `Global_path` on chain release (so the bot accidentally rode a stale path to `seg 0` into `seg 1387`), followed by (b) Case E steering into the `X=584` eastern hillside (`1432->1427` / `1433->1432`) while `LiftDestinationForTerrain` silently no-ops everywhere beneath the chunk-11 slab.
  - **Open:**
    1. Whether the forcefield-free BFS outdoor leg (`1707 -> 1257 -> 1322 -> 1387 -> 1447 -> 1442 -> 1437 -> 1432 -> 1427 -> 1423 -> 1422 -> 1421 -> 1415 -> 1414 -> 1711 -> 1710`) stalls on the `1432 -> 1427` hillside (`X=584`) or clears it when `1708/775` is excluded — settleable in one offline collision-sim run + one flight.
    2. Whether the Room 46 → Key (`seg 1710 -> 263 -> 268/269/270 -> 42/807 -> 801/802 -> 799/800 -> 752`, 113 hops, including `BLOCKED 917/918` splicing) completes cleanly end-to-end in live flight once the bot reaches `seg 1710` without turning back outside.

---

## Summary (plain English)

For the last four flights (Flights 6–9), we have been perfecting a mechanism that **flies the GuideBot back into the starting building it just left**.

In Descent 3 Level 1, the level consists of **two completely separate indoor buildings** connected only by the outdoor terrain:

- **Building A (West, spawn):** Spawn (`220`), curved tube (`8`), **Room 13** (`22–33`, `1706/1707`), **Door #9** (`seg 68`, a 66-segment dead-end wing holding only the Forcefield #1 switch at `seg 18`), and **Forcefield #1** (`E#332` at `seg 28`, doorway `1706 <-> 1707`, `(539.4, 52.9, 569.5)`). There is **zero indoor path** from Door #9 or Room 13 to the Security Key (`seg 752`).
- **Building B (East, key & exit):** Holds the **Security Key (`seg 752`)**, the end-switch room (`seg 755`), and **two** outdoor portals:
  1. **Upper Exit Tube (`seg 1708 -> 775 -> ... -> 779`, `(676.3, 69.8, 451.2)`):** Sealed at level start by **two active forcefields** (`E#333` in `seg 775` and `E#334` in `seg 779`) that only drop when the player triggers `E#342 -> E#336` at `seg 755` deep inside Building B.
  2. **Lower Valley Entrance — Room 46 (`seg 1711 -> 1710`, `[46,0]`, `(580.5, 30.4, 444.0)`):** **Completely open** (zero forcefields, zero locked doors), leading indoors via `263 -> 268/269/270 (tower maze) -> 42/807 -> 801/802 -> 799/800 -> 752`.

Two bugs combine to make the bot fail in every flight:
1. **Stock Overload's `Forcefield.UpdateSegmentsForForcefields()`** marks active forcefield segments (`seg 775`, `seg 779`) as `PathfindingType.GUIDEBOT_ONLY` (passable to GuideBot BFS). Because `1707 -> 1252 -> 1613 -> 1708 -> 775 -> 779 -> 752` is **60 hops** while the real open route via Room 46 (`1707 -> ... -> 1414 -> 1711 -> 1710 -> ... -> 752`) is **128 hops**, **stock BFS ALWAYS routes the bot into the `1252` wedge toward the impassable exit forcefield** — and even if you drop the bot inside Room 46 (`seg 1710`), stock BFS turns it right back outside (`57 hops` via `1708/775` vs `113 hops` indoors).
2. **The Flight 7 chain-direction fix (`4938805`)** assumed Room 13 / Door #9 was the re-entry door to the key and hardcoded `GO_TO_KEY -> exit_to_room13`. So whenever the bot wedges in `seg 1252` (or `seg 1433`), `exit_to_room13` flies it **back south into Building A (`seg 1707/1706/33`)**, releases, restores `GO_TO_KEY/752`, and stock immediately flies it straight back out `1706 -> 1707 -> 1257 -> 1258 -> 1252` — an exact **5-cycle infinite loop** in Flight 9.

---

## Question 1 — What Is the Actual Current Failure Mode? (Flight 9 Trace)

### Actual Geography Verified Against `d3_sp_level01_sp.overload`

| Feature | Segment(s) | World Coords (m) | Actual Role (Proven on Disk) | Prompt / Report Misconception |
|---|---|---|---|---|
| **Building A Exit (Forcefield #1)** | `seg 28` (`E#332`), `1706 <-> 1707` (`[13,1]`/`[103,0]`) | `(539.4, 52.9, 569.5)` | **Where the bot exits Building A into terrain** once switch `E#326`/`E#335` (`seg 18`) fires. Only terrain portal on Building A. | Reports called this the "re-entry doorway near door #9" and called `1708` the forcefield exit. |
| **Door #9 (`FACTORY1`, `E#9`)** | `seg 68` (via `31 -> 797 -> 798 -> 68`) | `(530.2, 51.1, 576.8)` | **66-segment dead-end wing inside Building A** leading ONLY to `seg 236–262` and switch `seg 18` (`E#335`). **0 paths to key (`752`) without going back out `1706 -> 1707`.** | Prompt/reports/verifiers treated Door #9 as the re-entry door toward the key. |
| **Room 46 (Building B Entrance)** | `1414 <-> 1711 <-> 1710` (`[103,2]`/`[46,0]`) | `(580.5, 30.4, 444.0)` | **The REAL open re-entry door into Building B** (113 hops indoors to `seg 752`, 0 forcefields, 0 locked doors). Never visited in Flights 3–9 (`0` hits in every log!). | Forgotten after Nov 29 (`TryDescentDestination`) / Dec 2 (`TryTowerMazeDestination`). |
| **Upper Exit Tube (`OM_EXIT`)** | `1613 <-> 1709 <-> 1708 <-> 775` (`[103,1]`/`[96,0]`) | `(676.3, 69.8, 451.2)` | **End-of-level exit on Building B's east cliff**, blocked by **two active forcefields** (`E#333` seg 775, `E#334` seg 779) until `E#342 -> E#336` triggers at `seg 755`. | Prompt said *"Forcefield door / exit: seg 1708. The bot comes OUT of the level here."* Bot never came out of `1708` in any flight. |
| **Security Key (`E#314`)** | `seg 752` | `(736.7, 37.0, 420.5)` | Deep inside **Building B**. | Correctly located, but treated as reachable behind Door #9. |

### Complete Chronological Trace of Flight 9 (`output_log-2026-12-07-guidebot-flight9.txt`)

1. **Indoor approach and Forcefield #1 exit (L14641–L16884, `t=15.3s–43.4s`):**
   - Bot spawns in Building A (`seg 216`, L14641), acquires `GO_TO_KEY / goal=752 / special_goal=752` (L14671), navigates cleanly through `seg 8` (Case E + seg-8 chute, L16353) into Room 13 (`seg 25 -> 32 -> 28`, L16454–L16513).
   - Meanwhile, the player enters **Door #9 (`seg 68`)** at `t=36.3s` (L16454), flies into the switch chamber (`seg 237/238`, L16481–L16642), and shoots the Forcefield #1 switch at **L16633** (`[SwitchRotateOnce] mine_31 switch activated ... fired 2 on-destroy link(s)`), disabling `E#332` (`seg 28`).
   - At `t=39.3s` (L16642), the bot exits Building A via `1706 -> 1707` (`L16517 doorway-crossing 1706->1707`, `L16545 doorway-push-through 1706->1707`). Stock BFS (`1707 -> 1257 -> 1258 -> 1259 -> 1252 -> 1247 -> ... -> 1613 -> 1709 -> 1708 -> 775 -> ... -> 752`) immediately drives it north into **`seg 1252`**, where it wedges at `(536.0, 66.9, 531.8)` at `t=43.4s` (L16884–L16885).
   - Meanwhile, the player leaves the switch room via Door #9 (`seg 68`, `t=42.4s`, L16873), exits Building A via `1706 -> 1707`, and **flies outdoors in terrain for the rest of the flight** (`seg 1329 -> 1323 -> 1382 -> 1375 -> ... -> 1283 -> 1434`, L16889–L24974).

2. **Cycle 1 — Stall at `1252` → `exit_to_room13` drags bot back to `1707` → accidental east escape on stale `seg 0` path → 21 s stall at `seg 1433` (L16944–L21142, `t=48.4s–80.5s`):**
   - **L16944–L16952 (`t=48.4s`):** After 5.0 s wedged in `seg 1252`, `NoProgressRecovery` requests the bnode chain. `SelectBNodeChain` logs `chain exit_to_room13 selected (playerInside=True, havePlayer=True) route 5 wps (join 103:15 -> 103:6 via 1 hops ...) goalSeg=1706` (note: player is outdoors in terrain `seg 1375`, yet `playerInside=True`!).
   - **L16953–L17600 (`t=48.4s–52.4s`):** `exit_to_room13` flies the bot **south back to Building A's own exit** (`1252 -> 1251 -> 1322 -> 1329 -> 1707`). While the chain holds `GO_TO_SURFACE`, stock's `GO_TO_SURFACE` case (`Robot.cs:L3632`) sets `special_goal = LevelData.m_near_surface_segment = 0` and rebuilds `Global_path` toward **`seg 0`** `(715.1, 37.8, 394.8)` at **L17499** while the bot is passing through `seg 1329` (`re-creating path to 0 (bot seg 1329 off path)`). That path starts **`1329 -> 1392 -> 1387 -> 1447 -> ...`** (heading **east**!).
   - **L17600–L17601 (`t=52.4s`):** Grace releases in `seg 1707` (`deeper=seg 1252->1707`) and restores `GO_TO_KEY goal=752 special_goal=752` — **without clearing `Global_path` or resetting `sub_move_timer`**.
   - **L17603–L17831 (`t=52.4s–54.4s`):** For 2 full seconds after release, the bot follows the **stale path-to-`seg 0`** (`L17603: dest (568.0, 52.0, 552.0)` = `seg 1387`'s center; `L17609: 1329->1392`), which **by pure accident** flings it east out of `1706/1707` into `seg 1329 -> seg 1387`! When `sub_move_timer` finally expires at **L17831**, the bot is already in `seg 1387`, where stock BFS to `752` avoids `1252` (`1387 -> 1447 -> 1442 -> 1437 -> 1432 -> 1427 -> ... -> 1613 -> 1709 -> 1708 -> 775 -> 752`, 59 hops).
   - **L18178–L21142 (`t=57.4s–80.5s`, 21 s stall in `seg 1433`):** Passing `1437 -> 1432`, Case E (`L18198`, `L18410`: `exit-aligned aim 1432->1427`) aims at `(591.3, 52.0, 494.5)` — into the rising eastern hillside at `X=580–591` (confirmed by Flight 9 `[SKY PROBE]` L24778: terrain at `(587.0, 63.5, 498.9)`). The bot slides up the slope into `seg 1433` (`Y=[56,64]`, `pf=None`, L18336). Every neighbor of `1433` except `1432` below has `pf=None`, so `L18371` builds `1433 -> 1432 -> 1427 -> ...`, and Case E (`L18374: exit-aligned aim 1433->1432`) aims at `(584.0, 54.5, 496.8)` — buried under the hillside. `LiftDestinationForTerrain` fails to lift it because the downward raycast from `dest+40y` hits the chunk-11 slab at `Y=68.0` and the reachability guard rejects `Y=70.5`. The bot stalls at `(580.5, 57.2, 498.6)` for 21 s (the exact Flight 5 `seg 1433` stall; old `stuck-recovery` nudges at L19326 and L20194 reset the 5 s no-progress clock twice).

3. **Cycle 2 — Stall at `1433` → `exit_to_room13` drags bot ALL THE WAY BACK WEST to Building A (`seg 33`) → immediate re-exit into `1252` (L21142–L22282, `t=80.5s–96.5s`):**
   - **L21142–L21148 (`t=80.5s`):** `NoProgressRecovery` fires in terrain `seg 1433` (60 m from Room 46, halfway across the canyon!). `SelectBNodeChain` again picks **`exit_to_room13`** (`join 103:8 -> 103:6 -> 103:0 -> 13:1`, `goalSeg=1706`) — hauling the bot **back west** (`1433 -> 1375 -> 1315 -> 1322 -> 1707 -> 33`) straight back into Room 13!
   - **L21988–L21989 (`t=86.5s`):** Grace releases **inside `seg 33`** at `(538.0, 52.9, 571.8)` (8.6 m from Door #9!) and restores `GO_TO_KEY goal=752 special_goal=752`.
   - **L21993–L22214 (`t=86.5s–90.5s`):** Bot drifts into `seg 32` (`(537.3, 53.1, 572.4)`), still holding the final waypoint `(539.3, 52.9, 569.7)` until **`sub_move_timer` fires `L21998: re-creating path to 752`**. Stock BFS from `seg 32/1707` to `752` **immediately turns the bot right back out of Building A** (`32 -> 33 -> 28 -> 1706 -> 1707 -> 1257 -> 1258 -> 1252`, L21994–L22214) and slams straight back into the **`1252` wedge** at `(536.0, 66.9, 531.8)` (L22216)!

4. **Cycles 3, 4, and 5 — Pure `1252 <-> 1706/1707` oscillation loop (L22282–L24975, `t=96.5s–135.6s`):**
   - **Cycle 3:** Stall `1252` (L22286) → `exit_to_room13` (L22288) → release `1707` & restore `GO_TO_KEY/752` (L22933–L22934) → bot oscillates `1707 <-> 1706 <-> 28` for 1.5 s (L22936–L22948) → `re-creating path to 752` (L22949) → **`L22951: doorway-push-through 1706->1707`** → flies straight back out `1706 -> 1707 -> 1258 -> 1252` (L22957–L23152) → wedged at `(536.0, 66.9, 531.8)`.
   - **Cycle 4:** Stall `1252` (L23213) → `exit_to_room13` (L23215) → release `1707` & restore `GO_TO_KEY/752` (L23845–L23846) → drifts `28 -> 1706` (L23883–L23888) → `re-creating path to 752` (L23893) → **`L23895: doorway-push-through 1706->1707`** → flies straight back out `1706 -> 1707 -> 1257 -> 1258 -> 1252` (L23899–L24086) → wedged at `(536.0, 66.9, 531.8)`.
   - **Cycle 5:** Stall `1252` (L24143) → `exit_to_room13` (L24145) → release `1707` & restore `GO_TO_KEY/752` (L24753–L24754) → **`L24755: exit-aligned aim 1707->1257`** (re-uses prior path to `0` which from `1707` ALSO starts `1707 -> 1257 -> 1258 -> 1259 -> 1252`, then `L24927 re-creating path to 752` in `1252`) → wedged at `(536.1, 66.9, 531.8)` at end of log (L24975).

Out of 97 logged seconds after exiting Building A, the bot spent **33 s wedged in `1252`**, **22 s stalled in `1433`**, **15 s oscillating in `1707/1706/28/32`**, and **0 s anywhere near Room 46 (`1710/1711`, closest = 59.9 m)** or Building B (`key` closest = **174.8 m**). That matches Jason's visual report word-for-word.

---

## Question 2 — Is the Chain / B-Node Frame the Right One? (Stock Engine Analysis)

**No — the current chain framing is fighting a deeper stock-engine pathfinding bug that cannot be solved by patching chain direction, release, or goal-restore.**

### What Stock Overload (Zero Mod) Actually Does Here

Verified directly in decompiled `Assembly-CSharp.dll`:

1. **`Forcefield.UpdateSegmentsForForcefields()` (`Forcefield.cs:204–219`):**
   At level start, stock iterates all active `Forcefield` objects and sets `GameManager.m_level_data.Segments[segmentIndex].Pathfinding = PathfindingType.GUIDEBOT_ONLY;`. When disabled via `Forcefield.Deactivate()` (`Forcefield.cs:180–185`), stock restores `PathfindingType.ALL`.
2. **`Pathfinding.FindShortestPath()` (`Overload.Pathfinding`):**
   Runs a **minimum-hop FIFO BFS** backward from `end_seg` to `start_seg`. Its passability check is:
   ```csharp
   (segmentData.Pathfinding == PathfindingType.NONE && num4 != 0)
   || (segmentData.Pathfinding == PathfindingType.GUIDEBOT_ONLY && !is_guide_bot)
   ```
   Because `is_guide_bot == true`, **the GuideBot's BFS treats every active forcefield as completely open!** (Regular robots are blocked by `GUIDEBOT_ONLY`; GuideBot is not — because in stock Overload's linear single-path mines, this lets the GuideBot lead the player up to a forcefield blocking the only path.)
3. **Why this breaks Descent 3 Level 1 catastrophically:**
   D3 Level 1's Building B has a **short, sealed exit-only tube** (`1708 -> 775 [E#333 FORCE_FIELD] -> ... -> 779 [E#334 FORCE_FIELD] -> 752`, **41 indoor hops**) AND a **longer, open main entrance** (`Room 46: 1711 -> 1710 -> 263 -> 268/269/270 -> 42/807 -> 801/802 -> 799/800 -> 752`, **113 indoor hops**).
   - From `seg 1707` (outside Building A): stock BFS chooses the **60-hop route via `1252 -> 1247 -> 1613 -> 1709 -> 1708 -> 775(FF2) -> 779(FF3) -> 752`** instead of the **128-hop open Room 46 route**.
   - **Even if a chain or teleport drops the bot cleanly inside Room 46 (`seg 1710`), stock BFS from `1710 -> 752` STILL turns the bot 180° back outside into terrain (`1710 -> 1711 -> 1414 -> ... -> 1613 -> 1709 -> 1708 -> 775`, 57 hops vs 113 hops indoors)!**
   - And even if the bot somehow bypassed the `1252` wedge and `1613` slab to reach `1708`, it would slam physically into the **active `BoxCollider` of Forcefield `E#333` (`seg 775`)**, which **cannot be disabled** until the player enters via Room 46, gets the Security Key (`seg 752`), unlocks Door #20 (`seg 736`), and triggers `E#342 -> E#336` at `seg 755`!
4. **What `GO_TO_SURFACE` actually does in stock (`Robot.decompiled.cs:3630–3634`):**
   ```csharp
   case AIGuidebotSubmodeType.GO_TO_SURFACE:
       GuidebotAnimSearching();
       m_guidebot_special_goal_segment = LevelData.m_near_surface_segment;
       GuideBotLeadPlayer(m_guidebot_special_goal_segment);
       break;
   ```
   `GO_TO_SURFACE` is a stock-campaign escape submode for `sp_outer_01`. On any level without a `ScriptHologuidePosition` entity, `LevelData.m_near_surface_segment == 0`. Overwriting `AI_guidebot_submode = GO_TO_SURFACE` in `GuidebotSteering.cs:3897–3902` is the **sole reason** `special_goal` was wiped to `0` in Flight 8 AND why stock ran `CreatePathToSegment(0)` 8 times during Flight 9's chains. There was never any reason to touch `AI_guidebot_submode` to keep the 30 s deactivate timer alive — `DoModeGuidebot` (`Robot.decompiled.cs:3507–3510`) refreshes `m_guidebot_deactivate_timer` for **every** goal submode (`GO_TO_KEY`, `GO_TO_EXIT`, etc.) already, and if the bot were in `GO_TO_PLAYER`/`WANDER`, refreshing `m_guidebot_deactivate_timer` directly (as `GuidebotStuckReturn.cs:293` already does) avoids corrupting stock's submode state machine completely.

### Verdict on the Chain / B-Node Frame

- **B-nodes themselves are NOT useless — their *role* was mis-specified.** D3's Room 103 B-node graph ALREADY contains a clean, slab-free canyon corridor from Room 13 (`[103,0]`) to Room 46 (`[103,2]`, max Y = 56.4 m) that avoids both the `1252` wedge and the `X=584` (`1432/1433`) eastern hillside.
- **However, the chain alone can NEVER fix the bug while stock BFS routes through active forcefields (`775/779`)**:
  - Without fixing stock BFS, any bot released in Room 46 (`seg 1710`) turns right back outside toward `1708/775`.
  - Without fixing chain target selection (targeting Building B's open doorway `Room 46`, not Building A's own exit `Room 13`), any outdoor stall drags the bot back to Building A.

---

## Question 3 — Out-of-the-Box Approaches (Ranked)

*(Note: Excludes already-refuted cube/long-box tunnels, blocking `1252` alone — which still routes to sealed `1708/775` via `1432 -> 1427 -> 1613` — and already-fixed release/goal-restore bugs.)*

### Rank 1 (Foundation Fix — Must Do): Two-Pass Forcefield-Aware GuideBot BFS (OLMod)

- **Idea:** Patch `Robot.CreatePathToSegment` (or `Pathfinding.FindShortestPath` when `is_guide_bot == true`) to run a **2-pass BFS**:
  - **Pass 1:** Temporarily treat every active `Forcefield`'s segment (`ff.gameObject.activeSelf`, except `start_seg` / `end_seg`) as `PathfindingType.NONE`, and call stock `FindShortestPath`.
  - **Pass 2 (fallback):** Only if Pass 1 returns `false` (no forcefield-free path exists), restore those segments to `GUIDEBOT_ONLY` and call stock `FindShortestPath`.
- **Why it works everywhere with zero hardcoding:**
  - Before Forcefield #1 drops (`seg 28` active): Building A is sealed → Pass 1 returns `false` → Pass 2 leads the player to Forcefield #1 (`seg 28`), identical to stock.
  - After Forcefield #1 drops (`E#332` inactive; `E#333`/`E#334` still active): Pass 1 immediately finds the **open 128-hop path via Room 46 (`1707 -> ... -> 1414 -> 1711 -> 1710 -> 263 -> 268/269/270 -> 42/807 -> 801/802 -> 799/800 -> 752`)**.
    - Eliminates `seg 1252` completely (never on the route).
    - Eliminates `seg 1613` / `[103,22]` completely (never on the route).
    - Eliminates `seg 1708` / `775` active forcefield completely.
    - Eliminates the Room 46 turn-back-outside trap (inside `seg 1710`, BFS stays indoors for 113 hops to `752`).
  - After player triggers `seg 755` (`E#336` disables `E#333`/`E#334`): both forcefields are inactive → `GO_TO_EXIT` immediately routes up `779 -> 775 -> 1708` (`OM_EXIT`).
- **Likelihood to work:** **Very High** (solves the exact mathematical root cause of both the `1252` routing and the Room 46 turn-back; only remaining outdoor risk is the `X=584` `1432->1427` hillside, cleanly covered by Rank 2).
- **Risk to rest of level / other levels:** **Very Low** — general rule matching Overload's own semantics ("prefer an open route over an impassable forcefield; only lead to a forcefield if no open path exists"); zero `.sp`/sidecar/segment hardcoding.
- **Cheap test:** 30-second offline sim against live `.sp` `aac15204…` + one flight (see Question 4).

### Rank 2 (Best Companion to Rank 1): Goal-Component-Aware Outdoor B-Node Crossing (`exit_to_room46`) + Remove `GO_TO_SURFACE` Overwrite (OLMod)

- **Idea:** Instead of guessing `exit_to_room13` vs `exit_to_room46` from `playerInside` and nearest-to-bot (which picks Building A's own exit!), choose the outdoor bnode handoff **whose indoor segment can reach `m_guidebot_special_goal_segment` via forcefield-free BFS** (or shortest indoor-only BFS).
  - For `GO_TO_KEY (752)`: `Room 13 (1706)` has **NO** indoor path to `752`; `Exit (1708)` is blocked by active forcefields `775/779`; **`Room 46 (1710)` reaches `752` in 113 forcefield-free indoor hops** → deterministically selects **`exit_to_room46`**!
  - Even better: **no sidecar edit is needed!** As verified above, `BuildBNodeRoute(exit_to_room46)` from `1707`, `1252`, or `1433` ALREADY computes the exact D3 Room 103 canyon path (`103:0/15/8 -> 103:6 -> 103:9 -> 103:4 -> 103:3 -> 103:2 -> 46:0`, max `Y = 56.4–56.9 m`), completely bypassing BOTH `1252` AND the `X=584` (`1432/1433`) hillside!
  - In the same cleanup: (a) stop overwriting `AI_guidebot_submode` with `GO_TO_SURFACE` (keep the bot's actual submode and refresh `m_guidebot_deactivate_timer`); (b) fix `playerInside = (playerSeg >= 0 && !IsTerrainCube(playerSeg))`; (c) guard `s_bnodeGraceSeg` initialization with `!IsTerrainCube(botSeg)`; (d) reset `sub_move_timer = -1f` (force fresh re-path) on chain release; (e) suppress bnode engagement when `botSeg == -1` if the bot is within ~3 m of an indoor segment (`seg 213/850` spawn-gap false trigger!).
- **Likelihood to work:** **Very High** when paired with Rank 1 (guarantees the bot glides down D3's own open canyon straight into Room 46 `seg 1710` even if terrain-cube BFS would clip the `1432/1433` hillside, and then Rank 1 carries it indoors to `seg 752`).
- **Risk to rest of level:** **Low** — reuses existing `BuildBNodeRoute` + untouched sidecar + eliminates 4 known bugs (`GO_TO_SURFACE` wipe, `playerInside` lie, terrain `graceSeg`, spawn-gap false trigger).
- **Cheap test:** Run existing `verify_guidebot_1252_steering.py`'s `run_waypoint_sim` on `BuildBNodeRoute(exit_to_room46)` from `1707` `(538.5, 52.6, 564.2)` against live `.sp` `aac15204…` (takes <10 seconds!) to prove all 6 valley legs raycast/slide CLEAR to `[46,0]`.

### Rank 3 (Out-of-the-Box Proactive Outdoor Mode): Engage the Valley B-Node Corridor Immediately Upon Entering Terrain for Any Cross-Building Goal (OLMod)

- **Idea:** Why wait for a 5-second wall-wedge stall in the coarse 16×8×16 terrain cube grid at all? Whenever the GuideBot enters an outdoor terrain cube (`IsTerrainCube(botSeg)`) and its goal segment is in a **different indoor building** (no terrain-free path from `botSeg`'s last indoor segment to `goalSeg`), immediately fly the D3 Room 103 B-node valley route directly from the exit doorway (`[103,0]`) to the target building's open entrance (`[46,0]`), then hand off to Rank 1's stock indoor pathfinding at `seg 1710`.
- **Why this is structurally cleaner:** Overload's 16×8×16 terrain grid is axis-aligned and unaligned with D3's sculpted canyon slopes (causing `1252`, `1389`, `1433`, `1354`, and buried portal centers), whereas D3's B-node graph was authored specifically to thread the canyon air space. Treating the outdoor canyon as a single B-node bridge between building doorways retires every outdoor terrain steering band-aid in one move.
- **Likelihood to work:** **High** (paired with Rank 1).
- **Risk:** **Low–Medium** — must gate on `TO_GOAL` cross-building objectives so `GO_TO_PLAYER` outdoors still flies directly to an outdoor player rather than forcing a doorway crossing.
- **Cheap test:** Same 10-second collision sim from `1707` `[103,0]` → `1710` `[46,0]` + one flight.

### Rank 4 (Geometry / Converter-Level Fix): Remove or Raise the Erroneous Chunk-11 Collision Slab (`Y = 67.5–68.0`)

- **Idea:** In the converter, investigate and remove/raise the `46,701 m²` horizontal collision slab at `Y = 67.5–68.0` (`Chunk0011`, `X[365.1, 675.5] Z[368.1, 669.0]`) documented in `guidebot-seg1389-steering-fix-2026-11-29.md`.
- **Why it matters beyond GuideBot:** That single phantom ceiling slab (1) creates the `1252` ramp/slab wedge, (2) causes the `1613` `[103,22]` pin whenever `room13_to_exit` / `room46_to_exit` climbs to the exit, (3) **blinds `LiftDestinationForTerrain` over the entire outdoor map** (because downward rays from `dest+40y` hit `Y=68.0` instead of the ground, causing the `1433` buried-aim stall!), and (4) caps the player ship's outdoor flight ceiling at `Y=67.5`.
- **Likelihood to work:** **Medium–High** as a general outdoor fix, **but INSUFFICIENT ALONE** for `GO_TO_KEY`: even with no slab, stock BFS would still fly straight to `1708 -> 775` and hit the active exit forcefield `E#333`! Must still be paired with Rank 1.
- **Risk:** **Medium** — requires converter change, `.sp` rebuild, sky-gate 34/34, and collision re-verification.
- **Cheap test:** Inspect `d3_sp_level01` chunk-11 source face in converter (read-only) to confirm whether it is a stray sky-box cap or ceiling brush before touching the converter.

### Rank 5 (Staged-Objective / Relay Framing, Zero Pathfinding Patch): GuideBot Sub-Goal Relay to Open Entrance (`seg 1710`)

- **Idea:** Instead of patching `Pathfinding.FindShortestPath`, when `GO_TO_KEY` is active and the bot is in Building A or outdoors while `E#333` (`seg 775`) is active, temporarily substitute `goal_seg = 1710` (Room 46) into `GuideBotLeadPlayer` until the bot enters Building B (`seg 1710`/`263`), OR only once it crosses `seg 268` (deep enough inside Building B that indoor distance to `752` beats going back out to `1708`).
- **Why ranked below Rank 1:** Checking the hop counts on disk: from `seg 1710`, `1710 -> 752` via `1708` is 57 hops vs 113 hops indoors, so the relay would have to hold past `seg 268` all the way until `seg 42/807` (where indoor hops = 67 vs going back to `1708` > 70) — brittle and level-specific compared to Rank 1's 15-line general forcefield-aware 2-pass BFS!
- **Likelihood:** **Medium**; **Risk:** **Medium** (level-specific tuning); **Cheap test:** Offline BFS hop check (already shows relay must extend deep into Building B).

*(Also note why **converter-side static `PathfindingType.NONE` on `seg 775/779/1708`** is NOT recommended: statically blocking `1708/775` in `.overload` would break `GO_TO_EXIT` at the end of the level once `E#336` drops those forcefields. Only runtime gating on `Forcefield.activeSelf` — Rank 1 — handles both the key hunt and the final escape.)*

---

## Question 4 — Single Most Informative Experiment to Settle It

**Run ONE offline sim + ONE flight test of Rank 1 (2-pass forcefield-aware BFS, ~15 lines in `CreatePathToSegment`) with a 1-line `Global_path` head/tail log.**

1. **Before building/flying (30 seconds, offline against live `.sp` `aac15204…`):**
   - Run the existing collision sim (`steer_sim.py` + `live_collision_dmesh.py`) on the forcefield-free BFS path from `1707 -> 752` (`1707 -> 1257 -> 1322 -> 1387 -> 1447 -> 1442 -> 1437 -> 1432 -> 1427 -> 1423 -> 1422 -> 1421 -> 1415 -> 1414 -> 1711 -> 1710 -> 263 -> ... -> 752`), AND run `run_waypoint_sim` on `BuildBNodeRoute(exit_to_room46)` from `1707` `(538.5, 52.6, 564.2)` to `[46,0]` `(580.5, 30.4, 444.0)`.
   - **What this immediately settles in <1 minute:**
     - Does the forcefield-free stock BFS path stall on `1432 -> 1427` (the `X=584` eastern hillside seen in Flights 5 & 9), or does it clear down to `1711 -> 1710`?
     - Does `BuildBNodeRoute(exit_to_room46)` fly cleanly from `1707` to `[46,0]` (`seg 1710`) with zero stalls?
     - Once inside `seg 1710` (Room 46), does the existing indoor steering (`TryTowerMazeDestination`, `42->807` doorway/ridge, `801->802`, `799->800`, `SpliceBlockedLegs`) carry the bot all the way to `seg 752` (the key), or is there an indoor blocker left?
2. **One live flight (if sim confirms path):**
   - Deploy 2-pass forcefield-aware BFS (+ Rank 2 if the offline sim shows `1432->1427` stalls), drop Forcefield #1, and inspect the single `Global_path` log line on `re-creating path to 752` at `seg 1707` and `seg 1710`.
   - **Pass criterion:** `Global_path` from `1707` routes to `1711 -> 1710 -> 263 -> ... -> 752` (0 visits to `1252`, `1613`, `1708`, or `775`), enters Building B via Room 46 (`seg 1710`), and stays indoors all the way to `seg 752`.

---

## Question 5 — Everything Missed, Inconsistent, or Contradicted Across Code, Logs, and Reports

Every item below was verified directly on disk (code line, log line, or `.overload` segment graph):

1. **Direct internal contradiction between `guidebot-1252-steering-2026-12-07.md` and its own verifier (`verify_guidebot_1252_steering.py`):**
   - The report (L22) **proved on disk**: *"1707→752 is 61 via 1252→1247. Only the eastern segments (1322, 1387) route east without via 1252."*
   - Yet after the Flight 7 chain-direction fix edited `verify_guidebot_1252_steering.py` (L446–449), the verifier comment claimed the exact opposite without re-running BFS: *"Reaching [103,0] (539.5, 52.8, 569.4) [which is seg 1707!] proves the unblock: ... from which the stock BFS routes to the key WITHOUT via 1252->1247."* That unverified edit hid the exact infinite loop that happened in Flight 9!
2. **All four sim verifiers mocked away the real level graph and stock BFS:**
   - `verify_guidebot_chain_goal_restore.py` (`fly_to_key`, L519–550) tested post-release routing by straight-line lerping `RELEASE_POS -> DOOR9_POS -> KEY_POS` in empty space (no segments, no BFS, no collision!).
   - `verify_guidebot_chain_release.py` (L408–409) hardcoded `self.submode = "GO_TO_KEY"; self.goal_seg = KEY_SEG` inside `GraceSim.tick()` — which was the exact false assumption Flight 8 refuted!
   - `verify_guidebot_chain_direction.py` (L28–31) explicitly noticed that `KEY_POS` is 75 m from the exit end vs 248 m from Room 13 and dismissed 3D distance as "the wrong metric" — without checking that Room 13 is in Building A (disconnected from `752`) while Room 46 is in Building B!
3. **Flight 3 ("PASS") was misdiagnosed in four subsequent reports:**
   - Reports claimed Flight 3 *"proved both bnode chains complete twice"* and *"the bot reached the key via the low eastern route (1322→1387)"*.
   - Actual Flight 3 log (`output_log-2026-12-06-guidebot-flight3.txt`):
     - Bot **never reached the key** (closest = **172.5 m**, L26070 `t=188.0s`, `seg 1354`, `GO_AWAY`).
     - Both bnode engagements (**L14640** `exit_to_room13` and **L21285** `room13_to_exit`) fired **indoors near spawn** at `(387.0, 54.9, 456.8)` — a geometry corner gap between `seg 213` (`X=[388.6, 392.6]`) and `seg 850` (`X=[381.4, 392.6]`) — ran for 12–15 ticks (~1 m), and handed back immediately upon entering `seg 850` (L14653, L21300). Neither chain ever flew an outdoor route in Flight 3.
     - After stalling at `1252`, `GuidebotStuckReturn` flipped the bot to `GO_TO_PLAYER` (L16890, L23745), and it simply followed the player around `1322 -> 1387 -> 1375 -> 1365 -> 1354`.
4. **The indoor `seg 213 -> seg 850` geometry gap also caused Flight 7 and Flight 8's early indoor chain triggers:**
   - In Flight 8 (L14576), `exit_to_room13` engaged at `(387.0, 54.8, 455.6)` (10 s into the level, still in Spawn Building A!) and released 70 ticks later in `seg 109` (`(387.8, 53.3, 464.1)`, **180 m from Door #9**, L14730). Flight 7 triggered at the exact same spot (`L14591`) and got trapped indoors in `seg 154` and `seg 24` because of the grace-reset bug. None of those had anything to do with outdoor re-entry!
5. **The prompt states *"The player never goes outside — the level ends while he is still inside the exit tube"*, which contradicts Flight 9's log:**
   - In Flight 9, the player exited Building A at `t=43.4s` (L16884 `seg 32` → L16889 `seg 1329`) and spent the entire remainder of the flight (`t=44.4s–135.6s`, 91 seconds) flying outdoors in terrain (`seg 1329 -> 1382 -> 1375 -> 1289 -> 1283 -> 1370 -> 1432 -> 1434`).
6. **`playerInside` is broken for outdoor players (`GuidebotSteering.cs:3654–3655`):**
   - `playerInside = (playerSeg >= 0);` lacks `&& !IsTerrainCube(playerSeg)`. Because the outdoor terrain is covered by 596 terrain cubes (`seg 1252`, `1375`, `1434`, etc.), `FindSegmentContainingWorldPosition` returns a valid terrain segment index and `playerInside` evaluates to **`True` even when the player is flying outdoors in the canyon** (logged as `playerInside=True` on all 5 Flight 9 engagements while the player was in `1375`, `1366`, `1323`, `1437`, `1434`!).
   - At Cycles 2 and 5, the outdoor player was closer to Room 46 (`55.3 m`, `74.5 m`) than Room 13 (`85.7 m`, `77.9 m`) — fixing `playerInside` alone would have changed `SelectBNodeChain` at Cycle 2 from `exit_to_room13` to `exit_to_room46`!
7. **Re-entry grace initializes `s_bnodeGraceSeg` inside terrain (`GuidebotSteering.cs:3541–3554`):**
   - On stall-requested engagements from terrain (`1252` or `1433`), the next tick enters `if (botSeg >= 0)` with `s_bnodeGraceSeg < 0` and records `s_bnodeGraceSeg = 1252` (or `1433`) because there is no `!IsTerrainCube(botSeg)` check on grace initialization (only on tick increment at L3569 and release at L3827). Every Flight 9 engagement immediately logs `re-entry: bot inside seg 1252 ... grace holds` (L16958, L21154, L22294, L23221, L24151), and `deeper = (botSeg != s_bnodeGraceSeg)` is then **trivially `true` on the very first non-terrain segment** (`deeper=seg 1252->1707`), defeating the mouth-depth check.
8. **Stale `Global_path` is never cleared on chain release (`GuidebotSteering.cs:3869–3886`):**
   - Restoring `AI_guidebot_submode / m_guidebot_goal_segment / m_guidebot_special_goal_segment` does not invalidate `Global_path` or reset `sub_move_timer = -1f`. Stock keeps flying the chain-era `CreatePathToSegment(0)` path for up to 3 seconds until `sub_move_timer` expires (which is why Flight 9 Cycle 1 accidentally flew east `1706 -> 1329 -> 1387` at L17603–L17830, and Cycles 2–4 hovered in `1707/1706/28` for 1–2 s before rebuilding `752`).
9. **`LiftDestinationForTerrain` (`GuidebotSteering.cs:2427–2457`) is silently dead everywhere beneath the chunk-11 slab (`X[365,675] Z[368,669]`):**
   - Its downward raycast starts at `dest + 40y`, hits the chunk-11 slab top at `Y = 68.0`, computes `lifted = 70.5`, and then the reachability guard (L2453) raycasts from the bot (below the slab) to `70.5`, hits the slab underside at `67.5`, and returns without lifting. That leaves buried terrain targets like `(584.0, 54.5, 496.8)` in `seg 1433` unlifted — directly causing the 21 s `seg 1433` stall in Flight 9 (and 33 s in Flight 5). (A simple fix if terrain-lift is kept: start the downward raycast from `Mathf.Min(dest.y + 40f, botPos.y + 10f)` or cast from just below any overhead ceiling hit via `RaycastAll`.)
10. **Previously built Room 46 indoor infrastructure has never been live-tested since Dec 5:**
    - `GuidebotSteering.cs` already contains `TryDescentDestination` (`1355 -> 1711`, Nov 29), `TryTowerMazeDestination` (`893 -> 894 -> 268 -> 269 -> 270`, Dec 2), doorway entries `42 -> 807`, `801 -> 802`, `799 -> 800`, `RIDGE 807->808->43->804`, and `BLOCKED 915..932` in `d3_sp_level01-guidebot-crossings.txt` — ALL built for the **Room 46 (`1710`) → Key (`752`)** route. Because `1708/775` stole every BFS since Dec 5, none of those segments (`1711`, `1710`, `268`, `42`, `807`) appeared even once in Flights 3–9 (`0` occurrences). Once Rank 1 restores the Room 46 route, expect that indoor stretch (especially `SpliceBlockedLegs` around `917->918`) to get its first real end-to-end flight test.

---

## No-Regression / Scope Note

- **Analysis only — zero modifications to any code, verifier, build, `.sp`, `.zip`, or sidecar.**
- Live DLL (`c63fcfb1…`), live `.sp` (`aac15204…`), sidecar (`3aa2c27a…`), and `C:\Users\admin\olmod` tracked files (`HEAD 39efefd`) are completely untouched. Only this report file was created.

---

## Flight List (for the next fix job, once Jason/Bob choose the approach)

1. Confirm offline (30 s collision sim against `aac15204…`) whether the forcefield-free BFS path (`1707 -> ... -> 1414 -> 1711 -> 1710`) clears `1432 -> 1427` or stalls on the `X=584` hillside, and confirm `BuildBNodeRoute(exit_to_room46)` flies `1707 -> 1710` cleanly.
2. Implement **Rank 1 (2-pass forcefield-aware GuideBot BFS)** — plus **Rank 2 (goal-component-aware bnode selection → `exit_to_room46`, drop `GO_TO_SURFACE` overwrite, fix `playerInside` / terrain `graceSeg` / `sub_move_timer` reset / spawn-gap false trigger)** if the sim confirms `1432->1427` stalls.
3. In live flight:
   - Before Forcefield #1 drops: confirm GuideBot still leads the player from spawn (`216`) up to Forcefield #1 (`seg 28`), and does NOT false-trigger a bnode chain at the `seg 213 -> 850` gap.
   - After Forcefield #1 drops: confirm GuideBot exits `1706 -> 1707`, **never visits `seg 1252`, `seg 1613`, `seg 1708`, or `seg 775`**, enters Building B through **Room 46 (`seg 1711 -> 1710`)**, and stays indoors (does not turn back outside at `1710`) all the way to the Security Key (`seg 752`).
   - After key pickup + `seg 755` switch disables Forcefields #2 & #3 (`775`, `779`): confirm `GO_TO_EXIT` guides the player up the now-open exit tube (`779 -> 775 -> 1708`).

---

## Action Split Footer

- **You (Jason):** Review this fresh-eyes finding — especially the geography correction (Door #9 / Room 13 = Building A switch wing & exit; Room 46 `1710/1711` = real open entrance to Building B & the key; `1708/775` = sealed end-of-level exit tube). Say go on Rank 1 + Rank 2 (or Rank 1 alone first) for the next coding job. No flight needed on the current DLL (`c63fcfb1…`).
- **Coding agent (next job, once Jason says go):** First run the 30-second offline sim check from Question 4 on `1707 -> 1710 -> 752` (forcefield-free BFS + `exit_to_room46` valley route), then build and verify Rank 1 (2-pass forcefield-aware BFS) + Rank 2 (goal-component-aware `exit_to_room46` selection and chain hygiene fixes) in `GameMod/GuidebotSteering.cs` with a verifier that tests the **actual `.overload` BFS graph** (not straight-line mock lerps).
- **Muse (Bob):** Do not deploy anything from this analysis-only pass. Hold off on further flights of `c63fcfb1…` (its 5-cycle loop is fully explained). Once the Rank 1 (+ Rank 2) job lands and passes graph + collision sim verification, deploy and run the single decisive flight checking `1707 -> 1710 (Room 46) -> 752 (key)`.
