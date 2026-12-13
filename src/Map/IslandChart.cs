using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Environment.Wind;
using Assets.Scripts.Flight.Proximity;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed class IslandChart : IDisposable
    {
        private readonly Dictionary<TerrainData, Texture2D> _tiles = new Dictionary<TerrainData, Texture2D>();
        private Texture2D _islands;
        private WindHeightmapSource _source;
        private float _seaLevel = float.NaN;

        internal void Draw(Rect rect, Vector3 center, float metersPerPixel)
        {
            if (Event.current.type != EventType.Repaint) return;
            float sea = GameWorld.Instance.SeaLevel.GetValueOrDefault();
            var source = WindHeightmapSource.Instance;
            if (source != _source || sea != _seaLevel)
            {
                Dispose();
                _source = source;
                _seaLevel = sea;
            }
            if (source != null && source.MipLevels.IsCreated && source.MipLevels.Length > 0 &&
                source.HeightmapData.IsCreated && source.WorldSize.x > 0 && source.WorldSize.y > 0)
            {
                if (_islands == null)
                {
                    var levels = source.MipLevels;
                    int index = 0;
                    while (index + 1 < levels.Length && Mathf.Max(levels[index].Width, levels[index].Height) > 512)
                        index++;
                    var mip = levels[index];
                    var heights = source.HeightmapData;
                    // SP2's wind map stores north in row zero. Unity texture row zero is south on the chart.
                    _islands = MakeTexture(mip.Width, mip.Height,
                        (x, y) => heights[mip.Offset + (mip.Height - 1 - y) * mip.Width + x] - sea);
                }
                DrawTile(rect, center, metersPerPixel, source.WorldOrigin, source.WorldSize, _islands);
                return;
            }

            // Some levels supply individual Unity terrains without a combined wind heightmap.
            var terrains = ProximityLoader.Instance?.Terrains;
            if (terrains == null) return;
            bool sampleBudgetAvailable = true;
            foreach (var terrain in terrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                var data = terrain.terrainData;
                var origin = Utility.ConvertFloatingOriginToAbsolutePosition(terrain.transform.position);
                var size = data.size;
                var bounds = Project(rect, center, metersPerPixel, new Vector2(origin.x, origin.z), new Vector2(size.x, size.z));
                if (!rect.Overlaps(bounds)) continue;
                if (!_tiles.TryGetValue(data, out var texture))
                {
                    if (!sampleBudgetAvailable) continue;
                    sampleBudgetAvailable = false;
                    const int samples = 65;
                    texture = MakeTexture(samples, samples, (x, y) =>
                        origin.y + data.GetInterpolatedHeight(x / 64f, y / 64f) - sea);
                    _tiles.Add(data, texture);
                }
                GUI.DrawTexture(bounds, texture);
            }
        }

        private static Texture2D MakeTexture(int width, int height, Func<int, int, float> elevation)
        {
            // Sample the SP2 terrain once per tile. The shaded texture is reused across pans and zooms.
            var pixels = new Color32[width * height];
            var heights = new float[pixels.Length];
            for (int y = 0, i = 0; y < height; y++)
            for (int x = 0; x < width; x++, i++)
                heights[i] = elevation(x,y);

            for (int y = 0, i = 0; y < height; y++)
            for (int x = 0; x < width; x++, i++)
            {
                float h = heights[i];
                float west = heights[x == 0 ? i : i-1], east = heights[x+1 == width ? i : i+1];
                float south = heights[y == 0 ? i : i-width], north = heights[y+1 == height ? i : i+width];
                if (h <= .01f)
                {
                    // Keep the empty ocean transparent, even if the source clamps depths to zero.
                    if (Mathf.Max(Mathf.Max(west,east),Mathf.Max(north,south)) > .01f)
                        pixels[i] = new Color32(184,198,204,132);
                    continue;
                }
                Color32 low = new Color32(199,190,175,255), mid = new Color32(111,134,123,255);
                Color32 high = new Color32(168,156,146,255), peak = new Color32(214,207,198,255);
                var tint = h < 45 ? Color32.Lerp(low,mid,h/45) : h < 320 ?
                    Color32.Lerp(mid,high,(h-45)/275) : Color32.Lerp(high,peak,(h-320)/600);
                float slope = east-west + south-north;
                int shade = (int)(slope*38/(Mathf.Abs(slope)+55));
                pixels[i] = new Color32((byte)(tint.r+shade),(byte)(tint.g+shade),(byte)(tint.b+shade),255);
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "SP2 chart relief", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static void DrawTile(Rect rect, Vector3 center, float scale, Vector2 origin, Vector2 size, Texture2D tile)
        {
            Rect bounds = Project(rect, center, scale, origin, size);
            if (rect.Overlaps(bounds)) GUI.DrawTexture(bounds, tile);
        }

        internal static Rect Project(Rect rect, Vector3 center, float metersPerPixel, Vector2 origin, Vector2 size) =>
            new Rect(rect.center.x + (origin.x - center.x) / metersPerPixel,
                rect.center.y - (origin.y + size.y - center.z) / metersPerPixel,
                size.x / metersPerPixel, size.y / metersPerPixel);

        public void Dispose()
        {
            if (_islands != null) UnityEngine.Object.Destroy(_islands);
            _islands = null;
            foreach (Texture2D tile in _tiles.Values) UnityEngine.Object.Destroy(tile);
            _tiles.Clear();
        }
    }
}
