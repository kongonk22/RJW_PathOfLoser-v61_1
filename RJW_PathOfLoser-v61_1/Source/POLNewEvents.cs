using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;
using UnityEngine;

namespace AnomalyRescueEvents
{
    public class IncidentWorker_POLGuestHeavyBottom : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms) => parms.target is Map;
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null) return false;
            Pawn guest = POLNewEvents.MakeHeavyBottom(Faction.OfAncients ?? Faction.OfPlayer);
            if (guest == null) return false;
            GenSpawn.Spawn(guest, CellFinder.RandomEdgeCell(map), map);
            Messages.Message("상단에 수상쩍은 사람들이 끼여 들어온거 같습니다. 여성 정착민으로 다가간다면 무슨일이 생길까요 ?", MessageTypeDefOf.NeutralEvent);
            return true;
        }
    }

    public class IncidentWorker_POLInvitationA : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms) => parms.target is Map;
        protected override bool TryExecuteWorker(IncidentParms parms) => POLNewEvents.ShowNobleInvitation(parms.target as Map, false);
    }

    public class IncidentWorker_POLInvitationB : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms) => parms.target is Map && AnomalyRescueEventsMod.SettingsData?.enableSpecialTasteEvents != false;
        protected override bool TryExecuteWorker(IncidentParms parms) => POLNewEvents.ShowNobleInvitation(parms.target as Map, true);
    }

    internal static class POLNewEvents
    {
        private const string Marker = "POL_HeavyBottomGuest";
        public static Pawn MakeHeavyBottom(Faction faction)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Baseliner") ?? PawnKindDefOf.Colonist;
            try
            {
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedGender: Gender.Male,
                    fixedBiologicalAge: 30f, forceNoGear: true, allowDead: false));
                pawn.story.bodyType = BodyTypeDefOf.Hulk;
                pawn.story.hairDef = DefDatabase<HairDef>.GetNamedSilentFail("Bald") ?? pawn.story.hairDef;
                SetDarkSkin(pawn);
                ThingDef pantsDef = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Pants");
                if (pantsDef != null && pawn.apparel != null)
                    pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(pantsDef, pantsDef.MadeFromStuff ? GenStuff.DefaultStuffFor(pantsDef) : null));
                pawn.health.AddHediff(HediffMaker.MakeHediff(DefDatabase<HediffDef>.GetNamed(Marker), pawn));
                return pawn;
            }
            catch (Exception e) { Log.Error("[POL] Could not generate heavy-bottom caravan guest: " + e); return null; }
        }

        public static Pawn GenerateInvitationBaseliner(Faction faction)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Baseliner") ?? PawnKindDefOf.Colonist;
            try
            {
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedGender: Gender.Male,
                    fixedBiologicalAge: 30f, forceNoGear: true, allowDead: false));
                ThingDef maskDef = new[] { "Apparel_VisageMask", "Apparel_CultistMask", "Apparel_CeremonialCultistMask", "Apparel_PsyfocusHelmet" }
                    .Select(DefDatabase<ThingDef>.GetNamedSilentFail).FirstOrDefault(d => d != null);
                if (maskDef != null && pawn?.apparel != null)
                    pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(maskDef, maskDef.MadeFromStuff ? GenStuff.DefaultStuffFor(maskDef) : null));
                return pawn;
            }
            catch (Exception e) { Log.Error("[POL] Could not generate invitation baseliner: " + e); return null; }
        }

        public static IEnumerable<Gizmo> Gizmos(Pawn pawn, IEnumerable<Gizmo> original)
        {
            foreach (Gizmo gizmo in original) yield return gizmo;
            if (pawn?.health?.hediffSet?.HasHediff(DefDatabase<HediffDef>.GetNamedSilentFail(Marker)) != true) yield break;
            yield return new Command_Action
            {
                defaultLabel = "대화하기",
                defaultDesc = "낯선 상단원과 대화합니다.",
                icon = null,
                action = () => ShowHeavyBottomOffer(pawn)
            };
        }

        private static void SetDarkSkin(Pawn pawn)
        {
            // RimWorld builds expose the melanin backing member with different visibility across beta revisions.
            try
            {
                var type = pawn.story.GetType();
                var member = type.GetField("melanin", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    ?? type.GetField("melaninLevel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (member != null && member.FieldType == typeof(float)) member.SetValue(pawn.story, 1f);
            }
            catch (Exception e) { Log.Warning("[POL] Could not set dark skin tone: " + e.Message); }
        }

        private static void ShowHeavyBottomOffer(Pawn pawn)
        {
            Map map = pawn?.Map;
            if (map == null) return;
            List<Pawn> women = map.mapPawns.FreeColonists
                .Where(p => p != null && !p.Dead && p.gender == Gender.Female
                    && p.ageTracker != null && p.ageTracker.AgeBiologicalYearsFloat >= 13f)
                .ToList();
            if (women.Count == 0)
            {
                Messages.Message("대화할 수 있는 성인 여성 정착민이 없습니다.", MessageTypeDefOf.RejectInput);
                return;
            }
            DiaNode node = new DiaNode("비싼 물건을 줄테니 나와 친구들을 만족시켜줄 여자를 찾고있다.\n\n누구를 보낼까요?");
            foreach (Pawn woman in women)
            {
                Pawn chosen = woman;
                DiaOption pick = new DiaOption(chosen.LabelShort + " 보내기");
                pick.action = () => StartEvent(map, chosen, AREEventKind.GuestHeavyBottom, 2,
                    "낯선 이들과 함께 정착지 근처의 으슥한 뒷골목으로 들어왔습니다. 이런 곳이 있었나요?");
                pick.resolveTree = true;
                node.options.Add(pick);
            }
            DiaOption decline = new DiaOption("거절한다");
            decline.resolveTree = true;
            node.options.Add(decline);
            Find.WindowStack.Add(new Dialog_NodeTree(node, true, false, "낯선 상단원"));
        }

        public static bool ShowNobleInvitation(Map map, bool bEvent)
        {
            if (map == null) return false;
            Pawn woman = map.mapPawns.FreeColonists.FirstOrDefault(p => p.gender == Gender.Female && p.ageTracker?.AgeBiologicalYearsFloat >= 13f && HasKnightTitle(p));
            if (woman == null) { Messages.Message("제국 기사 이상의 작위를 가진 성인 여성 정착민이 필요합니다.", MessageTypeDefOf.RejectInput); return true; }
            string text = bEvent
                ? "다른 수상한 제국 귀족이 정착지의 " + woman.LabelShort + "에게 3시간 공연을 부탁합니다. 예상치 못한 일이 생겨도 당황하지 말라며, 비밀을 지켜주면 충분한 보상을 하겠다고 합니다. 받아들일까요?"
                : "다른 수상한 제국 귀족이 정착지의 " + woman.LabelShort + "에게 3시간 공연을 부탁합니다. 비밀을 지켜주면 충분한 보상을 하겠다고 합니다. 받아들일까요?";
            DiaNode node = new DiaNode(text);
            DiaOption accept = new DiaOption("수락한다 (수송선으로 출발)");
            accept.action = () => StartEvent(map, woman, bEvent ? AREEventKind.SuspiciousNobleB : AREEventKind.SuspiciousNobleA, bEvent ? 7 : 6,
                "수송선이 정착민을 비밀 공연장으로 데려갑니다.");
            accept.resolveTree = true; node.options.Add(accept);
            DiaOption decline = new DiaOption("거절한다"); decline.resolveTree = true; node.options.Add(decline);
            Find.WindowStack.Add(new Dialog_NodeTree(node, true, false, "수상한 귀족의 초대"));
            return true;
        }

        public static bool IsEligibleNoblePawn(Pawn pawn) => pawn != null && pawn.gender == Gender.Female
            && pawn.ageTracker?.AgeBiologicalYearsFloat >= 13f && HasKnightTitle(pawn);

        private static bool HasKnightTitle(Pawn pawn) => pawn?.royalty?.AllTitlesForReading?.Any(t => t.def?.defName == "Knight" || t.def?.defName == "Praetor" || t.def?.defName == "Baron" || t.def?.defName == "Count" || t.def?.defName == "Duke") == true;

        public static string NobleNameTitle(Pawn pawn)
        {
            if (pawn == null) return "귀족";
            string title = "귀족";
            try
            {
                var titles = pawn.royalty?.AllTitlesInEffectForReading;
                if (titles != null && titles.Count > 0)
                {
                    var best = titles.OrderByDescending(x => x.def.seniority).FirstOrDefault();
                    if (best?.def != null) title = best.def.GetLabelFor(pawn);
                }
            }
            catch { }
            return pawn.LabelShort + " " + title;
        }

        private static void StartEvent(Map map, Pawn woman, AREEventKind kind, int guests, string message)
        {
            if (woman == null || woman.Dead || !woman.Spawned || woman.Map != map) return;
            if (!string.IsNullOrEmpty(message))
                Messages.Message(message, MessageTypeDefOf.NeutralEvent);
            int duration = kind == AREEventKind.GuestHeavyBottom ? 3 : 3;
            WorldComponent_AREEventController controller = Find.World.GetComponent<WorldComponent_AREEventController>();
            AREEventRecord record = controller?.StartPocketEvent(kind, map, new[] { woman }, Faction.OfAncients ?? Faction.OfPlayer, duration, guests);
            if (record == null) Messages.Message("이벤트 맵을 만들지 못했습니다. 정착민은 정착지에 남아 있습니다.", MessageTypeDefOf.RejectInput);
        }
    }

    [HarmonyPatch]
    internal static class Patch_POLAddCaravanGuest
    {
        private static System.Reflection.MethodBase TargetMethod()
        {
            Type worker = AccessTools.TypeByName("RimWorld.IncidentWorker_TraderCaravanArrival");
            return worker == null ? null : AccessTools.Method(worker, "TryExecuteWorker");
        }

        private static void Postfix(IncidentParms parms, bool __result)
        {
            if (!__result || parms?.target is not Map map || !Rand.Chance(0.5f)) return;
            try
            {
                Lord lord = map.lordManager.lords.FirstOrDefault(l => l.LordJob?.GetType().Name.IndexOf("Trade", StringComparison.OrdinalIgnoreCase) >= 0
                    && l.ownedPawns.Any(p => p != null && p.Spawned && p.Map == map && IsSupportedCaravanFaction(p.Faction)
                        && (parms.faction == null || p.Faction == parms.faction)));
                if (lord == null) { Log.Message("[POL] Trader caravan guest skipped: trade lord not found."); return; }
                Faction caravanFaction = lord.ownedPawns.First(p => p != null && p.Spawned && p.Map == map && IsSupportedCaravanFaction(p.Faction)).Faction;
                Pawn guest = POLNewEvents.MakeHeavyBottom(caravanFaction);
                if (guest == null) return;
                Pawn anchor = lord.ownedPawns.First(p => p != null && p.Spawned && p.Map == map && p.Faction == caravanFaction);
                IntVec3 cell = CellFinder.RandomSpawnCellForPawnNear(anchor.Position, map, 2);
                GenSpawn.Spawn(guest, cell, map);
                lord.AddPawn(guest);
                Log.Message("[POL] Added the special male baseliner to " + caravanFaction.def.defName + " trade caravan (50% roll passed).");
                Messages.Message("상단에 수상쩍은 사람들이 끼여 들어온거 같습니다. 여성 정착민으로 다가간다면 무슨일이 생길까요 ?", MessageTypeDefOf.NeutralEvent);
            }
            catch (Exception e) { Log.Error("[POL] Failed to add caravan guest: " + e); }
        }

        private static bool IsSupportedCaravanFaction(Faction faction)
        {
            string name = faction?.def?.defName ?? string.Empty;
            return name.IndexOf("Empire", StringComparison.OrdinalIgnoreCase) >= 0
                || name == "TribeCivil" || name == "TribeRough"
                || name == "OutlanderCivil" || name == "OutlanderRough";
        }
    }

    [HarmonyPatch]
    internal static class Patch_POLHeavyBottomGizmos
    {
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(typeof(Pawn), "GetGizmos");
        private static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result) => __result = POLNewEvents.Gizmos(__instance, __result);
    }
}
