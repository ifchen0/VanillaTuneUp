using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace VanillaTuneUp
{
    /// <summary>
    /// Only the colonists' firefighting work (WorkGiver_FightFires) ever beats out a fire on another pawn. Pawns of other
    /// factions have no work priorities, and the firefighting job giver their duties can use (JobGiver_FightFiresNearPoint)
    /// skips fires attached to pawns, so a burning NPC is left to its own 10% chance per think to pat itself out, and a
    /// downed one burns until the fire dies on its own while its friends wander around it.
    /// A non-colonist humanlike that is about to wander (every lord duty falls back to wandering once there is nothing to
    /// fight) now first goes to beat out the fire on a nearby burning pawn of its own or a non-hostile faction, with the
    /// same checks vanilla's work giver uses for colonists. Combat and other duty jobs still come first.
    /// </summary>
    [HarmonyPatchCategory("NpcExtinguishAllies")]
    [HarmonyPatch(typeof(JobGiver_Wander), "TryGiveJob")]
    public static class NpcExtinguishAllies
    {
        // Same reach vanilla gives colonists for a burning pawn outside the home area (WorkGiver_FightFires.NearbyPawnRadius).
        private const int MaxDistance = 15;

        public static bool Prefix(Pawn pawn, ref Job __result)
        {
            if (!CanHelp(pawn))
                return true;
            Fire fire = FindBurningFriend(pawn);
            if (fire == null)
                return true;
            __result = JobMaker.MakeJob(JobDefOf.BeatFire, fire);
            return false;
        }

        private static bool CanHelp(Pawn pawn)
        {
            if (pawn?.Map == null || !pawn.Spawned || pawn.Downed || pawn.InMentalState || pawn.Drafted)
                return false;
            if (!pawn.RaceProps.Humanlike || pawn.Faction == null || pawn.IsPrisoner)
                return false;
            // Colonists (and anyone else with work priorities) already do this through their firefighting work.
            return pawn.workSettings == null || !pawn.workSettings.EverWork;
        }

        private static Fire FindBurningFriend(Pawn pawn)
        {
            List<Thing> fires = pawn.Map.listerThings.ThingsOfDef(ThingDefOf.Fire);
            Fire best = null;
            int bestDist = int.MaxValue;
            for (int i = 0; i < fires.Count; i++)
            {
                if (!(fires[i] is Fire fire) || !(fire.parent is Pawn burning) || burning == pawn)
                    continue;
                int dist = IntVec3Utility.ManhattanDistanceFlat(pawn.Position, burning.Position);
                if (dist > MaxDistance || dist >= bestDist || !IsFriend(pawn, burning))
                    continue;
                if (IsBeingHandled(fire, pawn) || !pawn.CanReserve(fire))
                    continue;
                if (!pawn.CanReach(burning, PathEndMode.Touch, Danger.Deadly))
                    continue;
                best = fire;
                bestDist = dist;
            }
            return best;
        }

        // Same as WorkGiver_FightFires.FireIsBeingHandled (internal class): someone who reserved it is already close.
        private static bool IsBeingHandled(Fire fire, Pawn pawn) =>
            fire.Map.reservationManager.FirstRespectedReserver(fire, pawn)?.Position.InHorDistOf(fire.Position, 5f) ?? false;

        private static bool IsFriend(Pawn pawn, Pawn burning)
        {
            if (burning.IsPrisoner || burning.Faction == null)
                return false;
            return burning.Faction == pawn.Faction || !burning.Faction.HostileTo(pawn.Faction);
        }
    }
}
