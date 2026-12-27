using System;
using System.IO;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        private static Texture2D _loopAtlas;
        private static bool _loopsUnavailable;
        private readonly bool _layered;
        private Texture2D _contrailAtlas;
        private float _distortion;

        // Draw captures the texture on the main thread. Packing workers only read its identity.
        private bool Contrail => !ReferenceEquals(_contrailAtlas, null);
        private int SheetColumns => Contrail ? SmokeAtlas.ContrailColumns : _layered ? SmokeLoop.Columns : Frames;
        private int SheetRows => Contrail ? SmokeAtlas.ContrailRows : _layered ? SmokeLoop.Rows : Rows;
        private float SheetInset => Contrail ? SmokeAtlas.ContrailInset : TileInset;

        private void Tile(in Billboard puff, out int row, out float frame)
        {
            row = puff.Variant;
            frame = _layered ? puff.LoopFrame : (Frames - 1) * puff.Age;
            if (!Contrail) return;

            // IceClouds animates independently of the legacy loop atlas.
            row = puff.Mist ? 0 : 1 + (row & 1);
            frame = puff.Mist ? (SmokeAtlas.ContrailColumns - 2) * puff.Age : puff.LoopFrame;
        }

        private Texture2D SheetTexture => _contrailAtlas ?? (_layered ? _loopAtlas : _atlas);

        internal static void PrewarmAtlas()
        {
            // Startup can precede graphics initialization. Allow a lazy retry
            // when the first material is actually needed.
            if (!EnsureLoopAtlas())
                _loopsUnavailable = false;
        }

        private static bool EnsureLoopAtlas()
        {
            if (_loopsUnavailable) return false;
            if (_loopAtlas != null) return true;
            Texture2D texture = null;
            try
            {
                using (Stream stream = typeof(SmokePuffMesh).Assembly.GetManifestResourceStream("SP2MissileSmoke.TrailLoops.png"))
                {
                    if (stream == null) throw new FileNotFoundException("Missing smoke loop atlas.");
                    byte[] bytes;
                    using (var reader = new BinaryReader(stream))
                        bytes = reader.ReadBytes(checked((int)stream.Length));
                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    if (!ImageConversion.LoadImage(texture, bytes, true) ||
                        texture.width != SmokeLoop.Columns * 144 || texture.height != SmokeLoop.Rows * 288)
                        throw new InvalidDataException("Unexpected smoke loop atlas size.");
                }
                texture.name = "SP2 layered smoke loops";
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Trilinear;
                _loopAtlas = texture;
                return true;
            }
            catch (Exception)
            {
                if (texture != null) UnityEngine.Object.Destroy(texture);
                _loopsUnavailable = true;
                return false;
            }
        }
    }
}
