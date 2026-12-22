using BepInEx;
using BepInEx.Logging;
using GradualTerrain.modules;
using HarmonyLib;
using Jotunn.Utils;
using System.Reflection;

namespace GradualTerrain {
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    [BepInDependency(VoxheimCompat.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
    internal class GradualTerrain : BaseUnityPlugin {
        public const string PluginGUID = "MidnightsFX.GradualTerrain";
        public const string PluginName = "GradualTerrain";
        public const string PluginVersion = "1.1.0";

        internal static ManualLogSource Log;
        internal ValConfig cfg;

        public void Awake()
        {
            Log = this.Logger;
            cfg = new ValConfig(Config);

            Log.LogInfo("Breaking things down smoothly.");
            Assembly assembly = Assembly.GetExecutingAssembly();
            Harmony harmony = new(PluginGUID);
            harmony.PatchAll(assembly);
            VoxheimCompat.Setup(harmony);
            PickaxeKeyHint.AddTranslations();
        }
    }
}