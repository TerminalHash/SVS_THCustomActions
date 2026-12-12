#nullable enable
using System;
using System.Reflection;
using SV.Chara;

namespace SVS_MAHelpers
{
    /// <summary>
    /// Small shared reads that do not belong to one action. Best-effort:
    /// unreadable state yields a sentinel instead of throwing.
    /// </summary>
    public static class Utils
    {
        /// <summary>Current save day, or -1 when unreadable.</summary>
        public static int TryReadDay()
        {
            try
            {
                var sd = Manager.Game.saveData;
                if (sd == null) return -1;
                return sd.Day;
            }
            catch { return -1; }
        }

        /// <summary>
        /// Best-effort label of the current simulation period. Transitional
        /// enum values (e.g. <c>RoomMorning_SimMorning</c>) contain '_' and are
        /// not stable periods; callers must skip them.
        /// </summary>
        public static string TryReadPeriodLabel()
        {
            try
            {
                var sim = Manager.SimulationManager.Instance;
                if (sim == null) return "unknown-period";
                // Public Mode property (SimulationMode), not the lowercase
                // native field. Transitional values still pass here.
                return "mode-" + sim.Mode;
            }
            catch { return "unknown-period"; }
        }

        private static PropertyInfo? _paramProp;
        private static PropertyInfo? _indexProp;

        /// <summary>
        /// charasGameParam.Index off a SaveData.Actor (or anything exposing it),
        /// resolved reflectively once and cached. Returns -1 when unreadable.
        /// </summary>
        public static int ReadActorIndex(object? actorObj)
        {
            try
            {
                if (actorObj == null) return -1;
                var t = actorObj.GetType();
                var pp = _paramProp;
                if (pp == null || pp.DeclaringType == null || !pp.DeclaringType.IsAssignableFrom(t))
                {
                    pp = t.GetProperty("charasGameParam");
                    if (pp == null) return -1;
                    _paramProp = pp;
                }
                object? param = pp.GetValue(actorObj, null);
                if (param == null) return -1;
                var ip = _indexProp;
                if (ip == null || ip.DeclaringType == null || !ip.DeclaringType.IsAssignableFrom(param.GetType()))
                {
                    ip = param.GetType().GetProperty("Index");
                    if (ip == null) return -1;
                    _indexProp = ip;
                }
                object? rawIndex = ip.GetValue(param, null);
                if (rawIndex == null) return -1;
                return Convert.ToInt32(rawIndex);
            }
            catch { return -1; }
        }

        /// <summary>True when the NPC shares any live TalkManager task with the PC.</summary>
        public static bool SharesActiveTalkWith(AI npcAI, int pcIdx)
        {
            try
            {
                int npcIdx = npcAI.charaData.charasGameParam.Index;
                var tasks = Manager.TalkManager.Instance?.tasks;
                if (tasks == null) return false;
                foreach (var t in tasks)
                {
                    if (t == null) continue;
                    bool hasNpc = false, hasPc = false;
                    try
                    {
                        var charas = t.charas;
                        if (charas == null) continue;
                        foreach (var ai in charas)
                        {
                            if (ai == null) continue;
                            int i;
                            try { i = ai.charaData.charasGameParam.Index; }
                            catch { continue; }
                            if (i == npcIdx) hasNpc = true;
                            if (i == pcIdx) hasPc = true;
                        }
                    }
                    catch { continue; }
                    if (hasNpc && hasPc) return true;
                }
            }
            catch { }
            return false;
        }
    }
}
