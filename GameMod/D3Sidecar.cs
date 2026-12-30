using Newtonsoft.Json.Linq;
using Overload;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace GameMod
{
    // D3 sidecar loader (Universalization Phase 2b-1, Dec 11, 2026).
    //
    // Contract: docs/sidecar-contract.md in the converter repo
    // (schema_version 1). One JSON sidecar per D3-converted
    // single-player level, "<level_tag>-sidecar.json", emitted by the
    // converter loose beside the level's .sp and bound to the .sp
    // from the same convert. This loader is the first DLL consumer
    // infrastructure; SwatterAim + SwatterHp are the first consumers
    // (swatters[]), DataClawMotion + LoginAlarm the second
    // (consoles[] / claws[] / alarm, Phase 2b-2), TrapdoorMotion
    // the third (pits[], Phase 2b-3), DoorPropMirror the fourth
    // (doors[], Phase 2b-4), LaserLookSound + LaserPickupUpgrade
    // the fifth (sidecar presence as the D3-level gate, plus
    // pickups[] role super_laser, Phase 2b-5), RelentlessGoblin
    // the sixth (relentless_spawns[], Phase 2b-6), RotatingLights
    // the seventh (terrain_bounds, Phase 2b-7). Later consumers
    // extend SidecarData section by section -- the parsed root is
    // retained for that.
    //
    // Resolution is STRICT and per-level only (contract section 1):
    // exactly "<Level.FileName>-sidecar.json" in the directory of the
    // loaded level's file (next to its .sp). There are deliberately
    // NO fallbacks: no "<Mission.FileName>-sidecar", no bare
    // "sidecar", no OLMODDIR / Config.OLModDir override, and no zip
    // entry try. Those fallback shapes are the verified
    // contamination paths in the older loaders (GuidebotBnodes,
    // DoorSkinFix, MatcenSkinFix, PresetData): a level missing its
    // own sidecar silently loads another level's data. The loose
    // file beside the .sp is authoritative; the copy inside the
    // level zip is packaging, not a load path. A level with no
    // sidecar beside its .sp is not a D3-converted level (or the
    // deploy is incomplete) and gets NO D3 sidecar behaviour.
    //
    // Binding enforcement (contract section 2 -- header presence
    // without enforcement is the verified bnodes failure mode):
    // format must be "D3SIDECAR", schema_version must be a version
    // this loader understands (1), level_tag must equal the loaded
    // level's file name, sp_file must name that level's .sp,
    // sp_segment_count must equal the loaded level's segment count
    // (GameManager.m_level_data.Segments.Length), and sp_sha256 must
    // equal the SHA-256 of the .sp file when that file can be
    // hashed. If no .sp file can be located to hash (a load path
    // this loader does not know), checks 1-3 still apply and the
    // hash gap is logged loudly, never silent (contract section 2
    // item 4). A .sp that exists but cannot be read is a refusal,
    // not a gap.
    //
    // Refusal semantics: log loudly naming the reason, return null,
    // consumers treat the sidecar as absent (feature off). NEVER
    // fall back to hardcoded literals (they are being deleted
    // consumer by consumer), to another file, or to a partial
    // parse. A stale sidecar beside a newer .sp refuses -- that is
    // correct behaviour; the pair must deploy from the same
    // convert. Loading never crashes the game: missing file,
    // malformed JSON, wrong schema, unreadable .sp -- all refuse
    // cleanly with a log line.
    //
    // Caching: one result (data or refusal) per level identity
    // (file name + file path + zip path), same pattern as
    // GuidebotBnodes, so a refusal logs once per level instead of
    // spamming per robot / per frame. The one non-cached outcome is
    // "level geometry not ready yet" (m_level_data / Segments not
    // populated): that returns null transiently and retries on the
    // next consumer call, because caching it would poison the level
    // if a consumer ever runs before geometry is set. Consumers run
    // at level init (ReadPresetData postfix, Robot.Start), when
    // geometry is expected to be present.
    //
    // ParseAndValidate is deliberately free of game state and
    // logging (it returns the refusal reason), and LogSink is a
    // capture seam, so the offline verifier harness can drive the
    // exact shipped loader (Get() included, with fake level state)
    // against synthetic / perturbed / malformed / missing sidecars
    // and decoy fallback files. Get() is the only entry point game
    // code uses.
    internal static class D3Sidecar
    {
        private const int kSchemaVersion = 1;
        private const string kFormat = "D3SIDECAR";

        // Sections the contract says are always present
        // (schema_version 1). Presence is required even for sections
        // no consumer reads yet: a truncated sidecar must refuse,
        // not half-load. Deep validation of a section lands with
        // its consumer.
        private static readonly string[] kRequiredArraySections = new string[]
        {
            "doors", "circular_doors", "pits", "consoles", "claws",
            "swatters", "pickups", "matcens", "forcefields",
            "relentless_spawns", "guidebot_legs",
        };

        internal class SwatterRecord
        {
            public Vector3 Pos;
            public string EnemyType;
            public int Segnum; // -1 when the record carries none
        }

        // consoles[] record (contract section 4): one list serves
        // DataClawMotion (role selects the animation variant) and
        // LoginAlarm (the alarm record resolves to one of these).
        // Role is primary_console | left_console | right_console |
        // console; the named roles are unique per level (validated
        // below), generic "console" records may repeat.
        internal class ConsoleRecord
        {
            public string Role;
            public string Name; // D3 object name, may be null
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public int MineIndex; // -1 when the record carries none
        }

        // claws[] record (contract section 4). Deep-validated and
        // exposed; DataClawMotion consumes the positions (Dec 23,
        // 2026): the touched console pairs with its nearest
        // claws[] record and the carrier must sit on that record,
        // because the moving_sm0 child name is shared by bot rigs
        // and nearest-to-console search animated a live RAS1
        // instead of the Right claw. A malformed section refuses
        // like any other.
        internal class ClawRecord
        {
            public string Name; // D3 object name, may be null
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public int MineIndex; // -1 when the record carries none
        }

        // pits[] record (contract section 4): trapdoor pits,
        // role trapdoor_pit. The role is what separates these
        // mine_26 carriers from circular_doors[] (same mine
        // index, different section -- circular-door records are
        // never parsed into this list, so TrapdoorMotion cannot
        // fire on one). Pos is the emitted prop position
        // (converter-adjusted; ~1.1 m in Y from the raw D3 door
        // position), which is where the carrier sits in the
        // scene and where the deleted 2-dp literals pointed.
        internal class PitRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public int MineIndex; // -1 when the record carries none
            public string D3Type; // may be null
            public DoorSoundsRecord Sounds; // Wave 2B, may be null
        }

        // doors[] record (contract section 4): one per emitted
        // door -- native DOOR entities (role door) plus static
        // prop doors with no DOOR entity (role static_prop_door).
        // Kinematics is the door model table carried per door
        // (motion_kind, travel, open/close/stay, leaf/latch names);
        // null kinematics means "stock motion, no prop mirroring"
        // (contract section 4), never zero travel. A circular_door
        // record belongs in circular_doors[], never here: smuggled
        // into doors[] it is malformed data and refuses whole,
        // exactly like a circular role inside pits[].
        // One hatch-slab panel: prop child name + PANI travel
        // in model space (metres, signed).
        internal class SlabPanelRecord
        {
            public string Name;
            public Vector3 Travel;
        }

        internal class DoorRecord
        {
            public string Role; // door | static_prop_door
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string Prefab; // stock prefab, may be null
            public string D3Type; // may be null
            public int MineIndex; // -1 when the record carries none
            public int Portal; // -1 when the record carries none
            public string Lock; // may be null
            // DF_LOCKED doorway initial state (Dec 18 2026
            // L3 RadioDoor): kinematics.initial_locked.
            // ScriptState applies LockType=LOCKED at
            // StartLevel when Lock is NONE/null; key locks
            // (LEVELn) own their door. Absent = false.
            public bool InitialLocked;
            public bool HasKinematics;
            public string MotionKind; // slide|split|iris|swing|static|circular
            public string MotionAxis; // may be null
            public bool TravelIsSplit;
            public float TravelM; // scalar travel (slide/iris/...)
            public float TravelUp; // split travels
            public float TravelDown;
            public float TravelLeft;
            public float TravelRight;
            public float OpenS;
            public float CloseS;
            public float StayS;
            public float LatchTravelM; // 0 when none
            public string D3Model; // may be null
            public string Route; // stock | static_prop, may be null
            public string LeafName; // slide leaf, may be null
            public string TopLeafName; // split leaves, may be null
            public string LeftLeafName;
            public string RightLeafName;
            public string BottomLeafName;
            public string CenterLeafName; // nested center, may be null
            public string LatchName; // may be null
            public List<IrisPanelRecord> IrisPanels; // iris only
            public DoorSoundsRecord Sounds; // Wave 2B, may be null
            // Hatch slab mirror (Dec 22 2026, Jason L3 room 44
            // floor hatch): kinematics.slab_panels [{name,
            // travel:[x,y,z]}] + prop_mirror_model + per-door
            // hatch_slab gate from the converter. Armed only
            // when hatch_slab is true (door plane horizontal);
            // vertical doors of the same type stay stock.
            public List<SlabPanelRecord> SlabPanels;
            public string PropMirrorModel; // may be null
            public bool HatchSlab;

            // True iff DoorPropMirror can mirror this door: a
            // native door whose kinematics route is the stock door
            // (the invisible stock door keeps blocking/locking and
            // the prop mirrors it) with a motion kind the mirror
            // implements (slide = one leaf + optional latch;
            // split = four leaves) and the leaf names to find the
            // prop's leaves by. Everything else -- static prop
            // doors, static/iris/swing/circular kinds, null
            // kinematics, missing leaf names -- is stock motion
            // with no prop mirroring, by data, not by position or
            // room number.
            // One iris panel (Dec 22 2026 Covert H): PANI travel
            // vector XOR RANI rotate_deg about local Z at pivot.
            internal class IrisPanelRecord
            {
                public string Name;
                public Vector3 Travel;
                public bool HasTravel;
                public float RotateDeg;
            }

            public bool IsMirrorable
            {
                get
                {
                    if (Role != "door" || !HasKinematics ||
                        OpenS <= 0f || CloseS <= 0f)
                        return false;
                    // Hatch slab: route is kinematics_only (the
                    // type is not a stock-route skin door), so
                    // the slab fields are the gate, not Route.
                    if (HatchSlab && SlabPanels != null &&
                        SlabPanels.Count > 0 &&
                        !string.IsNullOrEmpty(PropMirrorModel))
                        return true;
                    if (Route != "stock")
                        return false;
                    if (MotionKind == "slide")
                        return !TravelIsSplit && TravelM > 0f &&
                            !string.IsNullOrEmpty(LeafName);
                    if (MotionKind == "iris")
                    {
                        if (IrisPanels == null || IrisPanels.Count < 4)
                            return false;
                        for (int i = 0; i < IrisPanels.Count; i++)
                        {
                            IrisPanelRecord p = IrisPanels[i];
                            if (p == null || string.IsNullOrEmpty(p.Name))
                                return false;
                            if (!p.HasTravel && p.RotateDeg == 0f)
                                return false;
                        }
                        return true;
                    }
                    if (MotionKind == "split")
                        return TravelIsSplit &&
                            TravelUp > 0f && TravelDown > 0f &&
                            TravelLeft > 0f && TravelRight > 0f &&
                            !string.IsNullOrEmpty(TopLeafName) &&
                            !string.IsNullOrEmpty(LeftLeafName) &&
                            !string.IsNullOrEmpty(RightLeafName) &&
                            !string.IsNullOrEmpty(BottomLeafName);
                    return false;
                }
            }
        }

        // pickups[] record (contract section 4): every emitted
        // ITEM. Role is super_laser | security_key |
        // security_pass | pickup. The super_laser record(s) are
        // the single source for LaserLookSound (pickup item mesh)
        // + LaserPickupUpgrade (tier upgrade gate) -- the R88
        // position literal those two files duplicated. Consumers
        // key on role, not item_type alone (contract section 4:
        // security passes emit as ENERGY with the role preserved
        // via d3_name); the runtime ItemType check stays in the
        // consumer (WEAPON_REFLEX for the Super Laser).
        internal class PickupRecord
        {
            public string Role;
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string ItemType; // Overload item type, may be null
            public string D3Name; // D3 object name, may be null
            // D3 generic ammo_count (Wave 1C pickup amounts);
            // -1 when the sidecar carries none (older sidecar,
            // unknown D3 name, non-powerup page).
            public int D3AmmoCount;
            // Wave 3 player guns: D3 primary index 0-9 for
            // role player_gun/player_ammo (and super_laser=5);
            // -1 when the pickup is not a primary identity.
            public int PlayerWeaponIndex;
            // D3 secondaries (Dec 16, 2026): missile index
            // 0-9 for role player_secondary; -1 otherwise.
            public int PlayerSecondaryIndex;
            // Dec 22 2026 upgrade-screen removal: identity
            // provenance + secret flag. identity_via
            // "secret_orb" marks the converter-invented L1
            // secret globes (no D3 object) that
            // D3UpgradeScreen removes; real D3 carriers carry
            // "entity". Typed-or-null on parse; older sidecars
            // without the keys read null/false.
            public string IdentityVia;
            public bool Secret;
        }


        // forcefields[] record (Dec 15 2026, L2 flight): one per
        // emitted PROP:FORCE_FIELD. Kind is the D3 gate the
        // converter classified from the level .cpp (switch /
        // destroy_count are stock-wired in the .sp; pass /
        // trigger / initial_down are consumed by
        // ForcefieldGates; timer/permanent stay up, drop named
        // in the convert log). Older sidecars (L1) carry no
        // kind -- Kind null, consumer leaves the field alone.
        internal class ForcefieldRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string Kind; // may be null (older sidecar)
            public string Room; // D3 room name, may be null
            public int Portal = -1; // D3 portal index in Room
            // Dec 27 L6 flight2: script-addressed
            // identities (room|portal) centre-aliased
            // onto this physical field (BPuzz shell
            // rooms, PriestIconRoom faces). Room is
            // own name or first alias.
            public string[] Aliases;
            public bool InitialUp;
            public string[] PassOwners; // kind=pass, else null
            public bool InitialDown;
            public bool HasDropTrigger;
            public Vector3 DropTriggerCentre;
            public float DropTriggerRadius;
            public bool HasRaiseTrigger;
            public Vector3 RaiseTriggerCentre;
            public float RaiseTriggerRadius;
            // Portal face size in metres (Dec 15 2026
            // flight-2 defect 6); 0 = old sidecar, no scale.
            public float WidthM;
            public float HeightM;
            // Dec 29 2026 shape: exact D3 portal polygon
            // (Overload coords) + unit normal. Null on old
            // sidecars -> bbox scaling fallback, named.
            public Vector3[] Poly;
            public Vector3 Normal;
            public bool HasNormal;
        }

        // player_weapons[] record (Wave 3 identity core,
        // Dec 14 2026): one per D3 primary from the extra.hog
        // SHIP page. Carrier is the Overload WeaponType name
        // the identity rides; EMD/Omega share CRUSHER.
        internal class PlayerWeaponRecord
        {
            public int Index;
            public string Name;
            public string Ship;
            public string Carrier;
            public bool SharedCarrier;
            public bool FireBuilt;
            public int FireFlags;
            public int MaxAmmo;
            public float EnergyUsage;
            public float AmmoUsage;
            public int BatteryFlags;
            public int[] Masks;
            public float[] Waits;
            public int QuadMask;
            public string WeaponPageName;
            public string FireImage;
            public float PlayerDamage;
            public float GenericDamage;
            public float ImpactGenericDamage;
            public float DamageFactor;
            public float SpeedMps;
            public float AppliedSpeedMps;
            public float LifeS;
            public float AppliedLifeS;
            public string VisualKind;
            public string FiringSoundName;
            public string ReleaseSoundName;
            // D3 sound-page import_volume per slot (Dec 17
            // 2026 audio volumes): D3 scales the sample data
            // by this at load (soundload.cpp), so a byte-exact
            // staged wav must play at this gain to match D3.
            // Default 1 = older sidecar / silent slot (the
            // pre-fix behaviour, never a refusal).
            public float FiringSoundVolume = 1f;
            public float ReleaseSoundVolume = 1f;
            public float[] PerGunpointSoundVolumes;
            public string PickupGeneric;
            public int PickupAmmoCount; // -1 = none carried
            public string PickupModel;
            // Napalm burn block (null in sidecar = all zero):
            // seconds added per hit, cap, tick interval, DPS.
            public float BurnSecondsPerHit;
            public float BurnCapS;
            public float BurnTickS;
            public float BurnDpsGeneric;
            public float BurnDpsPlayer;
            // Fire-consumer block (Wave 3 rest, Dec 14): kind
            // selects the consumer shape; absent fire block
            // (older sidecar) = FireKind null, identity-only.
            public string FireKind;
            public bool OnOff;
            public float QuadAmmoScalar = 1f;
            public float QuadWaitScalar = 1f;
            public bool Persistent;
            public float ChargeRampTimeS;
            public float ChargeRampMult;
            public float ChargeScalarCap = -1f; // -1 = no cap
            public float ZoomFovTarget;
            public float ZoomDelayS;
            public float ZoomFullS;
            public float ZoomStayS;
            public float ElecRangeM;
            public float ElecConeDot;
            public float ElecDpsGeneric;
            public float ElecDpsPlayer;
            public float ElecEnergyPerS;
            public float ElecLeechFrac;
            public float ElecLeechCap;
            public float ElecArcWidthM;
            public bool HasHoming;
            public float HomingFovDot;
            public float HomingMaxDistM;
            public float HomingThrustTimeS;
            public float HomingTerminalSpeedMps;
            public float HomingStrength;
            public bool HomingSilent;
            // Weapon-page physics (Dec 20 2026 homing):
            // already in deployed sidecars, parser never
            // read them. D3Homing derives turn rate /
            // terminal speed from these.
            public int PhysFlags;
            public float PhysMass;
            public float PhysDrag;
            public float PhysFullThrust;
            public float PhysRotdrag;
            public float PhysFullRotthrust;
            public float DeformTimeS;
            public float DeformRange;
            // Visual recipe (planar ring diameter/alpha/color)
            // + weapon light RGB for arc/ring tinting.
            public float VisualDiameterM;
            public float VisualAlpha = 1f;
            public Color VisualColor = Color.white;
            public Color LightColor = Color.white;
            // Weapon pipeline (Dec 14): page alpha + light range
            // from weapon_page (already in deployed sidecars;
            // parser just never read them). LightRangeM 0 =
            // absent, consumer keeps the carrier range.
            public float PageAlpha = 1f;
            public float LightRangeM;
        }


        // player_secondaries[] record (Dec 16, 2026): one per
        // D3 missile from the extra.hog SHIP page (ship
        // weapons 10-19). Carrier is the Overload MissileType
        // name the identity rides; Homing/Guided share HUNTER,
        // Impact Mortar/Napalm Rocket share TIMEBOMB.
        internal class PlayerSecondaryRecord
        {
            public int Index;
            public string Name;
            public string Carrier;
            public bool SharedCarrier;
            public string Kind;
            public string MeshKey;
            public int MaxAmmo;
            public float[] Waits;
            // Battery gunpoint masks (Dec 21 2026 D3
            // reticle); null on older/malformed sidecars,
            // never a refusal.
            public int[] Masks;
            public string WeaponPageName;
            public string FireImage;
            public string HudImage;
            public string IconName;
            public float PlayerDamage;
            public float GenericDamage;
            public float ImpactPlayerDamage;
            public float ImpactGenericDamage;
            public float DamageFactor = 1f;
            public float SpeedMps;
            public float LifeS;
            public float ExplodeSizeM;
            // Weapon-page explode art (Dec 21 2026):
            // already in deployed sidecars, parser now
            // reads them for D3WeaponExplosion.  Null/0
            // on older sidecars = stock carrier visual.
            public string ExplodeImage;
            public float ExplodeTimeS;
            public float ImpactSizeM;
            // Dec 29 2026 triage splash: weapon-page
            // impact_time (shockwave front duration);
            // lenient, absent = 0 instant.
            public float ImpactTimeS;
            public float PageAlpha = 1f;
            public Color LightColor = Color.white;
            public float LightRangeM;
            public string Smoke;
            public string FireSoundName;
            public string FireSoundFile;
            // Weapon-page sound[0] import_volume (Dec 17 2026
            // audio volumes); default 1 = older sidecar.
            public float FireSoundVolume = 1f;
            public string PickupGeneric;
            public int PickupAmmoCount; // -1 = none carried
            public string PickupModel;
            // 4-pack pickup variant (Dec 16, 2026 missile
            // packs): D3 pack generic name (4packConc etc),
            // its ammo_count and pack item mesh key; all
            // null/-1 when the identity has no pack generic
            // or the sidecar predates pickup_pack.
            public string PickupPackGeneric;
            public int PickupPackAmmoCount = -1;
            public string PickupPackModel;
            public string PickupPackItemMeshKey;
            // Homing block (null in sidecar = all zero/false).
            public bool HasHoming;
            public bool Guided;
            public float HomingFovDot;
            public float HomingMaxDistM;
            public float HomingStrength;
            public float HomingThrustTimeS;
            // Weapon-page physics + page homing fields
            // (Dec 20 2026 homing; already in deployed
            // sidecars). Page fields let the consumer
            // derive Mega homing (PF_HOMING set, homing
            // block null in older sidecars) and reject
            // Smart main-missile homing (PF_HOMING clear).
            public int PhysFlags;
            public float PhysMass;
            public float PhysDrag;
            public float PhysFullThrust;
            public float PhysRotdrag;
            public float PhysFullRotthrust;
            public float PageHomingFov;
            public float PageThrustTimeS;
            // Spawn/submunition block (null = none).
            public string SpawnName;
            public int SpawnCount;
            public float SpawnGenericDamage;
            public float SpawnPlayerDamage;
            public float SpawnImpactGenericDamage;
            public float SpawnSpeedMps;
            public float SpawnLifeS;
            public float SpawnHomingFov;
            public int SpawnPhysFlags;
            public float SpawnPhysMass;
            public float SpawnPhysDrag;
            public float SpawnPhysFullThrust;
            public float SpawnPhysRotdrag;
            public float SpawnPhysFullRotthrust;
            public float SpawnThrustTimeS;
            // Spawn visual art (Dec 22 2026 frag): spawn
            // page particle/fire_image names + sprite size.
            public string SpawnFireImage;
            public string SpawnParticle;
            public string SpawnExplodeImage;
            public string SpawnSmoke;
            public float SpawnSizeM;
            // Burn block (Napalm Rocket; null = all zero).
            public float BurnSecondsPerHit;
            public float BurnCapS;
            public float BurnTickS;
            public float BurnDpsGeneric;
            public float BurnDpsPlayer;
            // Dec 30 2026 Black Shark gravity well:
            // weapon-page gravity_time (s) + gravity_size
            // (D3 units, parsed to metres x0.2). Zero on
            // every other identity / older sidecar.
            public float GravityTimeS;
            public float GravitySizeM;
        }

        // gunboy section (Wave 3 rest): countermeasure
        // companion cap/grant + robot battery/weapon data.
        // player_ship_gunpoints (Dec 20 2026 quad spacing):
        // D3 ship model GPNT points (metres, ship-local x
        // right / y up / z forward at converter SCALE) +
        // WBAT mask-bit -> gunpoint index map. Additive
        // section, schema stays 1; absent in older sidecars
        // = null, DLL stock-muzzle fallback whole. A present
        // but malformed section degrades to null with a log
        // line, never a whole-sidecar refusal (Dec 17 lesson:
        // one bad optional section must not kill the level).
        internal class PlayerShipGunpointsRecord
        {
            public string Ship;
            public string Model;
            // float[3] per gunpoint, NOT Vector3: the
            // sidecar parse path must stay ECall-free so
            // the offline smoke harness can bind the shipped
            // DLL (Vector3 magnitude/normalized are ECalls;
            // Dec 20 2026 smoke-gate catch).
            public float[][] PointsM;   // by gunpoint index
            public float[][] Normals;   // by gunpoint index
            public int[] MaskBitGunpoint; // by mask bit
        }

        internal class GunboyRecord
        {
            public int Cap;
            public int Grant;
            public int HitPoints;
            public int[] Masks;
            public float[] Waits;
            public string FireSoundName;
            public string WeaponName;
            public float GenericDamage;
            public float ImpactGenericDamage;
            public float DamageFactor = 1f;
            public float AppliedSpeedMps;
            public float LifeS;
        }

        // relentless_spawns[] record (contract section 4):
        // per-level hand-table designations resolved by the
        // converter to emitted ENEMY entities. Role is always
        // relentless_spawn; name is the designation name (unique
        // when present), enemy_type is the typed match key, and
        // pos is the entity's post-clamp emitted position. An
        // empty list is a level designating no relentless robot:
        // schema working, feature off.
        internal class RelentlessSpawnRecord
        {
            public string Name; // designation name, may be null
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string EnemyType;
            public int D3Index; // -1 when the record carries none
        }

        // alarm record (contract section 4): the D3 script
        // event-audio mapping. Console is the consoles[] record
        // console_pos/console_name resolved to during validation
        // (the contract guarantees console_pos is identical to
        // that record's pos; a sidecar where it resolves to no
        // console, or to two, refuses). SirenFile/VoiceFile are
        // bare .wav file names shipped next to GameMod.dll.
        internal class AlarmRecord
        {
            public string ConsoleName; // may be null
            public Vector3 ConsolePos;
            public ConsoleRecord Console;
            public string SirenFile;
            public string VoiceFile;
        }

        // terrain_bounds header record (contract section 2):
        // {min, max, terrain_cube_count} over the level's
        // terrain-cube segments, or null when the level has no
        // terrain. RotatingLights gates its outdoor classification
        // on containment in these bounds plus terrain-segment
        // containment; the bounds AABB alone overlaps indoor space
        // and must never classify by itself.
        internal class TerrainBoundsRecord
        {
            public Vector3 Min;
            public Vector3 Max;
            public int TerrainCubeCount;
        }

        // cage header record (Dec 16 2026 evening): the
        // ceiling-boundary containment chunk's world bounds
        // fingerprint, or null when the level has no cage.
        // CageCollision finds the matching MeshCollider and
        // re-layers it ship-solid / projectile-transparent.
        internal class CageRecord
        {
            public int ChunkNum;
            public int CollisionTris;
            public Vector3 BoundsMin;
            public Vector3 BoundsMax;
        }

        // envelope_barriers[] records (Dec 29 2026 envelope
        // ceiling): exact D3 placeholder PF_BLOCK portal
        // polygons (invisible solid barriers, L4 city
        // ceiling y=156.4-156.6). Additive section, schema
        // stays 1; absent in older sidecars = empty list.
        // EnvelopeBarrier builds the invisible solid.
        internal class EnvelopeBarrierRecord
        {
            public int Room;
            public int Face;
            public int TargetRoom;
            public int Flags;
            public string Texture;
            public Vector3[] Verts;
        }

        // bot_weapons[] records (contract section 4, added Dec 13
        // 2026 -- additive section, schema stays 1; absent in older
        // sidecars, which parse as an empty list). One record per D3
        // robot gname present with armed weapon batteries. Identity
        // is per-instance (Instances) plus matcen-prod naming, never
        // EnemyType alone (DRONEA is shared by 19 D3 bots).
        // ConsumerActive is true only when every armed battery has
        // an Overload recipe; the BotWeapons consumer drives those
        // bots wholly on D3 battery clocks and leaves the rest stock.
        internal class BotWeaponBatteryRecord
        {
            public int Index;
            public string Weapon;
            public float[] Waits;
            public bool RandomOrder;
            public string FireSoundName; // may be null
            public string FireSoundFile; // may be null
            // Overload recipe; HasOverload false = no mapping yet.
            public bool HasOverload;
            public string Proj;
            public bool HasTint;
            public Color Tint;
            public string Clip; // poc AudioClip name, may be null
            // Per-step poc AudioClip names aligned with Waits
            // (overload.clips, Dec 13 2026 swatter weapons: D3
            // fire sounds are per firing-mask step, e.g. Swatter
            // LaserBlueD x4 then WpnRbtMicrowave x3). Null when
            // the recipe carries only the single Clip (older
            // sidecars parse unchanged).
            public string[] Clips;
            // Per-step recipes (Dec 20 2026 tank/turret):
            // steps[] aligned with Waits when a battery's
            // steps carry different weapons (multi-weapon /
            // multi-gunpoint D3 batteries expanded per
            // gunpoint). Null on older sidecars: the battery
            // recipe above governs every step.
            public List<BotWeaponBatteryRecord> Steps;
            // Dec 30 Wave D: per-step mask-bit gunpoint
            // (batteries[].gunpoints aligned with waits).
            public int[] Gunpoints;
            // Per-step fire-sound import_volume aligned with
            // Waits (fire_sounds[] sound-page tail, Dec 17
            // 2026 audio volumes). Null = older sidecar with
            // no fire_sounds[] (stock cue volumes stand);
            // a null step entry parses as 1.
            public float[] FireSoundVolumes;
            public bool HasHoming;
            public float Homing;
            public float Damage;
            public float ImpactDamage;
            public float SpeedMps;
            public float LifeS;
            // Per-weapon visual hook (overload.visual, added
            // Dec 13 2026 microwave ring): a D3 planar-bitmap
            // weapon drawn as a textured quad normal to its
            // velocity. HasVisual false = tinted stock
            // projectile only (purple laser, concussion).
            public bool HasVisual;
            public string VisualKind; // "planar_ring" | "bolt" | "plasma"
            public float VisualDiameterM; // planar_ring
            public float VisualLengthM; // bolt (Dec 14, 2026)
            public float VisualAlpha;
            public Color VisualColor;
            public bool VisualSaturate;
            public float VisualSpinDegS;
            public bool VisualHideStockMesh;
            // Weapon pipeline (Dec 14): weapon_fields page data
            // (already in deployed sidecars). FireImage derives
            // the model visual when the recipe predates kind
            // "model" (Squid plasma / concussion); LightColor /
            // LightRangeM are gate 5 (range = light_dist*0.2).
            public string WeaponFireImage;
            public float WeaponAlpha = 1f;
            public Color LightColor = Color.white;
            public float LightRangeM;
            public string VisualMeshKey;
            // Dec 28 unit3: weapon_fields spawn/homing
            // page data (additive; absent on older
            // sidecars = null/0, consumer falls back to
            // the player_secondaries Cyclone page).
            public string SpawnName;
            public int SpawnCount;
            public float PageHomingFov;
            public float PageThrustTimeS;
            public int PhysFlags;
            public float PhysMass;
            public float PhysDrag;
            public float PhysFullThrust;
            public float PhysRotdrag;
            public float PhysFullRotthrust;
        }

        internal class BotWeaponInstanceRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string Source; // placed | container:<gname>
        }

        internal class BotWeaponsRecord
        {
            public string Gname;
            public string EnemyType; // may be null (matcen prod only)
            public string SkinPrefab; // may be null
            public bool MatcenProd;
            public bool ConsumerActive;
            // Unarmed in D3 (bot completion, Dec 15 2026): no
            // armed battery in table.gam; the record exists so
            // BotWeapons latches the bot and suppresses stock
            // MaybeFire whole (Inspectorgadget/Scrubber/etc.
            // never shoot in D3). Batteries is empty only then.
            public bool Unarmed;
            public List<BotWeaponInstanceRecord> Instances =
                new List<BotWeaponInstanceRecord>();
            public List<BotWeaponBatteryRecord> Batteries =
                new List<BotWeaponBatteryRecord>();
            // D3 melee + script burst (Dec 20 2026 Tubbs
            // burst): null when the generic has no AIF_MELEE
            // flag or is steal-only. ConsumerActive false =
            // census (armed melee bot; stock carrier impulse
            // stands, named earmark).
            public BotMeleeRecord Melee; // may be null
            // Dec 30 Wave D exact gunpoints: GPNT points
            // (metres, model-local) + parents + WBAT
            // battery gp_index map. Null = older sidecar /
            // model without GPNT (bounds approx stands).
            public float[][] GunpointPointsM;
            public int[] GunpointParents;
            public int[][] BatteryGpIndex;
            public string GunpointModel;
        }

        // bot_weapons[].melee (Dec 20 2026): engine melee
        // (AImain.cpp AiMelee/do_melee_attack) + optional
        // script burst weapon (TubbsHitBlast et al). Attacks
        // [MELEE1, MELEE2] from AIF_MELEE1/2; Damage/LatencyS
        // per attack; SizeM is the generic collision radius
        // (size x SCALE); RangeGapM is AI_MAX_MELEE_RANGE
        // (5 D3 units = 1 m surface gap). SwingCycleS may
        // carry nulls (no authored range). ConsumerActive is
        // re-derived at parse: unarmed in D3 or an active
        // burst recipe.
        internal class BotMeleeSoundRecord
        {
            public string Name; // may be null
            public string Clip; // poc clip, may be null
            public float Volume = 1f;
        }

        internal class BotMeleeBurstRecord
        {
            public string Trigger; // attack_frame|melee_hit
            public int AttackNum; // -1 = any attack
            public string Weapon;
            public bool WeaponPageMissing;
            public bool ConsumerActive;
            public string ExplodeImage; // may be null
            public float RingRadiusM;
            public float RingTimeS;
            public float ImpactRadiusM;
            public float ImpactTimeS;
            public float ImpactPlayerDamage;
            public float ImpactGenericDamage;
            public float ImpactForce;
            public Color LightColor = Color.white;
            public float LightRangeM;
            public BotMeleeSoundRecord Sound;
        }

        internal class BotMeleeRecord
        {
            public bool[] Attacks = new bool[2];
            public float[] Damage = new float[2];
            public float[] LatencyS = new float[2];
            public float SizeM;
            public float RangeGapM;
            public float[] SwingCycleS = new float[2]; // 0=none
            public BotMeleeSoundRecord[] SwingSounds =
                new BotMeleeSoundRecord[2];
            public BotMeleeSoundRecord[] RecoilSounds =
                new BotMeleeSoundRecord[2];
            public string[] HitSoundClips = new string[2];
            public BotMeleeBurstRecord Burst; // may be null
            public bool ConsumerActive;
        }

        // robots[] records (contract section 4, added Dec 13
        // 2026 Wave 1C -- additive section, schema stays 1;
        // absent in older sidecars, which parse as an empty
        // list and leave stock/robotdata HP in place). One
        // record per D3 robot gname present, armed or not.
        // Hp is the value the RobotHp consumer applies
        // (settled override or D3 hit_points); Hp <= 0 means
        // census only, apply nothing. Identity per-instance
        // plus matcen-prod naming, same as bot_weapons[].
        internal class RobotRecord
        {
            public string Gname;
            public string EnemyType; // may be null (matcen prod only)
            public string SkinPrefab; // may be null
            public bool MatcenProd;
            public int HitPoints; // raw D3 value, -1 when absent
            public int Hp; // applied HP, -1 = census only
            public string HpSource; // table_gam|settled_override|none
            public List<BotWeaponInstanceRecord> Instances =
                new List<BotWeaponInstanceRecord>();
            public RobotSoundsRecord Sounds; // Wave 2B, may be null
            public RobotAiRecord Ai; // Wave 3 Slice 1, may be null
        }

        // robots[].ai.overload (Wave 3 Slice 1, Dec 14 2026):
        // derived Overload values from the D3 generic-page AI
        // chunk (converter ai_record; raw D3 fields ride the
        // sidecar as census and are not parsed here). Every
        // field nullable: null = leave the stock/robotdata
        // value (fail-open per field). FovDeg is applied as a
        // floor only (settled wake triple never narrowed);
        // AwakenScale/PathfindScale multiply the robot's
        // stock distances (hearing/aggression relative, no
        // invented absolute). Absent ai (older sidecars) or
        // consumer_active false parses as Ai == null and the
        // stock brain stands whole.
        internal class RobotAiRecord
        {
            public float? FovDeg;
            public float? CombatSpeed;
            public float? ApproachSpeed;
            public float? PathSpeed;
            public float? DodgeSpeed;
            public float? BackoffSpeed; // negative or null
            public float? BackoffDist;
            public bool? LegalBackoff;
            public bool? LegalRunaway;
            public float? LeadScale;
            public float? FiringSpreadDeg;
            public float? AwakenScale;
            public float? PathfindScale;
            // Dec 16 2026 evening D3 awareness distances:
            // sight/track metres + weapon range (speed x
            // life). Null on older sidecars = stock ranges.
            public float? SightM;
            public float? TrackM;
            public float? WeaponRangeM;
            // Dec 15 2026 surface walker: D3 raw
            // movement_type (3 = MC_WALKING, surface-bound;
            // SurfaceWalker driver) + subtype. Null when
            // the sidecar carries no raw block (older
            // sidecars) = stock flyer stands.
            public int? MovementType;
            public int? MovementSubtype;
            // Dec 15 2026 Evader driver: D3 raw goal/dodge
            // fields (EvaderDriver.cs). Null when the
            // sidecar carries no raw block = stock brain.
            public int? AiType;
            public int? AiFlags;
            public float? DodgePercent;
            public float? CircleDistanceRaw;
            public float? FovCos;
            public float? LifePreservation;
            public float? MaxDeltaVel;
            // Dec 16 2026 surface-walker crawl: D3 raw
            // goal fields (SurfaceWalker.cs). Null when
            // the sidecar carries no raw block = pin only.
            public float? MaxVelRaw;
            public float? AttackVelPercent;
            public float? FleeVelPercent;
            public float? Aggression;
            public float? Roaming;
            public float? Curiousity;
            // Dec 26 2026 engine-fix slice 3: D3 raw
            // fire_spread FRACTION (WeaponFire.cpp),
            // parsed exact from ai.raw. The derived
            // overload.firing_spread_deg above read the
            // fraction as radians and capped at 15, so
            // it cannot be inverted for the largest
            // spreads; RobotAi prefers this raw value
            // and only falls back to inverting the
            // derived degrees on older sidecars.
            public float? FireSpreadRaw;
            // Dec 26 2026 engine-fix slice 4: D3 raw
            // max_turn_rate in angle-units/s
            // (65536/turn, AImain.cpp
            // AITurnTowardsDir), parsed exact from
            // ai.raw. 0 = turret class (submodel aim,
            // no body turn). D3BotTurn owns the
            // constant-rate consumer.
            public float? MaxTurnRateRaw;
            // Dec 26 2026 engine-fix slice 6: D3 raw
            // dodge_vel_percent (ai.raw, emitted since
            // Wave 3). The derived dodge_speed is capped
            // at 8 m/s in the converter; D3BotSpeed
            // recomputes the truth from this percent.
            public float? DodgeVelPercent;
            // Dec 26 overnight slice B: D3 AIGame
            // script class (ai.script_class, converter
            // generic-page capture). Null on older
            // sidecars = EvaderDriver embedded census
            // table by gname (named earmark).
            public string ScriptClass;
            // Dec 29 2026 turret submodel aim: D3 .oof
            // $fov yaw/pitch submodel indices + pitch
            // total traverse degrees + model name
            // (ai.turret_aim, converter emission). Null
            // on older sidecars = TurretAim embedded
            // census table by gname.
            public int? TurretYawSm;
            public int? TurretPitchSm;
            public float? TurretPitchFovDeg;
            public string TurretModel;
            // Dec 30 Wave D turret submodel base rate:
            // $fov spr -> rps (polymodel.cpp:1157), the
            // rate Diff_ai_turret_speed multiplies.
            public float? TurretYawRps;
            public float? TurretPitchRps;
            // Dec 30 Wave D biased flight (AImain.cpp
            // 4573): overload.biased_flight metres.
            public float? BiasedImportance;
            public float? BiasedMinM;
            public float? BiasedMaxM;
            public bool BiasedFlag;
        }

        // matcens[] record (contract section 4): pos plus the D3
        // product gnames. Deep-validated for the BotWeapons spawn
        // identity (Dec 13, 2026); MatcenSkinFix keeps its own
        // matcenskin.txt channel.
        internal class MatcenRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string Prod1; // D3 gname, may be null
            public string Prod2; // D3 gname, may be null
            // Full MTCN consumer fields (Dec 17 2026 matcen
            // caps/push consumer). All optional in the
            // sidecar: absent/malformed degrades that field
            // to its fail-open default, never refuses the
            // record or the sidecar.
            public string Name; // D3 matcen name, may be null
            public int MaxProd = -1; // total-ever cap, -1 = none
            public float PreprodTime; // s, 0 = absent
            public float PostprodTime; // s, 0 = absent
            public float Prod1Time; // s per production
            public int Prod1Max = -1; // per-type cap
            public float Prod2Time;
            public int Prod2Max = -1;
            // Full MTCN carry (Dec 21 2026 robots/matcens
            // burn-down): complete prod list as "name:kind"
            // (kind enemy/powerup/vehicle/unknown), D3
            // sounds, status/spawn-random, and for
            // matcens_unemitted[] records the emit reason.
            // Empty/null on older sidecars (fail-open).
            public List<string> Prods = new List<string>();
            public List<string> Sounds = new List<string>();
            public int Status;
            public bool SpawnRandom;
            public string EmitReason;
            // Full per-slot carry (Dec 22 2026 vehicles/actors
            // + powerup matcens): name/kind/time/max/priority
            // for EVERY prod slot, so the powerup spawner and
            // the >2-slot enemy rotation consume D3 timing
            // instead of the name:kind summary above.
            // MaxAliveChildren -1 = absent/unbounded in D3
            // data; ControlType -1 = absent.
            public List<ProdSlot> ProdSlots =
                new List<ProdSlot>();
            public int MaxAliveChildren = -1;
            public int ControlType = -1;
        }

        // One MTCN prod slot (Dec 22 2026). Kind is
        // enemy/powerup/vehicle/unknown (converter
        // _matcen_prod_kind). Time = D3 production seconds,
        // Max = per-type alive cap (-1 none), Priority =
        // D3 selection weight.
        internal class ProdSlot
        {
            public string Name;
            public string Kind;
            public float Time;
            public int Max = -1;
            public int Priority;
        }

        // glass[] record (Dec 15, 2026 breakable glass; consumer
        // GlassGuard Dec 16, 2026): one record per unique D3
        // TF_BREAKABLE portal pane. Pos is the pane centre in
        // converted .sp coordinates; the pane prop itself is
        // PropGeneric mine index 39 (quad) / 40 (hex).
        internal class GlassRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string Tex; // D3 texture name, may be null
            public int Room; // D3 room, -1 when absent
            public int Portal; // D3 portal, -1 when absent
            public int CRoom; // connected D3 room, -1 when absent
            public int CPortal; // portal index from CRoom side
            // Dec 17 2026: per-pane breakable flag. False =
            // nobody breaks this pane (Jason verdict for the
            // L1 napalm-barrel room; breakable glass is
            // introduced in L2). Absent in older sidecars ->
            // false (safe default: pane stays solid and
            // visible; a missing flag must never silently
            // make glass breakable again).
            public bool Breakable;
        }

        // barrel_blasts[] record (Dec 17 2026 napalm-barrels
        // job): one record per placed destroyable clutter prop
        // with a D3 generic death shockwave and/or clutter.cpp
        // script weapon. Values are table.gam generic/weapon
        // page data emitted by converters/d3_barrel_blasts.py;
        // RadiusM is impact_size x SCALE 0.20. Consumer
        // BarrelBlast.cs binds by MineIndex + nearest Pos and
        // requires a live Destroyable there.
        // One KillObject death_types outcome (Dec 20 2026
        // universal destroyable death): probability roll,
        // delay range, DF_FIREBALL/DF_BREAKS_APART shockwave.
        internal class DeathOutcomeRecord
        {
            public int Probability;
            public float DelayMinS;
            public float DelayMaxS;
            public bool Shockwave;
        }

        internal class BarrelBlastRecord
        {
            public string Gname;
            // prop_clutter (mine bind) / reactorturret /
            // switch_destroyable (nearest-Destroyable bind,
            // MineIndex -1). Absent on pre-Dec-20 sidecars =
            // prop_clutter.
            public string Carrier;
            public string Model;
            public int MineIndex;
            public Vector3 Pos;
            public float RadiusM;
            public float ImpactTimeS;
            public float ImpactDamage;
            public int ShockwaveProbability; // 0..100
            public float DeathDelayMinS;
            public float DeathDelayMaxS;
            // clutter.cpp EVT_DESTROY script weapon, null name
            // when the gname has no script weapon.
            public string ScriptWeaponName;
            public float ScriptWeaponRadiusM;
            public float ScriptWeaponImpactTimeS;
            public float ScriptWeaponPlayerDamage;
            public float ScriptWeaponGenericDamage;
            // KillObject roll table; empty on older sidecars
            // (legacy ShockwaveProbability/DelayMin/Max path).
            public List<DeathOutcomeRecord> DeathOutcomes =
                new List<DeathOutcomeRecord>();
        }

        // switches[] record (Dec 20 2026): taxonomy carrier +
        // generic-page destroyable truth. Consumer:
        // D3SwitchCarrierGuard (HatchHandlePress.cs) keeps
        // non-destroyable stock-carrier switches alive and
        // repeatable; destroyable ones die via BarrelBlast.
        internal class SwitchRecord
        {
            public string Name;
            public string Gname;
            public string Carrier; // stock / mine_30/31/32...
            public bool Destroyable;
            public Vector3 Pos;
            // Dec 22 2026 switch graft: D3 model/family from
            // the taxonomy record (may be null on old
            // sidecars / cooling controls).
            public string Model;
            public string Family;
        }

        // scripted_lighting[] records (contract section 4, added
        // Dec 13, 2026 -- additive section, schema stays 1; absent
        // in older sidecars, which parse as an empty list). One
        // record per D3 scripted-lighting schedule/census entry:
        // face_texture_swap (deep-parsed; consumer_active only
        // when the root script's object is a consoles[] record),
        // room_fog (deep-parsed; consumer_active only when rooms,
        // carriers and trigger(s) resolve -- RoomFog consumer),
        // room_lighting_pulse / object_lighting_dist /
        // placed_object_light (census kinds, always inactive --
        // parsed for kind/active only, so the gap stays loud).
        internal class FaceSwapStage
        {
            public float AtS; // -1 when the timer is unreachable
            public string Texture; // may be null on inactive records
            public float SlideU;
            public float SlideV;
            public float Speed;
            // table.gam page alpha (Dec 17 2026 Child C):
            // MeshGlass1 0.21 -- see-through glass overlays
            // render at D3 alpha. -1 = absent/older sidecar.
            public float Alpha = -1f;
            // Dallas guard on this stage (Dec 15 2026 universal
            // animation): conditions evaluated against the
            // ScriptState store at apply time; unsupported guard
            // = stage never applies (converter marks the record
            // inactive in that case, so this is belt-and-braces).
            public bool GuardSupported = true;
            public List<GuardConditionRecord> GuardConditions =
                new List<GuardConditionRecord>();
        }

        // room_fog record payload (Dec 13, 2026 RoomFog consumer):
        // parsed stages + resolved rooms/carriers + trigger set.
        internal class FogStage
        {
            public float AtS; // -1 when unreachable
            public string Fn;
            public int RoomNum; // -1 when unresolved
            public float R, G, B;
            public float DepthD3;
            public float DurationS;
            public bool Parsed; // colour/depth present
            // aRoomFogSetState payload (Dec 15 2026): 0 = fog
            // off in the room, 1 = on; -1 when not a state stage.
            public int FogState = -1;
        }

        internal class FogRoom
        {
            public int Num;
            public string Name;
            public Vector3 Centre;
            public Vector3 Extents;
            public int CarrierIndex; // -1 when none
            public List<Vector3> CarrierPositions =
                new List<Vector3>();
        }

        internal class FogTrigger
        {
            public string Kind; // object | trigger
            public string Name;
            public Vector3 Pos;
            public bool HasPos;
            public int Script;
        }

        internal class ObjectRecord
        {
            public string Gname; // may be null
            public string Type; // PROP_CLUTTER / ITEM / ...
            public int Handle;
            public Vector3 Pos;
            public bool HasPos;
        }

        internal class ScriptedLightingRecord
        {
            public string Kind;
            public bool ConsumerActive;
            public string TriggerKind; // may be null (census kinds)
            public string TriggerName; // may be null
            // Dallas event on the trigger object (Dec 15 2026):
            // EVT_DESTROY / EVT_USE / EVT_LEVELSTART / ...;
            // may be null on older sidecars (console touch).
            public string TriggerEvent;
            public int TriggerScript = -1;
            public Vector3 TriggerPos;
            public bool HasTriggerPos;
            public int RoomNum; // -1 when none
            public int Face; // -1 when none
            public Vector3 FaceCentre;
            public Vector3 FaceNormal;
            public Vector3[] FaceVerts;
            public Vector2[] FaceUvs;
            public string InitialTexture; // may be null
            public List<FaceSwapStage> Stages =
                new List<FaceSwapStage>();
            // placed_object_light payload (class 10, Dec 22
            // 2026; empty/zero for other kinds). ClutterCount
            // -1 = field absent (pre-Dec22 sidecar; the
            // ClutterLights consumer joins objects[] instead).
            public string Gname;
            public int Count;
            public int ClutterCount = -1;
            public float LightDistM;
            public float LightR, LightG, LightB;
            public float LightR2, LightG2, LightB2;
            public float TimeInterval;
            public float Flicker;
            public int LightFlags;
            // room_fog payload (empty for other kinds).
            public string TriggerMode; // level_start|single|all_of
            public List<FogTrigger> TriggerSet =
                new List<FogTrigger>();
            public List<FogRoom> FogRooms = new List<FogRoom>();
            public List<FogStage> FogStages = new List<FogStage>();
        }

        // soundsources[] records (contract section 4, added
        // Dec 13, 2026 Wave 1B -- additive section, schema stays
        // 1; absent in older sidecars, which parse as an empty
        // list). One record per D3 OBJ_SOUNDSOURCE with its
        // table.gam sound-page tail (min/max distance, loop,
        // import volume). The .sp AudioSource emitters are the
        // playback consumer (stock GatherAmbientSounds); this
        // parse keeps the export honest -- a malformed section
        // or a consumer_active lie refuses whole, like every
        // other deep-validated section. ConsumerActive means
        // derivable today (embedded sound named, poc clip
        // staged, volume > 0); a level hand table may still
        // supersede the clip choice (L1 script anchors).
        internal class SoundsourceRecord
        {
            public int Index;
            public string Name; // D3 object name, may be null
            public int Room;
            public Vector3 Pos;
            public string SoundName; // embedded sound, may be null
            public float Volume;
            public string Clip; // poc AudioClip name, may be null
            public bool ClipStaged;
            public bool ConsumerActive;
            // Sound-page tail; HasSoundPage false = silent stub
            // or script-started anchor with no embedded sound.
            public bool HasSoundPage;
            public string SoundFile;
            public bool Looped;
            public float MinDistM;
            public float MaxDistM;
            public float ImportVolume;
            // Dec 26 2026 script-set anchor sound (level-
            // start Dallas aSoundPlayObject on a named
            // anchor with empty embedded sound).
            public string ScriptSoundName;
            public string ScriptClip;
            public bool ScriptClipStaged;
            public float ScriptVolume;
        }

        // goals[] records (Wave 2A, Dec 13, 2026): the LVLG
        // chunk parsed generally -- title/item/description/
        // completion message, priority, LGF flags, target items
        // resolved to positions, Dallas completion/enable events
        // bound by goal title. Additive section; absent in older
        // sidecars, which parse as an empty list.
        internal class GoalItemRecord
        {
            public string Type; // room|object|trigger|terrain_cell|any_mine
            public int Handle;
            public string Name; // may be null (unresolved)
            public Vector3 Pos;
            public bool HasPos;
            public Vector3 Centre;
            public Vector3 Extents;
            public bool HasBounds; // room items: AABB centre/extents
            public bool Outdoor;
            public int Segnum = -1;
        }

        internal class GoalEventRecord
        {
            public int Script;
            public string Kind; // object|trigger|level_start|interval|timer|level
            public string Name; // may be null
            public Vector3 Pos;
            public bool HasPos;
            public string Route; // primary route (see Routes)
            // All observation routes (Wave 3, Dec 14): trigger|
            // trigger_proximity|object_damage|object_proximity|
            // level_start|none. Older sidecars carry only the
            // primary route; parse fills Routes from it.
            public List<string> Routes = new List<string>();
            public float RadiusM; // trigger_proximity face radius
            public int RequiredCount; // distinct positions to fire
            // Dallas guard flag indices (Dec 22 2026 save-state
            // v2): proximity observation defers to ScriptState
            // until every guard flag is true (L3 G8 flag9).
            // Absent on older sidecars = empty (no deferral).
            public List<int> GuardFlags = new List<int>();
            public bool Enable; // enable_events only
            public bool On; // spewer events only
            // Dec 24 2026 L5: timer-chain delay + Dallas
            // guard text. A level_start route with at_s>0
            // or an event_data guard is a timer handler,
            // not a level-start completion.
            public float AtS;
            public string GuardText;
            public bool Fail; // fail_events only
        }

        // spewers[] records (Wave 2C/3, Dec 14): Dallas
        // aTurnOnSpew/aTurnOffSpew resolved to the spewer
        // object + observation-route events. ConsumerActive =
        // a steam carrier is placed at Pos and the state is
        // observable; flame-jet spewers are census (wired via
        // SCRIPT DEACTIVATE, never double-toggled).
        internal class SpewerRecord
        {
            public int SpewHandle; // -1 = unnamed spew
            public string ObjectName; // may be null
            public string Gname; // may be null
            public Vector3 Pos;
            public bool HasPos;
            // Dec 24 2026 flight fix (L1 fire sideways):
            // D3 emission normal = orient fvec (rotation
            // row 2, sidecar rotation[8..10]); gunpoint -1
            // spews along fvec, gunpoint >= 0 along the
            // gunpoint normal (centre-pos earmark there).
            public Vector3 Fvec;
            public bool HasFvec;
            public int EffectType; // -1 unknown
            public bool InitialOn;
            public bool SteamCarrier;
            public bool Fire; // Dec 24 2026 flame spewer
            public bool Spark; // Dec 26 COOL_SPARK spewer
            public bool ConsumerActive;
            // Dallas aTurnOnSpew tuning (Dec 20 steam vents):
            // additive sidecar fields, all-or-nothing. HasTuning
            // false on pre-Dec20 sidecars / off-census records.
            public bool HasTuning;
            public int Gunpoint; // -1 = object centre
            public int PhysicsFlags; // PF_GRAVITY 0x80 etc.
            public bool IsReal; // D3 damage blobs (flame only)
            public float BlobLifetimeS;
            public float BlobIntervalS;
            public float SpewLifeS; // -1/0 = infinite
            public float BlobSizeD3; // D3 units, x0.20 = metres
            public float BlobSpeedD3; // D3 units/s, x0.20 = m/s
            public bool Randomize; // D3 +-25% size/speed/life
            public List<GoalEventRecord> Events =
                new List<GoalEventRecord>();
        }

        // room_ambient[] records (Wave 2C/3, Dec 14): room
        // ambient pattern (ambient.dat) resolved per room.
        // ConsumerActive exact: pattern found and every named
        // element clip staged in the poc.
        internal class RoomAmbientSoundRecord
        {
            public string Name; // may be null (silent element)
            public string Clip; // may be null
            public bool ClipStaged;
            public float MinVolume;
            public float MaxVolume;
            public int Probability; // 0..100 weight
        }

        internal class RoomAmbientRecord
        {
            public int Room;
            public string Pattern;
            public float MinDelayS;
            public float MaxDelayS;
            public Vector3 Centre;
            public Vector3 Extents;
            public bool HasBounds;
            public bool ConsumerActive;
            public List<RoomAmbientSoundRecord> Sounds =
                new List<RoomAmbientSoundRecord>();
        }

        // terrain_sounds[] records (Dec 21 2026 sounds
        // class): TSND weather bands. ConsumerActive exact:
        // sound page exists AND clip staged AND
        // high_alt > low_alt.
        internal class TerrainSoundRecord
        {
            public string SoundName;
            public string Clip;
            public bool ClipStaged;
            public bool HasSoundPage;
            public int LowAlt;
            public int HighAlt;
            public float LowVolume;
            public float HighVolume;
            public float AltStepM;
            public bool ConsumerActive;
        }

        // room_reverb[] records (Dec 21 2026 sounds class):
        // ROOM preset byte 1..25 as ENVAUD_PRESET name + AABB.
        internal class RoomReverbRecord
        {
            public int Room;
            public string RoomName;
            public int PresetIndex;
            public string Preset;
            public Vector3 Centre;
            public Vector3 Extents;
            public bool ConsumerActive;
        }

        internal class GoalRecord
        {
            public int Index;
            public string Title;
            public List<string> Aliases = new List<string>();
            public string ItemName; // may be null
            public string Description; // may be null
            public string CompletionMessage; // may be null
            public int Priority;
            public int Flags;
            public bool Secondary;
            public bool Enabled;
            public string CompMode; // dallas|enter|destroy|player_weapon|player|activate|null
            public bool ConsumerActive;
            // Dec 24 2026: fail-only keep-alive goal
            // (aGoalFailed bound, no completion route).
            public bool FailOnly;
            public List<GoalEventRecord> FailEvents =
                new List<GoalEventRecord>();
            public bool RescueChainRoute;
            public bool LightningChainRoute;
            public List<GoalItemRecord> Items =
                new List<GoalItemRecord>();
            public List<GoalEventRecord> CompletionEvents =
                new List<GoalEventRecord>();
            public List<GoalEventRecord> EnableEvents =
                new List<GoalEventRecord>();
        }

        // fog_carriers[] records (Wave 2A): one per RF_FOG room
        // with a placed vehicle carrier; true colour/depth/
        // density for the StaticFog tint consumer. Scripted=true
        // rooms are owned by the RoomFog consumer and skipped.
        internal class FogCarrierRecord
        {
            public int RoomNum;
            public string RoomName; // may be null
            public float R, G, B;
            public float DepthD3;
            public float Density;
            public int CarrierIndex;
            public bool Scripted;
            public bool ConsumerActive;
            // Dec 29 fog density: room half-extents
            // (metres) cap carrier density by the
            // in-room sightline. Zero = unknown.
            public Vector3 Extents;
            public List<Vector3> CarrierPositions =
                new List<Vector3>();
        }

        // geometry_rooms[] records (grind class 12 geometry,
        // Dec 22 2026): D3 room pulse/strobe/flicker lighting
        // + mirror faces, previously read-then-dropped by
        // every converter ROOM walker. ConsumerActive is
        // exact: pulse/strobe/flicker records are driven by
        // RoomPulseLights; mirror-only records are census.
        // The parse re-derives ConsumerActive from the
        // record's own fields; a lie refuses the sidecar.
        internal class GeometryRoomRecord
        {
            public int RoomNum;
            public string RoomName; // may be null
            public Vector3 Centre;
            public Vector3 Extents;
            public int PulseTime;
            public int PulseOffset;
            public bool Strobe;
            public bool Flicker;
            public int MirrorFace;
            public bool ConsumerActive;
        }

        // Door + bot sound records (Wave 2B, Dec 13 2026 --
        // additive fields on doors[]/circular_doors[]/pits[]/
        // robots[], schema stays 1; absent in older sidecars,
        // which parse as null = stock sounds stand). One
        // SoundRecord per D3 sound slot: name is the table.gam
        // sound name, Clip the poc AudioClip (sound-page wav
        // stem), ConsumerActive exact -- a consumer hook exists
        // for the slot/role AND the sound page exists AND the
        // clip is staged in the poc. A named sound with no page
        // ("INVALID SOUND NAME") is census: Clip null, inactive.
        // The parse below re-derives ConsumerActive from the
        // record's own fields; a lie refuses the whole sidecar.
        internal class SoundRecord
        {
            public string Slot;
            public string Name;
            public string Clip; // poc AudioClip name, may be null
            public bool ClipStaged;
            public bool ConsumerActive;
            public bool HasSoundPage;
            public string SoundFile; // may be null
            public bool Looped;
            public float MinDistM;
            public float MaxDistM;
            public float ImportVolume;
        }

        // doors[]/circular_doors[]/pits[] sounds: door-page
        // flags (DF_BLASTABLE=1, DF_SEETHROUGH=2), hit_points,
        // script/module name, open time, open/close sounds.
        // Seethrough is carried as data only -- no rendering
        // consumer yet (named gap, Wave 2B report).
        internal class DoorSoundsRecord
        {
            public int Flags;
            public int HitPoints;
            public bool Blastable;
            public bool Seethrough;
            public string ScriptName; // may be null
            public float OpenS;
            public SoundRecord Open; // may be null (empty slot)
            public SoundRecord Close; // may be null
        }

        // robots[] sounds: generic-page obj ambient/explode +
        // AI attack/see/flee/angry/turret. Angry is census-only
        // (empty on all 786 generics; no stock hook distinct
        // from attack). ExplodeFallback carries the D3 default
        // explode pair when the explode slot is empty.
        internal class RobotSoundsRecord
        {
            public SoundRecord Ambient;
            public SoundRecord Explode;
            public SoundRecord Attack;
            public SoundRecord See;
            public SoundRecord Flee;
            public SoundRecord Angry;
            public SoundRecord Turret;
            public List<SoundRecord> ExplodeFallback =
                new List<SoundRecord>();
        }

        // circular_doors[] record (deep-validated Wave 2B with
        // its sound consumer; previously presence-only).
        internal class CircularDoorRecord
        {
            public Vector3 Pos;
            public int Segnum; // -1 when the record carries none
            public string D3Type; // may be null
            public DoorSoundsRecord Sounds; // may be null
            // Portal-plane normal (kinematics.normal, Dec 17
            // 2026 tower slab). HasNormal false on older
            // sidecars = legacy carrier-rotation orientation.
            public bool HasNormal;
            public Vector3 Normal;
            // Iris basis + D3 state (Dec 17 2026 tower):
            // right/up are the in-plane door axes from the
            // D3 door rotation; timings are the door page
            // open/close/stay; InitialLocked is DF_LOCKED
            // from the doorway flags. All lenient: absent =
            // legacy single-slab slide, unlocked, 1 s.
            public bool HasBasis;
            public Vector3 Right;
            public Vector3 Up;
            public float OpenS = 1f;
            public float CloseS = 1f;
            public float StayS = 2f;
            public bool InitialLocked;
            public bool GbIgnoreLocked = true;
            // Real-model circular door (Dec 19 2026 iris):
            // kinematics.model/diameter_m/thickness_m/pani
            // from the door model's own .oof (converter
            // enrichment). Model null / no Pani = legacy
            // carrier sectors. Pani keys are [frame, pos_m]
            // in model-local axes, hierarchical (cumulative
            // through the moving_smN parent chain).
            public string Model;
            public float DiameterM;
            public float ThicknessM;
            public float AnimFrames;
            public List<CircularDoorPaniTrack> Pani =
                new List<CircularDoorPaniTrack>();
        }

        internal class CircularDoorPaniTrack
        {
            public int Sm;
            public float[] Frames;
            public Vector3[] Pos;
        }

        // keyframes[] records (Wave 3 keyframes, Dec 14 2026):
        // generic anim ranges + .oof RANI/PANI tracks per
        // animated gname, with poc carrier/playback census.
        // Playback general = KeyframePlayer drives it;
        // hand_existing = a hand motion owns the carrier (player
        // must not double-drive); stock_fallback = robot on a
        // stock rig; no_carrier = prop awaiting a poc hierarchy.
        internal class KeyframeAnimRecord
        {
            public int Class;
            public int Anim;
            public int Start;
            public int End;
            public float CycleS;
            public string Sound; // may be null
            // Bot-voice slice (Dec 20 2026): playable anim
            // sound (clip/volume/distances), null on older
            // sidecars or silent slots.
            public SoundRecord SoundRec; // may be null
        }

        internal class KeyframeRaniKey
        {
            public int Frame;
            public Quaternion CumQuat;
        }

        internal class KeyframePaniKey
        {
            public int Frame;
            public Vector3 PosM;
        }

        internal class KeyframeTrackRecord
        {
            public int Sm;
            public List<KeyframeRaniKey> Rani =
                new List<KeyframeRaniKey>();
            public List<KeyframePaniKey> Pani =
                new List<KeyframePaniKey>();
        }

        internal class KeyframeInstanceRecord
        {
            public int Handle; // -1 when none
            public string Name; // may be null
            public string Type; // may be null
            public Vector3 Pos;
            public bool HasPos;
        }

        internal class KeyframeRecord
        {
            public string Gname;
            public string Model; // may be null
            public bool Robot;
            public string Carrier; // moving_sm|stock_rig|none
            public string Playback; // general|hand_existing|
                                    // stock_fallback|no_carrier
            public string Prefab; // may be null
            public List<KeyframeAnimRecord> Anims =
                new List<KeyframeAnimRecord>();
            public List<KeyframeTrackRecord> Tracks =
                new List<KeyframeTrackRecord>();
            public List<KeyframeInstanceRecord> Instances =
                new List<KeyframeInstanceRecord>();
            // Ambient cycle (Dec 15 2026 universal animation):
            // converter-resolved loop over the track span.
            // Source d3_cycled_anim = table.gam anim[0][0];
            // track_loop_no_d3_cycle_range = named earmark (D3
            // holds the pose; Jason asked for movement).
            public bool HasCycle;
            public int CycleFrom;
            public int CycleTo;
            public float CycleS;
            public string CycleSource;
        }

        // script_state section (Wave 3, Dec 14, 2026 -- additive,
        // schema stays 1; absent in older sidecars = empty list,
        // consumer OFF). One record per Dallas action in the
        // object-state / user-vars / timers / AI-goals /
        // inventory / door families. consumer_active and
        // physical_active are re-derived from the record's own
        // fields in ParseScriptState; a lie refuses the whole
        // sidecar (the goals/soundsources pattern).
        internal class GuardConditionRecord
        {
            // flag|var|script_counter|event_is_player|event_in_room|object_anim_frame
            public string Kind;
            public int Index;
            public string Op;
            public float Value;
            // event_in_room only: Dallas room AABB in Overload
            // coords [minx,miny,minz,maxx,maxy,maxz], null else.
            public float[] Bounds;
            // Dec 21 2026 burn-down slice 1: DNF-lite any_group
            // (0 = plain conjunct; >0 = disjunction group, passes
            // when ANY member passes) and object_anim_frame
            // target position (Object_handles[N] resolved by the
            // converter; absent = root object).
            public int AnyGroup;
            public Vector3 Pos;
            public bool HasPos;
            // Dec 21 2026 slice 2: DNF term (0 = plain conjunct
            // or any_group form; >0 = guard passes when every
            // cond of one term passes), second index (var_var),
            // object name (object_exists / object_shields).
            public int DnfTerm;
            public int Index2 = -1;
            public string Name;
            // Dec 24 2026 reactor slice: table.gam generic hp
            // for shields guards; 0 = absent (old sidecar).
            public float InitialShields;
        }

        // Timer delay expression tree (Dec 21 2026 slice 2):
        // const|random|var|add|sub|mul, evaluated by
        // ScriptStateCore at arm time.
        internal class DelayExprRecord
        {
            public string Kind;
            public float Value;
            public int Index = -1;
            public DelayExprRecord A;
            public DelayExprRecord B;
        }

        internal class ScriptStateActionRecord
        {
            public string Family;
            public string Op;
            public string Fn;
            public int Index; // var/flag/slot, -1 when none
            public float Value;
            public bool HasValue;
            public float DelayS;
            public int TimerId; // -1 when none
            public string TargetKind; // object|event_object|saved_handle|none
            public string TargetName; // may be null
            public string TargetType; // may be null
            public Vector3 TargetPos;
            public bool HasTargetPos;
            public int TargetSlot;
            public int Script;
            public int RootScript;
            public string Route; // level_start|trigger|object_activation|object_damage|timer|matcen_create|none
            public string RootName;
            public Vector3 RootPos;
            public bool HasRootPos;
            public float AtS; // timer-chain delay, -1 unreachable
            public bool GuardSupported;
            public string GuardGroup; // Dallas if-block identity
            // Dallas guard source text (Dec 22 2026): the
            // converter collapses qObjIsPlayerWeapon and
            // qObjIsPlayerOrPlayerWeapon to event_is_player;
            // the text still distinguishes shoot-only from
            // bump-or-shoot for the bump dispatch.
            public string GuardText;
            public List<GuardConditionRecord> GuardConditions =
                new List<GuardConditionRecord>();
            public bool ConsumerActive;
            public bool PhysicalActive;
            public string PathName; // ai_goals extra, may be null
            public string RoomName; // ai_goals extra, may be null
            // portal_break_glass extra (Dec 17 2026): D3 portal
            // index + resolved D3 room num, -1 when absent.
            public int Portal = -1;
            public int RoomNum = -1;
            // play_anim extra (Dec 21 2026): Dallas
            // aObjPlayAnim(obj,start,end,time,flags) + carrier
            // census. AnimCarrier null = pre-Dec21 sidecar
            // (old physical derivation stands).
            public string TargetGname;
            public float AnimStart;
            public float AnimEnd;
            public float AnimTimeS;
            public float AnimFlags;
            public string AnimCarrier;
            public int AnimMovingSm = -1;
            // Slice 2 routes: timer handler identity (route
            // "timer", AtS -1, fires when an arming call
            // applies), delay expression on arming actions,
            // matcen identity (route "matcen_create").
            public int HandlerTimerId = -1;
            public string HandlerKind; // level|object
            // Dec 29 2026 L5 exit-timer class: flattened
            // timer-chain identity (extra.chain_id); null on
            // pre-fix sidecars (no cancel, old behaviour).
            public string ChainId;
            public DelayExprRecord DelayExpr;
            public DelayExprRecord ValueExpr;
            public DelayExprRecord FormatArgValueExpr;
            // Dec 27 2026 L6 first key: expression-valued Dallas
            // numeric arg (aUserVarSet var=60-difficulty*10,
            // aObjSetShields var, shake random). Same tree as
            // DelayExpr, evaluated at apply time; value=null with
            // no ValueExpr is never consumer-active (silent 0).
            public int MatcenIndex = -1;
            public string MatcenName;
            // Matcen script control (Dec 24 2026): MTCN
            // create point for matcen_state/matcen_enable
            // binding; spew effect type for spew_on/off
            // physical honesty (smoke 7/8 only).
            public Vector3 MatcenPos;
            public bool HasMatcenPos;
            public float SpewEffect = -1f;
            public int SpewHandle = -1;
            // Sound/music extra (Dec 21 2026 sounds class):
            // resolved D3 sound name + poc clip + page
            // loop/distances; music region rides Index.
            public string SoundName;
            public string SoundClip;
            public bool SoundClipStaged;
            public bool SoundLoop;
            public float SoundMinDistM;
            public float SoundMaxDistM;
            // L3 completion class (Dec 21 2026): root event /
            // owner type / trigger radius for proximity,
            // interval, use and robot-death observation;
            // goal title + end-level message for goal/end ops.
            public string RootEvent;
            public string RootType;
            public float RootRadius;
            public string GoalName;
            public string MessageName;
            // give_key extra (Dec 24 2026 L1 key): Dallas
            // aObjectPlayerGiveKey key number (1-4), the
            // authoritative unlock level for the grant.
            // It was never parsed, so the physical
            // consumer could not grant the stock key.
            // 0 when absent (older sidecar / other ops).
            public float KeyNum;
            // Script HUD (Dec 23 2026 L4): Dallas HUD message
            // text/color/format vararg carried by the
            // converter hud family. MessageName above is the
            // .msg key; MessageText is the resolved body.
            public string MessageText;
            public int[] ColorRgb;
            public string FormatArgKind; // var|ctr|const|expr
            public int FormatArgIndex = -1;
            public float FormatArgValue;
            public bool HasFormatArgValue;
            public string FormatArgExpr;
            // Effects extra (Dec 23 2026 L4 upload):
            // aObjSpark rate/duration; aLightningCreate
            // source endpoint + lifetime/thickness/tiles/
            // texture/slide/times-drawn/rgb/autotile, all
            // Dallas params from the sidecar, no literals.
            public float SparkRate;
            public float SparkDurationS;
            public string FxSourceName;
            public Vector3 FxSourcePos;
            public bool HasFxSourcePos;
            public string FxSourceKind;
            public int FxSourceSlot = -1;
            public float FxLifetimeS;
            public float FxThickness;
            public float FxNumTiles;
            public string FxTextureName;
            public float FxSlideS;
            public float FxTimesDrawn;
            public float FxAutotile;
            // Dec 24 2026: raw Dallas numeric args (gid/
            // flags for ai goals), null entries = NaN.
            public float[] Numbers;
            // Dec 24 2026 reactor slice.
            public float ObjectiveDps;
            public string GameMessageName;
            public string GameMessageText;
            // Dec 26 2026 room/misc class (L1/L2 census):
            // face/fog/pulse/wind room identity + bounds,
            // sibling-record proof, waypoint respawn pos,
            // shake, spare type, bespoke-actor credit.
            public string TextureName;
            public int Face = -1;
            public bool SiblingActive;
            public bool FaceRecord;
            public Vector3 RoomBoundsMin;
            public Vector3 RoomBoundsMax;
            public bool HasRoomBounds;
            public float[] FogRgb;
            public float FogDepth;
            public float FogTimeS;
            public float PulseTimeS;
            public Vector3 WindVec;
            public float WindSpeed;
            public float WindTimeS;
            public float[] LightRgb;
            public Vector3 WaypointPos;
            public bool HasWaypointPos;
            public float ShakeDist;
            public string SpareType;
            public string BespokeActor;
            // Dec 28 2026 unit4: aRoomSetDamage rate (shield
            // units/s, DallasFuncs) + aObjFireWeapon weapon
            // page name. Absent on older sidecars.
            public float DamageRate;
            public string FireWeaponName;
            // Dec 28 bundle6 attach identity: child object
            // (attach_existing) / spawn gname (attach) /
            // pickup object, from converter extra.
            public string AttachChildName;
            public string AttachChildGname;
            public Vector3 AttachChildPos;
            public bool HasAttachChildPos;
            public string AttachGname;
            public string PickupObjectName;
            // Dec 30 Wave B custom Dallas helpers:
            // monitor_texture faces (room_num|face pairs)
            // + matcen_group_enable resolved names.
            public string[] MonitorFaces;
            public string[] MatcenNames;
            public float MatcenMaxProduced = -1f;
            public float MatcenMultiplier;
            public float MatcenMaxAlive = -1f;
            public Vector3 PickupObjectPos;
            public bool HasPickupObjectPos;
            // Dec 30 Wave C: raw Dallas args text. The
            // spawn-attach gname (aAttachObject
            // "seismicdisruptor", gp, parent, gp) and
            // gunpoint indices ride ONLY here on deployed
            // sidecars (extra.attach_gname was never
            // emitted), so attach was unbindable.
            public string Args;
        }

        // Dec 26 2026 door-prop / actor-prop records: DOOR
        // objects with no stock/circular/prop record (grate/
        // trap/Baldur class, placed prop already in .sp) and
        // omitted corpse/set-piece/wreck placed actors
        // (graft mesh spawned by DoorActorProps).
        internal class DoorPropRecord
        {
            public string Name;
            public string Gname;
            public int Handle;
            public Vector3 Pos;
            public bool HasPos;
            public bool Seethrough;
            public bool Blastable;
            public float Hp;
            public string Route;
            public bool ConsumerActive;
        }

        internal class ActorPropRecord
        {
            public string Gname;
            public string Name;
            public int Handle;
            public Vector3 Pos;
            public bool HasPos;
            public float[] Rotation; // D3 matrix rows, may null
            public string Model;
            public bool ConsumerActive;
            // Dec 29 boss-end: scripted_actor records
            // (Dallas locomotion vehicle targets) are
            // movement entities, not static props.
            public string Role;
            public bool Movement;
        }

        // Universal GuideBot legs, crossings & nav records (Dec 21 2026).
        // Per-record FAIL-OPEN: one malformed record logs and skips that
        // record alone; never refuses the whole sidecar. Bounds mirror
        // converters/d3_guidebot_crossings.py and tools/sidecar_bounds.py.
        private const float kGbCoordAbsMax = 10000f;
        private const float kGbDoorwayPushMin = 0.5f;
        private const float kGbDoorwayPushMax = 64f;
        private const float kGbReachMinM = 0.25f;
        private const float kGbReachMaxM = 12f;
        private const int kGbMaxApproachWps = 16;
        private const int kGbMaxLegPairs = 64;
        private const int kGbMaxWaypoints = 64;
        private const int kGbMaxDetourSegs = 256;

        internal class GuidebotLegRecord
        {
            public string Name;
            public string Mode = "monotonic"; // monotonic|non_monotonic|ordered
            public float ReachM = 2.0f;
            public bool Reassert;
            public string Reason;
            public List<int[]> Legs = new List<int[]>();
            public List<int> OrderedSegments = new List<int>();
            public List<Vector3> Waypoints = new List<Vector3>();
            public Dictionary<int, int> StartIndexByToSeg =
                new Dictionary<int, int>();
        }

        internal class GuidebotDoorwayRecord
        {
            public int FromSeg;
            public int ToSeg;
            public Vector3 Crossing;
            public float Near = 8f;
            public float Far = 16f;
            public List<Vector3> Approach = new List<Vector3>();
            public string Reason;
        }

        internal class GuidebotRidgeRecord
        {
            public float ZMin;
            public float ZMax;
            public float ClimbY;
            public List<int[]> Legs = new List<int[]>();
            public List<Vector3> Waypoints = new List<Vector3>();
            public string Reason;
        }

        internal class GuidebotBlockedLegRecord
        {
            public int SegA;
            public int SegB;
            public List<int> Detour = new List<int>();
            public string Reason;
        }

        internal class GuidebotDirectedBlockRecord
        {
            public int FromSeg;
            public int ToSeg;
            public List<int> Detour = new List<int>();
            public string Reason;
        }

        internal class GuidebotCrossingsRecord
        {
            public int Version = 1;
            public string Source;
            public List<GuidebotDoorwayRecord> Doorways =
                new List<GuidebotDoorwayRecord>();
            public List<GuidebotRidgeRecord> Ridges =
                new List<GuidebotRidgeRecord>();
            public List<GuidebotBlockedLegRecord> BlockedLegs =
                new List<GuidebotBlockedLegRecord>();
            public List<GuidebotDirectedBlockRecord> DirectedBlocks =
                new List<GuidebotDirectedBlockRecord>();
            public int RejectedCount;
        }

        internal class NavEdgeRecord
        {
            public int ToRoom;
            public int ToIndex;
            public int Flags;
            public int Cost;
            public float MaxRad;
        }

        internal class NavNodeRecord
        {
            public Vector3 Pos;
            public List<NavEdgeRecord> Edges = new List<NavEdgeRecord>();
        }

        internal class NavBlockerRefRecord
        {
            public string Kind;
            public int Index;
            public Vector3 Pos;
            public float DistM;
        }

        internal class NavHandoffRecord
        {
            public int TerrainSlot;
            public int OutdoorNode;
            public int IndoorRoom;
            public int IndoorNode;
            public int CostOutToIn;
            public int CostInToOut;
            public Vector3 OutdoorPos;
            public Vector3 IndoorPos;
            public int CommitNode = -1;
            public int CommitSeg = -1;
            public Vector3 CommitPos;
            public bool HasCommitPos;
            public NavBlockerRefRecord BlockerRef;
            public bool DynamicGating;
        }

        internal class NavChainRecord
        {
            public int FromHandoff;
            public int ToHandoff;
            public int Cost;
            public int Hops;
            public List<int> TerrainSlots = new List<int>();
            public List<int[]> Nodes = new List<int[]>();
        }

        internal class NavGraphRecord
        {
            public int TotalNodes;
            public int TotalEdges;
            public List<int> TerrainSlots = new List<int>();
            public Dictionary<int, List<NavNodeRecord>> Slots =
                new Dictionary<int, List<NavNodeRecord>>();
            public List<NavHandoffRecord> Handoffs =
                new List<NavHandoffRecord>();
            public List<NavChainRecord> Chains =
                new List<NavChainRecord>();
            public int RejectedCount;
        }

        // music section (Dec 26 2026 two-track): region table
        // from the level .omf; full section/stream detail stays
        // in the sidecar JSON for a future OMS sequencer, the
        // consumer needs tracks + contract numbers only.
        internal class MusicRegionRecord
        {
            public int Index;
            public string Name;
            public string AmbientTrack;
        }
        internal class MusicRecord
        {
            public List<MusicRegionRecord> Regions =
                new List<MusicRegionRecord>();
            public string CombatTrack;
            public int CombatSourceRegion = -1;
            public string CombatSourceName;
            public float CrossfadeS = 2.5f;
            public float CombatEnterS = 0.75f;
            public float CombatExitPeaceS = 8.0f;
            public float CommsDuckGain = 0.35f;
            public float AmbientGain = 0.8f;
            public float CombatGain = 0.9f;
        }

        internal class SidecarData
        {
            public string LevelTag;
            // Dec 29 2026 weapon museum: opt-in in-world
            // pickup labels (screen-space, D3MuseumLabels).
            // Sidecar root "museum_labels": true only;
            // absent/malformed = false, never a refusal
            // (cosmetic consumer, older sidecars stand).
            public bool MuseumLabels;
            public int SegmentCount;
            public string SpSha256;
            public bool SpHashVerified; // false = logged hash gap
            public JObject Root; // retained for later consumers
            public List<SwatterRecord> Swatters = new List<SwatterRecord>();
            public List<ConsoleRecord> Consoles = new List<ConsoleRecord>();
            public List<ClawRecord> Claws = new List<ClawRecord>();
            public List<PitRecord> Pits = new List<PitRecord>();
            public List<DoorRecord> Doors = new List<DoorRecord>();
            public List<CircularDoorRecord> CircularDoors =
                new List<CircularDoorRecord>();
            public List<PickupRecord> Pickups = new List<PickupRecord>();
            public List<ForcefieldRecord> Forcefields =
                new List<ForcefieldRecord>();
            public List<PlayerWeaponRecord> PlayerWeapons =
                new List<PlayerWeaponRecord>();
            public List<PlayerSecondaryRecord>
                PlayerSecondaries =
                new List<PlayerSecondaryRecord>();
            public GunboyRecord Gunboy; // null = older sidecar
            public PlayerShipGunpointsRecord
                PlayerShipGunpoints; // null = older sidecar
            public List<RelentlessSpawnRecord> RelentlessSpawns =
                new List<RelentlessSpawnRecord>();
            public List<MatcenRecord> Matcens =
                new List<MatcenRecord>();
            // Dec 21 2026: MTCN matcens with no mappable
            // ENEMY prod (powerup/vehicle/TNT/empty/origin).
            // Carried + logged, never bound to a stock
            // RobotMatcen; powerup/vehicle spawner is the
            // named next slice.
            public List<MatcenRecord> MatcensUnemitted =
                new List<MatcenRecord>();
            public List<GlassRecord> Glass =
                new List<GlassRecord>();
            public List<BarrelBlastRecord> BarrelBlasts =
                new List<BarrelBlastRecord>();
            public List<SwitchRecord> Switches =
                new List<SwitchRecord>();
            // Breaking-glass sound (Dec 17 2026): table.gam
            // "BreakingGlass" page record, null on older sidecars
            // / levels with no glass. GlassGuard consumer.
            public SoundRecord GlassBreakSound;
            public List<BotWeaponsRecord> BotWeapons =
                new List<BotWeaponsRecord>();
            public List<RobotRecord> Robots =
                new List<RobotRecord>();
            public List<ScriptedLightingRecord> ScriptedLighting =
                new List<ScriptedLightingRecord>();
            // objects[] records (class 10, Dec 22 2026): every
            // placed D3 object gname/type/pos, parsed for the
            // ClutterLights join. Absent in older sidecars =
            // empty list. Malformed records skip fail-open
            // (section was previously unparsed; refusing whole
            // on a shape this DLL never validated would break
            // deployed sidecars for a cosmetic consumer).
            public List<ObjectRecord> Objects =
                new List<ObjectRecord>();
            public List<SoundsourceRecord> Soundsources =
                new List<SoundsourceRecord>();
            public List<GoalRecord> Goals =
                new List<GoalRecord>();
            public List<FogCarrierRecord> FogCarriers =
                new List<FogCarrierRecord>();
            public List<GeometryRoomRecord> GeometryRooms =
                new List<GeometryRoomRecord>();
            public List<ScriptStateActionRecord> ScriptStateActions =
                new List<ScriptStateActionRecord>();
            public List<DoorPropRecord> DoorProps =
                new List<DoorPropRecord>();
            public List<ActorPropRecord> ActorProps =
                new List<ActorPropRecord>();
            public List<SpewerRecord> Spewers =
                new List<SpewerRecord>();
            public List<RoomAmbientRecord> RoomAmbient =
                new List<RoomAmbientRecord>();
            // Two-track music (Dec 26 2026): null on older
            // sidecars / levels with no .omf; stock mission
            // music stands then. D3Music consumer.
            public MusicRecord Music;
            public List<TerrainSoundRecord> TerrainSounds =
                new List<TerrainSoundRecord>();
            public List<RoomReverbRecord> RoomReverb =
                new List<RoomReverbRecord>();
            public List<KeyframeRecord> Keyframes =
                new List<KeyframeRecord>();
            public AlarmRecord Alarm; // null = level has no alarm
            public TerrainBoundsRecord TerrainBounds; // null = no terrain
            public CageRecord Cage; // null = no cage / older sidecar
            public List<EnvelopeBarrierRecord> EnvelopeBarriers =
                new List<EnvelopeBarrierRecord>();
            public List<GuidebotLegRecord> GuidebotLegs =
                new List<GuidebotLegRecord>();
            public int GuidebotLegsRejected;
            public GuidebotCrossingsRecord GuidebotCrossings;
            // Dec 22 2026 A/B (Jason go): hand control + universal
            // derivation carried side by side; GuidebotLegs /
            // GuidebotCrossings above are the ACTIVE set selected
            // by GuidebotLegsMode ("universal" default on L1,
            // "hand" rollback; F6 toggles live). Levels without
            // the A/B sections keep mode "universal" semantics
            // (their only set is the universal derivation).
            public List<GuidebotLegRecord> GuidebotLegsHand =
                new List<GuidebotLegRecord>();
            public List<GuidebotLegRecord> GuidebotLegsUniversal =
                new List<GuidebotLegRecord>();
            public GuidebotCrossingsRecord GuidebotCrossingsHand;
            public GuidebotCrossingsRecord GuidebotCrossingsUniversal;
            public string GuidebotLegsMode = "universal";
            public bool GuidebotLegsAbAvailable;
            public bool ApplyGuidebotLegsMode(string mode)
            {
                if (!GuidebotLegsAbAvailable)
                    return false;
                if (mode == "hand" && GuidebotLegsHand.Count > 0)
                {
                    GuidebotLegs = GuidebotLegsHand;
                    GuidebotCrossings = GuidebotCrossingsHand;
                    GuidebotLegsMode = "hand";
                    return true;
                }
                if (mode == "universal" &&
                    GuidebotLegsUniversal.Count > 0)
                {
                    GuidebotLegs = GuidebotLegsUniversal;
                    GuidebotCrossings = GuidebotCrossingsUniversal;
                    GuidebotLegsMode = "universal";
                    return true;
                }
                return false;
            }
            public NavGraphRecord Nav;

            // Inclusive containment in terrain_bounds; false when
            // the level carries no terrain_bounds at all.
            public bool IsInsideTerrainBounds(Vector3 pos)
            {
                if (TerrainBounds == null)
                    return false;
                Vector3 mn = TerrainBounds.Min;
                Vector3 mx = TerrainBounds.Max;
                return pos.x >= mn.x && pos.x <= mx.x &&
                       pos.y >= mn.y && pos.y <= mx.y &&
                       pos.z >= mn.z && pos.z <= mx.z;
            }

            // Typed-then-nearest Swatter match (contract section 3):
            // the caller has already identified the candidate robot;
            // here the record's enemy_type must match the robot's
            // type name AND the robot must sit within tolerance of
            // exactly one Swatter record. Two records within
            // tolerance is ambiguous -- refuse that match (the
            // caller logs) rather than guess. On L1 the two records
            // are ~57 m apart, so this never triggers there.
            public bool MatchesSwatter(Vector3 pos, string enemyTypeName,
                float tolerance, out bool ambiguous)
            {
                ambiguous = false;
                int matches = 0;
                foreach (SwatterRecord rec in Swatters)
                {
                    if (rec.EnemyType != enemyTypeName)
                        continue;
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                        matches++;
                }
                if (matches > 1)
                {
                    ambiguous = true;
                    return false;
                }
                return matches == 1;
            }

            // Console match for a touched console carrier
            // (contract section 3, typed-then-nearest): the carrier
            // must sit within tolerance of exactly one consoles[]
            // record; that record's role is the type. Two records
            // within tolerance is ambiguous -- return null with
            // ambiguous set (the caller logs) rather than guess
            // which console was touched. On L1 the consoles are
            // ~73-78 m apart, so this never triggers there.
            public ConsoleRecord MatchConsole(Vector3 pos,
                float tolerance, out bool ambiguous)
            {
                ambiguous = false;
                ConsoleRecord found = null;
                foreach (ConsoleRecord rec in Consoles)
                {
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                    {
                        if (found != null)
                        {
                            ambiguous = true;
                            return null;
                        }
                        found = rec;
                    }
                }
                return found;
            }

            // Trapdoor pit match for a moving_sm2 carrier
            // (contract section 3, typed-then-nearest): the caller
            // has identified the carrier by name; here it must sit
            // within tolerance of a pits[] record (role
            // trapdoor_pit, validated at parse). Unlike the
            // console variant match there is no per-record choice
            // to make -- every pit record means the same thing
            // (attach trapdoor motion) -- so two records within
            // tolerance is not ambiguity and still matches, exactly
            // as the deleted literal OR-gate behaved. A
            // circular-door carrier matches nothing: its record
            // lives in circular_doors[], which is never parsed
            // into Pits.
            public bool MatchesPit(Vector3 pos, float tolerance)
            {
                foreach (PitRecord rec in Pits)
                {
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                        return true;
                }
                return false;
            }

            // Mirrorable-door match for a stock door root
            // (contract section 3, typed-then-nearest): the record
            // must be mirrorable (role/motion/route/leaf names --
            // IsMirrorable) AND sit within tolerance of the door.
            // Two mirrorable records within tolerance is ambiguous
            // -- return null with ambiguous set (the caller logs)
            // rather than guess which door this is. A circular
            // door matches nothing: its record lives in
            // circular_doors[], never parsed into Doors, and a
            // circular motion_kind inside doors[] is not
            // mirrorable. On L1 the nine mirrorable records are
            // >= 7.3 m apart, so ambiguity never triggers there.
            public DoorRecord MatchDoor(Vector3 pos,
                float tolerance, out bool ambiguous)
            {
                ambiguous = false;
                DoorRecord found = null;
                foreach (DoorRecord rec in Doors)
                {
                    if (!rec.IsMirrorable)
                        continue;
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                    {
                        if (found != null)
                        {
                            ambiguous = true;
                            return null;
                        }
                        found = rec;
                    }
                }
                return found;
            }

            // True iff the sidecar carries a mirrorable door of
            // this D3 type. The door-skin hook's type-keyed
            // handoff gate (DoorPropMirror.IsCovert1PropDoor)
            // consults this instead of a hardcoded type name: the
            // type must exist as mirrorable data in THIS level's
            // sidecar, and TrySetupForDoor still matches the
            // individual door by position before mirroring.
            public bool HasMirrorableDoorType(string d3Type)
            {
                if (string.IsNullOrEmpty(d3Type))
                    return false;
                foreach (DoorRecord rec in Doors)
                {
                    if (rec.IsMirrorable && rec.D3Type == d3Type)
                        return true;
                }
                return false;
            }

            public int MirrorableDoorCount
            {
                get
                {
                    int n = 0;
                    foreach (DoorRecord rec in Doors)
                    {
                        if (rec.IsMirrorable)
                            n++;
                    }
                    return n;
                }
            }

            // Super Laser pickup match (contract section 3,
            // typed-then-nearest): the caller has identified the
            // candidate item by runtime type (WEAPON_REFLEX);
            // here it must sit within tolerance of a pickups[]
            // record whose role is super_laser. A security key,
            // pass, or ordinary pickup at the same spot matches
            // nothing -- role is the type. Two super_laser
            // records within tolerance is not ambiguity (both
            // mean the same thing, like pits), so it still
            // matches. A level with no super_laser record gets
            // no pickup upgrade and no item-mesh swap; the D3
            // laser look/sound gate is sidecar presence itself.
            public bool MatchesSuperLaser(Vector3 pos,
                float tolerance)
            {
                foreach (PickupRecord rec in Pickups)
                {
                    if (rec.Role != "super_laser")
                        continue;
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                        return true;
                }
                return false;
            }

            public int SuperLaserCount
            {
                get
                {
                    int n = 0;
                    foreach (PickupRecord rec in Pickups)
                    {
                        if (rec.Role == "super_laser")
                            n++;
                    }
                    return n;
                }
            }

            // Afterburner records (Dec 13, 2026): same
            // typed-then-nearest role matching as the Super
            // Laser; the consumer is AfterburnerPickup (ship
            // starts without boost, globe grants it). The
            // runtime ItemType check (UPGRADE_L1) stays in
            // the consumer.
            public bool MatchesAfterburner(Vector3 pos,
                float tolerance)
            {
                foreach (PickupRecord rec in Pickups)
                {
                    if (rec.Role != "afterburner")
                        continue;
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                        return true;
                }
                return false;
            }

            public int AfterburnerCount
            {
                get
                {
                    int n = 0;
                    foreach (PickupRecord rec in Pickups)
                    {
                        if (rec.Role == "afterburner")
                            n++;
                    }
                    return n;
                }
            }

            // Relentless spawn match (contract section 3,
            // typed-then-nearest): the caller has identified the
            // candidate robot (including its always-pathfind
            // flag); here the record's enemy_type must match the
            // robot's type name AND the robot must sit within
            // tolerance of exactly one relentless_spawns[]
            // record. Two records within tolerance is ambiguous
            // -- return null with ambiguous set (the caller logs)
            // rather than guess which designation this robot is.
            // An empty list matches nothing: feature off.
            public RelentlessSpawnRecord MatchRelentlessSpawn(
                Vector3 pos, string enemyTypeName, float tolerance,
                out bool ambiguous)
            {
                ambiguous = false;
                RelentlessSpawnRecord found = null;
                foreach (RelentlessSpawnRecord rec in RelentlessSpawns)
                {
                    if (rec.EnemyType != enemyTypeName)
                        continue;
                    if (Vector3.Distance(pos, rec.Pos) <= tolerance)
                    {
                        if (found != null)
                        {
                            ambiguous = true;
                            return null;
                        }
                        found = rec;
                    }
                }
                return found;
            }
        }

        // Log seam: null in game (Debug.Log). The offline verifier
        // harness sets this to capture refusal lines, because
        // UnityEngine.Debug.Log cannot run outside the game. It
        // changes nothing about what is logged.
        internal static Action<string> LogSink;

        private static void Log(string message)
        {
            if (LogSink != null)
                LogSink(message);
            else
                Debug.Log(message); // seam default
        }

        private static SidecarData s_data;
        private static string s_levelKey;
        // Dec 29 2026 triage loader unify: the directory
        // the loaded level's sidecar actually bound from,
        // and ONE search order for every consumer:
        // bound dir, then Steam DLC (engine scans it
        // first, first mission wins), then ProgramData,
        // then ProgramData\DLC. Previously FindLiveSidecar
        // never looked in Steam DLC and face swaps
        // searched ProgramData before DLC (reversed).
        private static string s_boundDir;
        internal static string BoundDir
        { get { return s_boundDir; } }
        internal static string[] LoaderSearchDirs()
        {
            var dirs = new List<string>();
            Action<string> add = d =>
            {
                if (!string.IsNullOrEmpty(d) &&
                    !dirs.Contains(d))
                    dirs.Add(d);
            };
            add(s_boundDir);
            try
            {
                add(Path.Combine(
                    Environment.CurrentDirectory, "DLC"));
            }
            catch (Exception) { }
            add(@"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC");
            try
            {
                string common = Environment.GetFolderPath(
                    Environment.SpecialFolder
                        .CommonApplicationData);
                if (!string.IsNullOrEmpty(common))
                {
                    add(Path.Combine(common,
                        "Revival\\Overload"));
                    add(Path.Combine(common,
                        "Revival\\Overload\\DLC"));
                }
            }
            catch (Exception) { }
            add(@"C:\ProgramData\Revival\Overload");
            add(@"C:\ProgramData\Revival\Overload\DLC");
            return dirs.ToArray();
        }
        // Pure order check (harness): Steam DLC index
        // must precede ProgramData index.
        internal static bool LoaderOrderOk(string[] dirs)
        {
            int dlc = -1, pd = -1;
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i].ToLowerInvariant();
                if (dlc < 0 && d.Contains("steam") &&
                    d.EndsWith("dlc"))
                    dlc = i;
                if (pd < 0 && d.Contains("programdata") &&
                    !d.EndsWith("dlc"))
                    pd = i;
            }
            return dlc >= 0 && pd >= 0 && dlc < pd;
        }
        private static bool s_refused;
        private static string s_transientLoggedKey;
        // Molasses fix Dec 22: deferral cache. Stale-geometry /
        // geometry-not-ready deferrals were uncached, so every
        // per-frame Get() caller re-read + SHA-256'd the .sp +
        // double-parsed the sidecar (~47-82 ms/call, ~300 ms
        // frames in menus after quitting a level). Cache the
        // deferral keyed by (level key, loaded segment count):
        // same key+count returns null with zero file I/O; a
        // geometry change invalidates and retries once.
        private static string s_deferKey;
        private static int s_deferSegCount = -1;
        internal static int DeferAttempts;

        // Last refusal/defer reason for the current level key
        // (D3Rebind fail-closed HUD/log, Dec 20 2026). Null
        // when bound.
        internal static string LastRefusal;

        // True while the current level's bind is deferred
        // (geometry not ready / stale geometry during a
        // transition), as opposed to refused. Deferred is
        // transient by design and must never be treated
        // as a bind failure (Dec 23 2026 briefing
        // fail-closed flood).
        internal static bool IsDeferred
        {
            get { return s_deferKey != null; }
        }

        // Force a fresh bind attempt (D3Rebind entry prime,
        // Dec 20 2026): drop the cached result -- data,
        // refusal, or transient-defer log gate -- and re-read
        // the sidecar for the level now loading. Without
        // this, a refusal cached under a level key survived
        // same-level restart/reload/quickload and every
        // consumer stayed stock with no new log line. The
        // re-read is one small JSON + one .sp hash per level
        // entry, never per frame.
        internal static SidecarData ForceRebind(string entry)
        {
            s_data = null;
            s_refused = false;
            s_levelKey = null;
            s_transientLoggedKey = null;
            LastRefusal = null;
            SidecarData data = Get();
            if (data == null && LastRefusal == null)
                LastRefusal = "deferred at " + entry +
                    " (geometry not ready)";
            return data;
        }

        // The bound sidecar for the loaded level, or null when
        // absent / refused (feature off; the refusal has been
        // logged loudly, once per level). Never throws.
        internal static SidecarData Get()
        {
            string levelName = null;
            string levelPath = null;
            string zipPath = null;
            try
            {
                if (GameplayManager.Level != null)
                {
                    levelName = GameplayManager.Level.FileName;
                    levelPath = GameplayManager.Level.FilePath;
                    zipPath = GameplayManager.Level.ZipPath;
                }
            }
            catch (Exception) { }

            if (string.IsNullOrEmpty(levelName))
            {
                LogTransientOnce("no-level",
                    "[D3Sidecar] REFUSED: no level identity available; " +
                    "D3 sidecar behaviour OFF.");
                return null;
            }

            string key = levelName + "|" + (levelPath ?? "") + "|" + (zipPath ?? "");
            if (s_levelKey == key)
            {
                if (s_data != null)
                    return s_data;
                if (s_refused)
                    return null;
            }
            if (s_deferKey == key)
            {
                string deferDetail;
                int deferSeg = LoadedSegmentCount(out deferDetail);
                if (deferSeg == s_deferSegCount)
                    return null;
                s_deferKey = null;
                s_deferSegCount = -1;
            }

            try
            {
                return LoadForLevel(key, levelName, levelPath);
            }
            catch (Exception ex)
            {
                // Loading must never crash the game.
                return Refuse(key, levelName,
                    "loader exception: " + ex.ToString());
            }
        }

        // True when the sidecar text''s own sp_sha256 equals
        // the hashed .sp on disk (the pair is from one
        // convert), regardless of segment-count state.
        private static bool SidecarHashMatches(string text,
            string spHash)
        {
            try
            {
                JObject root = JObject.Parse(text);
                string h = GetString(root, "sp_sha256");
                return h != null && string.Equals(h, spHash,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private static SidecarData LoadForLevel(string key, string levelName,
            string levelPath)
        {
            bool multiplayer = false;
            bool isAddOn = false;
            try { multiplayer = GameplayManager.IsMultiplayer; } catch (Exception) { }
            try { isAddOn = GameplayManager.Level.IsAddOn; } catch (Exception) { }
            if (multiplayer)
                return Refuse(key, levelName,
                    "multiplayer level; the D3 sidecar is single-player only");
            if (!isAddOn)
                return Refuse(key, levelName,
                    "not an add-on level; no D3 sidecar applies");

            string segmentDetail;
            int segmentCount = LoadedSegmentCount(out segmentDetail);
            if (segmentCount <= 0)
            {
                // Geometry not populated yet: transient, NOT cached,
                // so the next consumer call retries instead of the
                // level being poisoned by an early call.
                s_deferKey = key; s_deferSegCount = segmentCount;
                DeferAttempts++;
                LogTransientOnce(key,
                    "[D3Sidecar] level geometry not ready for " + levelName +
                    " (" + segmentDetail + "); sidecar load deferred, " +
                    "D3 sidecar behaviour OFF until it resolves.");
                return null;
            }

            string levelDir = null;
            try { levelDir = Path.GetDirectoryName(levelPath); }
            catch (Exception) { }
            if (string.IsNullOrEmpty(levelDir))
                return Refuse(key, levelName,
                    "cannot resolve the loaded level's directory from " +
                    "FilePath '" + (levelPath ?? "<null>") + "'");

            // Strict per-level resolution: exactly this one path.
            string sidecarPath = Path.Combine(levelDir,
                levelName + "-sidecar.json");
            if (!File.Exists(sidecarPath))
                return Refuse(key, levelName,
                    "no sidecar beside the .sp (expected " + sidecarPath +
                    "); not a D3-converted level or incomplete deploy");

            string text;
            try { text = File.ReadAllText(sidecarPath); }
            catch (Exception ex)
            {
                return Refuse(key, levelName,
                    "sidecar unreadable (" + sidecarPath + "): " + ex.Message);
            }

            // sp_sha256 binding: hash the .sp the level was loaded
            // from when it can be located. FilePath itself when it
            // is the .sp; otherwise the sibling "<level>.sp" beside
            // it (the deploy model ships loose .sp + sidecar
            // together). No locatable .sp = logged gap, checks 1-3
            // still enforced. An existing but unreadable .sp
            // refuses.
            string spHash = null;
            string spHashSource = null;
            string spCandidate = null;
            if (!string.IsNullOrEmpty(levelPath) &&
                levelPath.EndsWith(".sp", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(levelPath))
            {
                spCandidate = levelPath;
            }
            else
            {
                string sibling = Path.Combine(levelDir, levelName + ".sp");
                if (File.Exists(sibling))
                    spCandidate = sibling;
            }
            if (spCandidate != null)
            {
                try
                {
                    spHash = Sha256HexOfFile(spCandidate);
                    spHashSource = spCandidate;
                }
                catch (Exception ex)
                {
                    return Refuse(key, levelName,
                        ".sp present but unhashable (" + spCandidate +
                        "): " + ex.Message);
                }
            }

            string reason;
            SidecarData data = ParseAndValidate(text, levelName,
                segmentCount, spHash, out reason);
            if (data == null)
            {
                // Level-transition stale geometry (Dec 18 2026,
                // L4 -> L2 jump): the level identity already
                // names the new level but m_level_data still
                // holds the previous level''s segments, so the
                // segment count mismatches while the sidecar
                // and the .sp on disk are a consistent pair
                // (sp_sha256 matches). That is geometry-not-
                // ready, not a stale sidecar: defer uncached
                // and retry on the next consumer call instead
                // of caching a refusal that kills every D3
                // behaviour for the level. A hash mismatch
                // still refuses outright below.
                if (spHash != null && reason != null &&
                    reason.StartsWith(
                        "sp_segment_count mismatch") &&
                    SidecarHashMatches(text, spHash))
                {
                    s_deferKey = key; s_deferSegCount = segmentCount;
                    DeferAttempts++;
                    LogTransientOnce(key,
                        "[D3Sidecar] stale geometry for " +
                        levelName + " (loaded segment count " +
                        segmentCount + " is not this level''s; " +
                        "sidecar/.sp hash pair consistent); " +
                        "sidecar load deferred, D3 sidecar " +
                        "behaviour OFF until it resolves.");
                    return null;
                }
                return Refuse(key, levelName, reason);
            }

            s_boundDir = levelDir;
            data.SpHashVerified = spHash != null;
            LastRefusal = null;
            s_deferKey = null; s_deferSegCount = -1;
            s_data = data;
            s_refused = false;
            s_levelKey = key;
            if (spHash == null)
            {
                Log("[D3Sidecar] WARNING: could not locate the .sp " +
                    "file for " + levelName + " to verify sp_sha256; " +
                    "binding enforced on format/schema/level_tag/" +
                    "sp_segment_count only (contract section 2 hash gap).");
            }
            Log("[D3Sidecar] loaded sidecar for " + levelName +
                " (" + sidecarPath + "): schema_version " + kSchemaVersion +
                ", segments " + data.SegmentCount +
                ", swatters " + data.Swatters.Count +
                ", consoles " + data.Consoles.Count +
                ", claws " + data.Claws.Count +
                ", pits " + data.Pits.Count +
                ", doors " + data.Doors.Count +
                " (" + data.MirrorableDoorCount + " mirrorable)" +
                ", robots " + data.Robots.Count +
                ", bot_weapons " + data.BotWeapons.Count +
                ", glass " + data.Glass.Count +
                ", barrel_blasts " + data.BarrelBlasts.Count +
                " (break sound " +
                (data.GlassBreakSound != null &&
                 data.GlassBreakSound.ConsumerActive
                     ? data.GlassBreakSound.Clip : "off") + ")" +
                ", pickups " + data.Pickups.Count +
                " (" + data.SuperLaserCount + " super_laser, " +
                data.AfterburnerCount + " afterburner)" +
                ", relentless_spawns " + data.RelentlessSpawns.Count +
                ", terrain_bounds " + (data.TerrainBounds == null
                    ? "none"
                    : data.TerrainBounds.TerrainCubeCount + " cubes") +
                ", alarm " + (data.Alarm != null ? "yes" : "no") +
                ", guidebot_legs " + data.GuidebotLegs.Count +
                (data.GuidebotLegsRejected > 0
                    ? " (" + data.GuidebotLegsRejected + " rejected)" : "") +
                ", crossings " + (data.GuidebotCrossings != null
                    ? (data.GuidebotCrossings.Doorways.Count + "dw/" +
                       data.GuidebotCrossings.Ridges.Count + "rg/" +
                       data.GuidebotCrossings.BlockedLegs.Count + "bl/" +
                       data.GuidebotCrossings.DirectedBlocks.Count + "db")
                    : "none") +
                ", nav " + (data.Nav != null
                    ? (data.Nav.Handoffs.Count + "h/" +
                       data.Nav.Chains.Count + "c")
                    : "none") +
                ", energy_centers " + EnergyCenterCount(data) +
                ", sp_sha256 " + (data.SpHashVerified
                    ? "verified against " + spHashSource
                    : "NOT verified (hash gap, see warning)"));
            WarnOnStaleCopy(levelName, spHash, spHashSource);
            return data;
        }

        // Dec 28 tubefps cycle: the engine scans the DLC
        // folder BEFORE ProgramData and the first mission
        // registration wins, so a deploy that updates only
        // ProgramData silently flies the stale DLC copy
        // (Wave1 L4/L6: tube fix never reached the game).
        // Fail loud in the log when the two roots disagree.
        public static bool IsStaleCopy(string loadedHash,
            string otherHash)
        {
            return !string.IsNullOrEmpty(loadedHash) &&
                !string.IsNullOrEmpty(otherHash) &&
                !string.Equals(loadedHash, otherHash,
                    StringComparison.OrdinalIgnoreCase);
        }

        private static int EnergyCenterCount(SidecarData data)
        {
            try
            {
                var arr = data.Root["energy_centers"] as
                    Newtonsoft.Json.Linq.JArray;
                return arr != null ? arr.Count : 0;
            }
            catch { return 0; }
        }

        private static void WarnOnStaleCopy(string levelName,
            string loadedHash, string loadedSource)
        {
            try
            {
                if (string.IsNullOrEmpty(loadedHash))
                    return;
                string[] roots = new string[] {
                    Path.Combine(Environment.CurrentDirectory,
                        "DLC"),
                    Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder
                            .CommonApplicationData),
                        Path.Combine("Revival", "Overload")),
                };
                for (int i = 0; i < roots.Length; i++)
                {
                    string cand = Path.Combine(roots[i],
                        levelName + ".sp");
                    if (!File.Exists(cand))
                        continue;
                    if (string.Equals(cand, loadedSource,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    string h = Sha256HexOfFile(cand);
                    if (IsStaleCopy(loadedHash, h))
                        Log("[D3Sidecar] WARNING STALE COPY: " +
                            levelName + " loaded .sp " +
                            loadedHash.Substring(0, 8) +
                            " from " + loadedSource +
                            " but " + cand + " is " +
                            h.Substring(0, 8) +
                            " -- the two deploy roots " +
                            "disagree; the DLC copy wins " +
                            "in the engine. Sync both roots.");
                }
            }
            catch (Exception ex)
            {
                Log("[D3Sidecar] stale-copy check failed: " +
                    ex.Message);
            }
        }

        private static SidecarData Refuse(string key, string levelName,
            string reason)
        {
            s_data = null;
            s_refused = true;
            s_levelKey = key;
            LastRefusal = reason;
            Log("[D3Sidecar] REFUSED for level " + levelName + ": " +
                reason + " -- D3 sidecar behaviour OFF for this level " +
                "(no fallback to literals or another file).");
            return null;
        }

        private static void LogTransientOnce(string key, string message)
        {
            if (s_transientLoggedKey == key)
                return;
            s_transientLoggedKey = key;
            Log(message);
        }

        private static int LoadedSegmentCount(out string detail)
        {
            detail = "segment count unavailable";
            try
            {
                if (GameManager.m_level_data == null)
                {
                    detail = "GameManager.m_level_data is null";
                    return -1;
                }
                if (GameManager.m_level_data.Segments == null)
                {
                    detail = "LevelData.Segments is null";
                    return -1;
                }
                return GameManager.m_level_data.Segments.Length;
            }
            catch (Exception ex)
            {
                detail = "segment count read threw: " + ex.Message;
                return -1;
            }
        }

        private static string Sha256HexOfFile(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                char[] hex = new char[hash.Length * 2];
                const string digits = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    hex[i * 2] = digits[hash[i] >> 4];
                    hex[i * 2 + 1] = digits[hash[i] & 0xF];
                }
                return new string(hex);
            }
        }

        // Pure validation + parse (no game state, no logging):
        // returns the data, or null with refusalReason naming the
        // exact binding/schema failure. expectedSpSha256 may be
        // null only for the logged hash-gap path in Get(); when
        // non-null it must match exactly. Never throws.
        internal static SidecarData ParseAndValidate(string text,
            string expectedLevelTag, int expectedSegmentCount,
            string expectedSpSha256, out string refusalReason)
        {
            refusalReason = null;
            try
            {
                if (string.IsNullOrEmpty(text))
                {
                    refusalReason = "empty sidecar file";
                    return null;
                }
                JObject root;
                try { root = JObject.Parse(text); }
                catch (Exception ex)
                {
                    refusalReason = "malformed JSON: " + ex.Message;
                    return null;
                }
                if (root == null)
                {
                    refusalReason = "sidecar root is not a JSON object";
                    return null;
                }

                string format = GetString(root, "format");
                if (format != kFormat)
                {
                    refusalReason = "bad format (expected " + kFormat +
                        ", got " + (format ?? "<missing>") + ")";
                    return null;
                }
                int schemaVersion;
                if (!GetInt(root, "schema_version", out schemaVersion))
                {
                    refusalReason = "schema_version missing or not an integer";
                    return null;
                }
                if (schemaVersion != kSchemaVersion)
                {
                    refusalReason = "unsupported schema_version " +
                        schemaVersion + " (this loader understands " +
                        kSchemaVersion + ")";
                    return null;
                }
                string levelTag = GetString(root, "level_tag");
                if (levelTag != expectedLevelTag)
                {
                    refusalReason = "level_tag mismatch (sidecar " +
                        (levelTag ?? "<missing>") + ", loaded level " +
                        expectedLevelTag + ")";
                    return null;
                }
                string spFile = GetString(root, "sp_file");
                if (spFile != expectedLevelTag + ".sp")
                {
                    refusalReason = "sp_file mismatch (sidecar " +
                        (spFile ?? "<missing>") + ", expected " +
                        expectedLevelTag + ".sp)";
                    return null;
                }
                int segmentCount;
                if (!GetInt(root, "sp_segment_count", out segmentCount))
                {
                    refusalReason = "sp_segment_count missing or not an integer";
                    return null;
                }
                if (segmentCount != expectedSegmentCount)
                {
                    refusalReason = "sp_segment_count mismatch (sidecar " +
                        segmentCount + ", loaded level " +
                        expectedSegmentCount + "); stale sidecar beside " +
                        "a different .sp";
                    return null;
                }
                string spSha256 = GetString(root, "sp_sha256");
                if (!IsSha256Hex(spSha256))
                {
                    refusalReason = "sp_sha256 missing or not 64 hex chars";
                    return null;
                }
                if (expectedSpSha256 != null &&
                    !string.Equals(spSha256, expectedSpSha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    refusalReason = "sp_sha256 mismatch (sidecar " +
                        spSha256 + ", .sp on disk " + expectedSpSha256 +
                        "); sidecar and .sp are not from the same convert";
                    return null;
                }

                foreach (string section in kRequiredArraySections)
                {
                    if (!(root[section] is JArray))
                    {
                        refusalReason = "required section '" + section +
                            "' missing or not an array";
                        return null;
                    }
                }
                if (root["alarm"] == null)
                {
                    refusalReason = "required section 'alarm' missing";
                    return null;
                }
                if (!(root["nav"] is JObject))
                {
                    refusalReason = "required section 'nav' missing or " +
                        "not an object";
                    return null;
                }

                var data = new SidecarData();
                data.LevelTag = levelTag;
                JToken museumLabelsToken = root["museum_labels"];
                data.MuseumLabels = museumLabelsToken != null &&
                    museumLabelsToken.Type == JTokenType.Boolean &&
                    (bool)museumLabelsToken;
                data.SegmentCount = segmentCount;
                data.SpSha256 = spSha256.ToLowerInvariant();
                data.Root = root;

                // terrain_bounds deep validation (Phase 2b-7
                // consumer): present in every schema_version 1
                // sidecar (contract section 2 header), either null
                // (level has no terrain) or {min, max,
                // terrain_cube_count} with min <= max per axis and
                // a positive cube count no larger than the segment
                // count (terrain cubes are a subset of segments).
                // The emitter only writes the object form when at
                // least one terrain cube exists, so count 0 with
                // bounds is malformed data, not an empty level.
                JToken terrainBoundsToken = root["terrain_bounds"];
                if (terrainBoundsToken == null)
                {
                    refusalReason = "required header 'terrain_bounds' missing";
                    return null;
                }
                if (terrainBoundsToken.Type != JTokenType.Null)
                {
                    JObject terrainBounds =
                        terrainBoundsToken as JObject;
                    if (terrainBounds == null)
                    {
                        refusalReason = "terrain_bounds is not an object or null";
                        return null;
                    }
                    Vector3 boundsMin, boundsMax;
                    if (!GetPosArray(terrainBounds["min"], out boundsMin))
                    {
                        refusalReason = "terrain_bounds min is not 3 finite numbers";
                        return null;
                    }
                    if (!GetPosArray(terrainBounds["max"], out boundsMax))
                    {
                        refusalReason = "terrain_bounds max is not 3 finite numbers";
                        return null;
                    }
                    if (boundsMin.x > boundsMax.x ||
                        boundsMin.y > boundsMax.y ||
                        boundsMin.z > boundsMax.z)
                    {
                        refusalReason = "terrain_bounds min exceeds max";
                        return null;
                    }
                    int terrainCubeCount;
                    if (!GetInt(terrainBounds, "terrain_cube_count",
                            out terrainCubeCount) ||
                        terrainCubeCount <= 0 ||
                        terrainCubeCount > segmentCount)
                    {
                        refusalReason = "terrain_bounds terrain_cube_count is not a positive integer within the segment count";
                        return null;
                    }
                    data.TerrainBounds = new TerrainBoundsRecord
                    {
                        Min = boundsMin,
                        Max = boundsMax,
                        TerrainCubeCount = terrainCubeCount,
                    };
                }

                // cage deep validation (Dec 16 2026 evening):
                // additive header, absent on older sidecars
                // (parses null, cage stays stock-layered).
                // Present must be null or {chunk_num,
                // collision_tris, bounds_min, bounds_max}
                // with min <= max; malformed refuses whole,
                // never a guessed cage.
                JToken cageToken = root["cage"];
                if (cageToken != null &&
                    cageToken.Type != JTokenType.Null)
                {
                    JObject cage = cageToken as JObject;
                    Vector3 cageMin, cageMax;
                    int cageChunk, cageTris;
                    if (cage == null ||
                        !GetInt(cage, "chunk_num", out cageChunk) ||
                        cageChunk < 0 ||
                        !GetInt(cage, "collision_tris",
                            out cageTris) || cageTris <= 0 ||
                        !GetPosArray(cage["bounds_min"],
                            out cageMin) ||
                        !GetPosArray(cage["bounds_max"],
                            out cageMax) ||
                        cageMin.x > cageMax.x ||
                        cageMin.y > cageMax.y ||
                        cageMin.z > cageMax.z)
                    {
                        refusalReason = "cage record malformed";
                        return null;
                    }
                    data.Cage = new CageRecord
                    {
                        ChunkNum = cageChunk,
                        CollisionTris = cageTris,
                        BoundsMin = cageMin,
                        BoundsMax = cageMax,
                    };
                }

                // envelope_barriers[] (Dec 29 2026): additive;
                // absent = empty. Present must be a list of
                // {role, room, face, target_room, flags,
                // texture, verts[[x,y,z],...>=3]}; malformed
                // refuses whole, never a guessed barrier.
                JToken barrierToken = root["envelope_barriers"];
                if (barrierToken != null
                    && barrierToken.Type != JTokenType.Null)
                {
                    JArray barriers = barrierToken as JArray;
                    if (barriers == null)
                    {
                        refusalReason =
                            "envelope_barriers not a list";
                        return null;
                    }
                    for (int i = 0; i < barriers.Count; i++)
                    {
                        JObject rec = barriers[i] as JObject;
                        JArray verts = rec != null
                            ? rec["verts"] as JArray : null;
                        int room, face, target, flags;
                        if (rec == null
                            || GetString(rec, "role")
                                != "envelope_barrier"
                            || !GetInt(rec, "room", out room)
                            || !GetInt(rec, "face", out face)
                            || !GetInt(rec, "target_room",
                                out target)
                            || !GetInt(rec, "flags", out flags)
                            || (flags & 32) == 0
                            || verts == null || verts.Count < 3)
                        {
                            refusalReason =
                                "envelope_barriers[" + i
                                + "] malformed";
                            return null;
                        }
                        Vector3[] pts =
                            new Vector3[verts.Count];
                        bool ok = true;
                        for (int j = 0; j < verts.Count; j++)
                        {
                            if (!GetPosArray(verts[j],
                                    out pts[j]))
                            {
                                ok = false;
                                break;
                            }
                        }
                        if (!ok)
                        {
                            refusalReason =
                                "envelope_barriers[" + i
                                + "] vert not 3 finite numbers";
                            return null;
                        }
                        data.EnvelopeBarriers.Add(
                            new EnvelopeBarrierRecord
                            {
                                Room = room,
                                Face = face,
                                TargetRoom = target,
                                Flags = flags,
                                Texture = GetString(rec,
                                    "texture"),
                                Verts = pts,
                            });
                    }
                }

                JArray swatters = (JArray)root["swatters"];
                for (int i = 0; i < swatters.Count; i++)
                {
                    JObject rec = swatters[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "swatters[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "swatter")
                    {
                        refusalReason = "swatters[" + i + "] role is " +
                            (role ?? "<missing>") + ", expected swatter";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "swatters[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    string enemyType = GetString(rec, "enemy_type");
                    if (string.IsNullOrEmpty(enemyType))
                    {
                        refusalReason = "swatters[" + i +
                            "] enemy_type missing";
                        return null;
                    }
                    int segnum = -1;
                    JToken segToken = rec["segnum"];
                    if (segToken != null &&
                        segToken.Type != JTokenType.Null)
                    {
                        if (!GetInt(rec, "segnum", out segnum) ||
                            segnum < 0 || segnum >= segmentCount)
                        {
                            refusalReason = "swatters[" + i +
                                "] segnum outside the level's segment " +
                                "count " + segmentCount;
                            return null;
                        }
                    }
                    data.Swatters.Add(new SwatterRecord
                    {
                        Pos = pos,
                        EnemyType = enemyType,
                        Segnum = segnum,
                    });
                }

                // consoles[] deep validation (Phase 2b-2 consumer):
                // role in the contract set, 3 finite pos numbers,
                // segnum in range when present, and each named role
                // (primary/left/right) at most once -- DataClawMotion
                // selects its animation variant by role, so a
                // duplicate named role would be ambiguous data.
                JArray consoles = (JArray)root["consoles"];
                var namedRoles = new HashSet<string>();
                for (int i = 0; i < consoles.Count; i++)
                {
                    JObject rec = consoles[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "consoles[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "primary_console" &&
                        role != "left_console" &&
                        role != "right_console" && role != "console")
                    {
                        refusalReason = "consoles[" + i + "] role is " +
                            (role ?? "<missing>") + ", expected " +
                            "primary_console|left_console|right_console|console";
                        return null;
                    }
                    if (role != "console" && !namedRoles.Add(role))
                    {
                        refusalReason = "consoles[" + i + "] duplicates " +
                            "named role " + role;
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "consoles[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    string name;
                    if (!GetNullableString(rec, "name", out name))
                    {
                        refusalReason = "consoles[" + i +
                            "] name is not a string or null";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "consoles[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    int mineIndex;
                    if (!GetNullableInt(rec, "mine_index", out mineIndex))
                    {
                        refusalReason = "consoles[" + i +
                            "] mine_index is not an integer or null";
                        return null;
                    }
                    data.Consoles.Add(new ConsoleRecord
                    {
                        Role = role,
                        Name = name,
                        Pos = pos,
                        Segnum = segnum,
                        MineIndex = mineIndex,
                    });
                }

                // claws[] deep validation (Phase 2b-2): same shape
                // discipline as consoles[], role fixed to dataclaw.
                JArray claws = (JArray)root["claws"];
                for (int i = 0; i < claws.Count; i++)
                {
                    JObject rec = claws[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "claws[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "dataclaw")
                    {
                        refusalReason = "claws[" + i + "] role is " +
                            (role ?? "<missing>") + ", expected dataclaw";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "claws[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    string name;
                    if (!GetNullableString(rec, "name", out name))
                    {
                        refusalReason = "claws[" + i +
                            "] name is not a string or null";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "claws[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    int mineIndex;
                    if (!GetNullableInt(rec, "mine_index", out mineIndex))
                    {
                        refusalReason = "claws[" + i +
                            "] mine_index is not an integer or null";
                        return null;
                    }
                    data.Claws.Add(new ClawRecord
                    {
                        Name = name,
                        Pos = pos,
                        Segnum = segnum,
                        MineIndex = mineIndex,
                    });
                }

                // pits[] deep validation (Phase 2b-3 consumer):
                // role fixed to trapdoor_pit (a circular_door
                // record smuggled into pits[] is malformed data
                // and refuses, it does not become a trapdoor),
                // 3 finite pos numbers, segnum in range when
                // present, mine_index/d3_type typed-or-null.
                // circular_doors[] itself is not deep-validated
                // yet (no consumer); it is only required present.
                JArray pits = (JArray)root["pits"];
                for (int i = 0; i < pits.Count; i++)
                {
                    JObject rec = pits[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "pits[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "trapdoor_pit")
                    {
                        refusalReason = "pits[" + i + "] role is " +
                            (role ?? "<missing>") +
                            ", expected trapdoor_pit";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "pits[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "pits[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    int mineIndex;
                    if (!GetNullableInt(rec, "mine_index", out mineIndex))
                    {
                        refusalReason = "pits[" + i +
                            "] mine_index is not an integer or null";
                        return null;
                    }
                    string d3Type;
                    if (!GetNullableString(rec, "d3_type", out d3Type))
                    {
                        refusalReason = "pits[" + i +
                            "] d3_type is not a string or null";
                        return null;
                    }
                    DoorSoundsRecord pitSounds;
                    if (!TryParseDoorSounds(rec["sounds"],
                            "trapdoor_pit", "pits[" + i + "]",
                            out pitSounds, out refusalReason))
                        return null;
                    data.Pits.Add(new PitRecord
                    {
                        Pos = pos,
                        Segnum = segnum,
                        MineIndex = mineIndex,
                        D3Type = d3Type,
                        Sounds = pitSounds,
                    });
                }

                // circular_doors[] deep validation (Wave 2B
                // sound consumer): role circular_door, pos,
                // segnum, d3_type typed-or-null, sounds exact.
                // A trapdoor/door record smuggled here refuses.
                JArray circularDoors =
                    (JArray)root["circular_doors"];
                for (int i = 0; i < circularDoors.Count; i++)
                {
                    JObject rec = circularDoors[i] as JObject;
                    if (rec == null ||
                        GetString(rec, "role") != "circular_door")
                    {
                        refusalReason = "circular_doors[" + i +
                            "] is not a circular_door record";
                        return null;
                    }
                    Vector3 pos;
                    int segnum;
                    string d3Type;
                    if (!GetPos(rec, out pos) ||
                        !GetSegnum(rec, segmentCount, out segnum) ||
                        !GetNullableString(rec, "d3_type",
                            out d3Type))
                    {
                        refusalReason = "circular_doors[" + i +
                            "] pos/segnum/d3_type malformed";
                        return null;
                    }
                    DoorSoundsRecord cdSounds;
                    if (!TryParseDoorSounds(rec["sounds"],
                            "circular_door",
                            "circular_doors[" + i + "]",
                            out cdSounds, out refusalReason))
                        return null;
                    // Optional portal normal: lenient parse --
                    // a malformed/absent normal degrades to the
                    // legacy orientation, never refuses the
                    // whole sidecar for an orientation hint.
                    bool hasNormal = false;
                    Vector3 normal = Vector3.up;
                    JObject kin = rec["kinematics"] as JObject;
                    Vector3 n;
                    if (kin != null &&
                        GetPosArray(kin["normal"], out n) &&
                        n.sqrMagnitude > 0.25f &&
                        n.sqrMagnitude < 4.0f)
                    {
                        normal = n.normalized;
                        hasNormal = true;
                    }
                    bool hasBasis = false;
                    Vector3 right = Vector3.right;
                    Vector3 up = Vector3.forward;
                    Vector3 rv, uv;
                    if (kin != null &&
                        GetPosArray(kin["right"], out rv) &&
                        GetPosArray(kin["up"], out uv) &&
                        rv.sqrMagnitude > 0.25f &&
                        uv.sqrMagnitude > 0.25f)
                    {
                        right = rv.normalized;
                        up = uv.normalized;
                        hasBasis = true;
                    }
                    float openS = 1f, closeS = 1f, stayS = 2f;
                    JObject timings = rec["timings"] as JObject;
                    if (timings != null)
                    {
                        float tv;
                        if (GetFloat(timings, "open_s", out tv) &&
                            tv > 0.05f && tv < 60f) openS = tv;
                        if (GetFloat(timings, "close_s", out tv) &&
                            tv > 0.05f && tv < 60f) closeS = tv;
                        if (GetFloat(timings, "stay_s", out tv) &&
                            tv >= 0f && tv < 60f) stayS = tv;
                    }
                    bool initialLocked = kin != null &&
                        kin["initial_locked"] != null &&
                        kin["initial_locked"].Type ==
                            JTokenType.Boolean &&
                        (bool)kin["initial_locked"];
                    bool gbIgnore = kin == null ||
                        kin["gb_ignore_locked"] == null ||
                        kin["gb_ignore_locked"].Type !=
                            JTokenType.Boolean ||
                        (bool)kin["gb_ignore_locked"];
                    // Real-model fields: lenient, never refuse
                    // the sidecar for a visual upgrade hint.
                    string cdModel = null;
                    float diameterM = 0f, thicknessM = 0f;
                    float animFrames = 0f;
                    var pani = new List<CircularDoorPaniTrack>();
                    if (kin != null)
                    {
                        if (kin["model"] != null &&
                            kin["model"].Type == JTokenType.String)
                            cdModel = (string)kin["model"];
                        float fv;
                        if (GetFloat(kin, "diameter_m", out fv) &&
                            fv > 0.1f && fv < 100f)
                            diameterM = fv;
                        if (GetFloat(kin, "thickness_m", out fv) &&
                            fv > 0.01f && fv < 20f)
                            thicknessM = fv;
                        if (GetFloat(kin, "anim_frames", out fv) &&
                            fv > 0f && fv < 1000f)
                            animFrames = fv;
                        JArray paniArr = kin["pani"] as JArray;
                        if (paniArr != null)
                        {
                            foreach (JToken tok in paniArr)
                            {
                                JObject tr = tok as JObject;
                                JArray keys = tr == null ? null
                                    : tr["keys"] as JArray;
                                int sm;
                                if (tr == null || keys == null ||
                                    keys.Count == 0 ||
                                    !GetInt(tr, "sm", out sm))
                                    continue;
                                var frames =
                                    new List<float>();
                                var poss =
                                    new List<Vector3>();
                                bool bad = false;
                                foreach (JToken kt in keys)
                                {
                                    JArray ka = kt as JArray;
                                    Vector3 pv;
                                    if (ka == null ||
                                        ka.Count != 2 ||
                                        !GetPosArray(ka[1],
                                            out pv))
                                    { bad = true; break; }
                                    frames.Add(
                                        (float)ka[0]);
                                    poss.Add(pv);
                                }
                                if (!bad && frames.Count > 0)
                                    pani.Add(
                                        new CircularDoorPaniTrack
                                        {
                                            Sm = sm,
                                            Frames =
                                                frames.ToArray(),
                                            Pos = poss.ToArray(),
                                        });
                            }
                        }
                    }
                    data.CircularDoors.Add(new CircularDoorRecord
                    {
                        Pos = pos,
                        Segnum = segnum,
                        D3Type = d3Type,
                        Sounds = cdSounds,
                        HasNormal = hasNormal,
                        Normal = normal,
                        HasBasis = hasBasis,
                        Right = right,
                        Up = up,
                        OpenS = openS,
                        CloseS = closeS,
                        StayS = stayS,
                        InitialLocked = initialLocked,
                        GbIgnoreLocked = gbIgnore,
                        Model = cdModel,
                        DiameterM = diameterM,
                        ThicknessM = thicknessM,
                        AnimFrames = animFrames,
                        Pani = pani,
                    });
                }

                // doors[] deep validation (Phase 2b-4 consumer):
                // role door | static_prop_door (a circular_door
                // record smuggled into doors[] refuses whole -- it
                // does not become a mirrorable door), 3 finite pos
                // numbers, segnum in range when present, typed-or-
                // null prefab/d3_type/mine_index/portal/lock, and
                // kinematics null (stock motion, no mirroring) or
                // a well-formed object: motion_kind in the contract
                // set, travel_m a non-negative number or an
                // {up,down,left,right} object of them, open/close/
                // stay non-negative numbers, leaf/latch names
                // typed-or-null.
                JArray doors = (JArray)root["doors"];
                for (int i = 0; i < doors.Count; i++)
                {
                    JObject rec = doors[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "doors[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "door" && role != "static_prop_door")
                    {
                        refusalReason = "doors[" + i + "] role is " +
                            (role ?? "<missing>") +
                            ", expected door|static_prop_door";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "doors[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "doors[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    string prefab;
                    string d3Type;
                    string lockName;
                    int mineIndex;
                    int portal;
                    if (!GetNullableString(rec, "prefab", out prefab) ||
                        !GetNullableString(rec, "d3_type", out d3Type) ||
                        !GetNullableString(rec, "lock", out lockName) ||
                        !GetNullableInt(rec, "mine_index", out mineIndex) ||
                        !GetNullableInt(rec, "portal", out portal))
                    {
                        refusalReason = "doors[" + i +
                            "] prefab/d3_type/lock/mine_index/portal " +
                            "is not typed-or-null";
                        return null;
                    }
                    var door = new DoorRecord
                    {
                        Role = role,
                        Pos = pos,
                        Segnum = segnum,
                        Prefab = prefab,
                        D3Type = d3Type,
                        MineIndex = mineIndex,
                        Portal = portal,
                        Lock = lockName,
                    };
                    // Dec 21 doors burn-down: malformed kinematics
                    // degrades THIS door alone (stock motion, no
                    // mirroring, initial_locked still read when
                    // present) with a loud FAIL-OPEN log -- never
                    // refuses the whole sidecar. The L6 Nomad 2
                    // records (kinematics with doorway state but
                    // no motion_kind, pre-row) refused every
                    // system in the level; one door record must
                    // not do that (bot_weapons precedent).
                    string kinRefusal = null;
                    do
                    {
                    JToken kinToken = rec["kinematics"];
                    if (kinToken != null &&
                        kinToken.Type != JTokenType.Null)
                    {
                        JObject kin = kinToken as JObject;
                        if (kin == null)
                        {
                            kinRefusal = "doors[" + i +
                                "] kinematics is not an object or null";
                            break;
                        }
                        string kind = GetString(kin, "motion_kind");
                        if (kind != "slide" && kind != "split" &&
                            kind != "iris" && kind != "swing" &&
                            kind != "static" && kind != "circular")
                        {
                            kinRefusal = "doors[" + i +
                                "] kinematics.motion_kind is " +
                                (kind ?? "<missing>") +
                                ", expected slide|split|iris|swing|" +
                                "static|circular";
                            break;
                        }
                        door.HasKinematics = true;
                        door.MotionKind = kind;
                        if (kin["initial_locked"] != null &&
                            kin["initial_locked"].Type ==
                                JTokenType.Boolean)
                            door.InitialLocked =
                                (bool)kin["initial_locked"];
                        string axis;
                        string model;
                        string route;
                        string latchName;
                        if (!GetNullableString(kin, "motion_axis",
                                out axis) ||
                            !GetNullableString(kin, "d3_model",
                                out model) ||
                            !GetNullableString(kin, "route", out route) ||
                            !GetNullableString(kin, "latch_name",
                                out latchName))
                        {
                            kinRefusal = "doors[" + i +
                                "] kinematics motion_axis/d3_model/" +
                                "route/latch_name is not typed-or-null";
                            break;
                        }
                        door.MotionAxis = axis;
                        door.D3Model = model;
                        door.Route = route;
                        door.LatchName = latchName;
                        JToken travel = kin["travel_m"];
                        JObject travelObj = travel as JObject;
                        if (travelObj != null)
                        {
                            float up, down, left, right;
                            if (!GetNonNegativeFloat(travelObj, "up",
                                    out up) ||
                                !GetNonNegativeFloat(travelObj, "down",
                                    out down) ||
                                !GetNonNegativeFloat(travelObj, "left",
                                    out left) ||
                                !GetNonNegativeFloat(travelObj, "right",
                                    out right))
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.travel_m split values " +
                                    "are not non-negative numbers";
                                break;
                            }
                            door.TravelIsSplit = true;
                            door.TravelUp = up;
                            door.TravelDown = down;
                            door.TravelLeft = left;
                            door.TravelRight = right;
                        }
                        else
                        {
                            float travelM;
                            if (!GetNonNegativeFloat(kin, "travel_m",
                                    out travelM))
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.travel_m is not a " +
                                    "non-negative number or split object";
                                break;
                            }
                            door.TravelM = travelM;
                        }
                        float openS, closeS, stayS;
                        if (!GetNonNegativeFloat(kin, "open_s",
                                out openS) ||
                            !GetNonNegativeFloat(kin, "close_s",
                                out closeS) ||
                            !GetNonNegativeFloat(kin, "stay_s",
                                out stayS))
                        {
                            kinRefusal = "doors[" + i +
                                "] kinematics open_s/close_s/stay_s " +
                                "are not non-negative numbers";
                            break;
                        }
                        door.OpenS = openS;
                        door.CloseS = closeS;
                        door.StayS = stayS;
                        if (kin["latch_travel_m"] != null &&
                            kin["latch_travel_m"].Type !=
                                JTokenType.Null)
                        {
                            float latchTravel;
                            if (!GetNonNegativeFloat(kin,
                                    "latch_travel_m", out latchTravel))
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.latch_travel_m is " +
                                    "not a non-negative number";
                                break;
                            }
                            door.LatchTravelM = latchTravel;
                        }
                        JToken leafToken = kin["leaf_names"];
                        if (leafToken != null &&
                            leafToken.Type != JTokenType.Null)
                        {
                            JObject leafNames = leafToken as JObject;
                            if (leafNames == null)
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.leaf_names is not " +
                                    "an object or null";
                                break;
                            }
                            string leaf, top, left, right, bottom,
                                center;
                            if (!GetNullableString(leafNames, "leaf",
                                    out leaf) ||
                                !GetNullableString(leafNames, "top",
                                    out top) ||
                                !GetNullableString(leafNames, "left",
                                    out left) ||
                                !GetNullableString(leafNames, "right",
                                    out right) ||
                                !GetNullableString(leafNames, "bottom",
                                    out bottom) ||
                                !GetNullableString(leafNames, "center",
                                    out center))
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.leaf_names values " +
                                    "are not typed-or-null";
                                break;
                            }
                            door.LeafName = leaf;
                            door.TopLeafName = top;
                            door.LeftLeafName = left;
                            door.RightLeafName = right;
                            door.BottomLeafName = bottom;
                            door.CenterLeafName = center;
                        }
                        JToken irisToken = kin["iris_panels"];
                        if (irisToken != null &&
                            irisToken.Type != JTokenType.Null)
                        {
                            JArray irisArr = irisToken as JArray;
                            if (irisArr == null)
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.iris_panels is not an array or null";
                                break;
                            }
                            door.IrisPanels =
                                new List<DoorRecord.IrisPanelRecord>();
                            for (int pi = 0; pi < irisArr.Count; pi++)
                            {
                                JObject po = irisArr[pi] as JObject;
                                string pname = po == null ? null :
                                    GetString(po, "name");
                                if (po == null ||
                                    string.IsNullOrEmpty(pname))
                                {
                                    kinRefusal = "doors[" + i +
                                        "] iris_panels[" + pi +
                                        "] has no name";
                                    break;
                                }
                                DoorRecord.IrisPanelRecord panel =
                                    new DoorRecord.IrisPanelRecord();
                                panel.Name = pname;
                                JArray trav = po["travel"] as JArray;
                                if (trav != null)
                                {
                                    if (trav.Count != 3)
                                    {
                                        kinRefusal = "doors[" + i +
                                            "] iris_panels[" + pi +
                                            "] travel is not vec3";
                                        break;
                                    }
                                    panel.Travel = new Vector3(
                                        (float)trav[0], (float)trav[1],
                                        (float)trav[2]);
                                    panel.HasTravel = true;
                                }
                                if (po["rotate_deg"] != null)
                                    panel.RotateDeg =
                                        (float)po["rotate_deg"];
                                door.IrisPanels.Add(panel);
                            }
                            if (kinRefusal != null)
                                break;
                        }
                        // Hatch slab fields (Dec 22 2026):
                        // typed-or-absent; malformed degrades
                        // this door to stock (fail-open), it
                        // never refuses the sidecar.
                        string propModel;
                        if (!GetNullableString(kin,
                                "prop_mirror_model", out propModel))
                        {
                            kinRefusal = "doors[" + i +
                                "] kinematics.prop_mirror_model " +
                                "is not typed-or-null";
                            break;
                        }
                        door.PropMirrorModel = propModel;
                        if (kin["hatch_slab"] != null &&
                            kin["hatch_slab"].Type ==
                                JTokenType.Boolean)
                            door.HatchSlab =
                                (bool)kin["hatch_slab"];
                        JToken slabToken = kin["slab_panels"];
                        if (slabToken != null &&
                            slabToken.Type != JTokenType.Null)
                        {
                            JArray slabArr = slabToken as JArray;
                            if (slabArr == null ||
                                slabArr.Count == 0)
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.slab_panels " +
                                    "is not a non-empty array";
                                break;
                            }
                            var panels =
                                new List<SlabPanelRecord>();
                            bool slabOk = true;
                            for (int q = 0; q < slabArr.Count; q++)
                            {
                                JObject panel =
                                    slabArr[q] as JObject;
                                string panelName = panel != null
                                    ? GetString(panel, "name")
                                    : null;
                                JArray travelArr = panel != null
                                    ? panel["travel"] as JArray
                                    : null;
                                if (string.IsNullOrEmpty(panelName) ||
                                    travelArr == null ||
                                    travelArr.Count != 3)
                                {
                                    slabOk = false;
                                    break;
                                }
                                float[] tv = new float[3];
                                for (int a = 0; a < 3; a++)
                                {
                                    JToken t = travelArr[a];
                                    if (t == null ||
                                        (t.Type != JTokenType.Float &&
                                         t.Type != JTokenType.Integer))
                                    {
                                        slabOk = false;
                                        break;
                                    }
                                    tv[a] = (float)t;
                                    if (float.IsNaN(tv[a]) ||
                                        float.IsInfinity(tv[a]))
                                    {
                                        slabOk = false;
                                        break;
                                    }
                                }
                                if (!slabOk)
                                    break;
                                panels.Add(new SlabPanelRecord
                                {
                                    Name = panelName,
                                    Travel = new Vector3(
                                        tv[0], tv[1], tv[2]),
                                });
                            }
                            if (!slabOk)
                            {
                                kinRefusal = "doors[" + i +
                                    "] kinematics.slab_panels " +
                                    "entry malformed";
                                break;
                            }
                            door.SlabPanels = panels;
                        }
                    }
                    } while (false);
                    if (kinRefusal != null)
                    {
                        // Keep doorway initial_locked even when
                        // the motion data is unusable.
                        JObject kinObj =
                            rec["kinematics"] as JObject;
                        if (kinObj != null &&
                            kinObj["initial_locked"] != null &&
                            kinObj["initial_locked"].Type ==
                                JTokenType.Boolean)
                            door.InitialLocked =
                                (bool)kinObj["initial_locked"];
                        door.HasKinematics = false;
                        door.MotionKind = null;
                        Log("[D3Sidecar] FAIL-OPEN " + kinRefusal +
                            "; door kinematics skipped, rest of " +
                            "sidecar loads");
                    }
                    DoorSoundsRecord doorSounds;
                    if (!TryParseDoorSounds(rec["sounds"], role,
                            "doors[" + i + "]", out doorSounds,
                            out refusalReason))
                        return null;
                    door.Sounds = doorSounds;
                    data.Doors.Add(door);
                }

                // pickups[] deep validation (Phase 2b-5 consumer):
                // role in the contract set, 3 finite pos numbers,
                // item_type/d3_name typed-or-null. A super_laser
                // role is what the laser consumers key on; an
                // unknown role is malformed data and refuses
                // whole, it does not silently become an ordinary
                // pickup. Segnum range is enforced on super_laser
                // records (the ones consumed); on ordinary
                // pickups it is typed-or-null only -- an
                // out-of-range segnum on an energy pickup must
                // not refuse the whole level's D3 behaviour.
                JArray pickups = (JArray)root["pickups"];
                for (int i = 0; i < pickups.Count; i++)
                {
                    JObject rec = pickups[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "pickups[" + i + "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "super_laser" &&
                        role != "afterburner" &&
                        role != "security_key" &&
                        role != "security_pass" && role != "pickup" &&
                        role != "player_gun" &&
                        role != "player_ammo" && role != "quad" &&
                        role != "gunboy" &&
                        role != "player_secondary")
                    {
                        refusalReason = "pickups[" + i + "] role is " +
                            (role ?? "<missing>") +
                            ", expected super_laser|afterburner|" +
                            "security_key|security_pass|pickup|" +
                            "player_gun|player_ammo|quad|gunboy|" +
                            "player_secondary";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "pickups[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    int segnum;
                    bool segOk = role == "super_laser" ||
                        role == "afterburner"
                        ? GetSegnum(rec, segmentCount, out segnum)
                        : GetNullableInt(rec, "segnum", out segnum);
                    if (!segOk)
                    {
                        refusalReason = "pickups[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    string itemType;
                    string d3Name;
                    if (!GetNullableString(rec, "item_type",
                            out itemType) ||
                        !GetNullableString(rec, "d3_name", out d3Name))
                    {
                        refusalReason = "pickups[" + i +
                            "] item_type/d3_name is not typed-or-null";
                        return null;
                    }
                    int ammoCount;
                    if (!GetNullableInt(rec, "d3_ammo_count",
                            out ammoCount) || ammoCount < -1)
                    {
                        refusalReason = "pickups[" + i +
                            "] d3_ammo_count is not a " +
                            "non-negative int or null";
                        return null;
                    }
                    int pwIndex;
                    if (!GetNullableInt(rec,
                            "player_weapon_index", out pwIndex) ||
                        pwIndex < -1 || pwIndex > 9)
                    {
                        refusalReason = "pickups[" + i +
                            "] player_weapon_index is not " +
                            "0-9 or null";
                        return null;
                    }
                    int psIndex;
                    if (!GetNullableInt(rec,
                            "player_secondary_index",
                            out psIndex) ||
                        psIndex < -1 || psIndex > 9)
                    {
                        refusalReason = "pickups[" + i +
                            "] player_secondary_index is not " +
                            "0-9 or null";
                        return null;
                    }
                    string identityVia;
                    if (!GetNullableString(rec, "identity_via",
                            out identityVia))
                    {
                        refusalReason = "pickups[" + i +
                            "] identity_via is not typed-or-null";
                        return null;
                    }
                    bool secret = false;
                    if (rec["secret"] != null &&
                        rec["secret"].Type != JTokenType.Null)
                    {
                        if (rec["secret"].Type !=
                            JTokenType.Boolean)
                        {
                            refusalReason = "pickups[" + i +
                                "] secret is not a bool or null";
                            return null;
                        }
                        secret = (bool)rec["secret"];
                    }
                    if (role == "player_secondary" && psIndex < 0)
                    {
                        refusalReason = "pickups[" + i +
                            "] role player_secondary without " +
                            "player_secondary_index";
                        return null;
                    }
                    if ((role == "player_gun" ||
                         role == "player_ammo") && pwIndex < 0)
                    {
                        refusalReason = "pickups[" + i + "] role " +
                            role + " without player_weapon_index";
                        return null;
                    }
                    data.Pickups.Add(new PickupRecord
                    {
                        Role = role,
                        Pos = pos,
                        Segnum = segnum,
                        ItemType = itemType,
                        D3Name = d3Name,
                        D3AmmoCount = ammoCount,
                        PlayerWeaponIndex = pwIndex,
                        PlayerSecondaryIndex = psIndex,
                        IdentityVia = identityVia,
                        Secret = secret,
                    });
                }


                // forcefields[] deep validation (Dec 15 2026
                // consumer): role forcefield, 3 finite pos
                // numbers; kind/spec typed when present (older
                // sidecars carry neither). A malformed kind
                // refuses whole rather than silently leaving a
                // gate up or dropping it.
                JArray forcefields = (JArray)root["forcefields"];
                for (int i = 0; i < forcefields.Count; i++)
                {
                    JObject rec = forcefields[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "forcefields[" + i +
                            "] is not an object";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "forcefields[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    int segnum;
                    if (!GetNullableInt(rec, "segnum", out segnum))
                    {
                        refusalReason = "forcefields[" + i +
                            "] segnum is not typed-or-null";
                        return null;
                    }
                    string kind;
                    string room;
                    if (!GetNullableString(rec, "kind", out kind) ||
                        !GetNullableString(rec, "room", out room))
                    {
                        refusalReason = "forcefields[" + i +
                            "] kind/room is not typed-or-null";
                        return null;
                    }
                    if (kind != null && kind != "switch" &&
                        kind != "destroy_count" && kind != "pass" &&
                        kind != "trigger" && kind != "initial_down" &&
                        kind != "timer" && kind != "permanent" &&
                        kind != "script")
                    {
                        refusalReason = "forcefields[" + i +
                            "] kind is " + kind;
                        return null;
                    }
                    int ffPortal;
                    if (!GetNullableInt(rec, "portal",
                            out ffPortal))
                    {
                        refusalReason = "forcefields[" + i +
                            "] portal is not typed-or-null";
                        return null;
                    }
                    var ffRec = new ForcefieldRecord
                    {
                        Pos = pos, Segnum = segnum, Kind = kind,
                        Room = room, Portal = ffPortal,
                    };
                    if (rec["width_m"] != null &&
                        (rec["width_m"].Type == JTokenType.Float ||
                         rec["width_m"].Type == JTokenType.Integer))
                        ffRec.WidthM = (float)rec["width_m"];
                    if (rec["height_m"] != null &&
                        (rec["height_m"].Type == JTokenType.Float ||
                         rec["height_m"].Type == JTokenType.Integer))
                        ffRec.HeightM = (float)rec["height_m"];
                    // Shape polygon (Dec 29): optional, but
                    // when present must be >=3 finite verts;
                    // malformed poly refuses whole rather
                    // than silently reverting to a square.
                    JArray polyArr = rec["poly"] as JArray;
                    if (rec["poly"] != null)
                    {
                        if (polyArr == null ||
                            polyArr.Count < 3)
                        {
                            refusalReason = "forcefields[" + i +
                                "] poly is not >=3 verts";
                            return null;
                        }
                        var verts = new List<Vector3>();
                        foreach (JToken t in polyArr)
                        {
                            Vector3 v;
                            if (!GetPosArray(t, out v))
                            {
                                refusalReason =
                                    "forcefields[" + i +
                                    "] poly vert is not " +
                                    "3 finite numbers";
                                return null;
                            }
                            verts.Add(v);
                        }
                        ffRec.Poly = verts.ToArray();
                    }
                    Vector3 ffNormal;
                    if (rec["normal"] != null &&
                        GetPosArray(rec["normal"],
                            out ffNormal) &&
                        ffNormal.sqrMagnitude > 0.5f)
                    {
                        ffRec.Normal =
                            ffNormal.normalized;
                        ffRec.HasNormal = true;
                    }
                    JObject spec = rec["spec"] as JObject;
                    if (spec != null)
                    {
                        JArray owners = spec["pass_owners"] as JArray;
                        if (owners != null)
                        {
                            var list = new List<string>();
                            foreach (JToken t in owners)
                                if (t.Type == JTokenType.String)
                                    list.Add((string)t);
                            ffRec.PassOwners = list.ToArray();
                        }
                        ffRec.InitialDown =
                            spec["initial_down"] != null &&
                            spec["initial_down"].Type ==
                                JTokenType.Boolean &&
                            (bool)spec["initial_down"];
                        string initState = spec[
                            "initial_state"] == null
                            ? null : (string)spec[
                                "initial_state"];
                        if (initState == "down")
                            ffRec.InitialDown = true;
                        else if (initState == "up")
                            ffRec.InitialUp = true;
                        JObject dt = spec["drop_trigger"] as JObject;
                        if (dt != null)
                        {
                            Vector3 c;
                            if (GetPosArray(dt["centre"], out c))
                            {
                                ffRec.HasDropTrigger = true;
                                ffRec.DropTriggerCentre = c;
                                ffRec.DropTriggerRadius =
                                    dt["radius"] != null
                                        ? (float)dt["radius"] : 0f;
                            }
                        }
                        JObject rt = spec["raise_trigger"] as JObject;
                        if (rt != null)
                        {
                            Vector3 c;
                            if (GetPosArray(rt["centre"], out c))
                            {
                                ffRec.HasRaiseTrigger = true;
                                ffRec.RaiseTriggerCentre = c;
                                ffRec.RaiseTriggerRadius =
                                    rt["radius"] != null
                                        ? (float)rt["radius"] : 0f;
                            }
                        }
                    }
                    JArray aliasArr = rec["aliases"]
                        as JArray;
                    if (aliasArr != null)
                    {
                        var al = new List<string>();
                        foreach (JToken t in aliasArr)
                        {
                            JObject ao = t as JObject;
                            if (ao != null
                                && ao["room"] != null
                                && ao["portal"] != null)
                                al.Add((string)ao["room"]
                                    + "|" + ao["portal"]
                                        .Value<int>());
                            else if (t.Type
                                == JTokenType.String)
                                al.Add((string)t);
                        }
                        ffRec.Aliases = al.ToArray();
                    }
                    data.Forcefields.Add(ffRec);
                }

                // relentless_spawns[] deep validation (Phase 2b-6
                // consumer): role relentless_spawn, designation
                // name typed-or-null and unique when present (it
                // names the design decision; a duplicate would be
                // ambiguous data), 3 finite pos numbers, segnum
                // in range when present, enemy_type required (the
                // typed match key), d3_index typed-or-null and
                // non-negative when present. Empty is valid: the
                // level designates no relentless robot.
                JArray relentlessSpawns =
                    (JArray)root["relentless_spawns"];
                var relentlessNames = new HashSet<string>();
                for (int i = 0; i < relentlessSpawns.Count; i++)
                {
                    JObject rec = relentlessSpawns[i] as JObject;
                    if (rec == null)
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] is not an object";
                        return null;
                    }
                    string role = GetString(rec, "role");
                    if (role != "relentless_spawn")
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] role is " + (role ?? "<missing>") +
                            ", expected relentless_spawn";
                        return null;
                    }
                    string name;
                    if (!GetNullableString(rec, "name", out name) ||
                        (name != null && name.Length == 0))
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] name is not a non-empty string or null";
                        return null;
                    }
                    if (name != null && !relentlessNames.Add(name))
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] duplicate designation name '" + name + "'";
                        return null;
                    }
                    Vector3 pos;
                    if (!GetPos(rec, out pos))
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] pos is not 3 finite numbers";
                        return null;
                    }
                    int segnum;
                    if (!GetSegnum(rec, segmentCount, out segnum))
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] segnum outside the level's segment " +
                            "count " + segmentCount;
                        return null;
                    }
                    string enemyType = GetString(rec, "enemy_type");
                    if (string.IsNullOrEmpty(enemyType))
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] enemy_type missing";
                        return null;
                    }
                    int d3Index;
                    if (!GetNullableInt(rec, "d3_index", out d3Index) ||
                        d3Index < -1)
                    {
                        refusalReason = "relentless_spawns[" + i +
                            "] d3_index is not a non-negative integer " +
                            "or null";
                        return null;
                    }
                    data.RelentlessSpawns.Add(new RelentlessSpawnRecord
                    {
                        Name = name,
                        Pos = pos,
                        Segnum = segnum,
                        EnemyType = enemyType,
                        D3Index = d3Index,
                    });
                }

                // alarm deep validation (Phase 2b-2 consumer): null
                // is a level without the alarm (schema working, not
                // missing data). Non-null must carry both audio file
                // names (bare file names -- they are resolved next
                // to GameMod.dll, never as paths) and a console_pos
                // that resolves to exactly one consoles[] record,
                // matching console_name when both name it. The
                // emitter guarantees console_pos is identical to
                // that record's pos and refuses to emit an alarm
                // whose console was not emitted (contract sections
                // 4/8); a sidecar violating that is stale or
                // hand-broken and refuses whole, like any other
                // binding failure.
                JToken alarmToken = root["alarm"];
                if (alarmToken.Type != JTokenType.Null)
                {
                    JObject alarm = alarmToken as JObject;
                    if (alarm == null)
                    {
                        refusalReason = "alarm is not an object or null";
                        return null;
                    }
                    string consoleName;
                    if (!GetNullableString(alarm, "console_name",
                            out consoleName))
                    {
                        refusalReason = "alarm console_name is not a " +
                            "string or null";
                        return null;
                    }
                    Vector3 consolePos;
                    if (!GetPosArray(alarm["console_pos"], out consolePos))
                    {
                        refusalReason = "alarm console_pos is not 3 " +
                            "finite numbers";
                        return null;
                    }
                    string sirenFile = GetString(alarm, "siren_file");
                    string voiceFile = GetString(alarm, "voice_file");
                    if (!IsBareFileName(sirenFile) ||
                        !IsBareFileName(voiceFile))
                    {
                        refusalReason = "alarm siren_file/voice_file " +
                            "missing or not bare file names";
                        return null;
                    }
                    ConsoleRecord resolved = null;
                    foreach (ConsoleRecord rec in data.Consoles)
                    {
                        if (Vector3.Distance(rec.Pos, consolePos) > 0.001f)
                            continue;
                        if (!string.IsNullOrEmpty(consoleName) &&
                            rec.Name != consoleName)
                            continue;
                        if (resolved != null)
                        {
                            refusalReason = "alarm console_pos resolves " +
                                "to more than one consoles[] record";
                            return null;
                        }
                        resolved = rec;
                    }
                    if (resolved == null)
                    {
                        refusalReason = "alarm console_pos resolves to " +
                            "no consoles[] record; alarm and consoles " +
                            "are not from the same convert";
                        return null;
                    }
                    data.Alarm = new AlarmRecord
                    {
                        ConsoleName = consoleName,
                        ConsolePos = consolePos,
                        Console = resolved,
                        SirenFile = sirenFile,
                        VoiceFile = voiceFile,
                    };
                }
                // (ParseMatcenCarry is a static helper below.)
                // matcens[] deep validation (BotWeapons spawn
                // identity, Dec 13, 2026): pos + prod gnames.
                {
                    JArray matcens = (JArray)root["matcens"];
                    for (int i = 0; i < matcens.Count; i++)
                    {
                        JObject rec = matcens[i] as JObject;
                        Vector3 mpos;
                        int msegnum;
                        string prod1, prod2;
                        if (rec == null ||
                            GetString(rec, "role") != "matcen" ||
                            !GetPos(rec, out mpos) ||
                            !GetSegnum(rec, segmentCount, out msegnum) ||
                            !GetNullableString(rec, "prod_1", out prod1) ||
                            !GetNullableString(rec, "prod_2", out prod2))
                        {
                            refusalReason = "matcens[" + i +
                                "] malformed";
                            return null;
                        }
                        // Optional MTCN consumer fields:
                        // fail-open per field (see
                        // MatcenRecord).
                        string mname;
                        if (!GetNullableString(rec, "name",
                                out mname))
                            mname = null;
                        int maxProd, prod1Max, prod2Max;
                        if (!GetInt(rec, "max_prod", out maxProd))
                            maxProd = -1;
                        if (!GetInt(rec, "prod_1_max",
                                out prod1Max))
                            prod1Max = -1;
                        if (!GetInt(rec, "prod_2_max",
                                out prod2Max))
                            prod2Max = -1;
                        float preprod, postprod, prod1Time,
                            prod2Time;
                        if (!GetFloat(rec, "preprod_time",
                                out preprod) || preprod < 0f)
                            preprod = 0f;
                        if (!GetFloat(rec, "postprod_time",
                                out postprod) || postprod < 0f)
                            postprod = 0f;
                        if (!GetFloat(rec, "prod_1_time",
                                out prod1Time) || prod1Time < 0f)
                            prod1Time = 0f;
                        if (!GetFloat(rec, "prod_2_time",
                                out prod2Time) || prod2Time < 0f)
                            prod2Time = 0f;
                        MatcenRecord mrec = new MatcenRecord
                        {
                            Pos = mpos,
                            Segnum = msegnum,
                            Prod1 = prod1,
                            Prod2 = prod2,
                            Name = mname,
                            MaxProd = maxProd,
                            PreprodTime = preprod,
                            PostprodTime = postprod,
                            Prod1Time = prod1Time,
                            Prod1Max = prod1Max,
                            Prod2Time = prod2Time,
                            Prod2Max = prod2Max,
                        };
                        ParseMatcenCarry(rec, mrec);
                        data.Matcens.Add(mrec);
                    }
                    // matcens_unemitted[] (Dec 21 2026):
                    // additive, fail-open per record -- a
                    // malformed record is skipped + logged,
                    // never refuses the sidecar.
                    JArray unemitted =
                        root["matcens_unemitted"] as JArray;
                    if (unemitted != null)
                    {
                        for (int i = 0; i < unemitted.Count; i++)
                        {
                            JObject rec =
                                unemitted[i] as JObject;
                            Vector3 mpos;
                            if (rec == null ||
                                GetString(rec, "role") !=
                                    "matcen" ||
                                !GetPos(rec, out mpos))
                            {
                                Log("[D3Sidecar] " +
                                    "matcens_unemitted[" + i +
                                    "] malformed; skipped");
                                continue;
                            }
                            string mname;
                            if (!GetNullableString(rec,
                                    "name", out mname))
                                mname = null;
                            int uMaxProd;
                            if (!GetInt(rec, "max_prod",
                                    out uMaxProd))
                                uMaxProd = -1;
                            float uPre, uPost;
                            if (!GetFloat(rec,
                                    "preprod_time", out uPre)
                                || uPre < 0f)
                                uPre = 0f;
                            if (!GetFloat(rec,
                                    "postprod_time", out uPost)
                                || uPost < 0f)
                                uPost = 0f;
                            MatcenRecord mrec =
                                new MatcenRecord
                            {
                                Pos = mpos,
                                Segnum = -1,
                                Name = mname,
                                MaxProd = uMaxProd,
                                PreprodTime = uPre,
                                PostprodTime = uPost,
                            };
                            ParseMatcenCarry(rec, mrec);
                            data.MatcensUnemitted.Add(mrec);
                        }
                    }
                }

                // glass[] validation (Dec 16, 2026 GlassGuard
                // consumer): additive section, absent in older
                // sidecars (empty list, guard off -- not a
                // refusal). A malformed record degrades that
                // record only (skipped + logged), never the
                // whole sidecar: the Dec 16 trapdoor lesson is
                // that one bad record must not kill every D3
                // system in the level.
                {
                    JToken glassToken = root["glass"];
                    if (glassToken != null)
                    {
                        JArray glass = glassToken as JArray;
                        if (glass == null)
                        {
                            Log("[D3Sidecar] glass is not an " +
                                "array; glass guard OFF for " +
                                "this level (sidecar stands).");
                        }
                        else
                        {
                            int skipped = 0;
                            for (int i = 0; i < glass.Count; i++)
                            {
                                JObject rec = glass[i] as JObject;
                                Vector3 gpos;
                                int gsegnum;
                                if (rec == null ||
                                    GetString(rec, "role") !=
                                        "breakable_glass" ||
                                    !GetPos(rec, out gpos) ||
                                    !GetSegnum(rec, segmentCount,
                                        out gsegnum))
                                {
                                    skipped++;
                                    continue;
                                }
                                int room, portal, croom, cportal;
                                // breakable: absent or non-bool
                                // -> false (safe default, see
                                // GlassRecord.Breakable), logged
                                // once below via the summary.
                                bool breakable = false;
                                JToken breakableToken =
                                    rec["breakable"];
                                if (breakableToken != null &&
                                    breakableToken.Type ==
                                        JTokenType.Boolean)
                                    breakable =
                                        breakableToken.Value<bool>();
                                if (!GetInt(rec, "room", out room))
                                    room = -1;
                                if (!GetInt(rec, "portal",
                                        out portal))
                                    portal = -1;
                                if (!GetInt(rec, "croom", out croom))
                                    croom = -1;
                                if (!GetInt(rec, "cportal",
                                        out cportal))
                                    cportal = -1;
                                data.Glass.Add(new GlassRecord
                                {
                                    Pos = gpos,
                                    Segnum = gsegnum,
                                    Tex = GetString(rec, "tex"),
                                    Room = room,
                                    Portal = portal,
                                    CRoom = croom,
                                    CPortal = cportal,
                                    Breakable = breakable,
                                });
                            }
                            if (skipped > 0)
                                Log("[D3Sidecar] glass: skipped " +
                                    skipped + " malformed " +
                                    "record(s); " +
                                    data.Glass.Count +
                                    " pane(s) stand.");
                        }
                    }
                }

                // glass_break_sound (Dec 17 2026 glass remainder):
                // one sound record (slot "break", table.gam
                // BreakingGlass). Absent/null on older sidecars ->
                // no break sound (fail open, panes still break).
                // Malformed degrades this record only, logged --
                // never whole-sidecar refusal (glass philosophy).
                {
                    JToken gbsToken = root["glass_break_sound"];
                    if (gbsToken != null &&
                        gbsToken.Type != JTokenType.Null)
                    {
                        SoundRecord gbs;
                        string gbsRefusal;
                        if (TryParseSoundRecord(gbsToken, "break",
                                true, "glass_break_sound",
                                out gbs, out gbsRefusal) &&
                            gbs != null)
                        {
                            data.GlassBreakSound = gbs;
                        }
                        else
                        {
                            Log("[D3Sidecar] glass_break_sound " +
                                "malformed (" +
                                (gbsRefusal ?? "empty") +
                                "); break sound OFF, sidecar " +
                                "stands.");
                        }
                    }
                }

                // barrel_blasts[] validation (Dec 17 2026
                // napalm-barrels job): additive section, absent
                // in older sidecars (empty list, blast off --
                // not a refusal). Malformed record degrades
                // that record only (skipped + logged), never
                // the whole sidecar (glass philosophy). Bounds
                // are sanity rails over table.gam data: radius
                // (0, 60] m (Prisondatasphere 250 D3 = 50 m is
                // the largest placed-clutter page), damage
                // [0, 500], impact time [0, 10] s.
                {
                    JToken bbToken = root["barrel_blasts"];
                    if (bbToken != null)
                    {
                        JArray bb = bbToken as JArray;
                        if (bb == null)
                        {
                            Log("[D3Sidecar] barrel_blasts is "
                                + "not an array; barrel blast OFF "
                                + "for this level (sidecar "
                                + "stands).");
                        }
                        else
                        {
                            int skipped = 0;
                            for (int i = 0; i < bb.Count; i++)
                            {
                                JObject rec = bb[i] as JObject;
                                Vector3 bpos;
                                int mineIndex, prob;
                                float radiusM, impactTimeS,
                                    impactDamage, delayMin,
                                    delayMax;
                                if (rec == null ||
                                    GetString(rec, "gname") == null ||
                                    !GetPos(rec, out bpos) ||
                                    !GetInt(rec, "mine_index",
                                        out mineIndex) ||
                                    mineIndex < -1 ||
                                    mineIndex > 200 ||
                                    !GetNonNegativeFloat(rec,
                                        "radius_m", out radiusM) ||
                                    radiusM > 60f ||
                                    !GetNonNegativeFloat(rec,
                                        "impact_time_s",
                                        out impactTimeS) ||
                                    impactTimeS > 10f ||
                                    !GetNonNegativeFloat(rec,
                                        "impact_damage",
                                        out impactDamage) ||
                                    impactDamage > 500f ||
                                    !GetInt(rec,
                                        "shockwave_probability",
                                        out prob) ||
                                    prob < 0 || prob > 100 ||
                                    !GetNonNegativeFloat(rec,
                                        "death_delay_min_s",
                                        out delayMin) ||
                                    !GetNonNegativeFloat(rec,
                                        "death_delay_max_s",
                                        out delayMax) ||
                                    delayMax > 30f)
                                {
                                    skipped++;
                                    continue;
                                }
                                var record =
                                    new BarrelBlastRecord
                                {
                                    Gname = GetString(rec, "gname"),
                                    Carrier =
                                        GetString(rec, "carrier")
                                        ?? "prop_clutter",
                                    Model = GetString(rec, "model"),
                                    MineIndex = mineIndex,
                                    Pos = bpos,
                                    RadiusM = radiusM,
                                    ImpactTimeS = impactTimeS,
                                    ImpactDamage = impactDamage,
                                    ShockwaveProbability = prob,
                                    DeathDelayMinS = delayMin,
                                    DeathDelayMaxS = delayMax,
                                };
                                JObject sw = rec["script_weapon"]
                                    as JObject;
                                if (sw != null)
                                {
                                    float swRadius, swTime,
                                        swPlayer, swGeneric;
                                    if (GetString(sw, "name")
                                            == null ||
                                        !GetNonNegativeFloat(sw,
                                            "radius_m",
                                            out swRadius) ||
                                        swRadius > 60f ||
                                        !GetNonNegativeFloat(sw,
                                            "impact_time_s",
                                            out swTime) ||
                                        swTime > 10f ||
                                        !GetNonNegativeFloat(sw,
                                            "impact_player_damage",
                                            out swPlayer) ||
                                        swPlayer > 500f ||
                                        !GetNonNegativeFloat(sw,
                                            "impact_generic_damage",
                                            out swGeneric) ||
                                        swGeneric > 500f)
                                    {
                                        skipped++;
                                        continue;
                                    }
                                    record.ScriptWeaponName =
                                        GetString(sw, "name");
                                    record.ScriptWeaponRadiusM =
                                        swRadius;
                                    record.ScriptWeaponImpactTimeS =
                                        swTime;
                                    record.ScriptWeaponPlayerDamage =
                                        swPlayer;
                                    record.ScriptWeaponGenericDamage =
                                        swGeneric;
                                }
                                JArray outcomes =
                                    rec["death_outcomes"] as JArray;
                                if (outcomes != null)
                                {
                                    foreach (JToken tok in outcomes)
                                    {
                                        JObject oc = tok as JObject;
                                        int oprob;
                                        float olo, ohi;
                                        bool oshock;
                                        if (oc == null ||
                                            !GetInt(oc, "probability",
                                                out oprob) ||
                                            oprob < 0 || oprob > 100 ||
                                            !GetNonNegativeFloat(oc,
                                                "delay_min_s",
                                                out olo) ||
                                            !GetNonNegativeFloat(oc,
                                                "delay_max_s",
                                                out ohi) ||
                                            ohi > 30f ||
                                            !GetBool(oc, "shockwave",
                                                out oshock))
                                            continue;
                                        record.DeathOutcomes.Add(
                                            new DeathOutcomeRecord
                                        {
                                            Probability = oprob,
                                            DelayMinS = olo,
                                            DelayMaxS = ohi,
                                            Shockwave = oshock,
                                        });
                                    }
                                }
                                data.BarrelBlasts.Add(record);
                            }
                            if (skipped > 0)
                                Log("[D3Sidecar] barrel_blasts: "
                                    + "skipped " + skipped
                                    + " malformed record(s); "
                                    + data.BarrelBlasts.Count
                                    + " record(s) stand.");
                        }
                    }
                }

                // switches[] validation (Dec 20 2026 universal
                // destroyable death): additive, absent/older =
                // empty list (guard off, stock behaviour).
                // Malformed record skipped + logged only.
                {
                    JArray swArr = root["switches"] as JArray;
                    if (swArr != null)
                    {
                        int swSkipped = 0;
                        for (int i = 0; i < swArr.Count; i++)
                        {
                            JObject rec = swArr[i] as JObject;
                            Vector3 spos;
                            if (rec == null ||
                                GetString(rec, "gname") == null ||
                                !GetPos(rec, out spos))
                            {
                                swSkipped++;
                                continue;
                            }
                            bool sdest;
                            if (!GetBool(rec, "destroyable",
                                    out sdest))
                                sdest = false;
                            data.Switches.Add(new SwitchRecord
                            {
                                Name = GetString(rec, "name"),
                                Gname = GetString(rec, "gname"),
                                Carrier =
                                    GetString(rec, "carrier"),
                                Destroyable = sdest,
                                Pos = spos,
                                Model = GetString(rec, "model"),
                                Family =
                                    GetString(rec, "family"),
                            });
                        }
                        if (swSkipped > 0)
                            Log("[D3Sidecar] switches: skipped "
                                + swSkipped
                                + " malformed record(s); "
                                + data.Switches.Count
                                + " record(s) stand.");
                    }
                }

                // bot_weapons[] deep validation (Dec 13, 2026
                // consumer): additive section, absent in older
                // sidecars (empty list, feature off -- not a
                // refusal). A half-parsed battery table must
                // never drive a bot, so a malformed RECORD is
                // skipped whole (that bot stays stock) -- but
                // since Dec 21 2026 (L4 steps/waits block: one
                // misaligned battery refused the whole sidecar
                // and every system it feeds) it degrades ALONE,
                // loud FAIL-OPEN like room_ambient, and the
                // rest of the sidecar loads. Only a section
                // that is not an array at all still refuses.
                // consumer_active is recomputed here from the
                // recipes, never trusted from the file: a
                // sidecar claiming active with an unmapped
                // battery is malformed data (record skipped).
                JToken botWeaponsToken = root["bot_weapons"];
                if (botWeaponsToken != null)
                {
                    JArray botWeapons = botWeaponsToken as JArray;
                    if (botWeapons == null)
                    {
                        refusalReason = "bot_weapons is not an array";
                        return null;
                    }
                    var botWeaponGnames = new HashSet<string>();
                    for (int i = 0; i < botWeapons.Count; i++)
                    {
                        JObject rec = botWeapons[i] as JObject;
                        if (rec == null)
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] is not an object";
                            goto NextBotWeapon;
                        }
                        if (GetString(rec, "role") != "bot_weapons")
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] role is not bot_weapons";
                            goto NextBotWeapon;
                        }
                        string gname = GetString(rec, "gname");
                        if (string.IsNullOrEmpty(gname) ||
                            !botWeaponGnames.Add(gname))
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] gname missing or duplicate";
                            goto NextBotWeapon;
                        }
                        string bwEnemyType;
                        string bwSkinPrefab;
                        if (!GetNullableString(rec, "enemy_type",
                                out bwEnemyType) ||
                            !GetNullableString(rec, "skin_prefab",
                                out bwSkinPrefab))
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] enemy_type/skin_prefab is not a " +
                                "string or null";
                            goto NextBotWeapon;
                        }
                        bool matcenProd;
                        bool claimedActive;
                        if (!GetBool(rec, "matcen_prod", out matcenProd) ||
                            !GetBool(rec, "consumer_active",
                                out claimedActive))
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] matcen_prod/consumer_active is " +
                                "not a boolean";
                            goto NextBotWeapon;
                        }
                        var bwRecord = new BotWeaponsRecord
                        {
                            Gname = gname,
                            EnemyType = bwEnemyType,
                            SkinPrefab = bwSkinPrefab,
                            MatcenProd = matcenProd,
                        };
                        JArray instances = rec["instances"] as JArray;
                        if (instances == null)
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] instances is not an array";
                            goto NextBotWeapon;
                        }
                        for (int j = 0; j < instances.Count; j++)
                        {
                            JObject inst = instances[j] as JObject;
                            Vector3 ipos;
                            int isegnum;
                            if (inst == null ||
                                !GetPos(inst, out ipos) ||
                                !GetSegnum(inst, segmentCount,
                                    out isegnum))
                            {
                                refusalReason = "bot_weapons[" + i +
                                    "] instances[" + j + "] malformed";
                                goto NextBotWeapon;
                            }
                            bwRecord.Instances.Add(
                                new BotWeaponInstanceRecord
                                {
                                    Pos = ipos,
                                    Segnum = isegnum,
                                    Source = GetString(inst, "source"),
                                });
                        }
                        bool unarmed;
                        if (!GetBool(rec, "unarmed", out unarmed))
                            unarmed = false; // older sidecars
                        bwRecord.Unarmed = unarmed;
                        JArray batteries = rec["batteries"] as JArray;
                        if (batteries == null ||
                            (batteries.Count == 0 && !unarmed) ||
                            (batteries.Count > 0 && unarmed))
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] batteries missing/empty or " +
                                "unarmed flag disagrees with " +
                                "battery count";
                            goto NextBotWeapon;
                        }
                        bool allMapped = true;
                        for (int j = 0; j < batteries.Count; j++)
                        {
                            JObject bat = batteries[j] as JObject;
                            if (bat == null)
                            {
                                refusalReason = "bot_weapons[" + i +
                                    "] batteries[" + j +
                                    "] is not an object";
                                goto NextBotWeapon;
                            }
                            int batIndex;
                            string weapon = GetString(bat, "weapon");
                            bool randomOrder;
                            JArray waits = bat["waits"] as JArray;
                            if (!GetInt(bat, "index", out batIndex) ||
                                batIndex < 0 || batIndex >= 21 ||
                                string.IsNullOrEmpty(weapon) ||
                                !GetBool(bat, "random_order",
                                    out randomOrder) ||
                                waits == null || waits.Count == 0 ||
                                waits.Count > 64)
                            {
                                refusalReason = "bot_weapons[" + i +
                                    "] batteries[" + j + "] malformed";
                                goto NextBotWeapon;
                            }
                            float[] waitVals = new float[waits.Count];
                            bool waitsOk = true;
                            for (int k = 0; k < waits.Count; k++)
                            {
                                JToken w = waits[k];
                                if (w.Type != JTokenType.Integer &&
                                    w.Type != JTokenType.Float)
                                {
                                    waitsOk = false;
                                    break;
                                }
                                double wv = (double)w;
                                // Zero waits are the expanded
                                // simultaneous-gunpoint steps
                                // (Dec 20 2026); negative /
                                // non-finite still refuse, and
                                // an all-zero battery refuses
                                // below.
                                if (double.IsNaN(wv) ||
                                    double.IsInfinity(wv) || wv < 0.0)
                                {
                                    waitsOk = false;
                                    break;
                                }
                                waitVals[k] = (float)wv;
                            }
                            float waitSum = 0f;
                            if (waitsOk)
                                foreach (float wv2 in waitVals)
                                    waitSum += wv2;
                            if (!waitsOk || waitSum <= 0f)
                            {
                                refusalReason = "bot_weapons[" + i +
                                    "] batteries[" + j +
                                    "] waits are not non-negative " +
                                    "finite numbers with a " +
                                    "positive sum";
                                goto NextBotWeapon;
                            }
                            string fsName, fsFile;
                            if (!GetNullableString(bat,
                                    "fire_sound_name", out fsName) ||
                                !GetNullableString(bat,
                                    "fire_sound_file", out fsFile))
                            {
                                refusalReason = "bot_weapons[" + i +
                                    "] batteries[" + j +
                                    "] fire sound is not a string " +
                                    "or null";
                                goto NextBotWeapon;
                            }
                            var batRecord = new BotWeaponBatteryRecord
                            {
                                Index = batIndex,
                                Weapon = weapon,
                                Waits = waitVals,
                                RandomOrder = randomOrder,
                                FireSoundName = fsName,
                                FireSoundFile = fsFile,
                            };
                            // Per-step fire-sound volumes
                            // (Dec 17 2026 audio volumes):
                            // fire_sounds[] aligned with
                            // waits; absent/misaligned =
                            // null (stock cue volumes stand,
                            // never a refusal for a volume).
                            JArray fireSounds =
                                bat["fire_sounds"] as JArray;
                            if (fireSounds != null &&
                                fireSounds.Count ==
                                    waitVals.Length)
                            {
                                float[] volVals =
                                    new float[fireSounds.Count];
                                for (int k = 0;
                                     k < fireSounds.Count; k++)
                                    volVals[k] =
                                        SoundImportVolume(
                                            fireSounds[k]
                                                as JObject);
                                batRecord.FireSoundVolumes =
                                    volVals;
                            }
                            // Weapon pipeline page fields
                            // (optional; older sidecars parse
                            // unchanged, defaults stand).
                            JObject wf = bat["weapon_fields"]
                                as JObject;
                            if (wf != null)
                            {
                                batRecord.WeaponFireImage =
                                    GetString(wf, "fire_image");
                                float wfAlpha, wfLightDist;
                                if (GetNonNegativeFloat(wf,
                                        "alpha", out wfAlpha)
                                    && wfAlpha <= 1f)
                                    batRecord.WeaponAlpha =
                                        wfAlpha;
                                if (GetNonNegativeFloat(wf,
                                        "light_dist",
                                        out wfLightDist))
                                    batRecord.LightRangeM =
                                        wfLightDist * 0.2f;
                                Vector3 wfLight;
                                if (GetPosArray(wf["light_rgb"],
                                        out wfLight))
                                    batRecord.LightColor =
                                        new Color(wfLight.x,
                                            wfLight.y, wfLight.z,
                                            1f);
                                ParseWeaponFieldsExtra(wf,
                                    batRecord);
                            }
                            JToken overloadToken = bat["overload"];
                            if (overloadToken != null &&
                                overloadToken.Type != JTokenType.Null)
                            {
                                JObject ov = overloadToken as JObject;
                                string proj = ov == null
                                    ? null : GetString(ov, "proj");
                                float damage, impactDamage, speed, life;
                                if (ov == null ||
                                    string.IsNullOrEmpty(proj) ||
                                    !GetNonNegativeFloat(ov, "damage",
                                        out damage) ||
                                    !GetNonNegativeFloat(ov,
                                        "impact_damage",
                                        out impactDamage) ||
                                    !GetNonNegativeFloat(ov, "speed_mps",
                                        out speed) ||
                                    !GetNonNegativeFloat(ov, "life_s",
                                        out life))
                                {
                                    refusalReason = "bot_weapons[" + i +
                                        "] batteries[" + j +
                                        "] overload recipe malformed";
                                    goto NextBotWeapon;
                                }
                                batRecord.HasOverload = true;
                                batRecord.Proj = proj;
                                batRecord.Damage = damage;
                                batRecord.ImpactDamage = impactDamage;
                                batRecord.SpeedMps = speed;
                                batRecord.LifeS = life;
                                JToken tintToken = ov["tint"];
                                if (tintToken != null &&
                                    tintToken.Type != JTokenType.Null)
                                {
                                    Vector3 tint;
                                    if (!GetPosArray(tintToken, out tint))
                                    {
                                        refusalReason = "bot_weapons[" +
                                            i + "] batteries[" + j +
                                            "] tint is not 3 numbers";
                                        goto NextBotWeapon;
                                    }
                                    batRecord.HasTint = true;
                                    batRecord.Tint = new Color(
                                        tint.x, tint.y, tint.z, 1f);
                                }
                                string clip;
                                if (!GetNullableString(ov, "clip",
                                        out clip))
                                {
                                    refusalReason = "bot_weapons[" + i +
                                        "] batteries[" + j +
                                        "] clip is not a string or null";
                                    goto NextBotWeapon;
                                }
                                batRecord.Clip = clip;
                                JToken clipsToken = ov["clips"];
                                if (clipsToken != null &&
                                    clipsToken.Type != JTokenType.Null)
                                {
                                    JArray clipsArr =
                                        clipsToken as JArray;
                                    bool clipsOk = clipsArr != null &&
                                        clipsArr.Count == waitVals.Length;
                                    string[] clipVals = clipsOk
                                        ? new string[clipsArr.Count]
                                        : null;
                                    if (clipsOk)
                                    {
                                        for (int k = 0;
                                             k < clipsArr.Count; k++)
                                        {
                                            JToken ct = clipsArr[k];
                                            if (ct.Type ==
                                                JTokenType.Null)
                                                clipVals[k] = null;
                                            else if (ct.Type ==
                                                JTokenType.String)
                                                clipVals[k] = (string)ct;
                                            else
                                            {
                                                clipsOk = false;
                                                break;
                                            }
                                        }
                                    }
                                    if (!clipsOk)
                                    {
                                        refusalReason = "bot_weapons[" +
                                            i + "] batteries[" + j +
                                            "] clips is not a string/" +
                                            "null array aligned with " +
                                            "waits";
                                        goto NextBotWeapon;
                                    }
                                    batRecord.Clips = clipVals;
                                }
                                JToken visualToken = ov["visual"];
                                if (visualToken != null &&
                                    visualToken.Type != JTokenType.Null)
                                {
                                    JObject vis = visualToken as JObject;
                                    string kind = vis == null
                                        ? null : GetString(vis, "kind");
                                    float diameter = 0f, alpha, spin;
                                    bool saturate, hideStock;
                                    Vector3 vcolor;
                                    // planar_ring carries
                                    // diameter_m; bolt carries
                                    // length_m (Dec 14, 2026).
                                    // Either lands in diameter
                                    // here and is split into
                                    // VisualDiameterM /
                                    // VisualLengthM below.
                                    string sizeField =
                                        kind == "bolt"
                                            ? "length_m"
                                            : "diameter_m";
                                    bool sizedKind =
                                        kind == "bolt" ||
                                        kind == "planar_ring" ||
                                        kind == "bitmap";
                                    if (vis == null ||
                                        (kind != "planar_ring" &&
                                         kind != "bolt" &&
                                         kind != "model" &&
                                         kind != "bitmap" &&
                                         kind != "plasma") ||
                                        (sizedKind &&
                                         (!GetNonNegativeFloat(vis,
                                            sizeField, out diameter) ||
                                          diameter <= 0f ||
                                          diameter > 5f)) ||
                                        !GetNonNegativeFloat(vis,
                                            "alpha", out alpha) ||
                                        alpha > 1f ||
                                        !GetPosArray(vis["color"],
                                            out vcolor) ||
                                        !GetBool(vis, "saturate",
                                            out saturate) ||
                                        !GetBool(vis, "hide_stock_mesh",
                                            out hideStock) ||
                                        !GetNonNegativeFloat(vis,
                                            "spin_deg_s", out spin))
                                    {
                                        refusalReason = "bot_weapons[" +
                                            i + "] batteries[" + j +
                                            "] visual recipe malformed";
                                        goto NextBotWeapon;
                                    }
                                    batRecord.HasVisual = true;
                                    batRecord.VisualKind = kind;
                                    if (kind == "bolt")
                                        batRecord.VisualLengthM =
                                            diameter;
                                    else
                                        batRecord.VisualDiameterM =
                                            diameter;
                                    batRecord.VisualAlpha = alpha;
                                    batRecord.VisualColor = new Color(
                                        vcolor.x, vcolor.y, vcolor.z, 1f);
                                    batRecord.VisualSaturate = saturate;
                                    batRecord.VisualSpinDegS = spin;
                                    batRecord.VisualHideStockMesh =
                                        hideStock;
                                    batRecord.VisualMeshKey =
                                        GetString(vis, "mesh_key");
                                    float visLightRange;
                                    if (GetNonNegativeFloat(vis,
                                            "light_range_m",
                                            out visLightRange)
                                        && visLightRange > 0f)
                                        batRecord.LightRangeM =
                                            visLightRange;
                                }
                                JToken homingToken = ov["homing"];
                                if (homingToken != null &&
                                    homingToken.Type != JTokenType.Null)
                                {
                                    float homing;
                                    if (!GetNonNegativeFloat(ov,
                                            "homing", out homing))
                                    {
                                        refusalReason = "bot_weapons[" +
                                            i + "] batteries[" + j +
                                            "] homing malformed";
                                        goto NextBotWeapon;
                                    }
                                    batRecord.HasHoming = true;
                                    batRecord.Homing = homing;
                                }
                            }
                            else
                            {
                                allMapped = false;
                            }
                            // Per-step recipes (Dec 20 2026
                            // tank/turret): steps[] aligned
                            // with waits (producer emits
                            // effective-step space when
                            // representable, raw-mask space
                            // otherwise -- both aligned).
                            // Present but malformed skips
                            // this record alone (FAIL-OPEN
                            // above); every step must carry
                            // a recipe or the battery is not
                            // allMapped (undriven whole,
                            // never half).
                            JArray gpArr = bat["gunpoints"]
                                as JArray;
                            if (gpArr != null
                                && gpArr.Count
                                    == waitVals.Length)
                            {
                                batRecord.Gunpoints =
                                    new int[gpArr.Count];
                                for (int gi = 0;
                                     gi < gpArr.Count; gi++)
                                    batRecord.Gunpoints[gi] =
                                        (int)gpArr[gi];
                            }
                            JToken stepsToken = bat["steps"];
                            if (stepsToken != null &&
                                stepsToken.Type != JTokenType.Null)
                            {
                                JArray stepsArr =
                                    stepsToken as JArray;
                                if (stepsArr == null ||
                                    stepsArr.Count !=
                                        waitVals.Length)
                                {
                                    refusalReason =
                                        "bot_weapons[" + i +
                                        "] batteries[" + j +
                                        "] steps is not an array " +
                                        "aligned with waits";
                                    goto NextBotWeapon;
                                }
                                batRecord.Steps =
                                    new List<BotWeaponBatteryRecord>();
                                for (int k = 0;
                                     k < stepsArr.Count; k++)
                                {
                                    JObject stepObj =
                                        stepsArr[k] as JObject;
                                    string stepRefusal = null;
                                    var stepRecord =
                                        new BotWeaponBatteryRecord
                                    {
                                        Index = batIndex,
                                        Weapon = stepObj == null
                                            ? null
                                            : GetString(stepObj,
                                                "weapon"),
                                        Waits = waitVals,
                                        RandomOrder = randomOrder,
                                    };
                                    if (stepObj == null ||
                                        string.IsNullOrEmpty(
                                            stepRecord.Weapon) ||
                                        !TryParseBatteryRecipe(
                                            stepObj, stepRecord,
                                            waitVals.Length,
                                            out stepRefusal))
                                    {
                                        refusalReason =
                                            "bot_weapons[" + i +
                                            "] batteries[" + j +
                                            "] steps[" + k + "] " +
                                            (stepRefusal ??
                                                "malformed");
                                        goto NextBotWeapon;
                                    }
                                    if (!stepRecord.HasOverload)
                                        allMapped = false;
                                    batRecord.Steps.Add(
                                        stepRecord);
                                }
                            }
                            bwRecord.Batteries.Add(batRecord);
                        }
                        // D3 melee + script burst (Dec 20
                        // 2026): absent on older sidecars
                        // (Melee null, stock impulse stands).
                        // Present but malformed refuses whole.
                        string meleeRefusal;
                        if (!TryParseBotMelee(rec, unarmed, i,
                                out bwRecord.Melee,
                                out meleeRefusal))
                        {
                            refusalReason = meleeRefusal;
                            goto NextBotWeapon;
                        }
                        // Dec 26 fixall integration: slice B
                        // partial-drive (any battery mapped)
                        // is superseded -- slice A maps the
                        // superthief Laser L5 battery, so it
                        // is fully representable, and the only
                        // remaining partial record is Hood
                        // (Laser 4 mapped, Cyclone Pack spawn
                        // unrepresentable), a named earmark
                        // that stays inactive whole, never
                        // half-driven (oracle inactive=14).
                        // consumer_active = every battery
                        // mapped (unarmed: allMapped stands).
                        if (claimedActive != allMapped)
                        {
                            refusalReason = "bot_weapons[" + i +
                                "] consumer_active " + claimedActive +
                                " disagrees with its recipes (all=" +
                                allMapped + ")";
                            goto NextBotWeapon;
                        }
                        bwRecord.ConsumerActive = allMapped;
                        ParseGunpointGeometry(rec, bwRecord);
                        data.BotWeapons.Add(bwRecord);
                    NextBotWeapon:
                        if (refusalReason != null)
                        {
                            Log("[D3Sidecar] FAIL-OPEN " +
                                refusalReason +
                                "; bot_weapons record " +
                                "skipped (stock stands " +
                                "for that bot), rest of " +
                                "sidecar loads");
                            refusalReason = null;
                        }
                    }
                }

                // robots[] deep validation (Dec 13, 2026 Wave
                // 1C HP consumer): additive section, absent in
                // older sidecars (empty list, stock HP stands).
                // Present but malformed refuses whole. hp is a
                // positive int or null (census); hp_source must
                // agree: null hp only with source "none", a
                // positive hp never with "none".
                JToken robotsToken = root["robots"];
                if (robotsToken != null)
                {
                    JArray robots = robotsToken as JArray;
                    if (robots == null)
                    {
                        refusalReason = "robots is not an array";
                        return null;
                    }
                    var robotGnames = new HashSet<string>();
                    for (int i = 0; i < robots.Count; i++)
                    {
                        JObject rec = robots[i] as JObject;
                        if (rec == null ||
                            GetString(rec, "role") != "robot")
                        {
                            refusalReason = "robots[" + i +
                                "] is not a robot record";
                            return null;
                        }
                        string gname = GetString(rec, "gname");
                        if (string.IsNullOrEmpty(gname) ||
                            !robotGnames.Add(gname))
                        {
                            refusalReason = "robots[" + i +
                                "] gname missing or duplicate";
                            return null;
                        }
                        string rEnemyType;
                        string rSkinPrefab;
                        bool rMatcenProd;
                        int hitPoints;
                        int hp;
                        string hpSource = GetString(rec, "hp_source");
                        if (!GetNullableString(rec, "enemy_type",
                                out rEnemyType) ||
                            !GetNullableString(rec, "skin_prefab",
                                out rSkinPrefab) ||
                            !GetBool(rec, "matcen_prod",
                                out rMatcenProd) ||
                            !GetNullableInt(rec, "hit_points",
                                out hitPoints) ||
                            !GetNullableInt(rec, "hp", out hp) ||
                            (hpSource != "table_gam" &&
                             hpSource != "settled_override" &&
                             hpSource != "none") ||
                            (hp == -1 && hpSource != "none") ||
                            (hp != -1 && (hp <= 0 ||
                                          hpSource == "none")))
                        {
                            refusalReason = "robots[" + i +
                                "] hp fields malformed or " +
                                "inconsistent";
                            return null;
                        }
                        var robotRecord = new RobotRecord
                        {
                            Gname = gname,
                            EnemyType = rEnemyType,
                            SkinPrefab = rSkinPrefab,
                            MatcenProd = rMatcenProd,
                            HitPoints = hitPoints,
                            Hp = hp,
                            HpSource = hpSource,
                        };
                        JArray instances = rec["instances"] as JArray;
                        if (instances == null)
                        {
                            refusalReason = "robots[" + i +
                                "] instances is not an array";
                            return null;
                        }
                        for (int j = 0; j < instances.Count; j++)
                        {
                            JObject inst = instances[j] as JObject;
                            Vector3 ipos;
                            int isegnum;
                            if (inst == null ||
                                !GetPos(inst, out ipos) ||
                                !GetSegnum(inst, segmentCount,
                                    out isegnum))
                            {
                                refusalReason = "robots[" + i +
                                    "] instances[" + j +
                                    "] malformed";
                                return null;
                            }
                            robotRecord.Instances.Add(
                                new BotWeaponInstanceRecord
                                {
                                    Pos = ipos,
                                    Segnum = isegnum,
                                    Source = GetString(inst,
                                        "source"),
                                });
                        }
                        RobotSoundsRecord robotSounds;
                        if (!TryParseRobotSounds(rec["sounds"],
                                "robots[" + i + "]",
                                out robotSounds,
                                out refusalReason))
                            return null;
                        robotRecord.Sounds = robotSounds;
                        RobotAiRecord robotAi;
                        if (!TryParseRobotAi(rec["ai"],
                                "robots[" + i + "]",
                                out robotAi, out refusalReason))
                            return null;
                        robotRecord.Ai = robotAi;
                        data.Robots.Add(robotRecord);
                    }
                }

                // scripted_lighting[] deep validation (Dec 13,
                // 2026 ScriptedFaceSwaps consumer): additive
                // section; absent = empty list (older sidecars).
                // Census kinds validate kind/consumer_active only
                // and must claim inactive (a census kind claiming
                // active is a lie -- no consumer drives it).
                // Active face_texture_swap records deep-validate:
                // console trigger with position, face geometry,
                // stages sorted by at_s with named textures.
                ParseObjects(root, data);
                JToken scriptedToken = root["scripted_lighting"];
                if (scriptedToken != null)
                {
                    JArray scripted = scriptedToken as JArray;
                    if (scripted == null)
                    {
                        refusalReason = "scripted_lighting is not an array";
                        return null;
                    }
                    for (int i = 0; i < scripted.Count; i++)
                    {
                        JObject rec = scripted[i] as JObject;
                        string kind = rec != null
                            ? GetString(rec, "kind") : null;
                        bool active;
                        if (rec == null || string.IsNullOrEmpty(kind) ||
                            !GetBool(rec, "consumer_active", out active))
                        {
                            refusalReason = "scripted_lighting[" + i +
                                "] missing kind/consumer_active";
                            return null;
                        }
                        var slRecord = new ScriptedLightingRecord
                        {
                            Kind = kind,
                            ConsumerActive = active,
                            RoomNum = -1,
                            Face = -1,
                        };
                        if (kind == "room_fog")
                        {
                            string fogRefusal;
                            if (!ParseRoomFog(rec, slRecord,
                                    out fogRefusal))
                            {
                                refusalReason = "scripted_lighting[" +
                                    i + "] " + fogRefusal;
                                return null;
                            }
                            data.ScriptedLighting.Add(slRecord);
                            continue;
                        }
                        if (kind == "placed_object_light")
                        {
                            // Class 10 (Dec 22 2026): deep-parse
                            // the D3 generic light payload for the
                            // ClutterLights consumer. Deployed
                            // sidecars carry consumer_active=false
                            // (census era) and the consumer derives
                            // eligibility from the fields; new
                            // sidecars claim active only when the
                            // fields prove eligibility, and an
                            // active lie (dist<=0, rotating-owned,
                            // zero clutter) refuses whole.
                            string polRefusal;
                            if (!ParsePlacedObjectLight(rec,
                                    slRecord, out polRefusal))
                            {
                                refusalReason = "scripted_lighting[" +
                                    i + "] " + polRefusal;
                                return null;
                            }
                            data.ScriptedLighting.Add(slRecord);
                            continue;
                        }
                        if (kind != "face_texture_swap")
                        {
                            if (active)
                            {
                                refusalReason = "scripted_lighting[" + i +
                                    "] kind " + kind +
                                    " claims consumer_active but has no consumer";
                                return null;
                            }
                            data.ScriptedLighting.Add(slRecord);
                            continue;
                        }
                        JObject trig = rec["trigger"] as JObject;
                        if (trig != null)
                        {
                            slRecord.TriggerKind =
                                GetString(trig, "kind");
                            slRecord.TriggerEvent =
                                GetString(trig, "event");
                            string trigName;
                            if (!GetNullableString(trig, "name",
                                    out trigName))
                            {
                                refusalReason = "scripted_lighting[" + i +
                                    "] trigger.name is not a string";
                                return null;
                            }
                            slRecord.TriggerName = trigName;
                            int trigScript;
                            if (GetNullableInt(trig, "script",
                                    out trigScript))
                                slRecord.TriggerScript =
                                    trigScript;
                            Vector3 trigPos;
                            if (GetPosArray(trig["pos"], out trigPos))
                            {
                                slRecord.TriggerPos = trigPos;
                                slRecord.HasTriggerPos = true;
                            }
                        }
                        JObject room = rec["room"] as JObject;
                        if (room != null)
                        {
                            int roomNum;
                            if (GetNullableInt(room, "num", out roomNum))
                                slRecord.RoomNum = roomNum;
                        }
                        int face;
                        if (GetNullableInt(rec, "face", out face))
                            slRecord.Face = face;
                        Vector3 centre, normal;
                        if (GetPosArray(rec["face_centre"], out centre))
                            slRecord.FaceCentre = centre;
                        if (GetPosArray(rec["face_normal"], out normal))
                            slRecord.FaceNormal = normal;
                        slRecord.InitialTexture =
                            GetString(rec, "initial_texture");
                        JArray verts = rec["face_verts"] as JArray;
                        if (verts != null)
                        {
                            slRecord.FaceVerts =
                                new Vector3[verts.Count];
                            for (int v = 0; v < verts.Count; v++)
                            {
                                Vector3 vert;
                                if (!GetPosArray(verts[v], out vert))
                                {
                                    refusalReason = "scripted_lighting[" +
                                        i + "] face_verts[" + v +
                                        "] is not a position";
                                    return null;
                                }
                                slRecord.FaceVerts[v] = vert;
                            }
                        }
                        JArray uvs = rec["face_uvs"] as JArray;
                        if (uvs != null)
                        {
                            slRecord.FaceUvs = new Vector2[uvs.Count];
                            for (int v = 0; v < uvs.Count; v++)
                            {
                                JArray uv = uvs[v] as JArray;
                                if (uv == null || uv.Count != 2)
                                {
                                    refusalReason = "scripted_lighting[" +
                                        i + "] face_uvs[" + v +
                                        "] is not a uv pair";
                                    return null;
                                }
                                slRecord.FaceUvs[v] = new Vector2(
                                    (float)(double)uv[0],
                                    (float)(double)uv[1]);
                            }
                        }
                        JArray stages = rec["stages"] as JArray;
                        if (stages == null)
                        {
                            refusalReason = "scripted_lighting[" + i +
                                "] face_texture_swap has no stages array";
                            return null;
                        }
                        float prevAt = -1f;
                        for (int sIdx = 0; sIdx < stages.Count; sIdx++)
                        {
                            JObject st = stages[sIdx] as JObject;
                            if (st == null)
                            {
                                refusalReason = "scripted_lighting[" + i +
                                    "] stages[" + sIdx + "] is not an object";
                                return null;
                            }
                            var stage = new FaceSwapStage
                            {
                                AtS = -1f,
                                Texture = GetString(st, "texture"),
                                Speed = 1f,
                            };
                            float atS;
                            if (GetNonNegativeFloat(st, "at_s", out atS))
                                stage.AtS = atS;
                            float slide;
                            if (GetFloat(st, "slide_u", out slide))
                                stage.SlideU = slide;
                            if (GetFloat(st, "slide_v", out slide))
                                stage.SlideV = slide;
                            float speed;
                            if (GetFloat(st, "speed", out speed))
                                stage.Speed = speed;
                            float alpha;
                            if (GetFloat(st, "alpha", out alpha) &&
                                alpha >= 0f && alpha <= 1f)
                                stage.Alpha = alpha;
                            bool guardSupported;
                            if (GetBool(st, "guard_supported",
                                    out guardSupported))
                                stage.GuardSupported = guardSupported;
                            JArray guardConds =
                                st["guard_conditions"] as JArray;
                            if (guardConds != null)
                            {
                                for (int g = 0; g < guardConds.Count; g++)
                                {
                                    JObject cond =
                                        guardConds[g] as JObject;
                                    int condIndex;
                                    float condValue;
                                    string condKind = cond != null
                                        ? GetString(cond, "kind") : null;
                                    string condOp = cond != null
                                        ? GetString(cond, "op") : null;
                                    if (cond == null ||
                                        condKind == null ||
                                        condOp == null ||
                                        !GetInt(cond, "index",
                                            out condIndex) ||
                                        !GetFloat(cond, "value",
                                            out condValue))
                                    {
                                        refusalReason =
                                            "scripted_lighting[" + i +
                                            "] stages[" + sIdx +
                                            "] guard_conditions[" + g +
                                            "] malformed";
                                        return null;
                                    }
                                    var gcRec =
                                        new GuardConditionRecord
                                        {
                                            Kind = condKind,
                                            Index = condIndex,
                                            Op = condOp,
                                            Value = condValue,
                                            Bounds = GetGuardBounds(cond),
                                        };
                                    int gcAny, gcDnf, gcIdx2;
                                    if (GetNullableInt(cond,
                                            "any_group", out gcAny)
                                        && gcAny > 0)
                                        gcRec.AnyGroup = gcAny;
                                    if (GetNullableInt(cond,
                                            "dnf_term", out gcDnf)
                                        && gcDnf > 0)
                                        gcRec.DnfTerm = gcDnf;
                                    if (GetNullableInt(cond,
                                            "index2", out gcIdx2))
                                        gcRec.Index2 = gcIdx2;
                                    string gcName;
                                    if (GetNullableString(cond,
                                            "name", out gcName))
                                        gcRec.Name = gcName;
                                    float gcInit;
                                    if (GetFloat(cond,
                                            "initial_shields",
                                            out gcInit))
                                        gcRec.InitialShields = gcInit;
                                    Vector3 gcPos;
                                    if (GetPosArray(cond["pos"],
                                            out gcPos))
                                    {
                                        gcRec.Pos = gcPos;
                                        gcRec.HasPos = true;
                                    }
                                    stage.GuardConditions.Add(gcRec);
                                }
                            }
                            if (active)
                            {
                                if (stage.AtS < 0f ||
                                    string.IsNullOrEmpty(stage.Texture) ||
                                    stage.AtS < prevAt)
                                {
                                    refusalReason = "scripted_lighting[" +
                                        i + "] active stages must be " +
                                        "sorted by at_s >= 0 with named " +
                                        "textures (stages[" + sIdx + "])";
                                    return null;
                                }
                                prevAt = stage.AtS;
                            }
                            slRecord.Stages.Add(stage);
                        }
                        // Dec 18 2026 routes: trigger-volume
                        // schedules (actor chain fires by name)
                        // and interval checkpoint resets (room+
                        // face chained off an EVT_USE record)
                        // are consumer routes too.
                        bool triggerRouteOk =
                            (slRecord.TriggerKind == "object" &&
                             !string.IsNullOrEmpty(
                                 slRecord.TriggerName) &&
                             slRecord.HasTriggerPos) ||
                            slRecord.TriggerKind == "level_start" ||
                            (slRecord.TriggerKind == "trigger" &&
                             !string.IsNullOrEmpty(
                                 slRecord.TriggerName) &&
                             slRecord.HasTriggerPos) ||
                            (slRecord.TriggerKind == "interval" &&
                             slRecord.RoomNum >= 0 &&
                             slRecord.Face >= 0);
                        if (active &&
                            (!triggerRouteOk ||
                             slRecord.FaceVerts == null ||
                             slRecord.FaceVerts.Length < 3 ||
                             slRecord.FaceUvs == null ||
                             slRecord.FaceUvs.Length !=
                                 slRecord.FaceVerts.Length ||
                             slRecord.FaceNormal.sqrMagnitude <= 0f ||
                             slRecord.Stages.Count == 0))
                        {
                            refusalReason = "scripted_lighting[" + i +
                                "] consumer_active face swap lacks " +
                                "console trigger/face geometry/stages";
                            return null;
                        }
                        data.ScriptedLighting.Add(slRecord);
                    }
                }

                // soundsources[] deep validation (Dec 13, 2026
                // Wave 1B): additive section; absent = empty list
                // (older sidecars). Every record validates, and
                // consumer_active must agree with its own fields
                // (embedded sound + staged clip + sound page +
                // volume > 0), so an active lie refuses whole.
                JToken soundsourcesToken = root["soundsources"];
                if (soundsourcesToken != null)
                {
                    JArray soundsources =
                        soundsourcesToken as JArray;
                    if (soundsources == null)
                    {
                        refusalReason =
                            "soundsources is not an array";
                        return null;
                    }
                    var seenIndices = new HashSet<int>();
                    for (int i = 0; i < soundsources.Count; i++)
                    {
                        JObject rec = soundsources[i] as JObject;
                        int index, room;
                        Vector3 pos;
                        float volume;
                        bool clipStaged, active;
                        string name, soundName, clip;
                        if (rec == null ||
                            GetString(rec, "role") != "soundsource" ||
                            !GetInt(rec, "index", out index) ||
                            index < 0 ||
                            !seenIndices.Add(index) ||
                            !GetInt(rec, "room", out room) ||
                            !GetPos(rec, out pos) ||
                            !GetNonNegativeFloat(rec, "volume",
                                out volume) ||
                            !GetBool(rec, "clip_staged",
                                out clipStaged) ||
                            !GetBool(rec, "consumer_active",
                                out active) ||
                            !GetNullableString(rec, "name",
                                out name) ||
                            !GetNullableString(rec, "sound_name",
                                out soundName) ||
                            !GetNullableString(rec, "clip",
                                out clip))
                        {
                            refusalReason = "soundsources[" + i +
                                "] malformed record";
                            return null;
                        }
                        var ssRecord = new SoundsourceRecord
                        {
                            Index = index,
                            Name = name,
                            Room = room,
                            Pos = pos,
                            SoundName = soundName,
                            Volume = volume,
                            Clip = clip,
                            ClipStaged = clipStaged,
                            ConsumerActive = active,
                        };
                        JToken pageToken = rec["sound_page"];
                        if (pageToken != null &&
                            pageToken.Type != JTokenType.Null)
                        {
                            JObject page = pageToken as JObject;
                            bool looped;
                            float minDistM, maxDistM, importVolume;
                            if (page == null ||
                                string.IsNullOrEmpty(
                                    GetString(page, "name")) ||
                                string.IsNullOrEmpty(
                                    GetString(page, "file")) ||
                                !GetBool(page, "looped",
                                    out looped) ||
                                !GetNonNegativeFloat(page,
                                    "min_dist_m", out minDistM) ||
                                !GetNonNegativeFloat(page,
                                    "max_dist_m", out maxDistM) ||
                                maxDistM < minDistM ||
                                !GetNonNegativeFloat(page,
                                    "import_volume",
                                    out importVolume))
                            {
                                refusalReason = "soundsources[" +
                                    i + "] malformed sound_page";
                                return null;
                            }
                            ssRecord.HasSoundPage = true;
                            ssRecord.SoundFile =
                                GetString(page, "file");
                            ssRecord.Looped = looped;
                            ssRecord.MinDistM = minDistM;
                            ssRecord.MaxDistM = maxDistM;
                            ssRecord.ImportVolume = importVolume;
                        }
                        string scriptSoundName, scriptClip;
                        GetNullableString(rec,
                            "script_sound_name",
                            out scriptSoundName);
                        GetNullableString(rec, "script_clip",
                            out scriptClip);
                        bool scriptStaged;
                        GetBool(rec, "script_clip_staged",
                            out scriptStaged);
                        float scriptVolume;
                        GetNonNegativeFloat(rec,
                            "script_volume", out scriptVolume);
                        ssRecord.ScriptSoundName =
                            scriptSoundName;
                        ssRecord.ScriptClip = scriptClip;
                        ssRecord.ScriptClipStaged =
                            scriptStaged;
                        ssRecord.ScriptVolume = scriptVolume;
                        bool derivable =
                            (!string.IsNullOrEmpty(soundName) &&
                             !string.IsNullOrEmpty(clip) &&
                             clipStaged &&
                             ssRecord.HasSoundPage &&
                             volume > 0f) ||
                            (!string.IsNullOrEmpty(
                                 scriptSoundName) &&
                             !string.IsNullOrEmpty(scriptClip) &&
                             scriptStaged && scriptVolume > 0f);
                        if (active != derivable)
                        {
                            refusalReason = "soundsources[" + i +
                                "] consumer_active " + active +
                                " disagrees with its fields (" +
                                derivable + ")";
                            return null;
                        }
                        data.Soundsources.Add(ssRecord);
                    }
                }

                // goals[] + fog_carriers[] deep validation
                // (Wave 2A): additive sections; absent = empty
                // lists (older sidecars). An active record must
                // carry a real consumer route or the sidecar
                // refuses whole -- an active lie would silently
                // never complete / never tint.
                string wave2aRefusal;
                if (!ParseGoals(root, data, out wave2aRefusal) ||
                    !ParseFogCarriers(root, data,
                        out wave2aRefusal) ||
                    !ParseGeometryRooms(root, data,
                        out wave2aRefusal) ||
                    !ParseMusic(root, data) ||
                    !ParseScriptState(root, data,
                        out wave2aRefusal) ||
                    !ParseSpewers(root, data, out wave2aRefusal) ||
                    !ParseRoomAmbient(root, data,
                        out wave2aRefusal) ||
                    !ParseTerrainSounds(root, data,
                        out wave2aRefusal) ||
                    !ParseRoomReverb(root, data,
                        out wave2aRefusal) ||
                    !ParsePlayerWeapons(root, data,
                        out wave2aRefusal) ||
                    !ParsePlayerSecondaries(root, data,
                        out wave2aRefusal) ||
                    !ParseKeyframes(root, data,
                        out wave2aRefusal) ||
                    !ParseGunboy(root, data,
                        out wave2aRefusal) ||
                    !ParsePlayerShipGunpoints(root, data,
                        out wave2aRefusal))
                {
                    refusalReason = wave2aRefusal;
                    return null;
                }
                // Universal GuideBot sections (Dec 21 2026): strictly
                // per-record FAIL-OPEN so one malformed leg/crossing/nav
                // record logs and degrades only that record, never the
                // whole sidecar.
                ParseDoorActorProps(root, data);
                ParseGuidebotLegs(root, data);
                ParseGuidebotCrossings(root, data);
                ParseGuidebotLegsAb(root, data);
                ParseNav(root, data);
                return data;
            }
            catch (Exception ex)
            {
                refusalReason = "validation exception: " + ex.Message;
                return null;
            }
        }



        // Sound-page import_volume reader (Dec 17 2026 audio
        // volumes): absent/null page or field = 1 (older
        // sidecar, pre-fix gain); a present malformed value
        // also degrades to 1 -- a volume must never refuse
        // the whole sidecar (Dec 17 sidecar-refusal lesson).
        private static float SoundImportVolume(JObject page)
        {
            float vol;
            if (page != null &&
                GetNonNegativeFloat(page, "import_volume",
                    out vol))
                return vol;
            return 1f;
        }

        // player_weapons[] deep validation (Wave 3 identity
        // core): additive section; absent = empty (older
        // sidecar, identity core off, stock weapons stand).
        // Present must be the full 10-primary table with unique
        // indices 0-9 and known carriers -- a partial table
        // would half-own the player's primaries, so it refuses
        // whole like every other malformed section.
        private static bool ParsePlayerWeapons(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["player_weapons"];
            if (token == null)
                return true;
            JArray array = token as JArray;
            if (array == null || array.Count != 10)
            {
                refusal = "player_weapons is not a 10-record array";
                return false;
            }
            var carriers = new HashSet<string> {
                "IMPULSE", "CYCLONE", "REFLEX", "CRUSHER",
                "DRILLER", "FLAK", "THUNDERBOLT", "LANCER" };
            var seen = new HashSet<int>();
            for (int i = 0; i < array.Count; i++)
            {
                JObject rec = array[i] as JObject;
                JObject battery = rec == null ? null
                    : rec["battery"] as JObject;
                JObject page = rec == null ? null
                    : rec["weapon_page"] as JObject;
                JObject visual = rec == null ? null
                    : rec["visual"] as JObject;
                JObject sounds = rec == null ? null
                    : rec["sounds"] as JObject;
                JObject pickup = rec == null ? null
                    : rec["pickup"] as JObject;
                if (rec == null || battery == null || page == null ||
                    visual == null || sounds == null ||
                    pickup == null)
                {
                    refusal = "player_weapons[" + i +
                        "] missing battery/weapon_page/visual/" +
                        "sounds/pickup object";
                    return false;
                }
                int index, fireFlags, maxAmmo, batteryFlags,
                    quadMask, pickupAmmo;
                bool shared, fireBuilt;
                float energy, ammo, pDmg, gDmg, iDmg, factor,
                    speed, appliedSpeed, life, appliedLife;
                string carrier = GetString(rec, "carrier");
                string name = GetString(rec, "name");
                if (GetString(rec, "role") != "player_weapon" ||
                    !GetInt(rec, "index", out index) ||
                    index < 0 || index > 9 || !seen.Add(index) ||
                    string.IsNullOrEmpty(name) ||
                    carrier == null || !carriers.Contains(carrier) ||
                    !GetBool(rec, "shared_carrier", out shared) ||
                    !GetBool(rec, "fire_built", out fireBuilt) ||
                    !GetInt(rec, "fire_flags", out fireFlags) ||
                    !GetInt(rec, "max_ammo", out maxAmmo) ||
                    maxAmmo < 0 ||
                    !GetNonNegativeFloat(battery, "energy_usage",
                        out energy) ||
                    !GetNonNegativeFloat(battery, "ammo_usage",
                        out ammo) ||
                    !GetInt(battery, "flags", out batteryFlags) ||
                    !GetInt(battery, "gp_quad_fire_mask",
                        out quadMask) ||
                    !GetNonNegativeFloat(page, "player_damage",
                        out pDmg) ||
                    !GetNonNegativeFloat(page, "generic_damage",
                        out gDmg) ||
                    !GetNonNegativeFloat(page,
                        "impact_generic_damage", out iDmg) ||
                    !GetNonNegativeFloat(page, "damage_factor",
                        out factor) ||
                    !GetNonNegativeFloat(page, "speed_mps",
                        out speed) ||
                    !GetNonNegativeFloat(page, "applied_speed_mps",
                        out appliedSpeed) ||
                    !GetNonNegativeFloat(page, "life_s", out life) ||
                    !GetNonNegativeFloat(page, "applied_life_s",
                        out appliedLife) ||
                    !GetNullableInt(pickup, "ammo_count",
                        out pickupAmmo) || pickupAmmo < -1)
                {
                    refusal = "player_weapons[" + i +
                        "] scalar fields malformed";
                    return false;
                }
                JArray masksArr = battery["masks"] as JArray;
                JArray waitsArr = battery["waits"] as JArray;
                if (masksArr == null || waitsArr == null ||
                    masksArr.Count == 0 ||
                    masksArr.Count != waitsArr.Count ||
                    masksArr.Count > 8)
                {
                    refusal = "player_weapons[" + i +
                        "] masks/waits misaligned";
                    return false;
                }
                int[] masks = new int[masksArr.Count];
                float[] waits = new float[waitsArr.Count];
                for (int k = 0; k < masksArr.Count; k++)
                {
                    JToken mt = masksArr[k];
                    JToken wt = waitsArr[k];
                    if (mt.Type != JTokenType.Integer ||
                        wt.Type != JTokenType.Integer &&
                        wt.Type != JTokenType.Float)
                    {
                        refusal = "player_weapons[" + i +
                            "] mask/wait " + k + " not numeric";
                        return false;
                    }
                    double mv = (double)mt;
                    double wv = (double)wt;
                    if (mv < 0 || mv > 255 ||
                        wv < 0 || double.IsNaN(wv) ||
                        double.IsInfinity(wv))
                    {
                        refusal = "player_weapons[" + i +
                            "] mask/wait " + k + " malformed";
                        return false;
                    }
                    masks[k] = (int)mv;
                    waits[k] = (float)wv;
                }
                string firingName = null, releaseName = null;
                JObject firing = sounds["firing"] as JObject;
                JObject release = sounds["release"] as JObject;
                if (firing != null)
                    firingName = GetString(firing, "name");
                if (release != null)
                    releaseName = GetString(release, "name");
                float firingVol = SoundImportVolume(firing);
                float releaseVol = SoundImportVolume(release);
                float[] perGpVols = null;
                JArray perGp = sounds["per_gunpoint"] as JArray;
                if (perGp != null)
                {
                    perGpVols = new float[perGp.Count];
                    for (int k = 0; k < perGp.Count; k++)
                        perGpVols[k] = SoundImportVolume(
                            perGp[k] as JObject);
                }
                string pickupModel;
                if (!GetNullableString(pickup, "model",
                        out pickupModel))
                {
                    refusal = "player_weapons[" + i +
                        "] pickup.model not string-or-null";
                    return false;
                }
                // burn: absent/null = no burn; present object
                // must carry all five non-negative fields.
                float burnPerHit = 0f, burnCap = 0f,
                    burnTick = 0f, burnDpsG = 0f, burnDpsP = 0f;
                JToken burnToken = rec["burn"];
                if (burnToken != null &&
                    burnToken.Type != JTokenType.Null)
                {
                    JObject burn = burnToken as JObject;
                    if (burn == null ||
                        !GetNonNegativeFloat(burn,
                            "seconds_per_hit", out burnPerHit) ||
                        !GetNonNegativeFloat(burn, "cap_s",
                            out burnCap) ||
                        !GetNonNegativeFloat(burn, "tick_s",
                            out burnTick) ||
                        !GetNonNegativeFloat(burn, "dps_generic",
                            out burnDpsG) ||
                        !GetNonNegativeFloat(burn, "dps_player",
                            out burnDpsP) ||
                        burnTick <= 0f)
                    {
                        refusal = "player_weapons[" + i +
                            "] burn block malformed";
                        return false;
                    }
                }
                // fire block: absent = older sidecar
                // (identity-only); present must be well-formed
                // with a known kind, sub-blocks matching kind.
                string fireKind = null;
                bool onOff = false, persistent = false;
                float quadAmmoScalar = 1f, quadWaitScalar = 1f;
                float chargeRamp = 0f, chargeMult = 0f,
                    chargeCap = -1f;
                float zoomFov = 0f, zoomDelay = 0f, zoomFull = 0f,
                    zoomStay = 0f;
                float elecRange = 0f, elecCone = 0f, elecDpsG = 0f,
                    elecDpsP = 0f, elecEnergy = 0f, elecLeech = 0f,
                    elecLeechCap = 0f, elecArc = 0f;
                bool hasHoming = false, homingSilent = false;
                float homFov = 0f, homDist = 0f, homThrust = 0f,
                    homTerminal = 0f, homStrength = 0f;
                float deformTime = 0f, deformRange = 0f;
                JToken fireToken = rec["fire"];
                if (fireToken != null &&
                    fireToken.Type != JTokenType.Null)
                {
                    JObject fire = fireToken as JObject;
                    fireKind = fire == null ? null
                        : GetString(fire, "kind");
                    var kinds = new HashSet<string> {
                        "volley", "charge_release",
                        "zoom_release", "electrical" };
                    if (fire == null || fireKind == null ||
                        !kinds.Contains(fireKind) ||
                        !GetBool(fire, "on_off", out onOff) ||
                        !GetBool(fire, "persistent",
                            out persistent) ||
                        !GetNonNegativeFloat(fire,
                            "quad_ammo_scalar",
                            out quadAmmoScalar) ||
                        !GetNonNegativeFloat(fire,
                            "quad_wait_scalar",
                            out quadWaitScalar) ||
                        quadAmmoScalar <= 0f ||
                        quadWaitScalar <= 0f)
                    {
                        refusal = "player_weapons[" + i +
                            "] fire block malformed";
                        return false;
                    }
                    JObject charge = fire["charge"] as JObject;
                    if (fireKind == "charge_release" &&
                        (charge == null ||
                         !GetNonNegativeFloat(charge,
                             "ramp_time_s", out chargeRamp) ||
                         !GetNonNegativeFloat(charge,
                             "ramp_mult", out chargeMult) ||
                         chargeRamp <= 0f))
                    {
                        refusal = "player_weapons[" + i +
                            "] charge block malformed";
                        return false;
                    }
                    if (charge != null &&
                        charge["scalar_cap"] != null &&
                        charge["scalar_cap"].Type !=
                            JTokenType.Null &&
                        !GetNonNegativeFloat(charge, "scalar_cap",
                            out chargeCap))
                    {
                        refusal = "player_weapons[" + i +
                            "] charge cap malformed";
                        return false;
                    }
                    JObject zoom = fire["zoom"] as JObject;
                    if (fireKind == "zoom_release" &&
                        (zoom == null ||
                         !GetNonNegativeFloat(zoom, "fov_target",
                             out zoomFov) ||
                         !GetNonNegativeFloat(zoom, "delay_s",
                             out zoomDelay) ||
                         !GetNonNegativeFloat(zoom, "full_s",
                             out zoomFull) ||
                         !GetNonNegativeFloat(zoom, "stay_s",
                             out zoomStay) ||
                         zoomFov <= 0f || zoomFull <= zoomDelay))
                    {
                        refusal = "player_weapons[" + i +
                            "] zoom block malformed";
                        return false;
                    }
                    JObject elec = fire["electrical"] as JObject;
                    if (fireKind == "electrical" &&
                        (elec == null ||
                         !GetNonNegativeFloat(elec, "range_m",
                             out elecRange) ||
                         !GetFloat(elec, "cone_dot",
                             out elecCone) ||
                         !GetNonNegativeFloat(elec,
                             "dps_generic", out elecDpsG) ||
                         !GetNonNegativeFloat(elec, "dps_player",
                             out elecDpsP) ||
                         !GetNonNegativeFloat(elec,
                             "energy_per_s", out elecEnergy) ||
                         !GetNonNegativeFloat(elec, "leech_frac",
                             out elecLeech) ||
                         !GetNonNegativeFloat(elec, "leech_cap",
                             out elecLeechCap) ||
                         !GetNonNegativeFloat(elec, "arc_width_m",
                             out elecArc) ||
                         elecRange <= 0f || elecCone < -1f ||
                         elecCone > 1f))
                    {
                        refusal = "player_weapons[" + i +
                            "] electrical block malformed";
                        return false;
                    }
                    JObject homing = fire["homing"] as JObject;
                    if (homing != null)
                    {
                        if (!GetFloat(homing, "fov_dot",
                                out homFov) ||
                            !GetNonNegativeFloat(homing,
                                "max_dist_m", out homDist) ||
                            !GetNonNegativeFloat(homing,
                                "thrust_time_s", out homThrust) ||
                            !GetNonNegativeFloat(homing,
                                "terminal_speed_mps",
                                out homTerminal) ||
                            !GetNonNegativeFloat(homing,
                                "strength", out homStrength) ||
                            !GetBool(homing, "silent",
                                out homingSilent))
                        {
                            refusal = "player_weapons[" + i +
                                "] homing block malformed";
                            return false;
                        }
                        hasHoming = true;
                    }
                    JObject deform = fire["deform"] as JObject;
                    if (deform != null &&
                        (!GetNonNegativeFloat(deform, "time_s",
                             out deformTime) ||
                         !GetNonNegativeFloat(deform, "range",
                             out deformRange)))
                    {
                        refusal = "player_weapons[" + i +
                            "] deform block malformed";
                        return false;
                    }
                }
                // Visual recipe + light color (optional).
                float visualDiameter = 0f, visualAlpha = 1f;
                Color visualColor = Color.white;
                Color lightColor = Color.white;
                JObject recipe = visual["recipe"] as JObject;
                if (recipe != null)
                {
                    float d, a;
                    if (GetNonNegativeFloat(recipe, "diameter_m",
                            out d))
                        visualDiameter = d;
                    if (GetNonNegativeFloat(recipe, "alpha",
                            out a))
                        visualAlpha = a;
                    JArray col = recipe["color"] as JArray;
                    if (col != null && col.Count == 3)
                        visualColor = new Color(
                            (float)(double)col[0],
                            (float)(double)col[1],
                            (float)(double)col[2]);
                }
                float pageAlpha = 1f, lightRangeM = 0f;
                float alphaVal, lightDistVal;
                if (GetNonNegativeFloat(page, "alpha",
                        out alphaVal) && alphaVal <= 1f)
                    pageAlpha = alphaVal;
                if (GetNonNegativeFloat(page, "light_dist",
                        out lightDistVal))
                    lightRangeM = lightDistVal * 0.2f;
                JArray lightRgb = page["light_rgb"] as JArray;
                if (lightRgb != null && lightRgb.Count == 3)
                    lightColor = new Color(
                        (float)(double)lightRgb[0],
                        (float)(double)lightRgb[1],
                        (float)(double)lightRgb[2]);
                int physFlags;
                float physMass, physDrag, physFullThrust,
                    physRotdrag, physFullRotthrust;
                ReadPhys(page, out physFlags, out physMass,
                    out physDrag, out physFullThrust,
                    out physRotdrag, out physFullRotthrust);
                data.PlayerWeapons.Add(new PlayerWeaponRecord
                {
                    Index = index,
                    Name = name,
                    Ship = GetString(rec, "ship"),
                    Carrier = carrier,
                    SharedCarrier = shared,
                    FireBuilt = fireBuilt,
                    FireFlags = fireFlags,
                    MaxAmmo = maxAmmo,
                    EnergyUsage = energy,
                    AmmoUsage = ammo,
                    BatteryFlags = batteryFlags,
                    Masks = masks,
                    Waits = waits,
                    QuadMask = quadMask,
                    WeaponPageName = GetString(page, "name"),
                    FireImage = GetString(page, "fire_image"),
                    PlayerDamage = pDmg,
                    GenericDamage = gDmg,
                    ImpactGenericDamage = iDmg,
                    DamageFactor = factor,
                    SpeedMps = speed,
                    AppliedSpeedMps = appliedSpeed,
                    LifeS = life,
                    AppliedLifeS = appliedLife,
                    VisualKind = GetString(visual, "kind"),
                    FiringSoundName = firingName,
                    ReleaseSoundName = releaseName,
                    FiringSoundVolume = firingVol,
                    ReleaseSoundVolume = releaseVol,
                    PerGunpointSoundVolumes = perGpVols,
                    PickupGeneric = GetString(pickup, "generic"),
                    PickupAmmoCount = pickupAmmo,
                    PickupModel = pickupModel,
                    BurnSecondsPerHit = burnPerHit,
                    BurnCapS = burnCap,
                    BurnTickS = burnTick,
                    BurnDpsGeneric = burnDpsG,
                    BurnDpsPlayer = burnDpsP,
                    FireKind = fireKind,
                    OnOff = onOff,
                    QuadAmmoScalar = quadAmmoScalar,
                    QuadWaitScalar = quadWaitScalar,
                    Persistent = persistent,
                    ChargeRampTimeS = chargeRamp,
                    ChargeRampMult = chargeMult,
                    ChargeScalarCap = chargeCap,
                    ZoomFovTarget = zoomFov,
                    ZoomDelayS = zoomDelay,
                    ZoomFullS = zoomFull,
                    ZoomStayS = zoomStay,
                    ElecRangeM = elecRange,
                    ElecConeDot = elecCone,
                    ElecDpsGeneric = elecDpsG,
                    ElecDpsPlayer = elecDpsP,
                    ElecEnergyPerS = elecEnergy,
                    ElecLeechFrac = elecLeech,
                    ElecLeechCap = elecLeechCap,
                    ElecArcWidthM = elecArc,
                    HasHoming = hasHoming,
                    HomingFovDot = homFov,
                    HomingMaxDistM = homDist,
                    HomingThrustTimeS = homThrust,
                    HomingTerminalSpeedMps = homTerminal,
                    HomingStrength = homStrength,
                    HomingSilent = homingSilent,
                    PhysFlags = physFlags,
                    PhysMass = physMass,
                    PhysDrag = physDrag,
                    PhysFullThrust = physFullThrust,
                    PhysRotdrag = physRotdrag,
                    PhysFullRotthrust = physFullRotthrust,
                    DeformTimeS = deformTime,
                    DeformRange = deformRange,
                    VisualDiameterM = visualDiameter,
                    VisualAlpha = visualAlpha,
                    VisualColor = visualColor,
                    LightColor = lightColor,
                    PageAlpha = pageAlpha,
                    LightRangeM = lightRangeM,
                });
            }
            data.PlayerWeapons.Sort(
                (a, b) => a.Index.CompareTo(b.Index));
            return true;
        }


        // Weapon-page physics fields (Dec 20 2026
        // homing): additive, absent = zeros (older
        // sidecar), never a refusal.
        private static void ReadPhys(JObject page,
            out int flags, out float mass, out float drag,
            out float fullThrust, out float rotdrag,
            out float fullRotthrust)
        {
            flags = 0;
            mass = drag = fullThrust = rotdrag =
                fullRotthrust = 0f;
            if (page == null)
                return;
            int f;
            if (GetInt(page, "phys_flags", out f))
                flags = f;
            float v;
            if (GetNonNegativeFloat(page, "phys_mass",
                    out v))
                mass = v;
            if (GetNonNegativeFloat(page, "phys_drag",
                    out v))
                drag = v;
            if (GetNonNegativeFloat(page,
                    "phys_full_thrust", out v))
                fullThrust = v;
            if (GetNonNegativeFloat(page, "phys_rotdrag",
                    out v))
                rotdrag = v;
            if (GetNonNegativeFloat(page,
                    "phys_full_rotthrust", out v))
                fullRotthrust = v;
        }

        // player_secondaries[] validation (Dec 16, 2026):
        // additive section; absent = empty (older sidecar,
        // stock missiles stand). Present-but-malformed
        // degrades THIS section to empty with a loud log --
        // never refuses the whole sidecar (Dec 15 rotating-
        // light lesson: one bad record must not kill every
        // D3 system in the level).
        private static bool ParsePlayerSecondaries(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["player_secondaries"];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            try
            {
                JArray array = token as JArray;
                if (array == null || array.Count != 10)
                    throw new Exception(
                        "not a 10-record array");
                var carriers = new HashSet<string> {
                    "FALCON", "MISSILE_POD", "HUNTER", "CREEPER",
                    "NOVA", "DEVASTATOR", "TIMEBOMB", "VORTEX" };
                var kinds = new HashSet<string> {
                    "dumbfire", "homing", "mortar", "smart",
                    "mega", "frag", "guided", "napalm_rocket",
                    "cyclone", "blackshark" };
                var seen = new HashSet<int>();
                var parsed = new List<PlayerSecondaryRecord>();
                for (int i = 0; i < array.Count; i++)
                {
                    JObject rec = array[i] as JObject;
                    JObject battery = rec == null ? null
                        : rec["battery"] as JObject;
                    JObject page = rec == null ? null
                        : rec["weapon_page"] as JObject;
                    JObject pickup = rec == null ? null
                        : rec["pickup"] as JObject;
                    if (rec == null || battery == null ||
                        page == null || pickup == null)
                        throw new Exception("[" + i +
                            "] missing battery/weapon_page/" +
                            "pickup object");
                    int index, maxAmmo, pickupAmmo;
                    bool shared;
                    float pDmg, gDmg, ipDmg, igDmg, factor,
                        speed, life, explodeM, impactM;
                    string carrier = GetString(rec, "carrier");
                    string kind = GetString(rec, "kind");
                    string name = GetString(rec, "name");
                    string meshKey = GetString(rec, "mesh_key");
                    if (GetString(rec, "role") !=
                            "player_secondary" ||
                        !GetInt(rec, "index", out index) ||
                        index < 0 || index > 9 ||
                        !seen.Add(index) ||
                        string.IsNullOrEmpty(name) ||
                        string.IsNullOrEmpty(meshKey) ||
                        carrier == null ||
                        !carriers.Contains(carrier) ||
                        kind == null || !kinds.Contains(kind) ||
                        !GetBool(rec, "shared_carrier",
                            out shared) ||
                        !GetInt(rec, "max_ammo", out maxAmmo) ||
                        maxAmmo <= 0 ||
                        !GetNonNegativeFloat(page,
                            "player_damage", out pDmg) ||
                        !GetNonNegativeFloat(page,
                            "generic_damage", out gDmg) ||
                        !GetNonNegativeFloat(page,
                            "impact_player_damage", out ipDmg) ||
                        !GetNonNegativeFloat(page,
                            "impact_generic_damage", out igDmg) ||
                        !GetNonNegativeFloat(page,
                            "damage_factor", out factor) ||
                        !GetNonNegativeFloat(page, "speed_mps",
                            out speed) || speed <= 0f ||
                        !GetNonNegativeFloat(page, "life_s",
                            out life) || life <= 0f ||
                        !GetNonNegativeFloat(page,
                            "explode_size_m", out explodeM) ||
                        !GetNonNegativeFloat(page,
                            "impact_size_m", out impactM) ||
                        !GetNullableInt(pickup, "ammo_count",
                            out pickupAmmo) || pickupAmmo < -1)
                        throw new Exception("[" + i +
                            "] scalar fields malformed");
                    JArray waitsArr = battery["waits"] as JArray;
                    if (waitsArr == null || waitsArr.Count == 0 ||
                        waitsArr.Count > 8)
                        throw new Exception("[" + i +
                            "] waits malformed");
                    float[] waits = new float[waitsArr.Count];
                    for (int k = 0; k < waitsArr.Count; k++)
                    {
                        JToken wt = waitsArr[k];
                        if (wt.Type != JTokenType.Integer &&
                            wt.Type != JTokenType.Float)
                            throw new Exception("[" + i +
                                "] wait " + k + " not numeric");
                        waits[k] = (float)(double)wt;
                        if (waits[k] <= 0f)
                            throw new Exception("[" + i +
                                "] wait " + k + " not positive");
                    }
                    // Battery masks for the D3 reticle
                    // (Dec 21 2026): additive, lenient --
                    // absent/malformed degrades to null,
                    // never refuses the sidecar.
                    int[] masks = null;
                    JArray masksArr = battery["masks"]
                        as JArray;
                    if (masksArr != null &&
                        masksArr.Count > 0 &&
                        masksArr.Count <= 8)
                    {
                        masks = new int[masksArr.Count];
                        for (int k = 0; k < masksArr.Count;
                            k++)
                        {
                            JToken mt = masksArr[k];
                            if (mt.Type !=
                                JTokenType.Integer)
                            {
                                masks = null;
                                break;
                            }
                            masks[k] = (int)mt;
                        }
                    }
                    float impactTime = 0f;
                    float impactTimeVal;
                    if (GetNonNegativeFloat(page,
                            "impact_time", out impactTimeVal))
                        impactTime = impactTimeVal;
                    float explodeTime = 0f;
                    float explodeTimeVal;
                    if (GetNonNegativeFloat(page,
                            "explode_time", out explodeTimeVal))
                        explodeTime = explodeTimeVal;
                    // Black Shark gravity (Dec 30): lenient,
                    // absent = no well, never a refusal.
                    float gravityTime = 0f, gravitySizeM = 0f;
                    float gravityVal;
                    if (GetNonNegativeFloat(page,
                            "gravity_time", out gravityVal))
                        gravityTime = gravityVal;
                    if (GetNonNegativeFloat(page,
                            "gravity_size", out gravityVal))
                        gravitySizeM = gravityVal * 0.2f;
                    float pageAlpha = 1f;
                    float alphaVal;
                    if (GetNonNegativeFloat(page, "alpha",
                            out alphaVal))
                        pageAlpha = alphaVal;
                    float lightDist = 0f, lightRangeM = 0f;
                    if (GetNonNegativeFloat(page, "light_dist",
                            out lightDist))
                        lightRangeM = lightDist * 0.2f;
                    Color lightColor = Color.white;
                    JArray lightRgb = page["light_rgb"] as JArray;
                    if (lightRgb != null && lightRgb.Count == 3)
                        lightColor = new Color(
                            (float)(double)lightRgb[0],
                            (float)(double)lightRgb[1],
                            (float)(double)lightRgb[2]);
                    string fireSound = null;
                    string fireSoundFile = null;
                    JArray sndNames =
                        page["sound_names"] as JArray;
                    if (sndNames != null && sndNames.Count > 0 &&
                        sndNames[0].Type == JTokenType.String)
                        fireSound = (string)sndNames[0];
                    float fireSoundVol = 1f;
                    JArray snds = page["sounds"] as JArray;
                    if (snds != null && snds.Count > 0)
                    {
                        JObject s0 = snds[0] as JObject;
                        if (s0 != null)
                        {
                            fireSoundFile =
                                GetString(s0, "file");
                            fireSoundVol =
                                SoundImportVolume(s0);
                        }
                    }
                    // Fire-sound fallback (Dec 20 2026): Frag,
                    // Guided, Napalm Rocket, Cyclone and
                    // Black Shark have an empty weapon-page
                    // sound[0]; their real fire sound sits on
                    // the ship gunpoints (WpnFragFire ->
                    // concmissilefire5.wav etc), the same
                    // trap as Plasma gp0. Without this the
                    // stock carrier cue stood silently. The
                    // clips are not staged in poc yet, so the
                    // consumer now logs the missing clip by
                    // name (named earmark) and staging the
                    // wav later needs no code change.
                    if (string.IsNullOrEmpty(fireSoundFile)
                        || fireSoundFile == "Default.wav")
                    {
                        JObject soundsObj =
                            rec["sounds"] as JObject;
                        JArray perGp = soundsObj != null
                            ? soundsObj["per_gunpoint"]
                                as JArray
                            : null;
                        if (perGp != null)
                        {
                            foreach (JToken tok in perGp)
                            {
                                JObject gp = tok as JObject;
                                string f = gp != null
                                    ? GetString(gp, "file")
                                    : null;
                                if (!string.IsNullOrEmpty(f)
                                    && f != "Default.wav")
                                {
                                    fireSoundFile = f;
                                    fireSoundVol =
                                        SoundImportVolume(gp);
                                    break;
                                }
                            }
                        }
                    }
                    var outRec = new PlayerSecondaryRecord
                    {
                        Index = index,
                        Name = name,
                        Carrier = carrier,
                        SharedCarrier = shared,
                        Kind = kind,
                        MeshKey = meshKey,
                        MaxAmmo = maxAmmo,
                        Waits = waits,
                        Masks = masks,
                        WeaponPageName =
                            GetString(page, "name"),
                        FireImage = GetString(page,
                            "fire_image"),
                        HudImage = GetString(page, "hud_image"),
                        IconName = GetString(page, "icon_name"),
                        PlayerDamage = pDmg,
                        GenericDamage = gDmg,
                        ImpactPlayerDamage = ipDmg,
                        ImpactGenericDamage = igDmg,
                        DamageFactor = factor,
                        SpeedMps = speed,
                        LifeS = life,
                        ExplodeSizeM = explodeM,
                        ImpactSizeM = impactM,
                        ImpactTimeS = impactTime,
                        PageAlpha = pageAlpha,
                        LightColor = lightColor,
                        LightRangeM = lightRangeM,
                        Smoke = GetString(page, "smoke"),
                        ExplodeImage = GetString(page,
                            "explode_image"),
                        ExplodeTimeS = explodeTime,
                        GravityTimeS = gravityTime,
                        GravitySizeM = gravitySizeM,
                        FireSoundName = fireSound,
                        FireSoundFile = fireSoundFile,
                        FireSoundVolume = fireSoundVol,
                        PickupGeneric =
                            GetString(pickup, "generic"),
                        PickupAmmoCount = pickupAmmo,
                        PickupModel =
                            GetString(pickup, "model"),
                    };
                    JObject pack = rec["pickup_pack"]
                        as JObject;
                    if (pack != null)
                    {
                        int packAmmo;
                        outRec.PickupPackGeneric =
                            GetString(pack, "generic");
                        if (GetNullableInt(pack,
                                "ammo_count", out packAmmo))
                            outRec.PickupPackAmmoCount =
                                packAmmo;
                        outRec.PickupPackModel =
                            GetString(pack, "model");
                        outRec.PickupPackItemMeshKey =
                            GetString(pack, "item_mesh_key");
                    }
                    JObject homing = rec["homing"] as JObject;
                    if (homing != null)
                    {
                        float fov, dist, strength;
                        bool guided;
                        if (GetNonNegativeFloat(homing,
                                "fov_dot", out fov) &&
                            GetNonNegativeFloat(homing,
                                "max_dist_m", out dist) &&
                            GetNonNegativeFloat(homing,
                                "strength", out strength) &&
                            GetBool(homing, "guided",
                                out guided))
                        {
                            outRec.HasHoming = true;
                            outRec.Guided = guided;
                            outRec.HomingFovDot = fov;
                            outRec.HomingMaxDistM = dist;
                            outRec.HomingStrength = strength;
                            float thrust;
                            if (GetNonNegativeFloat(homing,
                                    "thrust_time_s",
                                    out thrust))
                                outRec.HomingThrustTimeS =
                                    thrust;
                        }
                    }
                    {
                        int pf;
                        float pm, pd, pft, prd, pfr;
                        ReadPhys(page, out pf, out pm,
                            out pd, out pft, out prd,
                            out pfr);
                        outRec.PhysFlags = pf;
                        outRec.PhysMass = pm;
                        outRec.PhysDrag = pd;
                        outRec.PhysFullThrust = pft;
                        outRec.PhysRotdrag = prd;
                        outRec.PhysFullRotthrust = pfr;
                        float pv;
                        // homing_fov can be negative
                        // (Smart homers -0.7071); read raw.
                        JToken hf = page["homing_fov"];
                        if (hf != null && (hf.Type ==
                                JTokenType.Float ||
                            hf.Type == JTokenType.Integer))
                            outRec.PageHomingFov =
                                (float)(double)hf;
                        if (GetNonNegativeFloat(page,
                                "thrust_time", out pv))
                            outRec.PageThrustTimeS = pv;
                    }
                    JObject spawn = rec["spawn"] as JObject;
                    if (spawn != null)
                    {
                        int count;
                        float sg, sig, ss, sl;
                        if (GetInt(spawn, "count", out count) &&
                            count > 0 &&
                            GetNonNegativeFloat(spawn,
                                "generic_damage", out sg) &&
                            GetNonNegativeFloat(spawn,
                                "impact_generic_damage",
                                out sig) &&
                            GetNonNegativeFloat(spawn,
                                "speed_mps", out ss) &&
                            GetNonNegativeFloat(spawn, "life_s",
                                out sl))
                        {
                            outRec.SpawnName =
                                GetString(spawn, "name");
                            outRec.SpawnCount = count;
                            outRec.SpawnGenericDamage = sg;
                            float spd;
                            if (GetNonNegativeFloat(spawn,
                                    "player_damage", out spd))
                                outRec.SpawnPlayerDamage =
                                    spd;
                            outRec.SpawnImpactGenericDamage =
                                sig;
                            outRec.SpawnSpeedMps = ss;
                            outRec.SpawnLifeS = sl;
                            JToken hf = spawn["homing_fov"];
                            if (hf != null && (hf.Type ==
                                    JTokenType.Float ||
                                hf.Type ==
                                    JTokenType.Integer))
                                outRec.SpawnHomingFov =
                                    (float)(double)hf;
                            int pf;
                            float pm, pd, pft, prd, pfr;
                            ReadPhys(spawn, out pf, out pm,
                                out pd, out pft, out prd,
                                out pfr);
                            outRec.SpawnPhysFlags = pf;
                            outRec.SpawnPhysMass = pm;
                            outRec.SpawnPhysDrag = pd;
                            outRec.SpawnPhysFullThrust = pft;
                            outRec.SpawnPhysRotdrag = prd;
                            outRec.SpawnPhysFullRotthrust =
                                pfr;
                            float pv;
                            if (GetNonNegativeFloat(spawn,
                                    "thrust_time", out pv))
                                outRec.SpawnThrustTimeS = pv;
                            outRec.SpawnFireImage =
                                GetString(spawn, "fire_image");
                            outRec.SpawnParticle =
                                GetString(spawn, "particle");
                            outRec.SpawnExplodeImage =
                                GetString(spawn,
                                    "explode_image");
                            outRec.SpawnSmoke =
                                GetString(spawn, "smoke");
                            if (GetNonNegativeFloat(spawn,
                                    "size_m", out pv))
                                outRec.SpawnSizeM = pv;
                        }
                    }
                    JObject burn = rec["burn"] as JObject;
                    if (burn != null)
                    {
                        float per, cap, tick, dpsG, dpsP;
                        if (GetNonNegativeFloat(burn,
                                "seconds_per_hit", out per) &&
                            GetNonNegativeFloat(burn, "cap_s",
                                out cap) &&
                            GetNonNegativeFloat(burn, "tick_s",
                                out tick) &&
                            GetNonNegativeFloat(burn,
                                "dps_generic", out dpsG) &&
                            GetNonNegativeFloat(burn,
                                "dps_player", out dpsP))
                        {
                            outRec.BurnSecondsPerHit = per;
                            outRec.BurnCapS = cap;
                            outRec.BurnTickS = tick;
                            outRec.BurnDpsGeneric = dpsG;
                            outRec.BurnDpsPlayer = dpsP;
                        }
                    }
                    parsed.Add(outRec);
                }
                parsed.Sort(
                    (a, b) => a.Index.CompareTo(b.Index));
                data.PlayerSecondaries = parsed;
            }
            catch (Exception ex)
            {
                data.PlayerSecondaries =
                    new List<PlayerSecondaryRecord>();
                Log("[D3Sidecar] player_secondaries degraded " +
                    "to stock missiles: " + ex.Message);
            }
            return true;
        }

        // gunboy section: absent = older sidecar (no
        // companion); present must be well-formed or refuse
        // whole, same rule as player_weapons.
        // player_ship_gunpoints parse (Dec 20 2026): absent
        // = null (older sidecar, stock muzzles stand).
        // Present but malformed degrades to null + loud log,
        // never refuses the sidecar: gunpoint geometry is an
        // optional refinement, and the Dec 17 refusal took
        // every D3 system down with one bad record.
        private static bool ParsePlayerShipGunpoints(
            JObject root, SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["player_ship_gunpoints"];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            try
            {
                JObject rec = token as JObject;
                JArray gps = rec == null ? null
                    : rec["gunpoints"] as JArray;
                JArray bits = rec == null ? null
                    : rec["mask_bit_gunpoint"] as JArray;
                if (rec == null || gps == null || bits == null ||
                    gps.Count == 0 || gps.Count > 16 ||
                    bits.Count == 0 || bits.Count > 8)
                {
                    Log("[D3Sidecar] player_ship_gunpoints" +
                        " malformed; stock muzzles stand");
                    return true;
                }
                var points = new float[gps.Count][];
                var normals = new float[gps.Count][];
                for (int i = 0; i < gps.Count; i++)
                {
                    JObject gp = gps[i] as JObject;
                    int index;
                    float[] point, normal;
                    if (gp == null ||
                        !GetInt(gp, "index", out index) ||
                        index != i ||
                        !GetVec3(gp, "point_m", out point) ||
                        !GetVec3(gp, "normal", out normal) ||
                        SqrLen(point) > 25f ||
                        SqrLen(normal) < 0.25f ||
                        SqrLen(normal) > 4f)
                    {
                        Log("[D3Sidecar] player_ship_gunpoints[" + i +
                            "] malformed; stock muzzles stand");
                        return true;
                    }
                    points[i] = point;
                    float inv = 1f / (float)Math.Sqrt(
                        SqrLen(normal));
                    normals[i] = new float[]
                    {
                        normal[0] * inv, normal[1] * inv,
                        normal[2] * inv,
                    };
                }
                var map = new int[bits.Count];
                for (int b = 0; b < bits.Count; b++)
                {
                    if (bits[b].Type != JTokenType.Integer)
                    {
                        Log("[D3Sidecar] player_ship_gunpoints mask bit " +
                            b + " malformed; stock muzzles" +
                            " stand");
                        return true;
                    }
                    map[b] = (int)(long)bits[b];
                    if (map[b] < 0 || map[b] >= gps.Count)
                    {
                        Log("[D3Sidecar] player_ship_gunpoints mask bit " +
                            b + " out of range; stock" +
                            " muzzles stand");
                        return true;
                    }
                }
                data.PlayerShipGunpoints =
                    new PlayerShipGunpointsRecord
                    {
                        Ship = GetString(rec, "ship"),
                        Model = GetString(rec, "model"),
                        PointsM = points,
                        Normals = normals,
                        MaskBitGunpoint = map,
                    };
                Log("[D3Sidecar] player_ship_gunpoints ship=" +
                    data.PlayerShipGunpoints.Ship + " model=" +
                    data.PlayerShipGunpoints.Model +
                    " gunpoints=" + points.Length +
                    " mask_bits=" + map.Length);
            }
            catch (Exception ex)
            {
                data.PlayerShipGunpoints = null;
                Log("[D3Sidecar] player_ship_gunpoints parse" +
                    " failed (stock muzzles stand): " +
                    ex.Message);
            }
            return true;
        }

        private static float SqrLen(float[] v)
        {
            return v[0] * v[0] + v[1] * v[1] + v[2] * v[2];
        }

        private static bool GetVec3(JObject obj, string field,
            out float[] value)
        {
            value = null;
            JArray arr = obj[field] as JArray;
            if (arr == null || arr.Count != 3)
                return false;
            float[] v = new float[3];
            for (int i = 0; i < 3; i++)
            {
                if (arr[i].Type != JTokenType.Integer &&
                    arr[i].Type != JTokenType.Float)
                    return false;
                double d = (double)arr[i];
                if (double.IsNaN(d) || double.IsInfinity(d))
                    return false;
                v[i] = (float)d;
            }
            value = v;
            return true;
        }

        private static bool ParseGunboy(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["gunboy"];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            JObject rec = token as JObject;
            JObject battery = rec == null ? null
                : rec["battery"] as JObject;
            JObject page = rec == null ? null
                : rec["weapon_page"] as JObject;
            int cap, grant, hitPoints;
            float gDmg, iDmg, factor, appliedSpeed, life;
            if (rec == null || battery == null || page == null ||
                GetString(rec, "role") != "gunboy" ||
                !GetInt(rec, "cap", out cap) || cap <= 0 ||
                !GetInt(rec, "grant", out grant) || grant <= 0 ||
                !GetInt(rec, "hit_points", out hitPoints) ||
                hitPoints <= 0 ||
                !GetNonNegativeFloat(page, "generic_damage",
                    out gDmg) ||
                !GetNonNegativeFloat(page,
                    "impact_generic_damage", out iDmg) ||
                !GetNonNegativeFloat(page, "damage_factor",
                    out factor) ||
                !GetNonNegativeFloat(page, "applied_speed_mps",
                    out appliedSpeed) ||
                !GetNonNegativeFloat(page, "life_s", out life))
            {
                refusal = "gunboy section malformed";
                return false;
            }
            JArray masksArr = battery["masks"] as JArray;
            JArray waitsArr = battery["waits"] as JArray;
            if (masksArr == null || waitsArr == null ||
                masksArr.Count == 0 ||
                masksArr.Count != waitsArr.Count ||
                masksArr.Count > 8)
            {
                refusal = "gunboy masks/waits misaligned";
                return false;
            }
            int[] masks = new int[masksArr.Count];
            float[] waits = new float[waitsArr.Count];
            for (int k = 0; k < masksArr.Count; k++)
            {
                if (masksArr[k].Type != JTokenType.Integer ||
                    (waitsArr[k].Type != JTokenType.Integer &&
                     waitsArr[k].Type != JTokenType.Float))
                {
                    refusal = "gunboy mask/wait not numeric";
                    return false;
                }
                masks[k] = (int)(double)masksArr[k];
                waits[k] = (float)(double)waitsArr[k];
                if (masks[k] < 0 || masks[k] > 255 || waits[k] < 0f)
                {
                    refusal = "gunboy mask/wait malformed";
                    return false;
                }
            }
            data.Gunboy = new GunboyRecord
            {
                Cap = cap,
                Grant = grant,
                HitPoints = hitPoints,
                Masks = masks,
                Waits = waits,
                FireSoundName = GetString(battery,
                    "fire_sound_name"),
                WeaponName = GetString(page, "name"),
                GenericDamage = gDmg,
                ImpactGenericDamage = iDmg,
                DamageFactor = factor,
                AppliedSpeedMps = appliedSpeed,
                LifeS = life,
            };
            return true;
        }

        private static bool ParseGoalEvents(JObject rec, string field,
            List<GoalEventRecord> into, out string refusal)
        {
            refusal = null;
            JToken token = rec[field];
            if (token == null)
                return true;
            JArray array = token as JArray;
            if (array == null)
            {
                refusal = field + " is not an array";
                return false;
            }
            for (int i = 0; i < array.Count; i++)
            {
                JObject entry = array[i] as JObject;
                int script, required;
                string name;
                if (entry == null ||
                    !GetInt(entry, "script", out script) ||
                    !GetInt(entry, "required_count", out required) ||
                    required < 1 ||
                    !GetNullableString(entry, "name", out name) ||
                    string.IsNullOrEmpty(GetString(entry, "kind")) ||
                    string.IsNullOrEmpty(GetString(entry, "route")))
                {
                    refusal = field + "[" + i + "] malformed event";
                    return false;
                }
                var ev = new GoalEventRecord
                {
                    Script = script,
                    Kind = GetString(entry, "kind"),
                    Name = name,
                    Route = GetString(entry, "route"),
                    RequiredCount = required,
                };
                Vector3 pos;
                if (GetPosArray(entry["pos"], out pos))
                {
                    ev.Pos = pos;
                    ev.HasPos = true;
                }
                bool enable;
                if (GetBool(entry, "enable", out enable))
                    ev.Enable = enable;
                JArray guardFlags =
                    entry["guard_flags"] as JArray;
                if (guardFlags != null)
                    foreach (JToken gf in guardFlags)
                    {
                        int flagIdx;
                        if (int.TryParse(gf.ToString(),
                                out flagIdx) &&
                            flagIdx >= 0 && flagIdx < 1024)
                            ev.GuardFlags.Add(flagIdx);
                    }
                bool on;
                if (GetBool(entry, "on", out on))
                    ev.On = on;
                float atS;
                if (GetFloat(entry, "at_s", out atS))
                    ev.AtS = atS;
                ev.GuardText = GetString(entry, "guard");
                bool failEv;
                if (GetBool(entry, "fail", out failEv))
                    ev.Fail = failEv;
                float radiusM;
                if (GetNonNegativeFloat(entry, "radius_m",
                        out radiusM))
                    ev.RadiusM = radiusM;
                JArray routes = entry["routes"] as JArray;
                if (routes != null)
                {
                    foreach (JToken routeToken in routes)
                    {
                        string route = routeToken != null &&
                            routeToken.Type == JTokenType.String
                            ? (string)routeToken : null;
                        if (route != "trigger" &&
                            route != "trigger_proximity" &&
                            route != "object_damage" &&
                            route != "object_proximity" &&
                            route != "level_start" &&
                            route != "none")
                        {
                            refusal = field + "[" + i +
                                "] unknown route " + route;
                            return false;
                        }
                        if (!ev.Routes.Contains(route))
                            ev.Routes.Add(route);
                    }
                }
                if (ev.Routes.Count == 0)
                    ev.Routes.Add(ev.Route);
                if (!ev.Routes.Contains(ev.Route))
                {
                    refusal = field + "[" + i + "] primary route " +
                        ev.Route + " not in routes";
                    return false;
                }
                foreach (string route in ev.Routes)
                {
                    if (route != "none" &&
                        route != "level_start" && !ev.HasPos)
                    {
                        refusal = field + "[" + i + "] route " +
                            route + " without a position";
                        return false;
                    }
                    if (route == "trigger_proximity" &&
                        ev.RadiusM <= 0f)
                    {
                        refusal = field + "[" + i +
                            "] trigger_proximity without radius_m";
                        return false;
                    }
                }
                into.Add(ev);
            }
            return true;
        }

        // Wave 2B sound-record parse: absent/null token = no
        // sounds (older sidecar, stock stands). A present
        // record must be exact: slot agrees, clip is the
        // sound-page wav stem, clip_staged implies a page, and
        // consumer_active re-derives as hook && page && staged.
        // Any disagreement refuses the whole sidecar -- an
        // active lie would silently play nothing (or a census
        // record claiming active would play a guess).
        // bot_weapons[].melee deep validation (Dec 20 2026
        // Tubbs burst). Absent/null = older sidecar or no
        // melee (Melee null, not a refusal). Present must be
        // exact: attacks/damage/latency pairs, positive size
        // and range gap, burst recipe consistent with its
        // weapon-page claim, and consumer_active re-derived
        // (unarmed OR active burst) -- a lie refuses whole,
        // like every other section.
        // Per-step battery recipe (Dec 20 2026 tank/turret):
        // weapon_fields + overload from a steps[] entry, same
        // validation as the battery-level recipe. Absent
        // overload = HasOverload false (caller marks the
        // battery not allMapped); malformed = refusal.
        // weapon_fields spawn/homing page fields
        // (unit3, optional/additive).
        private static void ParseWeaponFieldsExtra(
            JObject wf, BotWeaponBatteryRecord rec)
        {
            if (wf == null || rec == null)
                return;
            rec.SpawnName = GetString(wf, "spawn_name");
            float v;
            if (GetNonNegativeFloat(wf, "spawn_count",
                    out v))
                rec.SpawnCount = (int)v;
            if (GetNonNegativeFloat(wf, "homing_fov",
                    out v))
                rec.PageHomingFov = v;
            if (GetNonNegativeFloat(wf, "thrust_time",
                    out v))
                rec.PageThrustTimeS = v;
            JToken pf = wf["phys_flags"];
            if (pf != null &&
                pf.Type == JTokenType.Integer)
                rec.PhysFlags = (int)(long)pf;
            if (GetNonNegativeFloat(wf, "phys_mass",
                    out v))
                rec.PhysMass = v;
            if (GetNonNegativeFloat(wf, "phys_drag",
                    out v))
                rec.PhysDrag = v;
            if (GetNonNegativeFloat(wf, "phys_full_thrust",
                    out v))
                rec.PhysFullThrust = v;
            if (GetNonNegativeFloat(wf, "phys_rotdrag",
                    out v))
                rec.PhysRotdrag = v;
            if (GetNonNegativeFloat(wf,
                    "phys_full_rotthrust", out v))
                rec.PhysFullRotthrust = v;
        }

        private static bool TryParseBatteryRecipe(JObject src,
            BotWeaponBatteryRecord rec, int waitCount,
            out string refusal)
        {
            refusal = null;
            JObject wf = src["weapon_fields"] as JObject;
            if (wf != null)
            {
                rec.WeaponFireImage =
                    GetString(wf, "fire_image");
                float wfAlpha, wfLightDist;
                if (GetNonNegativeFloat(wf, "alpha", out wfAlpha)
                    && wfAlpha <= 1f)
                    rec.WeaponAlpha = wfAlpha;
                if (GetNonNegativeFloat(wf, "light_dist",
                        out wfLightDist))
                    rec.LightRangeM = wfLightDist * 0.2f;
                Vector3 wfLight;
                if (GetPosArray(wf["light_rgb"], out wfLight))
                    rec.LightColor = new Color(wfLight.x,
                        wfLight.y, wfLight.z, 1f);
                ParseWeaponFieldsExtra(wf, rec);
            }
            JToken overloadToken = src["overload"];
            if (overloadToken == null ||
                overloadToken.Type == JTokenType.Null)
                return true;
            JObject ov = overloadToken as JObject;
            string proj = ov == null ? null : GetString(ov, "proj");
            float damage, impactDamage, speed, life;
            if (ov == null || string.IsNullOrEmpty(proj) ||
                !GetNonNegativeFloat(ov, "damage", out damage) ||
                !GetNonNegativeFloat(ov, "impact_damage",
                    out impactDamage) ||
                !GetNonNegativeFloat(ov, "speed_mps", out speed) ||
                !GetNonNegativeFloat(ov, "life_s", out life))
            {
                refusal = "overload recipe malformed";
                return false;
            }
            rec.HasOverload = true;
            rec.Proj = proj;
            rec.Damage = damage;
            rec.ImpactDamage = impactDamage;
            rec.SpeedMps = speed;
            rec.LifeS = life;
            JToken tintToken = ov["tint"];
            if (tintToken != null &&
                tintToken.Type != JTokenType.Null)
            {
                Vector3 tint;
                if (!GetPosArray(tintToken, out tint))
                {
                    refusal = "tint is not 3 numbers";
                    return false;
                }
                rec.HasTint = true;
                rec.Tint = new Color(tint.x, tint.y, tint.z, 1f);
            }
            string clip;
            if (!GetNullableString(ov, "clip", out clip))
            {
                refusal = "clip is not a string or null";
                return false;
            }
            rec.Clip = clip;
            JToken clipsToken = ov["clips"];
            if (clipsToken != null &&
                clipsToken.Type != JTokenType.Null)
            {
                JArray clipsArr = clipsToken as JArray;
                bool clipsOk = clipsArr != null &&
                    clipsArr.Count == waitCount;
                string[] clipVals = clipsOk
                    ? new string[clipsArr.Count] : null;
                if (clipsOk)
                {
                    for (int k = 0; k < clipsArr.Count; k++)
                    {
                        JToken ct = clipsArr[k];
                        if (ct.Type == JTokenType.Null)
                            clipVals[k] = null;
                        else if (ct.Type == JTokenType.String)
                            clipVals[k] = (string)ct;
                        else { clipsOk = false; break; }
                    }
                }
                if (!clipsOk)
                {
                    refusal = "clips is not a string/null " +
                        "array aligned with waits";
                    return false;
                }
                rec.Clips = clipVals;
            }
            JToken visualToken = ov["visual"];
            if (visualToken != null &&
                visualToken.Type != JTokenType.Null)
            {
                JObject vis = visualToken as JObject;
                string kind = vis == null
                    ? null : GetString(vis, "kind");
                float diameter = 0f, alpha, spin;
                bool saturate, hideStock;
                Vector3 vcolor;
                string sizeField = kind == "bolt"
                    ? "length_m" : "diameter_m";
                bool sizedKind = kind == "bolt" ||
                    kind == "planar_ring" || kind == "bitmap";
                if (vis == null ||
                    (kind != "planar_ring" && kind != "bolt" &&
                     kind != "model" && kind != "bitmap" &&
                     kind != "plasma") ||
                    (sizedKind &&
                     (!GetNonNegativeFloat(vis, sizeField,
                         out diameter) ||
                      diameter <= 0f || diameter > 5f)) ||
                    !GetNonNegativeFloat(vis, "alpha", out alpha) ||
                    alpha > 1f ||
                    !GetPosArray(vis["color"], out vcolor) ||
                    !GetBool(vis, "saturate", out saturate) ||
                    !GetBool(vis, "hide_stock_mesh", out hideStock) ||
                    !GetNonNegativeFloat(vis, "spin_deg_s", out spin))
                {
                    refusal = "visual recipe malformed";
                    return false;
                }
                rec.HasVisual = true;
                rec.VisualKind = kind;
                if (kind == "bolt")
                    rec.VisualLengthM = diameter;
                else
                    rec.VisualDiameterM = diameter;
                rec.VisualAlpha = alpha;
                rec.VisualColor = new Color(vcolor.x, vcolor.y,
                    vcolor.z, 1f);
                rec.VisualSaturate = saturate;
                rec.VisualSpinDegS = spin;
                rec.VisualHideStockMesh = hideStock;
                rec.VisualMeshKey = GetString(vis, "mesh_key");
                float visLightRange;
                if (GetNonNegativeFloat(vis, "light_range_m",
                        out visLightRange) && visLightRange > 0f)
                    rec.LightRangeM = visLightRange;
            }
            JToken homingToken = ov["homing"];
            if (homingToken != null &&
                homingToken.Type != JTokenType.Null)
            {
                float homing;
                if (!GetNonNegativeFloat(ov, "homing", out homing))
                {
                    refusal = "homing malformed";
                    return false;
                }
                rec.HasHoming = true;
                rec.Homing = homing;
            }
            return true;
        }

        private static bool TryParseBotMelee(JObject rec,
            bool unarmed, int index, out BotMeleeRecord melee,
            out string refusal)
        {
            melee = null;
            refusal = null;
            JToken token = rec["melee"];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            JObject obj = token as JObject;
            string where = "bot_weapons[" + index + "] melee";
            if (obj == null)
            {
                refusal = where + " is not an object or null";
                return false;
            }
            var m = new BotMeleeRecord();
            JArray attacks = obj["attacks"] as JArray;
            JArray damage = obj["damage"] as JArray;
            JArray latency = obj["latency_s"] as JArray;
            JArray cycles = obj["swing_cycle_s"] as JArray;
            JArray swingSounds = obj["swing_sounds"] as JArray;
            JArray recoilSounds = obj["recoil_sounds"] as JArray;
            JArray hitClips = obj["hit_sound_clips"] as JArray;
            bool claimedActive;
            if (attacks == null || attacks.Count != 2 ||
                damage == null || damage.Count != 2 ||
                latency == null || latency.Count != 2 ||
                cycles == null || cycles.Count != 2 ||
                swingSounds == null || swingSounds.Count != 2 ||
                recoilSounds == null || recoilSounds.Count != 2 ||
                hitClips == null || hitClips.Count != 2 ||
                !GetNonNegativeFloat(obj, "size_m", out m.SizeM) ||
                m.SizeM <= 0f ||
                !GetNonNegativeFloat(obj, "range_gap_m",
                    out m.RangeGapM) ||
                m.RangeGapM <= 0f ||
                !GetBool(obj, "consumer_active",
                    out claimedActive))
            {
                refusal = where + " malformed pairs/size/range";
                return false;
            }
            for (int a = 0; a < 2; a++)
            {
                if (attacks[a].Type != JTokenType.Boolean)
                {
                    refusal = where + " attacks[" + a +
                        "] is not a boolean";
                    return false;
                }
                m.Attacks[a] = (bool)attacks[a];
                float dmg, lat;
                if (!TokenNonNegativeFloat(damage[a], out dmg) ||
                    !TokenNonNegativeFloat(latency[a], out lat))
                {
                    refusal = where + " damage/latency[" + a +
                        "] malformed";
                    return false;
                }
                m.Damage[a] = dmg;
                m.LatencyS[a] = lat;
                if (cycles[a].Type == JTokenType.Null)
                {
                    m.SwingCycleS[a] = 0f;
                }
                else
                {
                    float cyc;
                    if (!TokenNonNegativeFloat(cycles[a],
                            out cyc) || cyc <= 0f || cyc > 60f)
                    {
                        refusal = where + " swing_cycle_s[" + a +
                            "] malformed";
                        return false;
                    }
                    m.SwingCycleS[a] = cyc;
                }
                if (!TryParseMeleeSound(swingSounds[a],
                        out m.SwingSounds[a]) ||
                    !TryParseMeleeSound(recoilSounds[a],
                        out m.RecoilSounds[a]))
                {
                    refusal = where + " swing/recoil sound[" + a +
                        "] malformed";
                    return false;
                }
                if (hitClips[a].Type == JTokenType.Null)
                    m.HitSoundClips[a] = null;
                else if (hitClips[a].Type == JTokenType.String &&
                    !string.IsNullOrEmpty((string)hitClips[a]))
                    m.HitSoundClips[a] = (string)hitClips[a];
                else
                {
                    refusal = where + " hit_sound_clips[" + a +
                        "] malformed";
                    return false;
                }
            }
            if (!m.Attacks[0] && !m.Attacks[1])
            {
                refusal = where + " has no attack flag";
                return false;
            }
            JToken burstToken = obj["burst"];
            if (burstToken != null &&
                burstToken.Type != JTokenType.Null)
            {
                JObject b = burstToken as JObject;
                if (b == null)
                {
                    refusal = where + " burst is not an object";
                    return false;
                }
                var burst = new BotMeleeBurstRecord();
                burst.Trigger = GetString(b, "trigger");
                burst.Weapon = GetString(b, "weapon");
                bool pageMissing, burstActive;
                int attackNum;
                if (!GetNullableInt(b, "attack_num",
                        out attackNum) ||
                    !GetBool(b, "weapon_page_missing",
                        out pageMissing) ||
                    !GetBool(b, "consumer_active",
                        out burstActive) ||
                    (burst.Trigger != "attack_frame" &&
                        burst.Trigger != "melee_hit") ||
                    string.IsNullOrEmpty(burst.Weapon) ||
                    attackNum < -1 || attackNum > 1)
                {
                    refusal = where + " burst header malformed";
                    return false;
                }
                burst.AttackNum = attackNum;
                burst.WeaponPageMissing = pageMissing;
                burst.ConsumerActive = burstActive;
                if (pageMissing)
                {
                    // No weapon page in either hog (Creeper):
                    // census only, never invented numbers.
                    if (burstActive)
                    {
                        refusal = where + " burst claims active "
                            + "with no weapon page";
                        return false;
                    }
                }
                else
                {
                    string explodeImage, soundName, soundClip;
                    float ringR, ringT, impactR, impactT;
                    float impactPlayer, impactGeneric, force;
                    float lightRange;
                    JArray lightColor = b["light_color"] as JArray;
                    if (!burstActive ||
                        !GetNullableString(b, "explode_image",
                            out explodeImage) ||
                        !GetNonNegativeFloat(b, "ring_radius_m",
                            out ringR) ||
                        !GetNonNegativeFloat(b, "ring_time_s",
                            out ringT) ||
                        !GetNonNegativeFloat(b, "impact_radius_m",
                            out impactR) ||
                        !GetNonNegativeFloat(b, "impact_time_s",
                            out impactT) ||
                        !GetNonNegativeFloat(b,
                            "impact_player_damage",
                            out impactPlayer) ||
                        !GetNonNegativeFloat(b,
                            "impact_generic_damage",
                            out impactGeneric) ||
                        !GetFloat(b, "impact_force", out force) ||
                        !GetNonNegativeFloat(b, "light_range_m",
                            out lightRange) ||
                        lightColor == null ||
                        lightColor.Count != 3 ||
                        !GetNullableString(b, "sound_name",
                            out soundName) ||
                        !GetNullableString(b, "sound_clip",
                            out soundClip))
                    {
                        refusal = where + " burst recipe "
                            + "malformed";
                        return false;
                    }
                    float[] rgb = new float[3];
                    for (int c = 0; c < 3; c++)
                    {
                        if (!TokenNonNegativeFloat(lightColor[c],
                                out rgb[c]) || rgb[c] > 1f)
                        {
                            refusal = where + " burst "
                                + "light_color malformed";
                            return false;
                        }
                    }
                    float soundVolume;
                    JToken volToken = b["sound_volume"];
                    if (volToken == null ||
                        volToken.Type == JTokenType.Null)
                        soundVolume = 1f;
                    else if (!TokenNonNegativeFloat(volToken,
                            out soundVolume))
                    {
                        refusal = where + " burst sound_volume "
                            + "malformed";
                        return false;
                    }
                    burst.ExplodeImage = explodeImage;
                    burst.RingRadiusM = ringR;
                    burst.RingTimeS = ringT;
                    burst.ImpactRadiusM = impactR;
                    burst.ImpactTimeS = impactT;
                    burst.ImpactPlayerDamage = impactPlayer;
                    burst.ImpactGenericDamage = impactGeneric;
                    burst.ImpactForce = force;
                    burst.LightColor = new Color(rgb[0], rgb[1],
                        rgb[2], 1f);
                    burst.LightRangeM = lightRange;
                    burst.Sound = new BotMeleeSoundRecord
                    {
                        Name = soundName,
                        Clip = soundClip,
                        Volume = soundVolume,
                    };
                }
                m.Burst = burst;
            }
            bool derivable = unarmed ||
                (m.Burst != null && m.Burst.ConsumerActive);
            if (claimedActive != derivable)
            {
                refusal = where + " consumer_active " +
                    claimedActive + " disagrees with its fields ("
                    + derivable + ")";
                return false;
            }
            m.ConsumerActive = derivable;
            melee = m;
            return true;
        }

        private static bool TokenNonNegativeFloat(JToken token,
            out float value)
        {
            value = 0f;
            if (token == null ||
                (token.Type != JTokenType.Integer &&
                    token.Type != JTokenType.Float))
                return false;
            double v = (double)token;
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0.0)
                return false;
            value = (float)v;
            return true;
        }

        private static bool TryParseMeleeSound(JToken token,
            out BotMeleeSoundRecord rec)
        {
            rec = null;
            JObject obj = token as JObject;
            if (obj == null)
                return false;
            string name, clip;
            if (!GetNullableString(obj, "name", out name) ||
                !GetNullableString(obj, "clip", out clip))
                return false;
            float volume = 1f;
            JToken volToken = obj["volume"];
            if (volToken != null &&
                volToken.Type != JTokenType.Null &&
                !TokenNonNegativeFloat(volToken, out volume))
                return false;
            rec = new BotMeleeSoundRecord
            {
                Name = name, Clip = clip, Volume = volume,
            };
            return true;
        }

        private static bool TryParseSoundRecord(JToken token,
            string slot, bool hook, string where,
            out SoundRecord rec, out string refusal)
        {
            rec = null;
            refusal = null;
            if (token == null || token.Type == JTokenType.Null)
                return true;
            JObject obj = token as JObject;
            string name, clip;
            bool clipStaged, active;
            if (obj == null ||
                GetString(obj, "slot") != slot ||
                string.IsNullOrEmpty(GetString(obj, "name")) ||
                !GetNullableString(obj, "clip", out clip) ||
                !GetBool(obj, "clip_staged", out clipStaged) ||
                !GetBool(obj, "consumer_active", out active))
            {
                refusal = where + " sounds." + slot +
                    " malformed record";
                return false;
            }
            name = GetString(obj, "name");
            rec = new SoundRecord
            {
                Slot = slot,
                Name = name,
                Clip = clip,
                ClipStaged = clipStaged,
                ConsumerActive = active,
            };
            JToken pageToken = obj["sound_page"];
            if (pageToken != null &&
                pageToken.Type != JTokenType.Null)
            {
                JObject page = pageToken as JObject;
                bool looped;
                float minDistM, maxDistM, importVolume;
                string file = page != null
                    ? GetString(page, "file") : null;
                if (page == null ||
                    GetString(page, "name") != name ||
                    !IsBareFileName(file) ||
                    !GetBool(page, "looped", out looped) ||
                    !GetNonNegativeFloat(page, "min_dist_m",
                        out minDistM) ||
                    !GetNonNegativeFloat(page, "max_dist_m",
                        out maxDistM) ||
                    maxDistM < minDistM ||
                    !GetNonNegativeFloat(page, "import_volume",
                        out importVolume))
                {
                    refusal = where + " sounds." + slot +
                        " malformed sound_page";
                    return false;
                }
                string stem = file;
                if (stem.ToLowerInvariant().EndsWith(".wav"))
                    stem = stem.Substring(0, stem.Length - 4);
                if (clip != stem)
                {
                    refusal = where + " sounds." + slot +
                        " clip '" + (clip ?? "<null>") +
                        "' is not the sound-page wav stem '" +
                        stem + "'";
                    return false;
                }
                rec.HasSoundPage = true;
                rec.SoundFile = file;
                rec.Looped = looped;
                rec.MinDistM = minDistM;
                rec.MaxDistM = maxDistM;
                rec.ImportVolume = importVolume;
            }
            else if (clip != null || clipStaged)
            {
                refusal = where + " sounds." + slot +
                    " claims a clip with no sound page";
                return false;
            }
            bool derivable = hook && rec.HasSoundPage &&
                clipStaged && !string.IsNullOrEmpty(clip);
            if (active != derivable)
            {
                refusal = where + " sounds." + slot +
                    " consumer_active " + active +
                    " disagrees with its fields (" +
                    derivable + ")";
                return false;
            }
            return true;
        }

        private static bool ParseGoals(JObject root, SidecarData data,
            out string refusal)
        {
            refusal = null;
            JToken token = root["goals"];
            if (token == null)
                return true;
            JArray goals = token as JArray;
            if (goals == null)
            {
                refusal = "goals is not an array";
                return false;
            }
            // Rescue-chain actor route (Dec 17 2026 regression
            // fix): a goal the converter marked
            // rescue_chain_route is completed/enabled by the
            // RescueChain scripted actor (found-prisoner
            // interval check, loading timer), which no Dallas
            // proximity route can observe. That claim is a
            // real completion route ONLY when this sidecar
            // carries a rescue_chain record naming the goal
            // title in its goals map; a bare flag with no
            // record (or a title the record does not name)
            // is a consumer_active lie and refuses whole,
            // like every other route claim.
            var rescueTitles = new HashSet<string>();
            JObject rescueChain = root["rescue_chain"] as JObject;
            JObject rescueGoals = rescueChain == null ? null
                : rescueChain["goals"] as JObject;
            if (rescueGoals != null)
                foreach (JProperty prop in rescueGoals.Properties())
                {
                    string title = prop.Value != null &&
                        prop.Value.Type == JTokenType.String
                        ? (string)prop.Value : null;
                    if (!string.IsNullOrEmpty(title))
                        rescueTitles.Add(title);
                }
            // Lightning-chain actor route (Dec 18 2026 L3
            // antennas): same discipline as rescue -- the
            // route counts only when a lightning_chain
            // record names the goal title.
            var lightningTitles = new HashSet<string>();
            JObject lightningChain =
                root["lightning_chain"] as JObject;
            string lightningGoal = lightningChain == null
                ? null
                : (lightningChain["goal_title"] != null &&
                   lightningChain["goal_title"].Type ==
                       JTokenType.String
                   ? (string)lightningChain["goal_title"]
                   : null);
            if (!string.IsNullOrEmpty(lightningGoal))
                lightningTitles.Add(lightningGoal);
            // Script-state goal route (Dec 21 2026 L3
            // completion): counts only when an active Dallas
            // aGoalCompleted op names the goal title.
            var scriptStateTitles = new HashSet<string>();
            JObject ssSection = root["script_state"] as JObject;
            JArray ssActions = ssSection == null ? null
                : ssSection["actions"] as JArray;
            if (ssActions != null)
                foreach (JToken tok in ssActions)
                {
                    JObject act = tok as JObject;
                    if (act == null ||
                        GetString(act, "op") != "goal_complete")
                        continue;
                    bool actActive;
                    if (!GetBool(act, "consumer_active",
                            out actActive) || !actActive)
                        continue;
                    JObject actExtra = act["extra"] as JObject;
                    string gname = actExtra == null ? null
                        : GetString(actExtra, "goal_name");
                    if (!string.IsNullOrEmpty(gname))
                        scriptStateTitles.Add(gname);
                }
            var seen = new HashSet<int>();
            for (int i = 0; i < goals.Count; i++)
            {
                JObject rec = goals[i] as JObject;
                int index, priority, flags;
                bool secondary, enabled, active;
                string itemName, description, completion, compMode;
                if (rec == null ||
                    !GetInt(rec, "index", out index) || index < 0 ||
                    !seen.Add(index) ||
                    string.IsNullOrEmpty(GetString(rec, "title")) ||
                    !GetInt(rec, "priority", out priority) ||
                    !GetInt(rec, "flags", out flags) ||
                    !GetBool(rec, "secondary", out secondary) ||
                    !GetBool(rec, "enabled", out enabled) ||
                    !GetBool(rec, "consumer_active", out active) ||
                    !GetNullableString(rec, "item_name",
                        out itemName) ||
                    !GetNullableString(rec, "description",
                        out description) ||
                    !GetNullableString(rec, "completion_message",
                        out completion) ||
                    !GetNullableString(rec, "comp_mode",
                        out compMode))
                {
                    refusal = "goals[" + i + "] malformed record";
                    return false;
                }
                var goal = new GoalRecord
                {
                    Index = index,
                    Title = GetString(rec, "title"),
                    ItemName = itemName,
                    Description = description,
                    CompletionMessage = completion,
                    Priority = priority,
                    Flags = flags,
                    Secondary = secondary,
                    Enabled = enabled,
                    CompMode = compMode,
                    ConsumerActive = active,
                };
                JArray aliasArr = rec["aliases"] as JArray;
                if (aliasArr != null)
                {
                    for (int ai = 0; ai < aliasArr.Count; ai++)
                    {
                        if (aliasArr[ai] != null &&
                            aliasArr[ai].Type == JTokenType.String)
                        {
                            string al = (string)aliasArr[ai];
                            if (!string.IsNullOrEmpty(al))
                                goal.Aliases.Add(al);
                        }
                    }
                }
                JArray items = rec["items"] as JArray;
                if (items == null)
                {
                    refusal = "goals[" + i + "] items is not an array";
                    return false;
                }
                for (int j = 0; j < items.Count; j++)
                {
                    JObject item = items[j] as JObject;
                    int handle;
                    string name;
                    if (item == null ||
                        string.IsNullOrEmpty(
                            GetString(item, "type")) ||
                        !GetInt(item, "handle", out handle) ||
                        !GetNullableString(item, "name", out name))
                    {
                        refusal = "goals[" + i + "] items[" + j +
                            "] malformed";
                        return false;
                    }
                    var itemRec = new GoalItemRecord
                    {
                        Type = GetString(item, "type"),
                        Handle = handle,
                        Name = name,
                    };
                    Vector3 pos, centre, extents;
                    if (GetPosArray(item["pos"], out pos))
                    {
                        itemRec.Pos = pos;
                        itemRec.HasPos = true;
                    }
                    if (GetPosArray(item["centre"], out centre) &&
                        GetPosArray(item["extents"], out extents))
                    {
                        itemRec.Centre = centre;
                        itemRec.Extents = extents;
                        itemRec.HasBounds = true;
                    }
                    bool itemOutdoor;
                    if (item["outdoor"] != null &&
                        GetBool(item, "outdoor", out itemOutdoor))
                        itemRec.Outdoor = itemOutdoor;
                    int itemSeg;
                    if (item["segnum"] != null &&
                        item["segnum"].Type != JTokenType.Null &&
                        GetInt(item, "segnum", out itemSeg) &&
                        itemSeg >= 0 && itemSeg < data.SegmentCount)
                        itemRec.Segnum = itemSeg;
                    goal.Items.Add(itemRec);
                }
                string eventRefusal;
                if (!ParseGoalEvents(rec, "completion_events",
                        goal.CompletionEvents, out eventRefusal) ||
                    !ParseGoalEvents(rec, "enable_events",
                        goal.EnableEvents, out eventRefusal) ||
                    !ParseGoalEvents(rec, "fail_events",
                        goal.FailEvents, out eventRefusal))
                {
                    refusal = "goals[" + i + "] " + eventRefusal;
                    return false;
                }
                bool failOnlyFlag;
                goal.FailOnly = GetBool(rec, "fail_only",
                    out failOnlyFlag) && failOnlyFlag;
                bool rescueRoute = false;
                if (rec["rescue_chain_route"] != null &&
                    !GetBool(rec, "rescue_chain_route",
                        out rescueRoute))
                {
                    refusal = "goals[" + i +
                        "] rescue_chain_route is not a bool";
                    return false;
                }
                if (rescueRoute &&
                    !rescueTitles.Contains(goal.Title))
                {
                    refusal = "goals[" + i +
                        "] rescue_chain_route without a " +
                        "rescue_chain record naming the goal";
                    return false;
                }
                goal.RescueChainRoute = rescueRoute;
                bool lightningRoute = false;
                if (rec["lightning_chain_route"] != null &&
                    !GetBool(rec, "lightning_chain_route",
                        out lightningRoute))
                {
                    refusal = "goals[" + i +
                        "] lightning_chain_route is not a bool";
                    return false;
                }
                if (lightningRoute &&
                    !lightningTitles.Contains(goal.Title))
                {
                    refusal = "goals[" + i +
                        "] lightning_chain_route without a " +
                        "lightning_chain record naming the goal";
                    return false;
                }
                goal.LightningChainRoute = lightningRoute;
                bool scriptStateRoute = false;
                if (rec["script_state_route"] != null &&
                    !GetBool(rec, "script_state_route",
                        out scriptStateRoute))
                {
                    refusal = "goals[" + i +
                        "] script_state_route is not a bool";
                    return false;
                }
                if (scriptStateRoute &&
                    !scriptStateTitles.Contains(goal.Title))
                {
                    refusal = "goals[" + i +
                        "] script_state_route without an " +
                        "active goal_complete op naming the goal";
                    return false;
                }
                if (active)
                {
                    bool dallasRoute = false;
                    foreach (GoalEventRecord ev in
                            goal.CompletionEvents)
                        foreach (string route in ev.Routes)
                            if (route != "none")
                                dallasRoute = true;
                    bool itemRoute = goal.Items.Count > 0 &&
                        (compMode == "enter" ||
                         compMode == "destroy" ||
                         compMode == "player_weapon" ||
                         compMode == "player" ||
                         compMode == "activate");
                    if (itemRoute)
                        foreach (GoalItemRecord item in goal.Items)
                            if (!item.HasPos)
                                itemRoute = false;
                    bool failRoute = goal.FailOnly &&
                        goal.FailEvents.Count > 0;
                    if (!dallasRoute && !itemRoute &&
                        !rescueRoute && !lightningRoute &&
                        !scriptStateRoute && !failRoute)
                    {
                        refusal = "goals[" + i +
                            "] consumer_active without a completion " +
                            "route";
                        return false;
                    }
                }
                data.Goals.Add(goal);
            }
            return true;
        }

        // script_state deep validation (Wave 3): additive
        // section; absent = empty list (older sidecars).
        // consumer_active / physical_active are re-derived from
        // each record's own fields exactly as the converter
        // derived them (converters/d3_script_state.py); a lie
        // refuses the whole sidecar.
        private static readonly HashSet<string> kScriptStateOps =
            new HashSet<string>
            {
                "ghost", "hide", "destroy", "delete", "kill",
                "invulnerable", "vulnerable", "set_shields",
                "apply_damage", "cloak", "uncloak", "save_handle",
                "set_movement_type", "gravity_enable",
                "priest_init", "priest_enter",
                "priest_exit", "priest_room_change",
                "var_set", "var_inc", "var_dec", "var_add",
                "var_sub", "flag_set",
                "mission_flag_set", "mission_level_flag_set",
                "mission_secret_flag_set",
                "level_timer", "object_timer", "cancel_timer",
                "timer_show",
                "ai_power", "ai_team", "ai_max_speed", "ai_fov",
                "ai_flags", "ai_follow_path",
                "ai_follow_path_simple", "ai_goto_room",
                "ai_goto_object", "ai_pick_up_object",
                "ai_land_on_object", "ai_circle_distance",
                "ai_clear_goal",
                "inv_add", "inv_add_named", "inv_remove",
                "clipboard_store", "clipboard_move",
                "fade_move_player", "attach",
                "attach_existing", "detach", "give_key",
                "give_invisible_key",
                "door_lock", "door_activate", "door_set_pos",
                "door_stop", "play_anim",
                "portal_break_glass", "portal_render_set",
                "portal_blockage_set", "room_damage",
                "obj_fire_weapon", "ai_goto_room",
                "portal_render_toggle", "room_fuelcen",
                "obj_on_fire", "monitor_texture",
                "play_object_sound", "play_2d_sound",
                "play_2d_obj_sound", "play_streaming_sound",
                "play_streaming_obj_sound", "stop_object_sound",
                "volume_object_sound",
                "music_region", "music_region_all",
                "goal_complete", "goal_enable", "goal_fail",
                "goal_item_complete",
                "fail_level", "matcen_state", "matcen_enable",
                "spew_on", "spew_off", "ai_set_target",
                "end_level",
                "hud_message", "hud_message_i",
                "hud_message_obj", "hud_message_obj_f",
                "hud_message_f", "hud_message_colored",
                "hud_message_colored_obj", "cinematic",
                "spark", "lightning", "lightning_gunpoints",
                "matcen_enable", "matcen_state",
                "reactor_display_init", "reactor_display_update",
                "game_message",
                // Dec 26 2026 room/misc class.
                "face_texture", "room_fog_set",
                "room_fog_change", "room_fog_state",
                "room_fog_toggle", "room_lighting_pulse",
                "obj_lighting_dist", "obj_lighting_color",
                "room_wind", "set_waypoint", "viewer_shake",
                "shake_area", "destroy_robots_init",
                "destroy_robots_spare",
                "destroy_robots_spare_type",
                "destroy_robots_end",
            };
        private static readonly HashSet<string> kPhysicalOps =
            new HashSet<string>
            {
                "ghost", "hide", "uncloak", "cloak", "set_shields",
                "door_lock", "door_activate",
                "ai_power", "ai_max_speed", "ai_fov",
                // Dec 28 bundle5: ai_team/ai_flags physical
                // consumer (D3AiFlags), narrowed below to
                // bindable robots + implemented bits.
                "ai_team", "ai_flags",
                // Dec 28 bundle6 attach-existing parenting.
                "attach_existing",
                // Dec 30 Wave C attach family consumers.
                "attach", "detach", "ai_pick_up_object",
                "ai_land_on_object", "ai_circle_distance",
                "ai_clear_goal",
                "inv_add", "inv_add_named", "inv_remove",
                "give_key", "give_invisible_key",
                "var_set", "var_inc", "var_dec", "var_add",
                "var_sub", "flag_set",
                "mission_flag_set", "mission_level_flag_set",
                "mission_secret_flag_set",
                "level_timer", "object_timer", "cancel_timer",
                "save_handle", "vulnerable", "invulnerable",
                "portal_break_glass", "portal_render_set",
                "portal_blockage_set", "room_damage",
                "obj_fire_weapon", "ai_goto_room",
                "portal_render_toggle", "room_fuelcen",
                "obj_on_fire", "monitor_texture",
                "play_anim",
                "play_object_sound", "play_2d_sound",
                "play_2d_obj_sound", "play_streaming_sound",
                "play_streaming_obj_sound", "stop_object_sound",
                "volume_object_sound",
                "goal_complete", "goal_enable", "goal_fail",
                "goal_item_complete",
                "fail_level", "matcen_state", "matcen_enable",
                "spew_on", "spew_off", "end_level",
                "hud_message", "hud_message_i",
                "hud_message_obj", "hud_message_obj_f",
                "hud_message_f", "hud_message_colored",
                "hud_message_colored_obj", "cinematic",
                "spark", "lightning",
                // Dec 24 2026 L4 comb physical ops
                "delete", "ai_follow_path",
                "ai_follow_path_simple", "ai_goto_object",
                "clipboard_store", "clipboard_move",
                "fade_move_player", "door_set_pos", "matcen_enable",
                "matcen_state",
                // Dec 24 flight fix: matcen-spawned bot
                // objective driver (route-gated below).
                "ai_set_target",
                "timer_show", "reactor_display_init",
                "reactor_display_update", "game_message",
                "apply_damage",
                // Dec 26 2026 room/misc class + destroy
                // (narrowed below by sibling/target proof).
                "destroy", "face_texture", "room_fog_set",
                "room_fog_change", "room_fog_state",
                "room_fog_toggle", "room_lighting_pulse",
                "obj_lighting_dist", "obj_lighting_color",
                "room_wind", "set_waypoint", "viewer_shake",
                "shake_area", "destroy_robots_init",
                "destroy_robots_spare",
                "destroy_robots_spare_type",
                "destroy_robots_end",
                // Dec 26 2026 two-track music consumer.
                "music_region", "music_region_all",
                // Dec 26 slice C movement/Priest (narrowed
                // below by BUILDING target proof).
                "gravity_enable", "set_movement_type",
                "priest_init", "priest_enter",
                "priest_exit", "priest_room_change",
            };
        private static readonly HashSet<string> kTargetlessOps =
            new HashSet<string>
            {
                "var_set", "var_inc", "var_dec", "var_add",
                "var_sub", "flag_set",
                "mission_flag_set", "mission_level_flag_set",
                "mission_secret_flag_set", "level_timer",
                "cancel_timer", "timer_show", "give_invisible_key",
                "portal_break_glass", "portal_render_set",
                "portal_blockage_set", "room_damage",
                "play_2d_sound", "play_streaming_sound",
                "music_region", "music_region_all",
                "goal_complete", "goal_enable", "goal_fail",
                "goal_item_complete",
                "fail_level", "matcen_state", "matcen_enable",
                "spew_off", "end_level",
                "hud_message", "hud_message_i",
                "hud_message_obj", "hud_message_obj_f",
                "hud_message_f", "hud_message_colored",
                "hud_message_colored_obj", "cinematic",
                "matcen_enable", "matcen_state",
                "reactor_display_init", "reactor_display_update",
                "game_message",
                // Dec 26 2026 room/misc: room-indexed or
                // player/global by signature.
                "face_texture", "room_fog_set",
                "room_fog_change", "room_fog_state",
                "room_fog_toggle", "room_lighting_pulse",
                "room_wind", "set_waypoint", "viewer_shake",
                "destroy_robots_init", "destroy_robots_end",
                "destroy_robots_spare_type",
                "priest_init", "priest_enter",
                "priest_exit", "priest_room_change",
            };


        private static DelayExprRecord ParseDelayExpr(JObject obj)
        {
            if (obj == null)
                return null;
            string kind = GetString(obj, "kind");
            if (kind == null)
                return null;
            var rec = new DelayExprRecord { Kind = kind };
            float v;
            if (GetFloat(obj, "value", out v))
                rec.Value = v;
            int idx;
            if (GetNullableInt(obj, "index", out idx))
                rec.Index = idx;
            rec.A = ParseDelayExpr(obj["a"] as JObject);
            rec.B = ParseDelayExpr(obj["b"] as JObject);
            return rec;
        }

        private static float[] ParseRgb(JToken token)
        {
            JArray arr = token as JArray;
            if (arr == null || arr.Count != 3)
                return null;
            float[] rgb = new float[3];
            for (int i = 0; i < 3; i++)
            {
                if (arr[i].Type == JTokenType.Null)
                    return null;
                rgb[i] = (float)arr[i];
            }
            return rgb;
        }

        private static bool ParseScriptState(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["script_state"];
            if (token == null)
                return true;
            JObject section = token as JObject;
            JArray actions = section != null
                ? section["actions"] as JArray : null;
            if (actions == null)
            {
                refusal = "script_state is not an object with an " +
                    "actions array";
                return false;
            }
            int skipped = 0;
            for (int i = 0; i < actions.Count; i++)
            {
                JObject rec = actions[i] as JObject;
                string family = rec != null
                    ? GetString(rec, "family") : null;
                string op = rec != null ? GetString(rec, "op") : null;
                string fn = rec != null ? GetString(rec, "fn") : null;
                string route = rec != null
                    ? GetString(rec, "route") : null;
                int index, timerId, script, rootScript;
                bool guardSupported, active, physical;
                if (rec == null ||
                    string.IsNullOrEmpty(family) ||
                    op == null || !kScriptStateOps.Contains(op) ||
                    string.IsNullOrEmpty(fn) ||
                    route == null ||
                    !GetNullableInt(rec, "index", out index) ||
                    !GetNullableInt(rec, "timer_id", out timerId) ||
                    !GetInt(rec, "script", out script) ||
                    !GetInt(rec, "root_script", out rootScript) ||
                    !GetBool(rec, "guard_supported",
                        out guardSupported) ||
                    !GetBool(rec, "consumer_active", out active) ||
                    !GetBool(rec, "physical_active", out physical))
                {
                    Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                        "] malformed record"));
                    skipped++; continue;
                }
                var action = new ScriptStateActionRecord
                {
                    Family = family,
                    Op = op,
                    Fn = fn,
                    Args = GetString(rec, "args"),
                    Index = index,
                    TimerId = timerId,
                    Script = script,
                    RootScript = rootScript,
                    Route = route,
                    GuardSupported = guardSupported,
                    ConsumerActive = active,
                    PhysicalActive = physical,
                    AtS = -1f,
                    TargetKind = "none",
                    TargetSlot = -1,
                };
                var numbersArr = rec["numbers"] as JArray;
                if (numbersArr != null)
                {
                    action.Numbers =
                        new float[numbersArr.Count];
                    for (int ni = 0; ni < numbersArr.Count; ni++)
                        action.Numbers[ni] =
                            numbersArr[ni].Type ==
                                JTokenType.Null
                            ? float.NaN
                            : (float)numbersArr[ni];
                }
                float value;
                if (GetFloat(rec, "value", out value))
                {
                    action.Value = value;
                    action.HasValue = true;
                }
                float delay;
                if (GetFloat(rec, "delay_s", out delay))
                    action.DelayS = delay;
                float atS;
                if (GetFloat(rec, "at_s", out atS))
                    action.AtS = atS;
                string rootName;
                if (GetNullableString(rec, "root_name",
                        out rootName))
                    action.RootName = rootName;
                Vector3 rootPos;
                if (GetPosArray(rec["root_pos"], out rootPos))
                {
                    action.RootPos = rootPos;
                    action.HasRootPos = true;
                }
                string rootEvent, rootType;
                if (GetNullableString(rec, "root_event",
                        out rootEvent))
                    action.RootEvent = rootEvent;
                if (GetNullableString(rec, "root_type",
                        out rootType))
                    action.RootType = rootType;
                float rootRadius;
                if (GetFloat(rec, "root_radius", out rootRadius))
                    action.RootRadius = rootRadius;
                JObject target = rec["target"] as JObject;
                if (target == null)
                {
                    Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                        "] target missing"));
                    skipped++; continue;
                }
                action.TargetKind = GetString(target, "kind") ??
                    "none";
                string targetName, targetType;
                if (!GetNullableString(target, "name",
                        out targetName) ||
                    !GetNullableString(target, "type",
                        out targetType))
                {
                    Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                        "] target malformed"));
                    skipped++; continue;
                }
                action.TargetName = targetName;
                action.TargetType = targetType;
                // Target generic name (Dec 22 2026 cartridge/
                // thief slice): target.gname is the D3 generic
                // identity (superthief, Data Cartridge, ...).
                // It was never parsed -- only extra.target_gname
                // (play_anim carrier) populated TargetGname, so
                // ScriptState identity binding for ghost/cloak/
                // clipboard targets always saw null and fell
                // back to nearest-at-placed-pos, which misses a
                // roamed ghosted thief. extra.target_gname
                // below still overrides for play_anim.
                string targetGname0;
                if (GetNullableString(target, "gname",
                        out targetGname0))
                    action.TargetGname = targetGname0;
                Vector3 targetPos;
                if (GetPosArray(target["pos"], out targetPos))
                {
                    action.TargetPos = targetPos;
                    action.HasTargetPos = true;
                }
                int slot;
                if (GetNullableInt(target, "slot", out slot))
                    action.TargetSlot = slot;
                JObject extra = rec["extra"] as JObject;
                if (extra != null)
                {
                    string pathName, roomName;
                    if (GetNullableString(extra, "path_name",
                            out pathName))
                        action.PathName = pathName;
                    if (GetNullableString(extra, "room_name",
                            out roomName))
                        action.RoomName = roomName;
                    string chainId;
                    if (GetNullableString(extra, "chain_id",
                            out chainId))
                        action.ChainId = chainId;
                    int extraPortal, extraRoomNum;
                    if (GetNullableInt(extra, "portal",
                            out extraPortal))
                        action.Portal = extraPortal;
                    if (GetNullableInt(extra, "room_num",
                            out extraRoomNum))
                        action.RoomNum = extraRoomNum;
                    string targetGname, animCarrier;
                    // Dec 30: GetNullableString returns
                    // true with null when the field is
                    // ABSENT, so this override clobbered
                    // target.gname (Tugship) with null on
                    // every action without
                    // extra.target_gname -- EnsureScripted
                    // Actor saw TugShip () with no graft
                    // model and the tug never existed
                    // (E3D99DB1 flight, log L14767).
                    // Override only on a real value;
                    // play_anim carrier still wins.
                    if (GetNullableString(extra, "target_gname",
                            out targetGname))
                        action.TargetGname =
                            MergeTargetGname(
                                action.TargetGname,
                                targetGname);
                    if (GetNullableString(extra, "anim_carrier",
                            out animCarrier))
                        action.AnimCarrier = animCarrier;
                    float animStart, animEnd, animTime, animFlags;
                    if (GetFloat(extra, "anim_start", out animStart))
                        action.AnimStart = animStart;
                    if (GetFloat(extra, "anim_end", out animEnd))
                        action.AnimEnd = animEnd;
                    if (GetFloat(extra, "anim_time_s", out animTime))
                        action.AnimTimeS = animTime;
                    if (GetFloat(extra, "anim_flags", out animFlags))
                        action.AnimFlags = animFlags;
                    int animMovingSm;
                    if (GetNullableInt(extra, "anim_moving_sm",
                            out animMovingSm))
                        action.AnimMovingSm = animMovingSm;
                    int handlerTimerId, matcenIndex;
                    if (GetNullableInt(extra, "handler_timer_id",
                            out handlerTimerId))
                        action.HandlerTimerId = handlerTimerId;
                    string handlerKind, matcenName;
                    if (GetNullableString(extra, "handler_kind",
                            out handlerKind))
                        action.HandlerKind = handlerKind;
                    if (GetNullableInt(extra, "matcen_index",
                            out matcenIndex))
                        action.MatcenIndex = matcenIndex;
                    if (GetNullableString(extra, "matcen_name",
                            out matcenName))
                        action.MatcenName = matcenName;
                    Vector3 matcenPos;
                    if (GetPosArray(extra["matcen_pos"],
                            out matcenPos))
                    {
                        action.MatcenPos = matcenPos;
                        action.HasMatcenPos = true;
                    }
                    float spewEffect;
                    if (GetFloat(extra, "spew_effect",
                            out spewEffect))
                        action.SpewEffect = spewEffect;
                    int spewHandle;
                    if (GetNullableInt(extra, "spew_handle",
                            out spewHandle))
                        action.SpewHandle = spewHandle;
                    action.DelayExpr = ParseDelayExpr(
                        extra["delay_expr"] as JObject);
                    action.ValueExpr = ParseDelayExpr(
                        extra["value_expr"] as JObject);
                    action.FormatArgValueExpr = ParseDelayExpr(
                        extra["format_arg_value_expr"]
                            as JObject);
                    string soundName, soundClip;
                    if (GetNullableString(extra, "sound_name",
                            out soundName))
                        action.SoundName = soundName;
                    if (GetNullableString(extra, "sound_clip",
                            out soundClip))
                        action.SoundClip = soundClip;
                    bool soundStaged, soundLoop;
                    if (GetBool(extra, "sound_clip_staged",
                            out soundStaged))
                        action.SoundClipStaged = soundStaged;
                    if (GetBool(extra, "sound_loop",
                            out soundLoop))
                        action.SoundLoop = soundLoop;
                    string goalName, messageName;
                    if (GetNullableString(extra, "goal_name",
                            out goalName))
                        action.GoalName = goalName;
                    if (GetNullableString(extra, "message_name",
                            out messageName))
                        action.MessageName = messageName;
                    float keyNum;
                    if (GetFloat(extra, "key_num",
                            out keyNum))
                        action.KeyNum = keyNum;
                    string messageText, formatKind, formatExpr;
                    if (GetNullableString(extra, "message_text",
                            out messageText))
                        action.MessageText = messageText;
                    if (GetNullableString(extra,
                            "format_arg_kind", out formatKind))
                        action.FormatArgKind = formatKind;
                    if (GetNullableString(extra,
                            "format_arg_expr", out formatExpr))
                        action.FormatArgExpr = formatExpr;
                    int formatIndex;
                    if (GetNullableInt(extra,
                            "format_arg_index", out formatIndex))
                        action.FormatArgIndex = formatIndex;
                    float formatValue;
                    if (GetFloat(extra, "format_arg_value",
                            out formatValue))
                    {
                        action.FormatArgValue = formatValue;
                        action.HasFormatArgValue = true;
                    }
                    JArray color = extra["color_rgb"] as JArray;
                    if (color != null && color.Count == 3)
                    {
                        action.ColorRgb = new int[3];
                        for (int ci = 0; ci < 3; ci++)
                        {
                            int cv;
                            action.ColorRgb[ci] =
                                int.TryParse(
                                    color[ci].ToString(),
                                    out cv) ? cv : 0;
                        }
                    }
                    float soundMin, soundMax;
                    if (GetFloat(extra, "sound_min_dist_m",
                            out soundMin))
                        action.SoundMinDistM = soundMin;
                    if (GetFloat(extra, "sound_max_dist_m",
                            out soundMax))
                        action.SoundMaxDistM = soundMax;
                    float fxv;
                    if (GetFloat(extra, "spark_rate", out fxv))
                        action.SparkRate = fxv;
                    if (GetFloat(extra, "spark_duration_s",
                            out fxv))
                        action.SparkDurationS = fxv;
                    string fxSource, fxKind, fxTexture;
                    if (GetNullableString(extra, "source_name",
                            out fxSource))
                        action.FxSourceName = fxSource;
                    if (GetNullableString(extra, "source_kind",
                            out fxKind))
                        action.FxSourceKind = fxKind;
                    if (GetNullableString(extra, "texture_name",
                            out fxTexture))
                        action.FxTextureName = fxTexture;
                    Vector3 fxPos;
                    if (GetPosArray(extra["source_pos"],
                            out fxPos))
                    {
                        action.FxSourcePos = fxPos;
                        action.HasFxSourcePos = true;
                    }
                    int fxSlot;
                    if (GetNullableInt(extra, "source_slot",
                            out fxSlot))
                        action.FxSourceSlot = fxSlot;
                    if (GetFloat(extra, "lifetime_s", out fxv))
                        action.FxLifetimeS = fxv;
                    if (GetFloat(extra, "thickness", out fxv))
                        action.FxThickness = fxv;
                    if (GetFloat(extra, "numtiles", out fxv))
                        action.FxNumTiles = fxv;
                    if (GetFloat(extra, "slidetime_s", out fxv))
                        action.FxSlideS = fxv;
                    if (GetFloat(extra, "timesdrawn", out fxv))
                        action.FxTimesDrawn = fxv;
                    if (GetFloat(extra, "autotile", out fxv))
                        action.FxAutotile = fxv;
                    if (GetFloat(extra, "objective_dps", out fxv))
                        action.ObjectiveDps = fxv;
                    string gmName, gmText;
                    if (GetNullableString(extra,
                            "game_message_name", out gmName))
                        action.GameMessageName = gmName;
                    if (GetNullableString(extra,
                            "game_message_text", out gmText))
                        action.GameMessageText = gmText;
                    // Dec 26 2026 room/misc extra.
                    JArray monFaces = extra["monitor_faces"]
                        as JArray;
                    if (monFaces != null)
                    {
                        var mf = new List<string>();
                        foreach (JToken t in monFaces)
                        {
                            JObject fo = t as JObject;
                            if (fo == null ||
                                fo["room_num"] == null ||
                                fo["room_num"].Type ==
                                    JTokenType.Null ||
                                fo["face"] == null)
                                continue;
                            mf.Add(fo["room_num"].Value<int>()
                                + "|" +
                                fo["face"].Value<int>());
                        }
                        action.MonitorFaces = mf.ToArray();
                    }
                    JArray mcNames = extra["matcen_names"]
                        as JArray;
                    if (mcNames != null)
                    {
                        var mn = new List<string>();
                        foreach (JToken t in mcNames)
                            if (t != null &&
                                t.Type == JTokenType.String)
                                mn.Add(t.Value<string>());
                        action.MatcenNames = mn.ToArray();
                    }
                    float mmv;
                    if (GetFloat(extra,
                            "matcen_max_produced", out mmv))
                        action.MatcenMaxProduced = mmv;
                    if (GetFloat(extra,
                            "matcen_multiplier", out mmv))
                        action.MatcenMultiplier = mmv;
                    if (GetFloat(extra,
                            "matcen_max_alive", out mmv))
                        action.MatcenMaxAlive = mmv;
                    string texName, spareType, bespoke;
                    if (GetNullableString(extra,
                            "texture_name", out texName))
                        action.TextureName = texName;
                    if (GetNullableString(extra,
                            "spare_type", out spareType))
                        action.SpareType = spareType;
                    if (GetNullableString(extra,
                            "bespoke_actor", out bespoke))
                        action.BespokeActor = bespoke;
                    int faceIdx;
                    if (GetNullableInt(extra, "face",
                            out faceIdx))
                        action.Face = faceIdx;
                    bool sib, faceRec;
                    if (GetBool(extra, "sibling_active",
                            out sib))
                        action.SiblingActive = sib;
                    if (GetBool(extra, "face_record",
                            out faceRec))
                        action.FaceRecord = faceRec;
                    JArray bounds = extra["room_bounds"]
                        as JArray;
                    if (bounds != null && bounds.Count == 6)
                    {
                        action.RoomBoundsMin = new Vector3(
                            (float)bounds[0], (float)bounds[1],
                            (float)bounds[2]);
                        action.RoomBoundsMax = new Vector3(
                            (float)bounds[3], (float)bounds[4],
                            (float)bounds[5]);
                        action.HasRoomBounds = true;
                    }
                    action.FogRgb = ParseRgb(extra["fog_rgb"]);
                    action.LightRgb =
                        ParseRgb(extra["light_rgb"]);
                    float rv;
                    if (GetFloat(extra, "fog_depth", out rv))
                        action.FogDepth = rv;
                    if (GetFloat(extra, "fog_time_s", out rv))
                        action.FogTimeS = rv;
                    if (GetFloat(extra, "pulse_time_s",
                            out rv))
                        action.PulseTimeS = rv;
                    Vector3 windVec;
                    if (GetPosArray(extra["wind_vec"],
                            out windVec))
                        action.WindVec = windVec;
                    if (GetFloat(extra, "wind_speed", out rv))
                        action.WindSpeed = rv;
                    if (GetFloat(extra, "wind_time_s", out rv))
                        action.WindTimeS = rv;
                    Vector3 wpPos;
                    if (GetPosArray(extra["waypoint_pos"],
                            out wpPos))
                    {
                        action.WaypointPos = wpPos;
                        action.HasWaypointPos = true;
                    }
                    if (GetFloat(extra, "damage_rate", out rv))
                        action.DamageRate = rv;
                    string attachChild;
                    if (GetNullableString(extra,
                            "attach_child_name",
                            out attachChild))
                        action.AttachChildName = attachChild;
                    if (GetNullableString(extra,
                            "attach_child_gname",
                            out attachChild))
                        action.AttachChildGname = attachChild;
                    Vector3 attachPos;
                    if (GetPosArray(
                            extra["attach_child_pos"],
                            out attachPos))
                    {
                        action.AttachChildPos = attachPos;
                        action.HasAttachChildPos = true;
                    }
                    if (GetNullableString(extra,
                            "attach_gname", out attachChild))
                        action.AttachGname = attachChild;
                    if (GetNullableString(extra,
                            "pickup_object_name",
                            out attachChild))
                        action.PickupObjectName = attachChild;
                    if (GetPosArray(
                            extra["pickup_object_pos"],
                            out attachPos))
                    {
                        action.PickupObjectPos = attachPos;
                        action.HasPickupObjectPos = true;
                    }
                    string fireWpn;
                    if (GetNullableString(extra,
                            "weapon_name", out fireWpn))
                        action.FireWeaponName = fireWpn;
                    if (GetFloat(extra, "shake_dist", out rv))
                        action.ShakeDist = rv;
                }
                string guardGroup;
                if (GetNullableString(rec, "guard_group",
                        out guardGroup))
                    action.GuardGroup = guardGroup;
                string guardText;
                if (GetNullableString(rec, "guard",
                        out guardText))
                    action.GuardText = guardText;
                JArray conds = rec["guard_conditions"] as JArray;
                if (conds == null)
                {
                    Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                        "] guard_conditions not an array"));
                    skipped++; continue;
                }
                for (int j = 0; j < conds.Count; j++)
                {
                    JObject cond = conds[j] as JObject;
                    int condIndex;
                    float condValue;
                    string kind = cond != null
                        ? GetString(cond, "kind") : null;
                    string condOp = cond != null
                        ? GetString(cond, "op") : null;
                    if (cond == null || kind == null ||
                        condOp == null ||
                        !GetInt(cond, "index", out condIndex) ||
                        !GetFloat(cond, "value", out condValue))
                    {
                        Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                            "] guard_conditions[" + j +
                            "] malformed"));
                    skipped++; continue;
                    }
                    var guardCond = new GuardConditionRecord
                    {
                        Kind = kind,
                        Index = condIndex,
                        Op = condOp,
                        Value = condValue,
                        Bounds = GetGuardBounds(cond),
                    };
                    int anyGroup;
                    if (GetNullableInt(cond, "any_group",
                            out anyGroup) && anyGroup > 0)
                        guardCond.AnyGroup = anyGroup;
                    int dnfTerm, condIndex2;
                    if (GetNullableInt(cond, "dnf_term",
                            out dnfTerm) && dnfTerm > 0)
                        guardCond.DnfTerm = dnfTerm;
                    if (GetNullableInt(cond, "index2",
                            out condIndex2))
                        guardCond.Index2 = condIndex2;
                    string condName;
                    if (GetNullableString(cond, "name",
                            out condName))
                        guardCond.Name = condName;
                    float condInit;
                    if (GetFloat(cond, "initial_shields",
                            out condInit))
                        guardCond.InitialShields = condInit;
                    Vector3 condPos;
                    if (GetPosArray(cond["pos"], out condPos))
                    {
                        guardCond.Pos = condPos;
                        guardCond.HasPos = true;
                    }
                    action.GuardConditions.Add(guardCond);
                }
                // Re-derive consumer_active / physical_active
                // exactly as the converter did.
                bool derivableActive = guardSupported &&
                    route != "none" &&
                    (action.AtS >= 0f ||
                     (route == "timer" &&
                      action.HandlerKind != null));
                if (!kTargetlessOps.Contains(op))
                {
                    if (action.TargetKind == "object" &&
                        !action.HasTargetPos)
                        derivableActive = false;
                    else if (action.TargetKind == "none")
                        derivableActive = false;
                }
                if ((op == "var_set" || op == "var_inc" ||
                     op == "var_dec" || op == "var_add" ||
                     op == "var_sub" || op == "flag_set" ||
                     op == "mission_flag_set" ||
                     op == "mission_level_flag_set") && index < 0)
                    derivableActive = false;
                // Dec 27 2026 value_expr mirror: a value-arg op
                // with neither a literal value nor an evaluable
                // expression must not run as a silent 0 (L6
                // Builders timer var15). Old sidecars disagree
                // here and the record is skipped loud, by design.
                if ((op == "var_set" || op == "flag_set" ||
                     op == "mission_flag_set" ||
                     op == "mission_level_flag_set" ||
                     op == "mission_secret_flag_set" ||
                     op == "set_shields" ||
                     op == "apply_damage" ||
                     op == "viewer_shake" ||
                     op == "shake_area") &&
                    !action.HasValue && action.ValueExpr == null)
                    derivableActive = false;
                if ((op == "portal_break_glass" ||
                     op == "portal_render_set") &&
                    (action.Portal < 0 || action.RoomNum < 0))
                    derivableActive = false;
                if ((op == "play_object_sound" ||
                     op == "play_2d_sound" ||
                     op == "play_2d_obj_sound" ||
                     op == "play_streaming_sound" ||
                     op == "play_streaming_obj_sound") &&
                    !action.SoundClipStaged)
                    derivableActive = false;
                if ((op == "music_region" ||
                     op == "music_region_all") && index < 0)
                    derivableActive = false;
                if ((op == "goal_complete" ||
                     op == "goal_enable" ||
                     op == "goal_fail" ||
                     op == "goal_item_complete") &&
                    string.IsNullOrEmpty(action.GoalName))
                    derivableActive = false;
                if ((op == "matcen_state" ||
                     op == "matcen_enable") &&
                    (string.IsNullOrEmpty(action.MatcenName) ||
                     !action.HasMatcenPos))
                    derivableActive = false;
                // Script HUD (Dec 23 2026): converter marks a
                // hud action inactive when the .msg text did
                // not resolve; mirror that exactly.
                if (family == "hud" && op != "game_message" &&
                    (string.IsNullOrEmpty(action.MessageName) ||
                     string.IsNullOrEmpty(action.MessageText)))
                    derivableActive = false;
                if (op == "game_message" &&
                    string.IsNullOrEmpty(action.MessageText) &&
                    string.IsNullOrEmpty(action.GameMessageText))
                    derivableActive = false;
                // Effects mirror (Dec 23 2026): spark needs
                // rate+duration; lightning source object
                // must have resolved to a placed position
                // (saved/event sources resolve at apply).
                if (op == "spark" &&
                    (action.SparkRate <= 0f ||
                     action.SparkDurationS <= 0f))
                    derivableActive = false;
                if (op == "lightning" &&
                    action.FxSourceKind == "object" &&
                    !action.HasFxSourcePos)
                    derivableActive = false;
                // Dec 26 2026 room/misc mirror: room ops
                // need a resolved room; waypoint needs its
                // PlayerStart pos.
                if (family == "room" &&
                    op != "obj_lighting_dist" &&
                    op != "obj_lighting_color" &&
                    action.RoomNum < 0)
                    derivableActive = false;
                if (op == "set_waypoint" &&
                    (index < 0 || !action.HasWaypointPos))
                    derivableActive = false;
                // Routed belt mirror: face/fog with sibling
                // proof execute through the sibling section's
                // observation; only room-unresolved inactivates.
                if ((op == "face_texture" ||
                     op == "room_fog_set" ||
                     op == "room_fog_change" ||
                     op == "room_fog_state" ||
                     op == "room_fog_toggle") &&
                    (action.SiblingActive ||
                     action.FaceRecord))
                    derivableActive = action.RoomNum >= 0;
                // timer_id -1 is a real D3 object timer (the
                // object's own EVT_TIMER, e.g. Octa switch
                // re-arm); only a null timer_id is unparsed.
                if ((op == "level_timer" ||
                     op == "object_timer") &&
                    ((rec["delay_s"] == null ||
                      rec["delay_s"].Type == JTokenType.Null) &&
                     action.DelayExpr == null ||
                     rec["timer_id"] == null ||
                     rec["timer_id"].Type == JTokenType.Null))
                    derivableActive = false;
                // Door belt (Dec 20 2026): door_lock/
                // door_activate are consumer+physical active
                // whenever the target resolved and the timer
                // chain is reachable, regardless of guard
                // support or observation route -- root firing
                // is the observation. Accept BOTH the old
                // classification (inactive, live sidecars)
                // and the new converter classification
                // (active) so the DLL batch works before and
                // after the reconvert; never refuse a whole
                // sidecar over a door record.
                bool isDoorOp = op == "door_lock" ||
                    op == "door_activate";
                if (isDoorOp)
                {
                    bool doorActive = (action.AtS >= 0f ||
                        route == "timer") &&
                        action.HasTargetPos;
                    action.ConsumerActive = doorActive;
                    action.PhysicalActive = doorActive;
                    data.ScriptStateActions.Add(action);
                    skipped++; continue;
                }
                if (active != derivableActive)
                {
                    Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                        "] consumer_active " + active +
                        " disagrees with its fields (" +
                        derivableActive + ")"));
                    skipped++; continue;
                }
                bool derivablePhysical = active &&
                    kPhysicalOps.Contains(op);
                if ((op == "spew_on" || op == "spew_off") &&
                    action.SpewEffect != 7f &&
                    action.SpewEffect != 8f &&
                    action.SpewEffect != 10f &&
                    action.SpewEffect != 13f &&
                    !(action.SpewEffect >= 0f &&
                      action.SpewEffect <= 6f) &&
                    action.SpewEffect != 41f &&
                    action.SpewEffect != 16f)
                    // Smoke (7/8/10/13) + fire (0-6/41)
                    // effects: SpewerState carrier class
                    // (Dec 24 integrated: L4 fire carrier
                    // makes flame toggles physical too).
                    // Other effects execute in the store,
                    // gap named converter-side.
                    derivablePhysical = false;
                if (op == "play_anim" &&
                    action.AnimCarrier != null)
                    // Dec 21 2026: physical only on a bindable
                    // carrier; no_carrier/hand_existing execute
                    // in the store with the gap named converter-
                    // side. Pre-Dec21 sidecars carry no
                    // anim_carrier and keep the old derivation.
                    derivablePhysical = active &&
                        (action.AnimCarrier == "general" ||
                         action.AnimCarrier == "moving_child" ||
                         action.AnimCarrier == "building_graft" ||
                         action.AnimCarrier == "switch_graft" ||
                         action.AnimCarrier == "prop_transform");
                // Object-state all target kinds (Dec 26
                // 2026), mirror of converter derivation:
                // ghost binds robot/item/vehicle/saved/
                // event/prop-fallback; shields binds
                // robot/item/building/prop/event robot.
                if ((op == "ghost" || op == "hide" ||
                     op == "cloak" || op == "uncloak") &&
                    targetType != "ENEMY" &&
                    targetType != "ITEM" &&
                    targetType != "PROP_CLUTTER" &&
                    targetType != "CLUTTER" &&
                    targetType != "BUILDING" &&
                    targetType != "SWITCH" &&
                    targetType != "DOOR" &&
                    action.TargetKind != "saved_handle" &&
                    action.TargetKind != "event_object")
                    derivablePhysical = false;
                if ((op == "set_shields" ||
                     op == "invulnerable" ||
                     op == "vulnerable" ||
                     op == "apply_damage") &&
                    targetType != "ENEMY" &&
                    targetType != "ITEM" &&
                    targetType != "BUILDING" &&
                    targetType != "PROP_CLUTTER" &&
                    targetType != "CLUTTER" &&
                    targetType != "SWITCH" &&
                    targetType != "DOOR" &&
                    action.TargetKind != "event_object")
                    derivablePhysical = false;
                // Physical honesty mirror (Dec 24 L5,
                // Dec 30 scripted-actor class):
                // follow_path physical for saved-handle
                // vehicle / event_object robot / placed
                // ENEMY+BUILDING / untyped scripted actor
                // (name+gname+pos, graft rail consumer);
                // ai_set_target only matcen_create
                // spawned-bot identity.
                if ((op == "ai_follow_path" ||
                     op == "ai_follow_path_simple") &&
                    !FollowPathPhysical(op,
                        action.TargetKind, targetType,
                        !string.IsNullOrEmpty(
                            action.TargetName),
                        !string.IsNullOrEmpty(
                            action.TargetGname),
                        action.HasTargetPos))
                    derivablePhysical = false;
                // Gravity/movement-type physical only on a
                // BUILDING locomotion entity (slice C mirror).
                if ((op == "gravity_enable" ||
                     op == "set_movement_type") &&
                    targetType != "BUILDING")
                    derivablePhysical = false;
                if (op == "ai_set_target" &&
                    route != "matcen_create")
                    derivablePhysical = false;
                // Dec 28 bundle5 ai_team/ai_flags mirror:
                // physical only on a bindable robot (ENEMY
                // placed or event_object spawned) and, for
                // ai_flags, only when the mask touches an
                // implemented bit. Reactors/ships and
                // recorded-only bits stay store-only.
                if (op == "ai_team" || op == "ai_flags")
                {
                    bool bindable =
                        targetType == "ENEMY" ||
                        action.TargetKind == "event_object";
                    bool implemented = op == "ai_team" ||
                        (action.Numbers != null &&
                         action.Numbers.Length > 1 &&
                         D3AiFlags.MaskImplemented(
                             (int)action.Numbers[1]));
                    derivablePhysical = active && bindable &&
                        implemented;
                }
                if (op == "attach_existing")
                    derivablePhysical = active &&
                        action.HasAttachChildPos &&
                        action.HasTargetPos;
                // Dec 30 Wave C: attach-family consumer
                // exists for every active record; binding
                // failures log loud inside ApplyPhysical
                // (never silent recorded-only).
                if (op == "attach" || op == "detach" ||
                    op == "ai_pick_up_object" ||
                    op == "ai_land_on_object" ||
                    op == "ai_circle_distance" ||
                    op == "ai_clear_goal")
                    derivablePhysical = active;
                // Dec 26 2026 narrowing mirror: face needs
                // overlay record, fog needs active carrier,
                // destroy needs placed prop/door target.
                if (op == "face_texture" && !action.FaceRecord)
                    derivablePhysical = false;
                if ((op == "room_fog_set" ||
                     op == "room_fog_change" ||
                     op == "room_fog_state" ||
                     op == "room_fog_toggle") &&
                    !action.SiblingActive)
                    derivablePhysical = false;
                if (op == "destroy" &&
                    targetType != "DOOR" &&
                    targetType != "PROP_CLUTTER" &&
                    targetType != "CLUTTER" &&
                    targetType != "SWITCH" &&
                    targetType != "BUILDING")
                    derivablePhysical = false;
                // Bespoke-actor credit mirror (rescue chain /
                // actor props execute the op).
                if (!string.IsNullOrEmpty(action.BespokeActor))
                    derivablePhysical = active;
                // Two-track music soft-compat (Dec 26 2026):
                // physical iff this sidecar carries a music
                // section. Old sidecars (no section, physical
                // false) and new (section, true) both derive
                // clean; a lie either way skips fail-open.
                if (op == "music_region" ||
                    op == "music_region_all")
                    derivablePhysical = active &&
                        data.Music != null;
                // Soft-compat (Dec 28 bundle5): pre-bundle5
                // sidecars carry ai_team/ai_flags physical
                // false (recorded-only then); the consumer
                // exists now, so accept old false and new
                // derivation alike -- never skip the record
                // over the upgrade. A physical=true lie on
                // an unbindable target still skips.
                bool aiSoftCompat =
                    (op == "ai_team" || op == "ai_flags" ||
                     op == "attach_existing" ||
                     op == "attach" || op == "detach" ||
                     op == "ai_pick_up_object" ||
                     op == "ai_land_on_object" ||
                     op == "ai_circle_distance" ||
                     op == "ai_clear_goal" ||
                     // Dec 30: pre-scripted-actor sidecars
                     // carry untyped follow_path physical
                     // false (frigate/tanker/covert class);
                     // the rail consumer exists and already
                     // executed them via the op gate, so
                     // accept + upgrade, never skip.
                     op == "ai_follow_path" ||
                     op == "ai_follow_path_simple") &&
                    !physical && derivablePhysical;
                if (physical != derivablePhysical &&
                    !aiSoftCompat)
                {
                    Log("[D3Sidecar] script_state record " + i + " skipped (fail-open, rest of sidecar loads): " + ("script_state.actions[" + i +
                        "] physical_active " + physical +
                        " disagrees with its fields (" +
                        derivablePhysical + ")"));
                    skipped++; continue;
                }
                if (aiSoftCompat)
                    action.PhysicalActive = true;
                data.ScriptStateActions.Add(action);
            }
            if (skipped > 0)
                Log("[D3Sidecar] script_state: " + skipped +
                    " record(s) skipped fail-open.");
            return true;
        }

        private static bool ParsePlacedObjectLight(JObject rec,
            ScriptedLightingRecord slRecord, out string refusal)
        {
            refusal = null;
            slRecord.Gname = GetString(rec, "gname");
            int count;
            if (GetInt(rec, "count", out count))
                slRecord.Count = count;
            int clutterCount;
            if (GetInt(rec, "clutter_count", out clutterCount))
                slRecord.ClutterCount = clutterCount;
            float distM;
            if (GetFloat(rec, "light_dist_m", out distM))
                slRecord.LightDistM = distM;
            float interval, flicker;
            if (GetFloat(rec, "time_interval", out interval))
                slRecord.TimeInterval = interval;
            if (GetFloat(rec, "flicker", out flicker))
                slRecord.Flicker = flicker;
            int flags;
            if (GetInt(rec, "light_flags", out flags))
                slRecord.LightFlags = flags;
            Vector3 rgb, rgb2;
            if (GetPosArray(rec["light_rgb"], out rgb))
            {
                slRecord.LightR = rgb.x;
                slRecord.LightG = rgb.y;
                slRecord.LightB = rgb.z;
            }
            if (GetPosArray(rec["light_rgb2"], out rgb2))
            {
                slRecord.LightR2 = rgb2.x;
                slRecord.LightG2 = rgb2.y;
                slRecord.LightB2 = rgb2.z;
            }
            if (slRecord.ConsumerActive &&
                !ClutterLights.IsEligible(slRecord.Gname,
                    slRecord.LightDistM, slRecord.ClutterCount))
            {
                refusal = "placed_object_light " +
                    slRecord.Gname + " claims consumer_active " +
                    "but is not clutter-light eligible (dist_m=" +
                    slRecord.LightDistM + ", clutter_count=" +
                    slRecord.ClutterCount + ")";
                return false;
            }
            return true;
        }

        // door_props[] / actor_props[] (Dec 26 2026):
        // fail-open per record, absent = empty (older
        // sidecars).
        private static void ParseDoorActorProps(JObject root,
            SidecarData data)
        {
            JArray doors = root["door_props"] as JArray;
            if (doors != null)
            {
                for (int i = 0; i < doors.Count; i++)
                {
                    JObject rec = doors[i] as JObject;
                    if (rec == null)
                        continue;
                    var r = new DoorPropRecord();
                    string nm, gn, route;
                    GetNullableString(rec, "d3_name", out nm);
                    GetNullableString(rec, "d3_type", out gn);
                    GetNullableString(rec, "route", out route);
                    r.Name = nm; r.Gname = gn; r.Route = route;
                    int handle;
                    if (GetNullableInt(rec, "d3_handle",
                            out handle))
                        r.Handle = handle;
                    Vector3 pos;
                    if (GetPosArray(rec["pos"], out pos))
                    {
                        r.Pos = pos; r.HasPos = true;
                    }
                    bool b;
                    JObject snd = rec["sounds"] as JObject;
                    if (snd != null)
                    {
                        if (GetBool(snd, "seethrough", out b))
                            r.Seethrough = b;
                        if (GetBool(snd, "blastable", out b))
                            r.Blastable = b;
                        float hp;
                        if (GetFloat(snd, "hit_points",
                                out hp))
                            r.Hp = hp;
                    }
                    if (GetBool(rec, "consumer_active",
                            out b))
                        r.ConsumerActive = b;
                    if (r.HasPos && r.ConsumerActive)
                        data.DoorProps.Add(r);
                }
            }
            JArray actors = root["actor_props"] as JArray;
            if (actors != null)
            {
                for (int i = 0; i < actors.Count; i++)
                {
                    JObject rec = actors[i] as JObject;
                    if (rec == null)
                        continue;
                    var r = new ActorPropRecord();
                    string nm, gn, model, role;
                    GetNullableString(rec, "name", out nm);
                    GetNullableString(rec, "gname", out gn);
                    GetNullableString(rec, "model", out model);
                    GetNullableString(rec, "role", out role);
                    r.Name = nm; r.Gname = gn; r.Model = model;
                    r.Role = role;
                    int handle;
                    if (GetNullableInt(rec, "handle",
                            out handle))
                        r.Handle = handle;
                    Vector3 pos;
                    if (GetPosArray(rec["pos"], out pos))
                    {
                        r.Pos = pos; r.HasPos = true;
                    }
                    JArray rot = rec["rotation"] as JArray;
                    if (rot != null && rot.Count == 9)
                    {
                        r.Rotation = new float[9];
                        for (int k = 0; k < 9; k++)
                            r.Rotation[k] = (float)rot[k];
                    }
                    bool b;
                    if (GetBool(rec, "consumer_active",
                            out b))
                        r.ConsumerActive = b;
                    if (GetBool(rec, "movement", out b))
                        r.Movement = b;
                    if (r.HasPos && r.ConsumerActive &&
                        !string.IsNullOrEmpty(r.Gname))
                        data.ActorProps.Add(r);
                }
            }
            if (data.DoorProps.Count > 0 ||
                data.ActorProps.Count > 0)
                Log("[D3Sidecar] door_props " +
                    data.DoorProps.Count + " actor_props " +
                    data.ActorProps.Count + ".");
        }

        // objects[] parse (class 10): fail-open per record.
        private static void ParseObjects(JObject root,
            SidecarData data)
        {
            JArray objects = root["objects"] as JArray;
            if (objects == null)
                return;
            int skipped = 0;
            for (int i = 0; i < objects.Count; i++)
            {
                JObject rec = objects[i] as JObject;
                if (rec == null)
                {
                    skipped++;
                    continue;
                }
                var obj = new ObjectRecord
                {
                    Gname = GetString(rec, "gname"),
                    Type = GetString(rec, "type"),
                };
                int handle;
                if (GetInt(rec, "handle", out handle))
                    obj.Handle = handle;
                Vector3 pos;
                if (GetPosArray(rec["pos"], out pos))
                {
                    obj.Pos = pos;
                    obj.HasPos = true;
                }
                data.Objects.Add(obj);
            }
            if (skipped > 0)
                Log("[D3Sidecar] objects: " + skipped +
                    " malformed record(s) skipped fail-open.");
        }

        private static bool ParseSpewers(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["spewers"];
            if (token == null)
                return true;
            JArray spewers = token as JArray;
            if (spewers == null)
            {
                refusal = "spewers is not an array";
                return false;
            }
            for (int i = 0; i < spewers.Count; i++)
            {
                JObject rec = spewers[i] as JObject;
                int handle;
                string objectName, gname;
                bool initialOn, steam, active;
                if (rec == null ||
                    !GetInt(rec, "spew_handle", out handle) ||
                    !GetNullableString(rec, "object_name",
                        out objectName) ||
                    !GetNullableString(rec, "gname", out gname) ||
                    !GetBool(rec, "initial_on", out initialOn) ||
                    !GetBool(rec, "steam_carrier", out steam) ||
                    !GetBool(rec, "consumer_active", out active))
                {
                    refusal = "spewers[" + i + "] malformed record";
                    return false;
                }
                var spewer = new SpewerRecord
                {
                    SpewHandle = handle,
                    ObjectName = objectName,
                    Gname = gname,
                    EffectType = -1,
                    InitialOn = initialOn,
                    SteamCarrier = steam,
                    ConsumerActive = active,
                };
                int effectType;
                if (GetInt(rec, "effect_type", out effectType))
                    spewer.EffectType = effectType;
                // Dallas tuning (Dec 20): additive, all-or-
                // nothing, fail-open to untuned (poc defaults)
                // on any missing/invalid field. Never a refusal:
                // pre-Dec20 sidecars simply have no tuning.
                float blobLife, blobInterval, spewLife;
                float blobSize, blobSpeed;
                if (GetFloat(rec, "blob_lifetime_s", out blobLife) &&
                    GetFloat(rec, "blob_interval_s",
                        out blobInterval) &&
                    GetFloat(rec, "spew_life_s", out spewLife) &&
                    GetFloat(rec, "blob_size_d3", out blobSize) &&
                    GetFloat(rec, "blob_speed_d3", out blobSpeed) &&
                    blobLife > 0f && blobInterval > 0f &&
                    blobSize > 0f && blobSpeed >= 0f)
                {
                    spewer.HasTuning = true;
                    spewer.BlobLifetimeS = blobLife;
                    spewer.BlobIntervalS = blobInterval;
                    spewer.SpewLifeS = spewLife;
                    spewer.BlobSizeD3 = blobSize;
                    spewer.BlobSpeedD3 = blobSpeed;
                    int gp;
                    spewer.Gunpoint =
                        GetInt(rec, "gunpoint", out gp) ? gp : -1;
                    int pf;
                    spewer.PhysicsFlags =
                        GetInt(rec, "physics_flags", out pf) ? pf : 0;
                    bool flag;
                    spewer.IsReal =
                        GetBool(rec, "is_real", out flag) && flag;
                    spewer.Randomize =
                        GetBool(rec, "randomize", out flag) && flag;
                }
                Vector3 pos;
                if (GetPosArray(rec["pos"], out pos))
                {
                    spewer.Pos = pos;
                    spewer.HasPos = true;
                }
                // Fire aim (Dec 24 2026): rotation is the
                // 3x3 orient matrix rows r/u/f; fvec is
                // row 2. Additive/fail-open: old sidecars
                // without rotation load untuned-aim (the
                // spawn logs the earmark, never sideways).
                JArray rot = rec["rotation"] as JArray;
                if (rot != null && rot.Count >= 11)
                {
                    try
                    {
                        var fvec = new Vector3(
                            (float)rot[8], (float)rot[9],
                            (float)rot[10]);
                        if (fvec.sqrMagnitude > 0.25f &&
                            !float.IsNaN(fvec.x) &&
                            !float.IsNaN(fvec.y) &&
                            !float.IsNaN(fvec.z))
                        {
                            spewer.Fvec = fvec.normalized;
                            spewer.HasFvec = true;
                        }
                    }
                    catch (Exception) { }
                }
                string eventRefusal;
                if (!ParseGoalEvents(rec, "events",
                        spewer.Events, out eventRefusal))
                {
                    refusal = "spewers[" + i + "] " + eventRefusal;
                    return false;
                }
                bool hasRoute = false;
                foreach (GoalEventRecord ev in spewer.Events)
                    foreach (string route in ev.Routes)
                        if (route != "none")
                            hasRoute = true;
                bool fireFlag;
                spewer.Fire = GetBool(rec, "fire",
                    out fireFlag) && fireFlag;
                // Dec 26 fixall slice B: COOL_SPARK class.
                // Older sidecars carry no spark field; derive
                // from effect_type so they parse consistently
                // (consumer_active stays false there).
                bool sparkFlag;
                bool sparkCarried = GetBool(rec, "spark",
                    out sparkFlag);
                spewer.Spark = (sparkCarried && sparkFlag) ||
                    spewer.EffectType == 16;
                // Old sidecars (no spark field) keep their
                // census verdict derivable; only a carried
                // spark=true flips the derivation.
                bool derivable = (steam || spewer.Fire ||
                    (sparkCarried && sparkFlag)) &&
                    spewer.HasPos &&
                    (initialOn || hasRoute);
                if (active != derivable)
                {
                    refusal = "spewers[" + i +
                        "] consumer_active " + active +
                        " disagrees with its fields (" +
                        derivable + ")";
                    return false;
                }
                data.Spewers.Add(spewer);
            }
            return true;
        }

        // music section: fail-open whole-section (absent =
        // older sidecar, stock music; malformed = logged,
        // music OFF, rest of sidecar loads).
        private static bool ParseMusic(JObject root,
            SidecarData data)
        {
            JToken token = root["music"];
            if (token == null ||
                token.Type == JTokenType.Null)
                return true;
            try
            {
                JObject obj = token as JObject;
                JArray regions = obj != null
                    ? obj["regions"] as JArray : null;
                JObject combat = obj != null
                    ? obj["combat"] as JObject : null;
                if (obj == null || regions == null ||
                    regions.Count == 0 || combat == null ||
                    string.IsNullOrEmpty(
                        GetString(combat, "track")))
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN music " +
                        "section malformed; music OFF, rest " +
                        "of sidecar loads");
                    return true;
                }
                var rec = new MusicRecord
                {
                    CombatTrack = GetString(combat, "track"),
                    CombatSourceName = GetString(combat,
                        "source_region_name"),
                };
                int srcRegion;
                if (GetInt(combat, "source_region",
                        out srcRegion))
                    rec.CombatSourceRegion = srcRegion;
                float fv;
                if (GetNonNegativeFloat(obj, "crossfade_s",
                        out fv) && fv > 0f)
                    rec.CrossfadeS = fv;
                if (GetNonNegativeFloat(obj, "combat_enter_s",
                        out fv))
                    rec.CombatEnterS = fv;
                if (GetNonNegativeFloat(obj,
                        "combat_exit_peace_s", out fv))
                    rec.CombatExitPeaceS = fv;
                if (GetNonNegativeFloat(obj, "comms_duck_gain",
                        out fv))
                    rec.CommsDuckGain = fv;
                if (GetNonNegativeFloat(obj, "ambient_gain",
                        out fv))
                    rec.AmbientGain = fv;
                if (GetNonNegativeFloat(obj, "combat_gain",
                        out fv))
                    rec.CombatGain = fv;
                for (int i = 0; i < regions.Count; i++)
                {
                    JObject r = regions[i] as JObject;
                    int idx;
                    if (r == null ||
                        !GetInt(r, "index", out idx) ||
                        string.IsNullOrEmpty(GetString(r,
                            "ambient_track")))
                    {
                        Debug.Log("[D3Sidecar] FAIL-OPEN " +
                            "music regions[" + i +
                            "] malformed; music OFF");
                        return true;
                    }
                    rec.Regions.Add(new MusicRegionRecord
                    {
                        Index = idx,
                        Name = GetString(r, "name"),
                        AmbientTrack = GetString(r,
                            "ambient_track"),
                    });
                }
                rec.Regions.Sort((a, b) =>
                    a.Index.CompareTo(b.Index));
                data.Music = rec;
            }
            catch (Exception ex)
            {
                Debug.Log("[D3Sidecar] FAIL-OPEN music parse " +
                    "failed: " + ex.Message);
                data.Music = null;
            }
            return true;
        }

        private static bool ParseRoomAmbient(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["room_ambient"];
            if (token == null)
                return true;
            JArray rooms = token as JArray;
            if (rooms == null)
            {
                refusal = "room_ambient is not an array";
                return false;
            }
            for (int i = 0; i < rooms.Count; i++)
            {
                JObject rec = rooms[i] as JObject;
                int room;
                bool active;
                if (rec == null ||
                    !GetInt(rec, "room", out room) ||
                    string.IsNullOrEmpty(
                        GetString(rec, "pattern")) ||
                    !GetBool(rec, "consumer_active", out active))
                {
                    // Fail open per record (Dec 17): one bad
                    // room_ambient record is skipped loud,
                    // the rest of the sidecar still loads.
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "room_ambient[" + i +
                        "] malformed record skipped");
                    continue;
                }
                var record = new RoomAmbientRecord
                {
                    Room = room,
                    Pattern = GetString(rec, "pattern"),
                    ConsumerActive = active,
                };
                float delay;
                if (GetNonNegativeFloat(rec, "min_delay_s",
                        out delay))
                    record.MinDelayS = delay;
                if (GetNonNegativeFloat(rec, "max_delay_s",
                        out delay))
                    record.MaxDelayS = delay;
                Vector3 centre, extents;
                if (GetPosArray(rec["centre"], out centre) &&
                    GetPosArray(rec["extents"], out extents))
                {
                    record.Centre = centre;
                    record.Extents = extents;
                    record.HasBounds = true;
                }
                JArray sounds = rec["sounds"] as JArray;
                if (sounds == null)
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "room_ambient[" + i +
                        "] sounds is not an array; skipped");
                    continue;
                }
                bool anyNamed = false;
                bool allStaged = true;
                for (int j = 0; j < sounds.Count; j++)
                {
                    JObject sound = sounds[j] as JObject;
                    string name, clip;
                    bool staged;
                    float minVol, maxVol;
                    int probability;
                    if (sound == null ||
                        !GetNullableString(sound, "name",
                            out name) ||
                        !GetNullableString(sound, "clip",
                            out clip) ||
                        !GetBool(sound, "clip_staged",
                            out staged) ||
                        !GetNonNegativeFloat(sound, "min_volume",
                            out minVol) ||
                        !GetNonNegativeFloat(sound, "max_volume",
                            out maxVol) ||
                        !GetInt(sound, "probability",
                            out probability) ||
                        probability < 0)
                    {
                        Debug.Log("[D3Sidecar] FAIL-OPEN " +
                            "room_ambient[" + i +
                            "] sounds[" + j +
                            "] malformed; record skipped");
                        sounds = null;
                        break;
                    }
                    if (!string.IsNullOrEmpty(name))
                    {
                        anyNamed = true;
                        if (!staged ||
                            string.IsNullOrEmpty(clip))
                            allStaged = false;
                    }
                    record.Sounds.Add(
                        new RoomAmbientSoundRecord
                        {
                            Name = name, Clip = clip,
                            ClipStaged = staged,
                            MinVolume = minVol,
                            MaxVolume = maxVol,
                            Probability = probability,
                        });
                }
                if (sounds == null)
                    continue;
                bool derivable = record.HasBounds && anyNamed &&
                    allStaged && record.Sounds.Count > 0;
                if (active != derivable)
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "room_ambient[" + i + "] room " + room +
                        " pattern " + record.Pattern +
                        " consumer_active " + active +
                        " disagrees with its fields (" +
                        derivable + "); record skipped, " +
                        "rest of sidecar loads");
                    continue;
                }
                data.RoomAmbient.Add(record);
            }
            return true;
        }


        // terrain_sounds[] (Dec 21 2026 sounds class):
        // fail-open per record; consumer_active re-derived.
        private static bool ParseTerrainSounds(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["terrain_sounds"];
            if (token == null)
                return true;
            JArray bands = token as JArray;
            if (bands == null)
            {
                refusal = "terrain_sounds is not an array";
                return false;
            }
            for (int i = 0; i < bands.Count; i++)
            {
                JObject rec = bands[i] as JObject;
                string soundName, clip;
                bool staged, active;
                int lowAlt, highAlt;
                float lowVol, highVol, altStep;
                if (rec == null ||
                    !GetNullableString(rec, "sound_name",
                        out soundName) ||
                    !GetNullableString(rec, "clip", out clip) ||
                    !GetBool(rec, "clip_staged", out staged) ||
                    !GetBool(rec, "consumer_active",
                        out active) ||
                    !GetInt(rec, "low_alt", out lowAlt) ||
                    !GetInt(rec, "high_alt", out highAlt) ||
                    !GetFloat(rec, "low_volume", out lowVol) ||
                    !GetFloat(rec, "high_volume", out highVol) ||
                    !GetFloat(rec, "alt_step_m", out altStep))
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "terrain_sounds[" + i +
                        "] malformed record skipped");
                    continue;
                }
                bool hasPage = rec["sound_page"] != null &&
                    rec["sound_page"].Type != JTokenType.Null;
                bool derivable = hasPage && staged &&
                    !string.IsNullOrEmpty(clip) &&
                    highAlt > lowAlt;
                if (active != derivable)
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "terrain_sounds[" + i + "] " +
                        soundName + " consumer_active " +
                        active + " disagrees with its fields (" +
                        derivable + "); record skipped");
                    continue;
                }
                data.TerrainSounds.Add(new TerrainSoundRecord
                {
                    SoundName = soundName, Clip = clip,
                    ClipStaged = staged, HasSoundPage = hasPage,
                    LowAlt = lowAlt, HighAlt = highAlt,
                    LowVolume = lowVol, HighVolume = highVol,
                    AltStepM = altStep,
                    ConsumerActive = active,
                });
            }
            return true;
        }

        // room_reverb[] (Dec 21 2026 sounds class):
        // fail-open per record; preset index 1..25 with a
        // name and AABB is consumer_active.
        private static bool ParseRoomReverb(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["room_reverb"];
            if (token == null)
                return true;
            JArray rooms = token as JArray;
            if (rooms == null)
            {
                refusal = "room_reverb is not an array";
                return false;
            }
            for (int i = 0; i < rooms.Count; i++)
            {
                JObject rec = rooms[i] as JObject;
                int room, presetIndex;
                bool active;
                string roomName;
                Vector3 centre, extents;
                if (rec == null ||
                    !GetInt(rec, "room", out room) ||
                    !GetNullableString(rec, "room_name",
                        out roomName) ||
                    !GetInt(rec, "preset_index",
                        out presetIndex) ||
                    string.IsNullOrEmpty(
                        GetString(rec, "preset")) ||
                    !GetBool(rec, "consumer_active",
                        out active) ||
                    !GetPosArray(rec["centre"], out centre) ||
                    !GetPosArray(rec["extents"], out extents))
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "room_reverb[" + i +
                        "] malformed record skipped");
                    continue;
                }
                bool derivable = presetIndex >= 1 &&
                    presetIndex <= 25;
                if (active != derivable)
                {
                    Debug.Log("[D3Sidecar] FAIL-OPEN " +
                        "room_reverb[" + i + "] room " + room +
                        " consumer_active " + active +
                        " disagrees with its fields (" +
                        derivable + "); record skipped");
                    continue;
                }
                data.RoomReverb.Add(new RoomReverbRecord
                {
                    Room = room, RoomName = roomName,
                    PresetIndex = presetIndex,
                    Preset = GetString(rec, "preset"),
                    Centre = centre, Extents = extents,
                    ConsumerActive = active,
                });
            }
            return true;
        }

        private static bool ParseFogCarriers(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["fog_carriers"];
            if (token == null)
                return true;
            JArray carriers = token as JArray;
            if (carriers == null)
            {
                refusal = "fog_carriers is not an array";
                return false;
            }
            var seenRooms = new HashSet<int>();
            for (int i = 0; i < carriers.Count; i++)
            {
                JObject rec = carriers[i] as JObject;
                int roomNum, carrierIndex;
                float depth, density;
                bool scripted, active;
                string roomName;
                Vector3 colour;
                if (rec == null ||
                    !GetInt(rec, "room_num", out roomNum) ||
                    !seenRooms.Add(roomNum) ||
                    !GetNullableString(rec, "room_name",
                        out roomName) ||
                    !GetPosArray(rec["colour"], out colour) ||
                    colour.x < 0f || colour.x > 1f ||
                    colour.y < 0f || colour.y > 1f ||
                    colour.z < 0f || colour.z > 1f ||
                    !GetNonNegativeFloat(rec, "depth_d3",
                        out depth) || depth <= 0f ||
                    !GetNonNegativeFloat(rec, "density",
                        out density) || density <= 0f ||
                    density > 1f ||
                    !GetInt(rec, "carrier_index",
                        out carrierIndex) ||
                    (carrierIndex != 5 && carrierIndex != 6) ||
                    !GetBool(rec, "scripted", out scripted) ||
                    !GetBool(rec, "consumer_active", out active))
                {
                    refusal = "fog_carriers[" + i +
                        "] malformed record";
                    return false;
                }
                Vector3 fogExtents;
                if (!GetPosArray(rec["extents"],
                        out fogExtents))
                    fogExtents = Vector3.zero;
                var carrier = new FogCarrierRecord
                {
                    RoomNum = roomNum,
                    RoomName = roomName,
                    R = colour.x, G = colour.y, B = colour.z,
                    DepthD3 = depth,
                    Density = density,
                    CarrierIndex = carrierIndex,
                    Scripted = scripted,
                    ConsumerActive = active,
                    Extents = fogExtents,
                };
                JArray positions =
                    rec["carrier_positions"] as JArray;
                if (positions == null)
                {
                    refusal = "fog_carriers[" + i +
                        "] carrier_positions is not an array";
                    return false;
                }
                for (int j = 0; j < positions.Count; j++)
                {
                    Vector3 pos;
                    if (!GetPosArray(positions[j], out pos))
                    {
                        refusal = "fog_carriers[" + i +
                            "] carrier_positions[" + j +
                            "] is not a position";
                        return false;
                    }
                    carrier.CarrierPositions.Add(pos);
                }
                if (active && carrier.CarrierPositions.Count == 0)
                {
                    refusal = "fog_carriers[" + i +
                        "] consumer_active without carrier positions";
                    return false;
                }
                data.FogCarriers.Add(carrier);
            }
            return true;
        }

        private static bool ParseGeometryRooms(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["geometry_rooms"];
            if (token == null)
                return true;
            JArray rooms = token as JArray;
            if (rooms == null)
            {
                refusal = "geometry_rooms is not an array";
                return false;
            }
            var seenRooms = new HashSet<int>();
            for (int i = 0; i < rooms.Count; i++)
            {
                JObject rec = rooms[i] as JObject;
                int roomNum, pulseTime, pulseOffset;
                int mirrorFace;
                bool strobe, flicker, active;
                string roomName;
                Vector3 centre, extents;
                if (rec == null ||
                    !GetInt(rec, "room_num", out roomNum) ||
                    !seenRooms.Add(roomNum) ||
                    !GetNullableString(rec, "room_name",
                        out roomName) ||
                    !GetPosArray(rec["centre"], out centre) ||
                    !GetPosArray(rec["extents"], out extents) ||
                    extents.x < 0f || extents.y < 0f ||
                    extents.z < 0f ||
                    !GetInt(rec, "pulse_time",
                        out pulseTime) ||
                    pulseTime < 0 || pulseTime > 255 ||
                    !GetInt(rec, "pulse_offset",
                        out pulseOffset) ||
                    pulseOffset < 0 || pulseOffset > 255 ||
                    !GetBool(rec, "strobe", out strobe) ||
                    !GetBool(rec, "flicker", out flicker) ||
                    !GetInt(rec, "mirror_face",
                        out mirrorFace) ||
                    mirrorFace < -1 ||
                    !GetBool(rec, "consumer_active",
                        out active) ||
                    active != (pulseTime > 0 || strobe ||
                        flicker))
                {
                    refusal = "geometry_rooms[" + i +
                        "] malformed record";
                    return false;
                }
                data.GeometryRooms.Add(
                    new GeometryRoomRecord
                    {
                        RoomNum = roomNum,
                        RoomName = roomName,
                        Centre = centre,
                        Extents = extents,
                        PulseTime = pulseTime,
                        PulseOffset = pulseOffset,
                        Strobe = strobe,
                        Flicker = flicker,
                        MirrorFace = mirrorFace,
                        ConsumerActive = active,
                    });
            }
            return true;
        }

        private static bool TryParseDoorSounds(JToken token,
            string role, string where,
            out DoorSoundsRecord rec, out string refusal)
        {
            rec = null;
            refusal = null;
            if (token == null || token.Type == JTokenType.Null)
                return true;
            JObject obj = token as JObject;
            int flags, hitPoints;
            bool blastable, seethrough;
            string scriptName;
            float openS;
            if (obj == null ||
                !GetInt(obj, "flags", out flags) || flags < 0 ||
                !GetInt(obj, "hit_points", out hitPoints) ||
                hitPoints < 0 ||
                !GetBool(obj, "blastable", out blastable) ||
                !GetBool(obj, "seethrough", out seethrough) ||
                blastable != ((flags & 1) != 0) ||
                seethrough != ((flags & 2) != 0) ||
                !GetNullableString(obj, "script_name",
                    out scriptName) ||
                !GetNonNegativeFloat(obj, "open_s", out openS))
            {
                refusal = where + " sounds malformed door " +
                    "flags/hit_points/open_s";
                return false;
            }
            // Consumer hook exists only for a door that
            // actually opens (converter rule, d3_sounds.py):
            // native/circular/trapdoor role, not blastable,
            // open time > 0. Static prop doors and blastable
            // grates are census-only.
            bool hook = (role == "door" ||
                         role == "circular_door" ||
                         role == "trapdoor_pit") &&
                        !blastable && openS > 0f;
            SoundRecord open, close;
            if (!TryParseSoundRecord(obj["open"], "open", hook,
                    where, out open, out refusal) ||
                !TryParseSoundRecord(obj["close"], "close", hook,
                    where, out close, out refusal))
                return false;
            rec = new DoorSoundsRecord
            {
                Flags = flags,
                HitPoints = hitPoints,
                Blastable = blastable,
                Seethrough = seethrough,
                ScriptName = scriptName,
                OpenS = openS,
                Open = open,
                Close = close,
            };
            return true;
        }

        private static bool TryParseRobotSounds(JToken token,
            string where, out RobotSoundsRecord rec,
            out string refusal)
        {
            rec = null;
            refusal = null;
            if (token == null || token.Type == JTokenType.Null)
                return true;
            JObject obj = token as JObject;
            if (obj == null)
            {
                refusal = where + " sounds is not an object";
                return false;
            }
            var sounds = new RobotSoundsRecord();
            // Angry: no consumer hook (census-only, empty in
            // the data); every other slot has a hook.
            if (!TryParseSoundRecord(obj["ambient"], "ambient",
                    true, where, out sounds.Ambient,
                    out refusal) ||
                !TryParseSoundRecord(obj["explode"], "explode",
                    true, where, out sounds.Explode,
                    out refusal) ||
                !TryParseSoundRecord(obj["attack"], "attack",
                    true, where, out sounds.Attack,
                    out refusal) ||
                !TryParseSoundRecord(obj["see"], "see",
                    true, where, out sounds.See, out refusal) ||
                !TryParseSoundRecord(obj["flee"], "flee",
                    true, where, out sounds.Flee, out refusal) ||
                !TryParseSoundRecord(obj["angry"], "angry",
                    false, where, out sounds.Angry,
                    out refusal) ||
                !TryParseSoundRecord(obj["turret"], "turret",
                    true, where, out sounds.Turret,
                    out refusal))
                return false;
            JArray fallback = obj["explode_fallback"] as JArray;
            if (fallback == null)
            {
                refusal = where +
                    " sounds.explode_fallback is not an array";
                return false;
            }
            for (int i = 0; i < fallback.Count; i++)
            {
                SoundRecord fb;
                if (!TryParseSoundRecord(fallback[i],
                        "explode_fallback", true, where,
                        out fb, out refusal) || fb == null)
                {
                    if (refusal == null)
                        refusal = where +
                            " sounds.explode_fallback[" + i +
                            "] is null";
                    return false;
                }
                sounds.ExplodeFallback.Add(fb);
            }
            // Converter rule: the default pair rides only an
            // empty explode slot, exactly two records.
            if ((sounds.Explode != null &&
                 sounds.ExplodeFallback.Count != 0) ||
                (sounds.Explode == null &&
                 sounds.ExplodeFallback.Count != 2))
            {
                refusal = where + " sounds.explode_fallback " +
                    "count " + sounds.ExplodeFallback.Count +
                    " disagrees with explode slot";
                return false;
            }
            rec = sounds;
            return true;
        }

        // room_fog deep parse (Dec 13, 2026): stages, rooms with
        // carrier positions, trigger mode/set. Inactive records
        // parse leniently (census); an active record must carry
        // everything the RoomFog consumer drives, or the sidecar
        // refuses -- an active lie would silently do nothing.
        private static bool ParseRoomFog(JObject rec,
            ScriptedLightingRecord slRecord, out string refusal)
        {
            refusal = null;
            bool active = slRecord.ConsumerActive;
            JObject trig = rec["trigger"] as JObject;
            if (trig != null)
            {
                slRecord.TriggerKind = GetString(trig, "kind");
                string trigName;
                if (!GetNullableString(trig, "name", out trigName))
                {
                    refusal = "room_fog trigger.name is not a string";
                    return false;
                }
                slRecord.TriggerName = trigName;
                Vector3 trigPos;
                if (GetPosArray(trig["pos"], out trigPos))
                {
                    slRecord.TriggerPos = trigPos;
                    slRecord.HasTriggerPos = true;
                }
            }
            slRecord.TriggerMode = GetString(rec, "trigger_mode");
            JArray triggerSet = rec["trigger_set"] as JArray;
            if (triggerSet != null)
            {
                for (int i = 0; i < triggerSet.Count; i++)
                {
                    JObject entry = triggerSet[i] as JObject;
                    if (entry == null)
                        continue;
                    var ft = new FogTrigger
                    {
                        Kind = GetString(entry, "kind"),
                        Script = -1,
                    };
                    string ftName;
                    if (GetNullableString(entry, "name", out ftName))
                        ft.Name = ftName;
                    Vector3 ftPos;
                    if (GetPosArray(entry["pos"], out ftPos))
                    {
                        ft.Pos = ftPos;
                        ft.HasPos = true;
                    }
                    int ftScript;
                    if (GetInt(entry, "script", out ftScript))
                        ft.Script = ftScript;
                    slRecord.TriggerSet.Add(ft);
                }
            }
            JArray fogRooms = rec["fog_rooms"] as JArray;
            if (fogRooms != null)
            {
                for (int i = 0; i < fogRooms.Count; i++)
                {
                    JObject room = fogRooms[i] as JObject;
                    if (room == null)
                        continue;
                    var fr = new FogRoom { Num = -1, CarrierIndex = -1 };
                    int roomNum;
                    if (GetNullableInt(room, "num", out roomNum))
                        fr.Num = roomNum;
                    string roomName;
                    if (GetNullableString(room, "name", out roomName))
                        fr.Name = roomName;
                    Vector3 centre, extents;
                    if (GetPosArray(room["centre"], out centre))
                        fr.Centre = centre;
                    if (GetPosArray(room["extents"], out extents))
                        fr.Extents = extents;
                    int carrierIndex;
                    if (GetNullableInt(room, "carrier_index",
                            out carrierIndex))
                        fr.CarrierIndex = carrierIndex;
                    JArray carriers =
                        room["carrier_positions"] as JArray;
                    if (carriers != null)
                    {
                        for (int c = 0; c < carriers.Count; c++)
                        {
                            Vector3 carrierPos;
                            if (!GetPosArray(carriers[c],
                                    out carrierPos))
                            {
                                refusal = "room_fog carrier_positions" +
                                    "[" + c + "] is not a position";
                                return false;
                            }
                            fr.CarrierPositions.Add(carrierPos);
                        }
                    }
                    slRecord.FogRooms.Add(fr);
                }
            }
            JArray stages = rec["stages"] as JArray;
            if (stages == null)
            {
                if (active)
                {
                    refusal = "active room_fog has no stages array";
                    return false;
                }
                return true;
            }
            for (int i = 0; i < stages.Count; i++)
            {
                JObject st = stages[i] as JObject;
                if (st == null)
                    continue;
                var fs = new FogStage
                {
                    AtS = -1f,
                    Fn = GetString(st, "fn"),
                    RoomNum = -1,
                };
                float atS;
                if (GetNonNegativeFloat(st, "at_s", out atS))
                    fs.AtS = atS;
                int stageRoom;
                if (GetNullableInt(st, "room_num", out stageRoom))
                    fs.RoomNum = stageRoom;
                int fogState;
                if (GetNullableInt(st, "fog_state", out fogState) &&
                    (fogState == 0 || fogState == 1))
                {
                    fs.FogState = fogState;
                    fs.Parsed = true;
                }
                Vector3 colour;
                float depth, duration;
                if (GetPosArray(st["colour"], out colour) &&
                    GetFloat(st, "depth_d3", out depth) &&
                    GetNonNegativeFloat(st, "duration_s",
                        out duration))
                {
                    fs.R = colour.x; fs.G = colour.y; fs.B = colour.z;
                    fs.DepthD3 = depth;
                    fs.DurationS = duration;
                    fs.Parsed = true;
                }
                slRecord.FogStages.Add(fs);
            }
            if (!active)
                return true;
            // Active validation: everything the consumer drives.
            if (slRecord.TriggerMode != "level_start" &&
                slRecord.TriggerMode != "single" &&
                slRecord.TriggerMode != "all_of")
            {
                refusal = "active room_fog trigger_mode '" +
                    slRecord.TriggerMode + "' unknown";
                return false;
            }
            if (slRecord.FogRooms.Count == 0 ||
                slRecord.FogStages.Count == 0)
            {
                refusal = "active room_fog lacks rooms/stages";
                return false;
            }
            foreach (FogRoom fr in slRecord.FogRooms)
            {
                if (fr.Num < 0 || fr.CarrierIndex < 0 ||
                    fr.CarrierPositions.Count == 0)
                {
                    refusal = "active room_fog room " + fr.Num +
                        " lacks carrier index/positions";
                    return false;
                }
            }
            foreach (FogStage fs in slRecord.FogStages)
            {
                if (!fs.Parsed || fs.AtS < 0f || fs.RoomNum < 0 ||
                    (fs.FogState < 0 && (fs.DepthD3 <= 0f ||
                    fs.R < 0f || fs.R > 1f || fs.G < 0f ||
                    fs.G > 1f || fs.B < 0f || fs.B > 1f)) ||
                    (fs.Fn != "aRoomSetFog" &&
                     fs.Fn != "aRoomChangeFog" &&
                     !(fs.Fn == "aRoomFogSetState" &&
                       fs.FogState >= 0)))
                {
                    refusal = "active room_fog stage unparsed/" +
                        "out of range (fn " + fs.Fn + ")";
                    return false;
                }
            }
            if (slRecord.TriggerMode == "single" ||
                slRecord.TriggerMode == "all_of")
            {
                int need = slRecord.TriggerMode == "all_of" ? 2 : 1;
                if (slRecord.TriggerSet.Count < need)
                {
                    refusal = "active room_fog trigger_set too small";
                    return false;
                }
                foreach (FogTrigger ft in slRecord.TriggerSet)
                {
                    if (!ft.HasPos ||
                        (ft.Kind != "object" && ft.Kind != "trigger"))
                    {
                        refusal = "active room_fog trigger '" +
                            ft.Name + "' unresolved";
                        return false;
                    }
                }
            }
            return true;
        }

        // keyframes[] deep validation (Wave 3 keyframes):
        // additive section; absent = empty (older sidecar,
        // stock animation stands whole). Present records must
        // be internally consistent -- carrier/playback pairing,
        // anim bounds, unit cum_quats, unique gname/sm -- or
        // the sidecar refuses whole: a record claiming
        // "general" without a moving_sm carrier would silently
        // never play, and a hand_existing record mislabelled
        // general would double-drive a hand motion.
        private static bool ParseKeyframes(JObject root,
            SidecarData data, out string refusal)
        {
            refusal = null;
            JToken token = root["keyframes"];
            if (token == null)
                return true;
            JArray array = token as JArray;
            if (array == null)
            {
                refusal = "keyframes is not an array";
                return false;
            }
            var seenGnames = new HashSet<string>();
            for (int i = 0; i < array.Count; i++)
            {
                JObject rec = array[i] as JObject;
                JObject poc = rec == null ? null
                    : rec["poc"] as JObject;
                string gname = rec == null ? null
                    : GetString(rec, "gname");
                string model, prefab;
                bool robot;
                if (rec == null || poc == null
                    || string.IsNullOrEmpty(gname)
                    || !seenGnames.Add(gname)
                    || !GetNullableString(rec, "model", out model)
                    || !GetBool(rec, "robot", out robot)
                    || !GetNullableString(poc, "prefab",
                        out prefab))
                {
                    refusal = "keyframes[" + i
                        + "] malformed record";
                    return false;
                }
                string carrier = GetString(poc, "carrier");
                string playback = GetString(poc, "playback");
                bool pairing =
                    ((playback == "general"
                      || playback == "hand_existing")
                     && carrier == "moving_sm")
                    || (playback == "general"
                        && carrier == "building_graft")
                    || (playback == "stock_fallback"
                        && carrier == "stock_rig")
                    || (playback == "no_carrier"
                        && carrier == "none");
                if (!pairing)
                {
                    refusal = "keyframes[" + i + "] carrier "
                        + carrier + " / playback " + playback
                        + " pairing invalid";
                    return false;
                }
                var record = new KeyframeRecord
                {
                    Gname = gname,
                    Model = model,
                    Robot = robot,
                    Carrier = carrier,
                    Playback = playback,
                    Prefab = prefab,
                };
                JObject cycleObj = rec["cycle_anim"] as JObject;
                if (cycleObj != null)
                {
                    int cFrom, cTo;
                    float cS;
                    if (!GetInt(cycleObj, "from", out cFrom) ||
                        !GetInt(cycleObj, "to", out cTo) ||
                        !GetFloat(cycleObj, "cycle_s", out cS) ||
                        cFrom < 0 || cTo <= cFrom || cTo > 1000 ||
                        cS <= 0f || cS > 3600f)
                    {
                        // Dec 15 2026 L1 flight: Rotatinglight
                        // cycle_s=192 tripped the old 120 cap and
                        // refused the WHOLE sidecar, stock weapons
                        // level-wide. One bad cycle degrades that
                        // record only, loudly; sidecar stands.
                        Log("[D3Sidecar] keyframes[" + i + "] ("
                            + gname + ") cycle_anim malformed -- "
                            + "cycle OFF for this record only, "
                            + "sidecar stands.");
                    }
                    else
                    {
                        record.HasCycle = true;
                        record.CycleFrom = cFrom;
                        record.CycleTo = cTo;
                        record.CycleS = cS;
                        record.CycleSource =
                            GetString(cycleObj, "source");
                    }
                }
                JArray anims = rec["anims"] as JArray;
                JArray tracks = rec["tracks"] as JArray;
                JArray instances = rec["instances"] as JArray;
                if (anims == null || tracks == null
                    || instances == null
                    || (anims.Count == 0 && tracks.Count == 0))
                {
                    refusal = "keyframes[" + i
                        + "] anims/tracks/instances malformed "
                        + "or empty record";
                    return false;
                }
                for (int a = 0; a < anims.Count; a++)
                {
                    JObject anim = anims[a] as JObject;
                    int cls, idx, start, end;
                    float cycle;
                    string sound;
                    if (anim == null
                        || !GetInt(anim, "class", out cls)
                        || !GetInt(anim, "anim", out idx)
                        || !GetInt(anim, "start", out start)
                        || !GetInt(anim, "end", out end)
                        || !GetFloat(anim, "cycle_s", out cycle)
                        || !GetNullableString(anim, "sound",
                            out sound)
                        || cls < 0 || cls > 4
                        || idx < 0 || idx > 23
                        || start < 0 || end < start || end > 1000
                        || cycle <= 0f || cycle > 60f)
                    {
                        refusal = "keyframes[" + i + "] anims["
                            + a + "] malformed";
                        return false;
                    }
                    var animRec = new KeyframeAnimRecord
                    {
                        Class = cls, Anim = idx, Start = start,
                        End = end, CycleS = cycle, Sound = sound,
                    };
                    // Bot-voice slice (Dec 20 2026): optional
                    // playable anim sound. Absent = older
                    // sidecar (silent anim); present must
                    // validate like every sound record and
                    // name the same sound as the raw slot.
                    JToken soundRecToken = anim["sound_rec"];
                    if (soundRecToken != null &&
                        soundRecToken.Type != JTokenType.Null)
                    {
                        SoundRecord soundRec;
                        string soundRefusal;
                        if (!TryParseSoundRecord(soundRecToken,
                                "anim" + idx, true,
                                "keyframes[" + i + "] anims["
                                    + a + "]",
                                out soundRec, out soundRefusal) ||
                            soundRec == null ||
                            soundRec.Name != sound)
                        {
                            refusal = soundRefusal ??
                                ("keyframes[" + i + "] anims["
                                    + a + "] sound_rec name "
                                    + "disagrees with sound");
                            return false;
                        }
                        animRec.SoundRec = soundRec;
                    }
                    record.Anims.Add(animRec);
                }
                var seenSm = new HashSet<int>();
                for (int t = 0; t < tracks.Count; t++)
                {
                    JObject track = tracks[t] as JObject;
                    int sm;
                    JArray rani = track == null ? null
                        : track["rani"] as JArray;
                    JArray pani = track == null ? null
                        : track["pani"] as JArray;
                    if (track == null || rani == null
                        || pani == null
                        || !GetInt(track, "sm", out sm) || sm < 0
                        || !seenSm.Add(sm)
                        || (rani.Count == 0 && pani.Count == 0))
                    {
                        refusal = "keyframes[" + i + "] tracks["
                            + t + "] malformed";
                        return false;
                    }
                    var trackRec = new KeyframeTrackRecord
                    {
                        Sm = sm,
                    };
                    int prevFrame = -1;
                    for (int k = 0; k < rani.Count; k++)
                    {
                        JObject key = rani[k] as JObject;
                        int frame;
                        JArray quat = key == null ? null
                            : key["cum_quat"] as JArray;
                        if (key == null || quat == null
                            || quat.Count != 4
                            || !GetInt(key, "frame", out frame)
                            || frame < 0 || frame <= prevFrame)
                        {
                            refusal = "keyframes[" + i
                                + "] tracks[" + t + "] rani["
                                + k + "] malformed";
                            return false;
                        }
                        prevFrame = frame;
                        float[] q = new float[4];
                        double norm = 0;
                        for (int c = 0; c < 4; c++)
                        {
                            JToken elem = quat[c];
                            if (elem.Type != JTokenType.Integer
                                && elem.Type != JTokenType.Float)
                            {
                                refusal = "keyframes[" + i
                                    + "] cum_quat non-numeric";
                                return false;
                            }
                            double v = (double)elem;
                            if (double.IsNaN(v)
                                || double.IsInfinity(v))
                            {
                                refusal = "keyframes[" + i
                                    + "] cum_quat non-finite";
                                return false;
                            }
                            q[c] = (float)v;
                            norm += v * v;
                        }
                        if (norm < 0.98 || norm > 1.02)
                        {
                            refusal = "keyframes[" + i
                                + "] cum_quat not unit (norm2 "
                                + norm + ")";
                            return false;
                        }
                        trackRec.Rani.Add(new KeyframeRaniKey
                        {
                            Frame = frame,
                            CumQuat = new Quaternion(q[0], q[1],
                                                     q[2], q[3]),
                        });
                    }
                    prevFrame = -1;
                    for (int k = 0; k < pani.Count; k++)
                    {
                        JObject key = pani[k] as JObject;
                        int frame;
                        Vector3 pos;
                        if (key == null
                            || !GetInt(key, "frame", out frame)
                            || frame < 0 || frame <= prevFrame
                            || !GetPosArray(key["pos_m"], out pos))
                        {
                            refusal = "keyframes[" + i
                                + "] tracks[" + t + "] pani["
                                + k + "] malformed";
                            return false;
                        }
                        prevFrame = frame;
                        trackRec.Pani.Add(new KeyframePaniKey
                        {
                            Frame = frame, PosM = pos,
                        });
                    }
                    record.Tracks.Add(trackRec);
                }
                for (int n = 0; n < instances.Count; n++)
                {
                    JObject inst = instances[n] as JObject;
                    int handle;
                    string name, type;
                    if (inst == null
                        || !GetNullableInt(inst, "handle",
                            out handle)
                        || !GetNullableString(inst, "name",
                            out name)
                        || !GetNullableString(inst, "type",
                            out type))
                    {
                        refusal = "keyframes[" + i
                            + "] instances[" + n + "] malformed";
                        return false;
                    }
                    var instRec = new KeyframeInstanceRecord
                    {
                        Handle = handle, Name = name, Type = type,
                    };
                    JToken posToken = inst["pos"];
                    if (posToken != null
                        && posToken.Type != JTokenType.Null)
                    {
                        Vector3 pos;
                        if (!GetPosArray(posToken, out pos))
                        {
                            refusal = "keyframes[" + i
                                + "] instances[" + n
                                + "] pos malformed";
                            return false;
                        }
                        instRec.Pos = pos;
                        instRec.HasPos = true;
                    }
                    record.Instances.Add(instRec);
                }
                data.Keyframes.Add(record);
            }
            return true;
        }

        // Optional guard-condition room AABB (event_in_room,
        // Dec 16 2026 tree-sitter wiring): exactly 6 finite
        // numbers or null. A malformed bounds reads null and
        // the core fails that guard closed, never open.
        private static float[] GetGuardBounds(JObject cond)
        {
            JArray arr = cond != null
                ? cond["bounds"] as JArray : null;
            if (arr == null || arr.Count != 6)
                return null;
            float[] bounds = new float[6];
            for (int i = 0; i < 6; i++)
            {
                try { bounds[i] = arr[i].Value<float>(); }
                catch { return null; }
                if (float.IsNaN(bounds[i]) ||
                    float.IsInfinity(bounds[i]))
                    return null;
            }
            return bounds;
        }

        private static bool IsValidGbLegMode(string mode)
        {
            return mode == "monotonic" || mode == "non_monotonic" ||
                mode == "ordered";
        }

        private static bool GetBoundedVec3(JToken tok, out Vector3 v)
        {
            v = Vector3.zero;
            if (!GetPosArray(tok, out v))
                return false;
            return Math.Abs(v.x) <= kGbCoordAbsMax &&
                   Math.Abs(v.y) <= kGbCoordAbsMax &&
                   Math.Abs(v.z) <= kGbCoordAbsMax;
        }

        private static bool IsSegInRange(int seg, int segCount)
        {
            return seg >= 0 && seg < segCount;
        }

        // Dec 22 2026 A/B sections: parse hand/universal sets by
        // reusing the fail-open parsers against aliased root keys,
        // then select the active set by guidebot_legs_mode.
        // Missing/malformed A/B sections fail open to the legacy
        // single set (hand on L1, universal elsewhere).
        private static void ParseGuidebotLegsAb(JObject root,
            SidecarData data)
        {
            try
            {
                if (root["guidebot_legs_universal"] == null ||
                    root["guidebot_legs_hand"] == null)
                    return;
                var savedLegs = data.GuidebotLegs;
                var savedCross = data.GuidebotCrossings;
                JToken savedLegTok = root["guidebot_legs"];
                JToken savedCrossTok = root["guidebot_crossings"];
                try
                {
                    root["guidebot_legs"] =
                        root["guidebot_legs_hand"].DeepClone();
                    if (root["guidebot_crossings_hand"] != null)
                        root["guidebot_crossings"] =
                            root["guidebot_crossings_hand"].DeepClone();
                    data.GuidebotLegs =
                        new List<GuidebotLegRecord>();
                    ParseGuidebotLegs(root, data);
                    ParseGuidebotCrossings(root, data);
                    data.GuidebotLegsHand = data.GuidebotLegs;
                    data.GuidebotCrossingsHand =
                        data.GuidebotCrossings;
                    root["guidebot_legs"] =
                        root["guidebot_legs_universal"].DeepClone();
                    if (root["guidebot_crossings_universal"] != null)
                        root["guidebot_crossings"] =
                            root["guidebot_crossings_universal"]
                                .DeepClone();
                    data.GuidebotLegs =
                        new List<GuidebotLegRecord>();
                    ParseGuidebotLegs(root, data);
                    ParseGuidebotCrossings(root, data);
                    data.GuidebotLegsUniversal = data.GuidebotLegs;
                    data.GuidebotCrossingsUniversal =
                        data.GuidebotCrossings;
                }
                finally
                {
                    root["guidebot_legs"] = savedLegTok;
                    root["guidebot_crossings"] = savedCrossTok;
                    data.GuidebotLegs = savedLegs;
                    data.GuidebotCrossings = savedCross;
                }
                data.GuidebotLegsAbAvailable =
                    data.GuidebotLegsHand.Count > 0 &&
                    data.GuidebotLegsUniversal.Count > 0;
                string mode = GetString(root, "guidebot_legs_mode");
                if (mode != "hand" && mode != "universal")
                    mode = "universal";
                if (data.GuidebotLegsAbAvailable &&
                    data.ApplyGuidebotLegsMode(mode))
                    Log("[D3Sidecar] guidebot legs A/B: hand=" +
                        data.GuidebotLegsHand.Count +
                        " universal=" +
                        data.GuidebotLegsUniversal.Count +
                        " active=" + data.GuidebotLegsMode +
                        " (F6 toggles, rollback=hand)");
            }
            catch (Exception ex)
            {
                Log("[D3Sidecar] FAIL-OPEN guidebot A/B parse: " +
                    ex.Message + "; legacy set stays active");
            }
        }

        private static void ParseGuidebotLegs(JObject root, SidecarData data)
        {
            JToken tok = root["guidebot_legs"];
            if (tok == null || tok.Type == JTokenType.Null)
                return;
            JArray arr = tok as JArray;
            if (arr == null)
            {
                data.GuidebotLegsRejected++;
                Log("[D3Sidecar] FAIL-OPEN guidebot_legs is not an array; " +
                    "section skipped, rest of sidecar loads");
                return;
            }
            for (int i = 0; i < arr.Count; i++)
            {
                try
                {
                    JObject rec = arr[i] as JObject;
                    if (rec == null)
                    {
                        data.GuidebotLegsRejected++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                            "] not an object; record skipped");
                        continue;
                    }
                    string name = GetString(rec, "name");
                    if (string.IsNullOrEmpty(name))
                    {
                        data.GuidebotLegsRejected++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                            "] missing name; record skipped");
                        continue;
                    }
                    string mode = GetString(rec, "mode");
                    if (rec["mode"] != null && rec["mode"].Type != JTokenType.Null)
                    {
                        if (!IsValidGbLegMode(mode))
                        {
                            data.GuidebotLegsRejected++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                                "] (" + name + ") invalid mode " +
                                (mode ?? "<null>") + "; record skipped");
                            continue;
                        }
                    }
                    else
                    {
                        mode = "monotonic";
                    }
                    float reachM = 2.0f;
                    if (rec["reach_m"] != null &&
                        rec["reach_m"].Type != JTokenType.Null)
                    {
                        if (!GetFloat(rec, "reach_m", out reachM) ||
                            reachM < kGbReachMinM || reachM > kGbReachMaxM)
                        {
                            data.GuidebotLegsRejected++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                                "] (" + name + ") reach_m out of bounds; " +
                                "record skipped");
                            continue;
                        }
                    }
                    bool reassert = (mode == "non_monotonic");
                    if (rec["reassert"] != null &&
                        rec["reassert"].Type != JTokenType.Null)
                    {
                        if (!GetBool(rec, "reassert", out reassert))
                        {
                            data.GuidebotLegsRejected++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                                "] (" + name + ") reassert not bool; " +
                                "record skipped");
                            continue;
                        }
                    }
                    JArray legsArr = rec["legs"] as JArray;
                    JArray ordArr = rec["ordered_segments"] as JArray;
                    JArray wpArr = rec["waypoints"] as JArray;
                    if (legsArr == null || wpArr == null ||
                        wpArr.Count == 0 || wpArr.Count > kGbMaxWaypoints ||
                        legsArr.Count > kGbMaxLegPairs ||
                        (ordArr != null && ordArr.Count > kGbMaxLegPairs) ||
                        (legsArr.Count == 0 && (ordArr == null || ordArr.Count < 2)))
                    {
                        data.GuidebotLegsRejected++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                            "] (" + name + ") legs/waypoints count out of bounds; " +
                            "record skipped");
                        continue;
                    }
                    var legRec = new GuidebotLegRecord
                    {
                        Name = name,
                        Mode = mode,
                        ReachM = reachM,
                        Reassert = reassert,
                        Reason = GetString(rec, "reason"),
                    };
                    bool ok = true;
                    for (int p = 0; p < legsArr.Count; p++)
                    {
                        JArray pair = legsArr[p] as JArray;
                        if (pair == null || pair.Count != 2 ||
                            pair[0].Type != JTokenType.Integer ||
                            pair[1].Type != JTokenType.Integer)
                        {
                            ok = false; break;
                        }
                        int a = (int)pair[0];
                        int b = (int)pair[1];
                        if (!IsSegInRange(a, data.SegmentCount) ||
                            !IsSegInRange(b, data.SegmentCount))
                        {
                            ok = false; break;
                        }
                        legRec.Legs.Add(new int[] { a, b });
                    }
                    if (ok && ordArr != null)
                    {
                        for (int s = 0; s < ordArr.Count; s++)
                        {
                            if (ordArr[s].Type != JTokenType.Integer)
                            {
                                ok = false; break;
                            }
                            int seg = (int)ordArr[s];
                            if (!IsSegInRange(seg, data.SegmentCount))
                            {
                                ok = false; break;
                            }
                            legRec.OrderedSegments.Add(seg);
                        }
                        if (ok && mode == "monotonic" &&
                            legRec.OrderedSegments.Count >= 2 &&
                            rec["mode"] == null)
                            legRec.Mode = "ordered";
                    }
                    if (ok)
                    {
                        for (int w = 0; w < wpArr.Count; w++)
                        {
                            Vector3 wp;
                            if (!GetBoundedVec3(wpArr[w], out wp))
                            {
                                ok = false; break;
                            }
                            legRec.Waypoints.Add(wp);
                        }
                    }
                    if (ok && rec["start_index_by_to_seg"] is JObject)
                    {
                        JObject smap = (JObject)rec["start_index_by_to_seg"];
                        foreach (JProperty kv in smap.Properties())
                        {
                            int kSeg;
                            if (int.TryParse(kv.Name, out kSeg) &&
                                kv.Value != null &&
                                kv.Value.Type == JTokenType.Integer)
                            {
                                int idxVal = (int)kv.Value;
                                if (idxVal >= 0 && idxVal < legRec.Waypoints.Count)
                                    legRec.StartIndexByToSeg[kSeg] = idxVal;
                            }
                        }
                    }
                    if (!ok)
                    {
                        data.GuidebotLegsRejected++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                            "] (" + name + ") segment or waypoint out of bounds; " +
                            "record skipped");
                        continue;
                    }
                    data.GuidebotLegs.Add(legRec);
                }
                catch (Exception ex)
                {
                    data.GuidebotLegsRejected++;
                    Log("[D3Sidecar] FAIL-OPEN guidebot_legs[" + i +
                        "] exception: " + ex.Message + "; record skipped");
                }
            }
        }

        private static void ParseGuidebotCrossings(JObject root, SidecarData data)
        {
            JToken tok = root["guidebot_crossings"];
            if (tok == null || tok.Type == JTokenType.Null)
                return;
            JObject obj = tok as JObject;
            if (obj == null)
            {
                Log("[D3Sidecar] FAIL-OPEN guidebot_crossings not an object; " +
                    "section skipped, rest of sidecar loads");
                return;
            }
            var gc = new GuidebotCrossingsRecord
            {
                Source = GetString(obj, "source") ?? "unknown",
            };
            int ver;
            if (GetInt(obj, "version", out ver) && ver > 0)
                gc.Version = ver;

            JArray dws = obj["doorways"] as JArray;
            if (dws != null)
            {
                for (int i = 0; i < dws.Count; i++)
                {
                    try
                    {
                        JObject r = dws[i] as JObject;
                        int fs, ts;
                        float near, far;
                        Vector3 cross;
                        if (r == null || !GetInt(r, "from_seg", out fs) ||
                            !GetInt(r, "to_seg", out ts) ||
                            !IsSegInRange(fs, data.SegmentCount) ||
                            !IsSegInRange(ts, data.SegmentCount) ||
                            !GetBoundedVec3(r["crossing"], out cross) ||
                            !GetFloat(r, "near", out near) ||
                            !GetFloat(r, "far", out far) ||
                            near < kGbDoorwayPushMin || near > kGbDoorwayPushMax ||
                            far < kGbDoorwayPushMin || far > kGbDoorwayPushMax)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.doorways[" +
                                i + "] malformed or out of bounds; record skipped");
                            continue;
                        }
                        var dwRec = new GuidebotDoorwayRecord
                        {
                            FromSeg = fs, ToSeg = ts, Crossing = cross,
                            Near = near, Far = far, Reason = GetString(r, "reason"),
                        };
                        bool appOk = true;
                        JArray appr = r["approach"] as JArray;
                        if (appr != null)
                        {
                            if (appr.Count > kGbMaxApproachWps)
                            {
                                appOk = false;
                            }
                            else
                            {
                                for (int k = 0; k < appr.Count; k++)
                                {
                                    Vector3 ap;
                                    if (!GetBoundedVec3(appr[k], out ap))
                                    {
                                        appOk = false; break;
                                    }
                                    dwRec.Approach.Add(ap);
                                }
                            }
                        }
                        if (!appOk)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.doorways[" +
                                i + "] approach out of bounds; record skipped");
                            continue;
                        }
                        gc.Doorways.Add(dwRec);
                    }
                    catch (Exception ex)
                    {
                        gc.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.doorways[" +
                            i + "] exception: " + ex.Message + "; record skipped");
                    }
                }
            }

            JArray rgs = obj["ridges"] as JArray;
            if (rgs != null)
            {
                for (int i = 0; i < rgs.Count; i++)
                {
                    try
                    {
                        JObject r = rgs[i] as JObject;
                        float zMin, zMax, climbY;
                        JArray lArr = r == null ? null : r["legs"] as JArray;
                        JArray wArr = r == null ? null : r["waypoints"] as JArray;
                        if (r == null || !GetFloat(r, "z_min", out zMin) ||
                            !GetFloat(r, "z_max", out zMax) ||
                            !GetFloat(r, "climb_y", out climbY) ||
                            Math.Abs(zMin) > kGbCoordAbsMax ||
                            Math.Abs(zMax) > kGbCoordAbsMax ||
                            Math.Abs(climbY) > kGbCoordAbsMax ||
                            zMin > zMax || lArr == null || wArr == null ||
                            lArr.Count == 0 || lArr.Count > kGbMaxLegPairs ||
                            wArr.Count == 0 || wArr.Count > kGbMaxWaypoints)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.ridges[" +
                                i + "] malformed or out of bounds; record skipped");
                            continue;
                        }
                        var rgRec = new GuidebotRidgeRecord
                        {
                            ZMin = zMin, ZMax = zMax, ClimbY = climbY,
                            Reason = GetString(r, "reason"),
                        };
                        bool ok = true;
                        for (int k = 0; k < lArr.Count; k++)
                        {
                            JArray pair = lArr[k] as JArray;
                            if (pair == null || pair.Count != 2 ||
                                pair[0].Type != JTokenType.Integer ||
                                pair[1].Type != JTokenType.Integer)
                            { ok = false; break; }
                            int a = (int)pair[0], b = (int)pair[1];
                            if (!IsSegInRange(a, data.SegmentCount) ||
                                !IsSegInRange(b, data.SegmentCount))
                            { ok = false; break; }
                            rgRec.Legs.Add(new int[] { a, b });
                        }
                        if (ok)
                        {
                            for (int k = 0; k < wArr.Count; k++)
                            {
                                Vector3 wp;
                                if (!GetBoundedVec3(wArr[k], out wp))
                                { ok = false; break; }
                                rgRec.Waypoints.Add(wp);
                            }
                        }
                        if (!ok)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.ridges[" +
                                i + "] legs/waypoints out of bounds; record skipped");
                            continue;
                        }
                        gc.Ridges.Add(rgRec);
                    }
                    catch (Exception ex)
                    {
                        gc.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.ridges[" +
                            i + "] exception: " + ex.Message + "; record skipped");
                    }
                }
            }

            JArray bls = obj["blocked_legs"] as JArray;
            if (bls != null)
            {
                for (int i = 0; i < bls.Count; i++)
                {
                    try
                    {
                        JObject r = bls[i] as JObject;
                        int a, b;
                        JArray det = r == null ? null : r["detour"] as JArray;
                        if (r == null || !GetInt(r, "seg_a", out a) ||
                            !GetInt(r, "seg_b", out b) ||
                            !IsSegInRange(a, data.SegmentCount) ||
                            !IsSegInRange(b, data.SegmentCount) ||
                            det == null || det.Count > kGbMaxDetourSegs)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.blocked_legs[" +
                                i + "] malformed or out of bounds; record skipped");
                            continue;
                        }
                        var blRec = new GuidebotBlockedLegRecord
                        {
                            SegA = a, SegB = b, Reason = GetString(r, "reason"),
                        };
                        bool ok = true;
                        for (int k = 0; k < det.Count; k++)
                        {
                            if (det[k].Type != JTokenType.Integer)
                            { ok = false; break; }
                            int s = (int)det[k];
                            if (!IsSegInRange(s, data.SegmentCount))
                            { ok = false; break; }
                            blRec.Detour.Add(s);
                        }
                        if (!ok)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.blocked_legs[" +
                                i + "] detour seg out of bounds; record skipped");
                            continue;
                        }
                        gc.BlockedLegs.Add(blRec);
                    }
                    catch (Exception ex)
                    {
                        gc.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.blocked_legs[" +
                            i + "] exception: " + ex.Message + "; record skipped");
                    }
                }
            }

            JArray dbs = obj["directed_blocks"] as JArray;
            if (dbs != null)
            {
                for (int i = 0; i < dbs.Count; i++)
                {
                    try
                    {
                        JObject r = dbs[i] as JObject;
                        int a, b;
                        JArray det = r == null ? null : r["detour"] as JArray;
                        if (r == null || !GetInt(r, "from_seg", out a) ||
                            !GetInt(r, "to_seg", out b) ||
                            !IsSegInRange(a, data.SegmentCount) ||
                            !IsSegInRange(b, data.SegmentCount) ||
                            det == null || det.Count > kGbMaxDetourSegs)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.directed_blocks[" +
                                i + "] malformed or out of bounds; record skipped");
                            continue;
                        }
                        var dbRec = new GuidebotDirectedBlockRecord
                        {
                            FromSeg = a, ToSeg = b, Reason = GetString(r, "reason"),
                        };
                        bool ok = true;
                        for (int k = 0; k < det.Count; k++)
                        {
                            if (det[k].Type != JTokenType.Integer)
                            { ok = false; break; }
                            int s = (int)det[k];
                            if (!IsSegInRange(s, data.SegmentCount))
                            { ok = false; break; }
                            dbRec.Detour.Add(s);
                        }
                        if (!ok)
                        {
                            gc.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.directed_blocks[" +
                                i + "] detour seg out of bounds; record skipped");
                            continue;
                        }
                        gc.DirectedBlocks.Add(dbRec);
                    }
                    catch (Exception ex)
                    {
                        gc.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN guidebot_crossings.directed_blocks[" +
                            i + "] exception: " + ex.Message + "; record skipped");
                    }
                }
            }

            data.GuidebotCrossings = gc;
        }

        private static void ParseNav(JObject root, SidecarData data)
        {
            JObject navObj = root["nav"] as JObject;
            if (navObj == null)
                return;
            var nav = new NavGraphRecord();
            JArray tslots = navObj["terrain_slots"] as JArray;
            if (tslots != null)
            {
                for (int i = 0; i < tslots.Count; i++)
                {
                    if (tslots[i] != null && tslots[i].Type == JTokenType.Integer)
                        nav.TerrainSlots.Add((int)tslots[i]);
                }
            }
            JObject slotsObj = navObj["slots"] as JObject;
            if (slotsObj != null)
            {
                foreach (JProperty kv in slotsObj.Properties())
                {
                    int roomNum;
                    JArray nodesArr = kv.Value as JArray;
                    if (!int.TryParse(kv.Name, out roomNum) || nodesArr == null)
                    {
                        nav.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN nav.slots[" + kv.Name +
                            "] malformed; slot skipped");
                        continue;
                    }
                    var nodeList = new List<NavNodeRecord>(nodesArr.Count);
                    for (int ni = 0; ni < nodesArr.Count; ni++)
                    {
                        JObject ndObj = nodesArr[ni] as JObject;
                        Vector3 pos;
                        if (ndObj == null || !GetBoundedVec3(ndObj["pos"], out pos))
                        {
                            nav.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN nav.slots[" + roomNum +
                                "][" + ni + "] bad pos; placeholder inserted");
                            nodeList.Add(null);
                            continue;
                        }
                        var ndRec = new NavNodeRecord { Pos = pos };
                        JArray eArr = ndObj["edges"] as JArray;
                        if (eArr != null)
                        {
                            for (int ei = 0; ei < eArr.Count; ei++)
                            {
                                JObject eObj = eArr[ei] as JObject;
                                int tr, ti, cost;
                                if (eObj == null ||
                                    !GetInt(eObj, "to_room", out tr) ||
                                    !GetInt(eObj, "to_index", out ti) || ti < 0 ||
                                    !GetInt(eObj, "cost", out cost) || cost <= 0)
                                {
                                    nav.RejectedCount++;
                                    Log("[D3Sidecar] FAIL-OPEN nav.slots[" + roomNum +
                                        "][" + ni + "].edges[" + ei +
                                        "] malformed; edge skipped");
                                    continue;
                                }
                                int fl = 0;
                                GetInt(eObj, "flags", out fl);
                                float mr = 0f;
                                GetFloat(eObj, "max_rad", out mr);
                                ndRec.Edges.Add(new NavEdgeRecord
                                {
                                    ToRoom = tr, ToIndex = ti,
                                    Flags = fl, Cost = cost, MaxRad = mr,
                                });
                                nav.TotalEdges++;
                            }
                        }
                        nodeList.Add(ndRec);
                        nav.TotalNodes++;
                    }
                    nav.Slots[roomNum] = nodeList;
                }
            }
            JArray hArr = navObj["handoffs"] as JArray;
            if (hArr != null)
            {
                for (int i = 0; i < hArr.Count; i++)
                {
                    try
                    {
                        JObject ho = hArr[i] as JObject;
                        int ts, on, ir, inNode;
                        Vector3 oPos, iPos;
                        if (ho == null ||
                            !GetInt(ho, "terrain_slot", out ts) ||
                            !GetInt(ho, "outdoor_node", out on) || on < 0 ||
                            !GetInt(ho, "indoor_room", out ir) ||
                            !GetInt(ho, "indoor_node", out inNode) || inNode < 0 ||
                            !GetBoundedVec3(ho["outdoor_pos"], out oPos) ||
                            !GetBoundedVec3(ho["indoor_pos"], out iPos))
                        {
                            nav.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN nav.handoffs[" + i +
                                "] malformed; handoff skipped");
                            continue;
                        }
                        int cOutIn = 1, cInOut = 1;
                        GetInt(ho, "cost_out_to_in", out cOutIn);
                        GetInt(ho, "cost_in_to_out", out cInOut);
                        int commitNode = -1, commitSeg = -1;
                        if (ho["commit_node"] != null &&
                            ho["commit_node"].Type == JTokenType.Integer)
                            commitNode = (int)ho["commit_node"];
                        if (ho["commit_seg"] != null &&
                            ho["commit_seg"].Type == JTokenType.Integer)
                        {
                            int cs = (int)ho["commit_seg"];
                            if (IsSegInRange(cs, data.SegmentCount))
                                commitSeg = cs;
                            else
                            {
                                nav.RejectedCount++;
                                Log("[D3Sidecar] FAIL-OPEN nav.handoffs[" + i +
                                    "] commit_seg " + cs + " out of range; handoff skipped");
                                continue;
                            }
                        }
                        Vector3 cPos;
                        bool hasCPos = GetBoundedVec3(ho["commit_pos"], out cPos);
                        bool dynGate = false;
                        if (ho["dynamic_gating"] != null &&
                            ho["dynamic_gating"].Type == JTokenType.Boolean)
                            dynGate = (bool)ho["dynamic_gating"];
                        NavBlockerRefRecord bref = null;
                        JObject bo = ho["blocker_ref"] as JObject;
                        if (bo != null)
                        {
                            Vector3 bp;
                            int bIdx = -1;
                            float bDist = 0f;
                            if (GetBoundedVec3(bo["pos"], out bp))
                            {
                                GetInt(bo, "index", out bIdx);
                                GetFloat(bo, "dist_m", out bDist);
                                bref = new NavBlockerRefRecord
                                {
                                    Kind = GetString(bo, "kind"),
                                    Index = bIdx,
                                    Pos = bp,
                                    DistM = bDist,
                                };
                            }
                        }
                        nav.Handoffs.Add(new NavHandoffRecord
                        {
                            TerrainSlot = ts, OutdoorNode = on,
                            IndoorRoom = ir, IndoorNode = inNode,
                            CostOutToIn = cOutIn, CostInToOut = cInOut,
                            OutdoorPos = oPos, IndoorPos = iPos,
                            CommitNode = commitNode, CommitSeg = commitSeg,
                            CommitPos = cPos, HasCommitPos = hasCPos,
                            BlockerRef = bref, DynamicGating = dynGate,
                        });
                    }
                    catch (Exception ex)
                    {
                        nav.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN nav.handoffs[" + i +
                            "] exception: " + ex.Message + "; handoff skipped");
                    }
                }
            }
            JArray cArr = navObj["chains"] as JArray;
            if (cArr != null)
            {
                for (int i = 0; i < cArr.Count; i++)
                {
                    try
                    {
                        JObject co = cArr[i] as JObject;
                        int fh, th, cost, hops;
                        JArray nds = co == null ? null : co["nodes"] as JArray;
                        if (co == null ||
                            !GetInt(co, "from_handoff", out fh) ||
                            !GetInt(co, "to_handoff", out th) ||
                            fh < 0 || fh >= nav.Handoffs.Count ||
                            th < 0 || th >= nav.Handoffs.Count ||
                            !GetInt(co, "cost", out cost) || cost <= 0 ||
                            !GetInt(co, "hops", out hops) || hops < 1 ||
                            nds == null || nds.Count < 2)
                        {
                            nav.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN nav.chains[" + i +
                                "] malformed or dangling handoff ref; chain skipped");
                            continue;
                        }
                        var cRec = new NavChainRecord
                        {
                            FromHandoff = fh, ToHandoff = th,
                            Cost = cost, Hops = hops,
                        };
                        JArray cts = co["terrain_slots"] as JArray;
                        if (cts != null)
                            for (int k = 0; k < cts.Count; k++)
                                if (cts[k].Type == JTokenType.Integer)
                                    cRec.TerrainSlots.Add((int)cts[k]);
                        bool ok = true;
                        for (int k = 0; k < nds.Count; k++)
                        {
                            JArray pair = nds[k] as JArray;
                            if (pair == null || pair.Count != 2 ||
                                pair[0].Type != JTokenType.Integer ||
                                pair[1].Type != JTokenType.Integer)
                            { ok = false; break; }
                            int r = (int)pair[0], ni = (int)pair[1];
                            List<NavNodeRecord> slotList;
                            if (!nav.Slots.TryGetValue(r, out slotList) ||
                                slotList == null || ni < 0 || ni >= slotList.Count ||
                                slotList[ni] == null)
                            { ok = false; break; }
                            cRec.Nodes.Add(new int[] { r, ni });
                        }
                        if (!ok)
                        {
                            nav.RejectedCount++;
                            Log("[D3Sidecar] FAIL-OPEN nav.chains[" + i +
                                "] dangling node ref; chain skipped");
                            continue;
                        }
                        nav.Chains.Add(cRec);
                    }
                    catch (Exception ex)
                    {
                        nav.RejectedCount++;
                        Log("[D3Sidecar] FAIL-OPEN nav.chains[" + i +
                            "] exception: " + ex.Message + "; chain skipped");
                    }
                }
            }
            data.Nav = nav;
        }

        private static string GetString(JObject obj, string field)
        {
            JToken token = obj[field];
            if (token == null || token.Type != JTokenType.String)
                return null;
            return (string)token;
        }

        private static bool GetInt(JObject obj, string field, out int value)
        {
            value = 0;
            JToken token = obj[field];
            if (token == null || token.Type != JTokenType.Integer)
                return false;
            long raw = (long)token;
            if (raw < int.MinValue || raw > int.MaxValue)
                return false;
            value = (int)raw;
            return true;
        }


        // Dec 30 Wave D exact gunpoints parse: additive,
        // malformed degrades this record's geometry to
        // null (bounds approx stands), never refuses the
        // record or sidecar.
        private static void ParseGunpointGeometry(
            JObject rec, BotWeaponsRecord bw)
        {
            try
            {
                JObject geo = rec["gunpoint_geometry"]
                    as JObject;
                if (geo == null) return;
                JArray gps = geo["gunpoints"] as JArray;
                JArray bats = geo["batteries"] as JArray;
                if (gps == null || bats == null
                    || gps.Count == 0 || gps.Count > 64
                    || bats.Count > 21)
                    return;
                var points = new float[gps.Count][];
                var parents = new int[gps.Count];
                for (int i = 0; i < gps.Count; i++)
                {
                    JObject gp = gps[i] as JObject;
                    Vector3 pt;
                    if (gp == null || !GetPosArray(
                            gp["point_m"], out pt))
                        return;
                    points[i] = new[] { pt.x, pt.y, pt.z };
                    int parent;
                    parents[i] = GetNullableInt(gp,
                        "parent", out parent) ? parent : -1;
                }
                var maps = new int[bats.Count][];
                for (int b = 0; b < bats.Count; b++)
                {
                    JObject bat = bats[b] as JObject;
                    JArray idx = bat != null
                        ? bat["gp_index"] as JArray : null;
                    if (idx == null || idx.Count > 8)
                        return;
                    maps[b] = new int[idx.Count];
                    for (int j = 0; j < idx.Count; j++)
                    {
                        int v = (int)idx[j];
                        if (v < 0 || v >= gps.Count)
                            return;
                        maps[b][j] = v;
                    }
                }
                bw.GunpointPointsM = points;
                bw.GunpointParents = parents;
                bw.BatteryGpIndex = maps;
                bw.GunpointModel = GetString(geo, "model");
            }
            catch (Exception ex)
            {
                Log("[D3Sidecar] gunpoint_geometry parse " +
                    "failed for " + bw.Gname +
                    " (approx stands): " + ex.Message);
            }
        }

        // robots[].ai deep validation (Wave 3 Slice 1):
        // absent/null/inactive = null record (stock brain).
        // Present+active must carry an overload object whose
        // fields are null or finite numbers inside the
        // converter's clamped ranges; anything else is
        // malformed data and refuses the sidecar whole
        // (contract pattern), never a guessed brain.
        private static bool TryParseRobotAi(JToken token,
            string where, out RobotAiRecord rec,
            out string refusal)
        {
            rec = null;
            refusal = null;
            if (token == null || token.Type == JTokenType.Null)
                return true;
            JObject obj = token as JObject;
            bool active;
            if (obj == null ||
                !GetBool(obj, "consumer_active", out active))
            {
                refusal = where + " ai malformed";
                return false;
            }
            if (!active)
                return true;
            JObject ov = obj["overload"] as JObject;
            if (ov == null)
            {
                refusal = where + " ai.overload is not an object";
                return false;
            }
            var ai = new RobotAiRecord();
            bool ok =
                GetNullableFloatInRange(ov, "fov_deg", 0f, 360f,
                    out ai.FovDeg) &&
                GetNullableFloatInRange(ov, "combat_speed", 0f,
                    60f, out ai.CombatSpeed) &&
                GetNullableFloatInRange(ov, "approach_speed", 0f,
                    60f, out ai.ApproachSpeed) &&
                GetNullableFloatInRange(ov, "path_speed", 0f,
                    60f, out ai.PathSpeed) &&
                GetNullableFloatInRange(ov, "dodge_speed", 0f,
                    40f, out ai.DodgeSpeed) &&
                GetNullableFloatInRange(ov, "backoff_speed",
                    -60f, 0f, out ai.BackoffSpeed) &&
                GetNullableFloatInRange(ov, "backoff_dist", 0f,
                    60f, out ai.BackoffDist) &&
                GetNullableBool(ov, "legal_backoff",
                    out ai.LegalBackoff) &&
                GetNullableBool(ov, "legal_runaway",
                    out ai.LegalRunaway) &&
                GetNullableFloatInRange(ov, "lead_scale", 0f, 1f,
                    out ai.LeadScale) &&
                GetNullableFloatInRange(ov, "firing_spread_deg",
                    0f, 15f, out ai.FiringSpreadDeg) &&
                GetNullableFloatInRange(ov, "awaken_scale", 0f,
                    1f, out ai.AwakenScale) &&
                GetNullableFloatInRange(ov, "pathfind_scale",
                    0.5f, 1.5f, out ai.PathfindScale) &&
                GetNullableFloatInRange(ov, "sight_m", 0f,
                    1000f, out ai.SightM) &&
                GetNullableFloatInRange(ov, "track_m", 0f,
                    1000f, out ai.TrackM) &&
                GetNullableFloatInRange(ov, "weapon_range_m",
                    0f, 2000f, out ai.WeaponRangeM);
            if (!ok)
            {
                refusal = where +
                    " ai.overload field malformed or out of range";
                return false;
            }
            // Raw movement class (Dec 15 2026): optional,
            // census-carried since Wave 3; when present it
            // must be a sane D3 enum or the sidecar refuses
            // whole (never a guessed movement class).
            JObject raw = obj["raw"] as JObject;
            if (raw != null)
            {
                // Evader goal/dodge raw fields (Dec 15
                // 2026): optional, census-carried since
                // Wave 3; present-but-malformed refuses
                // the sidecar whole, same contract as
                // movement_type below.
                if (raw["ai_type"] != null)
                {
                    int at;
                    if (!GetInt(raw, "ai_type", out at) ||
                        at < 0 || at > 8)
                    {
                        refusal = where +
                            " ai.raw.ai_type malformed";
                        return false;
                    }
                    ai.AiType = at;
                }
                if (raw["ai_flags"] != null)
                {
                    int af;
                    if (!GetInt(raw, "ai_flags", out af))
                    {
                        refusal = where +
                            " ai.raw.ai_flags malformed";
                        return false;
                    }
                    ai.AiFlags = af;
                }
                bool rawOk =
                    GetNullableFloatInRange(raw,
                        "dodge_percent", 0f, 2f,
                        out ai.DodgePercent) &&
                    GetNullableFloatInRange(raw,
                        "circle_distance", 0f, 500f,
                        out ai.CircleDistanceRaw) &&
                    GetNullableFloatInRange(raw, "fov",
                        -1f, 1f, out ai.FovCos) &&
                    GetNullableFloatInRange(raw,
                        "life_preservation", 0f, 2f,
                        out ai.LifePreservation) &&
                    GetNullableFloatInRange(raw,
                        "max_delta_vel", 0f, 1000f,
                        out ai.MaxDeltaVel) &&
                    GetNullableFloatInRange(raw,
                        "max_vel", 0f, 500f,
                        out ai.MaxVelRaw) &&
                    GetNullableFloatInRange(raw,
                        "attack_vel_percent", 0f, 4f,
                        out ai.AttackVelPercent) &&
                    GetNullableFloatInRange(raw,
                        "flee_vel_percent", 0f, 4f,
                        out ai.FleeVelPercent) &&
                    GetNullableFloatInRange(raw,
                        "aggression", 0f, 2f,
                        out ai.Aggression) &&
                    GetNullableFloatInRange(raw,
                        "roaming", 0f, 2f,
                        out ai.Roaming) &&
                    GetNullableFloatInRange(raw,
                        "curiousity", 0f, 2f,
                        out ai.Curiousity) &&
                    GetNullableFloatInRange(raw,
                        "fire_spread", 0f, 1f,
                        out ai.FireSpreadRaw) &&
                    GetNullableFloatInRange(raw,
                        "max_turn_rate", 0f, 131072f,
                        out ai.MaxTurnRateRaw) &&
                    GetNullableFloatInRange(raw,
                        "dodge_vel_percent", 0f, 4f,
                        out ai.DodgeVelPercent);
                if (!rawOk)
                {
                    refusal = where +
                        " ai.raw evader field malformed" +
                        " or out of range";
                    return false;
                }
                int mt, ms;
                if (raw["movement_type"] != null)
                {
                    if (!GetInt(raw, "movement_type", out mt) ||
                        mt < 0 || mt > 4)
                    {
                        refusal = where +
                            " ai.raw.movement_type malformed";
                        return false;
                    }
                    ai.MovementType = mt;
                }
                if (raw["movement_subtype"] != null)
                {
                    if (!GetInt(raw, "movement_subtype",
                                out ms) || ms < 0 || ms > 6)
                    {
                        refusal = where +
                            " ai.raw.movement_subtype malformed";
                        return false;
                    }
                    ai.MovementSubtype = ms;
                }
            }
            JToken sc = obj["script_class"];
            if (sc != null && sc.Type != JTokenType.Null)
            {
                if (sc.Type != JTokenType.String)
                {
                    refusal = where +
                        " ai.script_class malformed";
                    return false;
                }
                ai.ScriptClass = (string)sc;
            }
            JObject ta = obj["turret_aim"] as JObject;
            if (ta != null)
            {
                int ysm, psm;
                float pfov;
                if (!GetInt(ta, "yaw_sm", out ysm)
                    || ysm < 0 || ysm > 64
                    || !GetInt(ta, "pitch_sm", out psm)
                    || psm < 0 || psm > 64
                    || !GetFloat(ta, "pitch_fov_deg",
                        out pfov)
                    || pfov <= 0f || pfov > 360f)
                {
                    refusal = where +
                        " ai.turret_aim malformed";
                    return false;
                }
                ai.TurretYawSm = ysm;
                ai.TurretPitchSm = psm;
                ai.TurretPitchFovDeg = pfov;
                JToken tm = ta["model"];
                if (tm != null
                    && tm.Type == JTokenType.String)
                    ai.TurretModel = (string)tm;
                float? yrps, prps;
                if (GetNullableFloatInRange(ta, "yaw_rps",
                        0f, 10f, out yrps))
                    ai.TurretYawRps = yrps;
                if (GetNullableFloatInRange(ta, "pitch_rps",
                        0f, 10f, out prps))
                    ai.TurretPitchRps = prps;
            }
            JObject bf = ov["biased_flight"] as JObject;
            if (bf != null)
            {
                float? imp, bmin, bmax;
                bool? bflag;
                if (GetNullableFloatInRange(bf,
                        "importance", 0f, 10f, out imp)
                    && GetNullableFloatInRange(bf,
                        "min_m", -100f, 1000f, out bmin)
                    && GetNullableFloatInRange(bf,
                        "max_m", -100f, 1000f, out bmax)
                    && GetNullableBool(bf, "flag",
                        out bflag))
                {
                    ai.BiasedImportance = imp;
                    ai.BiasedMinM = bmin;
                    ai.BiasedMaxM = bmax;
                    ai.BiasedFlag = bflag == true;
                }
            }
            rec = ai;
            return true;
        }

        private static bool GetNullableFloatInRange(JObject obj,
            string field, float lo, float hi, out float? value)
        {
            value = null;
            JToken token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            float v;
            if (!GetFloat(obj, field, out v) || v < lo || v > hi)
                return false;
            value = v;
            return true;
        }

        private static bool GetNullableBool(JObject obj,
            string field, out bool? value)
        {
            value = null;
            JToken token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            bool v;
            if (!GetBool(obj, field, out v))
                return false;
            value = v;
            return true;
        }

        private static bool GetBool(JObject obj, string field,
            out bool value)
        {
            value = false;
            JToken token = obj[field];
            if (token == null || token.Type != JTokenType.Boolean)
                return false;
            value = (bool)token;
            return true;
        }

        private static bool GetPos(JObject rec, out Vector3 pos)
        {
            return GetPosArray(rec["pos"], out pos);
        }

        private static bool GetPosArray(JToken token, out Vector3 pos)
        {
            pos = Vector3.zero;
            JArray array = token as JArray;
            if (array == null || array.Count != 3)
                return false;
            float[] xyz = new float[3];
            for (int i = 0; i < 3; i++)
            {
                JToken elem = array[i];
                if (elem.Type != JTokenType.Integer &&
                    elem.Type != JTokenType.Float)
                    return false;
                double v = (double)elem;
                if (double.IsNaN(v) || double.IsInfinity(v))
                    return false;
                xyz[i] = (float)v;
            }
            pos = new Vector3(xyz[0], xyz[1], xyz[2]);
            return true;
        }

        // Non-negative finite number field (door kinematics
        // travels/durations): absent, non-numeric, NaN/infinite,
        // or negative is malformed data and fails validation.
        private static bool GetNonNegativeFloat(JObject obj,
            string field, out float value)
        {
            value = 0f;
            JToken token = obj[field];
            if (token == null ||
                (token.Type != JTokenType.Integer &&
                 token.Type != JTokenType.Float))
                return false;
            double v = (double)token;
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0.0)
                return false;
            value = (float)v;
            return true;
        }

        // Finite number field (slide/speed may be negative):
        // absent or non-numeric fails, caller decides if that is
        // malformed or a default.
        private static bool GetFloat(JObject obj, string field,
            out float value)
        {
            value = 0f;
            JToken token = obj[field];
            if (token == null ||
                (token.Type != JTokenType.Integer &&
                 token.Type != JTokenType.Float))
                return false;
            double v = (double)token;
            if (double.IsNaN(v) || double.IsInfinity(v))
                return false;
            value = (float)v;
            return true;
        }

        // String-or-null field: absent or JSON null reads as null
        // (the contract's "name or null" fields); any other JSON
        // type is malformed data and fails validation.
        // Pure (verifier) Dec 30: extra.target_gname
        // (play_anim carrier) overrides target.gname
        // only when present; absent extra must not
        // clobber the generic identity (Tugship).
        internal static string MergeTargetGname(
            string existing, string extra)
        {
            return string.IsNullOrEmpty(extra)
                ? existing : extra;
        }

        // Pure (verifier) Dec 30 boss-revive2: Dallas
        // ai_follow_path physical derivation. The Dec 29
        // scripted-actor consumer (EnsureScriptedActor +
        // graft-entity rail) executes untyped object
        // targets carrying name+gname+pos (tug, rescue
        // shuttle, frigate/tanker/covert class), but the
        // Dec 24 physical-honesty mirror never learned
        // that class: converter-credited physical=true
        // records disagreed with the mirror and were
        // SKIPPED at parse (L6 actions 102/103/250/254,
        // every tug follow-path; Jason flight Dec 30:
        // tug spawned visible, never descended, pickup
        // and level-end chain starved). Untyped object
        // without gname (Meteor1) stays recorded-only.
        internal static bool FollowPathPhysical(
            string op, string targetKind,
            string targetType, bool hasName,
            bool hasGname, bool hasPos)
        {
            if (op != "ai_follow_path" &&
                op != "ai_follow_path_simple")
                return false;
            if (targetKind == "saved_handle" ||
                targetKind == "event_object")
                return true;
            if (targetKind != "object")
                return false;
            if (targetType == "ENEMY" ||
                targetType == "BUILDING")
                return true;
            // Dec 30 Wave C escort identity: CLUTTER /
            // PROP_CLUTTER locomotion targets (L15 lava
            // planes) ride the same scripted-actor rail
            // as untyped Covert/PrisonShip.
            return (targetType == null ||
                    targetType == "CLUTTER" ||
                    targetType == "PROP_CLUTTER") &&
                hasName && hasGname && hasPos;
        }

        private static bool GetNullableString(JObject obj, string field,
            out string value)
        {
            value = null;
            JToken token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            if (token.Type != JTokenType.String)
                return false;
            value = (string)token;
            return true;
        }

        // Full MTCN carry fields (Dec 21 2026): prods[] as
        // "name:kind", sounds[], status/spawn_random,
        // emit_reason. Fail-open per field; absent on older
        // sidecars leaves the defaults.
        private static void ParseMatcenCarry(JObject rec,
            MatcenRecord mrec)
        {
            try
            {
                JArray prods = rec["prods"] as JArray;
                if (prods != null)
                {
                    foreach (JToken tok in prods)
                    {
                        JObject p = tok as JObject;
                        if (p == null)
                            continue;
                        string pname = GetString(p, "name");
                        string kind = GetString(p, "kind");
                        if (pname != null)
                        {
                            mrec.Prods.Add(pname + ":" +
                                (kind ?? "unknown"));
                            float ptime;
                            if (!GetFloat(p, "time",
                                    out ptime) || ptime < 0f)
                                ptime = 0f;
                            int pmax, pprio;
                            if (!GetInt(p, "max", out pmax))
                                pmax = -1;
                            if (!GetInt(p, "priority",
                                    out pprio))
                                pprio = 0;
                            mrec.ProdSlots.Add(new ProdSlot
                            {
                                Name = pname,
                                Kind = kind ?? "unknown",
                                Time = ptime,
                                Max = pmax,
                                Priority = pprio,
                            });
                        }
                    }
                }
                JArray sounds = rec["sounds"] as JArray;
                if (sounds != null)
                {
                    foreach (JToken tok in sounds)
                    {
                        if (tok != null &&
                            tok.Type == JTokenType.String)
                            mrec.Sounds.Add((string)tok);
                    }
                }
                int status;
                if (GetInt(rec, "status", out status))
                    mrec.Status = status;
                JToken sr = rec["spawn_random"];
                if (sr != null &&
                    sr.Type == JTokenType.Boolean)
                    mrec.SpawnRandom = (bool)sr;
                string reason;
                if (GetNullableString(rec, "emit_reason",
                        out reason))
                    mrec.EmitReason = reason;
                int maxAlive, controlType;
                if (GetInt(rec, "max_alive_children",
                        out maxAlive))
                    mrec.MaxAliveChildren = maxAlive;
                if (GetInt(rec, "control_type",
                        out controlType))
                    mrec.ControlType = controlType;
            }
            catch (Exception)
            {
                // Carry is additive; never refuse the record.
            }
        }

        // Integer-or-null field, -1 when absent/null.
        private static bool GetNullableInt(JObject obj, string field,
            out int value)
        {
            value = -1;
            JToken token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            return GetInt(obj, field, out value);
        }

        // segnum field: -1 when absent/null, else an int inside
        // the level's segment count.
        private static bool GetSegnum(JObject rec, int segmentCount,
            out int segnum)
        {
            segnum = -1;
            JToken token = rec["segnum"];
            if (token == null || token.Type == JTokenType.Null)
                return true;
            return GetInt(rec, "segnum", out segnum) &&
                segnum >= 0 && segnum < segmentCount;
        }

        // Alarm audio names are bare file names resolved next to
        // GameMod.dll; a path (or traversal) in the sidecar is
        // malformed data, not a load instruction.
        private static bool IsBareFileName(string s)
        {
            return !string.IsNullOrEmpty(s) &&
                s.IndexOf('/') < 0 && s.IndexOf('\\') < 0 &&
                s != "." && s != "..";
        }

        private static bool IsSha256Hex(string s)
        {
            if (s == null || s.Length != 64)
                return false;
            foreach (char c in s)
            {
                bool hex = (c >= '0' && c <= '9') ||
                           (c >= 'a' && c <= 'f') ||
                           (c >= 'A' && c <= 'F');
                if (!hex)
                    return false;
            }
            return true;
        }
    }
}
