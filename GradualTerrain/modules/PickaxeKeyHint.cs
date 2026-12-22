using HarmonyLib;
using Jotunn.Managers;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;

namespace GradualTerrain.modules {
    // "Smoothing range: 15 m [Left Alt] + (mouse wheel)", next to the attack hints while a pickaxe is held.
    [HarmonyPatch(typeof(KeyHints), nameof(KeyHints.UpdateHints))]
    internal static class PickaxeKeyHint {
        private static GameObject row;
        private static TMP_Text label;
        private static TMP_Text key;
        private static GameObject keyBackground;
        private static GameObject plus;
        private static KeyHints failedOn;

        internal static void AddTranslations() {
            LocalizationManager.Instance.GetLocalization().AddTranslation("English", new Dictionary<string, string> {
                { "gradualterrain_smoothing_range", "Smoothing range" },
                { "gradualterrain_dig_radius", "Dig radius" },
            });
        }

        private static void Postfix(KeyHints __instance) {
            bool show = __instance.m_combatHints != null && __instance.m_combatHints.activeSelf
                && PickaxeRange.Adjustable && PickaxeRange.HoldsPickaxe(Player.m_localPlayer);
            if (!show) {
                if (row != null) { row.SetActive(false); }
                return;
            }
            // The row goes away with the HUD it was added to, when the player leaves the world.
            if (row == null && !TryCreateRow(__instance)) { return; }

            row.SetActive(true);
            label.text = $"{Localization.instance.Localize(PickaxeRange.Label)}: {PickaxeRange.Selected(Player.m_localPlayer):0.#} m";
            KeyCode modifier = ValConfig.PickaxeRangeModifierKey.Value;
            keyBackground.SetActive(modifier != KeyCode.None);
            plus.SetActive(modifier != KeyCode.None);
            key.text = Regex.Replace(modifier.ToString(), "(?<=[a-z])(?=[A-Z0-9])", " ");
        }

        // Built from the "Dodge" row (key + key), with the mouse wheel of the build hints' "rotate" as the second key.
        private static bool TryCreateRow(KeyHints hints) {
            if (failedOn == hints) { return false; }

            Transform rows = KeyboardRows(hints.m_combatHints);
            Transform template = rows != null ? rows.Find("Dodge") : null;
            Transform wheel = KeyboardRows(hints.m_buildHints)?.Find("rotate/mousew_icon");
            if (template == null || wheel == null || template.Find("Text") == null || template.Find("key_bkg/Key") == null
                || template.Find("plus") == null || template.Find("key_bkg (2)") == null) {
                // A HUD replacement can have other hints. The range still shows in the middle of the screen on scrolling.
                Logger.LogWarning("The key hints are not the game's own, so the pickaxe range has no key hint.");
                failedOn = hints;
                return false;
            }

            row = Object.Instantiate(template.gameObject, rows);
            row.name = "GradualTerrain_PickaxeRange";
            label = row.transform.Find("Text").GetComponent<TMP_Text>();
            keyBackground = row.transform.Find("key_bkg").gameObject;
            key = keyBackground.transform.Find("Key").GetComponent<TMP_Text>();
            plus = row.transform.Find("plus").gameObject;
            row.transform.Find("key_bkg (2)").gameObject.SetActive(false);
            Object.Instantiate(wheel.gameObject, row.transform).SetActive(true);
            return true;
        }

        private static Transform KeyboardRows(GameObject group) {
            UIInputHint hint = group != null ? group.GetComponent<UIInputHint>() : null;
            return hint != null && hint.m_mouseKeyboardHint != null ? hint.m_mouseKeyboardHint.transform : null;
        }
    }
}
