#nullable enable
namespace SVS_MAHelpers
{
    /// <summary>
    /// Shared answer override used by the custom-action judges (505/506/509/510).
    /// The requirement docs keep forcing and fake answers separate: this helper
    /// only forces <c>ansInfo.ans</c>, while the <c>_fakeyes</c>/<c>_fakeno</c>
    /// suffix choice stays in SVS_ADVScenarioSwapper.
    /// </summary>
    internal static class PickCustomAnswer
    {
        /// <summary>
        /// Force a concrete answer and stop YesNoJudgeManager from turning a
        /// forced NO back into YES when the PC has additional function 0x16.
        /// Returns false only when a forced NO/YES would replace 難聴
        /// ("What is that?"); forcing 難聴 itself is always allowed.
        /// </summary>
        internal static bool Force(SV.YesNoJudgeManager.AnswerInfo? ansInfo,
            int answer, string? log = null)
        {
            if (ansInfo == null) return false;
            if (answer != 2 && ansInfo.ans == 2) return false;
            ansInfo.ans = answer;
            if (ansInfo.rate > 0f) ansInfo.rate = 0f;
            if (log != null) Plugin.Info(log);
            return true;
        }
    }
}
