using System;
using System.IO;
using UnityEngine;

namespace SP2MissileSmoke
{
    // Resolve textures and shaders on the main thread before scheduling particle jobs.
    internal static class SmokeAtlas
    {
        internal const int ContrailRows = 3, ContrailColumns = 26;
        internal const float ContrailInset = 3f / 128f;
        private static Texture2D _contrail;
        private static bool _failed;
        private static AssetBundle _bundle;
        private static int _volumeUsers;
        private static Shader _contrailLight;
        private static bool _lightFailed;

        private static AssetBundle LoadBundle()
        {
            if (_bundle != null) return _bundle;
            using (var stream = typeof(SmokeAtlas).Assembly.GetManifestResourceStream("SP2MissileSmoke.Volume.bundle"))
            {
                if (stream == null) throw new InvalidDataException("Missing smoke shader bundle.");
                using (var reader = new BinaryReader(stream))
                    _bundle = AssetBundle.LoadFromMemory(reader.ReadBytes(checked((int)stream.Length)));
            }
            if (_bundle == null) throw new InvalidDataException("Invalid smoke shader bundle.");
            return _bundle;
        }

        // Volume renderers can leave the scene while the shared particle material
        // is still cached. Keep its shader alive until that material is released.
        private static void UnloadUnusedBundle()
        {
            if (_volumeUsers != 0 || _contrailLight != null || _bundle == null) return;
            _bundle.Unload(true);
            _bundle = null;
        }

        internal static void AcquireVolumeShaders(out Shader shader, out ComputeShader compute)
        {
            try
            {
                var bundle = LoadBundle();
                var volume = bundle.LoadAsset<Shader>("Assets/Shaders/TrailVolume.shader");
                var field = bundle.LoadAsset<ComputeShader>("Assets/Shaders/TrailField.compute");
                if (volume == null || !volume.isSupported || field == null || !field.HasKernel("BuildDensity"))
                    throw new NotSupportedException();
                shader = volume;
                compute = field;
                ++_volumeUsers;
            }
            catch
            {
                UnloadUnusedBundle();
                throw;
            }
        }

        internal static void ReleaseVolumeShaders()
        {
            --_volumeUsers;
            UnloadUnusedBundle();
        }

        internal static Shader ContrailLight
        {
            get
            {
                if (!MissileVisualSettings.UseContrailMaterial || _lightFailed) return null;
                if (_contrailLight != null) return _contrailLight;
                try
                {
                    var shader = LoadBundle().LoadAsset<Shader>("Assets/Shaders/ContrailLight.shader");
                    if (shader == null || !shader.isSupported) throw new NotSupportedException();
                    _contrailLight = shader;
                    return shader;
                }
                catch (Exception)
                {
                    // The original unlit flipbook remains usable without this shader.
                    _lightFailed = true;
                    UnloadUnusedBundle();
                    return null;
                }
            }
        }

        internal static Texture2D Contrail
        {
            get
            {
                if (!MissileVisualSettings.UseContrailMaterial || _failed) return null;
                if (_contrail != null) return _contrail;
                try
                {
                    using (var stream = typeof(SmokeAtlas).Assembly.GetManifestResourceStream("SP2MissileSmoke.IceClouds.png"))
                    {
                        if (stream == null) throw new FileNotFoundException("Missing IceClouds atlas.");
                        using (var reader = new BinaryReader(stream))
                        {
                            _contrail = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                            if (!ImageConversion.LoadImage(_contrail, reader.ReadBytes(checked((int)stream.Length)), true) ||
                                _contrail.width != ContrailColumns * 128 || _contrail.height != ContrailRows * 256)
                                throw new InvalidDataException("Invalid IceClouds atlas.");
                        }
                    }
                    _contrail.name = "Missile smoke IceClouds";
                    _contrail.wrapMode = TextureWrapMode.Clamp;
                    _contrail.filterMode = FilterMode.Trilinear;
                    return _contrail;
                }
                catch (Exception)
                {
                    ReleaseTexture();
                    _failed = true;
                    return null;
                }
            }
        }

        private static void ReleaseTexture()
        {
            if (_contrail != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_contrail);
                else UnityEngine.Object.DestroyImmediate(_contrail);
            }
            _contrail = null;
        }

        internal static void Release()
        {
            ReleaseTexture();
            _failed = false;
            _contrailLight = null;
            _lightFailed = false;
            UnloadUnusedBundle();
        }
    }
}
