using BepInEx.Bootstrap;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace GradualTerrain.modules {
    // Voxheim replaces the heightmap, so there is no slope to smooth. Its server applies a pickaxe swing with
    // SdfOps.ApplyRaise, a shallow dish; that is replaced by a sphere here, inside Voxheim's own operation, so the
    // stone drops, the networking and the Hoe's undo history all stay as they are.
    internal static class VoxheimCompat {
        internal const string PluginGuid = "com.bogey.voxheim";

        internal static bool IsLoaded { get; private set; }
        internal static bool DigsSpheres { get; private set; }

        private static MethodInfo applySphere;

        internal static void Setup(Harmony harmony) {
            IsLoaded = Chainloader.PluginInfos.ContainsKey(PluginGuid);
            if (!IsLoaded) { return; }

            try {
                Type ops = AccessTools.TypeByName("Voxheim.Core.SdfOps");
                Type field = AccessTools.TypeByName("Voxheim.Core.VoxelField");
                Type point = AccessTools.TypeByName("Voxheim.Core.Float3");
                Type clip = AccessTools.TypeByName("Voxheim.Core.ColumnRect");
                applySphere = AccessTools.Method(ops, "ApplySphere", new[] { field, point, typeof(float), typeof(bool), clip });
                MethodInfo applyRaise = AccessTools.Method(ops, "ApplyRaise", new[] { field, point, typeof(float), typeof(float), typeof(bool), typeof(float), clip });
                if (applySphere == null || applyRaise == null || applySphere.ReturnType != applyRaise.ReturnType) {
                    throw new MissingMethodException("Voxheim.Core.SdfOps", "ApplySphere / ApplyRaise");
                }
                harmony.Patch(applyRaise, transpiler: new HarmonyMethod(typeof(VoxheimCompat), nameof(DigSphere)));
                DigsSpheres = true;
                Logger.LogInfo("Voxheim found: pickaxes dig spheres.");
            } catch (Exception e) {
                Logger.LogWarning($"This version of Voxheim is not supported, pickaxes dig as Voxheim has them: {e}");
            }
        }

        // if (deltaVoxels < 0) return ApplySphere(field, centerVoxels, radiusVoxels, carve: true, clip);
        private static IEnumerable<CodeInstruction> DigSphere(IEnumerable<CodeInstruction> instructions, ILGenerator generator) {
            Label raise = generator.DefineLabel();
            yield return new CodeInstruction(OpCodes.Ldarg_3);
            yield return new CodeInstruction(OpCodes.Ldc_R4, 0f);
            yield return new CodeInstruction(OpCodes.Bge_Un, raise);
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Ldarg_2);
            yield return new CodeInstruction(OpCodes.Ldc_I4_1);
            yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)6);
            yield return new CodeInstruction(OpCodes.Call, applySphere);
            yield return new CodeInstruction(OpCodes.Ret);

            bool first = true;
            foreach (CodeInstruction instruction in instructions) {
                if (first) { instruction.labels.Add(raise); }
                first = false;
                yield return instruction;
            }
        }
    }
}
