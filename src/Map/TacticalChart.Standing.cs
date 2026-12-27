using Assets.Scripts.Flight.Combat.Teams;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private const float StandingHintWidth = 90f;

        private float SelectionHeight(Rect view, float scale)
        {
            var track = _tracks.Find(_selected);
            return (view.height >= 87 * scale && track != null && !track.Lost &&
                ChartStanding.CanSet(_scene.LocalPlayer, _selected) ? 81 : 50) * scale;
        }

        private void DrawStanding(ChartTrack track, Rect box, float s)
        {
            if (box.height <= 50 * s) return;
            LabelAligned(new Rect(box.xMax - (StandingHintWidth + 8)*s, box.y + 2*s, StandingHintWidth*s, 21*s),
                Local("整队·仅本机", "Team · local"), Amber, TextAnchor.MiddleRight);

            var target = track.Contact.Instance;
            var current = ChartStanding.Choice(_scene.LocalPlayer, target);
            float step = (box.width - 12*s) / 4f;
            var rect = new Rect(box.x + 8*s, box.y + 50*s, step - 3*s, 24*s);
            bool narrow = step < 60*s;
            Option(null, Local("默认", narrow ? "D" : "Default"));
            Option(AggressionLevel.Friendly, Local("友方", narrow ? "F" : "Friendly"));
            Option(AggressionLevel.Neutral, Local("中立", narrow ? "N" : "Neutral"));
            Option(AggressionLevel.Hostile, Local("敌对", narrow ? "H" : "Hostile"));

            void Option(AggressionLevel? level, string text)
            {
                if (Button(rect, text, current == level) && Event.current.button == 0 &&
                    ChartStandingPatch.Apply(_scene, target, level))
                {
                    _previousClick = null;
                    _nextRefresh = 0f;
                }
                rect.x += step;
            }
        }
    }
}
