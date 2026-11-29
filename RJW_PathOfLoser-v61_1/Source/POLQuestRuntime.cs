using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

namespace AnomalyRescueEvents
{
    public sealed class POLQuestBinding : IExposable
    {
        public int questId;
        public Pawn target;
        public Map originMap;
        public AREEventKind kind;
        public bool accepted;
        public int acceptedTick;
        public int absentSinceTick;
        public int shuttleLaunchTick;
        public bool eventStarted;
        public bool waitingForReturn;
        public Thing outboundShuttle;
        public bool shuttleDeparturePending;
        public bool targetBoarded;
        public void ExposeData()
        {
            Scribe_Values.Look(ref questId, "questId");
            Scribe_References.Look(ref target, "target");
            Scribe_References.Look(ref originMap, "originMap");
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref accepted, "accepted");
            Scribe_Values.Look(ref acceptedTick, "acceptedTick");
            Scribe_Values.Look(ref absentSinceTick, "absentSinceTick");
            Scribe_Values.Look(ref shuttleLaunchTick, "shuttleLaunchTick");
            Scribe_Values.Look(ref eventStarted, "eventStarted");
            Scribe_Values.Look(ref waitingForReturn, "waitingForReturn");
            Scribe_References.Look(ref outboundShuttle, "outboundShuttle");
            Scribe_Values.Look(ref shuttleDeparturePending, "shuttleDeparturePending");
            Scribe_Values.Look(ref targetBoarded, "targetBoarded");
        }
    }

    public sealed class WorldComponent_POLQuestRuntime : WorldComponent
    {
        private List<POLQuestBinding> bindings = new List<POLQuestBinding>();
        private List<int> approachedGuestIds = new List<int>();
        private int nextNobleOfferTick = 2500;
        private bool nextNobleIsB;

        public WorldComponent_POLQuestRuntime(World world) : base(world) { }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref bindings, "POL_questBindings", LookMode.Deep);
            Scribe_Collections.Look(ref approachedGuestIds, "POL_approachedGuestIds", LookMode.Value);
            Scribe_Values.Look(ref nextNobleOfferTick, "POL_nextNobleOfferTick", 2500);
            Scribe_Values.Look(ref nextNobleIsB, "POL_nextNobleIsB", false);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                bindings ??= new List<POLQuestBinding>();
                approachedGuestIds ??= new List<int>();
            }
        }

        public override void WorldComponentTick()
        {
            base.WorldComponentTick();
            if (Find.TickManager.TicksGame % 60 != 0) return;
            RemoveExpiredBindings();
            CheckGuestApproachQuests();
            CheckNobleQuestOffers();
            CheckNobleShuttleDepartures();
            CheckNobleReturnArrivals();
        }

        private void CheckGuestApproachQuests()
        {
            HediffDef marker = DefDatabase<HediffDef>.GetNamedSilentFail("POL_HeavyBottomGuest");
            QuestScriptDef questDef = DefDatabase<QuestScriptDef>.GetNamedSilentFail("POL_guestheavybottom_Offer");
            if (marker == null || questDef == null) return;
            foreach (Map map in Find.Maps)
            {
                foreach (Pawn guest in map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && p.health?.hediffSet?.HasHediff(marker) == true).ToList())
                {
                    if (approachedGuestIds.Contains(guest.thingIDNumber)) continue;
                    if (!map.mapPawns.FreeColonists.Any(p => p.gender == Gender.Female && p.ageTracker?.AgeBiologicalYearsFloat >= 13f)) continue;
                    bool approached = map.mapPawns.FreeColonists.Any(p => p.Position.DistanceToSquared(guest.Position) <= 25);
                    if (!approached) continue;
                    Quest quest = QuestUtility.GenerateQuestAndMakeAvailable(questDef, StorytellerUtility.DefaultThreatPointsNow(map));
                    if (quest == null) continue;
                    bindings.Add(new POLQuestBinding { questId = QuestId(quest), target = guest, originMap = map, kind = AREEventKind.GuestHeavyBottom });
                    approachedGuestIds.Add(guest.thingIDNumber);
                    Messages.Message("낯선 상단원이 가까이 다가왔습니다. 퀘스트 탭에서 2시간 안에 제안에 답할 수 있습니다.", MessageTypeDefOf.NeutralEvent);
                    Log.Message("[POL] Guest interaction quest offered; guest=" + guest.LabelShort + ", quest=" + QuestId(quest));
                }
            }
        }

        private void CheckNobleQuestOffers()
        {
            int now = Find.TickManager.TicksGame;
            if (now < nextNobleOfferTick) return;
            nextNobleOfferTick = now + 180000; // check at most once every three days
            if (bindings.Any(b => b != null && (b.kind == AREEventKind.SuspiciousNobleA || b.kind == AREEventKind.SuspiciousNobleB))) return;
            if (!Rand.Chance(0.10f)) return; // occasional offer, averaging roughly one per month
            if (nextNobleIsB && AnomalyRescueEventsMod.SettingsData?.enableSpecialTasteEvents == false)
            {
                nextNobleIsB = false;
                return;
            }
            Map map = Find.Maps.FirstOrDefault(m => m.mapPawns.FreeColonists.Any(POLNewEvents.IsEligibleNoblePawn));
            if (map == null) return;
            bool bEvent = nextNobleIsB && AnomalyRescueEventsMod.SettingsData?.enableSpecialTasteEvents != false;
            nextNobleIsB = !nextNobleIsB;
            Pawn target = map.mapPawns.FreeColonists.Where(POLNewEvents.IsEligibleNoblePawn).RandomElementWithFallback();
            if (target == null) return;
            string defName = bEvent ? "POL_BInvitationSuspiciousNoble" : "POL_AInvitationSuspiciousNoble";
            QuestScriptDef def = DefDatabase<QuestScriptDef>.GetNamedSilentFail(defName);
            if (def == null) { Log.Warning("[POL] Noble quest script missing: " + defName); return; }
            Slate slate = new Slate();
            slate.Set<Map>("map", map, false);
            slate.Set<Pawn>("POLTargetPawn", target, false);
            Quest quest = QuestUtility.GenerateQuestAndMakeAvailable(def, slate);
            if (quest == null) return;
            bindings.Add(new POLQuestBinding { questId = QuestId(quest), target = target, originMap = map,
                kind = bEvent ? AREEventKind.SuspiciousNobleB : AREEventKind.SuspiciousNobleA });
            HediffDef targetMarker = DefDatabase<HediffDef>.GetNamedSilentFail("POL_NobleShuttleTarget");
            if (targetMarker != null && !target.health.hediffSet.HasHediff(targetMarker)) target.health.AddHediff(targetMarker);
            Messages.Message("제국 귀족의 비공개 초대가 도착했습니다. 퀘스트 탭에서 24시간 안에 확인할 수 있습니다.", MessageTypeDefOf.NeutralEvent);
            Log.Message("[POL] Noble invitation quest offered: " + defName + " pawn=" + target.LabelShort + " quest=" + QuestId(quest));
        }

        private void RemoveExpiredBindings()
        {
            HashSet<int> present = new HashSet<int>(Find.QuestManager.QuestsListForReading
                .Concat(Find.QuestManager.ActiveQuestsListForReading).Select(QuestId));
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                POLQuestBinding binding = bindings[i];
                if (binding != null && (binding.eventStarted || binding.waitingForReturn)) continue;
                if (binding == null || !present.Contains(binding.questId))
                {
                    RemoveNobleTargetMarker(binding?.target);
                    bindings.RemoveAt(i);
                }
            }
        }

        public void NotifyQuestAccepted(Quest quest)
        {
            int id = QuestId(quest);
            POLQuestBinding binding = bindings.FirstOrDefault(b => b != null && b.questId == id);
            if (binding == null || binding.target == null) return;
            RemoveInvitationShuttleCleanupPart(quest);
            binding.accepted = true;
            binding.acceptedTick = Find.TickManager.TicksGame;
            if (binding.kind == AREEventKind.GuestHeavyBottom)
            {
                Map map = binding.originMap;
                List<Pawn> women = map?.mapPawns?.FreeColonists
                    .Where(p => p != null && !p.Dead && p.gender == Gender.Female
                        && p.ageTracker != null && p.ageTracker.AgeBiologicalYearsFloat >= 13f)
                    .ToList() ?? new List<Pawn>();
                if (women.Count == 0) { quest.End(QuestEndOutcome.Fail, true, true); return; }

                DiaNode node = new DiaNode("누구를 보낼까요?");
                foreach (Pawn woman in women)
                {
                    Pawn chosen = woman;
                    Faction fac = binding.target.Faction;
                    int questId = id;
                    POLQuestBinding bindRef = binding;
                    DiaOption pick = new DiaOption(chosen.LabelShort + " 보내기");
                    pick.action = delegate
                    {
                        AREEventRecord record = Find.World.GetComponent<WorldComponent_AREEventController>()?.StartPocketEvent(
                            AREEventKind.GuestHeavyBottom, map, new[] { chosen }, fac,
                            durationHours: 3, eventPawnCount: 2, sourceQuestId: questId);
                        if (record == null)
                            quest.End(QuestEndOutcome.Fail, true, true);
                        bindings.Remove(bindRef);
                    };
                    pick.resolveTree = true;
                    node.options.Add(pick);
                }
                DiaOption cancel = new DiaOption("취소");
                cancel.action = delegate { quest.End(QuestEndOutcome.Fail, true, true); bindings.Remove(binding); };
                cancel.resolveTree = true;
                node.options.Add(cancel);
                Find.WindowStack.Add(new Dialog_NodeTree(node, true, false, "낯선 상단원"));
                return; // wait for player choice
            }
            Log.Message("[POL] Accepted POL quest " + id + " kind=" + binding.kind + ".");
        }

        public void RegisterGeneratedNobleQuest(Quest quest, Pawn target, QuestScriptDef def)
        {
            if (quest == null || target == null || def == null || target.Map == null) return;
            int id = QuestId(quest);
            bool bEvent = def.defName == "POL_BInvitationSuspiciousNoble";
            if (bEvent && AnomalyRescueEventsMod.SettingsData?.enableSpecialTasteEvents == false)
            {
                Log.Message("[POL] Rejected B noble quest generation (special taste events disabled).");
                try { if (quest != null) quest.End(QuestEndOutcome.InvalidPreAcceptance, false, false); } catch { }
                return;
            }
            POLQuestBinding binding = bindings.FirstOrDefault(b => b != null && b.questId == id);
            if (binding == null)
            {
                binding = new POLQuestBinding { questId = id };
                bindings.Add(binding);
            }
            binding.target = target;
            binding.originMap = target.Map;
            binding.kind = bEvent ? AREEventKind.SuspiciousNobleB : AREEventKind.SuspiciousNobleA;
            HediffDef targetMarker = DefDatabase<HediffDef>.GetNamedSilentFail("POL_NobleShuttleTarget");
            if (targetMarker != null && !target.health.hediffSet.HasHediff(targetMarker)) target.health.AddHediff(targetMarker);
        }

        private void CheckNobleReturnArrivals()
        {
            foreach (POLQuestBinding binding in bindings.Where(b => b != null && b.waitingForReturn
                && (b.kind == AREEventKind.SuspiciousNobleA || b.kind == AREEventKind.SuspiciousNobleB)).ToList())
            {
                Pawn pawn = binding.target;
                if (pawn == null || pawn.Dead || binding.originMap == null || binding.originMap.Disposed) continue;
                if (!pawn.Spawned || pawn.Map != binding.originMap) continue;
                Quest quest = Find.QuestManager.QuestsListForReading.Concat(Find.QuestManager.ActiveQuestsListForReading)
                    .FirstOrDefault(q => QuestId(q) == binding.questId);
                RemoveInvitationShuttleCleanupPart(quest);
                quest?.End(QuestEndOutcome.Success, true, true);
                RemoveNobleTargetMarker(pawn);
                binding.waitingForReturn = false;
                Log.Message("[POL] Noble invitation quest completed after return shuttle delivered " + pawn.LabelShort + ".");
                bindings.Remove(binding);
            }
        }

        public void NotifyNobleReturnShuttleDispatched(int questId)
        {
            POLQuestBinding binding = bindings.FirstOrDefault(b => b != null && b.questId == questId);
            if (binding != null) binding.waitingForReturn = true;
        }

        private static void RemoveInvitationShuttleCleanupPart(Quest quest)
        {
            if (quest == null) return;
            // A cleanup part added by an older/vanilla pickup helper can turn the already-used
            // shuttle into a second drop pod when this invitation quest completes.
            foreach (QuestPart_SendTransportShipAwayOnCleanup part in quest.PartsListForReading
                .OfType<QuestPart_SendTransportShipAwayOnCleanup>().ToList())
                quest.RemovePart(part);
        }

        public void NotifyInvitationShuttleLaunched(IEnumerable<Pawn> cargo, IEnumerable<Pawn> requiredPawns, Thing shuttle)
        {
            List<Pawn> shippedPawns = cargo?.Where(p => p != null).Distinct().ToList() ?? new List<Pawn>();
            List<Pawn> required = requiredPawns?.Where(p => p != null).Distinct().ToList() ?? new List<Pawn>();
            foreach (POLQuestBinding binding in bindings.Where(b => b != null && b.accepted
                && (b.kind == AREEventKind.SuspiciousNobleA || b.kind == AREEventKind.SuspiciousNobleB)
                && (required.Contains(b.target) || shippedPawns.Contains(b.target))).ToList())
            {
                Pawn pawn = binding.target;
                if (pawn == null || pawn.Dead) continue;
                binding.outboundShuttle = shuttle;
                binding.targetBoarded = shippedPawns.Contains(pawn);
                binding.shuttleDeparturePending = true;
                binding.absentSinceTick = 0;
                binding.shuttleLaunchTick = Find.TickManager.TicksGame;
                Log.Message("[POL] Invitation shuttle launched; waiting for map departure. quest=" + binding.questId
                    + ", pawnOnboard=" + binding.targetBoarded + ", shuttle=" + (shuttle?.ThingID ?? "null") + ".");
            }
        }

        private void CheckNobleShuttleDepartures()
        {
            foreach (POLQuestBinding binding in bindings.Where(b => b != null && b.shuttleDeparturePending).ToList())
            {
                Thing shuttle = binding.outboundShuttle;
                int now = Find.TickManager.TicksGame;
                if (shuttle != null && !shuttle.Destroyed && shuttle.Spawned)
                {
                    binding.absentSinceTick = 0;
                    continue;
                }
                if (binding.absentSinceTick == 0)
                {
                    binding.absentSinceTick = now;
                    continue;
                }
                // Shuttle despawn starts its departure animation. Keep the source map active
                // briefly so the shuttle is fully gone before switching to a pocket map.
                if (now - binding.absentSinceTick < 250) continue;
                binding.shuttleDeparturePending = false;
                binding.outboundShuttle = null;
                if (!binding.targetBoarded)
                {
                    Pawn target = binding.target;
                    RemoveNobleTargetMarker(target);
                    Quest failedQuest = Find.QuestManager.QuestsListForReading.Concat(Find.QuestManager.ActiveQuestsListForReading)
                        .FirstOrDefault(q => QuestId(q) == binding.questId);
                    RemoveInvitationShuttleCleanupPart(failedQuest);
                    failedQuest?.End(QuestEndOutcome.Fail, true, true);
                    bindings.Remove(binding);
                    Messages.Message("귀족 여성이 탑승하지 않아 셔틀이 떠났습니다. 초대 퀘스트가 실패했습니다.", MessageTypeDefOf.NegativeEvent);
                    Log.Message("[POL] Invitation shuttle left the map without its required pawn; quest=" + binding.questId + ".");
                    continue;
                }
                Pawn pawn = binding.target;
                if (pawn == null || pawn.Dead || binding.originMap == null || binding.originMap.Disposed) continue;
                try
                {
                    pawn.ParentHolder?.GetDirectlyHeldThings()?.Remove(pawn);
                    if (!pawn.Spawned)
                        GenSpawn.Spawn(pawn, CellFinder.RandomSpawnCellForPawnNear(binding.originMap.Center, binding.originMap, 8), binding.originMap);
                    int count = binding.kind == AREEventKind.SuspiciousNobleB ? 7 : 6;
                    AREEventRecord record = Find.World.GetComponent<WorldComponent_AREEventController>()?.StartPocketEvent(
                        binding.kind, binding.originMap, new[] { pawn }, Faction.OfAncients, 3, count, sourceQuestId: binding.questId);
                    if (record == null)
                    {
                        Find.QuestManager.QuestsListForReading.Concat(Find.QuestManager.ActiveQuestsListForReading)
                            .FirstOrDefault(q => QuestId(q) == binding.questId)?.End(QuestEndOutcome.Fail, true, true);
                        bindings.Remove(binding);
                    }
                    else
                    {
                        binding.eventStarted = true;
                        RemoveNobleTargetMarker(pawn);
                        Log.Message("[POL] Shuttle disappeared from the map; starting noble event " + binding.kind
                            + " for " + pawn.LabelShort + ", quest=" + binding.questId + ".");
                    }
                }
                catch (Exception e) { Log.Error("[POL] Failed to start invitation event after shuttle left the map: " + e); }
            }
        }

        private void RemoveNobleTargetMarker(Pawn pawn)
        {
            HediffDef marker = DefDatabase<HediffDef>.GetNamedSilentFail("POL_NobleShuttleTarget");
            Hediff hediff = marker == null ? null : pawn?.health?.hediffSet?.GetFirstHediffOfDef(marker);
            if (hediff != null) pawn.health.RemoveHediff(hediff);
        }

        private static int QuestId(Quest quest)
        {
            FieldInfo field = AccessTools.Field(typeof(Quest), "id");
            return quest == null || field == null ? -1 : (int)field.GetValue(quest);
        }
    }

    [HarmonyPatch(typeof(Quest), "Accept")]
    internal static class Patch_POLQuestAccepted
    {
        private static void Postfix(Quest __instance) => Find.World?.GetComponent<WorldComponent_POLQuestRuntime>()?.NotifyQuestAccepted(__instance);
    }

    [HarmonyPatch]
    internal static class Patch_POLNobleQuestGeneration
    {
        private static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(QuestUtility)).Where(method =>
                method.Name == "GenerateQuestAndMakeAvailable"
                && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(QuestScriptDef))
                && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(Slate)));
        }

        private static bool Prefix(object[] __args, ref Pawn __state)
        {
            QuestScriptDef def = __args.OfType<QuestScriptDef>().FirstOrDefault();
            if (def == null || (def.defName != "POL_AInvitationSuspiciousNoble" && def.defName != "POL_BInvitationSuspiciousNoble"))
                return true;
            Slate slate = __args.OfType<Slate>().FirstOrDefault();
            int slateIndex = Array.FindIndex(__args, arg => arg is Slate);
            if (slate == null)
            {
                slate = new Slate();
                if (slateIndex >= 0) __args[slateIndex] = slate;
            }
            Pawn target = slate.Get<Pawn>("POLTargetPawn");
            if (!POLNewEvents.IsEligibleNoblePawn(target))
                target = Find.Maps.SelectMany(map => map.mapPawns.FreeColonists)
                    .Where(POLNewEvents.IsEligibleNoblePawn).RandomElementWithFallback();
            if (target == null || target.Map == null) return false;
            slate.Set<Map>("map", target.Map, false);
            slate.Set<Pawn>("POLTargetPawn", target, false);
            __state = target;
            return true;
        }

        private static void Postfix(object[] __args, Quest __result, Pawn __state)
        {
            if (__result == null || __state == null) return;
            QuestScriptDef def = __args.OfType<QuestScriptDef>().FirstOrDefault();
            if (def == null || (def.defName != "POL_AInvitationSuspiciousNoble" && def.defName != "POL_BInvitationSuspiciousNoble")) return;
            Find.World?.GetComponent<WorldComponent_POLQuestRuntime>()?.RegisterGeneratedNobleQuest(__result, __state, def);
        }
    }

    [HarmonyPatch(typeof(CompShuttle), "IsAllowed")]
    internal static class Patch_POLShuttleTargetOnly
    {
        private static void Postfix(CompShuttle __instance, Thing t, ref bool __result)
        {
            HediffDef marker = DefDatabase<HediffDef>.GetNamedSilentFail("POL_NobleShuttleTarget");
            if (marker == null) return;
            Pawn requested = __instance.RequiredPawns?.FirstOrDefault(p => p?.health?.hediffSet?.HasHediff(marker) == true);
            if (requested != null && t is Pawn candidate && candidate != requested) __result = false;
        }
    }

    [HarmonyPatch(typeof(QuestNode_AddShipJob_Arrive), "AddJobVars")]
    internal static class Patch_POLInvitationBeaconLanding
    {
        private static void Postfix(ShipJob shipJob, Slate slate)
        {
            try
            {
                Pawn target = slate?.Get<Pawn>("POLTargetPawn");
                HediffDef marker = DefDatabase<HediffDef>.GetNamedSilentFail("POL_NobleShuttleTarget");
                if (target?.health?.hediffSet?.HasHediff(marker) != true || !(shipJob is ShipJob_Arrive arrival)) return;
                Map map = slate.Get<Map>("map") ?? target.Map;
                if (map == null) return;
                ShipLandingArea area = ShipLandingBeaconUtility.GetLandingZones(map)
                    .Where(zone => zone != null && zone.Active && zone.Clear)
                    .OrderBy(zone => zone.CenterCell.DistanceToSquared(target.Position))
                    .FirstOrDefault();
                if (area != null)
                    AccessTools.Field(typeof(ShipJob_Arrive), "cell")?.SetValue(arrival, area.CenterCell);
            }
            catch (Exception e) { Log.Warning("[POL] Could not select noble shuttle landing beacon: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(CompShuttle), "SendLaunchedSignals")]
    internal static class Patch_POLNobleShuttleLaunch
    {
        private sealed class LaunchState
        {
            public List<Pawn> cargo = new List<Pawn>();
            public List<Pawn> required = new List<Pawn>();
            public Thing shuttle;
        }

        private static void Prefix(CompShuttle __instance, out LaunchState __state)
        {
            __state = new LaunchState();
            try
            {
                __state.required = __instance.RequiredPawns?.Where(p => p != null).Distinct().ToList() ?? new List<Pawn>();
                __state.cargo = __instance.Transporter?.GetDirectlyHeldThings()?.OfType<Pawn>().Where(p => p != null).Distinct().ToList()
                    ?? new List<Pawn>();
                __state.shuttle = __instance.parent;
            }
            catch (Exception e) { Log.Warning("[POL] Could not inspect invitation shuttle before launch: " + e.Message); }
        }

        private static void Postfix(LaunchState __state)
        {
            if (__state == null || __state.required.Count == 0) return;
            Find.World?.GetComponent<WorldComponent_POLQuestRuntime>()?.NotifyInvitationShuttleLaunched(
                __state.cargo, __state.required, __state.shuttle);
        }
    }
}
