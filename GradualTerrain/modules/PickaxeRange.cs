using HarmonyLib;
using System.Globalization;
using UnityEngine;

namespace GradualTerrain.modules {
    // How far a pickaxe swing smooths, or with Voxheim how large a sphere it digs. The server sets the largest value
    // and each player scrolls theirs down from it; the choice is saved with the character.
    internal static class PickaxeRange {
        // Marks the range appended to a dig. Vanilla ignores whatever follows the operation's prefab hash.
        private const int RangeMarker = 0x47545231;

        private static bool swinging;
        private static int? receivedRange;
        private static float scrolled;

        private static string SaveKey => VoxheimCompat.IsLoaded ? "GradualTerrain.DigRadius" : "GradualTerrain.SmoothingRange";
        private static float Min => VoxheimCompat.IsLoaded ? 1f : 0f;
        private static float Max => VoxheimCompat.IsLoaded ? ValConfig.VoxheimDigRadius.Value : ValConfig.AdjustmentRange.Value;

        internal static bool Adjustable => ValConfig.EnablePickaxeRangeScroll.Value && Max > Min && (!VoxheimCompat.IsLoaded || VoxheimCompat.DigsSpheres);

        internal static string Label => VoxheimCompat.IsLoaded ? "$gradualterrain_dig_radius" : "$gradualterrain_smoothing_range";

        internal static bool HoldsPickaxe(Player player) {
            return player != null && player.GetRightItem()?.m_shared.m_skillType == Skills.SkillType.Pickaxes;
        }

        internal static float Selected(Player player) {
            if (Adjustable && player.m_customData.TryGetValue(SaveKey, out string saved)
                && float.TryParse(saved, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) {
                return Mathf.Clamp(value, Min, Max);
            }
            return Max;
        }

        // The range for the dig being applied: the digger's, as far as the server's settings allow it.
        internal static int ForReceivedDig() {
            int max = ValConfig.AdjustmentRange.Value;
            return ValConfig.EnablePickaxeRangeScroll.Value && receivedRange.HasValue ? Mathf.Clamp(receivedRange.Value, 0, max) : max;
        }

        internal static void Step(Player player, int direction) {
            float current = Selected(player);
            float next;
            if (VoxheimCompat.IsLoaded) {
                next = current + direction * 0.5f;
            } else if (direction > 0) {
                next = current + (current >= 10f ? 5f : 1f);
            } else {
                next = current > 10f ? Mathf.Max(10f, current - 5f) : current - 1f;
            }
            next = Mathf.Clamp(next, Min, Max);

            // At the maximum nothing is saved, so the player keeps following the server's setting when it changes.
            if (next >= Max) {
                player.m_customData.Remove(SaveKey);
            } else {
                player.m_customData[SaveKey] = next.ToString(CultureInfo.InvariantCulture);
            }
            player.Message(MessageHud.MessageType.Center, $"{Label}: {next:0.#} m");
        }

        private static bool TakesScroll(Player player) {
            KeyCode modifier = ValConfig.PickaxeRangeModifierKey.Value;
            return Adjustable && HoldsPickaxe(player) && player.TakeInput() && !Hud.IsPieceSelectionVisible() && !Hud.InRadial()
                && (modifier == KeyCode.None || ZInput.GetKey(modifier));
        }

        [HarmonyPatch(typeof(Player), nameof(Player.Update))]
        private static class ScrollPatch {
            private static void Postfix(Player __instance) {
                if (__instance != Player.m_localPlayer) { return; }
                if (!TakesScroll(__instance)) {
                    scrolled = 0f;
                    return;
                }
                // Smooth-scrolling wheels and touchpads report many small amounts for one notch.
                scrolled += ZInput.GetMouseScrollWheel();
                if (Mathf.Abs(scrolled) <= __instance.m_scrollAmountThreshold) { return; }
                Step(__instance, scrolled > 0f ? 1 : -1);
                scrolled = 0f;
            }
        }

        [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.UpdateCamera))]
        private static class CameraZoomPatch {
            private static void Prefix(GameCamera __instance, out float __state) {
                __state = __instance.m_zoomSens;
                if (TakesScroll(Player.m_localPlayer)) { __instance.m_zoomSens = 0f; }
            }

            private static void Finalizer(GameCamera __instance, float __state) {
                __instance.m_zoomSens = __state;
            }
        }

        // The terrain operation runs inside this call, so everything it does until the end belongs to the swing.
        [HarmonyPatch(typeof(Attack), nameof(Attack.SpawnOnHitTerrain))]
        private static class SwingPatch {
            private static void Prefix(Character character, ItemDrop.ItemData weapon) {
                swinging = character != null && character == Player.m_localPlayer && weapon?.m_shared.m_skillType == Skills.SkillType.Pickaxes;
            }

            private static void Finalizer() {
                swinging = false;
            }
        }

        // A dig is applied by the owner of the terrain tile, often another player, so the digger's range goes with it.
        [HarmonyPatch(typeof(TerrainOp.Settings))]
        private static class DigMessagePatches {
            [HarmonyPostfix]
            [HarmonyPatch(nameof(TerrainOp.Settings.Serialize))]
            private static void AppendRange(ZPackage pkg) {
                if (!swinging || !Adjustable || VoxheimCompat.IsLoaded) { return; }
                pkg.Write(RangeMarker);
                pkg.Write(Mathf.RoundToInt(Selected(Player.m_localPlayer)));
            }

            [HarmonyPostfix]
            [HarmonyPatch(nameof(TerrainOp.Settings.Deserialize))]
            private static void ReadRange(ZPackage pkg) {
                receivedRange = null;
                int start = pkg.GetPos();
                if (pkg.Size() - start < 2 * sizeof(int)) { return; }
                if (pkg.ReadInt() == RangeMarker) {
                    receivedRange = pkg.ReadInt();
                } else {
                    pkg.SetPos(start);
                }
            }
        }

        // Voxheim turns the operation into a request to the server in a prefix of its own, which has to see the new radius.
        [HarmonyPatch(typeof(TerrainOp), nameof(TerrainOp.Awake))]
        private static class VoxheimRadiusPatch {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(TerrainOp __instance) {
                TerrainOp.Settings settings = __instance.m_settings;
                if (!swinging || !VoxheimCompat.DigsSpheres || !settings.m_raise || settings.m_raiseDelta >= 0f) { return; }
                // Voxheim's own surface dig, which is a column and not a sphere.
                if (ZInput.GetButton("Run") || ZInput.GetButton("JoyRun")) { return; }

                float radius = Selected(Player.m_localPlayer);
                // The swing was only checked against wards at the vanilla radius.
                if (radius > settings.m_raiseRadius && !PrivateArea.CheckAccess(__instance.transform.position, radius, flash: false)) { return; }
                settings.m_raiseRadius = radius;
            }
        }
    }
}
