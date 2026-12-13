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
        private float _distortion;

        private int SheetColumns => _layered ? SmokeLoop.Columns : Frames;
        private int SheetRows => _layered ? SmokeLoop.Rows : Rows;

        private void BindAtlas(MaterialPropertyBlock properties)
        {
            properties.SetTexture("_BaseMap", _layered ? _loopAtlas : _atlas);
            if (_useInstances)
                properties.SetVector(ParticleProperties.Sheet,
                    new Vector4(1f, SheetColumns, 1f / SheetColumns, 1f / SheetRows));
        }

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
