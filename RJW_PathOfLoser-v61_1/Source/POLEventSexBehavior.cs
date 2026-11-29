using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    /// <summary>
    /// Per-event-map RJW sex behaviour (rape / masturbation loops) and end-of-event cum overlays.
    /// Uses reflection for SemenHelper so the project does not hard-reference RJW assemblies at compile time.
    /// </summary>
    internal static class POLEventSexBehavior
    {
        // Noble A women: one-tile hop once, delayed ~1s after map spawn (never males, never repeated).
        private static readonly HashSet<int> hoppedThingIds = new HashSet<int>();
        private static readonly Dictionary<int, int> pendingHopAtTick = new Dictionary<int, int>();

        private static MethodInfo _cumOnMethod;
        private static bool _cumOnResolved;

        public static void SkipAInvitationWomanOneTileUp(AREEventRecord record)
        {
            Map map = record?.eventMap;
            if (map == null || map.Disposed) return;
            Pawn woman = record.participants?.FirstOrDefault(p => IsAliveFemale(p) && p.Spawned && p.Map == map);
            if (woman == null)
            {
                Log.Warning("[POL] A-invitation skip: female participant not found on event map.");
                return;
            }

            IntVec3 destination = woman.Position + IntVec3.North;
            if (!destination.InBounds(map) || !destination.Standable(map) || destination.GetEdifice(map) != null
                || map.thingGrid.ThingsListAt(destination).Any(thing => thing is Pawn && thing != woman))
            {
                Log.Warning("[POL] A-invitation skip: north cell is not available for " + woman.LabelShort + ".");
                return;
            }
            try
            {
                SkipUtility.SkipTo(woman, destination, map);
                Log.Message("[POL] Royalty Skip moved " + woman.LabelShort + " one tile north after the A-invitation map opened.");
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] A-invitation Royalty Skip failed: " + ex.Message);
            }
        }
        public static void SetupEventStart(AREEventRecord record)
        {
            if (record == null) return;
            switch (record.kind)
            {
                case AREEventKind.GuestHeavyBottom:
                    // Males rape the kidnapped women.
                    foreach (Pawn male in record.eventPawns.Where(IsAliveHumanMale))
                        PrepHornyMale(male, applyRandomRape: true);
                    record.effectEndTick = Math.Max(record.effectEndTick, record.endTick);
                    break;

                case AREEventKind.SuspiciousNobleA:
                    foreach (Pawn woman in record.participants.Where(IsAliveFemale))
                    {
                        RemoveSubmitting(woman);
                        ApplyRooted(woman);
                        ApplyMasturbationAddiction(woman);
                        // Delay hop ~1 second (60 ticks) — immediate hop fails to start RJW anim.
                        if (woman != null && !hoppedThingIds.Contains(woman.thingIDNumber))
                        {
                            pendingHopAtTick[woman.thingIDNumber] = Find.TickManager.TicksGame + 60;
                            Log.Message("[POL] NobleA scheduled woman hop in 1s: " + woman.LabelShort);
                        }
                    }
                    foreach (Pawn male in record.eventPawns.Where(IsAliveHumanMale))
                    {
                        PrepHornyMale(male, applyRandomRape: false);
                        ApplyRooted(male);
                        ApplyMasturbationAddiction(male);
                    }
                    record.effectEndTick = Math.Max(record.effectEndTick, record.endTick);
                    break;

                case AREEventKind.SuspiciousNobleB:
                    // Women stay incapacitated. Males get rooted + masturbation addiction; animals rape via Maintain.
                    foreach (Pawn male in record.eventPawns.Where(IsAliveHumanMale))
                    {
                        PrepHornyMale(male, applyRandomRape: false);
                        ApplyRooted(male);
                        ApplyMasturbationAddiction(male);
                    }
                    record.effectEndTick = Math.Max(record.effectEndTick, record.endTick);
                    break;
            }
        }

        public static void Maintain(AREEventRecord record)
        {
            if (record == null) return;
            if (Find.TickManager.TicksGame >= record.endTick) return;

            List<Pawn> women = record.participants?.Where(IsAliveFemale).Where(p => p.Spawned).ToList()
                ?? new List<Pawn>();
            if (women.Count == 0) return;

            switch (record.kind)
            {
                case AREEventKind.TributeParley:
                    // Hostiles may only rape female participants — never watching males.
                    if (Find.TickManager.TicksGame % 120 != 0) break;
                    foreach (Pawn hostile in record.eventPawns.Where(p => p != null && !p.Dead && p.Spawned && !p.Downed))
                    {
                        // Keep heterosexual preference
                        ForceRapeJob(hostile, women, human: true);
                    }
                    break;

                case AREEventKind.GuestHeavyBottom:
                    foreach (Pawn male in record.eventPawns.Where(IsAliveHumanMale).Where(p => p.Spawned && !p.Downed))
                        ForceRapeJob(male, women, human: true);
                    break;

                case AREEventKind.SuspiciousNobleA:
                    // Process delayed one-tile hops every tick for scheduled women.
                    int now = Find.TickManager.TicksGame;
                    foreach (Pawn woman in women)
                    {
                        if (woman == null) continue;
                        int id = woman.thingIDNumber;
                        if (pendingHopAtTick.TryGetValue(id, out int due) && now >= due)
                        {
                            pendingHopAtTick.Remove(id);
                            ForceTileHop(woman);
                            // Restart masturbation after the hop so RJW anim attaches.
                            EnsureMasturbationAddiction(woman);
                        }
                    }
                    if (now % 300 != 0) break;
                    foreach (Pawn woman in women)
                    {
                        RemoveSubmitting(woman);
                        EnsureMasturbationAddiction(woman);
                        ApplyRooted(woman);
                    }
                    foreach (Pawn male in record.eventPawns.Where(IsAliveHumanMale).Where(p => p.Spawned && !p.Downed))
                    {
                        ApplyRooted(male);
                        EnsureMasturbationAddiction(male);
                    }
                    break;

                case AREEventKind.SuspiciousNobleB:
                    if (Find.TickManager.TicksGame % 300 != 0) break;
                    foreach (Pawn actor in record.eventPawns.Where(p => p != null && !p.Dead && p.Spawned && !p.Downed))
                    {
                        if (IsAliveHumanMale(actor))
                        {
                            ApplyRooted(actor);
                            EnsureMasturbationAddiction(actor);
                        }
                        else if (actor.RaceProps != null && actor.RaceProps.Animal)
                            ForceRapeJob(actor, women, human: false);
                    }
                    break;
            }
        }

        /// <summary>
        /// Face / chest / genitals / legs cum overlay when the event room closes.
        /// insectSpunk=true → RJW InsectSpunk; false → normal cum.
        /// </summary>
        public static void ApplyReturnCum(IEnumerable<Pawn> women, bool insectSpunk)
        {
            if (women == null) return;
            string splashDef = insectSpunk ? "Cumpilation_Hediff_InsectSpunk" : "Cumpilation_Hediff_Cum";
            string controllerDef = insectSpunk ? "Cumpilation_Hediff_SpunkkakeController" : "Cumpilation_Hediff_BukkakeController";
            string[] partNames = { "Head", "Jaw", "Chest", "Genitals", "Leg" };
            const float dripSeverity = 0.9f; // Cumpilation stage: dripping → drenched ("흘러나옴")

            foreach (Pawn pawn in women.Where(p => p != null && !p.Dead && p.gender == Gender.Female))
            {
                if (pawn.health?.hediffSet == null || pawn.RaceProps?.body == null) continue;
                int applied = 0;

                // Prefer Cumpilation splash hediffs on each requested body part.
                HediffDef splash = DefDatabase<HediffDef>.GetNamedSilentFail(splashDef);
                if (splash != null)
                {
                    foreach (string name in partNames)
                    {
                        foreach (BodyPartRecord part in pawn.RaceProps.body.AllParts
                            .Where(bp => bp?.def != null
                                && string.Equals(bp.def.defName, name, StringComparison.OrdinalIgnoreCase)
                                && !pawn.health.hediffSet.PartIsMissing(bp)))
                        {
                            try
                            {
                                Hediff h = HediffMaker.MakeHediff(splash, pawn, part);
                                h.Severity = dripSeverity;
                                pawn.health.AddHediff(h, part);
                                applied++;
                            }
                            catch (Exception ex)
                            {
                                Log.Warning("[POL] Cumpilation splash failed on " + name + ": " + ex.Message);
                            }
                        }
                    }
                    HediffDef ctrl = DefDatabase<HediffDef>.GetNamedSilentFail(controllerDef);
                    if (ctrl != null && !pawn.health.hediffSet.HasHediff(ctrl))
                    {
                        Hediff c = HediffMaker.MakeHediff(ctrl, pawn);
                        c.Severity = 0.85f; // full / flowing coverage controller
                        pawn.health.AddHediff(c);
                    }
                }

                // Fallback: RJW SemenHelper if Cumpilation is not loaded.
                if (applied == 0)
                {
                    EnsureCumOnMethod();
                    int semenType = insectSpunk ? 1 : 0;
                    foreach (string name in partNames)
                    {
                        foreach (BodyPartRecord part in pawn.RaceProps.body.AllParts
                            .Where(bp => bp?.def != null
                                && string.Equals(bp.def.defName, name, StringComparison.OrdinalIgnoreCase)
                                && !pawn.health.hediffSet.PartIsMissing(bp)))
                        {
                            TryCumOn(pawn, part, 0.9f, semenType);
                            applied++;
                        }
                    }
                }

                Log.Message("[POL] Applied " + (insectSpunk ? "InsectSpunk" : "CUM") + " x" + applied + " on " + pawn.LabelShort);
            }
        }


        public static void ApplyRootedPublic(Pawn pawn, int ticks)
        {
            ApplyRooted(pawn, ticks);
        }

        public static void ApplyMasturbationAddictionPublic(Pawn pawn) => EnsureMasturbationAddiction(pawn);

        /// <summary>
        /// Colony adult males enter TributeParley room near walls as masturbating spectators.
        /// </summary>
        public static void BringWatchingMales(AREEventRecord record, Map originMap)
        {
            if (record?.eventMap == null || originMap == null) return;
            Map eventMap = record.eventMap;
            List<Pawn> males = originMap.mapPawns?.FreeColonists
                .Where(p => p != null && !p.Dead && p.Spawned
                    && p.gender == Gender.Male
                    && p.ageTracker != null && p.ageTracker.AgeBiologicalYearsFloat >= 13f
                    && (record.participants == null || !record.participants.Contains(p)))
                .ToList() ?? new List<Pawn>();
            if (males.Count == 0) return;

            // Cells immediately inside the wall ring (x/z == 1 or size-2).
            List<IntVec3> wallSpots = new List<IntVec3>();
            int maxX = eventMap.Size.x - 1;
            int maxZ = eventMap.Size.z - 1;
            for (int x = 1; x < maxX; x++)
            {
                TryAddWallSpot(eventMap, new IntVec3(x, 0, 1), wallSpots);
                TryAddWallSpot(eventMap, new IntVec3(x, 0, maxZ - 1), wallSpots);
            }
            for (int z = 2; z < maxZ - 1; z++)
            {
                TryAddWallSpot(eventMap, new IntVec3(1, 0, z), wallSpots);
                TryAddWallSpot(eventMap, new IntVec3(maxX - 1, 0, z), wallSpots);
            }
            wallSpots = wallSpots.InRandomOrder().ToList();
            int spotIdx = 0;

            foreach (Pawn male in males)
            {
                try
                {
                    if (male.Spawned) male.DeSpawn();
                    IntVec3 inward = IntVec3.Invalid;
                    while (spotIdx < wallSpots.Count && !inward.IsValid)
                    {
                        IntVec3 c = wallSpots[spotIdx++];
                        if (c.Standable(eventMap) && c.GetFirstPawn(eventMap) == null)
                            inward = c;
                    }
                    if (!inward.IsValid)
                        inward = CellFinder.RandomSpawnCellForPawnNear(eventMap.Center, eventMap, 4);
                    GenSpawn.Spawn(male, inward, eventMap);
                    male.pather?.StopDead();
                    // 6h rooted + masturbation addiction for every watching male
                    ApplyRooted(male, 6 * 2500);
                    EnsureMasturbationAddiction(male);
                    if (record.participants == null) record.participants = new List<Pawn>();
                    if (!record.participants.Contains(male))
                        record.participants.Add(male);
                    Log.Message("[POL] Watching male " + male.LabelShort + " glued to wall at " + inward);
                }
                catch (System.Exception ex)
                {
                    Log.Warning("[POL] BringWatchingMales failed: " + ex.Message);
                }
            }
        }

        private static void TryAddWallSpot(Map map, IntVec3 c, List<IntVec3> list)
        {
            if (c.InBounds(map) && c.Standable(map))
                list.Add(c);
        }

        /// <summary>
        /// Noble A female only, once at event map spawn. Males never move.
        /// </summary>
        private static void ForceTileHop(Pawn pawn)
        {
            if (pawn == null || !pawn.Spawned || pawn.Map == null) return;
            if (pawn.gender != Gender.Female) return;
            if (hoppedThingIds.Contains(pawn.thingIDNumber)) return;
            try
            {
                Map map = pawn.Map;
                IntVec3 origin = pawn.Position;
                pawn.pather?.StopDead();
                IntVec3 dest = IntVec3.Invalid;
                foreach (IntVec3 direction in new[] { IntVec3.North, IntVec3.South, IntVec3.East, IntVec3.West })
                {
                    IntVec3 next = origin + direction;
                    if (next.InBounds(map) && next.Standable(map) && next.GetEdifice(map) == null
                        && next.GetFirstPawn(map) == null)
                    {
                        dest = next;
                        break;
                    }
                }
                if (dest.IsValid)
                    pawn.Position = dest;
                pawn.Notify_Teleported(false, true);
                pawn.pather?.ResetToCurrentPosition();
                hoppedThingIds.Add(pawn.thingIDNumber);
                Log.Message("[POL] NobleA woman one-time hop " + pawn.LabelShort + " " + origin + " -> " + (dest.IsValid ? dest.ToString() : origin.ToString()));
            }
            catch (Exception ex) { Log.Warning("[POL] Pawn tile hop failed: " + ex.Message); }
        }
        private static void ApplyRooted(Pawn pawn, int ticks = 20000)
        {
            if (pawn?.health == null || pawn.Dead) return;
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail("POL_Rooted");
            if (def == null) return;
            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (existing != null)
            {
                HediffComp_Disappears c = existing.TryGetComp<HediffComp_Disappears>();
                if (c != null && c.ticksToDisappear < 2000)
                    c.ticksToDisappear = ticks;
                pawn.pather?.StopDead();
                return;
            }
            Hediff h = HediffMaker.MakeHediff(def, pawn);
            pawn.health.AddHediff(h);
            HediffComp_Disappears comp = h.TryGetComp<HediffComp_Disappears>();
            if (comp != null) comp.ticksToDisappear = ticks;
            pawn.pather?.StopDead();
        }

        private static void ApplyMasturbationAddiction(Pawn pawn) => EnsureMasturbationAddiction(pawn);

        private static void EnsureMasturbationAddiction(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || pawn.Downed || !pawn.Spawned
                || pawn.mindState?.mentalStateHandler == null) return;
            MentalStateDef state = DefDatabase<MentalStateDef>.GetNamedSilentFail("POL_MasturbationAddiction");
            if (state == null)
            {
                Log.Warning("[POL] POL_MasturbationAddiction mental state not found.");
                return;
            }
            if (pawn.InMentalState && pawn.MentalStateDef == state) return;
            pawn.mindState.mentalStateHandler.TryStartMentalState(state, "POL event", forced: true, forceWake: true);
        }
        private static void PrepHornyMale(Pawn pawn, bool applyRandomRape)
        {
            if (pawn?.health == null) return;
            HediffDef hump = DefDatabase<HediffDef>.GetNamedSilentFail("HumpShroomEffect");
            if (hump != null && !pawn.health.hediffSet.HasHediff(hump))
                pawn.health.AddHediff(hump);
            NeedDef sexNeed = DefDatabase<NeedDef>.GetNamedSilentFail("Sex")
                ?? DefDatabase<NeedDef>.GetNamedSilentFail("SexNeed");
            if (sexNeed != null)
            {
                Need n = pawn.needs?.TryGetNeed(sexNeed);
                if (n != null) n.CurLevel = 0.05f;
            }
            if (applyRandomRape)
            {
                MentalStateDef rape = DefDatabase<MentalStateDef>.GetNamedSilentFail("RandomRape");
                if (rape != null && pawn.mindState?.mentalStateHandler != null
                    && !(pawn.InMentalState && pawn.MentalStateDef == rape))
                    pawn.mindState.mentalStateHandler.TryStartMentalState(rape, "POL event", forced: true, forceWake: true);
            }
        }

        private static void ForceMasturbate(Pawn pawn, Pawn faceToward = null)
        {
            if (pawn?.jobs == null || !pawn.Spawned || pawn.Downed || pawn.Dead) return;
            // Already in RJW masturbate sex toil — do not re-order (breaks animation).
            if (pawn.jobs.curDriver != null
                && pawn.jobs.curDriver.GetType().Name.IndexOf("Masturbate", StringComparison.OrdinalIgnoreCase) >= 0)
                return;
            string cur = pawn.CurJobDef?.defName ?? "";
            if (cur == "RJW_Masturbate" || cur == "Masturbate")
                return;

            HediffDef passive = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_PassiveGuest");
            if (passive != null && pawn.health != null && !pawn.health.hediffSet.HasHediff(passive))
                pawn.health.AddHediff(passive);
            NeedDef sexNeed = DefDatabase<NeedDef>.GetNamedSilentFail("Sex")
                ?? DefDatabase<NeedDef>.GetNamedSilentFail("SexNeed");
            if (sexNeed != null)
            {
                Need need = pawn.needs?.TryGetNeed(sexNeed);
                if (need != null) need.CurLevel = 0.01f;
            }
            HediffDef hump = DefDatabase<HediffDef>.GetNamedSilentFail("HumpShroomEffect");
            if (hump != null && pawn.health != null && !pawn.health.hediffSet.HasHediff(hump))
                pawn.health.AddHediff(hump);

            JobDef rjw = DefDatabase<JobDef>.GetNamedSilentFail("RJW_Masturbate")
                ?? DefDatabase<JobDef>.GetNamedSilentFail("Masturbate");
            if (rjw == null)
            {
                Log.Warning("[POL] RJW_Masturbate JobDef missing.");
                return;
            }

            try
            {
                if (pawn.InMentalState) pawn.MentalState.RecoverFromState();
                if (pawn.mindState != null) pawn.mindState.duty = null;
                pawn.pather?.StopDead();

                // RJW JobGiver_Masturbate uses: MakeJob(xxx.Masturbate, null, null, cell)
                // JobDriver_Masturbate reads the fap spot from TargetIndex C (iCell).
                IntVec3 fapCell = pawn.Position;
                Job job = JobMaker.MakeJob(rjw, LocalTargetInfo.Invalid, LocalTargetInfo.Invalid, fapCell);
                job.playerForced = true;
                job.locomotionUrgency = LocomotionUrgency.None;
                job.expiryInterval = 999999;
                job.ignoreForbidden = true;
                if (faceToward != null && faceToward.Spawned)
                    job.targetB = faceToward;

                // InterruptForced so think tree cannot steal it next tick.
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
                Log.Message("[POL] RJW_Masturbate started on " + pawn.LabelShort + " at " + fapCell);
            }
            catch (Exception ex)
            {
                try
                {
                    IntVec3 fapCell = pawn.Position;
                    Job job = JobMaker.MakeJob(rjw, null, null, fapCell);
                    pawn.jobs.StartJob(job, JobCondition.InterruptForced);
                    Log.Message("[POL] RJW_Masturbate fallback start on " + pawn.LabelShort);
                }
                catch (Exception ex2)
                {
                    Log.Warning("[POL] Masturbate failed on " + pawn.LabelShort + ": " + ex.Message + " / " + ex2.Message);
                }
            }
        }





        private static void ForceRapeJob(Pawn actor, List<Pawn> women, bool human)
        {
            if (actor?.jobs == null) return;
            string cur = actor.CurJobDef?.defName ?? "";
            if (cur.IndexOf("Rape", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Breed", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Bestial", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Sex", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Pawn partner = actor.CurJob?.targetA.Pawn;
                if (partner != null && women.Contains(partner))
                    return;
                actor.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
            }

            JobDef jobDef = human
                ? (DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemy")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("RandomRape")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("RapeComfortPawn"))
                : (DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemyByAnimal")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("Bestiality")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("Breed")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemy"));
            if (jobDef == null) return;

            Pawn chosen = null;
            foreach (Pawn v in women.OrderBy(w => w.Position.DistanceToSquared(actor.Position)))
            {
                if (!actor.CanReserve(v, 6, 0, null, false)) continue;
                chosen = v;
                break;
            }
            if (chosen == null) return;
            try
            {
                actor.jobs.StartJob(JobMaker.MakeJob(jobDef, chosen), JobCondition.InterruptForced);
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] Rape job failed: " + ex.Message);
            }
        }

        private static void RemoveSubmitting(Pawn pawn)
        {
            if (pawn?.health == null) return;
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail("Hediff_Submitting");
            if (def == null) return;
            Hediff h = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (h != null) pawn.health.RemoveHediff(h);
        }

        private static bool IsOnSexJob(Pawn pawn)
        {
            string cur = pawn?.CurJobDef?.defName ?? "";
            if (pawn?.jobs?.curDriver != null
                && pawn.jobs.curDriver.GetType().Name.IndexOf("Masturbate", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return cur == "RJW_Masturbate" || cur == "Masturbate"
                || cur.IndexOf("Rape", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Masturbat", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Sex", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Breed", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Bestial", StringComparison.OrdinalIgnoreCase) >= 0
                || cur.IndexOf("Lovin", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsAliveFemale(Pawn p) =>
            p != null && !p.Dead && p.gender == Gender.Female;

        private static bool IsAliveHumanMale(Pawn p) =>
            p != null && !p.Dead && p.gender == Gender.Male && p.RaceProps != null && p.RaceProps.Humanlike;

        private static void EnsureCumOnMethod()
        {
            if (_cumOnResolved) return;
            _cumOnResolved = true;
            try
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = null;
                    try { t = asm.GetType("rjw.SemenHelper"); } catch { /* ignore */ }
                    if (t == null) continue;
                    _cumOnMethod = t.GetMethod("cumOn", BindingFlags.Public | BindingFlags.Static);
                    if (_cumOnMethod != null) break;
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] Resolve SemenHelper.cumOn failed: " + ex.Message);
            }
        }

        private static void TryCumOn(Pawn receiver, BodyPartRecord part, float amount, int semenType)
        {
            if (_cumOnMethod == null || receiver == null || part == null) return;
            try
            {
                // cumOn(Pawn receiver, BodyPartRecord bodyPart, float amount = 0.2f, Pawn giver = null, int semenType = 0)
                _cumOnMethod.Invoke(null, new object[] { receiver, part, amount, null, semenType });
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] cumOn failed: " + ex.Message);
            }
        }
    }
}
