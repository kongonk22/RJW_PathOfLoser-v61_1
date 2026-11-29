using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    public class IncidentWorker_POLCaravanHumanDemand : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            return parms.target is Caravan caravan
                && POLCaravanEvents.EligibleWomen(caravan).Count > 0;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (!(parms.target is Caravan caravan)) return false;
            return POLCaravanEvents.TryStartDemand(caravan, animalVariant: false);
        }
    }

    public class IncidentWorker_POLCaravanAnimalDemand : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (AnomalyRescueEventsMod.SettingsData != null
                && !AnomalyRescueEventsMod.SettingsData.enableSpecialTasteEvents)
                return false;
            return parms.target is Caravan caravan
                && POLCaravanEvents.EligibleWomen(caravan).Count > 0;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (AnomalyRescueEventsMod.SettingsData != null
                && !AnomalyRescueEventsMod.SettingsData.enableSpecialTasteEvents)
                return false;
            if (!(parms.target is Caravan caravan)) return false;
            return POLCaravanEvents.TryStartDemand(caravan, animalVariant: true);
        }
    }

    internal static class POLCaravanEvents
    {
        private const int EventHours = 3;
        private const int MapSize = 25;
        private static readonly string[] AnimalKindNames =
        {
            "Squirrel", "Hare", "Wolf", "Bear", "Horse", "Donkey", "WildBoar"
        };

        public static List<Pawn> EligibleWomen(Caravan caravan)
        {
            if (caravan == null) return new List<Pawn>();
            return caravan.PawnsListForReading
                .Where(p => p != null && !p.Dead && p.gender == Gender.Female
                    && p.ageTracker != null && p.ageTracker.AgeBiologicalYearsFloat >= 13f
                    && (p.IsColonist || p.Faction == Faction.OfPlayer))
                .ToList();
        }

        public static bool TryStartDemand(Caravan caravan, bool animalVariant)
        {
            List<Pawn> women = EligibleWomen(caravan);
            if (women.Count == 0)
            {
                Messages.Message("상단에 보낼 수 있는 13세 이상 여성이 없습니다.", MessageTypeDefOf.RejectInput, false);
                return false;
            }

            string body = animalVariant
                ? "여행 중 일반적인 동물들과는 거리가 있어보이는 동물들이 나타났습니다.\n\n입가에 침을 질질 흘리는거보니 뭔가에 홀린듯해보이는데 어떻게 할까요?"
                : "여행 중 일반적인 강도들과는 달라보이는 강도들이 나타났습니다.\n\n\"다른 것은 다 필요없고 여자 몸만 넘겨. 그것만 즐기고 그냥 보내줄테니까.\"\n\n어떻게 할까요?";

            DiaNode root = new DiaNode(body);

            DiaOption send = new DiaOption(animalVariant ? "동물들을 진정시키러 여성만 보낸다" : "여성만 보낸다");
            send.action = delegate
            {
                if (!BeginEventMap(caravan, animalVariant))
                    Messages.Message("이벤트 맵을 만들지 못했습니다.", MessageTypeDefOf.RejectInput, false);
            };
            send.resolveTree = true;
            root.options.Add(send);

            if (animalVariant)
            {
                DiaOption leave = new DiaOption("피해간다");
                leave.resolveTree = true;
                root.options.Add(leave);
            }
            else
            {
                DiaOption fight = new DiaOption("거절한다");
                fight.action = delegate { StartStandardCaravanAmbush(caravan); };
                fight.resolveTree = true;
                root.options.Add(fight);
            }

            Find.WindowStack.Add(new Dialog_NodeTree(root, true, false,
                animalVariant ? "홀린 짐승들" : "수상한 강도들"));
            return true;
        }

        private static void StartStandardCaravanAmbush(Caravan caravan)
        {
            try
            {
                // Fall back to a hostile humanlike raid-style ambush on the caravan.
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, caravan);
                parms.points = Math.Max(parms.points, 300f);
                parms.faction = Find.FactionManager.AllFactionsListForReading
                    .Where(f => f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                    .RandomElementWithFallback();
                if (parms.faction == null)
                {
                    Messages.Message("거절했지만 싸울 적대 팩션을 찾지 못했습니다.", MessageTypeDefOf.NeutralEvent, false);
                    return;
                }
                IncidentDef ambush = DefDatabase<IncidentDef>.GetNamedSilentFail("Ambush")
                    ?? DefDatabase<IncidentDef>.GetNamedSilentFail("RaidEnemy");
                if (ambush?.Worker == null || !ambush.Worker.TryExecute(parms))
                    Messages.Message("거절했습니다. 전투가 시작될 수 있습니다.", MessageTypeDefOf.ThreatBig, false);
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] Caravan fight fallback failed: " + ex.Message);
                Messages.Message("거절했습니다.", MessageTypeDefOf.ThreatBig, false);
            }
        }

        private static bool BeginEventMap(Caravan caravan, bool animalVariant)
        {
            if (caravan == null || caravan.Destroyed) return false;
            List<Pawn> allMembers = caravan.PawnsListForReading.Where(p => p != null && !p.Dead).ToList();
            List<Pawn> women = EligibleWomen(caravan);
            if (women.Count == 0 || allMembers.Count == 0) return false;

            int tile = caravan.Tile;

            // Pocket map parent on the caravan tile (GetOrGenerateMap needs a MapParent / def — do not pass null).
            Map map;
            PocketMapParent parent;
            try
            {
                parent = (PocketMapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.PocketMap);
                parent.Tile = tile;
                MapGeneratorDef generator = DefDatabase<MapGeneratorDef>.GetNamedSilentFail("ARE_EventLabyrinth")
                    ?? DefDatabase<MapGeneratorDef>.GetNamedSilentFail("Labyrinth")
                    ?? MapGeneratorDefOf.Base_Player;
                parent.mapGenerator = generator;
                map = MapGenerator.GenerateMap(new IntVec3(MapSize, 1, MapSize), parent, generator, null, null, isPocketMap: true);
                Find.World.pocketMaps.Add(parent);
            }
            catch (Exception ex)
            {
                Log.Error("[POL] Caravan pocket map generation failed: " + ex);
                return false;
            }
            if (map == null) return false;

            // Detach every member from the caravan and spawn onto the event map.
            // (Empty caravan is destroyed automatically.)
            List<Pawn> spawnedMembers = new List<Pawn>();
            foreach (Pawn pawn in allMembers.ToList())
            {
                try
                {
                    if (caravan != null && !caravan.Destroyed && caravan.ContainsPawn(pawn))
                        caravan.RemovePawn(pawn);
                    if (pawn.Spawned) pawn.DeSpawn();
                    IntVec3 spawnCell = CellFinder.RandomEdgeCell(map);
                    IntVec3 near = CellFinder.RandomSpawnCellForPawnNear(spawnCell, map, 2);
                    if (!near.IsValid) near = map.Center;
                    GenSpawn.Spawn(pawn, near, map);
                    spawnedMembers.Add(pawn);
                }
                catch (Exception ex)
                {
                    Log.Warning("[POL] Failed to move caravan pawn " + pawn?.LabelShort + ": " + ex.Message);
                }
            }

            foreach (IntVec3 cell in map.AllCells)
                if (map.roofGrid.Roofed(cell)) map.roofGrid.SetRoof(cell, null);

            if (animalVariant)
                ScatterHumpShrooms(map);

            IntVec3 center = map.Center;
            List<Pawn> frozen = new List<Pawn>();
            List<Pawn> victims = new List<Pawn>();

            foreach (Pawn pawn in spawnedMembers.Where(p => p != null && p.Spawned && p.Map == map).ToList())
            {
                bool isWomanVictim = women.Contains(pawn);
                if (isWomanVictim)
                {
                    IntVec3 cell = CellFinder.RandomSpawnCellForPawnNear(center, map, 3);
                    if (cell.IsValid)
                    {
                        pawn.Position = cell;
                        pawn.pather?.StopDead();
                    }
                    victims.Add(pawn);
                    ApplySubmitting(pawn, EventHours * 2500);
                }
                else
                {
                    IntVec3 edge = CellFinder.RandomEdgeCell(map);
                    IntVec3 near = CellFinder.RandomSpawnCellForPawnNear(edge, map, 2);
                    if (near.IsValid)
                    {
                        pawn.Position = near;
                        pawn.pather?.StopDead();
                    }
                    if (pawn.jobs != null)
                        pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false);

                    // Human demand: ally males get masturbation addiction (not downed/frozen).
                    // Animal demand: still freeze males/animals so they cannot interfere.
                    // Ally humanlike males (Hdemand and Ademand): masturbation addiction + rooted, not downed.
                    if (pawn.RaceProps != null && pawn.RaceProps.Humanlike && pawn.gender == Gender.Male)
                    {
                        POLEventSexBehavior.ApplyRootedPublic(pawn, EventHours * 2500);
                        POLEventSexBehavior.ApplyMasturbationAddictionPublic(pawn);
                        frozen.Add(pawn);
                    }
                    else
                    {
                        // Animals / non-males still freeze so they cannot interfere.
                        ApplyFrozen(pawn, EventHours * 2500);
                        frozen.Add(pawn);
                    }
                }
            }

            List<Pawn> hostiles = animalVariant
                ? SpawnAnimalPack(map, Math.Max(1, victims.Count))
                : SpawnBandits(map, Math.Max(1, victims.Count));

            if (!animalVariant)
            {
                foreach (Pawn bandit in hostiles)
                    ApplyBanditRapeEffects(bandit);
            }

            var record = new AREEventRecord
            {
                kind = animalVariant ? AREEventKind.CaravanAnimalDemand : AREEventKind.CaravanHumanDemand,
                originMap = map,
                eventMap = map,
                pocketParent = parent,
                endTick = Find.TickManager.TicksGame + EventHours * 2500,
                effectEndTick = Find.TickManager.TicksGame + EventHours * 2500,
                participants = victims,
                eventPawns = hostiles, // hostiles only — never put frozen allies here (avoids RandomRape on them)
                guestFaction = hostiles.FirstOrDefault()?.Faction
            };

            Find.World.GetComponent<WorldComponent_AREEventController>()?.RegisterCaravanEvent(record);
            Current.Game.CurrentMap = map;
            Find.Selector.ClearSelection();

            Log.Message("[POL] Caravan " + (animalVariant ? "animal" : "human") + " demand map started; women="
                + victims.Count + " hostiles=" + hostiles.Count + " frozen=" + frozen.Count + " tile=" + tile);
            if (animalVariant)
                Messages.Message("이런, 변종 버섯에 의해서 매료된 동물들이었습니다! 남성들은 자위 중독에 빠지고 여성들은 변종 버섯의 향에 매료되어 엎어졌습니다.", MessageTypeDefOf.ThreatSmall);
            else
                Messages.Message("굴종의 시간입니다... 남성들은 자위 중독에 빠졌고 여성들에겐 끔찍한 시간이겠군요.", MessageTypeDefOf.ThreatSmall);
            return true;
        }

        public static void EndCaravanEvent(AREEventRecord record)
        {
            if (record == null) return;
            Map map = record.eventMap ?? record.originMap;
            if (map == null || map.Disposed)
            {
                Log.Warning("[POL] Caravan event end: map missing.");
                return;
            }

            int tile = map.Tile;

            // Player-side pawns on the event map (colonists + player animals).
            List<Pawn> toCaravan = map.mapPawns.AllPawnsSpawned
                .Where(p => p != null && !p.Dead
                    && (p.Faction == Faction.OfPlayer || p.IsColonist
                        || (p.RaceProps != null && p.RaceProps.Animal && p.Faction == Faction.OfPlayer)))
                .ToList();

            foreach (Pawn p in record.participants)
            {
                if (p == null || p.Dead) continue;
                if (!toCaravan.Contains(p) && (p.Faction == Faction.OfPlayer || p.IsColonist))
                    toCaravan.Add(p);
            }

            HediffDef frozenDef = DefDatabase<HediffDef>.GetNamedSilentFail("POL_CaravanFrozen");
            HediffDef rootedDef = DefDatabase<HediffDef>.GetNamedSilentFail("POL_Rooted");
            foreach (Pawn p in toCaravan.ToList())
            {
                if (p.health != null)
                {
                    if (frozenDef != null)
                    {
                        Hediff h = p.health.hediffSet.GetFirstHediffOfDef(frozenDef);
                        if (h != null) p.health.RemoveHediff(h);
                    }
                    if (rootedDef != null)
                    {
                        Hediff h = p.health.hediffSet.GetFirstHediffOfDef(rootedDef);
                        if (h != null) p.health.RemoveHediff(h);
                    }
                }
                if (p.InMentalState)
                    p.MentalState.RecoverFromState();
            }

            // Cum overlay on caravan event women (normal CUM for both H/A demand).
            POLEventSexBehavior.ApplyReturnCum(
                record.participants.Where(p => p != null && !p.Dead && p.gender == Gender.Female),
                insectSpunk: false);

            // Remove hostiles.
            foreach (Pawn hostile in record.eventPawns.Where(p => p != null && !p.Dead).ToList())
            {
                if (hostile.Faction == Faction.OfPlayer || hostile.IsColonist) continue;
                try
                {
                    if (hostile.Spawned) hostile.Destroy(DestroyMode.Vanish);
                    else if (!hostile.Destroyed) hostile.Destroy(DestroyMode.Vanish);
                }
                catch { /* ignore */ }
            }

            // Despawn survivors so they can form a caravan.
            foreach (Pawn p in toCaravan.ToList())
            {
                try
                {
                    if (p.Spawned) p.DeSpawn(DestroyMode.Vanish);
                }
                catch (Exception ex)
                {
                    Log.Warning("[POL] Despawn for caravan reform failed: " + p.LabelShort + " " + ex.Message);
                }
            }

            Caravan reformed = null;
            try
            {
                if (toCaravan.Count > 0)
                {
                    reformed = CaravanMaker.MakeCaravan(toCaravan, Faction.OfPlayer, tile, true);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[POL] MakeCaravan failed: " + ex);
                try
                {
                    reformed = CaravanExitMapUtility.ExitMapAndCreateCaravan(
                        toCaravan, Faction.OfPlayer, tile, tile, tile, sendMessage: false);
                }
                catch (Exception ex2)
                {
                    Log.Error("[POL] ExitMapAndCreateCaravan also failed: " + ex2);
                }
            }

            // Destroy empty / duplicate caravans on this tile (the "0 pawn dummy" problem).
            try
            {
                foreach (Caravan c in Find.WorldObjects.Caravans.ToList())
                {
                    if (c == null || c.Destroyed) continue;
                    if (c.Tile != tile) continue;
                    if (reformed != null && c == reformed) continue;
                    if (c.PawnsListForReading == null || c.PawnsListForReading.Count == 0)
                    {
                        c.Destroy();
                        Log.Message("[POL] Removed empty caravan on tile " + tile);
                    }
                    else if (reformed != null && c != reformed && c.Faction == Faction.OfPlayer)
                    {
                        // Merge remaining player caravans on same tile into reformed.
                        foreach (Pawn p in c.PawnsListForReading.ToList())
                        {
                            c.RemovePawn(p);
                            if (!reformed.ContainsPawn(p))
                                reformed.AddPawn(p, true);
                        }
                        if (c.PawnsListForReading.Count == 0)
                            c.Destroy();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] Caravan merge cleanup: " + ex.Message);
            }

            try
            {
                if (Current.Game.CurrentMap == map)
                {
                    Map fallback = Find.Maps.FirstOrDefault(m => m != map && m.IsPlayerHome)
                        ?? Find.Maps.FirstOrDefault(m => m != map);
                    if (fallback != null) Current.Game.CurrentMap = fallback;
                }
                PocketMapParent pocket = record.pocketParent ?? map.Parent as PocketMapParent;
                if (!map.Disposed)
                    Current.Game.DeinitAndRemoveMap(map, notifyPlayer: false);
                if (pocket != null)
                    Find.World.pocketMaps.Remove(pocket);
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] Caravan map cleanup: " + ex.Message);
            }

            if (record.kind == AREEventKind.CaravanAnimalDemand)
                Messages.Message("아무일도 없었다는듯이 돌아왔습니다. 끔찍한 경험이었군요.", MessageTypeDefOf.NeutralEvent, false);
            else
                Messages.Message("모든것은 제자리로 돌아왔습니다. 다만 정착민들에 마음속에 남은 상흔만 빼고요", MessageTypeDefOf.NeutralEvent, false);
            Log.Message("[POL] Caravan demand ended; single caravan pawns=" + (reformed?.PawnsListForReading.Count ?? 0));
        }

        /// <summary>
        /// Force hostiles to rape only ally women (participants). Never touch frozen males/animals.
        /// </summary>
        public static void MaintainCaravanHostiles(AREEventRecord record)
        {
            if (record?.eventPawns == null || record.participants == null) return;
            List<Pawn> victims = record.participants
                .Where(p => p != null && !p.Dead && p.Spawned && p.gender == Gender.Female)
                .ToList();
            if (victims.Count == 0) return;

            bool animals = record.kind == AREEventKind.CaravanAnimalDemand;
            JobDef jobDef = animals
                ? (DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemyByAnimal")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("Bestiality")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("Breed")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemy"))
                : (DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemy")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("RandomRape")
                    ?? DefDatabase<JobDef>.GetNamedSilentFail("RapeComfortPawn"));
            if (jobDef == null) return;

            const int maxPerVictim = 6;
            foreach (Pawn hostile in record.eventPawns)
            {
                if (hostile == null || hostile.Dead || !hostile.Spawned || hostile.Downed || hostile.jobs == null)
                    continue;
                // Skip any accidental ally in the list.
                if (hostile.Faction == Faction.OfPlayer || hostile.IsColonist) continue;

                string cur = hostile.CurJobDef?.defName ?? "";
                bool onSex = cur.IndexOf("Rape", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Breed", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Bestial", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Mate", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Sex", System.StringComparison.OrdinalIgnoreCase) >= 0;

                if (onSex)
                {
                    Pawn partner = hostile.CurJob?.targetA.Pawn;
                    if (partner != null && victims.Contains(partner))
                        continue; // already on a female victim
                    // Wrong target (male ally / animal) — cancel.
                    hostile.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
                }

                Pawn chosen = null;
                foreach (Pawn v in victims.OrderBy(v => v.Position.DistanceToSquared(hostile.Position)))
                {
                    if (!hostile.CanReserve(v, maxPerVictim, 0, null, false)) continue;
                    chosen = v;
                    break;
                }
                if (chosen == null) continue;

                try
                {
                    Job job = JobMaker.MakeJob(jobDef, chosen);
                    hostile.jobs.StartJob(job, JobCondition.InterruptForced);
                }
                catch (Exception ex)
                {
                    Log.Warning("[POL] Caravan hostile job failed: " + ex.Message);
                }
            }
        }

        private static void ApplyFrozen(Pawn pawn, int ticks)
        {
            if (pawn?.health == null) return;
            // Downed/near-immobile pawns must not keep a mental state (vanilla spam error).
            if (pawn.InMentalState)
                pawn.MentalState.RecoverFromState();
            if (pawn.jobs != null)
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false);

            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail("POL_CaravanFrozen");
            if (def == null) return;
            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (existing != null) pawn.health.RemoveHediff(existing);
            Hediff h = HediffMaker.MakeHediff(def, pawn);
            pawn.health.AddHediff(h);
            HediffComp_Disappears comp = h.TryGetComp<HediffComp_Disappears>();
            if (comp != null) comp.ticksToDisappear = ticks;
        }

        private static void ApplySubmitting(Pawn pawn, int ticks)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail("Hediff_Submitting");
            if (def == null || pawn?.health == null) return;
            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (existing != null) pawn.health.RemoveHediff(existing);
            Hediff h = HediffMaker.MakeHediff(def, pawn);
            pawn.health.AddHediff(h);
            HediffComp_Disappears comp = h.TryGetComp<HediffComp_Disappears>();
            if (comp != null) comp.ticksToDisappear = ticks;
        }

        private static void ApplyBanditRapeEffects(Pawn pawn)
        {
            if (pawn == null) return;
            HediffDef hump = DefDatabase<HediffDef>.GetNamedSilentFail("HumpShroomEffect");
            if (hump != null && !pawn.health.hediffSet.HasHediff(hump))
                pawn.health.AddHediff(hump);
            MentalStateDef rape = DefDatabase<MentalStateDef>.GetNamedSilentFail("RandomRape");
            if (rape != null && pawn.mindState?.mentalStateHandler != null)
                pawn.mindState.mentalStateHandler.TryStartMentalState(rape, "POL caravan demand", forced: true, forceWake: true);
        }

        private static List<Pawn> SpawnBandits(Map map, int womanCount)
        {
            var list = new List<Pawn>();
            int count = Math.Max(2, womanCount * 2);
            Faction faction = Find.FactionManager.AllFactionsListForReading
                .Where(f => f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                .RandomElementWithFallback()
                ?? Faction.OfAncients;

            ThingDef knife = DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_Knife");
            ThingDef mask = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_WarMask")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Bandana")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Tuque");

            for (int i = 0; i < count; i++)
            {
                PawnKindDef kind = faction?.RandomPawnKind()
                    ?? PawnKindDefOf.Drifter
                    ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Drifter");
                if (kind == null) continue;
                Pawn bandit = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    kind, faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                    fixedBiologicalAge: 25f, fixedGender: Gender.Male, forceNoGear: true));
                if (bandit == null) continue;

                // Strip anything generator still attached, then mask + dagger only.
                try
                {
                    if (bandit.apparel != null)
                    {
                        foreach (Apparel a in bandit.apparel.WornApparel.ToList())
                            bandit.apparel.Remove(a);
                    }
                    if (bandit.equipment != null)
                        bandit.equipment.DestroyAllEquipment();
                    if (mask != null)
                    {
                        ThingDef maskStuff = GenStuff.DefaultStuffFor(mask);
                        Apparel apparel = (Apparel)(mask.MadeFromStuff
                            ? ThingMaker.MakeThing(mask, maskStuff)
                            : ThingMaker.MakeThing(mask));
                        if (bandit.apparel != null && bandit.apparel.CanWearWithoutDroppingAnything(mask))
                            bandit.apparel.Wear(apparel, true);
                    }
                    if (knife != null && bandit.equipment != null)
                    {
                        ThingDef knifeStuff = GenStuff.DefaultStuffFor(knife);
                        ThingWithComps weapon = (ThingWithComps)(knife.MadeFromStuff
                            ? ThingMaker.MakeThing(knife, knifeStuff)
                            : ThingMaker.MakeThing(knife));
                        bandit.equipment.AddEquipment(weapon);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("[POL] Bandit gear setup: " + ex.Message);
                }

                IntVec3 cell = CellFinder.RandomSpawnCellForPawnNear(map.Center, map, 6);
                if (!cell.IsValid) cell = CellFinder.RandomEdgeCell(map);
                GenSpawn.Spawn(bandit, cell, map);
                list.Add(bandit);
            }
            return list;
        }

        private static List<Pawn> SpawnAnimalPack(Map map, int womanCount)
        {
            var list = new List<Pawn>();
            string chosenName = AnimalKindNames.RandomElement();
            // Resolve kind with fallbacks (Hare vs Rabbit, WildBoar variants).
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(chosenName)
                ?? DefDatabase<PawnKindDef>.GetNamedSilentFail(chosenName == "Hare" ? "Rabbit" : chosenName)
                ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Squirrel");
            if (kind == null)
            {
                Log.Warning("[POL] No animal kind for caravan animal demand.");
                return list;
            }

            int count = Math.Max(2, womanCount * 2);
            Faction wild = Faction.OfInsects == null ? null : null; // animals usually null faction
            for (int i = 0; i < count; i++)
            {
                Pawn animal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    kind, null, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
                if (animal == null) continue;
                // No Manhunter — MaintainCaravanHostiles assigns rape/breed jobs only onto female colonists.

                IntVec3 cell = CellFinder.RandomSpawnCellForPawnNear(map.Center, map, 6);
                if (!cell.IsValid) cell = CellFinder.RandomEdgeCell(map);
                GenSpawn.Spawn(animal, cell, map);
                list.Add(animal);
            }
            Log.Message("[POL] Animal pack kind=" + kind.defName + " count=" + list.Count);
            return list;
        }

        private static void ScatterHumpShrooms(Map map)
        {
            ThingDef plant = DefDatabase<ThingDef>.GetNamedSilentFail("PlantHumpShroom");
            if (plant == null)
            {
                Log.Warning("[POL] PlantHumpShroom not found; skip decoration.");
                return;
            }
            int count = Rand.RangeInclusive(4, 8);
            for (int i = 0; i < count; i++)
            {
                IntVec3 cell = CellFinder.RandomCell(map);
                if (!cell.Standable(map) || cell.GetFirstThing(map, plant) != null) continue;
                try
                {
                    Plant p = (Plant)GenSpawn.Spawn(plant, cell, map);
                    if (p != null) p.Growth = Rand.Range(0.4f, 1f);
                }
                catch { /* plant may refuse biome */ }
            }
        }
    }
}
