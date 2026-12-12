#nullable enable
using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using SVS_ADVScenarioSwapper;
using SVS_MAHelpers;
using SVS_TH_CA_Triggers.Actions.Clothing;
using SVS_TH_CA_Triggers.Actions.Gossip;
using SVS_TH_CA_Triggers.Actions.IgnoreMe;
using SVS_TH_CA_Triggers.Actions.MoveAway;
using SVS_TH_CA_Triggers.Actions.StopHarassing;

namespace SVS_TH_CA_Triggers
{
    // NOTE: no [BepInProcess] on purpose — the game exe name varies by build,
    // and a wrong name would silently prevent loading.
    [BepInPlugin(GUID, PLUGIN_NAME, VERSION)]
    [BepInDependency(MAHelpersGuid, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(MoreActionsGuid, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(ScenarioSwapperGuid, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(AdditionalDataGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BasePlugin
    {
        public const string PLUGIN_NAME = "SVS_TH-CA-Triggers";
        public const string COPYRIGHT = "Copyright © TerminalHash 2026";
        public const string COMPANY = "SVS_TH-CA-Triggers";

        public const string GUID = "th.SVS.CustomActionTriggers";
        public const string VERSION = "1.0.1";

        // Runtime dependencies. GUIDs are literal because BepInDependency
        // requires compile-time constants.
        private const string MAHelpersGuid = "th.SVS.MAHelpers";
        private const string MoreActionsGuid = "DS27.SVS.MoreActions";
        private const string ScenarioSwapperGuid = "th.SVS.ADVScenarioSwapper";
        private const string AdditionalDataGuid = "DS27.SVS.AdditionalData";

        internal static new ManualLogSource Log = null!;

        // configuration entries
        public static ConfigEntry<bool> VerboseLog = null!;
        public static ConfigEntry<bool> ClearOnTalkStart = null!;

        public override void Load()
        {
            Log = base.Log;

            VerboseLog = Config.Bind("Logging", "Debug log", false, "Toggle additional lines for debug purpose.");
            ClearOnTalkStart = Config.Bind("Behavior", "Clear on dialogue start", false,
                "Debug-only: when true, starting a talk with the ignoring NPC retracts the ignore record.");

            try { Hooks.PatchAll(); }
            catch (Exception ex) { Log.LogWarning($"[Hooks] Setup failed: {ex}"); }

            try { RegisterTriggers(); }
            catch (Exception ex) { Log.LogWarning($"[Trigger] Registration failed: {ex}"); }

            // Per-frame enforcers: clothing strip re-apply, IgnoreMe H-watch and
            // MoveAway deferred move verification.
            try
            {
                TriggerService.RegisterTick(ClothingService.EnforceActive);
                TriggerService.RegisterTick(IgnoreService.EnforceActive);
                TriggerService.RegisterTick(MoveAwayService.EnforceMoves);
                TriggerService.RegisterTalkStart(IgnoreService.ClearPairOnTalkStart);
                TriggerService.RegisterTalkStart(MoveAwayService.NoteTalkStart);
                TriggerService.RegisterTalkStart(MassageService.OnTalkStart);
            }
            catch (Exception ex) { Log.LogWarning($"[Trigger] Tick registration failed: {ex}"); }

            // A different save object in the same process must not reuse the
            // previous save's strips, holds, ignores, maps or asks.
            try
            {
                SaveGeneration.Register(ClothingService.ResetState);
                SaveGeneration.Register(PantiesLedger.Reset);
                SaveGeneration.Register(IgnoreService.ResetState);
                SaveGeneration.Register(MoveAwayService.ResetState);
                SaveGeneration.Register(HarassService.Reset);
                SaveGeneration.Register(MassageService.Reset);
                SaveGeneration.Register(FakeAnswer.ResetAll);
            }
            catch (Exception ex) { Log.LogWarning($"[Save] Reset registration failed: {ex}"); }

            Info($"{PLUGIN_NAME} v{VERSION} loaded.");
        }

        private static void RegisterTriggers()
        {
            TriggerService.RegisterTrigger(ActionVars.MoveAwayActionNo, ActionVars.MoveAwayAdvName,
                (charas, reason, ask) => MoveAwayService.Schedule(charas, reason, ask));

            TriggerService.RegisterTrigger(ActionVars.IgnoreActionNo, ActionVars.IgnoreAdvName,
                (charas, reason, ask) => IgnoreService.Schedule(charas, reason, ask));

            TriggerService.RegisterTrigger(ActionVars.HarassActionNo, ActionVars.HarassAdvName,
                (charas, reason, ask) => HarassService.Schedule(charas, reason, ask),
                onCancel: HarassService.Reset);

            TriggerService.RegisterTrigger(ActionVars.BlackmailUnderwearActionNo, ActionVars.BlackmailUnderwearAdvName,
                (charas, reason, ask) => ClothingService.ScheduleUnderwear(charas, reason, ActionVars.BlackmailUnderwearActionNo, ask));

            TriggerService.RegisterTrigger(ActionVars.NakedActionNo, ActionVars.NakedAdvName,
                (charas, reason, ask) => ClothingService.ScheduleNaked(charas, reason, ActionVars.NakedActionNo, ask));

            TriggerService.RegisterTrigger(ActionVars.GossipActionNo, ActionVars.GossipAdvName,
                (charas, reason, ask) => GossipService.Schedule(charas, reason, ask));

            TriggerService.RegisterTrigger(ActionVars.LoveUnderwearActionNo, ActionVars.LoveUnderwearAdvName,
                (charas, reason, ask) => ClothingService.ScheduleUnderwear(charas, reason, ActionVars.LoveUnderwearActionNo, ask));

            TriggerService.RegisterTrigger(ActionVars.ReturnPantiesActionNo, ActionVars.ReturnPantiesAdvName,
                (charas, reason, ask) => ClothingService.ScheduleReturn(charas, reason, ask));

            TriggerService.RegisterTrigger(ActionVars.MassageActionNo, ActionVars.MassageAdvName,
                (charas, reason, ask) => MassageService.Schedule(charas, reason, ask),
                onScenarioLoad: MassageService.OnScenarioLoad,
                onCancel: () => MassageService.CancelPending(ActionVars.MassageActionNo));

            // 502 Have3P is reserved (Actions/Have3P) and intentionally not
            // registered in this iteration.
        }

        public override bool Unload()
        {
            TriggerService.UnregisterTrigger(ActionVars.MoveAwayActionNo);
            TriggerService.UnregisterTrigger(ActionVars.IgnoreActionNo);
            TriggerService.UnregisterTrigger(ActionVars.HarassActionNo);
            TriggerService.UnregisterTrigger(ActionVars.BlackmailUnderwearActionNo);
            TriggerService.UnregisterTrigger(ActionVars.NakedActionNo);
            TriggerService.UnregisterTrigger(ActionVars.GossipActionNo);
            TriggerService.UnregisterTrigger(ActionVars.LoveUnderwearActionNo);
            TriggerService.UnregisterTrigger(ActionVars.ReturnPantiesActionNo);
            TriggerService.UnregisterTrigger(ActionVars.MassageActionNo);

            TriggerService.UnregisterTick(ClothingService.EnforceActive);
            TriggerService.UnregisterTick(IgnoreService.EnforceActive);
            TriggerService.UnregisterTick(MoveAwayService.EnforceMoves);
            TriggerService.UnregisterTalkStart(IgnoreService.ClearPairOnTalkStart);
            TriggerService.UnregisterTalkStart(MoveAwayService.NoteTalkStart);
            TriggerService.UnregisterTalkStart(MassageService.OnTalkStart);

            SaveGeneration.Unregister(ClothingService.ResetState);
            SaveGeneration.Unregister(PantiesLedger.Reset);
            SaveGeneration.Unregister(IgnoreService.ResetState);
            SaveGeneration.Unregister(MoveAwayService.ResetState);
            SaveGeneration.Unregister(HarassService.Reset);
            SaveGeneration.Unregister(MassageService.Reset);
            SaveGeneration.Unregister(FakeAnswer.ResetAll);

            ClothingService.ResetState();
            PantiesLedger.Reset();
            IgnoreService.ResetState();
            MoveAwayService.ResetState();
            HarassService.Reset();
            MassageService.Reset();
            FakeAnswer.ResetAll();
            return Hooks.Unpatch();
        }

        // Stolen-panties ledger public surface (moved here from SVS_MAHelpers).
        public static event Action<int, string, int>? Stolen
        {
            add => PantiesLedger.Stolen += value;
            remove => PantiesLedger.Stolen -= value;
        }

        public static int GetCount(int npcIdx) => PantiesLedger.GetCount(npcIdx);
        public static int Total => PantiesLedger.Total;
        public static string GetName(int npcIdx) => PantiesLedger.GetName(npcIdx);
        public static bool HasHold(int npcIdx, int today) => PantiesLedger.HasHold(npcIdx, today);

        internal static void Info(string msg)
        {
            try { if (VerboseLog.Value) Log.LogInfo(msg); } catch { }
        }
    }
}
