using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace QuestEditor_Library
{
    /// <summary>
    /// Which player faction a quest book instance belongs to, and the maps it counts.
    ///
    /// In single player there is one player faction and nothing here changes behaviour. A game with
    /// several player factions (Multiplayer's multifaction mode) runs the objective check from a
    /// world-level tick where <see cref="Faction.OfPlayer"/> is not the book's faction, so the book
    /// carries its owner and counts only that faction's maps and things.
    /// </summary>
    public static class QuestBookFactionUtility
    {
        /// <summary>
        /// Optional hook, set by a multiplayer integration: enters a scope in which
        /// <see cref="Faction.OfPlayer"/> and the per-faction world and map data (resource counter,
        /// zones, research) are the given faction's; disposing it restores the previous state. Null
        /// (single player) means no swap is needed. It must be deterministic - it runs in the
        /// simulation.
        /// </summary>
        public static Func<Faction, IDisposable?>? FactionScope;

        /// <summary>
        /// Scope for <paramref name="faction"/>, or null when no hook is set. Called even when the faction
        /// already is <see cref="Faction.OfPlayer"/>: a multiplayer world-level command sets the player
        /// faction without swapping its map data in.
        /// </summary>
        public static IDisposable? Enter(Faction? faction)
        {
            if (faction == null || FactionScope == null)
            {
                return null;
            }
            return FactionScope(faction);
        }

        /// <summary>
        /// The faction a new book belongs to: a player faction whose settlement the quest looks at, else
        /// the current player faction if it has a home map, else the first player faction (faction list
        /// order) with a home map, else the current player faction.
        /// </summary>
        public static Faction DefaultOwner(Quest? quest)
        {
            if (quest != null)
            {
                foreach (GlobalTargetInfo target in quest.QuestLookTargets)
                {
                    if (target.HasWorldObject && target.WorldObject is Settlement settlement && settlement.Faction?.IsPlayer == true)
                    {
                        return settlement.Faction;
                    }
                }
            }
            Faction ofPlayer = Faction.OfPlayer;
            if (ofPlayer != null && HasHomeMap(ofPlayer))
            {
                return ofPlayer;
            }
            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading)
            {
                if (faction.IsPlayer && HasHomeMap(faction))
                {
                    return faction;
                }
            }
            return ofPlayer;
        }

        /// <summary>
        /// The player faction quest actions act for. With one player faction this is always
        /// <see cref="Faction.OfPlayer"/>. With several (multifaction) <see cref="Faction.OfPlayer"/> can be a
        /// faction that owns nothing (Multiplayer's spectator faction in world-level ticks), so the first of
        /// these that owns a home map wins: <paramref name="preferred"/> (e.g. the faction that queued a
        /// delayed action), the player owner of <paramref name="map"/>, the player owner of a target or its
        /// map, <see cref="Faction.OfPlayer"/>, then <see cref="DefaultOwner"/> for the quest.
        /// </summary>
        public static Faction ContextPlayerFaction(Map? map = null, Quest? quest = null, IEnumerable<TargetInfo>? targets = null, Faction? preferred = null)
        {
            Faction ofPlayer = Faction.OfPlayer;
            if (!Multifaction())
            {
                return ofPlayer;
            }
            if (preferred != null && preferred.IsPlayer && HasHomeMap(preferred))
            {
                return preferred;
            }
            Faction? owner = MapPlayerOwner(map);
            if (owner != null)
            {
                return owner;
            }
            if (targets != null)
            {
                foreach (TargetInfo target in targets)
                {
                    if (target.Thing?.Faction is Faction faction && faction.IsPlayer && HasHomeMap(faction))
                    {
                        return faction;
                    }
                    owner = MapPlayerOwner(target.Map);
                    if (owner != null)
                    {
                        return owner;
                    }
                }
            }
            if (ofPlayer != null && HasHomeMap(ofPlayer))
            {
                return ofPlayer;
            }
            return DefaultOwner(quest);
        }

        private static bool Multifaction()
        {
            int count = 0;
            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading)
            {
                if (faction.IsPlayer && ++count > 1)
                {
                    return true;
                }
            }
            return false;
        }

        private static Faction? MapPlayerOwner(Map? map)
        {
            Faction? faction = map?.info?.parent?.Faction;
            return faction != null && faction.IsPlayer && IsOwnedHome(map!, faction) ? faction : null;
        }

        /// <summary>Player faction looked up by load id or name (ordinal, case-insensitive); null when none matches.</summary>
        public static Faction? FindPlayerFaction(string? idOrName)
        {
            if (idOrName.NullOrEmpty())
            {
                return null;
            }
            string key = idOrName.Trim();
            List<Faction> factions = Find.FactionManager.AllFactionsListForReading;
            if (int.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int loadId))
            {
                Faction byId = factions.FirstOrDefault(f => f.IsPlayer && f.loadID == loadId);
                if (byId != null)
                {
                    return byId;
                }
            }
            return factions.FirstOrDefault(f => f.IsPlayer && string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Home maps of <paramref name="faction"/>. For the current player faction this is vanilla's
        /// <see cref="Map.IsPlayerHome"/>; for another player faction, the maps whose parent it owns and
        /// that can be a player home.
        /// </summary>
        public static IEnumerable<Map> HomeMaps(Faction faction)
        {
            if (faction == null)
            {
                return Enumerable.Empty<Map>();
            }
            if (faction == Faction.OfPlayer)
            {
                return Find.Maps.Where(map => map.IsPlayerHome);
            }
            return Find.Maps.Where(map => IsOwnedHome(map, faction));
        }

        private static bool HasHomeMap(Faction faction)
        {
            return Find.Maps.Any(map => IsOwnedHome(map, faction));
        }

        private static bool IsOwnedHome(Map map, Faction faction)
        {
            MapParent parent = map?.info?.parent;
            return parent != null && parent.Faction == faction && parent.def.canBePlayerHome;
        }
    }
}
