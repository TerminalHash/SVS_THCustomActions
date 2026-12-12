#nullable enable
using System;
using System.Linq;
using HarmonyLib;
using SV.Chara;
using SV.H;
using SV.Talk;
using SVS_ADVScenarioSwapper;
using SVS_TH_CA_Triggers.Actions.Clothing;
using SVS_TH_CA_Triggers.Actions.IgnoreMe;
using SVS_TH_CA_Triggers.Actions.MoveAway;
using SVS_TH_CA_Triggers.Actions.StopHarassing;

namespace SVS_TH_CA_Triggers
{
    /// <summary>
    /// Action-specific Harmony entry point: one explicit patch per game method,
    /// nothing patched twice. Shared talk/scenario/pump hooks live in
    /// <c>SVS_MAHelpers</c>.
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

        // ------------------------------------------------------------- clothing

        // The only time-shift starter we need: entering the room is the day
        // rollover, so every clothing take ends there (506/509 day scope and
        // 507, whose period also ended).
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SV.SimulationButtonAction), nameof(SV.SimulationButtonAction.ShiftFromSimNightToRoomMorning))]
        private static void RoomTransitionPostfix()
        {
            try { ClothingService.OnDayChanged("Room transition"); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Room transition failed: {ex.Message}"); }
        }

        // HighPoly doubles are re-dressed at load; strip them after the game's
        // own reset, before the ADV opens.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskBase), nameof(TalkTaskBase.LoadHighPoly))]
        private static void LoadHighPolyPostfix(AI? _ai, Manager.TalkManager.TaskCharaInfo? _info)
        {
            try { ClothingService.StripDouble(_ai, _info); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] LoadHighPoly hook failed: {ex.Message}"); }
        }

        // Task redress counter (notably the post-H restore).
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TalkTaskBase), nameof(TalkTaskBase.SetClothesStateAll))]
        private static void SetClothesStateAllPostfix(TalkTaskBase __instance)
        {
            try
            {
                if (__instance.charas is System.Collections.IEnumerable charas)
                    ClothingService.RestripTaskCharas(charas);
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] SetClothesStateAll hook failed: {ex.Message}"); }
        }

        // Force answers: the answer judge is the only place that decides
        // YES/NO/難聴. 505 runs its own trait judge; 506/509 force NO when the
        // pair is held today; 510 forces 難聴 when it is not; 507 is left alone.
        [HarmonyPriority(400)]
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SV.BaseAnswer), nameof(SV.BaseAnswer.Judge))]
        private static void AnswerJudgePostfix(
            SV.YesNoJudgeManager.AnswerInfo _ansInfo,
            SV.YesNoJudgeManager.YesNoInfo _ynInfo,
            int _commandID,
            bool __result)
        {
            FakeAnswer.Reset();
            if (!__result) return;
            try { HarassService.AdjustJudge(_commandID, _ansInfo, _ynInfo); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Harass judge hook failed: {ex.Message}"); }
            try { ClothingService.AdjustJudge(_commandID, _ansInfo, _ynInfo); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Answer judge hook failed: {ex.Message}"); }
        }

        // ------------------------------------------------------- ignore backstop

        // Both ThinkingManager interpersonal target pickers return the chosen
        // target's index, or -1 for none. A recorded NPC's PC pick is rewritten
        // to -1 ("no target") so the NPC never acquires the PC.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SV.ThinkingManager), nameof(SV.ThinkingManager.InterpersonalCommandSelectionTarget))]
        private static void PickTargetPostfix(SaveData.Actor _actor, int _commandID, ref int __result)
            => PickBackstop(_actor, _commandID, ref __result);

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SV.ThinkingManager), nameof(SV.ThinkingManager.InterpersonalCommandSelectionTargetReaction))]
        private static void PickReactionPostfix(SaveData.Actor _actor, int _commandID, ref int __result)
            => PickBackstop(_actor, _commandID, ref __result);

        private static void PickBackstop(object? actorObj, object? commandObj, ref int resultIdx)
        {
            try
            {
                if (resultIdx < 0) return;
                IgnoreService.RewritePick(actorObj, commandObj, ref resultIdx);
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Pick backstop failed: {ex.Message}"); }
        }

        // ------------------------------------------------------------- map links

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Pathfinding.NodeLink2), nameof(Pathfinding.NodeLink2.OnEnable))]
        private static void LinkEnablePostfix(Pathfinding.NodeLink2 __instance)
        {
            try { MoveAwayService.RegisterLink(__instance); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Hooks] Link registry failed: {ex.Message}"); }
        }

        // -------------------------------------------------------------- massage

        [HarmonyPrefix]
        [HarmonyPatch(typeof(SV.CommandUI), nameof(SV.CommandUI.ButtonAction), typeof(int))]
        private static void CommandButtonPrefix(SV.CommandUI __instance, out bool __state)
        {
            __state = !__instance._isClick;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SV.CommandUI), nameof(SV.CommandUI.ButtonAction), typeof(int))]
        private static void CommandButtonPostfix(int _commandNo, bool __state)
        {
            if (__state && _commandNo == ActionVars.MassageActionNo)
                MassageService.OnCommandSelected(SV.CommandUI._passive);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HScene), nameof(HScene.Dispose))]
        private static void HSceneDisposePostfix(HScene __instance) => MassageService.EndScene(__instance);

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HSceneEvaluation), nameof(HSceneEvaluation.Check))]
        private static void EvaluationCheckPostfix() => MassageService.CaptureEvaluation();

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HSceneEvaluation), nameof(HSceneEvaluation.Result),
            typeof(SaveData.Actor), typeof(SaveData.Actor), typeof(SaveData.Actor))]
        private static bool EvaluationResultPrefix(
            SaveData.Actor me, SaveData.Actor you, SaveData.Actor other, ref int __result)
            => other != null || !MassageService.TryGetLiveResult(me, you, out __result);
    }
}
