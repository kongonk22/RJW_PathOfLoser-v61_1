using System;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    public class MentalState_POLMasturbationAddiction : MentalState
    {
        private int ticksUntilRetry;
        private int failCount;
        private bool useSafeFallback;
        private bool didTeleportKick;

        public override void PreStart()
        {
            base.PreStart();
            if (pawn?.mindState != null)
                pawn.mindState.duty = null;
            pawn?.jobs?.StopAll(false);
            ticksUntilRetry = 0;
            failCount = 0;
            useSafeFallback = false;
            didTeleportKick = false;
            KickPosition();
            TryStartSexJob();
        }

        public override void PostEnd()
        {
            ClearAnimator();
            base.PostEnd();
        }

        public override void MentalStateTick(int delta)
        {
            base.MentalStateTick(delta);
            if (pawn == null || pawn.Dead || !pawn.Spawned || pawn.Downed)
                return;

            // One-time "Character Editor nudge" on the first tick after spawn into pocket maps.
            if (!didTeleportKick)
            {
                didTeleportKick = true;
                KickPosition();
                TryStartSexJob();
                ticksUntilRetry = 30;
                return;
            }

            ticksUntilRetry -= delta;
            if (ticksUntilRetry > 0)
                return;
            ticksUntilRetry = 300;

            string cur = pawn.CurJobDef?.defName ?? "";
            bool onMast = cur == "RJW_Masturbate" || cur == "Masturbate" || cur == "POL_Masturbate"
                || (pawn.jobs?.curDriver != null
                    && pawn.jobs.curDriver.GetType().Name.IndexOf("Masturbate", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!onMast)
                TryStartSexJob();
        }

        /// <summary>
        /// Pocket-map pawns sometimes need a teleport notify before path/job systems accept a sex job
        /// (user: Character Editor move starts masturbation). Replicate that without leaving the cell.
        /// </summary>
        /// <summary>
        /// Soft path/job refresh only — never moves the pawn.
        /// (Noble A woman gets a single one-tile hop in POLEventSexBehavior.ForceTileHop at event start.)
        /// </summary>
        private void KickPosition()
        {
            if (pawn == null || !pawn.Spawned) return;
            try
            {
                pawn.pather?.StopDead();
                pawn.pather?.ResetToCurrentPosition();
            }
            catch { /* ignore */ }
        }

        private void TryStartSexJob()
        {
            if (pawn?.jobs == null) return;

            if (useSafeFallback || failCount >= 3)
            {
                StartSafePolJob();
                return;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail("RJW_Masturbate")
                ?? DefDatabase<JobDef>.GetNamedSilentFail("Masturbate");
            if (def == null)
            {
                useSafeFallback = true;
                StartSafePolJob();
                return;
            }

            try
            {
                NeedDef sexNeed = DefDatabase<NeedDef>.GetNamedSilentFail("Sex")
                    ?? DefDatabase<NeedDef>.GetNamedSilentFail("SexNeed");
                if (sexNeed != null)
                {
                    Need n = pawn.needs?.TryGetNeed(sexNeed);
                    if (n != null) n.CurLevel = 0.01f;
                }
                HediffDef hump = DefDatabase<HediffDef>.GetNamedSilentFail("HumpShroomEffect");
                if (hump != null && pawn.health != null && !pawn.health.hediffSet.HasHediff(hump))
                    pawn.health.AddHediff(hump);

                ClearAnimator();
                KickPosition();
                pawn.pather?.StopDead();

                Job job = JobMaker.MakeJob(def, LocalTargetInfo.Invalid, LocalTargetInfo.Invalid, pawn.Position);
                job.playerForced = true;
                job.locomotionUrgency = LocomotionUrgency.None;
                job.expiryInterval = 999999;
                job.ignoreForbidden = true;
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
            }
            catch (Exception ex)
            {
                failCount++;
                ClearAnimator();
                if (failCount >= 3)
                {
                    useSafeFallback = true;
                    Log.Warning("[POL] RJW masturbate failed " + failCount + "x on " + pawn.LabelShort + "; safe job. " + ex.Message);
                    StartSafePolJob();
                }
            }
        }

        private void StartSafePolJob()
        {
            JobDef pol = DefDatabase<JobDef>.GetNamedSilentFail("POL_Masturbate");
            if (pol == null || pawn?.jobs == null) return;
            try
            {
                ClearAnimator();
                KickPosition();
                Job job = JobMaker.MakeJob(pol);
                job.locomotionUrgency = LocomotionUrgency.None;
                job.playerForced = true;
                job.expiryInterval = 999999;
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
            }
            catch { }
        }

        private void ClearAnimator()
        {
            if (pawn == null) return;
            try
            {
                foreach (ThingComp comp in pawn.AllComps)
                {
                    if (comp == null) continue;
                    Type t = comp.GetType();
                    if (t.Name.IndexOf("ExtendedAnimator", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    foreach (string name in new[] { "Stop", "StopAnimating", "Clear", "Reset", "EndAnimation" })
                    {
                        MethodInfo mi = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (mi != null && mi.GetParameters().Length == 0)
                        {
                            mi.Invoke(comp, null);
                            break;
                        }
                    }
                    PropertyInfo prop = t.GetProperty("IsAnimating", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (prop != null && prop.CanWrite)
                        prop.SetValue(comp, false);
                }
            }
            catch { }
        }

        public override RandomSocialMode SocialModeMax() => RandomSocialMode.Off;
    }
}
