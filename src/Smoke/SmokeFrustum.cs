using Unity.Mathematics;

namespace SP2MissileSmoke
{
    // Capture the camera planes on the main thread. A trail keeps its own copy for this frame.
    internal sealed class SmokeFrustum
    {
        private struct Face
        {
            internal float3 Normal, Absolute;
            internal float Distance;
        }

        private readonly Face[] _planes = new Face[6];

        internal void SetPlane(int index, float3 normal, float distance)
        {
            _planes[index] = new Face { Normal = normal, Absolute = math.abs(normal), Distance = distance };
        }

        internal bool Intersects(float3 center, float3 extents)
        {
            for (int i = 0; i < _planes.Length; i++)
            {
                ref Face face = ref _planes[i];
                // Only reject the box when even its farthest corner is outside this plane.
                if (math.dot(center, face.Normal) + face.Distance < -math.dot(extents, face.Absolute))
                    return false;
            }
            return true;
        }
    }
}
