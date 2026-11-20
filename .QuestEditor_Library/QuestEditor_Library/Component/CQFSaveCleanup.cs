using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace QuestEditor_Library
{
    /// <summary>
    /// Save-time pruning of runtime collections (entries of despawned, dead or destroyed things, ended quests, disposed maps).
    /// By default the live collection is pruned, as before. A multiplayer integration sets <see cref="PruneLiveState"/>:
    /// in multiplayer only the host saves (autosave, manual save) while every peer saves at a join point, so pruning the
    /// live state outside a join point would change it on the host alone. When it returns false only the saved copy is
    /// pruned and the live collection is left as it is.
    /// </summary>
    public static class CQFSaveCleanup
    {
        public static Func<bool> PruneLiveState;

        private static bool PruneLive => PruneLiveState == null || PruneLiveState();

        /// <summary>The list to save: <paramref name="live"/> pruned in place, or a pruned copy.</summary>
        public static List<T> Pruned<T>(List<T> live, Predicate<T> drop)
        {
            if (live == null)
            {
                return null;
            }
            if (PruneLive)
            {
                live.RemoveAll(drop);
                return live;
            }
            return live.FindAll(item => !drop(item));
        }

        /// <summary>The dictionary to save: <paramref name="live"/> pruned in place, or a pruned copy.</summary>
        public static Dictionary<TKey, TValue> Pruned<TKey, TValue>(Dictionary<TKey, TValue> live, Predicate<KeyValuePair<TKey, TValue>> drop)
        {
            if (live == null)
            {
                return null;
            }
            if (PruneLive)
            {
                live.RemoveAll(drop);
                return live;
            }
            return live.Where(pair => !drop(pair)).ToDictionary(pair => pair.Key, pair => pair.Value);
        }
    }
}
