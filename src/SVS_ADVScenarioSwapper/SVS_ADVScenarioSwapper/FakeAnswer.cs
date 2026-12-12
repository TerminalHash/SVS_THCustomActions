#nullable enable
using System.Collections.Generic;

namespace SVS_ADVScenarioSwapper
{
    /// <summary>
    /// Cross-plugin answer marker. The judge owner records whether the answer
    /// it just produced was fake for a specific NPC and command. Markers are
    /// command-scoped because MoreActions judges every menu entry before the
    /// selected action runs; a later preview must not erase an earlier marker.
    /// </summary>
    public static class FakeAnswer
    {
        private readonly struct Marker
        {
            public readonly int NpcIdx;
            public readonly bool FakeYes;
            public readonly bool FakeNo;

            public Marker(int npcIdx, bool fakeYes, bool fakeNo)
            {
                NpcIdx = npcIdx;
                FakeYes = fakeYes;
                FakeNo = fakeNo;
            }
        }

        private static readonly Dictionary<int, Marker> Markers = new();
        private static readonly object Gate = new();

        /// <summary>Legacy unscoped marker, kept for older consumers.</summary>
        public static void Set(int npcIdx, bool fakeYes, bool fakeNo)
            => Set(-1, npcIdx, fakeYes, fakeNo);

        /// <summary>Set the marker after a judge decision; call once per answer.</summary>
        public static void Set(int commandNo, int npcIdx, bool fakeYes, bool fakeNo)
        {
            lock (Gate)
            {
                if (npcIdx < 0 || (!fakeYes && !fakeNo))
                {
                    Markers.Remove(commandNo);
                    return;
                }
                Markers[commandNo] = new Marker(npcIdx, fakeYes, fakeNo);
            }
        }

        /// <summary>Clear the marker for one command at the start of its judge.</summary>
        public static void Reset(int commandNo)
        {
            lock (Gate) Markers.Remove(commandNo);
        }

        /// <summary>Clear every pending marker (save/session reset).</summary>
        public static void ResetAll()
        {
            lock (Gate) Markers.Clear();
        }

        /// <summary>Legacy reset: clear every pending marker.</summary>
        public static void Reset() => ResetAll();

        /// <summary>
        /// Peek at the marker for this NPC and command without consuming it.
        /// Falls back to the legacy unscoped marker. A marker for another NPC
        /// or command stays pending.
        /// </summary>
        internal static bool TryPeek(int npcIdx, int commandNo,
            out bool fakeYes, out bool fakeNo, out int markerCommandNo)
        {
            fakeYes = false;
            fakeNo = false;
            markerCommandNo = commandNo;
            lock (Gate)
            {
                if (Markers.TryGetValue(commandNo, out var marker) && Match(marker, npcIdx))
                {
                    fakeYes = marker.FakeYes;
                    fakeNo = marker.FakeNo;
                    return true;
                }
                if (Markers.TryGetValue(-1, out marker) && Match(marker, npcIdx))
                {
                    fakeYes = marker.FakeYes;
                    fakeNo = marker.FakeNo;
                    markerCommandNo = -1;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Consume only the marker that was actually used.</summary>
        internal static void Clear(int npcIdx, int commandNo)
        {
            lock (Gate)
            {
                if (Markers.TryGetValue(commandNo, out var marker) && Match(marker, npcIdx))
                    Markers.Remove(commandNo);
            }
        }

        private static bool Match(in Marker marker, int npcIdx)
            => npcIdx >= 0 && marker.NpcIdx == npcIdx && (marker.FakeYes || marker.FakeNo);
    }
}
