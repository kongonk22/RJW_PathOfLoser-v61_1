using System.Linq;
using RimWorld;
using Verse;

namespace AnomalyRescueEvents
{
    internal static class POLEventMessages
    {
        public static void NotifyRoomOpened(AREEventRecord record)
        {
            if (record == null) return;
            Pawn woman = record.participants?.FirstOrDefault(p => p != null && !p.Dead && p.gender == Gender.Female);
            string noble = woman != null ? POLNewEvents.NobleNameTitle(woman) : "귀족";

            switch (record.kind)
            {
                case AREEventKind.NurseryFlyAbduction:
                    // Also sent from lure path; keep here for any other entry.
                    Messages.Message("끔찍한 외형의 파리들의 소굴에 도달했습니다 ! 어떤 일을 당할지 상상하기도 싫군요.", MessageTypeDefOf.ThreatSmall);
                    break;
                case AREEventKind.SuspiciousNobleA:
                    Messages.Message("우리 제국 " + noble + " 나리의 쇼 정말 보고싶었다고 !", MessageTypeDefOf.NeutralEvent);
                    Messages.Message("저게 " + TitleOnly(woman) + "야 걸레야 ?", MessageTypeDefOf.NeutralEvent);
                    break;
                case AREEventKind.SuspiciousNobleB:
                    Messages.Message(noble + " ! 제국 최고의 걸레년 !", MessageTypeDefOf.NeutralEvent);
                    Messages.Message("저게 " + TitleOnly(woman) + " 나리 ? 저게 미친년아냐 이거 동물한테 대준다고 ?", MessageTypeDefOf.NeutralEvent);
                    break;
                case AREEventKind.GuestHeavyBottom:
                    // Arrival path message already set in StartEvent; optional extra omitted.
                    break;
            }
        }

        public static void NotifyDeliveryComplete(AREEventKind kind, Pawn woman)
        {
            string noble = woman != null ? POLNewEvents.NobleNameTitle(woman) : "귀족";
            switch (kind)
            {
                case AREEventKind.NurseryFlyAbduction:
                    Messages.Message("온통 곤충 정액 범벅에 뱃속에 이상한걸 달고왔군요 ...", MessageTypeDefOf.NeutralEvent);
                    break;
                case AREEventKind.GuestHeavyBottom:
                    Messages.Message("좋은 걸레가 이렇게 대주러왔다니 잘썼고 특별히 배송까지 해줬어. 고마워하라고 하하.", MessageTypeDefOf.NeutralEvent);
                    break;
                case AREEventKind.SuspiciousNobleA:
                    Messages.Message("음탕한 " + noble + " 걸레 나리 ! 또 보자고 !", MessageTypeDefOf.NeutralEvent);
                    break;
                case AREEventKind.SuspiciousNobleB:
                    Messages.Message("우왓, " + noble + " 걸레 나리 ! 짐승 좆물냄새는 그만 풍기라고 하하 !", MessageTypeDefOf.NeutralEvent);
                    break;
            }
        }

        private static string TitleOnly(Pawn pawn)
        {
            if (pawn == null) return "작위";
            try
            {
                var titles = pawn.royalty?.AllTitlesInEffectForReading;
                if (titles != null && titles.Count > 0)
                {
                    var best = titles.OrderByDescending(t => t.def.seniority).FirstOrDefault();
                    if (best?.def != null) return best.def.GetLabelFor(pawn);
                }
            }
            catch { }
            return "작위";
        }
    }
}
