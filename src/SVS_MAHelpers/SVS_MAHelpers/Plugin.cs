#nullable enable
using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace SVS_MAHelpers
{
    // NOTE: no [BepInProcess] on purpose — the game exe name varies by build,
    // and a wrong name would silently prevent loading.
    [BepInPlugin(GUID, PLUGIN_NAME, VERSION)]
    [BepInDependency(MoreActionsGuid, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(AdditionalDataStore.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BasePlugin
    {
        public const string PLUGIN_NAME = "SVS_MAHelpers";
        public const string COPYRIGHT = "Copyright © TerminalHash 2026";
        public const string COMPANY = "SVS_MAHelpers";

        public const string GUID = "th.SVS.MAHelpers";
        public const string VERSION = "3.0.1";

        // Runtime dependency on the custom-action source plugin.
        public const string MoreActionsGuid = "DS27.SVS.MoreActions";

        internal static new ManualLogSource Log = null!;

        // configuration entries
        public static ConfigEntry<bool> VerboseLog = null!;

        public override void Load()
        {
            Log = base.Log;

            VerboseLog = Config.Bind("Logging", "Debug log", false, "Toggle additional lines for debug purpose.");

            try { Hooks.PatchAll(); }
            catch (Exception ex) { Log.LogWarning($"[Hooks] Setup failed: {ex}"); }

            // A different save object in the same process must not reuse the
            // previous save's asks.
            try
            {
                // Clear old-save asks/queued work before action reset callbacks
                // can queue work belonging to the new save.
                SaveGeneration.Register(TriggerService.ResetAsks);
            }
            catch (Exception ex) { Log.LogWarning($"[Save] Reset registration failed: {ex}"); }

            Info($"{PLUGIN_NAME} v{VERSION} loaded.");
        }

        public override bool Unload()
        {
            SaveGeneration.Unregister(TriggerService.ResetAsks);
            TriggerService.ResetAll();
            return Hooks.Unpatch();
        }

        internal static void Info(string msg)
        {
            try { if (VerboseLog.Value) Log.LogInfo(msg); } catch { }
        }
    }
}
