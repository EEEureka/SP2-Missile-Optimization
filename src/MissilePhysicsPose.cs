using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class MissilePhysicsPose
    {
        internal static bool TryGet(Rigidbody body, Transform thrust, out Vector3 position, out Vector3 forward)
        {
            position = forward = Vector3.zero;
            if (body == null || thrust == null) return false;
            // Child and root Transform poses share the same rendered/interpolated
            // frame. Recover the mounting offset there, then use the Rigidbody's
            // authoritative pose. Do not mix rendered forward with physics rotation.
            Vector3 localOffset = body.transform.InverseTransformDirection(thrust.position - body.transform.position);
            Vector3 localForward = body.transform.InverseTransformDirection(thrust.forward);
            position = body.position + body.rotation * localOffset;
            forward = (body.rotation * localForward).normalized;
            return MissileGuidanceMath.IsFinite(position) && MissileGuidanceMath.IsFinite(forward) && forward.sqrMagnitude > 0.5f;
        }
    }
}
