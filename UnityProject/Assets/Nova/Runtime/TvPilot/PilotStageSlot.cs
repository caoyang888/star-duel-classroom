using System;
using Nova.Television;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.TvPilot
{
    // The classroom shell only hosts this optional stage. It owns the input and never waits for an animation.
    internal sealed class PilotStageSlot
    {
        private readonly ClassicPresenter classic;
        private readonly Text tugStatus;
        private readonly Image tugMarker;
        private readonly RectTransform tugTrack;

        internal PilotStageSlot(RectTransform parent,
            Func<RectTransform, string, float, float, float, float, RectTransform> layer,
            Func<RectTransform, string, string, int, float, float, float, float, Text> label,
            Color ink, Color panel, Color focus, Color selected)
        {
            var classicRoot = layer(parent, "Classic stage", .53f, .739f, 1, .85f);
            classic = new ClassicPresenter(
                label(classicRoot, "Duel feedback", "", 32, 0, .19f, 1, 1),
                layer(classicRoot, "Charge gauge", .553f, 0, 1, .135f),
                layer, ink, panel, focus, selected);
            tugStatus = label(parent, "Tug stage", "", 32, .53f, .76f, 1, .85f);
            tugStatus.alignment = TextAnchor.MiddleRight;
            tugTrack = layer(parent, "Rope track", .79f, .739f, 1, .754f);
            var track = tugTrack.gameObject.AddComponent<Image>();
            track.color = panel;
            track.raycastTarget = false;
            tugMarker = layer(tugTrack, "Rope marker", .47f, 0, .53f, 1).gameObject.AddComponent<Image>();
            tugMarker.raycastTarget = false;
            tugMarker.color = focus;
            tugTrack.gameObject.SetActive(false);
            tugStatus.gameObject.SetActive(false);
        }

        internal void Render(PlayerFrame frame, long generation, bool live)
        {
            classic.Render(frame, generation, live);
            int? position = frame != null && frame.Snapshot.Phase != RoomPhase.Lobby ? frame.TugPosition : null;
            tugTrack.gameObject.SetActive(position.HasValue);
            tugStatus.gameObject.SetActive(position.HasValue);
            if (!position.HasValue) return;
            int pull = position.Value;
            tugStatus.text = pull == 0 ? "拔河 · 齐平" : pull < 0 ? $"拔河 · 左队领先 {-pull}" : $"拔河 · 右队领先 {pull}";
            float center = .5f + pull * .09f;
            tugMarker.rectTransform.anchorMin = new Vector2(center - .025f, 0);
            tugMarker.rectTransform.anchorMax = new Vector2(center + .025f, 1);
        }

        private sealed class ClassicPresenter
        {
            private readonly Text stageStatus;
            private readonly Image[] chargeSegments = new Image[3];
            private readonly RectTransform chargeGauge;
            private readonly Color ink, panel, focus, selected;
            private readonly DuelCueGate duelCues = new DuelCueGate();
            private double pulseEnd;
            private StageCue activePulse;
            private TvSnapshot pulseSnapshot;
            private long pulseGeneration;

            internal ClassicPresenter(Text status, RectTransform gauge,
                Func<RectTransform, string, float, float, float, float, RectTransform> layer,
                Color ink, Color panel, Color focus, Color selected)
            {
                stageStatus = status;
                stageStatus.alignment = TextAnchor.MiddleRight;
                chargeGauge = gauge;
                this.ink = ink;
                this.panel = panel;
                this.focus = focus;
                this.selected = selected;
                for (int i = 0; i < chargeSegments.Length; i++)
                {
                    chargeSegments[i] = layer(gauge, "Charge slot " + (i + 1), i / 3f, 0,
                        (i + .90f) / 3f, 1).gameObject.AddComponent<Image>();
                    chargeSegments[i].raycastTarget = false;
                }
            }

            internal void Render(PlayerFrame frame, long generation, bool live)
            {
                var cue = duelCues.Observe(frame, generation, live);
                var text = TvScreenText.Stage(frame);
                stageStatus.text = text;
                bool visible = text.Length > 0;
                chargeGauge.gameObject.SetActive(visible);
                var now = Time.realtimeSinceStartupAsDouble;
                var snapshot = frame?.Snapshot;
                if (!live || snapshot?.Phase != RoomPhase.Reveal || pulseGeneration != generation ||
                    pulseSnapshot?.RoomId != snapshot.RoomId || pulseSnapshot?.SeatId != snapshot.SeatId ||
                    pulseSnapshot?.RoundId != snapshot.RoundId)
                {
                    pulseEnd = 0;
                    activePulse = StageCue.None;
                    pulseSnapshot = null;
                }
                if (cue == StageCue.Hit || cue == StageCue.Ultimate)
                {
                    activePulse = cue;
                    pulseSnapshot = snapshot;
                    pulseGeneration = generation;
                    pulseEnd = now + (cue == StageCue.Ultimate ? .85 : .42);
                }
                stageStatus.color = ink;
                if (!visible) return;
                var pulse = Mathf.Clamp01((float)((pulseEnd - now) / .85));
                var accent = activePulse == StageCue.Ultimate ? focus : selected;
                stageStatus.color = Color.Lerp(ink, accent, pulse);
                for (int i = 0; i < chargeSegments.Length; i++)
                {
                    var baseColor = i < frame.Charge ? selected : panel;
                    chargeSegments[i].color = Color.Lerp(baseColor, accent, pulse);
                }
            }
        }
    }
}
