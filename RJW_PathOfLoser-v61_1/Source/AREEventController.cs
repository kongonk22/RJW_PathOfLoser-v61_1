using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using UnityEngine;

namespace AnomalyRescueEvents
{
    public sealed class AnomalyRescueEventsMod : Mod
    {
        public static POLModSettings SettingsData;

        public AnomalyRescueEventsMod(ModContentPack content) : base(content)
        {
            SettingsData = GetSettings<POLModSettings>();
            Log.Message("[POL] Loaded build v61 (kidnap chase human women only, persistent).");
            new Harmony("rjw.pathoflooser").PatchAll();
        }

        public override string SettingsCategory() => "RJW_Path of Loser";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);
            listing.CheckboxLabeled("특이 취향 이벤트 활성화", ref SettingsData.enableSpecialTasteEvents,
                "끄면 POL_NurseryFlyLure, POL_InsectIncursion, POL_BInvitationSuspiciousNoble가 생성되지 않습니다.");
            listing.End();
        }
    }

    public sealed class POLModSettings : ModSettings
    {
        public bool enableSpecialTasteEvents = true;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref enableSpecialTasteEvents, "enableSpecialTasteEvents", true);
        }
    }

    // Vanilla's loudspeaker connection overlay scans beyond the speaker and indexes the map
    // grid without a bounds check. Noble rooms are intentionally built on 13x13 maps.
    [HarmonyPatch(typeof(CompLoudspeaker), "PostDrawExtraSelectionOverlays")]
    internal static class Patch_POLSmallMapLoudspeakerOverlay
    {
        private static bool Prefix(CompLoudspeaker __instance)
        {
            Map map = __instance?.parent?.Map;
            return map == null || map.Size.x > 13 || map.Size.z > 13;
        }
    }

    // A return shuttle can leave destroyed Shuttle Things in the transient ActiveDropPod
    // container. Vanilla PodOpen then tries to spawn them and can destroy the same pod twice.
    [HarmonyPatch(typeof(ActiveTransporter), "PodOpen")]
    internal static class Patch_POLRemoveDestroyedPodContents
    {
        private static bool Prefix(ActiveTransporter __instance)
        {
            ActiveTransporterInfo info = AccessTools.Field(typeof(ActiveTransporter), "contents")?.GetValue(__instance) as ActiveTransporterInfo;
            ThingOwner container = info?.innerContainer;
            if (container == null) return true;

            // TransportShip arrival wraps the Shuttle itself in the temporary pod contents.
            // The ship manager destroys that shell as it lands; letting PodOpen place the stale
            // reference produces the four-error cascade reported by the player.
            List<Thing> shuttleShells = container.Where(t => t?.def?.defName == "Shuttle").ToList();
            foreach (Thing shuttle in shuttleShells) container.Remove(shuttle);
            if (shuttleShells.Count > 0)
                Log.Warning("[POL] Removed " + shuttleShells.Count + " shuttle shell(s) from temporary pod contents before opening.");

            List<Thing> destroyed = container.Where(t => t == null || t.Destroyed).ToList();
            if (destroyed.Count == 0) return true;

            foreach (Thing thing in destroyed)
                if (thing != null) container.Remove(thing);

            Log.Warning("[POL] Removed " + destroyed.Count + " destroyed item(s) from an arriving transport pod before opening.");
            if (container.Count > 0) return true;

            if (!__instance.Destroyed) __instance.Destroy(DestroyMode.Vanish);
            return false;
        }
    }

    internal static class POLSettingsUtility
    {
        private static readonly HashSet<string> disabledWithSpecialEventsOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "POL_NurseryFlyLure", "POL_NurseryFly", "POL_Nuseryfly",
            "POL_InsectIncursion", "POL_BInvitationSuspiciousNoble",
            "POL_caravanAdemand"
        };

        public static bool IsDisabled(string defName) => AnomalyRescueEventsMod.SettingsData != null
            && !AnomalyRescueEventsMod.SettingsData.enableSpecialTasteEvents
            && disabledWithSpecialEventsOff.Contains(defName ?? string.Empty);
    }

    public enum AREEventKind
    {
        TributeParley,
        HumanoidAbduction,
        InsectAbduction,
        NurseryFlyAbduction,
        UnwelcomeGuests,
        GuestHeavyBottom,
        SuspiciousNobleA,
        SuspiciousNobleB,
        CaravanHumanDemand,
        CaravanAnimalDemand
    }

    public sealed class AREEventRecord : IExposable
    {
        public AREEventKind kind;
        public Map originMap;
        public Map eventMap;
        public PocketMapParent pocketParent;
        public int endTick;
        public int nobleSkipTick = -1;
        public bool nobleSkipDone;
        public List<Pawn> participants = new List<Pawn>();
        public List<Pawn> eventPawns = new List<Pawn>();
        public bool guestDeathTriggeredRaid;
        public Faction guestFaction;
        public int captureGroupId;
        // Tick at which the RJW state/hediff applied to hostile event pawns stops being maintained (0 = none).
        public int effectEndTick;
        public string rewardKind;
        public int sourceQuestId = -1;
        public IntVec3 returnCell = IntVec3.Invalid;

        public void ExposeData()
        {
            Scribe_Values.Look(ref kind, "kind");
            Scribe_References.Look(ref originMap, "originMap");
            Scribe_References.Look(ref eventMap, "eventMap");
            Scribe_References.Look(ref pocketParent, "pocketParent");
            Scribe_Values.Look(ref endTick, "endTick");
            Scribe_Values.Look(ref nobleSkipTick, "nobleSkipTick", -1);
            Scribe_Values.Look(ref nobleSkipDone, "nobleSkipDone");
            Scribe_Collections.Look(ref participants, "participants", LookMode.Reference);
            Scribe_Collections.Look(ref eventPawns, "eventPawns", LookMode.Reference);
            Scribe_Values.Look(ref guestDeathTriggeredRaid, "guestDeathTriggeredRaid");
            Scribe_References.Look(ref guestFaction, "guestFaction");
            Scribe_Values.Look(ref effectEndTick, "effectEndTick");
            Scribe_Values.Look(ref captureGroupId, "captureGroupId");
            Scribe_Values.Look(ref rewardKind, "rewardKind");
            Scribe_Values.Look(ref sourceQuestId, "sourceQuestId", -1);
            Scribe_Values.Look(ref returnCell, "returnCell", IntVec3.Invalid);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                participants ??= new List<Pawn>();
                eventPawns ??= new List<Pawn>();
            }
        }
    }

    // Retained for old saves: existing C tunnels are removed at their saved expiry, but none are created now.
    public sealed class AREHoleRecord : IExposable
    {
        public Thing hole;
        public Map map;
        public IntVec3 cell;
        public int endTick;
        public void ExposeData()
        {
            Scribe_References.Look(ref hole, "hole");
            Scribe_References.Look(ref map, "map");
            Scribe_Values.Look(ref cell, "cell");
            Scribe_Values.Look(ref endTick, "endTick");
        }
    }

    public sealed class WorldComponent_AREEventController : WorldComponent
    {
        private List<AREEventRecord> activeEvents = new List<AREEventRecord>();
        private List<AREHoleRecord> openHoles = new List<AREHoleRecord>();
        private Dictionary<int, int> captureGroupByPawn = new Dictionary<int, int>();
        // kidnapper thingID -> assigned colony woman thingID (persistent chase)
        private Dictionary<int, int> captureTargetByPawn = new Dictionary<int, int>();
        private int nextCaptureGroupId = 1;

        public WorldComponent_AREEventController(World world) : base(world) { }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref activeEvents, "ARE_activeEvents", LookMode.Deep);
            Scribe_Collections.Look(ref openHoles, "ARE_openHoles", LookMode.Deep);
            Scribe_Collections.Look(ref captureGroupByPawn, "ARE_captureGroupByPawn", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref captureTargetByPawn, "ARE_captureTargetByPawn", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref nextCaptureGroupId, "ARE_nextCaptureGroupId", 1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                activeEvents ??= new List<AREEventRecord>();
                openHoles ??= new List<AREHoleRecord>();
                captureGroupByPawn ??= new Dictionary<int, int>();
                captureTargetByPawn ??= new Dictionary<int, int>();
                if (nextCaptureGroupId < 1) nextCaptureGroupId = 1;
            }
        }

        public int CreateCaptureGroupId() => nextCaptureGroupId++;

        public void RegisterCaptureGroup(Pawn captor, int groupId)
        {
            if (captor != null && groupId > 0) captureGroupByPawn[captor.thingIDNumber] = groupId;
        }

        public void RegisterCaptureTarget(Pawn captor, Pawn target)
        {
            if (captor == null) return;
            if (target == null || target.Dead)
            {
                captureTargetByPawn.Remove(captor.thingIDNumber);
                return;
            }
            captureTargetByPawn[captor.thingIDNumber] = target.thingIDNumber;
        }

        public Pawn GetCaptureTarget(Pawn captor)
        {
            if (captor == null || captureTargetByPawn == null) return null;
            if (!captureTargetByPawn.TryGetValue(captor.thingIDNumber, out int tid)) return null;
            return FindPawnById(tid, captor.Map);
        }

        private static Pawn FindPawnById(int thingId, Map preferredMap = null)
        {
            if (preferredMap != null)
            {
                foreach (Pawn p in preferredMap.mapPawns.AllPawnsSpawned)
                    if (p.thingIDNumber == thingId) return p;
            }
            if (Find.Maps == null) return null;
            foreach (Map map in Find.Maps)
            {
                if (map == preferredMap) continue;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                    if (p.thingIDNumber == thingId) return p;
            }
            return null;
        }

        public int GetCaptureGroupId(Pawn captor) => captor != null
            && captureGroupByPawn.TryGetValue(captor.thingIDNumber, out int groupId) ? groupId : 0;

        public void ClearCaptureGroup(Pawn captor)
        {
            if (captor == null) return;
            captureGroupByPawn.Remove(captor.thingIDNumber);
            captureTargetByPawn?.Remove(captor.thingIDNumber);
        }
        private void MaintainKidnapPursuits()
        {
            if (captureGroupByPawn == null || captureGroupByPawn.Count == 0) return;
            foreach (int captorId in captureGroupByPawn.Keys.ToList())
            {
                Pawn captor = FindPawnById(captorId);
                if (captor == null || captor.Dead)
                {
                    captureGroupByPawn.Remove(captorId);
                    captureTargetByPawn?.Remove(captorId);
                    continue;
                }
                if (!captor.Spawned || captor.Map == null || captor.jobs == null) continue;

                // A live capture job must be allowed to finish its haul/exit sequence.
                // The target becomes despawned while carried, so validating/reassigning it
                // here would interrupt the job and restart sedation on another pawn.
                if (captor.CurJobDef?.defName == "ARE_CapturePawn")
                    continue;

                Pawn target = GetCaptureTarget(captor);
                bool validTarget = target != null && !target.Dead && target.Spawned && target.Map == captor.Map
                    && target.gender == Gender.Female && target.RaceProps?.Humanlike == true
                    && (target.Faction == Faction.OfPlayer || target.IsColonist) && AREPawnUtility.IsAdult(target);
                if (!validTarget)
                {
                    target = AREPawnUtility.EligibleAdultWomen(captor.Map)
                        .Where(p => p != null && p != captor)
                        .OrderBy(p => p.Position.DistanceToSquared(captor.Position))
                        .FirstOrDefault();
                    if (target == null)
                    {
                        captureTargetByPawn?.Remove(captorId);
                        continue;
                    }
                    RegisterCaptureTarget(captor, target);
                }

                if (AREDefOf.ARE_CapturePawn == null) continue;

                Job job = JobMaker.MakeJob(AREDefOf.ARE_CapturePawn, target);
                job.count = 1;
                job.targetB = CellFinder.RandomEdgeCell(captor.Map);
                job.playerForced = true;
                job.ignoreForbidden = true;
                job.collideWithPawns = false;
                if (captor.mindState != null) captor.mindState.duty = null;
                captor.jobs.StopAll(false);
                captor.jobs.StartJob(job, JobCondition.InterruptForced);
                Log.Message("[POL] Restored persistent kidnapping pursuit: " + captor.LabelShort + " -> " + target.LabelShort + ".");
            }
        }

        public bool HasActiveEventBlockingGoodwill() => activeEvents != null
            && activeEvents.Any(record => record != null && record.eventMap != null && !record.eventMap.Disposed);

        private void ProcessDelayedNobleSkip()
        {
            int ticks = Find.TickManager.TicksGame;
            if (activeEvents == null) return;
            foreach (AREEventRecord record in activeEvents)
            {
                if (record == null || record.kind != AREEventKind.SuspiciousNobleA
                    || record.nobleSkipDone || record.nobleSkipTick < 0 || ticks < record.nobleSkipTick)
                    continue;
                record.nobleSkipDone = true;
                POLEventSexBehavior.SkipAInvitationWomanOneTileUp(record);
            }
        }
        public override void WorldComponentTick()
        {
            base.WorldComponentTick();
            ProcessDelayedNobleSkip();
            // Keep B/C kidnappers locked onto human colony women every 30 ticks.
            if (Find.TickManager.TicksGame % 30 == 0)
            {
                MaintainKidnapPursuits();
                MaintainGeneratedEventRoomClimate();
            }
            if (Find.TickManager.TicksGame % 60 != 0) return;

            RevealNearbyInfiltrators();
            for (int i = openHoles.Count - 1; i >= 0; i--)
            {
                AREHoleRecord hole = openHoles[i];
                if (hole == null || Find.TickManager.TicksGame >= hole.endTick)
                {
                    if (hole?.hole != null && !hole.hole.Destroyed) hole.hole.Destroy(DestroyMode.Vanish);
                    openHoles.RemoveAt(i);
                }
            }

            for (int i = activeEvents.Count - 1; i >= 0; i--)
            {
                AREEventRecord record = activeEvents[i];
                if (record == null) { activeEvents.RemoveAt(i); continue; }

                if (record.kind == AREEventKind.UnwelcomeGuests)
                {
                    CheckGuestDeaths(record);
                    MaintainGuestVisitJobs(record);
                    MaintainEventPawnEffects(record);
                }
                else if (record.kind == AREEventKind.CaravanHumanDemand || record.kind == AREEventKind.CaravanAnimalDemand)
                {
                    POLCaravanEvents.MaintainCaravanHostiles(record);
                }
                else if (record.kind == AREEventKind.GuestHeavyBottom
                    || record.kind == AREEventKind.SuspiciousNobleA
                    || record.kind == AREEventKind.SuspiciousNobleB)
                {
                    POLEventSexBehavior.Maintain(record);
                }
                else MaintainEventPawnEffects(record);

                if (Find.TickManager.TicksGame >= record.endTick)
                {
                    if (record.kind == AREEventKind.CaravanHumanDemand || record.kind == AREEventKind.CaravanAnimalDemand)
                    {
                        POLCaravanEvents.EndCaravanEvent(record);
                        activeEvents.RemoveAt(i);
                    }
                    else
                    {
                        ReturnParticipants(record);
                        activeEvents.RemoveAt(i);
                        RemovePocketMap(record);
                    }
                }
            }
        }

        public AREEventRecord StartPocketEvent(AREEventKind kind, Map origin, IEnumerable<Pawn> people,
            Faction eventFaction, int durationHours, int eventPawnCount, bool insects = false, int captureGroupId = 0, int sourceQuestId = -1)
        {
            if (origin == null || people == null) return null;
            if (captureGroupId > 0)
            {
                AREEventRecord existing = activeEvents.FirstOrDefault(record => record != null
                    && record.captureGroupId == captureGroupId && record.kind == kind
                    && record.eventMap != null && !record.eventMap.Disposed);
                if (existing != null)
                {
                    AddParticipantsToEvent(existing, origin, people);
                    Log.Message("[POL] Capture group " + captureGroupId + " added arrivals to existing "
                        + kind + " room; participants=" + existing.participants.Count + ".");
                    return existing;
                }
            }
            var parent = (PocketMapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.PocketMap);
            parent.Tile = origin.Tile;
            parent.sourceMap = origin;

            MapGeneratorDef generator = DefDatabase<MapGeneratorDef>.GetNamed("ARE_EventLabyrinth", false)
                ?? DefDatabase<MapGeneratorDef>.GetNamed("Labyrinth");
            parent.mapGenerator = generator;
            Map pocket;
            try
            {
                bool nobleRoom = kind == AREEventKind.SuspiciousNobleA || kind == AREEventKind.SuspiciousNobleB;
                pocket = MapGenerator.GenerateMap(new IntVec3(13, 1, 13), parent, generator, null, null, isPocketMap: true);
            }
            catch (Exception ex)
            {
                Log.Error("[POL] Pocket map generation failed: " + ex);
                foreach (Map partial in Find.Maps.Where(m => m.Parent == parent).ToList())
                    if (!partial.Disposed) Current.Game.DeinitAndRemoveMap(partial, notifyPlayer: false);
                return null;
            }
            Find.World.pocketMaps.Add(parent);
            foreach (IntVec3 cell in pocket.AllCells)
                if (pocket.roofGrid.Roofed(cell)) pocket.roofGrid.SetRoof(cell, null);
            bool insectCavern = kind == AREEventKind.InsectAbduction || kind == AREEventKind.NurseryFlyAbduction;
            if (insectCavern) BuildInsectCavern(pocket);
            else if (kind == AREEventKind.GuestHeavyBottom) BuildRuinsRoom(pocket);
            else if (kind == AREEventKind.SuspiciousNobleA || kind == AREEventKind.SuspiciousNobleB) BuildNobleRoom(pocket);
            else BuildEventRoom(pocket);
            ApplyGeneratedEventRoomClimate(pocket);

            var record = new AREEventRecord
            {
                kind = kind,
                originMap = origin,
                eventMap = pocket,
                pocketParent = parent,
                endTick = Find.TickManager.TicksGame + durationHours * 2500,
                nobleSkipTick = kind == AREEventKind.SuspiciousNobleA ? Find.TickManager.TicksGame + 120 : -1,
                rewardKind = kind == AREEventKind.GuestHeavyBottom ? "bionicOrSilver"
                    : (kind == AREEventKind.SuspiciousNobleA || kind == AREEventKind.SuspiciousNobleB ? "archotechAndSilver" : null),
                captureGroupId = captureGroupId,
                sourceQuestId = sourceQuestId
            };

            AddParticipantsToEvent(record, origin, people);

            for (int i = 0; i < eventPawnCount; i++)
            {
                Pawn pawn = kind == AREEventKind.SuspiciousNobleB && i == eventPawnCount - 1
                    ? GenerateEventAnimal(eventFaction)
                    : kind == AREEventKind.GuestHeavyBottom
                    ? POLNewEvents.MakeHeavyBottom(eventFaction)
                    : kind == AREEventKind.SuspiciousNobleA || kind == AREEventKind.SuspiciousNobleB
                    ? POLNewEvents.GenerateInvitationBaseliner(eventFaction)
                    : kind == AREEventKind.NurseryFlyAbduction
                    ? GenerateNurseryFlyOrFallback(eventFaction)
                    : GenerateEventPawn(eventFaction, insects);
                if (pawn == null)
                {
                    Log.Error("[POL] Failed to generate event pawn " + (insects || kind == AREEventKind.NurseryFlyAbduction ? "insect/nurseryfly" : "human") + " " + (i + 1) + "/" + eventPawnCount + ".");
                    continue;
                }
                IntVec3 spawnCell = CellFinder.RandomSpawnCellForPawnNear(pocket.Center, pocket, 4);
                if (kind == AREEventKind.SuspiciousNobleA || kind == AREEventKind.SuspiciousNobleB)
                {
                    bool animal = kind == AREEventKind.SuspiciousNobleB && i == eventPawnCount - 1;
                    // Six male participants occupy the four highlighted lower-room staging zones.
                    IntVec3[] nobleSpots = { new IntVec3(1,0,5), new IntVec3(2,0,5), new IntVec3(10,0,5), new IntVec3(11,0,5), new IntVec3(1,0,3), new IntVec3(11,0,3) };
                    if (animal) spawnCell = new IntVec3(7, 0, 9);
                    else spawnCell = nobleSpots[i % nobleSpots.Length];
                    if (!spawnCell.Standable(pocket)) spawnCell = CellFinder.RandomSpawnCellForPawnNear(pocket.Center, pocket, 4);
                }
                GenSpawn.Spawn(pawn, spawnCell, pocket);
                record.eventPawns.Add(pawn);
            }

            // Event rooms that should run RJW rape:
            // A TributeParley + B HumanoidAbduction: human hostiles get PassiveGuest + HumpShroom + RandomRape.
            // C InsectAbduction / NurseryFlyAbduction: insects stay hostile (needed for RJW insect/animal rape AI), get HumpShroom + low sex need,
            //   and we still try RandomRape (ignored if RJW rejects it on non-humanlikes).
            bool insectLike = insects || kind == AREEventKind.NurseryFlyAbduction || kind == AREEventKind.InsectAbduction;
            if (kind == AREEventKind.HumanoidAbduction || kind == AREEventKind.InsectAbduction
                || kind == AREEventKind.NurseryFlyAbduction || kind == AREEventKind.TributeParley)
            {
                record.effectEndTick = Find.TickManager.TicksGame + EventPawnEffectTicks;
                bool nursery = kind == AREEventKind.NurseryFlyAbduction;
                foreach (Pawn eventPawn in record.eventPawns)
                {
                    ApplyEventPawnEffects(eventPawn,
                        // NurseryFly: no RandomRape / 강간충동 mental state (user request).
                        applyMentalState: !nursery,
                        forceHeterosexual: !insectLike,
                        makePassive: !insectLike);
                }
            }

            // Guest / invitation rooms: specialised RJW loops (rape or masturbation).
            if (kind == AREEventKind.GuestHeavyBottom
                || kind == AREEventKind.SuspiciousNobleA
                || kind == AREEventKind.SuspiciousNobleB)
            {
                record.effectEndTick = Find.TickManager.TicksGame + Math.Max(EventPawnEffectTicks, durationHours * 2500);
                POLEventSexBehavior.SetupEventStart(record);
            }

            if (kind == AREEventKind.InsectAbduction)
                Log.Message("[POL] C cavern insect count=" + record.eventPawns.Count + " (requested 7).");
            if (kind == AREEventKind.NurseryFlyAbduction)
                Log.Message("[POL] NurseryFly cavern eventPawn count=" + record.eventPawns.Count + " (requested " + eventPawnCount + ").");

            activeEvents.Add(record);
            Current.Game.CurrentMap = pocket;
            POLEventMessages.NotifyRoomOpened(record);
            Log.Message("[POL] Pocket map started: " + kind + ", participants=" + record.participants.Count + ", event pawns=" + record.eventPawns.Count + ".");
            return record;
        }

        private static void ApplyGeneratedEventRoomClimate(Map map)
        {
            if (map == null || map.Disposed) return;
            RoofDef roof = RoofDefOf.RoofConstructed;
            if (roof != null)
            {
                foreach (IntVec3 cell in map.AllCells)
                    if (!map.roofGrid.Roofed(cell)) map.roofGrid.SetRoof(cell, roof);
            }
            foreach (Room room in map.regionGrid?.AllRooms ?? Array.Empty<Room>())
                if (room != null) room.Temperature = 21f;
        }

        private void MaintainGeneratedEventRoomClimate()
        {
            if (activeEvents == null) return;
            foreach (AREEventRecord record in activeEvents)
            {
                if (record == null || record.kind == AREEventKind.CaravanHumanDemand
                    || record.kind == AREEventKind.CaravanAnimalDemand) continue;
                ApplyGeneratedEventRoomClimate(record.eventMap);
            }
        }
        private static void AddParticipantsToEvent(AREEventRecord record, Map origin, IEnumerable<Pawn> people)
        {
            foreach (Pawn pawn in people.Where(p => p != null && !p.Dead && p.Spawned && p.Map == origin).ToList())
            {
                // Noble A: woman stays mobile and masturbates — no prostration.
                if (record.kind != AREEventKind.SuspiciousNobleA)
                    ApplySubmitting(pawn, SedationSubmittingTicks);
                pawn.DeSpawn();
                IntVec3 arrival = CellFinder.RandomSpawnCellForPawnNear(record.eventMap.Center, record.eventMap, 4);
                if (record.kind == AREEventKind.SuspiciousNobleA || record.kind == AREEventKind.SuspiciousNobleB)
                {
                    arrival = new IntVec3(6, 0, 9); // green arrival spot in the noble-room layout
                    if (!arrival.Standable(record.eventMap)) arrival = CellFinder.RandomSpawnCellForPawnNear(record.eventMap.Center, record.eventMap, 4);
                }
                GenSpawn.Spawn(pawn, arrival, record.eventMap);
                if (!record.participants.Contains(pawn)) record.participants.Add(pawn);
            }
        }

        // RJW def names. "BaseSexualMentalBreak" is only an abstract parent def in RJW; the concrete
        // mental state that can actually be started on a pawn is "RandomRape".
        private const string EventMentalStateDefName = "RandomRape";
        private const string EventHediffDefName = "HumpShroomEffect";
        private const string EventSexNeedDefName = "Sex"; // RJW NeedDef
        private const int EventPawnEffectTicks = 60000; // 24 in-game hours

        /// <param name="applyMentalState">false for insects in the event cavern (user request).</param>
        /// <param name="forceHeterosexual">set RJW orientation to Heterosexual so male-male rape is avoided.</param>
        /// <param name="makePassive">apply ARE_PassiveGuest so HostileTo is false and RandomRape is not interrupted by combat.</param>

        // RJW "Prostrating self" — replaces custom ARE_Sedation / ARE_Surrender.
        private const string SubmittingHediffDefName = "Hediff_Submitting";
        private const int SedationSubmittingTicks = 17500; // was ARE_Sedation duration (~7h)
        private const int ReturnSubmittingTicks = 2500;    // was ARE_Surrender duration (1h)

        private static void ApplySubmitting(Pawn pawn, int ticksToDisappear)
        {
            if (pawn == null || pawn.Dead || pawn.health == null) return;
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(SubmittingHediffDefName);
            if (def == null)
            {
                Log.Warning("[POL] RJW Hediff_Submitting not found; cannot apply prostration.");
                return;
            }
            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (existing != null)
                pawn.health.RemoveHediff(existing);
            Hediff hediff = HediffMaker.MakeHediff(def, pawn);
            pawn.health.AddHediff(hediff);
            HediffComp_Disappears comp = hediff.TryGetComp<HediffComp_Disappears>();
            if (comp != null)
                comp.ticksToDisappear = ticksToDisappear;
            Log.Message("[POL] Applied Hediff_Submitting to " + pawn.LabelShort + " for " + ticksToDisappear + " ticks.");
        }

        private static void ApplyEventPawnEffects(Pawn pawn, bool applyMentalState = true, bool forceHeterosexual = true, bool makePassive = false)
        {
            if (pawn == null || pawn.Dead || pawn.health == null) return;

            // Make event-room humanoids non-hostile for combat so RJW rape jobs are not interrupted by melee.
            // (This is why colony guests already worked: they already have ARE_PassiveGuest.)
            if (makePassive)
            {
                HediffDef passive = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_PassiveGuest");
                if (passive != null && !pawn.health.hediffSet.HasHediff(passive))
                {
                    pawn.health.AddHediff(passive);
                    Log.Message("[POL] Applied ARE_PassiveGuest to event pawn " + pawn.LabelShort + " (enables rape without combat).");
                }
            }

            // 1) HumpShroomEffect – strongly raises sex drive / makes the pawn seek sex.
            HediffDef hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(EventHediffDefName);
            if (hediffDef == null)
            {
                Log.Warning("[POL] RJW hediff " + EventHediffDefName + " not found; is RJW loaded?");
            }
            else
            {
                Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(hediffDef);
                if (existing == null)
                {
                    existing = HediffMaker.MakeHediff(hediffDef, pawn);
                    pawn.health.AddHediff(existing);
                    Log.Message("[POL] Applied " + EventHediffDefName + " to " + pawn.LabelShort + " (" + pawn.def.defName + ").");
                }
                existing.Severity = hediffDef.maxSeverity > 0f ? hediffDef.maxSeverity : 1f;
            }

            // 2) Force sex need very low so the pawn is considered "horny" by RJW can_rape / need_some_sex checks.
            ForceSexNeedLow(pawn);

            // 3) Force heterosexual orientation via reflection (no hard RJW assembly reference).
            if (forceHeterosexual)
                ForceHeterosexualOrientation(pawn);

            // 4) Mental state RandomRape – skip for insects / non-humanlikes.
            if (applyMentalState)
                TryStartEventMentalState(pawn);
        }

        private static void ForceSexNeedLow(Pawn pawn)
        {
            if (pawn?.needs == null) return;
            NeedDef sexNeedDef = DefDatabase<NeedDef>.GetNamedSilentFail(EventSexNeedDefName)
                ?? DefDatabase<NeedDef>.GetNamedSilentFail("SexNeed")
                ?? DefDatabase<NeedDef>.GetNamedSilentFail("RJW_Sex");
            if (sexNeedDef == null) return;
            Need sexNeed = pawn.needs.TryGetNeed(sexNeedDef);
            if (sexNeed != null)
                sexNeed.CurLevel = 0.05f;
        }

        /// <summary>
        /// Sets CompRJW.orientation = Heterosexual using reflection so this mod does not need to reference RJW.dll at compile time.
        /// </summary>
        private static void ForceHeterosexualOrientation(Pawn pawn)
        {
            if (pawn == null) return;
            try
            {
                // CompRJW.orientation = Heterosexual so they prefer opposite sex (won't seek male-male).
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    System.Type compType = null;
                    try { compType = asm.GetType("rjw.CompRJW"); } catch { continue; }
                    if (compType == null) continue;
                    object comp = null;
                    try
                    {
                        // ThingComp lookup
                        if (pawn.AllComps != null)
                        {
                            foreach (ThingComp c in pawn.AllComps)
                            {
                                if (c != null && compType.IsInstanceOfType(c)) { comp = c; break; }
                            }
                        }
                    }
                    catch { }
                    if (comp == null) continue;
                    var orientField = compType.GetField("orientation",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                        ?? compType.GetField("Orientation",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    if (orientField == null) continue;
                    var orientType = orientField.FieldType;
                    object hetero = null;
                    try { hetero = System.Enum.Parse(orientType, "Heterosexual"); }
                    catch
                    {
                        try { hetero = System.Enum.Parse(orientType, "Straight"); } catch { continue; }
                    }
                    orientField.SetValue(comp, hetero);
                    Log.Message("[POL] Forced Heterosexual on " + pawn.LabelShort + " (no male-target preference).");
                    break;
                }
            }
            catch (System.Exception ex)
            {
                Log.Warning("[POL] ForceHeterosexualOrientation failed for " + pawn.LabelShort + ": " + ex.Message);
            }
        }

        private static void TryStartEventMentalState(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || !pawn.Spawned || pawn.mindState?.mentalStateHandler == null) return;
            bool isHumanlike = pawn.RaceProps?.Humanlike == true;
            if (pawn.InMentalState && pawn.MentalState?.def?.defName == EventMentalStateDefName) return;

            MentalStateDef state = DefDatabase<MentalStateDef>.GetNamedSilentFail(EventMentalStateDefName);
            if (state == null)
            {
                Log.Warning("[POL] RJW mental state " + EventMentalStateDefName + " not found.");
                return;
            }
            if (!pawn.mindState.mentalStateHandler.TryStartMentalState(state, "ARE event / guest", forced: true, forceWake: true))
                Log.Warning("[POL] Could not start " + EventMentalStateDefName + " on " + pawn.LabelShort + " (kind=" + pawn.kindDef?.defName + ").");
            else
                Log.Message("[POL] Started " + EventMentalStateDefName + " on " + pawn.LabelShort + ".");
        }

        private static void MaintainEventPawnEffects(AREEventRecord record)
        {
            if (record.effectEndTick <= 0) return;
            bool expired = Find.TickManager.TicksGame >= record.effectEndTick;
            HediffDef hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(EventHediffDefName);
            bool isInsectEvent = record.kind == AREEventKind.InsectAbduction || record.kind == AREEventKind.NurseryFlyAbduction;
            bool isGuestEvent = record.kind == AREEventKind.UnwelcomeGuests;
            bool isHumanRoom = record.kind == AREEventKind.HumanoidAbduction || record.kind == AREEventKind.TributeParley;

            foreach (Pawn pawn in record.eventPawns)
            {
                if (pawn == null || pawn.Dead || pawn.health == null) continue;
                if (expired)
                {
                    Hediff h = hediffDef == null ? null : pawn.health.hediffSet.GetFirstHediffOfDef(hediffDef);
                    if (h != null) pawn.health.RemoveHediff(h);
                    if (pawn.InMentalState && pawn.MentalState.def.defName == EventMentalStateDefName)
                        pawn.MentalState.RecoverFromState();
                    continue;
                }

                if (pawn.Spawned) ForceSexNeedLow(pawn);

                bool isHumanlike = pawn.RaceProps?.Humanlike == true;
                bool nursery = record.kind == AREEventKind.NurseryFlyAbduction;
                // NurseryFly must NEVER get RandomRape (user request). Also clear if somehow applied.
                if (nursery)
                {
                    if (pawn.InMentalState && pawn.MentalState?.def?.defName == EventMentalStateDefName)
                        pawn.MentalState.RecoverFromState();
                }
                else if (pawn.Spawned && !pawn.Downed && !pawn.InMentalState)
                    TryStartEventMentalState(pawn);

                if (hediffDef != null && !pawn.health.hediffSet.HasHediff(hediffDef))
                {
                    ApplyEventPawnEffects(pawn,
                        applyMentalState: !nursery,
                        forceHeterosexual: isHumanlike,
                        makePassive: isHumanRoom || isGuestEvent);
                }
            }

            // Insect cavern: periodically force insects onto participant females (RapeEnemyByInsect / RapeEnemy).
            // Without this they tend to mate with each other instead of the kidnapped colonist.
            if (!expired && isInsectEvent)
                ForceInsectsOntoParticipants(record);

            if (expired) record.effectEndTick = 0;
        }

        private static void ForceInsectsOntoParticipants(AREEventRecord record)
        {
            if (record?.participants == null || record.eventPawns == null) return;
            List<Pawn> victims = record.participants
                .Where(p => p != null && !p.Dead && p.Spawned && p.Map != null)
                .ToList();
            if (victims.Count == 0) return;

            JobDef insectRape = DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemyByInsect")
                ?? DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemy")
                ?? DefDatabase<JobDef>.GetNamedSilentFail("RapeEnemyByAnimal")
                ?? DefDatabase<JobDef>.GetNamedSilentFail("Bestiality");
            if (insectRape == null) return;

            // RJW JobDriver_Rape reserves the victim with maxPawns = 6.
            const int maxRapistsPerVictim = 6;

            foreach (Pawn insect in record.eventPawns)
            {
                if (insect == null || insect.Dead || !insect.Spawned || insect.Downed || insect.jobs == null)
                    continue;

                string cur = insect.CurJobDef?.defName ?? "";
                bool onSexJob = cur.IndexOf("Rape", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Breed", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Bestial", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Mate", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Sex", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || cur.IndexOf("Lovin", System.StringComparison.OrdinalIgnoreCase) >= 0;

                if (onSexJob)
                {
                    Pawn partner = insect.CurJob?.targetA.Pawn;
                    // Already targeting a kidnapped participant — do not re-assign (avoids reservation spam).
                    if (partner != null && victims.Contains(partner))
                        continue;
                    // Mating another insect / wrong target — drop job, then try a human below.
                    insect.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
                }

                Pawn chosen = null;
                foreach (Pawn victim in victims.OrderBy(v => v.Position.DistanceToSquared(insect.Position)))
                {
                    // errorOnFailed: false — quiet check, no red log.
                    if (!insect.CanReserve(victim, maxRapistsPerVictim, 0, null, false))
                        continue;
                    chosen = victim;
                    break;
                }
                if (chosen == null)
                    continue; // capacity full — skip silently

                Job job = JobMaker.MakeJob(insectRape, chosen);
                // Start only when reserve is free; TryMakePreToilReservations will claim the slot.
                insect.jobs.StartJob(job, JobCondition.InterruptForced);
            }
        }


        private static void BuildEventRoom(Map map)
        {
            IntVec3 c = map.Center;
            int minX = 0, maxX = map.Size.x - 1, minZ = 0, maxZ = map.Size.z - 1;
            foreach (Thing thing in map.listerThings.AllThings
                .Where(t => !(t is Pawn) && t.def.destroyable).ToList())
            {
                thing.Destroy(DestroyMode.Vanish);
            }
            TerrainDef carpet = new[] { "Carpet_Red", "CarpetRed", "Carpet_RedFine", "Carpet" }
                .Select(DefDatabase<TerrainDef>.GetNamedSilentFail).FirstOrDefault(t => t != null);
            if (carpet != null)
                for (int x = minX + 1; x < maxX; x++)
                    for (int z = minZ + 1; z < maxZ; z++)
                        map.terrainGrid.SetTerrain(new IntVec3(x, 0, z), carpet);
            else Log.Warning("[POL] Red carpet terrain def not found; room floor left as generated.");

            ThingDef wallDef = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef stuff = ThingDefOf.Steel;
            if (wallDef != null)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    SpawnRoomThing(wallDef, new IntVec3(x, 0, minZ), map, stuff);
                    SpawnRoomThing(wallDef, new IntVec3(x, 0, maxZ), map, stuff);
                }
                for (int z = minZ + 1; z < maxZ; z++)
                {
                    SpawnRoomThing(wallDef, new IntVec3(minX, 0, z), map, stuff);
                    SpawnRoomThing(wallDef, new IntVec3(maxX, 0, z), map, stuff);
                }
            }
            BuildRoomFurniture(map);
            Log.Message("[POL] Full-map event room built: " + map.Size + ", closed perimeter and vanilla furniture.");
        }

        private static void BuildRoomFurniture(Map map)
        {
            IntVec3 c = map.Center;
            ThingDef wood = ThingDefOf.WoodLog;
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("DoubleBed"), new IntVec3(4, 0, 19), map, wood, Rot4.South);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("DoubleBed"), new IntVec3(19, 0, 19), map, wood, Rot4.South);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("EndTable"), new IntVec3(7, 0, 19), map, wood);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("EndTable"), new IntVec3(17, 0, 19), map, wood);

            ThingDef diningTable = DefDatabase<ThingDef>.GetNamedSilentFail("Table2x2c");
            SpawnRoomThing(diningTable, new IntVec3(c.x - 1, 0, 4), map, wood, Rot4.North);
            ThingDef chair = DefDatabase<ThingDef>.GetNamedSilentFail("DiningChair");
            foreach (IntVec3 chairCell in new[]
            {
                new IntVec3(c.x - 2, 0, 4), new IntVec3(c.x + 2, 0, 4),
                new IntVec3(c.x - 1, 0, 3), new IntVec3(c.x, 0, 3),
                new IntVec3(c.x - 1, 0, 6), new IntVec3(c.x, 0, 6)
            }) SpawnRoomThing(chair, chairCell, map, wood);

            ThingDef sideTable = DefDatabase<ThingDef>.GetNamedSilentFail("Table1x2c");
            SpawnRoomThing(sideTable, new IntVec3(4, 0, 11), map, wood, Rot4.East);
            SpawnRoomThing(sideTable, new IntVec3(19, 0, 11), map, wood, Rot4.West);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("EndTable"), new IntVec3(2, 0, 7), map, wood);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("EndTable"), new IntVec3(22, 0, 7), map, wood);

            ThingDef column = DefDatabase<ThingDef>.GetNamedSilentFail("Column");
            foreach (IntVec3 cell in new[]
            {
                new IntVec3(2, 0, 2), new IntVec3(22, 0, 2),
                new IntVec3(2, 0, 22), new IntVec3(22, 0, 22)
            }) SpawnRoomThing(column, cell, map, wood);

            ThingDef torch = DefDatabase<ThingDef>.GetNamedSilentFail("TorchLamp");
            foreach (IntVec3 cell in new[]
            {
                new IntVec3(2, 0, 12), new IntVec3(22, 0, 12),
                new IntVec3(8, 0, 18), new IntVec3(16, 0, 18),
                new IntVec3(8, 0, 8), new IntVec3(16, 0, 8)
            }) SpawnRoomThing(torch, cell, map, wood);
        }

        private static void BuildInsectCavern(Map map)
        {
            foreach (Thing thing in map.listerThings.AllThings
                .Where(t => !(t is Pawn) && t.def.destroyable).ToList())
                thing.Destroy(DestroyMode.Vanish);

            ThingDef burrowWall = DefDatabase<ThingDef>.GetNamedSilentFail("BurrowWall");
            ThingDef wall = burrowWall ?? DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef wallStuff = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksGranite") ?? ThingDefOf.Steel;
            for (int x = 0; x < map.Size.x; x++)
            {
                SpawnRoomThing(wall, new IntVec3(x, 0, 0), map, wallStuff);
                SpawnRoomThing(wall, new IntVec3(x, 0, map.Size.z - 1), map, wallStuff);
            }
            for (int z = 1; z < map.Size.z - 1; z++)
            {
                SpawnRoomThing(wall, new IntVec3(0, 0, z), map, wallStuff);
                SpawnRoomThing(wall, new IntVec3(map.Size.x - 1, 0, z), map, wallStuff);
            }

            ThingDef glowPod = DefDatabase<ThingDef>.GetNamedSilentFail("GlowPod");
            int glowPodsPlaced = 0;
            if (glowPod != null)
            {
                var podCells = new List<IntVec3>();
                for (int attempt = 0; attempt < 250 && glowPodsPlaced < 7; attempt++)
                {
                    IntVec3 cell = new IntVec3(
                        Rand.RangeInclusive(3, map.Size.x - 4), 0,
                        Rand.RangeInclusive(3, map.Size.z - 4));
                    if (!cell.Standable(map) || podCells.Any(existing => existing.DistanceToSquared(cell) < 20))
                        continue;
                    if (SpawnRoomThing(glowPod, cell, map, null) != null)
                    {
                        podCells.Add(cell);
                        glowPodsPlaced++;
                    }
                }
            }

            Log.Message("[POL] Dedicated insect cavern built: " + map.Size + ", burrow wall=" + (burrowWall != null) + ", glow pods=" + glowPodsPlaced + ".");
        }

        private static void BuildRuinsRoom(Map map)
        {
            BuildRuinedEventRoom(map, "BlocksGranite", "PavedTile");
            ThingDef[] clutter = new[] { "RubblePile", "AncientDestroyedConsole", "AncientDestroyedConsoleLarge", "AncientMetalCrate", "AncientCratePallet", "AncientSmallShelf", "AncientArmchair", "AncientPlantPot", "AncientCardboardBox" }
                .Select(DefDatabase<ThingDef>.GetNamedSilentFail).Where(d => d != null).ToArray();
            for (int i = 0; i < 42 && clutter.Length > 0; i++)
            {
                IntVec3 cell = new IntVec3(Rand.RangeInclusive(2, map.Size.x - 3), 0, Rand.RangeInclusive(2, map.Size.z - 3));
                if (cell.Standable(map)) SpawnRoomThing(clutter.RandomElement(), cell, map, ThingDefOf.WoodLog);
            }
            ThingDef[] filth = new[] { "Filth_Dirt", "Filth_Trash", "Filth_RubbleRock", "Filth_RubbleBuilding", "Filth_Ash" }
                .Select(DefDatabase<ThingDef>.GetNamedSilentFail).Where(d => d != null).ToArray();
            for (int i = 0; i < 55 && filth.Length > 0; i++)
            {
                IntVec3 cell = new IntVec3(Rand.RangeInclusive(1, map.Size.x - 2), 0, Rand.RangeInclusive(1, map.Size.z - 2));
                if (cell.Standable(map)) FilthMaker.TryMakeFilth(cell, map, filth.RandomElement(), 1);
            }
        }

        private static void BuildNobleRoom(Map map)
        {
            foreach (Thing thing in map.listerThings.AllThings.Where(t => !(t is Pawn) && t.def.destroyable).ToList()) thing.Destroy(DestroyMode.Vanish);
            TerrainDef baseFloor = DefDatabase<TerrainDef>.GetNamedSilentFail("TileMarble") ?? DefDatabase<TerrainDef>.GetNamedSilentFail("Tile_Slate");
            TerrainDef carpet = DefDatabase<TerrainDef>.AllDefs
                .Where(d => d.defName.StartsWith("CarpetFine", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.defName, StringComparer.Ordinal).FirstOrDefault()
                ?? DefDatabase<TerrainDef>.AllDefs.Where(d => d.defName.StartsWith("Carpet_", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            const int min = 0, max = 12;
            if (baseFloor != null)
                for (int x = min + 1; x < max; x++)
                    for (int z = min + 1; z < max; z++) map.terrainGrid.SetTerrain(new IntVec3(x, 0, z), baseFloor);
            // Luxurious carpet occupies the entire north/top half of the 13x13 room.
            if (carpet != null)
                for (int x = min + 1; x < max; x++)
                    for (int z = 7; z < max; z++) map.terrainGrid.SetTerrain(new IntVec3(x, 0, z), carpet);

            ThingDef wall = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef marble = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksMarble") ?? ThingDefOf.Steel;
            // Place the conduits first so the following wall pieces enclose them in the same cells.
            ThingDef conduit = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
            for (int x = min; x <= max; x++)
            {
                SpawnRoomThing(conduit, new IntVec3(x, 0, min), map, null);
                SpawnRoomThing(conduit, new IntVec3(x, 0, max), map, null);
            }
            for (int z = min + 1; z < max; z++)
            {
                SpawnRoomThing(conduit, new IntVec3(min, 0, z), map, null);
                SpawnRoomThing(conduit, new IntVec3(max, 0, z), map, null);
            }
            for (int x = min; x <= max; x++)
            {
                SpawnRoomThing(wall, new IntVec3(x, 0, min), map, marble);
                SpawnRoomThing(wall, new IntVec3(x, 0, max), map, marble);
            }
            for (int z = min + 1; z < max; z++)
            {
                SpawnRoomThing(wall, new IntVec3(min, 0, z), map, marble);
                SpawnRoomThing(wall, new IntVec3(max, 0, z), map, marble);
            }

            ThingDef cloth = DefDatabase<ThingDef>.GetNamedSilentFail("Cloth");
            ThingDef drape = DefDatabase<ThingDef>.GetNamedSilentFail("Drape");
            foreach (int x in new[] { 1, 3, 8, 10 }) SpawnRoomThing(drape, new IntVec3(x, 0, 11), map, cloth, Rot4.North);

            // Paired fixtures and benches are mirrored around the room's center line.
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("LifeSupportUnit"), new IntVec3(6, 0, 11), map, null, Rot4.North);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("LightBall"), new IntVec3(6, 0, 8), map, null);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("Loudspeaker"), new IntVec3(2, 0, 9), map, null);
            SpawnRoomThing(DefDatabase<ThingDef>.GetNamedSilentFail("Loudspeaker"), new IntVec3(10, 0, 9), map, null);
            ThingDef brazier = DefDatabase<ThingDef>.GetNamedSilentFail("DarklightBrazier");
            SpawnRoomThing(brazier, new IntVec3(2, 0, 7), map, marble);
            SpawnRoomThing(brazier, new IntVec3(10, 0, 7), map, marble);
            ThingDef pew = DefDatabase<ThingDef>.GetNamedSilentFail("Pew");
            ThingDef wood = ThingDefOf.WoodLog;
            foreach (IntVec3 cell in new[] { new IntVec3(2,0,2), new IntVec3(10,0,2), new IntVec3(2,0,4), new IntVec3(10,0,4) })
                SpawnRoomThing(pew, cell, map, wood, Rot4.North);
        }

        private static void BuildRuinedEventRoom(Map map, string wallStuffName = "Slate", string floorName = "Tile_Concrete", bool addLamps = true)
        {
            foreach (Thing thing in map.listerThings.AllThings.Where(t => !(t is Pawn) && t.def.destroyable).ToList()) thing.Destroy(DestroyMode.Vanish);
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail(floorName) ?? DefDatabase<TerrainDef>.GetNamedSilentFail("Tile_Slate");
            if (floor != null) foreach (IntVec3 cell in map.AllCells) map.terrainGrid.SetTerrain(cell, floor);
            ThingDef wall = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail(wallStuffName);
            // Granite rock is not stuff; wall needs BlocksGranite / Steel / WoodLog.
            if (stuff == null || !stuff.IsStuff)
                stuff = DefDatabase<ThingDef>.GetNamedSilentFail("Blocks" + wallStuffName)
                    ?? DefDatabase<ThingDef>.GetNamedSilentFail("BlocksGranite")
                    ?? ThingDefOf.Steel;
            for (int x = 0; x < map.Size.x; x++) { SpawnRoomThing(wall, new IntVec3(x,0,0), map, stuff); SpawnRoomThing(wall, new IntVec3(x,0,map.Size.z-1), map, stuff); }
            for (int z = 1; z < map.Size.z-1; z++) { SpawnRoomThing(wall, new IntVec3(0,0,z), map, stuff); SpawnRoomThing(wall, new IntVec3(map.Size.x-1,0,z), map, stuff); }
            if (addLamps)
            {
                ThingDef lamp = DefDatabase<ThingDef>.GetNamedSilentFail("TorchLamp");
                foreach (IntVec3 cell in new[] { new IntVec3(2,0,12), new IntVec3(22,0,12) }) SpawnRoomThing(lamp, cell, map, ThingDefOf.WoodLog);
            }
        }

        private static Thing SpawnRoomThing(ThingDef def, IntVec3 cell, Map map, ThingDef stuff, Rot4? rotation = null)
        {
            bool isConduit = def?.defName == "PowerConduit";
            if (def == null || !cell.InBounds(map) || !cell.Standable(map) && def.passability != Traversability.Impassable && !isConduit)
                return null;
            try
            {
                ThingDef useStuff = null;
                if (def.MadeFromStuff)
                {
                    useStuff = (stuff != null && stuff.IsStuff) ? stuff : GenStuff.DefaultStuffFor(def);
                }
                Thing thing = ThingMaker.MakeThing(def, useStuff);
                GenSpawn.Spawn(thing, cell, map, rotation ?? Rot4.North);
                CompRefuelable fuel = thing.TryGetComp<CompRefuelable>();
                if (fuel != null && fuel.Fuel < fuel.Props.fuelCapacity)
                    fuel.Refuel(fuel.Props.fuelCapacity - fuel.Fuel);
                return thing;
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] Could not place " + def.defName + ": " + ex.Message);
                return null;
            }
        }

        public void RegisterCaravanEvent(AREEventRecord record)
        {
            if (record == null) return;
            activeEvents.Add(record);
            Log.Message("[POL] Caravan event registered kind=" + record.kind + " endTick=" + record.endTick);
        }

        public AREEventRecord RegisterGuests(Map map, IEnumerable<Pawn> guests, Faction faction, int durationHours)
        {
            var record = new AREEventRecord
            {
                kind = AREEventKind.UnwelcomeGuests,
                originMap = map,
                guestFaction = faction,
                endTick = Find.TickManager.TicksGame + durationHours * 2500,
                eventPawns = guests?.Where(p => p != null).ToList() ?? new List<Pawn>(),
                // Apply RJW horniness effects for the full guest visit duration (and a bit beyond).
                effectEndTick = Find.TickManager.TicksGame + Math.Max(durationHours * 2500, EventPawnEffectTicks)
            };
            foreach (Pawn guest in record.eventPawns)
                ApplyEventPawnEffects(guest, applyMentalState: true, forceHeterosexual: true, makePassive: true);
            activeEvents.Add(record);
            Log.Message("[POL] D guests registered with RJW effects; count=" + record.eventPawns.Count + ", effectEndTick=" + record.effectEndTick);
            return record;
        }

        private static Pawn GenerateEventPawn(Faction faction, bool insects)
        {
            Faction chosenFaction = insects ? Faction.OfInsects : faction;
            if (chosenFaction == null) return null;
            PawnKindDef kind = insects
                ? new[] { "Megaspider", "Spelopede", "Megascarab" }
                    .Select(name => DefDatabase<PawnKindDef>.GetNamedSilentFail(name))
                    .Where(def => def != null).ToList().RandomElementWithFallback()
                : chosenFaction.RandomPawnKind();
            if (kind == null) return null;
            return PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, chosenFaction,
                PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                fixedBiologicalAge: 20f, fixedGender: insects ? (Gender?)null : Gender.Male, forceNoGear: true));
        }

        private static Pawn GenerateEventAnimal(Faction faction)
        {
            PawnKindDef kind = new[] { "Pig", "Horse", "Husky" }
                .Select(DefDatabase<PawnKindDef>.GetNamedSilentFail).Where(d => d != null).ToList().RandomElementWithFallback();
            if (kind == null) return null;
            try { return PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedGender: Gender.Male, forceNoGear: true)); }
            catch (Exception ex) { Log.Warning("[POL] Noble event animal generation failed: " + ex.Message); return null; }
        }

        /// <summary>
        /// Prefer NurseryFly pawn kind when the NurseryFly mod is loaded; otherwise fall back to vanilla insects.
        /// Soft dependency: never hard-fail if the mod is absent.
        /// </summary>
        private static Pawn GenerateNurseryFlyOrFallback(Faction preferredFaction)
        {
            Faction faction = Faction.OfInsects ?? preferredFaction;
            if (faction == null) return null;

            PawnKindDef nurseryKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("NurseryFly");
            if (nurseryKind != null)
            {
                try
                {
                    return PawnGenerator.GeneratePawn(new PawnGenerationRequest(nurseryKind, faction,
                        PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                        fixedBiologicalAge: 1f, forceNoGear: true));
                }
                catch (Exception ex)
                {
                    Log.Warning("[POL] NurseryFly generation failed, falling back to insects: " + ex.Message);
                }
            }
            else
            {
                Log.Message("[POL] NurseryFly pawn kind not found (mod missing); using vanilla insect fallback.");
            }
            return GenerateEventPawn(faction, insects: true);
        }

        private static void ReturnParticipants(AREEventRecord record)
        {
            Map destination = record.originMap;
            if (destination == null || destination.Disposed) return;
            bool nobleReturnShuttleDispatched = false;
            foreach (Pawn pawn in record.participants.ToList())
            {
                if (pawn == null || pawn.Dead) continue;
                if (pawn.Spawned) pawn.DeSpawn();
                GiveReturnSurrender(pawn);
                IntVec3 returnCell;
                if (record.kind == AREEventKind.NurseryFlyAbduction)
                {
                    // NurseryFly carries her to a building-near cell then leaves (same as guestheavy).
                    if (!TryReturnByCarrier(pawn, destination, record))
                    {
                        returnCell = CellFinder.RandomEdgeCell(destination);
                        GenSpawn.Spawn(pawn, returnCell, destination);
                    }
                }
                else if (record.kind == AREEventKind.InsectAbduction)
                {
                    returnCell = CellFinder.RandomEdgeCell(destination);
                    GenSpawn.Spawn(pawn, returnCell, destination);
                }
                else if (record.kind == AREEventKind.GuestHeavyBottom)
                {
                    if (!TryReturnByCarrier(pawn, destination, record))
                    {
                        returnCell = CellFinder.RandomEdgeCell(destination);
                        GenSpawn.Spawn(pawn, returnCell, destination);
                    }
                }
                else if (record.kind == AREEventKind.SuspiciousNobleA || record.kind == AREEventKind.SuspiciousNobleB)
                {
                    if (TryReturnByShuttle(pawn, destination, record)) nobleReturnShuttleDispatched = true;
                    else
                    {
                        returnCell = CellFinder.RandomEdgeCell(destination);
                        GenSpawn.Spawn(pawn, returnCell, destination);
                    }
                }
                else if (!TryReturnByDropPod(pawn, destination,
                    record.kind == AREEventKind.HumanoidAbduction || record.kind == AREEventKind.TributeParley))
                {
                    returnCell = CellFinder.RandomEdgeCell(destination);
                    GenSpawn.Spawn(pawn, returnCell, destination);
                }
            }

            // Body cum / insect spunk overlays on event women only (never colony males / spectators).
            List<Pawn> returnedWomen = record.participants
                .Where(p => p != null && !p.Dead && p.gender == Gender.Female).ToList();
            if (record.kind == AREEventKind.InsectAbduction || record.kind == AREEventKind.NurseryFlyAbduction)
                POLEventSexBehavior.ApplyReturnCum(returnedWomen, insectSpunk: true);
            else if (record.kind == AREEventKind.HumanoidAbduction
                || record.kind == AREEventKind.GuestHeavyBottom
                || record.kind == AREEventKind.SuspiciousNobleA
                || record.kind == AREEventKind.SuspiciousNobleB
                || record.kind == AREEventKind.TributeParley)
                POLEventSexBehavior.ApplyReturnCum(returnedWomen, insectSpunk: false);

            if (record.kind == AREEventKind.InsectAbduction || record.kind == AREEventKind.NurseryFlyAbduction)
            {
                ThingDef resin = DefDatabase<ThingDef>.GetNamedSilentFail("ResinCum");
                if (resin != null)
                    foreach (Pawn pawn in record.participants.Where(p => p != null && p.Spawned && !p.Dead))
                        for (int i = 0; i < 5; i++) GenSpawn.Spawn(resin, pawn.Position, destination);
                else Log.Warning("[POL] RJW filth ResinCum is unavailable; no insect/nurseryfly return filth was placed.");
            }
            else if (record.kind == AREEventKind.HumanoidAbduction || record.kind == AREEventKind.TributeParley)
            {
                // Human return: stack cleanable RJW fluids under the returned colonist (cum + girlcum).
                SpawnReturnSexFilth(destination, record.participants, thickness: 3);
            }

            if (record.kind == AREEventKind.NurseryFlyAbduction)
            {
                // Delivery message when carried; fallback if spawn-only return.
                if (record.participants.Any(p => p != null && !p.Dead && p.Spawned)
                    && !POLCarrierRewards.PendingKind.Values.Contains(AREEventKind.NurseryFlyAbduction))
                    POLEventMessages.NotifyDeliveryComplete(AREEventKind.NurseryFlyAbduction, record.participants.FirstOrDefault());
            }
            else if (record.kind == AREEventKind.SuspiciousNobleA || record.kind == AREEventKind.SuspiciousNobleB)
            {
                Pawn w = record.participants.FirstOrDefault(p => p != null && !p.Dead);
                POLEventMessages.NotifyDeliveryComplete(record.kind, w);
            }
            else if (record.kind == AREEventKind.HumanoidAbduction
                || record.kind == AREEventKind.InsectAbduction
                || record.kind == AREEventKind.TributeParley)
            {
                if (record.participants.Any(p => p != null && !p.Dead))
                    Messages.Message("정착민이 정액범벅이 되어 돌아왔군요...", MessageTypeDefOf.NeutralEvent);
            }

            foreach (Pawn pawn in record.eventPawns.ToList())
            {
                if (pawn == null || pawn.Dead) continue;
                if ((record.kind == AREEventKind.GuestHeavyBottom || record.kind == AREEventKind.NurseryFlyAbduction)
                    && pawn.Spawned && pawn.CurJobDef == DefDatabase<JobDef>.GetNamedSilentFail("POL_CarryReturn"))
                    continue;
                if (pawn.Spawned) pawn.ExitMap(false, Rot4.Invalid);
            }
            // GuestHeavy / NurseryFly rewards spawn at carrier drop (POLCarrierRewards).
            // Noble rewards stay on shuttle path; only fallback if rewardKind still set.
            if (record.kind != AREEventKind.GuestHeavyBottom
                && record.kind != AREEventKind.NurseryFlyAbduction
                && record.kind != AREEventKind.SuspiciousNobleA
                && record.kind != AREEventKind.SuspiciousNobleB)
                GiveEventReward(record, destination);
            else if (!string.IsNullOrEmpty(record.rewardKind)
                && record.kind != AREEventKind.GuestHeavyBottom
                && record.kind != AREEventKind.NurseryFlyAbduction)
                GiveEventReward(record, destination);
            if (record.sourceQuestId >= 0)
            {
                Quest quest = Find.QuestManager.QuestsListForReading.Concat(Find.QuestManager.ActiveQuestsListForReading).FirstOrDefault(q => q.id == record.sourceQuestId);
                if (record.kind == AREEventKind.SuspiciousNobleA || record.kind == AREEventKind.SuspiciousNobleB)
                {
                    if (nobleReturnShuttleDispatched)
                        Find.World.GetComponent<WorldComponent_POLQuestRuntime>()?.NotifyNobleReturnShuttleDispatched(record.sourceQuestId);
                    else if (quest != null) quest.End(QuestEndOutcome.Success, true, true);
                }
                else if (quest != null) quest.End(QuestEndOutcome.Success, true, true);
            }
        }

        private static bool TryReturnByCarrier(Pawn returned, Map map, AREEventRecord record)
        {
            if (returned == null || map == null) return false;
            bool nursery = record.kind == AREEventKind.NurseryFlyAbduction;

            Pawn carrier = null;
            try
            {
                if (nursery)
                {
                    carrier = record.eventPawns?.FirstOrDefault(p => p != null && !p.Dead
                        && (p.kindDef?.defName?.IndexOf("Nursery", StringComparison.OrdinalIgnoreCase) >= 0
                            || p.def?.defName?.IndexOf("Nursery", StringComparison.OrdinalIgnoreCase) >= 0
                            || p.RaceProps?.Insect == true));
                    if (carrier == null)
                        carrier = GenerateNurseryFlyOrFallback(null);
                }
                else
                {
                    carrier = record.eventPawns?.FirstOrDefault(p => p != null && !p.Dead && p.RaceProps != null && p.RaceProps.Humanlike)
                        ?? POLNewEvents.MakeHeavyBottom(Faction.OfAncients ?? Faction.OfPlayer);
                }
                if (carrier == null) return false;

                if (carrier.Spawned) carrier.DeSpawn();
                if (returned.Spawned) returned.DeSpawn();

                IntVec3 edge = CellFinder.RandomEdgeCell(map);
                IntVec3 pawnCell = CellFinder.RandomSpawnCellForPawnNear(edge, map, 2);
                Building nearby = map.listerBuildings.allBuildingsColonist.Where(b => b != null && b.Spawned)
                    .OrderBy(b => b.Position.DistanceToSquared(map.Center)).FirstOrDefault();
                IntVec3 destination = map.Center;
                IntVec3 buildingDropCell;
                if (nearby != null && CellFinder.TryFindRandomCellNear(nearby.Position, map, 6,
                    c => c.Standable(map) && c.GetEdifice(map) == null, out buildingDropCell))
                    destination = buildingDropCell;

                GenSpawn.Spawn(carrier, edge, map);
                GenSpawn.Spawn(returned, pawnCell, map);
                if (!returned.Downed) HealthUtility.DamageUntilDowned(returned, true);
                returned.health.forceDowned = true;
                record.returnCell = destination;

                HediffDef strength = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_CarryStrength");
                if (strength != null && carrier.health != null && !carrier.health.hediffSet.HasHediff(strength))
                    carrier.health.AddHediff(strength);

                if (carrier.InMentalState) carrier.MentalState.RecoverFromState();
                if (carrier.jobs == null)
                {
                    Log.Warning("[POL] Carrier has no jobs component; cannot deliver.");
                    return false;
                }
                carrier.jobs.StopAll(false);

                JobDef carryDef = DefDatabase<JobDef>.GetNamedSilentFail("POL_CarryReturn");
                if (carryDef == null) return false;
                Job job = JobMaker.MakeJob(carryDef, returned, destination);
                job.count = 1;
                job.locomotionUrgency = LocomotionUrgency.Jog;
                // FlightTracker NRE for insects is suppressed by Patch_FlightTracker_Notify_JobStarted_POLCarry.
                carrier.jobs.StartJob(job, JobCondition.InterruptForced);

                if (!string.IsNullOrEmpty(record.rewardKind))
                {
                    POLCarrierRewards.Pending[carrier.thingIDNumber] = record.rewardKind;
                    record.rewardKind = null;
                }
                POLCarrierRewards.PendingKind[carrier.thingIDNumber] = record.kind;
                Log.Message("[POL] Delivery started by " + carrier.LabelShort + " (" + (nursery ? "NurseryFly" : "human") + ") -> " + destination);
                return true;
            }
            catch (System.Exception ex)
            {
                Log.Error("[POL] TryReturnByCarrier failed: " + ex);
                try
                {
                    if (returned != null && !returned.Destroyed)
                    {
                        if (returned.Spawned) returned.DeSpawn();
                        Building near = map.listerBuildings.allBuildingsColonist.Where(b => b != null && b.Spawned).FirstOrDefault();
                        IntVec3 cell = near != null
                            ? CellFinder.RandomSpawnCellForPawnNear(near.Position, map, 6)
                            : CellFinder.RandomEdgeCell(map);
                        GenSpawn.Spawn(returned, cell, map);
                        POLEventMessages.NotifyDeliveryComplete(record.kind, returned);
                    }
                }
                catch { }
                return false;
            }
        }

        private static bool TryReturnByShuttle(Pawn pawn, Map map, AREEventRecord record)
        {
            try
            {
                ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamedSilentFail("Shuttle");
                if (shuttleDef == null || pawn == null || map == null) return false;

                var cargo = new List<Thing> { pawn };
                ThingDef silverDef = DefDatabase<ThingDef>.GetNamedSilentFail("Silver");
                if (record.rewardKind == "bionicOrSilver")
                {
                    ThingDef rewardDef = Rand.Chance(0.5f)
                        ? new[] { "BionicArm", "BionicLeg", "BionicEye" }.Select(DefDatabase<ThingDef>.GetNamedSilentFail).FirstOrDefault(d => d != null)
                        : null;
                    if (rewardDef != null) cargo.Add(ThingMaker.MakeThing(rewardDef));
                    else if (silverDef != null) { Thing silver = ThingMaker.MakeThing(silverDef); silver.stackCount = 500; cargo.Add(silver); }
                }
                else if (record.rewardKind == "archotechAndSilver")
                {
                    ThingDef archotech = new[] { "ArchotechArm", "ArchotechLeg", "ArchotechEye" }.Select(DefDatabase<ThingDef>.GetNamedSilentFail).FirstOrDefault(d => d != null);
                    if (archotech != null) cargo.Add(ThingMaker.MakeThing(archotech));
                    if (silverDef != null) { Thing silver = ThingMaker.MakeThing(silverDef); silver.stackCount = 1000; cargo.Add(silver); }
                }

                Building nearby = map.listerBuildings.allBuildingsColonist
                    .Where(b => b != null && b.Spawned)
                    .OrderBy(b => b.Position.DistanceToSquared(map.Center))
                    .FirstOrDefault();
                IntVec3 anchor = nearby?.Position ?? map.Center;
                IntVec3 landing;
                bool foundLanding = CellFinder.TryFindRandomCellNear(anchor, map, 12,
                    c => GenSpawn.CanSpawnAt(shuttleDef, c, map, Rot4.North, false), out landing);
                if (!foundLanding) return false;

                Thing shuttle = ThingMaker.MakeThing(shuttleDef);
                GenSpawn.Spawn(shuttle, landing, map, Rot4.North);

                IntVec3 pawnCell;
                bool foundPawnCell = CellFinder.TryFindRandomCellNear(landing, map, 5,
                    c => c.Standable(map) && c.GetEdifice(map) == null && c.DistanceToSquared(landing) > 8,
                    out pawnCell);
                if (!foundPawnCell) pawnCell = CellFinder.RandomSpawnCellForPawnNear(landing, map, 6);
                GenSpawn.Spawn(pawn, pawnCell, map);

                foreach (Thing item in cargo.Where(t => t != null && t != pawn).ToList())
                {
                    Thing placed;
                    bool itemPlaced = GenPlace.TryPlaceThing(item, landing, map, ThingPlaceMode.Near,
                        out placed, null,
                        c => c.Standable(map) && c.GetEdifice(map) == null,
                        null, 8);
                    if (!itemPlaced)
                    {
                        IntVec3 itemCell = CellFinder.RandomSpawnCellForPawnNear(landing, map, 8);
                        GenSpawn.Spawn(item, itemCell, map);
                    }
                }

                record.rewardKind = null; // reward has been unloaded onto the colony map
                int returnGroupId = Find.UniqueIDsManager.GetNextTransporterGroupID();
                ThingDef leavingDef = DefDatabase<ThingDef>.GetNamedSilentFail("ShuttleLeaving");
                if (leavingDef != null && shuttle.Spawned)
                {
                    shuttle.DeSpawn();
                    // FlyShipLeaving.Contents expects an ActiveTransporter payload. Put the
                    // shuttle into its ActiveTransporterInfo as the shuttle shell.
                    ActiveTransporterInfo departureInfo = new ActiveTransporterInfo();
                    departureInfo.SetShuttle(shuttle);
                    ActiveTransporter departureTransporter = ThingMaker.MakeThing(ThingDefOf.ActiveDropPod) as ActiveTransporter;
                    if (departureTransporter == null) throw new InvalidOperationException("Could not create the FlyShipLeaving transporter payload.");
                    departureTransporter.Contents = departureInfo;
                    Skyfaller leaving = SkyfallerMaker.MakeSkyfaller(leavingDef, departureTransporter);
                    AccessTools.Field(typeof(FlyShipLeaving), "groupID")?.SetValue(leaving, returnGroupId);
                    AccessTools.Field(typeof(FlyShipLeaving), "destinationTile")?.SetValue(leaving, map.Tile);
                    GenSpawn.Spawn(leaving, landing, map);
                }
                else if (!shuttle.Destroyed)
                    shuttle.Destroy(DestroyMode.Vanish);

                Messages.Message("귀환 셔틀이 정착지 근처에 착륙해 정착민과 보상을 내리고 떠납니다.", MessageTypeDefOf.PositiveEvent);
                Log.Message("[POL] Return shuttle unloaded directly; no transport pod created. pawn=" + pawn.LabelShort + ", cargo=" + cargo.Count + ", landing=" + landing + ".");
                return true;
            }
            catch (Exception ex) { Log.Error("[POL] Return shuttle failed: " + ex); return false; }
        }

        private static void GiveEventReward(AREEventRecord record, Map map)
        {
            if (string.IsNullOrEmpty(record.rewardKind)) return;
            IntVec3 anchor = record.kind == AREEventKind.GuestHeavyBottom && record.returnCell.IsValid ? record.returnCell : map.Center;
            IntVec3 cell = CellFinder.RandomSpawnCellForPawnNear(anchor, map, 4);
            if (record.rewardKind == "bionicOrSilver")
            {
                ThingDef item = new[] { "BionicArm", "BionicLeg", "BionicEye", "Silver" }.Select(DefDatabase<ThingDef>.GetNamedSilentFail).Where(d => d != null).RandomElementWithFallback(ThingDefOf.Silver);
                Thing reward = ThingMaker.MakeThing(item);
                reward.stackCount = item == ThingDefOf.Silver ? 500 : 1;
                GenSpawn.Spawn(reward, cell, map);
                Messages.Message("낯선 이들과의 만남이 끝났습니다. 보상이 정착지 근처에 도착했습니다.", MessageTypeDefOf.PositiveEvent);
            }
            else
            {
                ThingDef item = DefDatabase<ThingDef>.GetNamedSilentFail("Silver");
                if (item != null) { Thing silver = ThingMaker.MakeThing(item); silver.stackCount = 1000; GenSpawn.Spawn(silver, cell, map); }
                ThingDef archotech = new[] { "ArchotechArm", "ArchotechLeg", "ArchotechEye" }.Select(DefDatabase<ThingDef>.GetNamedSilentFail).FirstOrDefault(d => d != null);
                if (archotech != null) GenSpawn.Spawn(ThingMaker.MakeThing(archotech), cell, map);
                Messages.Message("성대한 공연에 감사드리며 선물을 함께 보냅니다. 만족하셨다면 종종 이용 부탁드립니다.", MessageTypeDefOf.PositiveEvent);
            }
        }

        private static bool TryReturnByDropPod(Pawn pawn, Map map, bool includeCondoms)
        {
            try
            {
                ThingDef usedCondomDef = DefDatabase<ThingDef>.GetNamedSilentFail("UsedCondom");
                ActiveTransporterInfo contents = new ActiveTransporterInfo();
                contents.innerContainer.TryAdd(pawn);
                // The legacy tribute/abduction events include 20 RJW condoms. The newer invitation
                // events have their own reward package and do not use that cargo.
                if (includeCondoms && usedCondomDef == null) { Log.Warning("[POL] Used condom item def missing; returning pawn without the requested cargo."); return false; }
                if (includeCondoms)
                    for (int i = 0; i < 20; i++) contents.innerContainer.TryAdd(ThingMaker.MakeThing(usedCondomDef));
                Building nearbyBuilding = map.listerBuildings.allBuildingsColonist
                    .Where(b => b != null && b.Spawned)
                    .OrderBy(b => b.Position.DistanceToSquared(map.Center)).FirstOrDefault();
                IntVec3 landingCell = nearbyBuilding != null
                    ? CellFinder.RandomSpawnCellForPawnNear(nearbyBuilding.Position, map, 5)
                    : CellFinder.RandomSpawnCellForPawnNear(map.Center, map, 12);
                DropPodUtility.MakeDropPodAt(landingCell, map, contents, Faction.OfPlayer);
                // Legacy abduction return cargo also leaves its original return effects.
                if (includeCondoms) SpawnReturnSexFilthAt(map, landingCell, thickness: 3);
                Log.Message("[POL] Return pod sent near colony buildings with " + pawn.LabelShort + (includeCondoms ? " and 20 cargo items" : string.Empty) + "; filth at " + landingCell);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("[POL] Return pod failed: " + ex);
                return false;
            }
        }

        private static ThingDef[] GetSexFilthDefs()
        {
            return new[]
            {
                DefDatabase<ThingDef>.GetNamedSilentFail("FilthCum"),
                DefDatabase<ThingDef>.GetNamedSilentFail("FilthGirlCum"),
                DefDatabase<ThingDef>.GetNamedSilentFail("Filth_Cum"),
                DefDatabase<ThingDef>.GetNamedSilentFail("ResinCum")
            }.Where(d => d != null).ToArray();
        }

        private static void SpawnReturnSexFilthAt(Map map, IntVec3 cell, int thickness)
        {
            if (map == null || !cell.IsValid) return;
            ThingDef[] candidates = GetSexFilthDefs();
            if (candidates.Length == 0)
            {
                Log.Warning("[POL] No RJW sex filth defs found (FilthCum / FilthGirlCum); skip return fluids.");
                return;
            }
            for (int i = 0; i < thickness; i++)
            {
                ThingDef def = candidates[i % candidates.Length];
                if (!FilthMaker.TryMakeFilth(cell, map, def, 1))
                    GenSpawn.Spawn(ThingMaker.MakeThing(def), cell, map);
            }
            Log.Message("[POL] Spawned return sex filth x" + thickness + " at " + cell + " defs=" + string.Join(",", candidates.Select(d => d.defName)));
        }

        private static void SpawnReturnSexFilth(Map map, List<Pawn> participants, int thickness)
        {
            if (map == null || participants == null) return;
            foreach (Pawn pawn in participants.Where(p => p != null && p.Spawned && !p.Dead))
                SpawnReturnSexFilthAt(map, pawn.Position, thickness);
        }

        private static void GiveReturnSurrender(Pawn pawn)
        {
            // Remove any leftover submitting, then apply return-duration prostration (old ARE_Surrender length).
            HediffDef subDef = DefDatabase<HediffDef>.GetNamedSilentFail(SubmittingHediffDefName);
            if (subDef != null && pawn.health != null)
            {
                Hediff old = pawn.health.hediffSet.GetFirstHediffOfDef(subDef);
                if (old != null) pawn.health.RemoveHediff(old);
            }
            ApplySubmitting(pawn, ReturnSubmittingTicks);
        }

        private static void RemovePocketMap(AREEventRecord record)
        {
            if (record.eventMap != null && Current.Game.CurrentMap == record.eventMap && record.originMap != null)
                Current.Game.CurrentMap = record.originMap;
            if (record.eventMap != null && !record.eventMap.Disposed)
                Current.Game.DeinitAndRemoveMap(record.eventMap, notifyPlayer: false);
            if (record.pocketParent != null)
                Find.World.pocketMaps.Remove(record.pocketParent);
            Log.Message("[POL] Pocket map closed: " + record.kind + ".");
        }

        private static void CheckGuestDeaths(AREEventRecord record)
        {
            if (record.guestDeathTriggeredRaid || !record.eventPawns.Any(p => p == null || p.Dead)) return;
            record.guestDeathTriggeredRaid = true;
            Log.Warning("[POL] D guest death detected; escalating once to the same faction's standard raid.");
            Map map = record.originMap;
            if (map == null || map.Disposed) return;
            Messages.Message("방문 손님이 사망했습니다. 해당 팩션이 정규 습격을 시작합니다.", MessageTypeDefOf.ThreatBig);
            IncidentDef raid = DefDatabase<IncidentDef>.GetNamedSilentFail("RaidEnemy");
            if (raid == null) return;
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(raid.category, map);
            parms.faction = record.guestFaction ?? Find.FactionManager.RandomEnemyFaction(false, false, true);
            if (parms.faction != null) Patch_TributeChoice.ExecuteStandardRaid(raid.Worker as IncidentWorker_RaidEnemy, parms);
        }

        private static void MaintainGuestVisitJobs(AREEventRecord record)
        {
            if (record.guestDeathTriggeredRaid || record.originMap == null || record.originMap.Disposed
                || AREDefOf.ARE_GuestStay == null) return;
            foreach (Pawn guest in record.eventPawns)
            {
                if (guest == null || guest.Dead || guest.Downed || !guest.Spawned || guest.Map != record.originMap
                    || guest.CurJobDef == AREDefOf.ARE_GuestStay) continue;

                // Do not interrupt RJW rape / sex jobs or the RandomRape mental state.
                // Otherwise the stay job keeps cancelling rape attempts.
                if (guest.InMentalState && guest.MentalState?.def?.defName == EventMentalStateDefName) continue;
                if (guest.CurJobDef != null)
                {
                    string jobName = guest.CurJobDef.defName ?? "";
                    if (jobName.IndexOf("Rape", StringComparison.OrdinalIgnoreCase) >= 0
                        || jobName.IndexOf("Sex", StringComparison.OrdinalIgnoreCase) >= 0
                        || jobName.IndexOf("Lovin", StringComparison.OrdinalIgnoreCase) >= 0
                        || jobName.IndexOf("Breed", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                }

                IntVec3 destination = CellFinder.RandomSpawnCellForPawnNear(record.originMap.Center, record.originMap, 10);
                guest.jobs.StartJob(JobMaker.MakeJob(AREDefOf.ARE_GuestStay, destination), JobCondition.InterruptForced);
                Log.Message("[POL] Restored D guest stay job for " + guest.LabelShort + ".");
            }
        }

        private static void RevealNearbyInfiltrators()
        {
            HediffDef cloak = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_Invisibility");
            if (cloak == null) return;
            foreach (Map map in Current.Game.Maps)
            {
                List<Pawn> colonists = map.mapPawns.FreeColonists;
                if (colonists.Count == 0) continue;
                foreach (Pawn intruder in map.mapPawns.AllPawnsSpawned.Where(p => p.health?.hediffSet?.HasHediff(cloak) == true).ToList())
                {
                    if (colonists.Any(c => c.Position.DistanceToSquared(intruder.Position) <= 36))
                        intruder.health.RemoveHediff(intruder.health.hediffSet.GetFirstHediffOfDef(cloak));
                }
            }
        }
    }

    public static class AREPawnUtility
    {
        /// <summary>Eligible abduction/tribute target: female colonist, biological age 13+.</summary>
        public static bool IsAdult(Pawn pawn) => pawn?.ageTracker != null && pawn.ageTracker.AgeBiologicalYearsFloat >= 13f;
        public static List<Pawn> EligibleAdultWomen(Map map) => map?.mapPawns?.AllPawnsSpawned
            .Where(p => (p.Faction == Faction.OfPlayer || p.IsColonist) && !p.Dead
                && IsAdult(p) && p.gender == Gender.Female
                && p.RaceProps != null && p.RaceProps.Humanlike).ToList() ?? new List<Pawn>();
    }

    [HarmonyPatch(typeof(IncidentWorker_RaidEnemy), "TryExecuteWorker")]
    internal static class Patch_TributeChoice
    {
        private static bool showingChoice;
        private static bool replayingOriginal;

        private static bool Prefix(IncidentWorker_RaidEnemy __instance, IncidentParms parms, ref bool __result)
        {
            if (replayingOriginal || showingChoice || !(parms.target is Map map) || parms.faction == null
                || !parms.faction.def.humanlikeFaction || !parms.faction.HostileTo(Faction.OfPlayer))
                return true;

            // Humanlike hostile raids (tribal, pirate, impid, pigskin, yttakin, waster, neanderthal, cannibal, etc.)
            // get a choice before the raid executes.
            showingChoice = true;
            string body =
                "반갑지않은 손님들이 특별한 제안을 합니다.\n\n" +
                "이들의 제안을 받아들이면 굴욕적인 결과를 맞이하겠지만 정착지는 당분간 평안하겠군요..\n\n" +
                "이 모든것은 당신의 선택지입니다.";

            DiaNode root = new DiaNode(body);

            DiaOption guests = new DiaOption("특별한 손님 받기");
            guests.action = delegate
            {
                showingChoice = false;
                IncidentWorker_UnwelcomeGuests.SpawnGuests(map, parms.faction);
            };
            guests.resolveTree = true;
            root.options.Add(guests);

            DiaOption tribute = new DiaOption("여성 정착민 보내기 (매력 합 3+)");
            tribute.action = delegate
            {
                showingChoice = false;
                List<Pawn> eligible = AREPawnUtility.EligibleAdultWomen(map).ToList();
                if (eligible.Count == 0)
                {
                    Messages.Message("보낼 수 있는 13세 이상 여성 정착민이 없습니다.", MessageTypeDefOf.RejectInput, false);
                    ShowChoiceDialog(map, parms.faction, __instance, parms);
                    return;
                }
                Find.WindowStack.Add(new Dialog_POLTributeSelect(eligible, map, parms.faction, __instance, parms));
            };
            tribute.resolveTree = true;
            root.options.Add(tribute);

            DiaOption tributeAll = new DiaOption("모든 여성 정착민 보내기");
            tributeAll.action = delegate
            {
                showingChoice = false;
                List<Pawn> allWomen = AREPawnUtility.EligibleAdultWomen(map).ToList();
                if (allWomen.Count == 0)
                {
                    Messages.Message("보낼 수 있는 13세 이상 여성 정착민이 없습니다.", MessageTypeDefOf.RejectInput, false);
                    ShowChoiceDialog(map, parms.faction, __instance, parms);
                    return;
                }
                StartTribute(map, parms.faction, allWomen, __instance, parms);
            };
            tributeAll.resolveTree = true;
            root.options.Add(tributeAll);

            DiaOption fight = new DiaOption("맞서싸우기");
            fight.action = delegate
            {
                showingChoice = false;
                ReplayRaid(__instance, parms);
            };
            fight.resolveTree = true;
            root.options.Add(fight);

            Find.WindowStack.Add(new Dialog_NodeTree(root, true, false, "특별한 제안"));
            __result = true;
            return false;
        }


        public static void ShowChoiceDialog(Map map, Faction faction, IncidentWorker_RaidEnemy worker, IncidentParms parms)
        {
            if (map == null || faction == null || worker == null || parms == null) return;
            showingChoice = true;
            string body =
                "반갑지않은 손님들이 특별한 제안을 합니다.\n\n" +
                "이들의 제안을 받아들이면 굴욕적인 결과를 맞이하겠지만 정착지는 당분간 평안하겠군요..\n\n" +
                "이 모든것은 당신의 선택지입니다.";
            DiaNode root = new DiaNode(body);

            DiaOption guests = new DiaOption("특별한 손님 받기");
            guests.action = delegate
            {
                showingChoice = false;
                IncidentWorker_UnwelcomeGuests.SpawnGuests(map, faction);
            };
            guests.resolveTree = true;
            root.options.Add(guests);

            DiaOption tribute = new DiaOption("여성 정착민 보내기 (매력 합 3+)");
            tribute.action = delegate
            {
                showingChoice = false;
                List<Pawn> eligible = AREPawnUtility.EligibleAdultWomen(map).ToList();
                if (eligible.Count == 0)
                {
                    Messages.Message("보낼 수 있는 13세 이상 여성 정착민이 없습니다.", MessageTypeDefOf.RejectInput, false);
                    ShowChoiceDialog(map, faction, worker, parms);
                    return;
                }
                Find.WindowStack.Add(new Dialog_POLTributeSelect(eligible, map, faction, worker, parms));
            };
            tribute.resolveTree = true;
            root.options.Add(tribute);

            DiaOption tributeAll = new DiaOption("모든 여성 정착민 보내기");
            tributeAll.action = delegate
            {
                showingChoice = false;
                List<Pawn> allWomen = AREPawnUtility.EligibleAdultWomen(map).ToList();
                if (allWomen.Count == 0)
                {
                    Messages.Message("보낼 수 있는 13세 이상 여성 정착민이 없습니다.", MessageTypeDefOf.RejectInput, false);
                    ShowChoiceDialog(map, faction, worker, parms);
                    return;
                }
                StartTribute(map, faction, allWomen, worker, parms);
            };
            tributeAll.resolveTree = true;
            root.options.Add(tributeAll);

            DiaOption fight = new DiaOption("맞서싸우기");
            fight.action = delegate
            {
                showingChoice = false;
                ReplayRaid(worker, parms);
            };
            fight.resolveTree = true;
            root.options.Add(fight);

            Find.WindowStack.Add(new Dialog_NodeTree(root, true, false, "특별한 제안"));
        }

        public static void StartTribute(Map map, Faction faction, List<Pawn> women,
            IncidentWorker_RaidEnemy worker, IncidentParms parms)
        {
            if (map == null || women == null || women.Count == 0)
            {
                Messages.Message("보낼 여성이 없습니다.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            // Hostiles at least equal to women count.
            int hostileCount = Math.Max(Rand.RangeInclusive(3, 4), women.Count);
            AREEventRecord rec = Find.World.GetComponent<WorldComponent_AREEventController>()?.StartPocketEvent(
                AREEventKind.TributeParley, map, women, faction, durationHours: 6, eventPawnCount: hostileCount);
            if (rec == null)
            {
                Messages.Message("이벤트 방을 열지 못했습니다. 습격이 진행됩니다.", MessageTypeDefOf.ThreatBig, false);
                if (worker != null && parms != null) ReplayRaid(worker, parms);
                return;
            }
            // Women: 스스로 엎드림 7 hours
            const int submitTicks = 7 * 2500;
            foreach (Pawn w in women)
            {
                if (w == null || w.Dead || w.health == null) continue;
                try
                {
                    HediffDef sub = DefDatabase<HediffDef>.GetNamedSilentFail("Hediff_Submitting");
                    if (sub == null) continue;
                    Hediff existing = w.health.hediffSet.GetFirstHediffOfDef(sub);
                    if (existing != null) w.health.RemoveHediff(existing);
                    Hediff h = HediffMaker.MakeHediff(sub, w);
                    w.health.AddHediff(h);
                    HediffComp_Disappears comp = h.TryGetComp<HediffComp_Disappears>();
                    if (comp != null) comp.ticksToDisappear = submitTicks;
                }
                catch (Exception ex)
                {
                    Log.Warning("[POL] Submit apply failed: " + ex.Message);
                }
            }
            // Colony males: masturbation addiction ~6h, rooted near walls
            POLEventSexBehavior.BringWatchingMales(rec, map);
        }

        public static void ReplayRaidPublic(IncidentWorker_RaidEnemy worker, IncidentParms parms) => ReplayRaid(worker, parms);

        private static void ReplayRaid(IncidentWorker_RaidEnemy worker, IncidentParms parms)
        {
            replayingOriginal = true;
            try
            {
                if (worker != null)
                    worker.TryExecute(parms);
            }
            finally { replayingOriginal = false; showingChoice = false; }
        }

        public static void ExecuteStandardRaid(IncidentWorker_RaidEnemy worker, IncidentParms parms)
        {
            if (worker != null) ReplayRaid(worker, parms);
        }
    }

    public class IncidentWorker_HumanoidAbduction : IncidentWorker
    {
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            Faction faction = ResolveHostileFaction(parms.faction);
            if (map == null || faction == null) { Log.Warning("[POL] B raid aborted: map or hostile faction missing."); return false; }
            SpawnInfiltrators(map, faction, Rand.RangeInclusive(2, 3), insects: false);
            Log.Message("[POL] B abduction raid spawned.");
            Messages.Message("은밀한 발걸음이 느껴집니다...  대비하거나 가만히 지켜보는 것도 나쁘지않겠죠.", MessageTypeDefOf.ThreatSmall);
            return true;
        }

        internal static Faction ResolveHostileFaction(Faction requested)
        {
            if (requested != null && requested.def.humanlikeFaction && requested.HostileTo(Faction.OfPlayer))
                return requested;
            return Find.FactionManager.AllFactionsListForReading
                .Where(f => f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer))
                .RandomElementWithFallback();
        }

        internal static void SpawnInfiltrators(Map map, Faction faction, int count, bool insects,
            IntVec3? emergence = null, bool concealed = true)
        {
            HediffDef cloak = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_Invisibility");
            var intruders = new List<Pawn>();
            // Insect faction.RandomPawnKind() can return null: the log showed the incident
            // announcing a count while no pawn was generated. Use vanilla insect kinds directly.
            List<Pawn> targets = AREPawnUtility.EligibleAdultWomen(map).InRandomOrder().ToList();
            WorldComponent_AREEventController eventController = Find.World?.GetComponent<WorldComponent_AREEventController>();
            int captureGroupId = targets.Count > 0 ? eventController?.CreateCaptureGroupId() ?? 0 : 0;
            PawnKindDef[] insectKinds = insects
                ? new[] { "Megaspider", "Spelopede", "Megascarab" }
                    .Select(name => DefDatabase<PawnKindDef>.GetNamedSilentFail(name))
                    .Where(kind => kind != null).ToArray()
                : Array.Empty<PawnKindDef>();
            for (int i = 0; i < count; i++)
            {
                PawnKindDef kind = insects
                    ? (insectKinds.Length == 0 ? null : insectKinds[i % insectKinds.Length])
                    : faction.RandomPawnKind();
                if (kind == null)
                {
                    Log.Error("[POL] " + (insects ? "C" : "B") + " could not resolve a pawn kind; no pawn was spawned.");
                    continue;
                }
                Pawn intruder = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                    fixedBiologicalAge: 20f, fixedGender: insects ? (Gender?)null : Gender.Male, forceNoGear: true));
                if (intruder == null)
                {
                    Log.Error("[POL] " + (insects ? "C" : "B") + " pawn generation returned null for " + kind.defName + ".");
                    continue;
                }
                IntVec3 spawnCell = emergence ?? CellFinder.RandomEdgeCell(map);
                IntVec3 validCell = CellFinder.RandomSpawnCellForPawnNear(spawnCell, map, insects ? 2 : 3);
                if (!validCell.IsValid)
                {
                    Log.Error("[POL] " + (insects ? "C" : "B") + " found no valid spawn cell near " + spawnCell + ".");
                    intruder.Destroy();
                    continue;
                }
                GenSpawn.Spawn(intruder, validCell, map);
                if (concealed && cloak != null) intruder.health.AddHediff(cloak);
                if (!insects)
                {
                    HediffDef trapImmunity = DefDatabase<HediffDef>.GetNamedSilentFail("POL_TrapIgnore");
                    if (trapImmunity != null) intruder.health.AddHediff(trapImmunity);
                }
                if (insects)
                {
                    HediffDef speed = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_InsectBurstSpeed");
                    if (speed != null) intruder.health.AddHediff(speed);
                }
                intruders.Add(intruder);
                Log.Message("[POL] Spawned " + (insects ? "insect " + kind.defName : "human intruder") + " " + intruder.LabelShort
                    + " at " + intruder.Position + "; spawned=" + intruder.Spawned + "; concealed=" + (concealed && cloak != null) + ".");
            }

            // Register every infiltrator as a kidnapper for door/no-retaliation patches,
            // even before a specific target is bound.
            foreach (Pawn intruder in intruders)
                eventController?.RegisterCaptureGroup(intruder, captureGroupId);

            int assigned = 0;
            for (int i = 0; i < Math.Min(targets.Count, intruders.Count); i++)
            {
                Pawn kidnapper = intruders[i];
                Pawn target = targets[i];
                if (AREDefOf.ARE_CapturePawn == null)
                {
                    Log.Error("[POL] Capture job def ARE_CapturePawn is missing; no capture job assigned.");
                    break;
                }
                // Sedation is applied only on contact in JobDriver_ARECapturePawn (not at event start).
                Job job = JobMaker.MakeJob(AREDefOf.ARE_CapturePawn, target);
                job.count = 1;
                job.targetB = emergence ?? CellFinder.RandomEdgeCell(map);
                job.playerForced = true;
                job.ignoreForbidden = true;
                job.collideWithPawns = false;
                eventController?.RegisterCaptureGroup(kidnapper, captureGroupId);
                eventController?.RegisterCaptureTarget(kidnapper, target);
                // Clear any fight duty so AI cannot pivot to combat.
                if (kidnapper.mindState != null)
                    kidnapper.mindState.duty = null;
                kidnapper.jobs?.StopAll(false);
                kidnapper.jobs.StartJob(job, JobCondition.InterruptForced);
                if (!CaptureJobUtility.IsKidnapping(kidnapper))
                {
                    Log.Error("[POL] " + (insects ? "C" : "B") + " capture job did not start for " + kidnapper.LabelShort + ".");
                    continue;
                }
                assigned++;
                Log.Message("[POL] " + (insects ? "C" : "B") + " kidnapper assigned target " + target.LabelShort
                    + " in capture group " + captureGroupId + " (no-retaliate, free doors).");
            }
            // Remaining kidnappers without exclusive targets still chase a human colony woman.
            for (int i = assigned; i < intruders.Count; i++)
            {
                Pawn kidnapper = intruders[i];
                if (kidnapper == null || targets.Count == 0 || AREDefOf.ARE_CapturePawn == null) break;
                Pawn target = targets[i % targets.Count];
                Job job = JobMaker.MakeJob(AREDefOf.ARE_CapturePawn, target);
                job.count = 1;
                job.targetB = emergence ?? CellFinder.RandomEdgeCell(map);
                job.playerForced = true;
                job.ignoreForbidden = true;
                job.collideWithPawns = false;
                eventController?.RegisterCaptureGroup(kidnapper, captureGroupId);
                eventController?.RegisterCaptureTarget(kidnapper, target);
                if (kidnapper.mindState != null) kidnapper.mindState.duty = null;
                kidnapper.jobs?.StopAll(false);
                kidnapper.jobs.StartJob(job, JobCondition.InterruptForced);
                assigned++;
                Log.Message("[POL] Extra kidnapper " + kidnapper.LabelShort + " also pursues " + target.LabelShort + ".");
            }
            if (targets.Count == 0) Log.Warning("[POL] No eligible adult human women for abduction.");
            Log.Message("[POL] " + (insects ? "C" : "B") + " result: spawned=" + intruders.Count + ", eligibleTargets=" + targets.Count
                + ", captureJobs=" + assigned + ", captureGroup=" + captureGroupId + ".");
        }
    }

    public class IncidentWorker_InsectAbduction : IncidentWorker
    {
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            parms.points = parms.points <= 0f ? 200f : Math.Min(parms.points, 200f);
            Map map = parms.target as Map;
            if (map == null || Faction.OfInsects == null) return false;
            int targetCount = AREPawnUtility.EligibleAdultWomen(map).Count;
            int count = targetCount > 0 ? Math.Min(Rand.RangeInclusive(2, 3), targetCount) : 2;
            IncidentWorker_HumanoidAbduction.SpawnInfiltrators(map, Faction.OfInsects, count,
                insects: true, concealed: false);
            if (targetCount == 0)
            {
                int adultFemaleCount = map.mapPawns.AllPawnsSpawned.Count(p => !p.Dead
                    && AREPawnUtility.IsAdult(p) && p.gender == Gender.Female);
                Log.Warning("[POL] C insects spawned visibly, but there are no eligible adult women to assign as targets. Adult female pawns on map=" + adultFemaleCount + ".");
            }
            Log.Message("[POL] C incident requested " + count + " visible insects; eligible targets=" + targetCount + ".");
            Messages.Message(targetCount > 0
                ? "바스락 거리는 곤충의 소리가 들려옵니다... 대비하거나 가만히 지켜보는 것도 나쁘지않겠죠."
                : "곤충이 나타났지만 납치 가능한 13세 이상 여성 정착민이 없습니다.",
                targetCount > 0 ? MessageTypeDefOf.ThreatSmall : MessageTypeDefOf.RejectInput, false);
            return true;
        }
    }

    /// <summary>
    /// Random choice event: a random adult female colonist is drawn toward a sweet, sticky buzzing smell.
    /// - Snap her out of it → fire NurseryFly_Raid if that mod is present (otherwise soft no-op).
    /// - Let her follow → immediate pocket-map abduction with 3 NurseryFly (or insect fallback), 6h, insect cavern.
    /// Soft dependency on NurseryFly (packageId bep.rjwaddon.nurseryfly).
    /// </summary>
    public class IncidentWorker_NurseryFlyLure : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null) return false;
            return AREPawnUtility.EligibleAdultWomen(map).Count > 0;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null) return false;

            List<Pawn> eligible = AREPawnUtility.EligibleAdultWomen(map);
            if (eligible.Count == 0)
            {
                Log.Warning("[POL] NurseryFly lure: no eligible adult women.");
                return false;
            }

            Pawn target = eligible.RandomElement();
            string body =
                "갑자기 어디선가 불쾌하게 윙윙거리며 끈적거리는 달콤한 냄새가 흐르는걸 느낍니다.\n\n" +
                target.LabelShort + "가 이를 따라가고자합니다.";

            DiaNode root = new DiaNode(body);

            DiaOption snapOut = new DiaOption("정신을 차리게한다.");
            snapOut.action = delegate
            {
                TryFireNurseryFlyRaid(map);
            };
            snapOut.resolveTree = true;
            root.options.Add(snapOut);

            DiaOption follow = new DiaOption("따라가게 둔다.");
            follow.action = delegate
            {
                StartNurseryFlyAbduction(map, target);
            };
            follow.resolveTree = true;
            root.options.Add(follow);

            Find.WindowStack.Add(new Dialog_NodeTree(root, true, false, "달콤한 냄새"));
            Log.Message("[POL] NurseryFly lure choice shown for " + target.LabelShort + ".");
            return true;
        }

        private static void TryFireNurseryFlyRaid(Map map)
        {
            IncidentDef raid = DefDatabase<IncidentDef>.GetNamedSilentFail("NurseryFly_Raid");
            if (raid == null)
            {
                Messages.Message(
                    "달콤한 냄새가 이내 사라집니다... (NurseryFly 모드가 없어 습격이 발생하지 않았습니다.)",
                    MessageTypeDefOf.NeutralEvent, false);
                Log.Message("[POL] NurseryFly_Raid incident not found; snap-out is a soft no-op.");
                return;
            }

            try
            {
                IncidentParms raidParms = StorytellerUtility.DefaultParmsNow(raid.category, map);
                raidParms.target = map;
                if (raid.Worker.TryExecute(raidParms))
                {
                    Messages.Message(
                        "정신을 차리게 하자 윙윙거리는 소리가 정착지 쪽으로 몰려옵니다!",
                        MessageTypeDefOf.ThreatBig, false);
                    Log.Message("[POL] NurseryFly_Raid fired after snap-out choice.");
                }
                else
                {
                    Messages.Message(
                        "정신을 차리게 했지만 당장 눈에 띄는 위협은 없습니다.",
                        MessageTypeDefOf.NeutralEvent, false);
                    Log.Warning("[POL] NurseryFly_Raid TryExecute returned false.");
                }
            }
            catch (Exception ex)
            {
                Log.Error("[POL] Failed to fire NurseryFly_Raid: " + ex);
                Messages.Message(
                    "달콤한 냄새가 이내 사라집니다...",
                    MessageTypeDefOf.NeutralEvent, false);
            }
        }

        private static void StartNurseryFlyAbduction(Map map, Pawn target)
        {
            if (target == null || target.Dead || !target.Spawned || target.Map != map)
            {
                Messages.Message("이미 따라갈 수 없는 상태입니다.", MessageTypeDefOf.RejectInput, false);
                return;
            }

            Faction faction = Faction.OfInsects;
            // Immediate kidnap into insect-style cavern with 3 NurseryFly (or insect fallback). 6 in-game hours.
            Find.World.GetComponent<WorldComponent_AREEventController>()?.StartPocketEvent(
                AREEventKind.NurseryFlyAbduction,
                map,
                new List<Pawn> { target },
                faction,
                durationHours: 6,
                eventPawnCount: 2,
                insects: true);

            Messages.Message(
                "끔찍한 외형의 파리들의 소굴에 도달했습니다 ! 어떤 일을 당할지 상상하기도 싫군요.",
                MessageTypeDefOf.ThreatSmall, false);
            Log.Message("[POL] NurseryFly abduction started for " + target.LabelShort + ".");
        }
    }

    public class IncidentWorker_UnwelcomeGuests : IncidentWorker_VisitorGroup
    {
        public static void SpawnGuests(Map map, Faction sourceFaction = null)
        {
            if (map == null) return;
            Faction faction = sourceFaction != null && sourceFaction.def.humanlikeFaction
                ? sourceFaction
                : Find.FactionManager.AllFactionsListForReading
                    .Where(f => f != Faction.OfPlayer && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer))
                    .RandomElementWithFallback();
            if (faction == null) { Log.Warning("[POL] D aborted: no hostile humanlike faction available."); Messages.Message("방문자를 보낼 적대 인간 팩션이 없습니다.", MessageTypeDefOf.RejectInput, false); return; }
            var guests = new List<Pawn>();
            for (int i = 0; i < 3; i++)
            {
                PawnKindDef kind = faction.RandomPawnKind();
                if (kind == null) continue;
                Pawn guest = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                    fixedBiologicalAge: 20f, fixedGender: Gender.Male, forceNoGear: true));
                if (guest == null) continue;
                GenSpawn.Spawn(guest, CellFinder.RandomEdgeCell(map), map);
                HediffDef passive = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_PassiveGuest");
                if (passive != null) guest.health.AddHediff(passive);
                HediffDef trapImmunity = DefDatabase<HediffDef>.GetNamedSilentFail("POL_TrapIgnore");
                if (trapImmunity != null) guest.health.AddHediff(trapImmunity);
                if (AREDefOf.ARE_GuestStay != null)
                {
                    IntVec3 destination = CellFinder.RandomSpawnCellForPawnNear(map.Center, map, 10);
                    guest.jobs.StartJob(JobMaker.MakeJob(AREDefOf.ARE_GuestStay, destination), JobCondition.InterruptForced);
                }
                guests.Add(guest);
            }
            Find.World.GetComponent<WorldComponent_AREEventController>()?.RegisterGuests(map, guests, faction, 20);
            Log.Message("[POL] D spawned " + guests.Count + " guests from " + faction.Name + ".");
            Messages.Message("습격대신 원치않은 손님들이 방문했습니다... 이 손님들이 하고싶은대로 두지않으면 다시끔 정착지에 습격이 올 것 입니다.", MessageTypeDefOf.NeutralEvent);
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null) return false;
            SpawnGuests(map, parms.faction);
            return true;
        }
    }

    public class IncidentWorker_TributeRaid : IncidentWorker_RaidEnemy { }

    [HarmonyPatch]
    internal static class Patch_InfiltratorsPassDoors
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
            typeof(TraverseParms).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Where(m => m.Name == "For" && m.GetParameters().Length > 0
                    && m.GetParameters()[0].ParameterType == typeof(Pawn));

        private static void Postfix(Pawn pawn, ref TraverseParms __result)
        {
            HediffDef cloak = DefDatabase<HediffDef>.GetNamedSilentFail("ARE_Invisibility");
            // B/C kidnappers path through colony doors freely (open, do not bash).
            if (CaptureJobUtility.IsKidnapping(pawn)
                || (cloak != null && pawn?.health?.hediffSet?.HasHediff(cloak) == true))
            {
                __result.mode = TraverseMode.PassDoors;
                try
                {
                    // Prefer opening over bashing when the runtime exposes these flags.
                    var t = __result.GetType();
                    var fOpen = t.GetField("canOpenDoors");
                    if (fOpen != null) fOpen.SetValue(__result, true);
                    var fBash = t.GetField("canBashDoors");
                    if (fBash != null) fBash.SetValue(__result, false);
                    var fAlways = t.GetField("alwaysUseAvoidGrid");
                    // leave avoid grid alone
                }
                catch { /* struct field may be readonly in some builds */ }
            }
        }
    }

    // PassDoors enables path planning through doors; this also grants these active
    // kidnappers permission to open doors that would otherwise reject their faction.
    [HarmonyPatch(typeof(Building_Door), nameof(Building_Door.PawnCanOpen))]
    internal static class Patch_CaptorCanOpenAnyDoor
    {
        private static void Postfix(Pawn p, ref bool __result)
        {
            if (CaptureJobUtility.IsKidnapping(p)) __result = true;
        }
    }

    [HarmonyPatch(typeof(GenHostility), nameof(GenHostility.HostileTo), new[] { typeof(Thing), typeof(Thing) })]
    internal static class Patch_PassiveGuestThingHostility
    {
        private static void Postfix(Thing a, Thing b, ref bool __result)
        {
            if (IsPassiveGuest(a) || IsPassiveGuest(b)) __result = false;
        }

        private static bool IsPassiveGuest(Thing thing) => thing is Pawn pawn
            && pawn.health?.hediffSet?.HasHediff(DefDatabase<HediffDef>.GetNamedSilentFail("ARE_PassiveGuest")) == true;
    }

    [HarmonyPatch(typeof(GenHostility), nameof(GenHostility.HostileTo), new[] { typeof(Thing), typeof(Faction) })]
    internal static class Patch_PassiveGuestFactionHostility
    {
        private static void Postfix(Thing t, Faction fac, ref bool __result)
        {
            if (t is Pawn pawn && pawn.health?.hediffSet?.HasHediff(
                DefDatabase<HediffDef>.GetNamedSilentFail("ARE_PassiveGuest")) == true)
                __result = false;
        }
    }

    /// <summary>
    /// True while this pawn is an active Humanoidraid/InsectIncursion kidnapper.
    /// Uses the current capture job OR lingering capture-group registration so brief
    /// job gaps (stagger, door wait) do not re-enable combat AI.
    /// </summary>
    internal static class CaptureJobUtility
    {
        public static bool IsKidnapping(Pawn pawn)
        {
            if (pawn == null || pawn.Dead) return false;
            if (pawn.CurJobDef != null
                && (pawn.CurJobDef == AREDefOf.ARE_CapturePawn
                    || pawn.CurJobDef.defName == "ARE_CapturePawn"))
                return true;
            try
            {
                WorldComponent_AREEventController ctrl = Find.World?.GetComponent<WorldComponent_AREEventController>();
                if (ctrl != null && ctrl.GetCaptureGroupId(pawn) > 0)
                    return true;
            }
            catch { /* world not ready */ }
            return false;
        }
    }

    // Capturers never start a melee/ranged attack while kidnapping.
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.TryStartAttack))]
    internal static class Patch_CaptorNoCounterattack
    {
        private static bool Prefix(Pawn __instance, LocalTargetInfo targ, ref bool __result)
        {
            if (!CaptureJobUtility.IsKidnapping(__instance)) return true;
            __result = false;
            return false;
        }
    }

    // Also block the low-level melee verb path (TryStartAttack alone is not always hit).
    [HarmonyPatch(typeof(Pawn_MeleeVerbs), nameof(Pawn_MeleeVerbs.TryMeleeAttack))]
    internal static class Patch_CaptorNoMeleeAttack
    {
        private static bool Prefix(Pawn ___pawn, ref bool __result)
        {
            if (!CaptureJobUtility.IsKidnapping(___pawn)) return true;
            __result = false;
            return false;
        }
    }

    // Block combat AI while kidnapping.
    [HarmonyPatch]
    internal static class Patch_CaptorNoCombatJobs
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var t in new[] { typeof(JobGiver_AIFightEnemy), typeof(JobGiver_AIDefendSelf), typeof(JobGiver_AIDefendPawn) })
            {
                var m = t.GetMethod("TryGiveJob", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (m != null) yield return m;
            }
            // Any other AI fight-ish job givers by name.
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                System.Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                {
                    if (t == null || t.Name == null) continue;
                    if (t.Name.IndexOf("JobGiver_AIFight", System.StringComparison.Ordinal) < 0
                        && t.Name.IndexOf("JobGiver_AIDefend", System.StringComparison.Ordinal) < 0
                        && t.Name != "JobGiver_AITrashBuildingsDistant"
                        && t.Name != "JobGiver_AITrashColonyClose")
                        continue;
                    var m = t.GetMethod("TryGiveJob", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    if (m != null) yield return m;
                }
            }
        }

        private static bool Prefix(Pawn pawn, ref Job __result)
        {
            if (!CaptureJobUtility.IsKidnapping(pawn)) return true;
            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow))]
    internal static class Patch_POLDisableSpecialIncidents
    {
        private static void Postfix(IncidentWorker __instance, ref bool __result)
        {
            if (POLSettingsUtility.IsDisabled(__instance?.def?.defName)) __result = false;
        }
    }

    [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
    internal static class Patch_POLBlockDisabledIncidentExecution
    {
        private static bool Prefix(IncidentWorker __instance, ref bool __result)
        {
            if (!POLSettingsUtility.IsDisabled(__instance?.def?.defName)) return true;
            __result = false;
            Log.Message("[POL] Blocked disabled incident " + __instance.def.defName + ".");
            return false;
        }
    }

    [HarmonyPatch]
    internal static class Patch_POLDisableQuestScripts
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
            typeof(QuestScriptDef).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance).Where(method => method.Name == "CanRun");

        private static bool Prefix(QuestScriptDef __instance, ref bool __result)
        {
            if (!POLSettingsUtility.IsDisabled(__instance?.defName)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch]
    internal static class Patch_POLBlockDisabledQuestGeneration
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
            typeof(QuestUtility).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Static).Where(method => method.Name == "GenerateQuestAndMakeAvailable"
                    && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(QuestScriptDef)));

        private static bool Prefix(object[] __args, ref Quest __result)
        {
            QuestScriptDef questDef = __args.OfType<QuestScriptDef>().FirstOrDefault();
            if (!POLSettingsUtility.IsDisabled(questDef?.defName)) return true;
            __result = null;
            Log.Message("[POL] Blocked disabled quest " + questDef.defName + ".");
            return false;
        }
    }

    [HarmonyPatch]
    internal static class Patch_POLTrapImmunity
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
            typeof(Building_Trap).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance).Where(method => method.Name == "CheckSpring");

        private static bool Prefix(Pawn p)
        {
            HediffDef ignoreTraps = DefDatabase<HediffDef>.GetNamedSilentFail("POL_TrapIgnore");
            return p?.health?.hediffSet?.HasHediff(ignoreTraps) != true;
        }
    }




    // GuestHeavyBottom (and other POL event maps): do not tank faction goodwill from RJW rape of colonists.
    [HarmonyPatch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith))]
    internal static class Patch_POLBlockEventGoodwillLoss
    {
        private static bool Prefix(Faction __instance, Faction other, int goodwillChange, ref bool __result)
        {
            if (goodwillChange >= 0) return true;
            Faction player = Faction.OfPlayer;
            if (__instance != player && other != player) return true;
            var ctrl = Find.World?.GetComponent<WorldComponent_AREEventController>();
            if (ctrl == null) return true;
            // During any active POL event involving these factions, suppress negative goodwill.
            // (Guest heavy-bottom rape was reducing Ancients/guest relation.)
            if (ctrl.HasActiveEventBlockingGoodwill())
            {
                __result = false;
                return false;
            }
            return true;
        }
    }
}



