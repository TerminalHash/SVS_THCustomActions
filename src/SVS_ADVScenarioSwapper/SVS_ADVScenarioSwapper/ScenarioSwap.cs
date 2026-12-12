// ScenarioSwap.cs
/*
    Main logic for scenario swap feature.
*/

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using ADV;
using UnityEngine;

namespace SVS_ADVScenarioSwapper
{
    /// <summary>
    /// Trait/situation dialogue variants for scenario assets. A variant is an
    /// ADVLoader tag file beside the base scenario
    /// (<c>chara_bmail100_masochist.json</c>); the swap sets the tag flag
    /// instead of rewriting the asset name, so trigger/refusal detection still
    /// sees <c>a_509</c> / <c>no_0</c>. ADVLoader clears flags after each load,
    /// hence the high-priority <c>OpenData.Load</c> prefix. ADVLoader is a hard
    /// dependency; the reflection bridge only avoids a compile-time reference.
    ///
    /// Trait suffixes are single lowercase tags: ADVLoader treats every
    /// '_'-separated word as its own tag, so multi-word names are collapsed
    /// (<c>_bwguys</c>, <c>_hotheaded</c>). The non-trait cases are
    /// <c>_inlove</c>, <c>_male</c>/<c>_female</c>/<c>_futa</c>,
    /// <c>_pcmale</c>/<c>_pcfemale</c>/<c>_pcfuta</c>,
    /// <c>_singlemindinlove</c> and <c>_guesscheat</c>. The numeric
    /// <c>_trait{id}</c> form is tried only with the test setting.
    /// Fake answers are runtime outcomes: a judge owner marks them and the
    /// matching branch gets <c>_fakeyes</c>/<c>_fakeno</c>; the experimental
    /// "Allow fake answers" setting adds the same variants for every NPC.
    /// Candidates must exist in the folder ADVLoader will search; several are
    /// picked at random (<c>_guesscheat</c> is weighted higher), and only the
    /// generic <c>no_0</c>/<c>n_0</c> replies are swapped.
    /// </summary>
    internal static class ScenarioSwap
    {
        // Hardcoded suffixes, one tag each.
        private static readonly Dictionary<int, string> TraitSuffix = new()
        {
            [0] = "_easygoing",
            [1] = "_affable",
            [2] = "_bwguys",
            [3] = "_bwgirls",
            [4] = "_charming",
            [5] = "_chivalrous",
            [6] = "_trendy",
            [7] = "_obedient",
            [8] = "_positive",
            [9] = "_shy",
            [10] = "_jealous",
            [11] = "_melancholy",
            [12] = "_perverted",
            [13] = "_serious",
            [14] = "_calm",
            [15] = "_nervous",
            [16] = "_impulsive",
            [17] = "_absentminded",
            [18] = "_hotheaded",
            [19] = "_carnivorous",
            [20] = "_herbivorous",
            [21] = "_meddlesome",
            [22] = "_leader",
            [23] = "_musclehead",
            [24] = "_chatty",
            [25] = "_gluttonous",
            [26] = "_diligent",
            [27] = "_romantic",
            [28] = "_selfish",
            [29] = "_singleminded",
            [30] = "_indecisive",
            [31] = "_schemer",
            [32] = "_inoffensive",
            [33] = "_workaholic",
            [34] = "_wild",
            [35] = "_masochist",
            [36] = "_evil",
            [37] = "_thickheaded",
            [38] = "_blind",
            [39] = "_lucky",
        };

        // trait ids for checks
        private const int TraitBadWithGuys = 2;
        private const int TraitBadWithGirls = 3;
        private const int TraitSingleminded = 29;
        private const int TraitSchemer = 31;

        // Non-trait cases
        private const int CheaterStatus = 3;
        private const int CheaterWeight = 3;
        private const string SinglemindInLoveSuffix = "_singlemindinlove";
        private const string GuessCheatSuffix = "_guesscheat";
        private const string FakeYesSuffix = "_fakeyes";
        private const string FakeYesSchemerSuffix = "_schemerfakeyes";
        private const string FakeNoSuffix = "_fakeno";

        // Experimental generic fake answers ("Allow fake answers"): one in ten
        // eligible answers offers the fake variant when no hardcoded judge did.
        private const int GenericFakeChance = 10;

        // Last variant per asset/heroine/save. Keying only by asset allowed another
        // NPC or a new save to break the no-repeat guarantee.
        private static readonly Dictionary<string, string> LastPick =
            new(StringComparer.OrdinalIgnoreCase);
        private static object? _save;
        private static bool _resolveWarned;
        private static bool _flagWarned;

        // ADVLoader uses these relative roots; AddADVList can override them.
        private static readonly Dictionary<string, string> DefaultFolders = new()
        {
            ["chara"] = "abdata/mods/ADVLoader/Scenario/Chara/",
            ["common"] = "abdata/mods/ADVLoader/Scenario/Common/",
            ["other"] = "abdata/mods/ADVLoader/Scenario/Other/",
        };

        private static MethodInfo? _setFlag;
        private static MethodInfo? _getAssetType;
        private static MethodInfo? _getFolders;

        /// <summary>
        /// Called from the high-priority <c>ADV.OpenData.Load</c> prefix, i.e.
        /// after the scenario has selected its heroine but before ADVLoader
        /// resolves the tag file.
        /// </summary>
        internal static void OnOpenDataLoad(string bundle, string asset)
        {
            try
            {
                if (string.IsNullOrEmpty(asset) || !isSpecificScenarios(asset)) return;

                var save = Manager.Game.saveData;
                if (!ReferenceEquals(_save, save))
                {
                    _save = save;
                    LastPick.Clear();
                }

                SaveData.Actor? heroine = CurrentHeroine();

                var variants = ExistingVariants(heroine, bundle, asset);
                if (variants == null || variants.Count == 0) return;

                var candidates = BuildCandidates(heroine, asset, variants, out int? fakeMarkerCommandNo);
                if (candidates.Count == 0) return;

                string repeatKey = RepeatKey(asset, heroine, save);
                string? suffix = PickWeighted(repeatKey, candidates);
                if (suffix == null) return;
                string flag = suffix.TrimStart('_').Replace("_", "");
                if (!SetFlag(flag, true)) return;

                LastPick[repeatKey] = suffix;
                int npcIdx = NpcIdx(heroine);
                if (fakeMarkerCommandNo.HasValue && IsFakeSuffix(suffix))
                    FakeAnswer.Clear(npcIdx, fakeMarkerCommandNo.Value);

                Plugin.Info($"[Swap] '{asset}' + '{suffix}' ({TraitIds(heroine)}).");
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Swap] Scenario swap failed: {ex.Message}"); }
        }

        internal static void ResetState()
        {
            _save = null;
            LastPick.Clear();
            _resolveWarned = false;
            _flagWarned = false;
            FakeAnswer.ResetAll();
        }

        private static string RepeatKey(string asset, SaveData.Actor? heroine, object? save)
        {
            int npcIdx = NpcIdx(heroine);
            int saveId = save == null ? 0 : RuntimeHelpers.GetHashCode(save);
            return asset + "|" + saveId + "|" + npcIdx;
        }

        private static int NpcIdx(SaveData.Actor? heroine)
        {
            try { return heroine?.charasGameParam?.Index ?? -1; }
            catch { return -1; }
        }

        private static bool IsFakeSuffix(string suffix)
            => suffix == FakeYesSuffix || suffix == FakeYesSchemerSuffix || suffix == FakeNoSuffix;

        private static bool IsCommandScenario(string asset, int commandNo)
        {
            if (commandNo < 0) return false;
            string name = Path.GetFileNameWithoutExtension(asset.Replace('\\', '/'));
            return string.Equals(name, "a_" + commandNo, StringComparison.OrdinalIgnoreCase);
        }

        // special function for scenarios like "no" (NO answer in YesNoJudgeManager),
        // "n" ("What is that?" answer in YesNoJudgeManager) or other specific cases.
        private static bool isSpecificScenarios(string asset)
        {
            // Only the generic reply branch is swapped: no_0 for NO and n_0
            // for the "What is that?" reply. no_1+/n_1+ are action-specific
            // and keep the base.
            if (asset.StartsWith("no_", StringComparison.OrdinalIgnoreCase)
                || asset.StartsWith("n_", StringComparison.OrdinalIgnoreCase))
            {
                string raw = asset.Substring(asset.IndexOf('_') + 1);
                int dot = raw.IndexOf('.');
                if (dot >= 0) raw = raw.Substring(0, dot);
                return int.TryParse(raw, out int replyNo) && replyNo == 0;
            }

            if (string.Equals(asset, "no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(asset, "n", StringComparison.OrdinalIgnoreCase))
                return false;

            // Split a trailing reply number and inspect the stem.
            int digits = asset.Length;
            while (digits > 0 && char.IsDigit(asset[digits - 1])) digits--;
            if (digits == asset.Length) return true; // no reply number

            string stem = asset.Substring(0, digits);
            string number = asset.Substring(digits);
            if (stem.EndsWith("ln", StringComparison.OrdinalIgnoreCase))
                return true; // numbered scenario line
            if (stem.EndsWith("no", StringComparison.OrdinalIgnoreCase)
                && stem.Length > 2 && char.IsDigit(stem[stem.Length - 3]))
                return int.TryParse(number, out int noReply) && noReply == 0;
            if (stem.EndsWith("n", StringComparison.OrdinalIgnoreCase)
                && stem.Length > 1 && char.IsDigit(stem[stem.Length - 2]))
                return int.TryParse(number, out int nReply) && nReply == 0;
            return true;
        }

        private static List<string> BuildCandidates(SaveData.Actor? heroine, string asset,
            HashSet<string> variants, out int? fakeMarkerCommandNo)
        {
            var list = new List<string>();
            fakeMarkerCommandNo = null;
            int pcSex = PcSex();

            try
            {
                var answer = heroine?.gameParameter?.individuality?.answer;
                if (answer != null)
                {
                    for (int i = 0; i < answer.Length; i++)
                    {
                        int id = answer[i];
                        if (id < 0) continue;
                        // Bad with Guys only reacts to a male PC, Bad with
                        // Girls only to a female PC.
                        if (id == TraitBadWithGuys && pcSex != 0) continue;
                        if (id == TraitBadWithGirls && pcSex != 1) continue;
                        if (TraitSuffix.TryGetValue(id, out string? hardcoded))
                            AddIfExists(list, asset, hardcoded, variants);
                        if (Plugin.UseTraitSuffix != null && Plugin.UseTraitSuffix.Value)
                            AddIfExists(list, asset, "_trait" + id, variants);
                    }
                    if (heroine != null && HasTrait(answer, TraitSingleminded) && InLoveWithSomeone(heroine))
                        AddIfExists(list, asset, SinglemindInLoveSuffix, variants);
                }
            }
            catch { }

            // A command-scoped marker survives MoreActions' later menu previews.
            // It is consumed only after the selected fake suffix is applied.
            bool marked = false;
            if (heroine != null)
            {
                try
                {
                    var answer = heroine.gameParameter?.individuality?.answer;
                    int npcIdx = NpcIdx(heroine);
                    int commandNo = -1;
                    try { commandNo = heroine.charasGameParam.commandNo; } catch { }
                    if (FakeAnswer.TryPeek(npcIdx, commandNo, out bool fakeYes, out bool fakeNo,
                        out int markerCommandNo))
                    {
                        marked = true;
                        fakeMarkerCommandNo = markerCommandNo;
                        int judged = JudgeAnswer(heroine);
                        bool noBranch = IsReplyAsset(asset, "no", "0");
                        bool whatIsThatBranch = IsReplyAsset(asset, "n", "0");
                        if (fakeYes && judged == 0 && IsCommandScenario(asset, markerCommandNo)
                            && !noBranch && !whatIsThatBranch)
                        {
                            AddIfExists(list, asset, FakeYesSuffix, variants);
                            if (answer != null && HasTrait(answer, TraitSchemer))
                                AddIfExists(list, asset, FakeYesSchemerSuffix, variants);
                        }
                        if (fakeNo && judged == 1 && noBranch)
                            AddIfExists(list, asset, FakeNoSuffix, variants);
                    }
                }
                catch { }
            }

            // Experimental generic fake answers are answer-gated as well; an
            // unrelated normal asset must not offer a fake-YES line.
            if (!marked && heroine != null && Plugin.AllowFakeAnswers != null && Plugin.AllowFakeAnswers.Value)
                AddGenericFake(list, heroine, asset, variants);

            // NPC block for sex-related scenarios. isFutanari only matters for
            // a female, and the specific _futa line replaces _female.
            int sex = -1;
            bool futa = false;
            if (heroine != null)
            {
                try { sex = heroine.parameter.sex; } catch { }
                try { futa = heroine.parameter.isFutanari; } catch { }
            }

            if (sex == 0) AddIfExists(list, asset, "_male", variants);
            else if (sex == 1 && futa) AddIfExists(list, asset, "_futa", variants);
            else if (sex == 1) AddIfExists(list, asset, "_female", variants);

            // PC block for sex-related scenarios
            bool pcFutanari = PcIsFutanari();

            if (pcSex == 0) AddIfExists(list, asset, "_pcmale", variants);
            else if (pcSex == 1 && pcFutanari) AddIfExists(list, asset, "_pcfuta", variants);
            else if (pcSex == 1) AddIfExists(list, asset, "_pcfemale", variants);

            // complex cases
            if (heroine != null && BothLovers(heroine)) AddIfExists(list, asset, "_inlove", variants);
            if (heroine != null && IsCheaterTowardsPc(heroine)) AddIfExists(list, asset, GuessCheatSuffix, variants);

            // Mood-qualified forms are additional candidates, not replacements:
            // chara_bmail100mood3_masochist.json, etc.
            if (heroine != null)
            {
                int mood = CurrentMood(heroine);
                if (mood >= 0)
                {
                    var baseCandidates = list.ToArray();
                    string moodAsset = asset + "mood" + mood;
                    foreach (var suffix in baseCandidates)
                        AddIfExists(list, moodAsset, suffix, variants);
                }
            }

            return list;
        }

        // Uniform except for _guesscheat, which the doc wants used more often.
        // Excludes the asset's previous pick so a line never repeats twice in
        // a row; when the only unique variant just played, the default line is
        // preferred instead of repeating it, so unique lines stay ahead of it.
        // Returns null when the base scenario should play unchanged.
        private static string? PickWeighted(string repeatKey, List<string> candidates)
        {
            if (LastPick.TryGetValue(repeatKey, out string? last))
            {
                if (candidates.Count == 1)
                {
                    if (candidates[0] != last) return Pick();
                    return null;
                }
                var withoutLast = candidates.FindAll(c => c != last);
                if (withoutLast.Count > 0) candidates = withoutLast;
            }

            return Pick();

            // Weighted pick over the current candidates. LastPick is committed
            // by the caller only after ADVLoader accepts the flag.
            string Pick()
            {
                int total = 0;
                foreach (var candidate in candidates) total += WeightOf(candidate);
                int roll = UnityEngine.Random.Range(0, total);
                foreach (var candidate in candidates)
                {
                    roll -= WeightOf(candidate);
                    if (roll < 0) return candidate;
                }
                return candidates[candidates.Count - 1];
            }
        }

        private static int WeightOf(string suffix) =>
            suffix == GuessCheatSuffix ? CheaterWeight : 1;

        private static bool HasTrait(int[] answer, int id)
        {
            for (int i = 0; i < answer.Length; i++)
                if (answer[i] == id) return true;
            return false;
        }

        private static bool InLoveWithSomeone(SaveData.Actor heroine)
        {
            try { return heroine.charasGameParam.memory.lovers.Count > 0; } catch { return false; }
        }

        // RelationshipManager.GetRelationshipInfoParam(A, B) reads
        // A.charasGameParam.correlationTable[B.Index] and maps it through the
        // relationship table; state 3 is "浮気者！"/"Cheater!". Do not call
        // IsAdulterer itself: it also writes the table and adds logs.
        private static bool IsCheaterTowardsPc(SaveData.Actor heroine)
        {
            try
            {
                var pc = SV.GameChara.Player;
                if (pc == null) return false;
                var table = heroine.charasGameParam?.correlationTable;
                return table != null
                    && table.TryGetValue(pc.charasGameParam.Index, out int state)
                    && state == CheaterStatus;
            }
            catch { return false; }
        }

        private static int JudgeAnswer(SaveData.Actor heroine)
        {
            try { return heroine.charasGameParam?.judgeAnswer ?? -1; }
            catch { return -1; }
        }

        private static int CurrentMood(SaveData.Actor heroine)
        {
            try
            {
                var state = heroine.charasGameParam?.state;
                return state == null ? -1 : (int)state.State;
            }
            catch { return -1; }
        }

        private static int PcSex()
        {
            try { return SV.GameChara.Player?.parameter?.sex ?? -1; } catch { return -1; }
        }

        private static bool PcIsFutanari()
        {
            try { return SV.GameChara.Player?.parameter?.isFutanari ?? false; } catch { return false; }
        }

        // True for the generic reply branch (standalone no_0/n_0 or embedded
        // ...no0/...n0, including leading zeroes). no_1+/n_1+ and ln line
        // numbers are not replies.
        private static bool IsReplyAsset(string asset, string stem, string number)
        {
            if (!int.TryParse(number, out int wanted) || wanted != 0) return false;
            if (asset.StartsWith("no_", StringComparison.OrdinalIgnoreCase)
                || asset.StartsWith("n_", StringComparison.OrdinalIgnoreCase))
            {
                string prefix = stem + "_";
                if (!asset.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
                string raw = asset.Substring(prefix.Length);
                int dot = raw.IndexOf('.');
                if (dot >= 0) raw = raw.Substring(0, dot);
                return int.TryParse(raw, out int replyNo) && replyNo == 0;
            }

            if (string.Equals(asset, "no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(asset, "n", StringComparison.OrdinalIgnoreCase))
                return false;

            int digits = asset.Length;
            while (digits > 0 && char.IsDigit(asset[digits - 1])) digits--;
            if (digits == asset.Length) return false;

            string assetStem = asset.Substring(0, digits);
            string assetNumber = asset.Substring(digits);
            if (assetStem.EndsWith("ln", StringComparison.OrdinalIgnoreCase)) return false;
            if (!assetStem.EndsWith(stem, StringComparison.OrdinalIgnoreCase)) return false;
            int prefixLength = assetStem.Length - stem.Length;
            if (prefixLength < 1 || !char.IsDigit(assetStem[prefixLength - 1])) return false;
            return int.TryParse(assetNumber, out int embeddedNo) && embeddedNo == 0;
        }

        // Experimental option: the answer itself stays vanilla; only the
        // matching fake dialogue variant is offered, so no action effect is
        // altered. Hardcoded judge markers bypass this (see BuildCandidates).
        private static void AddGenericFake(List<string> list, SaveData.Actor heroine,
            string asset, HashSet<string> variants)
        {
            int judged = JudgeAnswer(heroine);
            if (UnityEngine.Random.Range(0, 100) >= GenericFakeChance) return;
            if (judged == 1 && IsReplyAsset(asset, "no", "0"))
                AddIfExists(list, asset, FakeNoSuffix, variants);
            else if (judged == 0 && !IsReplyAsset(asset, "n", "0"))
                AddIfExists(list, asset, FakeYesSuffix, variants);
        }

        private static bool AddIfExists(List<string> list, string asset, string suffix,
            HashSet<string> variants)
        {
            if (string.IsNullOrEmpty(suffix) || list.Contains(suffix)) return false;
            if (!variants.Contains(asset + suffix + ".json")) return false;
            list.Add(suffix);
            return true;
        }

        // Mirrors ADVLoader.SideLoadADV: the scenario type selects the root,
        // Chara uses the heroine's own personality folders, and only the first
        // folder containing asset*.json is consulted (ADVLoader breaks there).
        private static HashSet<string>? ExistingVariants(SaveData.Actor? heroine, string bundle,
            string asset)
        {
            try
            {
                if (!ResolveAdvLoader()) return null;
                string? key = FolderKey(asset, bundle);
                if (key == null) return null;

                string rel = "";
                try { rel = _getFolders?.Invoke(null, new object[] { key }) as string ?? ""; } catch { }
                if (string.IsNullOrEmpty(rel)) rel = DefaultFolders[key];

                string root = Path.Combine(BepInEx.Paths.GameRootPath, rel);
                if (!Directory.Exists(root)) return null;

                string[] dirs;
                if (key == "chara")
                {
                    if (heroine == null) return null;
                    int personality;
                    try { personality = heroine.personality; } catch { return null; }
                    if (personality < 0) return null;
                    dirs = Directory.GetDirectories(root, personality + "_*", SearchOption.TopDirectoryOnly);
                }
                else dirs = new[] { root };

                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var dir in dirs)
                {
                    string[] files;
                    try { files = Directory.GetFiles(dir, asset + "*.json", SearchOption.AllDirectories); }
                    catch { continue; }
                    if (files.Length == 0) continue;
                    foreach (var file in files) names.Add(Path.GetFileName(file));
                    break; // ADVLoader stops at the first folder with a match
                }
                return names;
            }
            catch { return null; }
        }

        private static string? FolderKey(string asset, string bundle)
        {
            try
            {
                object? type = _getAssetType?.Invoke(null, new object[] { asset, bundle });
                if (type == null) return null;
                return type.ToString() switch
                {
                    "Chara" => "chara",
                    "Common" => "common",
                    _ => "other",
                };
            }
            catch { return null; }
        }

        private static bool BothLovers(SaveData.Actor heroine)
        {
            try
            {
                var pc = SV.GameChara.Player;
                if (pc == null) return false;
                int npcIdx = heroine.charasGameParam.Index;
                int pcIdx = pc.charasGameParam.Index;
                if (npcIdx < 0 || pcIdx < 0) return false;
                bool npcLovesPc = heroine.charasGameParam.memory.IsLoversContainsID(pcIdx);
                bool pcLovesNpc = pc.charasGameParam.memory.IsLoversContainsID(npcIdx);
                return npcLovesPc && pcLovesNpc;
            }
            catch { return false; }
        }

        private static SaveData.Actor? CurrentHeroine()
        {
            try
            {
                var manager = ADVManager.Instance;
                if (manager != null)
                {
                    var scene = manager.gameObject.GetComponentInChildren<ADVScene>();
                    if (scene != null && scene._scenario?.CurrentHeroine != null)
                        return scene._scenario.CurrentHeroine;
                }
            }
            catch { }

            // LowCharaADV.Load is static and has no scenario instance. Its
            // active talk still carries the NPC whose Chara folder is in use.
            try
            {
                int pcIdx = SV.GameChara.Player?.charasGameParam?.Index ?? -1;
                SaveData.Actor? fallback = null;
                var tasks = Manager.TalkManager.Instance?.tasks;
                if (tasks == null) return null;
                foreach (var task in tasks)
                {
                    if (task?.charas == null) continue;
                    for (int i = 0; i < task.charas.Count && i < 2; i++)
                    {
                        var ai = task.charas[i];
                        if (ai == null) continue;
                        int idx = ai.charaData?.charasGameParam?.Index ?? -1;
                        if (idx >= 0 && idx != pcIdx) fallback = ai.charaData;
                    }
                }
                return fallback;
            }
            catch { }
            return null;
        }

        private static bool ResolveAdvLoader()
        {
            if (_getAssetType != null) return true;
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var type = assembly.GetType("SVS_ADVLoader.ADVLoader", false);
                    if (type == null) continue;
                    _getAssetType = type.GetMethod("GetAssetType",
                        BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(string), typeof(string) }, null);
                    if (_getAssetType == null)
                    {
                        if (!_resolveWarned)
                        {
                            _resolveWarned = true;
                            Plugin.Log.LogWarning("[Swap] ADVLoader.GetAssetType was not found; scenario swapping is disabled.");
                        }
                        continue;
                    }
                    var param = assembly.GetType("SVS_ADVLoader.ADVLoaderParam", false);
                    _getFolders = param?.GetMethod("GetADVFolders",
                        BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(string) }, null);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool SetFlag(string flag, bool on)
        {
            try
            {
                var method = ResolveSetFlag();
                if (method == null)
                {
                    if (!_flagWarned)
                    {
                        _flagWarned = true;
                        Plugin.Log.LogWarning("[Swap] ADVLoader.SetADVFlag was not found; scenario swapping is disabled.");
                    }
                    return false;
                }
                method.Invoke(null, new object[] { flag, on });
                return true;
            }
            catch
            {
                if (!_flagWarned)
                {
                    _flagWarned = true;
                    Plugin.Log.LogWarning($"[Swap] ADVLoader.SetADVFlag failed for '{flag}'; scenario swapping is disabled.");
                }
                return false;
            }
        }

        private static MethodInfo? ResolveSetFlag()
        {
            if (_setFlag != null) return _setFlag;
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var type = assembly.GetType("SVS_ADVLoader.ADVFlags", false);
                    if (type == null) continue;
                    _setFlag = type.GetMethod("SetADVFlag",
                        BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(string), typeof(bool) }, null);
                    if (_setFlag != null) break;
                }
            }
            catch { }
            return _setFlag;
        }

        private static string TraitIds(SaveData.Actor? heroine)
        {
            try
            {
                var answer = heroine?.gameParameter?.individuality?.answer;
                if (answer == null) return "traits=?";
                var ids = new List<string>();
                for (int i = 0; i < answer.Length; i++)
                    if (answer[i] >= 0) ids.Add(answer[i].ToString());
                return "traits=" + string.Join(",", ids.ToArray());
            }
            catch { return "traits=?"; }
        }
    }
}
