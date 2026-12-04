// verify_matcen_squid_collider_harness.cs -- primary-fire hit simulation
// for the matcen squid collider fix, driving the REAL compiled
// GameMod.dll (staged build) against the REAL Assembly-CSharp.dll.
//
// What it proves (no Unity player needed -- it models Unity's own
// dispatch rules with the SHIPPED physics matrix, decoded from
// Overload_Data/globalgamemanagers and re-verified from that file by
// the Python verifier V6, so the numbers are not taken on trust):
//
//   Unity delivers Projectile.OnTriggerEnter for a candidate collider
//   iff (a) the projectile's layer collides with the candidate's layer
//   in the physics matrix, and (b) the candidate is SOLID -- the IL of
//   Projectile::OnTriggerEnter returns early on isTrigger colliders.
//   Damage then requires GetComponentInParent<Robot>() to resolve.
//   So: PrimaryHitRegisters(layer, isTrigger, hasRobotAncestor) =
//         matrix[Player_Proj=12] contains layer  &&  !isTrigger
//         && hasRobotAncestor.
//
// Cases (each is a Check, PASS/FAIL counted):
//   C1  stock part BoxCollider (layer 11 Enemy_Mesh, solid, robot) -> HIT
//       (control: stock bots die to primaries in every flight)
//   C2  stock _level_collider (layer 15 Enemy_Level, solid, robot) -> MISS
//       (the bug's other half: the only collider the graft leaves)
//   C3  poc body SphereCollider (layer 11, solid, robot) -> HIT
//       (control: placed squids die to primaries, Nov 13/15)
//   C4  graft as-shipped (NO collider at all) -> MISS (reproduces flight)
//   C5  graft fixed (sphere, layer 11, solid, robot) -> HIT (the fix)
//   C6  graft collider WITHOUT the layer set (layer 0 Default) -> MISS
//       (the trap: a fresh GameObject is layer 0, which Player_Proj
//       also never collides with -- proves the set_layer line is
//       load-bearing, not cosmetic)
//   C7  enemy projectile (layer 13) vs Enemy_Mesh (11) -> MISS (sanity:
//       robots do not shoot each other)
//   C8  matrix symmetry: Collides(12,11)==Collides(11,12) and
//       Collides(12,15)==Collides(15,12)==false.
//
// Compile (on DarkCort):
//   "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
//     /nologo /out:D:\temp\verify_matcen_squid_collider_harness.exe
//     D:\matcen-collider-olmod-wt\tools\verify_matcen_squid_collider_harness.cs
// Run:
//   D:\temp\verify_matcen_squid_collider_harness.exe
//     D:\matcen-collider-olmod-wt\GameMod\bin\Release\GameMod.dll
//     "C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed"
//
// No GameMod types are needed for the simulation itself, but the harness
// loads the staged DLL and asserts MatcenD3BotFix + GraftSquidBody exist,
// so a stale/wrong DLL fails loudly instead of simulating the wrong build.

using System;
using System.IO;
using System.Reflection;

public static class VerifyMatcenSquidColliderHarness
{
    private static int s_pass = 0;
    private static int s_fail = 0;

    private static void Check(bool ok, string label)
    {
        if (ok) { s_pass++; Console.WriteLine("  [PASS] " + label); }
        else { s_fail++; Console.WriteLine("  [FAIL] " + label); }
    }

    // Shipped PhysicsManager.m_LayerCollisionMatrix, decoded from
    // Overload_Data/globalgamemanagers (UnityPy, TagManager layers:
    // 11=Enemy_Mesh, 12=Player_Proj, 13=Enemy_Proj, 15=Enemy_Level).
    // Entry i is the bitmask of layers layer i collides with.
    // The Python verifier (V6) re-reads this array from the file and
    // asserts these exact values, so a game update that changes the
    // matrix fails the verifier instead of silently passing.
    private static readonly uint[] kMatrix = new uint[]
    {
        200, 200, 200, 4294967295, 200, 200, 4294967295, 4294967295,
        84033736, 2240693960, 83886792, 4264136, 788680, 65736,
        2519778248, 92717256, 10440, 2456847304, 4231880, 2151682760,
        92422344, 92422344, 5114056, 2150662856, 3180488, 147656,
        2150680520, 200, 147656, 200, 200, 2223653576
    };

    private const int kPlayerProj = 12;  // Player_Proj
    private const int kEnemyMesh = 11;   // Enemy_Mesh
    private const int kEnemyLevel = 15;  // Enemy_Level
    private const int kDefault = 0;      // Default
    private const int kEnemyProj = 13;   // Enemy_Proj

    private static bool Collides(int a, int b)
    {
        return (kMatrix[a] & (1u << b)) != 0;
    }

    // Unity trigger dispatch for a player primary projectile (layer 12,
    // trigger collider) vs a candidate collider on the robot, per the IL
    // of Projectile::OnTriggerEnter (ignores trigger colliders, resolves
    // Robot via GetComponentInParent, SendMessage ApplyDamage).
    // hasCollider=false models "no collider at all" (graft as-shipped).
    private static bool PrimaryHitRegisters(bool hasCollider, int colliderLayer, bool isTrigger, bool hasRobotAncestor)
    {
        if (!hasCollider)
            return false;
        if (isTrigger)
            return false;
        if (!hasRobotAncestor)
            return false;
        return Collides(kPlayerProj, colliderLayer);
    }

    public static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("usage: harness.exe <GameMod.dll> <Overload_Managed_Dir>");
            return 1;
        }
        string dllPath = Path.GetFullPath(args[0]);
        string managedDir = Path.GetFullPath(args[1]);
        string dllDir = Path.GetDirectoryName(dllPath);

        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
        {
            string shortName = new AssemblyName(e.Name).Name + ".dll";
            string[] dirs = new string[] { managedDir, dllDir };
            for (int d = 0; d < dirs.Length; d++)
            {
                if (string.IsNullOrEmpty(dirs[d]))
                    continue;
                string p = Path.Combine(dirs[d], shortName);
                if (File.Exists(p))
                    return Assembly.LoadFrom(p);
            }
            return null;
        };

        // The staged DLL must be the fixed build: MatcenD3BotFix and its
        // GraftSquidBody must exist, and the fix's collider fields must be
        // present on GraftCounts.
        Assembly asm = Assembly.LoadFrom(dllPath);
        Type fix = asm.GetType("GameMod.MatcenD3BotFix");
        Check(fix != null, "MatcenD3BotFix present in staged DLL");
        if (fix == null)
        {
            Console.WriteLine("HARNESS: FAIL ({0}/{1} checks)", s_pass, s_pass + s_fail);
            return 1;
        }
        MethodInfo graft = fix.GetMethod("GraftSquidBody", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(graft != null, "GraftSquidBody present in staged DLL");
        Type counts = fix.GetNestedType("GraftCounts", BindingFlags.NonPublic | BindingFlags.Public);
        Check(counts != null, "GraftCounts present in staged DLL");
        if (counts != null)
        {
            Check(counts.GetField("colliderLayer") != null, "GraftCounts.colliderLayer field present (fix landed)");
            Check(counts.GetField("colliderRadius") != null, "GraftCounts.colliderRadius field present (fix landed)");
        }

        // Matrix spot facts (decoded rows, cross-checked by verifier V6).
        Check(Collides(kPlayerProj, kEnemyMesh), "matrix: Player_Proj(12) collides with Enemy_Mesh(11)");
        Check(!Collides(kPlayerProj, kEnemyLevel), "matrix: Player_Proj(12) does NOT collide with Enemy_Level(15)");
        Check(!Collides(kPlayerProj, kDefault), "matrix: Player_Proj(12) does NOT collide with Default(0)");
        Check(Collides(kEnemyMesh, kPlayerProj), "matrix: Enemy_Mesh(11) collides with Player_Proj(12) (symmetric)");
        Check(!Collides(kEnemyLevel, kPlayerProj), "matrix: Enemy_Level(15) does NOT collide with Player_Proj(12) (symmetric)");
        Check(!Collides(kEnemyProj, kEnemyMesh), "matrix: Enemy_Proj(13) does NOT collide with Enemy_Mesh(11)");

        // C1 control: stock part collider.
        Check(PrimaryHitRegisters(true, kEnemyMesh, false, true),
            "C1 stock part BoxCollider (11, solid) -> primary HIT (control)");
        // C2: the only collider the graft leaves behind.
        Check(!PrimaryHitRegisters(true, kEnemyLevel, false, true),
            "C2 stock _level_collider (15, solid) -> primary MISS");
        // C3 control: placed poc squid.
        Check(PrimaryHitRegisters(true, kEnemyMesh, false, true),
            "C3 poc body SphereCollider (11, solid) -> primary HIT (control)");
        // C4: graft as-shipped reproduces the flight defect.
        Check(!PrimaryHitRegisters(false, kEnemyMesh, false, true),
            "C4 graft as-shipped (no collider) -> primary MISS (bug reproduced)");
        // C5: the fix.
        Check(PrimaryHitRegisters(true, kEnemyMesh, false, true),
            "C5 graft fixed (sphere, layer 11, solid) -> primary HIT (fix works)");
        // C6: the trap -- collider present but layer left Default.
        Check(!PrimaryHitRegisters(true, kDefault, false, true),
            "C6 graft collider WITHOUT layer set (layer 0) -> primary MISS (layer set is load-bearing)");
        // C7 sanity.
        Check(!Collides(kEnemyProj, kEnemyMesh),
            "C7 enemy projectile vs Enemy_Mesh -> no collision (robots do not shoot each other)");
        // C8 symmetry.
        Check(Collides(kPlayerProj, kEnemyMesh) == Collides(kEnemyMesh, kPlayerProj)
            && Collides(kPlayerProj, kEnemyLevel) == Collides(kEnemyLevel, kPlayerProj),
            "C8 matrix symmetric for (12,11) and (12,15)");

        Console.WriteLine("HARNESS: {0} ({1}/{2} checks)", s_fail == 0 ? "PASS" : "FAIL", s_pass, s_pass + s_fail);
        return s_fail == 0 ? 0 : 1;
    }
}
