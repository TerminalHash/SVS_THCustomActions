#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ADV;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using SV.Chara;
using SV.CharaSelectScene;
using SV.Talk;

namespace SVS_MAHelpers
{
    /// <summary>
    /// Harmony entry point for the shared trigger plumbing: one explicit patch
    /// per game method, nothing patched twice. Talk hooks live on the
    /// <see cref="TalkTaskBase"/> virtuals, which every derived task reaches.
    /// The picker is read-only (CloseParameter). Action-specific patches live
    /// in the action plugin.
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
                // PatchAll(Type) allows a class with only method-level
                // [HarmonyPatch] attributes; CreateClassProcessor(Type) requires
                // a class-level one and silently patches nothing without it.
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

        // ------------------------------------------------------------------ talk

        // Drops a pending ask whose dialogue this new talk took over, then runs
        // the registered talk-start handlers.
        // Patch on the base method covers every task whose Start calls it.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskBase), nameof(TalkTaskBase.Start))]
        private static void TalkStartPostfix(TalkTaskBase __instance)
        {
            HandleTalkStart(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskNPCTalkTaskEveryOne), nameof(TalkTaskNPCTalkTaskEveryOne.Start))]
        private static void NpcEveryOneStartPostfix(TalkTaskNPCTalkTaskEveryOne __instance)
        {
            HandleTalkStart(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskPCActiveEveryOne), nameof(TalkTaskPCActiveEveryOne.Start))]
        private static void PcActiveEveryOneStartPostfix(TalkTaskPCActiveEveryOne __instance)
        {
            HandleTalkStart(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskPCPassiveEveryOne), nameof(TalkTaskPCPassiveEveryOne.Start))]
        private static void PcPassiveEveryOneStartPostfix(TalkTaskPCPassiveEveryOne __instance)
        {
            HandleTalkStart(__instance);
        }

        private static void HandleTalkStart(TalkTaskBase __instance)
        {
            try
            {
                // Drop a pending ask whose dialogue this new talk took over
                // before any talk-start bookkeeping runs, then run the
                // registered per-action talk-start handlers.
                var participants = SnapshotParticipants(__instance, keepNulls: true);
                TriggerService.OnTalkStart(__instance, participants);
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Talk start failed: {ex.Message}"); }
        }

        internal sealed class TalkEndState
        {
            internal readonly int ActionNo;
            internal readonly List<AI> Charas;

            internal TalkEndState(int actionNo, List<AI> charas)
            {
                ActionNo = actionNo;
                Charas = charas;
            }
        }

        // Captures TaskActionNo + participants before End() clears them.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(TalkTaskBase), nameof(TalkTaskBase.End))]
        private static void TalkEndPrefix(TalkTaskBase __instance, out TalkEndState? __state)
        {
            int actionNo = -1;
            var participants = new List<AI>();
            try
            {
                actionNo = __instance.TaskActionNo;
                participants = SnapshotParticipants(__instance, keepNulls: true);
                var pair = CharaUtil.OrderedPair(__instance);
                string pairText = pair.HasValue ? $"{pair.Value.A}->{pair.Value.B}" : "?";
                Plugin.Info($"[Hooks] Talk End: task={__instance.GetType().FullName} TaskActionNo={actionNo} charas={participants.Count} pair={pairText}");
            }
            catch { }
            __state = new TalkEndState(actionNo, participants);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskBase), nameof(TalkTaskBase.End))]
        private static void TalkEndPostfix(TalkTaskBase __instance, TalkEndState? __state)
        {
            if (__state == null) return;
            try { TriggerService.DispatchTalkEnd(__state.ActionNo, __state.Charas, __instance); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Talk end dispatch failed: {ex.Message}"); }
        }

        // PC-active custom actions with no vanilla AfterAction arm can replace
        // the wrapper's completed UniTask. PCActiveTalkTask.ActionBody then waits
        // for the registered flow before its normal tail/End.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PCActiveTalkTask), nameof(PCActiveTalkTask.AfterAction))]
        private static void AfterActionPostfix(PCActiveTalkTask __instance, ref UniTask __result)
        {
            try
            {
                if (TriggerService.OnAfterAction(__instance, out var replacement) && replacement != null)
                    __result = replacement;
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] AfterAction dispatch failed: {ex.Message}"); }
        }

        // Slot order is preserved (nulls kept): slots 0-1 carry the dialogue pair.
        private static List<AI> SnapshotParticipants(TalkTaskBase task, bool keepNulls)
        {
            var list = new List<AI>();
            try
            {
                var charas = task.charas;
                if (charas == null) return list;
                foreach (var ai in charas)
                {
                    if (ai == null && !keepNulls) continue;
                    list.Add(ai!);
                }
            }
            catch { }
            return list;
        }

        // -------------------------------------------------------------- scenario

        // One watch for every custom scenario load: trigger arming, ask capture
        // and the refusal watch all share it.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TextScenario), nameof(TextScenario.LoadFile),
            typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(bool))]
        private static void LoadFilePostfix(TextScenario __instance, string bundle, string asset)
        {
            try
            {
                if (string.IsNullOrEmpty(asset)) return;

                SaveData.Actor? heroine = null;
                try { heroine = __instance?.CurrentHeroine; } catch { }
                TriggerService.OnScenarioLoad(bundle, asset, heroine);

                if (!RefusalParser.TryParseNoScenario(asset, out int number, out string kind) || number < 0) return;
                Plugin.Info($"[Refusal] Reply scenario '{asset}' ({kind}, bundle='{bundle}').");
                TriggerService.NoteRefusal(number);
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Scenario load failed: {ex.Message}"); }
        }

        // ----------------------------------------------------------------- pump

        // Queued triggers and per-frame ticks run on the main thread.
        // SimulationScene.Update is the simulation frame; MapManager.Update is
        // not guaranteed to run every frame across scene states, so the pump
        // lives on the scene instead.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SV.SimulationScene), nameof(SV.SimulationScene.Update))]
        private static void SimulationUpdatePostfix() => TriggerService.Pump();

        // --------------------------------------------------------------- picker

        // Read-only picker tap. CloseParameter.Actor is the picked actor, or
        // null when the player cancelled. Nothing below ever changes the list,
        // its regulations or its close flow; TriggerService only stores the
        // value for the single ask that is still awaiting its reply.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(CharaSelect), nameof(CharaSelect.CloseExeAsync), typeof(CharaSelect.CloseParameter))]
        private static void PickerClosePrefix(CharaSelect.CloseParameter parameter)
        {
            try
            {
                var actor = parameter?.Actor;
                if (actor == null)
                {
                    TriggerService.SetPick(null);
                    Plugin.Info("[Picker] Closed WITHOUT selection (cancelled?).");
                    return;
                }
                if (TriggerService.SetPick(actor))
                {
                    string nm = "?";
                    try { nm = actor.charFile?.Parameter?.fullname ?? "?"; } catch { }
                    Plugin.Info($"[Picker] Picked: [{nm}].");
                }
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Picker] Capture failed: {ex.Message}"); }
        }
    }
}
