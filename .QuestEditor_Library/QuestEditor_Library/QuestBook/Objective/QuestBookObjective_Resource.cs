using System.Linq;
using RimWorld;
using RimWorld.QuestGen;
using Verse;

namespace QuestEditor_Library
{
    public class QuestBookObjective_Resource : QuestBookObjective_ThingTarget
    {
        public override bool RequiresCheck => true;

        public override System.Collections.Generic.IEnumerable<ThingDef> GetThingTargets()
        {
            return DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.CountAsResource);
        }

        public override bool Process(QuestBookObjectiveProgress progress, Signal signal)
        {
            return false;
        }

        public override bool Check(QuestBookObjectiveProgress progress)
        {
            return Check(progress, null);
        }

        // Stored resources on the owner faction's home maps. map.resourceCounter is the current player
        // faction's; QuestBookInstance.CheckObjectives runs inside QuestBookFactionUtility.Enter(owner),
        // which a multiplayer integration uses to swap in the owner's per-faction map data.
        public override bool Check(QuestBookObjectiveProgress progress, QuestBookInstance? instance)
        {
            if (targetThingDef == null || progress == null)
            {
                return false;
            }
            Faction owner = instance?.OwnerFaction ?? Faction.OfPlayer;
            int count = QuestBookFactionUtility.HomeMaps(owner).Sum(map => map.resourceCounter.GetCount(targetThingDef));
            progress.currentCount = count;
            progress.completed = count >= TargetCount;
            return true;
        }
    }
}
