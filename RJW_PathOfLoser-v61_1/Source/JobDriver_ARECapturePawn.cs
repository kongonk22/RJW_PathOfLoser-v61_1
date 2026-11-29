using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    public sealed class JobDriver_ARECapturePawn : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return true;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(TargetIndex.A);
            // Do NOT FailOnAggroMentalState / FailOn(() => pawn.Downed) for the capturer —
            // they must keep going while alive. Target death still cancels via FailOnDestroyedOrNull.

            Toil go = Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            go.FailOnDespawnedOrNull(TargetIndex.A);
            // Ignore combat opportunity while pathing to the victim.
            go.atomicWithPrevious = false;
            go.tickAction = delegate
            {
                // Never start a fight stance while pathing to the abduction target.
                if (pawn.stances?.curStance != null
                    && pawn.stances.curStance.GetType().Name.IndexOf("Busy", System.StringComparison.Ordinal) >= 0
                    && pawn.CurJobDef != null && pawn.CurJobDef.defName == "ARE_CapturePawn")
                {
                    // leave stun alone; only suppress attack stances if possible
                }
            };
            yield return go;

            // On contact: full sedation + force incap so the target cannot counterattack.
            Toil sedate = new Toil
            {
                initAction = delegate
                {
                    Pawn target = TargetA.Pawn;
                    if (target == null || target.Dead) { EndJobWith(JobCondition.Incompletable); return; }

                    // RJW prostration (same duration as old ARE_Sedation: 17500 ticks).
                    HediffDef submitting = DefDatabase<HediffDef>.GetNamedSilentFail("Hediff_Submitting");
                    if (submitting != null)
                    {
                        Hediff existing = target.health.hediffSet.GetFirstHediffOfDef(submitting);
                        if (existing != null)
                            target.health.RemoveHediff(existing);
                        Hediff h = HediffMaker.MakeHediff(submitting, target);
                        target.health.AddHediff(h);
                        HediffComp_Disappears comp = h.TryGetComp<HediffComp_Disappears>();
                        if (comp != null)
                            comp.ticksToDisappear = 17500;
                    }

                    // Guarantee downed/haulable if prostration alone is not enough yet.
                    if (!target.Downed)
                    {
                        HealthUtility.DamageUntilDowned(target, true);
                        if (!target.Downed && target.stances != null)
                            target.stances.stunner?.StunFor(600, pawn, false, false);
                    }

                    // Clear any attacking job the target had so they stop hitting the capturer.
                    if (target.jobs != null && target.CurJob != null)
                        target.jobs.EndCurrentJob(JobCondition.InterruptForced, true);

                    HediffDef strength = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_CarryStrength");
                    if (strength != null && !pawn.health.hediffSet.HasHediff(strength))
                        pawn.health.AddHediff(strength);

                    Log.Message("[POL] Capture applied Hediff_Submitting " + target.LabelShort + "; downed=" + target.Downed);
                    Messages.Message("여성 정착민이 납치당하고 있습니다! 빠르게 구출하거나 ... 혹은 내버려둘까요?", MessageTypeDefOf.ThreatBig);
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
            yield return sedate;

            // Brief pause so the health system registers Downed before haul starts.
            yield return Toils_General.Wait(30, TargetIndex.None);

            Toil ensureDown = new Toil
            {
                initAction = delegate
                {
                    Pawn target = TargetA.Pawn;
                    if (target == null || target.Dead)
                    {
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }
                    if (!target.Downed)
                    {
                        // Last resort: damage until downed again, then continue if possible.
                        HealthUtility.DamageUntilDowned(target, true);
                    }
                    if (target.Dead)
                    {
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }
                    // Even if still not formally Downed, allow carry if heavily sedated.
                    HediffDef strength = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_CarryStrength");
                    if (strength != null && !pawn.health.hediffSet.HasHediff(strength))
                        pawn.health.AddHediff(strength);
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
            yield return ensureDown;

            // StartCarryThing requires a downed/item-like pawn; if still standing, job may fail —
            // DamageUntilDowned above should make them haulable.
            yield return Toils_Haul.StartCarryThing(TargetIndex.A);
            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);

            Toil transfer = new Toil
            {
                initAction = delegate
                {
                    IntVec3 edge = pawn.Position;
                    Thing dropped;
                    if (pawn.carryTracker.TryDropCarriedThing(edge, ThingPlaceMode.Near, out dropped, null)
                        && dropped is Pawn captured && !captured.Dead)
                    {
                        HediffDef strength = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_CarryStrength");
                        Hediff strengthHediff = strength == null ? null : pawn.health.hediffSet.GetFirstHediffOfDef(strength);
                        if (strengthHediff != null) pawn.health.RemoveHediff(strengthHediff);
                        bool insects = pawn.Faction == Faction.OfInsects;
                        AREEventKind kind = insects ? AREEventKind.InsectAbduction : AREEventKind.HumanoidAbduction;
                        WorldComponent_AREEventController controller = Find.World.GetComponent<WorldComponent_AREEventController>();
                        int captureGroupId = controller?.GetCaptureGroupId(pawn) ?? 0;
                        AREEventRecord record = controller?.StartPocketEvent(
                            kind, pawn.Map, new[] { captured }, pawn.Faction, 6, insects ? 7 : Rand.RangeInclusive(3, 4), insects, captureGroupId);
                        if (record != null)
                        {
                            controller?.ClearCaptureGroup(pawn);
                            Log.Message("[POL] Capture group " + captureGroupId + " moved " + captured.LabelShort
                                + " into shared room; total participants=" + record.participants.Count + ".");
                            pawn.ExitMap(false, Rot4.Invalid);
                        }
                        else Log.Error("[POL] Capture reached exit but event map creation failed.");
                    }
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
            yield return transfer;
        }
    }

    public sealed class JobDriver_AREGuestStay : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            Toil gotoColony = Toils_Goto.GotoCell(TargetIndex.A, PathEndMode.OnCell);
            Toil chooseNextSpot = new Toil
            {
                initAction = delegate
                {
                    if (pawn.Map != null)
                        job.targetA = CellFinder.RandomSpawnCellForPawnNear(pawn.Map.Center, pawn.Map, 10);
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
            yield return gotoColony;
            yield return Toils_General.Wait(300, TargetIndex.None);
            yield return chooseNextSpot;
            yield return Toils_Jump.Jump(gotoColony);
        }
    }
}
