using BepInEx.Logging;

namespace GradualTerrain {
    internal static class Logger {
        private static LogLevel level = LogLevel.Info;

        public static void SetDebugLogging(bool enabled) {
            level = enabled ? LogLevel.Debug : LogLevel.Info;
        }

        // Written as info: BepInEx leaves debug lines out of the log file by default.
        public static void LogDebug(string message) {
            if (level >= LogLevel.Debug) { GradualTerrain.Log.LogInfo(message); }
        }

        public static void LogInfo(string message) => GradualTerrain.Log.LogInfo(message);

        public static void LogWarning(string message) => GradualTerrain.Log.LogWarning(message);
    }
}
