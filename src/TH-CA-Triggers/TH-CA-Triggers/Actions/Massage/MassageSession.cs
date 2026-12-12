#nullable enable
using System;
using System.Collections.Generic;
using SV.Chara;
using SV.H;
using SVS_MAHelpers;

namespace SVS_TH_CA_Triggers
{
    /// <summary>One action-bound massage scene. Actors are captured before HScene teardown.</summary>
    public sealed class MassageSession
    {
        internal MassageSession(HScene scene, HActor player, HActor female, int actionNo)
        {
            Scene = scene;
            Player = player;
            Female = female;
            PlayerIndex = MassageService.IndexOf(player.Actor);
            TargetIndex = MassageService.IndexOf(female.Actor);
            ActionNo = actionNo;
            StartedUtc = DateTime.UtcNow;
            IsActive = true;
        }

        public HScene Scene { get; }
        public HActor Player { get; }
        public HActor Female { get; }
        public SaveData.Actor? PlayerActor => Player.Actor;
        public SaveData.Actor? TargetActor => Female.Actor;
        public int ActionNo { get; }
        public int PlayerIndex { get; }
        public int TargetIndex { get; }
        public DateTime StartedUtc { get; }
        public DateTime? EndedUtc { get; internal set; }
        public bool IsActive { get; internal set; }
        public int Orgasms { get; internal set; }
        public bool EvaluationCaptured { get; internal set; }
        public int ResultSex { get; internal set; } = -1;
        public int ResultId { get; internal set; } = -1;
        public int Points { get; internal set; }
    }

    /// <summary>One-shot bridge from the action-511 trigger to SVS_MassageMode.</summary>
    public static class MassageService
    {
        private sealed class Request
        {
            internal int PlayerIndex;
            internal int TargetIndex;
            internal int ActionNo;
        }

        private static readonly object Gate = new();
        private static Request? _pending;
        private static MassageSession? _active;
        private static bool _hasCompletedResult;
        private static int _completedPlayerIndex = -1;
        private static int _completedTargetIndex = -1;
        private static int _completedResult = -1;
        private static bool _playerResultRead;
        private static bool _targetResultRead;

        internal static void OnScenarioLoad(SaveData.Actor? target)
        {
            if (target != null) Arm(target, ActionVars.MassageActionNo);
        }

        internal static void Schedule(List<AI>? participants, string reason, AskState ask)
        {
            CompleteAction();
            if (ask.TakeRefused()) CancelPending(ActionVars.MassageActionNo);
        }

        internal static void Arm(SaveData.Actor target, int actionNo)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            int index = IndexOf(target);
            int playerIndex = IndexOf(SV.GameChara.Player);
            if (index < 0 || playerIndex < 0 || index == playerIndex)
                throw new ArgumentException("Massage request requires distinct PC and target indices.", nameof(target));
            var request = new Request
            {
                PlayerIndex = playerIndex,
                TargetIndex = index,
                ActionNo = actionNo,
            };
            lock (Gate)
            {
                if (_active != null) return;
                _pending = request;
            }
            Plugin.Info($"[Massage] Armed action={actionNo} target={index}.");
        }

        internal static void CancelPending(int actionNo)
        {
            lock (Gate)
            {
                if (_pending != null && _pending.ActionNo == actionNo) _pending = null;
            }
        }

        // A different talk after command selection means the a_511 ask never
        // started or was hijacked. Keep the request only while its PC/target
        // pair still owns a live talk task.
        internal static void OnTalkStart(List<AI>? participants)
        {
            Request? request;
            lock (Gate) request = _pending;
            if (request == null) return;
            if (participants == null)
            {
                CancelPending(request.ActionNo);
                return;
            }

            bool hasPc = false, hasTarget = false;
            try
            {
                foreach (var ai in participants)
                {
                    if (ai == null) continue;
                    int idx = IndexOf(ai.charaData);
                    if (idx == request.PlayerIndex) hasPc = true;
                    if (idx == request.TargetIndex) hasTarget = true;
                }
            }
            catch { }
            if (!hasPc || !hasTarget) CancelPending(request.ActionNo);
        }

        // CommandUI.ButtonAction has already queued a_511 when this postfix runs.
        // Remap the live pair to vanilla's consensual H command before the owning
        // PCActiveTalkTask resumes, so its normal AfterAction performs the full
        // ContactFinishMemoryUpdate -> End -> SetAfterTask -> PCHTask transition.
        internal static void OnCommandSelected(SaveData.Actor? passive)
        {
            if (passive == null) return;
            lock (Gate)
            {
                if (_pending != null || _active != null) return;
            }
            int target = IndexOf(passive);
            if (target < 0) return;
            try
            {
                if (passive.charasGameParam != null) passive.charasGameParam.commandNo = 0x23;
                var player = SV.GameChara.Player;
                if (player?.charasGameParam != null) player.charasGameParam.commandNo = 0x23;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Massage] Command remap failed: {ex.Message}");
                return;
            }
            Arm(passive, ActionVars.MassageActionNo);
            Plugin.Info($"[Massage] Command 511 remapped to vanilla H command 0x23 for target={target}.");
        }

        public static MassageSession? BeginScene(HScene scene)
        {
            Request? request;
            lock (Gate)
            {
                if (_active != null) return ReferenceEquals(scene, _active.Scene) ? _active : null;
                request = _pending;
                _pending = null; // a wrong scene consumes it too; it must never leak into a later HScene
                ClearCompletedResult();
                if (request == null) return null;
            }
            HActor? female = null;
            HActor? player = null;
            try
            {
                if (scene.Actors != null && scene.Actors.Length == 2)
                {
                    foreach (HActor actor in scene.Actors)
                    {
                        if (actor == null) continue;
                        if (actor.IsPC && IndexOf(actor.Actor) == request.PlayerIndex) player = actor;
                        if (!actor.IsMan && actor.Human != null && IndexOf(actor.Actor) == request.TargetIndex)
                            female = actor;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Massage] HScene actor match failed: {ex.Message}");
                return null;
            }
            if (female == null || player == null)
            {
                Plugin.Info($"[Massage] Request discarded: target={request.TargetIndex} is not in this HScene.");
                return null;
            }

            var session = new MassageSession(scene, player, female, request.ActionNo);
            lock (Gate) _active = session;
            Plugin.Info($"[Massage] Forced session started: target={request.TargetIndex}, player={IndexOf(session.PlayerActor)}.");
            return session;
        }

        public static void RecordCaress(MassageSession session)
        {
            lock (Gate)
            {
                if (!ReferenceEquals(_active, session) || !session.IsActive) return;
            }

            try
            {
                // Vanilla caress-state completion raises CountPart.Caress on every
                // participant. This is the activity record later persisted by the H tail.
                if (session.Scene.Actors != null)
                {
                    foreach (HActor actor in session.Scene.Actors)
                        actor?.Counter?.Add(Counter.CountPart.Caress, true);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Massage] Caress activity counter update failed: {ex.Message}");
            }
        }

        public static void RecordOrgasm(MassageSession session)
        {
            lock (Gate)
            {
                if (!ReferenceEquals(_active, session) || !session.IsActive) return;
            }

            try
            {
                // Vanilla Caress.Controller commits these on the finished orgasm/count
                // state. HScene.OnEnd later turns the third AcmCaress into Climax_7.
                session.Female.Counter?.Add(Counter.CountPart.Acm, true);
                session.Female.Counter?.Add(Counter.CountPart.AcmCaress, true);
                session.Female.Counter?.AcmContinuing?.Add();
                if (session.Scene.Actors != null)
                {
                    foreach (HActor actor in session.Scene.Actors)
                        actor?.Counter?.Add(Counter.CountPart.Caress, true);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Massage] Vanilla orgasm counter update failed: {ex.Message}");
                return;
            }
            lock (Gate) session.Orgasms++;
            int caress = 0;
            try { caress = session.Female.Counter?.Count(Counter.CountPart.AcmCaress, true) ?? 0; } catch { }
            Plugin.Info($"[Massage] Orgasm {session.Orgasms} committed to live HScene counters (AcmCaress={caress}, Climax_7 at 3).");
        }

        // Called after vanilla HSceneEvaluation.Check, while its live actor counters
        // and result flags still describe this scene.
        internal static void CaptureEvaluation()
        {
            MassageSession? session;
            lock (Gate) session = _active;
            if (session == null || session.EvaluationCaptured) return;

            try
            {
                var live = HSceneEvaluation.Result();
                session.ResultSex = live.Item1;
                session.ResultId = live.Item2;
                session.Points = HSceneEvaluation.GetPoint(live.Item1, live.Item2);
                var adv = ADV.ADVManager.Instance;
                if (adv != null)
                    adv.HSceneEvaluation = new Il2CppSystem.ValueTuple<int, int>(session.ResultSex, session.ResultId);
                session.EvaluationCaptured = true;
                Plugin.Info($"[Massage] Live HScene result captured: sex={session.ResultSex} result={session.ResultId} points={session.Points} orgasms={session.Orgasms}.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Massage] Live HScene evaluation capture failed: {ex.Message}");
            }
        }

        // Post-H talk tails normally call the actor-based synthetic overload. For
        // this action pair only, feed them the live scene result Check just built.
        internal static bool TryGetLiveResult(SaveData.Actor? me, SaveData.Actor? you, out int result)
        {
            result = -1;
            int a = IndexOf(me), b = IndexOf(you);
            lock (Gate)
            {
                if (!_hasCompletedResult
                    || !HasLiveTalkPair(_completedPlayerIndex, _completedTargetIndex)) return false;
                if (!((a == _completedPlayerIndex && b == _completedTargetIndex) ||
                      (a == _completedTargetIndex && b == _completedPlayerIndex))) return false;
                result = _completedResult;
                if (a == _completedPlayerIndex) _playerResultRead = true;
                else _targetResultRead = true;
                if (_playerResultRead && _targetResultRead) ClearCompletedResult();
            }
            Plugin.Info($"[Massage] Post-H Result redirected to live scene result {result} for pair {a}/{b}.");
            return true;
        }

        private static bool HasLiveTalkPair(int playerIdx, int targetIdx)
        {
            try
            {
                var tasks = Manager.TalkManager.Instance?.tasks;
                if (tasks == null || playerIdx < 0 || targetIdx < 0) return false;
                foreach (var task in tasks)
                    if (CharaUtil.TaskHasPair(task, playerIdx, targetIdx)) return true;
            }
            catch { }
            return false;
        }

        internal static void CompleteAction()
        {
            lock (Gate) ClearCompletedResult();
        }

        internal static void EndScene(HScene? scene)
        {
            MassageSession? session;
            lock (Gate)
            {
                if (scene == null || _active == null || !ReferenceEquals(scene, _active.Scene)) return;
                session = _active;
            }
            EndScene(session);
        }

        public static void EndScene(MassageSession? session)
        {
            if (session == null) return;
            lock (Gate)
            {
                if (!ReferenceEquals(_active, session)) return;
                session.EndedUtc = DateTime.UtcNow;
                session.IsActive = false;
                _active = null;
                if (session.EvaluationCaptured)
                {
                    _hasCompletedResult = true;
                    _completedPlayerIndex = session.PlayerIndex;
                    _completedTargetIndex = session.TargetIndex;
                    _completedResult = session.ResultId;
                    _playerResultRead = false;
                    _targetResultRead = false;
                }
            }
            Plugin.Info($"[Massage] Session finalized: orgasms={session.Orgasms}, target={session.TargetIndex}.");
        }

        internal static void Reset()
        {
            lock (Gate)
            {
                if (_active != null)
                {
                    _active.EndedUtc = DateTime.UtcNow;
                    _active.IsActive = false;
                }
                _pending = null;
                _active = null;
                ClearCompletedResult();
            }
        }

        private static void ClearCompletedResult()
        {
            _hasCompletedResult = false;
            _completedPlayerIndex = -1;
            _completedTargetIndex = -1;
            _completedResult = -1;
            _playerResultRead = false;
            _targetResultRead = false;
        }

        internal static int IndexOf(SaveData.Actor? actor)
        {
            try { return actor?.charasGameParam.Index ?? -1; } catch { return -1; }
        }
    }
}
