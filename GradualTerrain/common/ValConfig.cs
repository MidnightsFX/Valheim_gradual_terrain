using BepInEx;
using BepInEx.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace GradualTerrain {
    internal class ValConfig {
        public static ConfigFile cfg;
        public static ConfigEntry<bool> EnableDebugMode;

        public static ConfigEntry<float> MaxTerrainHeightAdjustment;
        public static ConfigEntry<float> MinTerrainHeightAdjustment;

        public static ConfigEntry<int> AdjustmentRange;
        public static ConfigEntry<float> MaxAdjustmentMineSlope;
        public static ConfigEntry<float> MaxAdjustmentHillSlope;
        public static ConfigEntry<bool> EnableBiomeSpecificHeightAdjustments;

        public static ConfigEntry<bool> EnablePickaxeRangeScroll;
        public static ConfigEntry<KeyCode> PickaxeRangeModifierKey;
        public static ConfigEntry<float> VoxheimDigRadius;

        public static Dictionary<Heightmap.Biome, ConfigEntry<float>> BiomeBasedMinTerrainAdjust = new Dictionary<Heightmap.Biome, ConfigEntry<float>>();
        public static Dictionary<Heightmap.Biome, ConfigEntry<float>> BiomeBasedMaxTerrainAdjust = new Dictionary<Heightmap.Biome, ConfigEntry<float>>();

        public ValConfig(ConfigFile cf) {
            cfg = cf;
            cfg.SaveOnConfigSet = true;
            CreateConfigValues(cf);
            Logger.SetDebugLogging(EnableDebugMode.Value);
            SetupMainFileWatcher();
        }

        private void CreateConfigValues(ConfigFile Config) {
            EnableDebugMode = Config.Bind("Client config", "EnableDebugMode", false,
                new ConfigDescription("Enables Debug logging.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));
            EnableDebugMode.SettingChanged += (s, e) => Logger.SetDebugLogging(EnableDebugMode.Value);

            MaxTerrainHeightAdjustment = BindServerConfig("Terrain Height Adjustment", "MaxTerrainHeightAdjustment", 12f, "How far terrain can be raised above its original height (vanilla is 8).", false, 0, 2000f);
            MinTerrainHeightAdjustment = BindServerConfig("Terrain Height Adjustment", "MinTerrainHeightAdjustment", -12f, "How far terrain can be lowered below its original height (vanilla is -8).", false, -2000f, 0f);
            MaxTerrainHeightAdjustment.SettingChanged += (s, e) => modules.BiomeConfiguration.ClearCache();
            MinTerrainHeightAdjustment.SettingChanged += (s, e) => modules.BiomeConfiguration.ClearCache();
            EnableBiomeSpecificHeightAdjustments = BindServerConfig("Gradual Digging", "EnableBiomeSpecificHeightAdjustments", true, "Uses biome-specific configurations for height map adjustments. This allows for things such as, leveling mountains but not turning plains into an ocean.", advanced: true);
            EnableBiomeSpecificHeightAdjustments.SettingChanged += (s, e) => modules.BiomeConfiguration.ClearCache();
            foreach(Heightmap.Biome biome in Enum.GetValues(typeof(Heightmap.Biome))) {
                // Heightmap.Biome is a [Flags] enum that also carries composite members - All, and
                // Land (every land biome, i.e. everything but Ocean) added in the 2026-09-09 update.
                // Only single-bit values are real biomes; binding a config section for a composite
                // would invent a biome nothing is ever in. Test for a power of two rather than
                // naming the composites, so a future one does not slip through.
                int biomeFlag = (int)biome;
                if (biomeFlag == 0 || (biomeFlag & (biomeFlag - 1)) != 0) { continue; }

                // Item1 is the (positive) max, Item2 the (negative) min
                Tuple<float, float> biome_value_default = GetBiomeDefaultHeightAdjustments(biome);

                ConfigEntry<float> minEntry = BindServerConfig($"Terrain Height Adjustment Per Biome - {biome}", "MinTerrainHeightAdjustment", biome_value_default.Item2, $"Minimum terrain height adjustment for {biome}.", advanced: true, valmin: -2000f, valmax: 0f);
                ConfigEntry<float> maxEntry = BindServerConfig($"Terrain Height Adjustment Per Biome - {biome}", "MaxTerrainHeightAdjustment", biome_value_default.Item1, $"Maximum terrain height adjustment for {biome}.", advanced: true, valmin: 0f, valmax: 2000f);

                minEntry.SettingChanged += (s, e) => modules.BiomeConfiguration.ClearCache();
                maxEntry.SettingChanged += (s, e) => modules.BiomeConfiguration.ClearCache();

                BiomeBasedMinTerrainAdjust.Add(biome, minEntry);
                BiomeBasedMaxTerrainAdjust.Add(biome, maxEntry);
            }

            AdjustmentRange = BindServerConfig("Gradual Digging", "AdjustmentRange", 60, "How far in metres digging and raising smooth the terrain around them. This is also the furthest a player can scroll their pickaxe to. 0 turns smoothing off.", false, 0, 100);
            MaxAdjustmentMineSlope = BindServerConfig("Gradual Digging", "MaxAdjustmentMineSlope", 0.50f, "How steeply terrain may rise away from a dug or raised spot, in metres of height per metre of distance. Anything above that is lowered.");
            MaxAdjustmentHillSlope = BindServerConfig("Gradual Digging", "MaxAdjustmentHillSlope", 0.75f, "How steeply terrain may fall away from a dug or raised spot, in metres of height per metre of distance. Anything below that is raised.");

            EnablePickaxeRangeScroll = BindServerConfig("Pickaxe", "EnablePickaxeRangeScroll", true, "Lets players change how far their pickaxe smooths the terrain (with Voxheim: how large a sphere it digs) with the scroll wheel. When off, everyone digs with the server's range.");
            VoxheimDigRadius = BindServerConfig("Pickaxe", "VoxheimDigRadius", 3f, "Only with Voxheim: radius in metres of the sphere a pickaxe digs around the spot it hits. This is also the largest a player can scroll their pickaxe to.", false, 1f, 8f);
            PickaxeRangeModifierKey = Config.Bind("Pickaxe", "PickaxeRangeModifierKey", KeyCode.LeftAlt, "Key to hold while scrolling to change the pickaxe's range. With None the scroll wheel always changes the range while a pickaxe is held, and no longer zooms the camera.");
        }

        private static Tuple<float, float> GetBiomeDefaultHeightAdjustments(Heightmap.Biome targetBiome) {
            Tuple<float, float> heightAdjustments;
            switch(targetBiome) {
                case Heightmap.Biome.Mountain:
                case Heightmap.Biome.DeepNorth:
                    heightAdjustments = new Tuple<float, float>(6f, -50f);
                    break;

                case Heightmap.Biome.AshLands:
                case Heightmap.Biome.Meadows:
                    heightAdjustments = new Tuple<float, float>(8f, -8f);
                    break;

                case Heightmap.Biome.Plains:
                case Heightmap.Biome.BlackForest:
                    heightAdjustments = new Tuple<float, float>(10f, -10f);
                    break;

                case Heightmap.Biome.Mistlands:
                    heightAdjustments = new Tuple<float, float>(10f, -20f);
                    break;

                case Heightmap.Biome.Ocean:
                    heightAdjustments = new Tuple<float, float>(300f, -300f);
                    break;

                default:
                    heightAdjustments = new Tuple<float, float>(8f, -8f);
                    break;
            }

            return heightAdjustments;
        }

        internal static void SetupMainFileWatcher() {
            FileSystemWatcher watcher = new FileSystemWatcher();
            watcher.NotifyFilter = NotifyFilters.LastWrite;
            watcher.Path = Path.GetDirectoryName(cfg.ConfigFilePath);
            watcher.Filter = "MidnightsFX.GradualTerrain.cfg";
            watcher.Changed += OnConfigFileChanged;
            watcher.SynchronizingObject = ThreadingHelper.SynchronizingObject;
            watcher.EnableRaisingEvents = true;
        }

        private static void OnConfigFileChanged(object sender, FileSystemEventArgs e) {
            // A client on a server runs on the server's settings. There is no ZNet in the main menu.
            if (ZNet.instance != null && !ZNet.instance.IsServer()) { return; }
            Logger.LogInfo("Configuration file has been changed, reloading settings.");
            cfg.Reload();
        }

        // IsAdminOnly makes Jotunn sync the server's value to every client and lock it there.
        private static ConfigurationManagerAttributes ServerSynced(bool advanced) {
            return new ConfigurationManagerAttributes { IsAdminOnly = true, IsAdvanced = advanced };
        }

        public static ConfigEntry<bool> BindServerConfig(string category, string key, bool value, string description, bool advanced = false) {
            return cfg.Bind(category, key, value, new ConfigDescription(description, null, ServerSynced(advanced)));
        }

        public static ConfigEntry<int> BindServerConfig(string category, string key, int value, string description, bool advanced = false, int valmin = 0, int valmax = 150) {
            return cfg.Bind(category, key, value, new ConfigDescription(description, new AcceptableValueRange<int>(valmin, valmax), ServerSynced(advanced)));
        }

        public static ConfigEntry<float> BindServerConfig(string category, string key, float value, string description, bool advanced = false, float valmin = 0, float valmax = 150) {
            return cfg.Bind(category, key, value, new ConfigDescription(description, new AcceptableValueRange<float>(valmin, valmax), ServerSynced(advanced)));
        }
    }
}
