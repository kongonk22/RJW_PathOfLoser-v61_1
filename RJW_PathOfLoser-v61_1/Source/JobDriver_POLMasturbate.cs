using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    public sealed class JobDriver_POLMasturbate : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => pawn.Downed || pawn.Dead);
            Toil loop = new Toil
            {
                defaultDuration = 6000,
                defaultCompleteMode = ToilCompleteMode.Delay,
                socialMode = RandomSocialMode.Off,
                handlingFacing = true
            };
            loop.initAction = delegate
            {
                pawn.pather?.StopDead();
            };
            loop.tickAction = delegate
            {
                if (pawn.IsHashIntervalTick(60))
                    pawn.pather?.StopDead();
            };
            yield return loop;
        }

        public override string GetReport()
        {
            int phase = (Find.TickManager.TicksGame / 2500) % 3;
            if (pawn.gender == Gender.Female)
            {
                if (phase == 0) return "자위 중 (보지).";
                if (phase == 1) return "자위 중 (아날).";
                return "자위 중 (가슴).";
            }
            return "자위 중 (자지).";
        }
    }
}
