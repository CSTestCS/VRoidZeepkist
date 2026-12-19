using System.Collections.Generic;
using UnityEngine;

namespace VRoidZeepkist.Game
{
    /// <summary>Key points of the game's own soapbox driver, measured from its visible parts every frame.</summary>
    public struct Anchors
    {
        public Vector3 Up, Forward, Right;
        public Vector3 Pelvis;                 // between the hip joints
        public Vector3 ShoulderL, ShoulderR, HandL, HandR;
        public Vector3 HipL, HipR, FootL, FootR;
        public Vector3 Head;
        public Quaternion HeadRotation;
        public bool HasArms, HasLegs, HasHead, HasHeadRotation;
    }

    /// <summary>
    /// Wraps the local player's <see cref="SetupCar"/>: finds the default character's renderers so they can be
    /// hidden (locally only), and measures where its torso, hands, feet and head are, alive or ragdolled.
    /// Nothing here changes gameplay, physics or anything that is sent over the network.
    /// </summary>
    public sealed class GameRig
    {
        public readonly SetupCar Car;
        readonly HashSet<Renderer> _hidden = new HashSet<Renderer>();
        readonly List<Renderer> _scratch = new List<Renderer>();
        bool _swapSides;
        float _nextRefresh;
        bool _lastHideVehicle;

        public GameRig(SetupCar car) { Car = car; }

        // ---- game fields, read by reflection (see GameFields)
        New_ControlCar CC => GameFields.Get<New_ControlCar>(Car, "cc");
        DamageCharacterScript Damage => GameFields.Get<DamageCharacterScript>(Car, "characterDamage");
        SkinnedMeshRenderer Character => GameFields.Get<SkinnedMeshRenderer>(Car, "character");
        SkinnedMeshRenderer RagdollCharacter => GameFields.Get<SkinnedMeshRenderer>(Car, "ragdollCharacter");
        MeshRenderer Soapbox => GameFields.Get<MeshRenderer>(Car, "soapbox");
        List<MeshRenderer> LeftArms => GameFields.Get<List<MeshRenderer>>(Car, "leftArms");
        List<MeshRenderer> RightArms => GameFields.Get<List<MeshRenderer>>(Car, "rightArms");
        List<MeshRenderer> LeftLegs => GameFields.Get<List<MeshRenderer>>(Car, "leftLegs");
        List<MeshRenderer> RightLegs => GameFields.Get<List<MeshRenderer>>(Car, "rightLegs");
        Transform HatParent => GameFields.Get<Transform>(Car, "hatParent");
        Component TheHat => GameFields.Get<Component>(Car, "theHat");
        Component TheGlasses => GameFields.Get<Component>(Car, "theGlasses");
        GameObject DeadRagdoll => GameFields.Get<GameObject>(Car, "deadRagdoll");
        static bool D_isdead(DamageCharacterScript d) => GameFields.Get<bool>(d, "isdead");
        static MeshRenderer D_fakeLegL(DamageCharacterScript d) => GameFields.Get<MeshRenderer>(d, "fakeLegL");
        static MeshRenderer D_fakeLegR(DamageCharacterScript d) => GameFields.Get<MeshRenderer>(d, "fakeLegR");
        static List<Renderer> D_ragdollBodyRends(DamageCharacterScript d) => GameFields.Get<List<Renderer>>(d, "ragdollBodyRends");
        static Rigidbody D_topRB(DamageCharacterScript d) => GameFields.Get<Rigidbody>(d, "topRB");
        static Rigidbody D_bottomRB(DamageCharacterScript d) => GameFields.Get<Rigidbody>(d, "bottomRB");
        static Rigidbody D_leftArmRB(DamageCharacterScript d) => GameFields.Get<Rigidbody>(d, "leftArmRB");
        static Rigidbody D_rightArmRB(DamageCharacterScript d) => GameFields.Get<Rigidbody>(d, "rightArmRB");
        static Rigidbody D_leftLegRB(DamageCharacterScript d) => GameFields.Get<Rigidbody>(d, "leftLegRB");
        static Rigidbody D_rightLegRB(DamageCharacterScript d) => GameFields.Get<Rigidbody>(d, "rightLegRB");
        static Transform D_ragdollTransform(DamageCharacterScript d) => GameFields.Get<Transform>(d, "ragdollTransform");


        public Transform CarTransform => CC != null ? CC.transform : Car.transform;
        public Rigidbody Body => CC != null ? GameFields.Get<UnityEngine.Rigidbody>(CC, "rb") : null;
        public bool IsDead => D_isdead(Damage);

        /// <summary>Layer for the avatar: the soapbox's own layer, which every gameplay camera renders.</summary>
        public int AvatarLayer
        {
            get
            {
                if (Soapbox != null) return Soapbox.gameObject.layer;
                var ch = VisibleCharacter;
                if (ch != null) return ch.gameObject.layer;
                return CarTransform.gameObject.layer;
            }
        }

        static bool Shown(Renderer r) => r != null && r.enabled && r.gameObject.activeInHierarchy;

        /// <summary>
        /// The skinned body of the default driver that is actually being drawn. Normally SetupCharacter,
        /// but if that one is unused we take any active skinned mesh in the soapbox.
        /// </summary>
        public SkinnedMeshRenderer VisibleCharacter
        {
            get
            {
                if (Shown(Character)) return Character;
                foreach (var smr in Car.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                    if (Shown(smr) && smr != RagdollCharacter) return smr;
                if (CC != null)
                    foreach (var smr in CC.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                        if (Shown(smr) && smr != RagdollCharacter) return smr;
                return Character;
            }
        }

        // ------------------------------------------------------------------ hiding (client side only)

        void Collect(bool hideVehicle)
        {
            _scratch.Clear();
            void Add(Renderer r) { if (r != null) _scratch.Add(r); }
            void AddAll(Component c) { if (c != null) _scratch.AddRange(c.GetComponentsInChildren<Renderer>(true)); }
            void AddList(List<MeshRenderer> l) { if (l != null) foreach (var r in l) Add(r); }

            Add(Character);
            Add(RagdollCharacter);
            foreach (var smr in Car.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Add(smr);
            if (CC != null) foreach (var smr in CC.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Add(smr);
            AddList(LeftArms); AddList(RightArms); AddList(LeftLegs); AddList(RightLegs);
            AddAll(HatParent);
            if (TheHat != null) AddAll(TheHat);
            if (TheGlasses != null) AddAll(TheGlasses);
            if (DeadRagdoll != null) AddAll(DeadRagdoll.transform);

            var dmg = Damage;
            if (dmg != null)
            {
                Add(D_fakeLegL(dmg)); Add(D_fakeLegR(dmg));
                if (D_ragdollBodyRends(dmg) != null) foreach (var r in D_ragdollBodyRends(dmg)) Add(r);
                foreach (var rb in new[] { D_topRB(dmg), D_bottomRB(dmg), D_leftArmRB(dmg), D_rightArmRB(dmg), D_leftLegRB(dmg), D_rightLegRB(dmg) })
                    if (rb != null) AddAll(rb.transform);
                // the ragdoll root, unless it is (or contains) the soapbox itself
                if (D_ragdollTransform(dmg) != null && (Soapbox == null || !Soapbox.transform.IsChildOf(D_ragdollTransform(dmg))))
                    AddAll(D_ragdollTransform(dmg));
            }

            if (hideVehicle)
            {
                foreach (var r in Car.GetComponentsInChildren<Renderer>(true))
                    if (r is MeshRenderer || r is SkinnedMeshRenderer || r is LineRenderer) Add(r);
                if (CC != null && !CC.transform.IsChildOf(Car.transform))
                    foreach (var r in CC.GetComponentsInChildren<Renderer>(true))
                        if (r is MeshRenderer || r is SkinnedMeshRenderer || r is LineRenderer) Add(r);
            }
        }

        /// <summary>Hides the default character (and the soapbox in on-foot mode) for this client only.</summary>
        public void ApplyHiding(bool hideVehicle)
        {
            if (Time.unscaledTime >= _nextRefresh || hideVehicle != _lastHideVehicle)
            {
                _nextRefresh = Time.unscaledTime + 0.5f;
                Collect(hideVehicle);
                var keep = new HashSet<Renderer>(_scratch);
                foreach (var r in _hidden) if (r != null && !keep.Contains(r)) r.forceRenderingOff = false;
                _hidden.Clear();
                foreach (var r in keep) _hidden.Add(r);
                _lastHideVehicle = hideVehicle;
            }
            foreach (var r in _hidden) if (r != null) r.forceRenderingOff = true;
        }

        public void RestoreAll()
        {
            foreach (var r in _hidden) if (r != null) r.forceRenderingOff = false;
            _hidden.Clear();
            _nextRefresh = 0;
        }

        // ------------------------------------------------------------------ measuring

        static readonly Vector3[] Axes = { Vector3.right, Vector3.up, Vector3.forward };

        /// <summary>Ends of the long axis of a renderer's mesh, in world space.</summary>
        static bool Ends(Renderer r, out Vector3 a, out Vector3 b)
        {
            a = b = Vector3.zero;
            if (r == null || !r.gameObject.activeInHierarchy) return false;
            Bounds lb;
            Matrix4x4 m;
            var mf = r.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) { lb = mf.sharedMesh.bounds; m = r.transform.localToWorldMatrix; }
            else { lb = r.bounds; m = Matrix4x4.identity; }
            int best = 0; float bestLen = -1;
            for (int i = 0; i < 3; i++)
            {
                float len = m.MultiplyVector(Axes[i] * lb.extents[i]).magnitude;
                if (len > bestLen) { bestLen = len; best = i; }
            }
            a = m.MultiplyPoint3x4(lb.center + Axes[best] * lb.extents[best]);
            b = m.MultiplyPoint3x4(lb.center - Axes[best] * lb.extents[best]);
            return true;
        }

        /// <summary>Of all renderer ends, the one closest to the torso (joint) and the farthest one (hand / foot).</summary>
        static bool Limb(IEnumerable<Renderer> rends, Vector3 torso, out Vector3 prox, out Vector3 dist)
        {
            prox = dist = Vector3.zero;
            float pmin = float.MaxValue, dmax = -1;
            bool any = false;
            if (rends == null) return false;
            foreach (var r in rends)
            {
                if (!Ends(r, out var a, out var b)) continue;
                foreach (var p in new[] { a, b })
                {
                    float d = (p - torso).sqrMagnitude;
                    if (d < pmin) { pmin = d; prox = p; }
                    if (d > dmax) { dmax = d; dist = p; }
                }
                any = true;
            }
            return any && (dist - prox).sqrMagnitude > 1e-6f;
        }

        static IEnumerable<Renderer> Rends(List<MeshRenderer> l) { if (l != null) foreach (var r in l) yield return r; }
        static IEnumerable<Renderer> Rends(Rigidbody rb) => rb != null ? rb.GetComponentsInChildren<Renderer>(true) : new Renderer[0];

        public bool TryGetAnchors(out Anchors a)
        {
            a = new Anchors();
            var car = CarTransform;
            if (car == null) return false;
            bool dead = IsDead;
            var dmg = Damage;

            Vector3 torso;
            if (dead && dmg != null && D_topRB(dmg) != null && D_bottomRB(dmg) != null)
                torso = (D_topRB(dmg).worldCenterOfMass + D_bottomRB(dmg).worldCenterOfMass) * 0.5f;
            else
            {
                var ch = VisibleCharacter;
                torso = ch != null && ch.gameObject.activeInHierarchy ? ch.bounds.center : car.position + car.up * 0.5f;
                if (!Valid(torso) || (torso - car.position).sqrMagnitude > 16f) torso = car.position + car.up * 0.5f;
            }

            Vector3 sL, sR, hL, hR, pL, pR, fL, fR;
            bool arms, legs;
            if (dead && dmg != null)
            {
                arms = Limb(Rends(D_leftArmRB(dmg)), torso, out sL, out hL) & Limb(Rends(D_rightArmRB(dmg)), torso, out sR, out hR);
                legs = Limb(Rends(D_leftLegRB(dmg)), torso, out pL, out fL) & Limb(Rends(D_rightLegRB(dmg)), torso, out pR, out fR);
            }
            else
            {
                arms = Limb(Rends(LeftArms), torso, out sL, out hL) & Limb(Rends(RightArms), torso, out sR, out hR);
                legs = Limb(Rends(LeftLegs), torso, out pL, out fL) & Limb(Rends(RightLegs), torso, out pR, out fR);
            }

            // body frame
            Vector3 up, right;
            Vector3 pelvis = legs ? (pL + pR) * 0.5f : torso - car.up * 0.15f;
            Vector3 chest = arms ? (sL + sR) * 0.5f : torso + car.up * 0.15f;
            if (dead && dmg != null && D_topRB(dmg) != null && D_bottomRB(dmg) != null)
                up = D_topRB(dmg).worldCenterOfMass - D_bottomRB(dmg).worldCenterOfMass;
            else up = chest - pelvis;
            if (up.sqrMagnitude < 1e-6f) up = car.up;
            up.Normalize();
            if (!dead && Vector3.Dot(up, car.up) < 0.3f) up = car.up; // implausible: trust the soapbox

            if (arms) right = sR - sL; else if (legs) right = pR - pL; else right = car.right;
            if (_swapSides) right = -right;
            right = Vector3.ProjectOnPlane(right, up);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.ProjectOnPlane(car.right, up);
            right.Normalize();
            var fwd = Vector3.Cross(right, up);

            if (!dead)
            {
                // our left/right lists must agree with the soapbox's forward direction
                if (Vector3.Dot(fwd, car.forward) < -0.2f) { _swapSides = !_swapSides; right = -right; fwd = -fwd; }
                if (Vector3.Dot(fwd, car.forward) < 0.2f) { fwd = Vector3.ProjectOnPlane(car.forward, up).normalized; right = Vector3.Cross(up, fwd); }
            }
            if (_swapSides)
            {
                Swap(ref sL, ref sR); Swap(ref hL, ref hR); Swap(ref pL, ref pR); Swap(ref fL, ref fR);
            }

            // reject measurements that are clearly not on this soapbox (unused / parked objects)
            float maxDist = dead ? 200f : 4f;
            if (!Valid(pelvis) || (pelvis - car.position).magnitude > maxDist) return false;
            if (arms && (!Valid(hL) || !Valid(hR) || (hL - pelvis).magnitude > maxDist * 0.5f || (hR - pelvis).magnitude > maxDist * 0.5f)) arms = false;
            if (legs && (!Valid(fL) || !Valid(fR) || (fL - pelvis).magnitude > maxDist * 0.5f || (fR - pelvis).magnitude > maxDist * 0.5f)) legs = false;

            a.Up = up; a.Right = right; a.Forward = fwd;
            a.Pelvis = pelvis;
            a.HasArms = arms; a.ShoulderL = sL; a.ShoulderR = sR; a.HandL = hL; a.HandR = hR;
            a.HasLegs = legs; a.HipL = pL; a.HipR = pR; a.FootL = fL; a.FootR = fR;
            if (!dead && HatParent != null)
            {
                a.HasHead = true; a.Head = HatParent.position;
                a.HasHeadRotation = true; a.HeadRotation = HatParent.rotation;
            }
            else if (dead && dmg != null && D_topRB(dmg) != null)
            {
                a.HasHead = true; a.Head = D_topRB(dmg).worldCenterOfMass + up * 0.2f;
            }
            return true;
        }

        static bool Valid(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        /// <summary>Writes the soapbox hierarchy to the log so problems can be diagnosed from LogOutput.log.</summary>
        public void DumpHierarchy()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[VRoidZeepkist] SetupCar '{Car.name}' at {Car.transform.position}, cc={(CC != null ? CC.name + " at " + CC.transform.position : "null")}");
            sb.AppendLine($"  character={Describe(Character)} ragdollCharacter={Describe(RagdollCharacter)} visible={Describe(VisibleCharacter)}");
            sb.AppendLine($"  arms L/R={LeftArms?.Count}/{RightArms?.Count} legs L/R={LeftLegs?.Count}/{RightLegs?.Count} hatParent={(HatParent != null ? HatParent.name : "null")} soapbox={Describe(Soapbox)} dead={IsDead}");
            int lines = 0;
            void Walk(Transform t, int depth)
            {
                if (lines++ > 250 || depth > 12) return;
                var comps = new System.Collections.Generic.List<string>();
                foreach (var c in t.GetComponents<Component>()) if (c != null && !(c is Transform)) comps.Add(c.GetType().Name);
                var r = t.GetComponent<Renderer>();
                sb.Append(' ', 2 + depth * 2).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (inactive)")
                  .Append(" L").Append(t.gameObject.layer).Append(" [").Append(string.Join(",", comps.ToArray())).Append(']');
                if (r != null) sb.Append(" rend enabled=").Append(r.enabled).Append(" center=").Append(r.bounds.center);
                sb.AppendLine();
                foreach (Transform c in t) Walk(c, depth + 1);
            }
            Walk(Car.transform, 0);
            if (CC != null && !CC.transform.IsChildOf(Car.transform)) Walk(CC.transform, 0);
            Plugin.Log.LogInfo(sb.ToString());
        }

        static string Describe(Renderer r) => r == null ? "null" : $"{r.name}(active={r.gameObject.activeInHierarchy},enabled={r.enabled},layer={r.gameObject.layer})";

        static void Swap(ref Vector3 a, ref Vector3 b) { var t = a; a = b; b = t; }

        /// <summary>Standing height of the default character (head top to feet), measured from the live model.</summary>
        public float MeasureStandingHeight(in Anchors a)
        {
            if (!a.HasHead) return 0;
            float torso = Vector3.Dot(a.Head - a.Pelvis, a.Up);
            if (torso <= 0.01f) torso = (a.Head - a.Pelvis).magnitude;
            float leg = a.HasLegs ? ((a.FootL - a.HipL).magnitude + (a.FootR - a.HipR).magnitude) * 0.5f : torso * 0.8f;
            return torso + leg;
        }
    }
}
