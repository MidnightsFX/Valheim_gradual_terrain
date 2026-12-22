using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using ValheimAutoTest;

// Mono's JIT skips its access checks for an assembly that asks for SkipVerification, which is what lets this reach
// the game's private members through the publicized references.
#pragma warning disable CS0618
[assembly: System.Security.Permissions.SecurityPermission(System.Security.Permissions.SecurityAction.RequestMinimum, SkipVerification = true)]
#pragma warning restore CS0618

namespace GradualTerrainAutoTest {
    // GradualTerrain's in-game checks; the .csproj says how to run them.
    [BepInPlugin("gradualterrain.autotest", "GradualTerrain tests", "0.1.0")]
    [BepInDependency(AutoTest.Guid)]
    [BepInDependency(Mod)]
    public class Plugin : BaseUnityPlugin {
        private const string Mod = "MidnightsFX.GradualTerrain";

        // The harness sends no input, so the scroll wheel and the modifier key are faked here.
        private static float fakeScroll;
        private static bool fakeModifier;

        private static Vector3 spot;
        private static ItemDrop.ItemData pickaxe;

        private static Player Me => Player.m_localPlayer;
        private static bool Voxheim => Chainloader.PluginInfos.ContainsKey("com.bogey.voxheim");

        private void Awake() {
            Harmony harmony = new Harmony("gradualterrain.autotest");
            harmony.Patch(AccessTools.Method(typeof(ZInput), nameof(ZInput.GetMouseScrollWheel)), postfix: new HarmonyMethod(typeof(Plugin), nameof(FakeScroll)));
            harmony.Patch(AccessTools.Method(typeof(ZInput), nameof(ZInput.GetKey)), postfix: new HarmonyMethod(typeof(Plugin), nameof(FakeKey)));

            AutoTest.AddWorldStep("setup", Setup);
            if (Voxheim) {
                AutoTest.AddWorldStep("scroll and hint", ScrollAndHint);
                AutoTest.AddWorldStep("voxheim spheres", Spheres);
            } else if (AutoTest.Role == "") {
                AutoTest.AddWorldStep("scroll and hint", ScrollAndHint);
                AutoTest.AddWorldStep("dig range", DigRange);
                AutoTest.AddWorldStep("hoe bumps", HoeBumps);
            } else {
                AutoTest.AddWorldStep("multiplayer", Multiplayer);
            }
        }

        private static void FakeScroll(ref float __result) => __result += fakeScroll;

        private static void FakeKey(KeyCode key, ref bool __result) {
            if (fakeModifier && key == KeyCode.LeftAlt) { __result = true; }
        }

        private static ConfigEntry<T> Setting<T>(string section, string key) {
            Chainloader.PluginInfos[Mod].Instance.Config.TryGetEntry(section, key, out ConfigEntry<T> entry);
            return entry;
        }

        private static ConfigEntry<bool> ScrollAllowed => Setting<bool>("Pickaxe", "EnablePickaxeRangeScroll");

        private static string SaveKey => Voxheim ? "GradualTerrain.DigRadius" : "GradualTerrain.SmoothingRange";

        private static string Saved => Me.m_customData.TryGetValue(SaveKey, out string value) ? value : "max";

        private static void Choose(string value) {
            if (value == null) { Me.m_customData.Remove(SaveKey); } else { Me.m_customData[SaveKey] = value; }
        }

        private static void Check(bool ok, string what) {
            AutoTest.Log($"{(ok ? "ok" : "FAILED")}: {what}");
            if (!ok) { AutoTest.Fail(what); }
        }

        private static IEnumerator Setup() {
            EnvMan.instance.SetForceEnvironment("Clear");
            EnvMan.instance.m_debugTimeOfDay = true;
            EnvMan.instance.m_debugTime = 0.5f;
            if (AutoTest.Role == "client1") {
                yield return HostsSpot();
            } else {
                Check(FindSpot(out spot), "found flat land");
                AutoTest.Signal("gt_spot", FormattableString.Invariant($"{spot.x} {spot.z}"));
            }
            yield return Go(spot + new Vector3(0f, 0f, -12f));
            yield return new WaitForSecondsRealtime(Voxheim ? 25f : 6f);

            pickaxe = Me.GetInventory().GetAllItems().FirstOrDefault(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "PickaxeIron")
                ?? Me.GetInventory().AddItem("PickaxeIron", 1, 1, 0, 0L, "", false);
            Me.UnequipAllItems();
            Me.EquipItem(pickaxe);
            Choose(null);
            TerrainOp op = pickaxe.m_shared.m_spawnOnHitTerrain.GetComponentInChildren<TerrainOp>();
            AutoTest.Log($"pickaxe operation {op.name}: {JsonUtility.ToJson(op.m_settings)}");
            yield return new WaitForSecondsRealtime(2f);
        }

        // A client doesn't know the world's locations, so it would settle on another spot than the host.
        private static IEnumerator HostsSpot() {
            bool told = false;
            yield return AutoTest.WaitSignal("gt_spot", 180f, ok => told = ok);
            yield return new WaitForSecondsRealtime(1f);
            Check(told, "the host found flat land");
            if (!told) { yield break; }
            string[] at = File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("VALHEIM_TEST_SYNC"), "gt_spot")).Split(' ');
            spot = new Vector3(float.Parse(at[0], CultureInfo.InvariantCulture), 0f, float.Parse(at[1], CultureInfo.InvariantCulture));
        }

        private static IEnumerator Notch(float amount, bool modifier) {
            fakeModifier = modifier;
            yield return null;
            fakeScroll = amount;
            yield return null;
            fakeScroll = 0f;
            yield return null;
            fakeModifier = false;
            yield return null;
        }

        private static TMP_Text Hint() {
            foreach (TMP_Text text in KeyHints.instance.GetComponentsInChildren<TMP_Text>()) {
                if (text.text.Contains("Smoothing range") || text.text.Contains("Dig radius")) { return text; }
            }
            return null;
        }

        private static IEnumerator ScrollAndHint() {
            string max = Voxheim ? "3 m" : "60 m";
            string[] steps = Voxheim ? new[] { "2.5", "2", "1.5", "1", "1" } : new[] { "55", "50", "45", "40", "35" };
            Check(Hint() != null && Hint().text.Contains(max), $"the hint shows the server's {max}: '{Hint()?.text}'");
            AutoTest.Shot("hint_max");
            yield return new WaitForSecondsRealtime(0.5f);

            GameCamera camera = GameCamera.instance;
            camera.m_distance = 4f;
            foreach (string step in steps) {
                yield return Notch(-1f, true);
                Check(Saved == step, $"scrolling down gives {step}: {Saved}");
            }
            Check(Mathf.Approximately(camera.m_distance, 4f), $"scrolling with the modifier leaves the camera alone: {camera.m_distance}");
            AutoTest.Shot("hint_scrolled");
            yield return new WaitForSecondsRealtime(0.5f);
            Check(Hint() != null && Hint().text.Contains(steps[4] + " m"), $"the hint follows: '{Hint()?.text}'");

            yield return Notch(-1f, false);
            Check(Saved == steps[4], $"scrolling without the modifier changes nothing: {Saved}");
            Check(!Mathf.Approximately(camera.m_distance, 4f), $"and zooms the camera: {camera.m_distance}");
            for (int i = 0; i < 8; i++) { yield return Notch(1f, true); }
            Check(Saved == "max", $"scrolling back up follows the server again: {Saved}");

            if (!Voxheim) {
                Choose("1");
                yield return Notch(-1f, true);
                yield return Notch(-1f, true);
                Check(Saved == "0", $"the lowest is 0: {Saved}");
            }

            Choose(steps[2]);
            ScrollAllowed.Value = false;
            yield return Notch(-1f, true);
            Check(Hint() == null, "no hint when the server turns scrolling off");
            Check(Saved == steps[2], $"no scrolling either: {Saved}");
            ScrollAllowed.Value = true;

            Me.UnequipItem(pickaxe);
            yield return new WaitForSecondsRealtime(1f);
            Check(Hint() == null, "no hint without a pickaxe");
            Me.EquipItem(pickaxe);
            Choose(null);
            yield return new WaitForSecondsRealtime(1f);
        }

        private static float Ground(float x, float z) => ZoneSystem.instance.GetGroundHeight(new Vector3(x, 0f, z), out float h) ? h : float.NaN;

        private static void Dig(Vector3 at) {
            Attack.SpawnOnHitTerrain(at, pickaxe.m_shared.m_spawnOnHitTerrain, Me, 0f, pickaxe, null);
        }

        private static IEnumerator DigDown(Vector3 at, float depth) {
            float start = Ground(at.x, at.z);
            for (int i = 0; i < 30 && start - Ground(at.x, at.z) < depth; i++) {
                Dig(new Vector3(at.x, Ground(at.x, at.z), at.z));
                yield return new WaitForSecondsRealtime(0.4f);
            }
            AutoTest.Log($"dug {start - Ground(at.x, at.z):F2} m down");
        }

        private static float[] Profile(Vector3 at) {
            float[] heights = new float[21];
            for (int i = 0; i < heights.Length; i++) { heights[i] = Ground(at.x + i, at.z); }
            return heights;
        }

        private static float[] Lowered(float[] before, float[] after) {
            float[] change = before.Select((h, i) => h - after[i]).ToArray();
            AutoTest.Log($"lowered by distance: {string.Join(" ", change.Select(c => c.ToString("F2")))}");
            return change;
        }

        private static IEnumerator DigRange() {
            // Four holes far enough apart that a 5 m or 0 m range never reaches the next one.
            (string choice, bool allowed, int reach)[] cases = { ("0", true, 2), ("5", true, 5), ("5", false, 99), (null, true, 99) };
            for (int i = 0; i < cases.Length; i++) {
                (string choice, bool allowed, int reach) = cases[i];
                Vector3 at = spot + new Vector3(0f, 0f, i * 14f);
                Choose(choice);
                ScrollAllowed.Value = allowed;
                float[] before = Profile(at);
                yield return DigDown(at, 6f);
                yield return new WaitForSecondsRealtime(1f);
                float[] change = Lowered(before, Profile(at));
                string label = $"range {choice ?? "max"}, scrolling {(allowed ? "on" : "off")}";
                if (reach == 99) {
                    Check(change[8] > 0.5f, $"{label}: smoothed 8 m away ({change[8]:F2})");
                } else {
                    Check(change.Skip(reach + 2).All(c => Mathf.Abs(c) < 0.05f), $"{label}: nothing moved beyond {reach} m");
                    Check(reach < 5 || change[4] > 2f, $"{label}: smoothed 4 m away ({change[4]:F2})");
                }
                yield return Look($"range_{choice ?? "max"}_{(allowed ? "on" : "off")}", at);
            }
            ScrollAllowed.Value = true;
            Choose(null);
        }

        private static IEnumerator Look(string name, Vector3 at) {
            float y = WorldGenerator.instance.GetHeight(at.x, at.z);
            GameCamera.instance.enabled = false;
            Transform view = GameCamera.instance.m_camera.transform;
            view.position = new Vector3(at.x + 9f, y + 9f, at.z - 9f);
            view.rotation = Quaternion.LookRotation(new Vector3(at.x, y - 2f, at.z) - view.position);
            yield return new WaitForSecondsRealtime(1f);
            AutoTest.Shot(name);
            yield return new WaitForSecondsRealtime(0.5f);
            GameCamera.instance.enabled = true;
        }

        // Ground the hoe smoothed holds part of its height apart from the level, and must end up on the slope as well.
        private static IEnumerator HoeBumps() {
            Vector3 at = spot + new Vector3(-26f, 0f, 0f);
            TerrainComp comp = Heightmap.FindHeightmap(at).GetAndCreateTerrainCompiler();
            comp.m_hmap.WorldToVertex(at + new Vector3(4f, 0f, 0f), out int x, out int y);
            int index = y * (comp.m_width + 1) + x;
            comp.m_smoothDelta[index] = 1f;
            comp.m_modifiedHeight[index] = true;
            comp.Save();
            comp.m_hmap.Poke();
            yield return new WaitForSecondsRealtime(1f);
            yield return DigDown(at, 6f);
            yield return new WaitForSecondsRealtime(1f);

            int centre = index - 4;
            float level = comp.m_hmap.GetHeight(x, y) - comp.m_hmap.GetHeight(x - 4, y);
            AutoTest.Log($"bump: level {comp.m_levelDelta[index]:F2} smooth {comp.m_smoothDelta[index]:F2}, {level:F2} above the centre ({comp.m_levelDelta[centre]:F2})");
            Check(level < 4.6f * 0.5f, $"the hoe's bump is on the slope: {level:F2} above the centre 4 m away");
        }

        // The host owns the ground, the client digs it with a range of its own.
        private static IEnumerator Multiplayer() {
            bool host = AutoTest.Role == "host";
            Vector3 near = spot + new Vector3(0f, 0f, 14f);
            if (host) {
                Heightmap.FindHeightmap(spot).GetAndCreateTerrainCompiler();
                Heightmap.FindHeightmap(near).GetAndCreateTerrainCompiler();
                yield return new WaitForSecondsRealtime(2f);
            }
            yield return Meet("ready");
            yield return new WaitForSecondsRealtime(3f);

            foreach (string choice in new[] { "5", null }) {
                Vector3 at = choice == null ? near : spot;
                float[] before = Profile(at);
                yield return Meet("before" + choice);
                if (!host) {
                    TerrainComp comp = TerrainComp.FindTerrainCompiler(at);
                    Check(comp != null && !comp.IsOwner(), "the host owns the ground the client digs");
                    Choose(choice);
                    yield return DigDown(at, 6f);
                }
                yield return Meet("dug" + choice);
                yield return new WaitForSecondsRealtime(4f);
                float[] change = Lowered(before, Profile(at));
                Check(change[0] > 5f, $"{AutoTest.Role}: the dig arrived ({change[0]:F2})");
                if (choice == null) {
                    Check(change[8] > 0.5f, $"{AutoTest.Role}: max range smoothed 8 m away ({change[8]:F2})");
                } else {
                    Check(change[4] > 2f && change.Skip(7).All(c => Mathf.Abs(c) < 0.05f), $"{AutoTest.Role}: a range of 5 stopped at 5 m");
                }
            }

            if (host) { ScrollAllowed.Value = false; }
            yield return Meet("off");
            yield return new WaitForSecondsRealtime(4f);
            Check(!ScrollAllowed.Value, $"{AutoTest.Role}: scrolling is off for everyone");
            Check(Hint() == null, $"{AutoTest.Role}: and its hint is gone");
            yield return Meet("done");
            if (host) { ScrollAllowed.Value = true; }
        }

        private static IEnumerator Meet(string name) {
            AutoTest.Signal($"gt_{name}_{AutoTest.Role}");
            bool met = false;
            yield return AutoTest.WaitSignal($"gt_{name}_{(AutoTest.Role == "host" ? "client1" : "host")}", 180f, ok => met = ok);
            if (!met) { AutoTest.Fail($"the other game never reached '{name}'"); }
        }

        private static IEnumerator Spheres() {
            int stones = Stones();
            foreach ((string choice, float radius, float dx) in new[] { (null, 3f, 0f), ("1.5", 1.5f, 14f) }) {
                Choose(choice);
                Vector3 at = spot + new Vector3(Mathf.Round(dx), 0f, 0f);
                at.y = Ground(at.x, at.z);
                float[] before = Profile(at);
                Dig(at);
                yield return new WaitForSecondsRealtime(4f);
                float[] change = Lowered(before, Profile(at));
                Check(Mathf.Abs(change[0] - radius) < 0.6f, $"radius {radius}: {change[0]:F2} deep in the middle");
                int half = Mathf.FloorToInt(radius * 0.7f);
                float expected = Mathf.Sqrt(radius * radius - half * half);
                Check(Mathf.Abs(change[half] - expected) < 0.8f, $"radius {radius}: {change[half]:F2} deep {half} m out, a sphere is {expected:F2}");
                Check(change.Skip(Mathf.CeilToInt(radius) + 1).Take(6).All(c => Mathf.Abs(c) < 0.1f), $"radius {radius}: nothing dug outside the sphere");
                yield return Look($"sphere_{radius}", at);
            }

            // Voxheim keeps one sample a metre, so the smallest sphere can fall between them.
            Choose("1");
            for (int i = 0; i < 3; i++) {
                Vector3 small = spot + new Vector3(-8.5f, 0f, 6f * i + 0.5f);
                for (int swing = 0; swing < 3; swing++) {
                    small.y = Ground(small.x, small.z);
                    Dig(small);
                    yield return new WaitForSecondsRealtime(3f);
                    float dug = small.y - Ground(small.x, small.z);
                    Check(dug > 0.2f, $"radius 1: swing {swing + 1} dug {dug:F2} m");
                }
            }

            // A pit with a wall to dig sideways into: the ground above the new hole has to stay.
            Choose(null);
            Vector3 pit = spot + new Vector3(0f, 0f, 18f);
            float surface = Ground(pit.x, pit.z);
            for (int i = 0; i < 4; i++) {
                Dig(new Vector3(pit.x, Ground(pit.x, pit.z), pit.z));
                yield return new WaitForSecondsRealtime(3f);
            }
            float floor = Ground(pit.x, pit.z);
            Vector3 eye = new Vector3(pit.x, floor + 2f, pit.z);
            int mask = LayerMask.GetMask("terrain");
            Check(Physics.Raycast(eye, Vector3.right, out RaycastHit wall, 30f, mask), "the pit has a wall");
            Check(surface - wall.point.y > 5f, $"the wall is hit {surface - wall.point.y:F2} m below the surface");
            float roof = Ground(wall.point.x + 1f, wall.point.z);
            Dig(wall.point);
            yield return new WaitForSecondsRealtime(4f);
            Physics.Raycast(eye, Vector3.right, out RaycastHit deeper, 30f, mask);
            Check(Mathf.Abs(deeper.distance - wall.distance - 3f) < 0.8f, $"the wall moved back {deeper.distance - wall.distance:F2} m");
            float after = Ground(wall.point.x + 1f, wall.point.z);
            Check(Mathf.Abs(after - roof) < 0.1f, $"the ground above stayed ({roof - after:F2} m lower)");
            AutoTest.Log($"{Stones() - stones} stones dropped by 16 swings");

            int column = AutoTest.FindLog("Voxheim found: pickaxes dig spheres").Count;
            Check(column == 1, "GradualTerrain found Voxheim");
            yield return Look("cave", pit);
        }

        private static int Stones() => ItemDrop.s_instances.Where(i => i != null && i.name.StartsWith("Stone")).Sum(i => i.m_itemData.m_stack);

        private static IEnumerator Go(Vector3 to) {
            for (float t = 0f; t < 120f; t += 1f) {
                Me.m_godMode = true;
                Me.m_ghostMode = true;
                Me.m_debugFly = true;
                Vector3 at = Me.transform.position;
                if (!Me.IsTeleporting()) {
                    if (Mathf.Abs(at.x - to.x) + Mathf.Abs(at.z - to.z) < 8f) { yield break; }
                    Me.TeleportTo(new Vector3(to.x, WorldGenerator.instance.GetHeight(to.x, to.z) + 3f, to.z), Quaternion.LookRotation(Vector3.forward), true);
                }
                yield return new WaitForSeconds(1f);
            }
            AutoTest.Fail("never got to the test spot");
        }

        // The flattest dry land near the world's centre, inside one zone and away from locations.
        private static bool FindSpot(out Vector3 found) {
            WorldGenerator wg = WorldGenerator.instance;
            const Heightmap.Biome mild = Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest | Heightmap.Biome.Plains;
            float flattest = 12f;
            int taken = 0, wrongBiome = 0, low = 0, steep = 0;
            found = Vector3.zero;
            for (int ring = 4; ring < 60 && flattest > 5f; ring++) {
                for (int iz = -ring; iz <= ring; iz++) {
                    for (int ix = -ring; ix <= ring; ix++) {
                        if (Mathf.Max(Mathf.Abs(ix), Mathf.Abs(iz)) != ring) { continue; }
                        Vector3 c = new Vector3(ix * 64f, 0f, iz * 64f - 18f);
                        if (ZoneSystem.instance.m_locationInstances.ContainsKey(ZoneSystem.GetZone(c))) { taken++; continue; }
                        float lo = float.MaxValue, hi = float.MinValue;
                        for (float x = -30f; x <= 24f; x += 6f) {
                            for (float z = -12f; z <= 48f; z += 6f) {
                                if ((wg.GetBiome(c.x + x, c.z + z) & mild) == 0) { lo = -100f; }
                                float h = wg.GetHeight(c.x + x, c.z + z);
                                lo = Mathf.Min(lo, h);
                                hi = Mathf.Max(hi, h);
                            }
                        }
                        if (lo <= -100f) {
                            wrongBiome++;
                        } else if (lo < 32f) {
                            low++;
                        } else if (hi - lo >= flattest) {
                            steep++;
                        } else {
                            flattest = hi - lo;
                            found = c;
                        }
                    }
                }
            }
            AutoTest.Log($"test spot {found}, {flattest:F1} m between its lowest and highest ground; passed over {taken} with locations, {wrongBiome} in other biomes, {low} low, {steep} steeper");
            return flattest < 12f;
        }
    }
}
