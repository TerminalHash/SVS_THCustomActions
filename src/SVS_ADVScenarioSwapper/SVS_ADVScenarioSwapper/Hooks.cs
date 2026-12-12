#nullable enable
using System;
using System.Linq;
using ADV;
using HarmonyLib;

namespace SVS_ADVScenarioSwapper
{
    /// <summary>
    /// Sets ADVLoader tags before its priority-200 prefixes resolve variants.
    /// Asset names stay unchanged so MAHelpers still sees a_NNN/no_0/n_0.
    /// </summary>
    internal static class Hooks
    {
        private static Harmony? _harmony;

        internal static void PatchAll()
        {
            if (_harmony != null) return;
            var harmony = new Harmony(Plugin.GUID);
            try
            {
                // PatchAll(Type) accepts a class with only method-level
                // [HarmonyPatch] attributes; CreateClassProcessor(Type) needs a
                // class-level one and silently installs nothing without it.
                harmony.PatchAll(typeof(Hooks));
                _harmony = harmony;
                Plugin.Info($"[Hooks] Harmony patches installed ({harmony.GetPatchedMethods().Count()} methods).");
            }
            catch
            {
                try { harmony.UnpatchSelf(); } catch { }
                throw;
            }
        }

        internal static bool Unpatch()
        {
            if (_harmony == null) return true;
            try
            {
                _harmony.UnpatchSelf();
                _harmony = null;
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Hooks] Unpatch failed: {ex.Message}");
                return false;
            }
        }

        [HarmonyPrefix]
        [HarmonyPriority(300)]
        [HarmonyPatch(typeof(ADV.OpenData), nameof(ADV.OpenData.Load), typeof(string), typeof(string))]
        private static void OpenDataLoadPrefix(ref string bundle, string asset)
        {
            try { ScenarioSwap.OnOpenDataLoad(bundle ??= "", asset); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Scenario swap failed: {ex.Message}"); }
        }

        [HarmonyPrefix]
        [HarmonyPriority(300)]
        [HarmonyPatch(typeof(LowCharaADV), nameof(LowCharaADV.Load), typeof(string), typeof(string))]
        private static void LowCharaLoadPrefix(ref string bundle, string asset)
        {
            try { ScenarioSwap.OnOpenDataLoad(bundle ??= "", asset); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Low-poly scenario swap failed: {ex.Message}"); }
        }
    }
}
