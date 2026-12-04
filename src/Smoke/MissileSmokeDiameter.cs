using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal static class MissileSmokeDiameter
    {
        internal static float GetDiameter(PartScript part)
        {
            float diameter = part != null ? 2f * GetBodyRadius(part) : 0f;
            return MissileSmokePreset.ResolveDiameter(diameter);
        }

        private static float GetBodyRadius(PartScript part)
        {
            Transform body = part.transform;
            ProceduralMissileData procedural = part.Part?.GetModifier<ProceduralMissileData>();
            if (procedural?.EngineData != null)
            {
                Vector3 scale = body.lossyScale;
                float radius = procedural.Radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
                if (radius > 0f && !float.IsInfinity(radius))
                    return radius;
            }

            Collider collider = part.PrimaryPartCollider;
            Vector3 size;
            switch (collider)
            {
                case CapsuleCollider capsule:
                    size = Vector3.one * (2f * capsule.radius);
                    size[capsule.direction] = capsule.height;
                    break;
                case SphereCollider sphere:
                    size = Vector3.one * (2f * sphere.radius);
                    break;
                case BoxCollider box:
                    size = box.size;
                    break;
                case MeshCollider mesh when mesh.sharedMesh != null:
                    size = mesh.sharedMesh.bounds.size;
                    break;
                default:
                    return 0f;
            }

            Transform shape = collider.transform;
            Vector3 x = shape.TransformVector(Vector3.right * size.x);
            Vector3 y = shape.TransformVector(Vector3.up * size.y);
            Vector3 z = shape.TransformVector(Vector3.forward * size.z);
            float width = ExtentAlong(body.right, x, y, z);
            float height = ExtentAlong(body.up, x, y, z);
            return Mathf.Min(width, height) * 0.5f;
        }

        private static float ExtentAlong(Vector3 axis, Vector3 x, Vector3 y, Vector3 z)
        {
            return Mathf.Abs(Vector3.Dot(axis, x)) +
                Mathf.Abs(Vector3.Dot(axis, y)) +
                Mathf.Abs(Vector3.Dot(axis, z));
        }
    }
}
