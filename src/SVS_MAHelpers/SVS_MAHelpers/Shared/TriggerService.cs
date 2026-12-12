#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using SV.Chara;
using SV.Talk;

namespace SVS_MAHelpers
{
    /// <summary>
    /// Shared action/ADV trigger detection. A trigger is an (actionNo, advName)
    /// pair: it fires when the custom ADV scenario file loads and its talk ends,
    /// or when a talk carries the action id. The ask binds to the loading talk's
    /// task on the a_NNN scenario load. Callbacks run on the main thread on the
    /// first frame after Talk End, via SimulationScene.Update.
    /// </summary>
    public static class TriggerService
    {
        private sealed class Registration
        {
            public int ActionNo;
            public string AdvName = "";
            public Action<List<AI>, string, AskState> Handler = (_, _, _) => { };
            public Func<List<AI>, string, AskState, UniTask>? AfterActionHandler;
            public Action<SaveData.Actor?>? OnScenarioLoad;
            public Action? OnCancel;
            public readonly AskState Ask = new();
        }

        private static readonly List<Registration> _regs = new();
        private static readonly List<Action<List<AI>>> _talkStarts = new();
        private static readonly List<Action> _mainThread = new();
        private static readonly List<Action> _ticks = new();

        /// <summary>
        /// Registers one action/ADV trigger. The handler runs on the main thread
        /// after Talk End; copy <see cref="AskState.Pick"/> before returning,
        /// because the ask is settled immediately after the handler completes.
        /// Registering the same action/ADV pair twice throws.
        /// <paramref name="onScenarioLoad"/> runs when this registration's a_NNN
        /// loads (the heroine may be null). <paramref name="onCancel"/> runs when
        /// the registration's pending ask is dropped by a talk-start hijack, a
        /// matching refusal reply, <see cref="UnregisterTrigger"/>, or plugin
        /// unload; it does not run after a normal fired/settled ask.
        /// </summary>
        public static void RegisterTrigger(
            int actionNo,
            string advName,
            Action<List<AI>, string, AskState> onTrigger,
            Action<SaveData.Actor?>? onScenarioLoad = null,
            Action? onCancel = null)
        {
            if (onTrigger == null) throw new ArgumentNullException(nameof(onTrigger));
            if (actionNo < 2) throw new ArgumentOutOfRangeException(nameof(actionNo));
            if (string.IsNullOrWhiteSpace(advName)) throw new ArgumentException("advName required", nameof(advName));
            string normalized = advName.Trim();
            lock (_regs)
            {
                if (_regs.Exists(r => r.ActionNo == actionNo
                    && string.Equals(r.AdvName, normalized, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException($"Trigger already registered: action={actionNo}, adv='{normalized}'.", nameof(advName));
                if (_regs.Exists(r => string.Equals(r.AdvName, normalized, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException($"ADV already registered: '{normalized}'.", nameof(advName));
                _regs.Add(new Registration
                {
                    ActionNo = actionNo,
                    AdvName = normalized,
                    Handler = onTrigger,
                    OnScenarioLoad = onScenarioLoad,
                    OnCancel = onCancel,
                });
            }
            Plugin.Info($"[Trigger] Registered action={actionNo} adv='{normalized}'.");
        }

        /// <summary>Removes every trigger registered for one action number.</summary>
        public static void UnregisterTrigger(int actionNo)
        {
            List<Registration> removed;
            lock (_regs)
            {
                removed = _regs.FindAll(r => r.ActionNo == actionNo);
                _regs.RemoveAll(r => r.ActionNo == actionNo);
            }
            foreach (var r in removed) InvokeCancel(r);
        }

        /// <summary>
        /// Registers a handler that receives the slot-order participant snapshot
        /// (nulls kept, slots 0-1 carry the pair) on every talk start, after the
        /// pending asks and their cancel callbacks have been processed.
        /// </summary>
        public static void RegisterTalkStart(Action<List<AI>> handler)
        {
            if (handler == null) return;
            lock (_talkStarts)
            {
                if (!_talkStarts.Contains(handler)) _talkStarts.Add(handler);
            }
        }

        /// <summary>Removes a previously registered talk-start handler.</summary>
        public static void UnregisterTalkStart(Action<List<AI>> handler)
        {
            if (handler == null) return;
            lock (_talkStarts) _talkStarts.Remove(handler);
        }

        /// <summary>
        /// Registers a task-gated AfterAction handler for a PC-active custom
        /// action. The returned UniTask replaces PCActiveTalkTask.AfterAction,
        /// so the game's ActionBody waits for the action flow before End.
        /// </summary>
        public static void RegisterAfterActionTrigger(int actionNo, string advName, Func<List<AI>, string, AskState, UniTask> onAfterAction)
        {
            if (onAfterAction == null) throw new ArgumentNullException(nameof(onAfterAction));
            if (actionNo < 2) throw new ArgumentOutOfRangeException(nameof(actionNo));
            if (string.IsNullOrWhiteSpace(advName)) throw new ArgumentException("advName required", nameof(advName));
            string normalized = advName.Trim();
            lock (_regs)
            {
                if (_regs.Exists(r => r.ActionNo == actionNo
                    && string.Equals(r.AdvName, normalized, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException($"Trigger already registered: action={actionNo}, adv='{normalized}'.", nameof(advName));
                if (_regs.Exists(r => string.Equals(r.AdvName, normalized, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException($"ADV already registered: '{normalized}'.", nameof(advName));
                _regs.Add(new Registration { ActionNo = actionNo, AdvName = normalized, AfterActionHandler = onAfterAction });
            }
            Plugin.Info($"[Trigger] Registered AfterAction action={actionNo} adv='{normalized}'.");
        }

        // Called by the PCActiveTalkTask.AfterAction postfix. A matching ask is
        // consumed here, not at Talk End, and the replacement task keeps the
        // game's ActionBody alive until the action flow completes.
        internal static bool OnAfterAction(PCActiveTalkTask task, out UniTask? replacement)
        {
            replacement = null;
            if (task == null) return false;
            int commandNo = -1;
            var snapshot = new List<AI>();
            try
            {
                var charas = task.charas;
                if (charas == null) return false;
                foreach (var ai in charas)
                {
                    if (ai == null) continue;
                    snapshot.Add(ai);
                }
                if (charas.Count > 0 && charas[0] != null)
                    commandNo = charas[0].charaData.charasGameParam.commandNo;
            }
            catch { return false; }

            List<Registration> regs;
            lock (_regs) regs = new List<Registration>(_regs);
            foreach (var r in regs)
            {
                if (r.ActionNo != commandNo || r.AfterActionHandler == null) continue;
                if (!r.Ask.IsActive || !r.Ask.MatchesTalk(task)) continue;
                if (!r.Ask.TryFire(true)) continue;
                var view = r.Ask.Capture(out int generation);
                view.Task = task;
                try
                {
                    Plugin.Info($"[Trigger] AfterAction fired (action={r.ActionNo}, participants={snapshot.Count}).");
                    replacement = r.AfterActionHandler(snapshot, "after-action:" + r.ActionNo, view);
                    return true;
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[Trigger] AfterAction handler failed (action={r.ActionNo}): {ex.Message}");
                    replacement = null;
                    return true;
                }
                finally { r.Ask.Settle(generation); }
            }
            return false;
        }

        /// <summary>Queues work for the next SimulationScene.Update (main thread).</summary>
        public static void RunOnMainThread(Action action)
        {
            if (action == null) return;
            lock (_mainThread) _mainThread.Add(action);
        }

        /// <summary>Registers a per-frame callback, run by the shared Update pump.</summary>
        public static void RegisterTick(Action tick)
        {
            if (tick == null) return;
            lock (_ticks)
            {
                if (!_ticks.Contains(tick)) _ticks.Add(tick);
            }
        }

        /// <summary>Removes a previously registered per-frame callback.</summary>
        public static void UnregisterTick(Action tick)
        {
            if (tick == null) return;
            lock (_ticks) _ticks.Remove(tick);
        }

        /// <summary>
        /// Pair targets from a talk's chara slots: the PC must be one of slots
        /// 0-1; every other non-PC slot-0..1 AI is an NPC target. Slots beyond
        /// index 1 (third wheels, interveners) and talks without the PC yield
        /// nothing.
        /// </summary>
        public static bool TryGetPairTargets(List<AI>? participants, out AI? pc, out List<AI> npcs)
        {
            npcs = new List<AI>();
            pc = null;
            try
            {
                if (participants == null || participants.Count == 0)
                    return false;

                var pair = participants.Take(2).ToList();
                foreach (var ai in pair)
                {
                    if (ai == null) continue;
                    try
                    {
                        var bc = ai.BehaviourCtrl;
                        if (bc != null && bc.IsPC) { pc = ai; break; }
                    }
                    catch { }
                }
                if (pc == null) return false; // no PC in the pair: not our dialogue

                foreach (var ai in pair)
                {
                    if (ai == null) continue;
                    if (ai == pc) continue;
                    var bc = ai.BehaviourCtrl;
                    if (bc == null) continue;
                    if (bc.IsPC) continue;
                    npcs.Add(ai);
                }
                return npcs.Count > 0;
            }
            catch { return false; }
        }

        internal static bool IsTargetAdv(string advName, string? asset)
        {
            if (string.IsNullOrEmpty(asset)) return false;
            string got = asset!.Trim();
            if (string.Equals(got, advName, StringComparison.OrdinalIgnoreCase)) return true;
            return got.EndsWith("/" + advName, StringComparison.OrdinalIgnoreCase)
                || got.EndsWith("\\" + advName, StringComparison.OrdinalIgnoreCase);
        }

        // Called by the scenario-load hook: starts the matching action's ask.
        internal static void OnScenarioLoad(string? bundle, string? asset, SaveData.Actor? heroine)
        {
            SaveGeneration.Poll();
            List<Registration> regs;
            lock (_regs) regs = new List<Registration>(_regs);
            int npcIdx = -1;
            if (heroine != null)
            {
                var ai = CharaUtil.ActorToAI(heroine);
                npcIdx = CharaUtil.IdxOf(ai);
                if (npcIdx < 0)
                {
                    try { npcIdx = heroine.charasGameParam.Index; } catch { }
                }
            }
            foreach (var r in regs)
            {
                if (!IsTargetAdv(r.AdvName, asset)) continue;
                int count = r.Ask.Begin(r.ActionNo, npcIdx);
                InvokeScenarioLoad(r, heroine);
                Plugin.Info($"[Trigger] Custom scenario '{asset}' started for action={r.ActionNo} with {(count < 0 ? "unknown" : count.ToString())} live talk task(s) (npc={npcIdx}).");
            }
        }

        // Called by the talk-start hook: a new talk that carries the PC or the
        // ask's NPC means the pending dialogue was interrupted by another NPC
        // (the only hijack mechanic), so its pending trigger flags are dropped
        // right here. Background chatter between unrelated NPCs cannot match.
        // Registered talk-start handlers run afterwards with the snapshot.
        internal static void OnTalkStart(SV.Talk.TalkTaskBase? task, List<AI> participants)
        {
            if (task == null) return;
            List<Registration> regs;
            lock (_regs) regs = new List<Registration>(_regs);
            foreach (var r in regs)
            {
                try
                {
                    if (!r.Ask.AbortIfTalkTookOver(task)) continue;
                    InvokeCancel(r);
                    Plugin.Info($"[Trigger] Pending ask for action={r.ActionNo} aborted: the dialogue was taken over by another talk.");
                }
                catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Talk-start cleanup failed: {ex.Message}"); }
            }

            List<Action<List<AI>>> handlers;
            lock (_talkStarts) handlers = new List<Action<List<AI>>>(_talkStarts);
            foreach (var handler in handlers)
            {
                try { handler(new List<AI>(participants)); }
                catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Talk-start handler failed: {ex.Message}"); }
            }
        }

        // Called by the scenario-load hook for n_x / no_x. The reply belongs to
        // the pending ask(s): generic 0 is only accepted when exactly one ask is
        // awaiting a reply (otherwise the attribution is ambiguous); an explicit
        // N only to the action with that id. Each AskState then only ever
        // answers for its own action.
        internal static int NoteRefusal(int number)
        {
            SaveGeneration.Poll();
            List<Registration> regs;
            lock (_regs) regs = new List<Registration>(_regs);
            List<Registration> awaiting = new();
            foreach (var r in regs)
            {
                // A fired ask already has its handler queued; a reply scenario
                // loaded afterwards belongs to the next dialogue.
                if (r.Ask.IsAwaitingReply) awaiting.Add(r);
            }
            if (awaiting.Count == 0)
            {
                Plugin.Info($"[Refusal] Reply scenario #{number} ignored: no pending action ask.");
                return 0;
            }

            Registration? target = null;
            if (number == 0)
            {
                if (awaiting.Count != 1)
                {
                    Plugin.Info($"[Refusal] Generic reply scenario #0 ignored: {awaiting.Count} asks awaiting (ambiguous).");
                    return 0;
                }
                target = awaiting[0];
            }
            else
            {
                foreach (var r in awaiting)
                    if (r.ActionNo == number) { target = r; break; }
                if (target == null)
                {
                    Plugin.Info($"[Refusal] Reply scenario #{number} ignored: no matching pending action ask.");
                    return 0;
                }
            }
            target.Ask.NoteRefusal();
            InvokeCancel(target);
            Plugin.Info($"[Refusal] Reply scenario #{number} noted for action={target.ActionNo}.");
            return 1;
        }

        // The close callback carries no action id. Route it to the single ask
        // that is still awaiting its reply; ambiguity is refused rather than
        // guessed. The picker itself is only read at close.
        internal static bool SetPick(SaveData.Actor? actor)
        {
            Registration? target = null;
            int pending = 0;
            lock (_regs)
            {
                foreach (var r in _regs)
                {
                    if (!r.Ask.IsAwaitingReply) continue;
                    target = r;
                    pending++;
                }
            }
            if (pending != 1 || target == null)
            {
                Plugin.Info($"[Picker] Close ignored: {pending} ask(s) awaiting a reply.");
                return false;
            }
            bool stored = target.Ask.SetPick(actor);
            if (stored) Plugin.Info($"[Picker] Pick stored for action={target.ActionNo}.");
            return stored;
        }

        // Called by the Talk-End hook: snapshots were captured in the prefix.
        internal static void DispatchTalkEnd(int actionNo, List<AI> snapshot, object? talkTask)
        {
            SaveGeneration.Poll();
            List<Registration> regs;
            lock (_regs) regs = new List<Registration>(_regs);
            if (regs.Count == 0 || snapshot.Count == 0) return;
            foreach (var r in regs)
            {
                try
                {
                    bool askActive = r.Ask.IsActive;
                    bool ownsAsk = askActive && r.Ask.MatchesTalk(talkTask);

                    // Direct hit: a real task carrying our action id. An active
                    // ask may only be consumed by the task that owns it; a talk
                    // that merely shares the id fires without an ask.
                    if (actionNo == r.ActionNo)
                    {
                        if (askActive && !ownsAsk)
                        {
                            Plugin.Info($"[Trigger] Direct action={r.ActionNo} skipped: active ask belongs to another talk.");
                            continue;
                        }
                        if (!r.Ask.TryFire(askActive)) continue;
                        var askView = r.Ask.Capture(out int generation);
                        var copy = new List<AI>(snapshot);
                        string reason = "action:" + r.ActionNo;
                        Plugin.Info($"[Trigger] Fired (reason={reason}, participants={copy.Count}).");
                        RunOnMainThread(() => InvokeHandler(r, copy, reason, askView, generation));
                        continue;
                    }

                    // Custom-scenario hit: only the task captured at scenario
                    // load can answer. Identity is required, so an unrelated
                    // talk (even with the PC in it) can never consume the ask.
                    if (!askActive) continue;
                    if (!ownsAsk)
                    {
                        Plugin.Info($"[Trigger] Custom ask kept active (action={r.ActionNo}): this talk was not part of its scenario.");
                    }
                    else if (TryGetPairTargets(snapshot, out _, out var peeked) && peeked.Count > 0)
                    {
                        if (!r.Ask.TryFire(true)) continue;
                        var askView = r.Ask.Capture(out int generation);
                        string reason = "adv:" + r.AdvName;
                        var copy = new List<AI>(snapshot);
                        Plugin.Info($"[Trigger] Fired (reason={reason}, participants={copy.Count}).");
                        RunOnMainThread(() => InvokeHandler(r, copy, reason, askView, generation));
                    }
                    else
                    {
                        Plugin.Info($"[Trigger] Custom ask kept active (action={r.ActionNo}): no targets in this talk.");
                    }
                }
                catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Dispatch failed: {ex.Message}"); }
            }
        }

        private static void InvokeHandler(Registration r, List<AI> copy, string reason, AskState askView, int generation)
        {
            lock (_regs)
            {
                if (!_regs.Contains(r)) return;
            }
            try { r.Handler(copy, reason, askView); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Handler failed (action={r.ActionNo}): {ex.Message}"); }
            finally { r.Ask.Settle(generation); }
        }

        private static void InvokeScenarioLoad(Registration r, SaveData.Actor? heroine)
        {
            if (r.OnScenarioLoad == null) return;
            try { r.OnScenarioLoad(heroine); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Scenario-load callback failed (action={r.ActionNo}): {ex.Message}"); }
        }

        private static void InvokeCancel(Registration r)
        {
            if (r.OnCancel == null) return;
            try { r.OnCancel(); }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Cancel callback failed (action={r.ActionNo}): {ex.Message}"); }
        }

        /// <summary>Drops all registrations and queued work during plugin unload.</summary>
        internal static void ResetAll()
        {
            List<Registration> regs;
            lock (_regs)
            {
                regs = new List<Registration>(_regs);
                _regs.Clear();
            }
            // Registrations still owned by a dependent plugin are cancelled
            // here too, so an unload never leaves action state armed.
            foreach (var r in regs) InvokeCancel(r);
            lock (_talkStarts) _talkStarts.Clear();
            lock (_mainThread) _mainThread.Clear();
            lock (_ticks) _ticks.Clear();
        }

        /// <summary>
        /// Aborts every live ask and drops queued work. Called when a different
        /// save object is loaded, so no old ask can consume a new talk.
        /// </summary>
        internal static void ResetAsks()
        {
            List<Registration> regs;
            lock (_regs) regs = new List<Registration>(_regs);
            foreach (var r in regs) r.Ask.Abort();
            lock (_mainThread) _mainThread.Clear();
            Plugin.Info("[Trigger] Session asks aborted for new save.");
        }

        // Shared pump (main thread): runs queued work, then per-frame ticks.
        internal static void Pump()
        {
            SaveGeneration.Poll();

            List<Action> due = new();
            lock (_mainThread)
            {
                if (_mainThread.Count > 0)
                {
                    due.AddRange(_mainThread);
                    _mainThread.Clear();
                }
            }
            foreach (var a in due)
            {
                try { a(); }
                catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Queued work failed: {ex.Message}"); }
            }

            List<Action> ticks;
            lock (_ticks)
            {
                if (_ticks.Count == 0) return;
                ticks = new List<Action>(_ticks);
            }
            foreach (var t in ticks)
            {
                try { t(); }
                catch (Exception ex) { Plugin.Log.LogWarning($"[Trigger] Tick failed: {ex.Message}"); }
            }
        }
    }
}
