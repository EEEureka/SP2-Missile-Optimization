using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal static class ChartChat
    {
        // The game has already applied its chat filter. Remove only UI markup
        // inserted around SP links. Player-supplied text is drawn without rich text.
        internal static string Plain(string value)
        {
            const string link = "<color=#306BBE><link=";
            string text = (value ?? "").Replace('\r',' ').Replace('\n',' ').Replace("\\[", "[").Replace("\\]", "]");
            int start = 0;
            while ((start = text.IndexOf(link, start, System.StringComparison.Ordinal)) >= 0)
            {
                int end = text.IndexOf('>', start + link.Length);
                if (end < 0) break;
                text = text.Remove(start, end + 1 - start);
            }
            return text.Replace("</link></color>", "");
        }

        internal static Rect Bounds(Rect view, Rect clock, Rect card, Rect inset, float scale, bool open, int lines)
        {
            if (!open && lines == 0) return default;
            float gap = 5 * scale;
            float width = Mathf.Min((open ? 340 : 302) * scale, view.width * .47f);
            float desired = (open ? 220 : 8 + 20 * lines) * scale;
            float minHeight = open ? 90 * scale : desired;
            float x = view.xMax - width - gap;
            float y = Mathf.Max(clock.yMax, x < card.xMax + gap ? card.yMax : 0f) + gap;
            float bottom = view.yMax - 44 * scale;
            Rect best = default;
            Try(x, y, bottom);
            if (best.height < minHeight && open)
            {
                float left = view.xMin + gap;
                Try(left, Mathf.Max(card.yMax, left + width + gap > clock.xMin ? clock.yMax : 0f) + gap, view.yMax - gap);
                if (best.height < minHeight) Try(x, y, view.yMax - gap);
                // An enlarged video can fill the entire map. The open chat is drawn above it.
                if (best.height < minHeight && inset.width > 0f)
                    return Bounds(view, clock, card, default, scale, true, lines);
            }
            return best.height >= minHeight ? best : default;

            void Try(float left, float top, float limit)
            {
                if (inset.width > 0 && inset.xMax + gap > left && inset.xMin - gap < left + width &&
                    inset.yMax > top && inset.yMin < limit)
                {
                    float above = inset.yMin - gap - top;
                    if (above >= desired || above >= limit - inset.yMax - gap) limit = inset.yMin - gap;
                    else top = inset.yMax + gap;
                }
                float height = Mathf.Min(desired, limit - top);
                if (height > best.height) best = new Rect(left, top, width, height);
            }
        }
    }
}
