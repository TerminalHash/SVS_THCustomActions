// ScenarioSwap.cs
/*
    Main logic for scenario swap feature.
*/

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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

        // Last variant per asset: the doc forbids playing the same line twice
        // in a row when several candidates exist.
        private static readonly Dictionary<string, string> LastPick =
            new(StringComparer.OrdinalIgnoreCase);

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

                SaveData.Actor? heroine = CurrentHeroine();
                if (heroine == null) return;

                var variants = ExistingVariants(heroine, bundle, asset);
                if (variants == null || variants.Count == 0) return;

                var candidates = BuildCandidates(heroine, asset, variants);
                if (candidates.Count == 0) return;

                string? suffix = PickWeighted(asset, candidates);
                if (suffix == null) return;
                string flag = suffix.TrimStart('_').Replace("_", "");
                if (!SetFlag(flag, true)) return;

                Plugin.Info($"[Swap] '{asset}' + '{suffix}' ({TraitIds(heroine)}).");
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Swap] Scenario swap failed: {ex.Message}"); }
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
                return string.Equals(asset, "no_0", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(asset, "n_0", StringComparison.OrdinalIgnoreCase);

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
                || stem.EndsWith("n", StringComparison.OrdinalIgnoreCase))
                return number == "0";
            return true;
        }

        private static List<string> BuildCandidates(SaveData.Actor heroine, string asset,
            HashSet<string> variants)
        {
            var list = new List<string>();
            int pcSex = PcSex();

            try
            {
                var answer = heroine.gameParameter?.individuality?.answer;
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
                    if (HasTrait(answer, TraitSingleminded) && InLoveWithSomeone(heroine))
                        AddIfExists(list, asset, SinglemindInLoveSuffix, variants);
                }
            }
            catch { }

            // MAHelpers marks a fake/forced answer for a specific NPC in
            // FakeAnswer. A fake YES belongs to the YES/base branch, a forced
            // NO to the no_0 branch; the marker is consumed only when this
            // asset is on the matching branch and the variant really exists,
            // so an unrelated asset cannot steal or lose it.
            bool marked = false;
            try
            {
                var answer = heroine.gameParameter?.individuality?.answer;
                int npcIdx = heroine.charasGameParam.Index;
                if (FakeAnswer.TryPeek(npcIdx, out bool fakeYes, out bool fakeNo))
                {
                    marked = true;
                    bool noBranch = IsReplyAsset(asset, "no", "0");
                    bool whatIsThatBranch = IsReplyAsset(asset, "n", "0");
                    bool used = false;
                    if (fakeYes && !noBranch && !whatIsThatBranch)
                    {
                        used |= AddIfExists(list, asset, FakeYesSuffix, variants);
                        if (answer != null && HasTrait(answer, TraitSchemer))
                            used |= AddIfExists(list, asset, FakeYesSchemerSuffix, variants);
                    }
                    if (fakeNo && noBranch)
                        used |= AddIfExists(list, asset, FakeNoSuffix, variants);
                    if (used) FakeAnswer.Clear(npcIdx);
                }
            }
            catch { }

            // Experimental generic fake answers. Hardcoded judge cases keep
            // their own marker and are never touched by the setting; this only
            // adds a fake dialogue line for an NPC whose answer was not marked.
            if (!marked && Plugin.AllowFakeAnswers != null && Plugin.AllowFakeAnswers.Value)
                AddGenericFake(list, asset, variants);

            // NPC block for sex-related scenarios. isFutanari only matters for
            // a female, and the specific _futa line replaces _female.
            int sex = -1;
            try { sex = heroine.parameter.sex; } catch { }
            bool futa = false;
            try { futa = heroine.parameter.isFutanari; } catch { }

            if (sex == 0) AddIfExists(list, asset, "_male", variants);
            else if (sex == 1 && futa) AddIfExists(list, asset, "_futa", variants);
            else if (sex == 1) AddIfExists(list, asset, "_female", variants);

            // PC block for sex-related scenarios
            bool pcFutanari = PcIsFutanari();

            if (pcSex == 0) AddIfExists(list, asset, "_pcmale", variants);
            else if (pcSex == 1 && pcFutanari) AddIfExists(list, asset, "_pcfuta", variants);
            else if (pcSex == 1) AddIfExists(list, asset, "_pcfemale", variants);

            // complex cases
            if (BothLovers(heroine)) AddIfExists(list, asset, "_inlove", variants);
            if (IsCheaterTowardsPc(heroine)) AddIfExists(list, asset, GuessCheatSuffix, variants);

            return list;
        }

        // Uniform except for _guesscheat, which the doc wants used more often.
        // Excludes the asset's previous pick so a line never repeats twice in
        // a row; when the only unique variant just played, the default line is
        // preferred instead of repeating it, so unique lines stay ahead of it.
        // Returns null when the base scenario should play unchanged.
        private static string? PickWeighted(string asset, List<string> candidates)
        {
            if (LastPick.TryGetValue(asset, out string? last))
            {
                if (candidates.Count == 1)
                {
                    if (candidates[0] != last) return Pick();
                    LastPick.Remove(asset);
                    return null;
                }
                var withoutLast = candidates.FindAll(c => c != last);
                if (withoutLast.Count > 0) candidates = withoutLast;
            }

            return Pick();

            // Weighted pick over the current candidates.
            string Pick()
            {
                int total = 0;
                foreach (var candidate in candidates) total += WeightOf(candidate);
                int roll = UnityEngine.Random.Range(0, total);
                foreach (var candidate in candidates)
                {
                    roll -= WeightOf(candidate);
                    if (roll < 0) { LastPick[asset] = candidate; return candidate; }
                }
                string fallback = candidates[candidates.Count - 1];
                LastPick[asset] = fallback;
                return fallback;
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

        private static int PcSex()
        {
            try { return SV.GameChara.Player?.parameter?.sex ?? -1; } catch { return -1; }
        }

        private static bool PcIsFutanari()
        {
            try { return SV.GameChara.Player?.parameter?.isFutanari ?? false; } catch { return false; }
        }

        // True for the generic reply branch (standalone no_0/n_0 or embedded
        // ...no0/...n0). no_1+/n_1+ and ln line numbers are not replies.
        private static bool IsReplyAsset(string asset, string stem, string number)
        {
            if (asset.StartsWith("no_", StringComparison.OrdinalIgnoreCase)
                || asset.StartsWith("n_", StringComparison.OrdinalIgnoreCase))
                return string.Equals(asset, stem + "_" + number, StringComparison.OrdinalIgnoreCase);

            if (string.Equals(asset, "no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(asset, "n", StringComparison.OrdinalIgnoreCase))
                return false;

            int digits = asset.Length;
            while (digits > 0 && char.IsDigit(asset[digits - 1])) digits--;
            if (digits == asset.Length) return false;

            string assetStem = asset.Substring(0, digits);
            string assetNumber = asset.Substring(digits);
            if (assetStem.EndsWith("ln", StringComparison.OrdinalIgnoreCase)) return false;
            return assetStem.EndsWith(stem, StringComparison.OrdinalIgnoreCase)
                && assetNumber == number;
        }

        // Experimental option: the answer itself stays vanilla; only the
        // matching fake dialogue variant is offered, so no action effect is
        // altered. Hardcoded judge markers bypass this (see BuildCandidates).
        private static void AddGenericFake(List<string> list, string asset,
            HashSet<string> variants)
        {
            if (UnityEngine.Random.Range(0, 100) >= GenericFakeChance) return;
            if (IsReplyAsset(asset, "no", "0"))
                AddIfExists(list, asset, FakeNoSuffix, variants);
            else if (!IsReplyAsset(asset, "n", "0"))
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
        private static HashSet<string>? ExistingVariants(SaveData.Actor heroine, string bundle,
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
                if (manager == null) return null;
                var scene = manager.gameObject.GetComponentInChildren<ADVScene>();
                if (scene == null) return null;
                return scene._scenario?.CurrentHeroine;
            }
            catch { return null; }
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
                    if (_getAssetType == null) continue;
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
                if (method == null) return false;
                method.Invoke(null, new object[] { flag, on });
                return true;
            }
            catch { return false; }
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

        private static string TraitIds(SaveData.Actor heroine)
        {
            try
            {
                var answer = heroine.gameParameter?.individuality?.answer;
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
