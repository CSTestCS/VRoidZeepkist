using System.Collections.Generic;
using UnityEngine;
using VRoidZeepkist.Formats;

namespace VRoidZeepkist.Avatar
{
    /// <summary>
    /// VRM spring bones (hair / skirt / accessories), following the UniVRM algorithm.
    /// The simulation runs in the avatar root's local space so the soapbox's high speed
    /// and respawns don't fling the hair around.
    /// </summary>
    public sealed class SpringBones
    {
        sealed class Joint
        {
            public Transform T;
            public Transform TailT;
            public Vector3 TailLocalVirtual;  // tail offset in T's local space when there is no tail transform
            public Quaternion InitLocalRot;
            public Vector3 BoneAxis;          // local direction to tail
            public float LengthRoot;          // length in root space units
            public Vector3 CurTail, PrevTail; // root space
            public VrmData.SpringJoint P;
            public Collider[] Colliders;
        }

        sealed class Collider
        {
            public Transform T;
            public Vector3 Offset, Tail;
            public float Radius;
            public bool Capsule;
        }

        readonly List<Joint> _joints = new List<Joint>();
        readonly Transform _root;

        public SpringBones(Transform root, VrmData data, Dictionary<int, Transform> nodes)
        {
            _root = root;
            var colliders = new List<Collider>();
            foreach (var c in data.Colliders)
            {
                nodes.TryGetValue(c.Node, out var ct);
                colliders.Add(ct == null ? null : new Collider
                {
                    T = ct,
                    Offset = new Vector3(c.Offset[0], c.Offset[1], c.Offset[2]),
                    Tail = new Vector3(c.Tail[0], c.Tail[1], c.Tail[2]),
                    Radius = c.Radius,
                    Capsule = c.Capsule,
                });
            }

            foreach (var sj in data.SpringJoints)
            {
                if (!nodes.TryGetValue(sj.Node, out var t) || t == null) continue;
                Transform tail = null;
                if (sj.Tail >= 0) nodes.TryGetValue(sj.Tail, out tail);
                var j = new Joint { T = t, TailT = tail, P = sj, InitLocalRot = t.localRotation };

                Vector3 tailLocal;
                if (tail != null) tailLocal = t.InverseTransformPoint(tail.position);
                else
                {
                    // virtual tail 7cm along the bone direction (UniVRM behaviour)
                    var dir = t.parent != null ? t.position - t.parent.position : t.up;
                    if (dir.sqrMagnitude < 1e-8f) dir = t.up;
                    tailLocal = t.InverseTransformPoint(t.position + dir.normalized * 0.07f);
                    j.TailLocalVirtual = tailLocal;
                }
                if (tailLocal.sqrMagnitude < 1e-10f) continue;
                j.BoneAxis = tailLocal.normalized;
                var tailWorld = t.TransformPoint(tailLocal);
                j.LengthRoot = (root.InverseTransformPoint(tailWorld) - root.InverseTransformPoint(t.position)).magnitude;
                j.CurTail = j.PrevTail = root.InverseTransformPoint(tailWorld);

                var cl = new List<Collider>();
                foreach (var g in sj.ColliderGroups)
                    if (g >= 0 && g < data.ColliderGroups.Count)
                        foreach (var ci in data.ColliderGroups[g])
                            if (ci >= 0 && ci < colliders.Count && colliders[ci] != null) cl.Add(colliders[ci]);
                j.Colliders = cl.ToArray();
                _joints.Add(j);
            }
        }

        public int Count => _joints.Count;

        /// <summary>Snap all tails to the current pose (call after teleports or pose changes).</summary>
        public void Reset()
        {
            foreach (var j in _joints)
            {
                j.T.localRotation = j.InitLocalRot;
                var tailWorld = j.T.TransformPoint(j.TailT != null ? j.T.InverseTransformPoint(j.TailT.position) : j.TailLocalVirtual);
                j.CurTail = j.PrevTail = _root.InverseTransformPoint(tailWorld);
            }
        }

        /// <summary>Restore initial local rotations before the body pose is applied for this frame.</summary>
        public void RestoreInitial()
        {
            foreach (var j in _joints) j.T.localRotation = j.InitLocalRot;
        }

        public void Update(float dt)
        {
            if (dt <= 0) return;
            dt = Mathf.Min(dt, 1f / 30f);
            float scale = _root.lossyScale.x;
            if (scale < 1e-5f) return;
            var rootRot = _root.rotation;
            var invRootRot = Quaternion.Inverse(rootRot);

            foreach (var j in _joints)
            {
                var t = j.T;
                var parentRot = t.parent != null ? t.parent.rotation : Quaternion.identity;
                // everything below is in root space (unscaled)
                Vector3 pos = _root.InverseTransformPoint(t.position);
                Quaternion parentRotR = invRootRot * parentRot;

                Vector3 inertia = (j.CurTail - j.PrevTail) * (1f - j.P.DragForce);
                Vector3 stiff = parentRotR * j.InitLocalRot * j.BoneAxis * (j.P.Stiffness * dt);
                Vector3 gdir = new Vector3(j.P.GravityDir[0], j.P.GravityDir[1], j.P.GravityDir[2]);
                Vector3 ext = (invRootRot * gdir) * (j.P.GravityPower * dt);
                Vector3 next = j.CurTail + inertia + stiff + ext;
                next = pos + (next - pos).normalized * j.LengthRoot;

                // colliders (sphere & capsule)
                foreach (var c in j.Colliders)
                {
                    if (c.T == null) continue;
                    Vector3 a = _root.InverseTransformPoint(c.T.TransformPoint(c.Offset));
                    float cr = c.Radius * c.T.lossyScale.x / scale;
                    Vector3 center = a;
                    if (c.Capsule)
                    {
                        Vector3 b = _root.InverseTransformPoint(c.T.TransformPoint(c.Tail));
                        Vector3 ab = b - a;
                        float tt = ab.sqrMagnitude > 1e-10f ? Mathf.Clamp01(Vector3.Dot(next - a, ab) / ab.sqrMagnitude) : 0f;
                        center = a + ab * tt;
                    }
                    float r = j.P.HitRadius + cr;
                    Vector3 d = next - center;
                    if (d.sqrMagnitude < r * r && d.sqrMagnitude > 1e-12f)
                    {
                        next = center + d.normalized * r;
                        next = pos + (next - pos).normalized * j.LengthRoot;
                    }
                }

                j.PrevTail = j.CurTail;
                j.CurTail = next;

                Quaternion restR = parentRotR * j.InitLocalRot;
                Vector3 from = restR * j.BoneAxis;
                Quaternion rotR = Quaternion.FromToRotation(from, next - pos) * restR;
                t.rotation = rootRot * rotR;
            }
        }
    }
}
