using System.Linq;
using RimWorld;
using RimWorld.QuestGen;
using Verse;

namespace QuestEditor_Library
{
    public class QuestBookObjective_Building : QuestBookObjective_ThingTarget
    {
        public override bool RequiresCheck => true;

        public override System.Collections.Generic.IEnumerable<ThingDef> GetThingTargets()
        {
            return DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.building != null);
        }

        public override bool Process(QuestBookObjectiveProgress progress, Signal signal)
        {
            return false;
        }

        public override bool Check(QuestBookObjectiveProgress progress)
        {
            return Check(progress, null);
        }

        // Counts the owner faction's buildings on its home maps. In single player the owner is the
        // player faction and this equals listerBuildings.AllBuildingsColonistOfDef on IsPlayerHome maps.
        public override bool Check(QuestBookObjectiveProgress progress, QuestBookInstance? instance)
        {
            if (targetThingDef == null || progress == null)
            {
                return false;
            }
            Faction owner = instance?.OwnerFaction ?? Faction.OfPlayer;
            int count = QuestBookFactionUtility.HomeMaps(owner)
                .Sum(map => map.listerThings.ThingsOfDef(targetThingDef).Count(thing => thing.Faction == owner));
            progress.currentCount = count;
            progress.completed = count >= TargetCount;
            return true;
        }
    }
}
