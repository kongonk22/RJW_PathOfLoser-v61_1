using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace AnomalyRescueEvents
{
    /// <summary>
    /// Ideology-ritual style picker: drag/click portraits between "보냄" and "안 보냄".
    /// Beauty contribution = 1 + PawnBeauty (average colonist ≈ 1). Need sum ≥ 3.
    /// </summary>
    public class Dialog_POLTributeSelect : Window
    {
        private const float RequiredBeauty = 3f;
        private readonly List<Pawn> allWomen;
        private readonly List<Pawn> sending = new List<Pawn>();
        private readonly List<Pawn> staying;
        private readonly Map map;
        private readonly Faction faction;
        private readonly IncidentWorker_RaidEnemy raidWorker;
        private readonly IncidentParms raidParms;
        private Pawn dragPawn;
        private Vector2 scrollSend;
        private Vector2 scrollStay;

        public override Vector2 InitialSize => new Vector2(720f, 520f);

        public Dialog_POLTributeSelect(List<Pawn> candidates, Map map, Faction faction,
            IncidentWorker_RaidEnemy raidWorker, IncidentParms raidParms)
        {
            allWomen = candidates?.Where(p => p != null && !p.Dead).ToList() ?? new List<Pawn>();
            staying = new List<Pawn>(allWomen);
            this.map = map;
            this.faction = faction;
            this.raidWorker = raidWorker;
            this.raidParms = raidParms;
            forcePause = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = false;
            doCloseX = true;
        }

        /// <summary>Average beauty 0 → contribution 1 so three average women meet the threshold.</summary>
        public static float BeautyContribution(Pawn p)
        {
            if (p == null) return 0f;
            StatDef beauty = null;
            try { beauty = StatDefOf.PawnBeauty; } catch { /* older builds */ }
            if (beauty == null)
                beauty = DefDatabase<StatDef>.GetNamedSilentFail("PawnBeauty")
                    ?? DefDatabase<StatDef>.GetNamedSilentFail("Beauty");
            float raw = beauty != null ? p.GetStatValue(beauty) : 0f;
            return 1f + raw;
        }

        private float SelectedSum => sending.Sum(BeautyContribution);

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0, 0, inRect.width, 28), "보낼 여성 선택");
            Text.Font = GameFont.Small;
            float sum = SelectedSum;
            string sumLabel = "매력 합: " + sum.ToString("0.##") + " / " + RequiredBeauty.ToString("0");
            if (sum < RequiredBeauty)
                GUI.color = new Color(1f, 0.4f, 0.4f);
            else
                GUI.color = new Color(0.4f, 1f, 0.5f);
            Widgets.Label(new Rect(0, 30, inRect.width, 22), sumLabel);
            GUI.color = Color.white;
            Widgets.Label(new Rect(0, 52, inRect.width, 20),
                "초상화를 클릭하거나 드래그해서 옮기세요. (기여 = 1 + 매력 스탯)");

            float bodyTop = 78f;
            float bodyH = inRect.height - bodyTop - 55f;
            float colW = (inRect.width - 16f) / 2f;

            Rect sendBox = new Rect(0, bodyTop, colW, bodyH);
            Rect stayBox = new Rect(colW + 16f, bodyTop, colW, bodyH);

            DrawPawnPanel(sendBox, "보냄 (납치 대상)", sending, ref scrollSend, true);
            DrawPawnPanel(stayBox, "보내지 않음", staying, ref scrollStay, false);

            // Drop on panels while dragging
            if (dragPawn != null && Event.current.type == EventType.MouseUp)
            {
                Vector2 mouse = Event.current.mousePosition;
                if (sendBox.Contains(mouse))
                    MoveToSending(dragPawn);
                else if (stayBox.Contains(mouse))
                    MoveToStaying(dragPawn);
                dragPawn = null;
                Event.current.Use();
            }

            if (dragPawn != null)
            {
                Rect ghost = new Rect(Event.current.mousePosition.x - 24f, Event.current.mousePosition.y - 24f, 48f, 48f);
                GUI.color = new Color(1f, 1f, 1f, 0.7f);
                Widgets.ThingIcon(ghost, dragPawn);
                GUI.color = Color.white;
                // keep repainting while drag
                if (Event.current.type == EventType.MouseDrag)
                    Event.current.Use();
            }

            float btnY = inRect.height - 42f;
            if (Widgets.ButtonText(new Rect(0, btnY, 130, 36), "취소"))
            {
                Close();
                // Return to the previous 4-option choice dialog (do not force the raid).
                Patch_TributeChoice.ShowChoiceDialog(map, faction, raidWorker, raidParms);
            }

            bool canSend = sending.Count > 0 && sum + 0.001f >= RequiredBeauty;
            Rect sendBtn = new Rect(150, btnY, 220, 36);
            if (!canSend) GUI.color = Color.gray;
            if (Widgets.ButtonText(sendBtn, canSend ? "보내기" : "매력 합 3 필요") && canSend)
            {
                List<Pawn> women = sending.ToList();
                Close();
                Patch_TributeChoice.StartTribute(map, faction, women, raidWorker, raidParms);
            }
            GUI.color = Color.white;

            if (Widgets.ButtonText(new Rect(390, btnY, 100, 36), "전원 선택"))
            {
                foreach (Pawn p in staying.ToList())
                    MoveToSending(p);
            }
            if (Widgets.ButtonText(new Rect(500, btnY, 100, 36), "선택 해제"))
            {
                foreach (Pawn p in sending.ToList())
                    MoveToStaying(p);
            }
        }

        private void DrawPawnPanel(Rect box, string title, List<Pawn> list, ref Vector2 scroll, bool isSend)
        {
            Widgets.DrawMenuSection(box);
            Widgets.Label(new Rect(box.x + 8f, box.y + 4f, box.width - 16f, 22f), title + "  (" + list.Count + ")");

            Rect inner = new Rect(box.x + 6f, box.y + 28f, box.width - 12f, box.height - 34f);
            // 4 portraits per row
            const float cell = 68f;
            int cols = Math.Max(1, (int)(inner.width / cell));
            int rows = Math.Max(1, (list.Count + cols - 1) / cols);
            Rect view = new Rect(0, 0, inner.width - 16f, rows * cell + 8f);
            Widgets.BeginScrollView(inner, ref scroll, view);

            for (int i = 0; i < list.Count; i++)
            {
                Pawn p = list[i];
                int col = i % cols;
                int row = i / cols;
                Rect cellRect = new Rect(col * cell, row * cell, cell - 4f, cell - 4f);
                Rect iconRect = new Rect(cellRect.x + 8f, cellRect.y + 2f, 48f, 48f);

                if (Mouse.IsOver(cellRect))
                    Widgets.DrawHighlight(cellRect);

                Widgets.ThingIcon(iconRect, p);
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(cellRect.x, cellRect.y + 48f, cellRect.width, 16f),
                    p.LabelShort.Truncate(cellRect.width));
                Text.Font = GameFont.Small;

                // Click toggles side; begin drag
                if (Mouse.IsOver(cellRect) && Event.current.type == EventType.MouseDown && Event.current.button == 0)
                {
                    dragPawn = p;
                    Event.current.Use();
                }
                if (Widgets.ButtonInvisible(cellRect) && dragPawn == null)
                {
                    if (isSend) MoveToStaying(p);
                    else MoveToSending(p);
                }
            }
            Widgets.EndScrollView();
        }

        private void MoveToSending(Pawn p)
        {
            if (p == null) return;
            staying.Remove(p);
            if (!sending.Contains(p)) sending.Add(p);
        }

        private void MoveToStaying(Pawn p)
        {
            if (p == null) return;
            sending.Remove(p);
            if (!staying.Contains(p)) staying.Add(p);
        }
    }
}
