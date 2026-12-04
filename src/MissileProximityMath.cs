using System;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class MissileProximityMath
    {
        internal static bool TryClosestPass(Vector3 before, Vector3 after, float innerRadius, float outerRadius, out Vector3 closest)
        {
            closest = Vector3.zero;
            if (!MissileGuidanceMath.IsFinite(before) || !MissileGuidanceMath.IsFinite(after) ||
                !MissileGuidanceMath.IsFinite(innerRadius) || !MissileGuidanceMath.IsFinite(outerRadius)) return false;
            Vector3 step = after - before;
            float squaredStep = step.sqrMagnitude;
            if (!MissileGuidanceMath.IsFinite(squaredStep) || squaredStep < 0.000001f) return false;
            float fraction = -Vector3.Dot(before, step) / squaredStep;
            // A completed closest approach INSIDE this physics interval, not a
            // prediction that would detonate before entering the fuse radius.
            if (fraction < 0 || fraction > 1) return false;
            closest = before + step * fraction;
            return InRange(closest, innerRadius, outerRadius);
        }

        internal static bool InRange(Vector3 offset, float innerRadius, float outerRadius)
        {
            if (!MissileGuidanceMath.IsFinite(innerRadius) || !MissileGuidanceMath.IsFinite(outerRadius)) return false;
            float distanceSquared = offset.sqrMagnitude;
            return (innerRadius > 0 && distanceSquared <= innerRadius * innerRadius) ||
                (outerRadius > 0 && distanceSquared < outerRadius * outerRadius);
        }
    }
}
