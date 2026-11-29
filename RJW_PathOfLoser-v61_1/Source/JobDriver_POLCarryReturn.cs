using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    /// <summary>
    /// Carry a downed colonist to a drop cell. Uses haul StartCarryThing (worked in v44)
    /// after ensuring job.count >= 1. Avoids custom TryStartCarry map-container errors.
    /// </summary>
    public sealed class JobDriver_POLCarryReturn : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(TargetIndex.A);
            // Ensure haul stack count is valid before the haul toil runs.
            Toil ensureCount = new Toil
            {
                initAction = delegate
                {
                    if (job != null && job.count <= 0) job.count = 1;
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
            yield return ensureCount;

            // v44 path: vanilla haul carry (works for downed pawns on the map).
            yield return Toils_Haul.StartCarryThing(TargetIndex.A);
            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);

            Toil unloadAndLeave = new Toil
            {
                initAction = delegate
                {
                    IntVec3 dropCell = pawn.Position;
                    Map map = pawn.Map;
                    Thing dropped = null;
                    if (pawn.carryTracker?.CarriedThing != null)
                        pawn.carryTracker.TryDropCarriedThing(dropCell, ThingPlaceMode.Near, out dropped, null);

                    HediffDef strength = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_CarryStrength");
                    Hediff existing = strength == null ? null : pawn.health?.hediffSet?.GetFirstHediffOfDef(strength);
                    if (existing != null) pawn.health.RemoveHediff(existing);

                    string rewardKind = null;
                    if (POLCarrierRewards.Pending.TryGetValue(pawn.thingIDNumber, out rewardKind))
                        POLCarrierRewards.Pending.Remove(pawn.thingIDNumber);
                    if (!string.IsNullOrEmpty(rewardKind) && map != null)
                        POLCarrierRewards.SpawnReward(rewardKind, map, dropCell);

                    AREEventKind dropKind = AREEventKind.GuestHeavyBottom;
                    if (POLCarrierRewards.PendingKind.TryGetValue(pawn.thingIDNumber, out dropKind))
                        POLCarrierRewards.PendingKind.Remove(pawn.thingIDNumber);
                    Pawn delivered = dropped as Pawn ?? TargetA.Pawn;
                    POLEventMessages.NotifyDeliveryComplete(dropKind, delivered);

                    if (pawn.Spawned) pawn.ExitMap(false, Rot4.Invalid);
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
            yield return unloadAndLeave;
        }
    }

    internal static class POLCarrierRewards
    {
        public static readonly Dictionary<int, string> Pending = new Dictionary<int, string>();
        public static readonly Dictionary<int, AREEventKind> PendingKind = new Dictionary<int, AREEventKind>();

        public static void SpawnReward(string rewardKind, Map map, IntVec3 cell)
        {
            if (map == null || !cell.IsValid) return;
            if (rewardKind == "bionicOrSilver")
            {
                ThingDef item = new[] { "BionicArm", "BionicLeg", "BionicEye", "Silver" }
                    .Select(DefDatabase<ThingDef>.GetNamedSilentFail)
                    .Where(d => d != null)
                    .RandomElementWithFallback(ThingDefOf.Silver);
                Thing reward = ThingMaker.MakeThing(item);
                reward.stackCount = item == ThingDefOf.Silver ? 500 : 1;
                GenPlace.TryPlaceThing(reward, cell, map, ThingPlaceMode.Near);
            }
            else if (rewardKind == "archotechAndSilver")
            {
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = 1000;
                GenPlace.TryPlaceThing(silver, cell, map, ThingPlaceMode.Near);
                ThingDef archotech = new[] { "ArchotechArm", "ArchotechLeg", "ArchotechEye" }
                    .Select(DefDatabase<ThingDef>.GetNamedSilentFail)
                    .FirstOrDefault(d => d != null);
                if (archotech != null)
                    GenPlace.TryPlaceThing(ThingMaker.MakeThing(archotech), cell, map, ThingPlaceMode.Near);
            }
        }
    }
}
