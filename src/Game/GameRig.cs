using System.Collections.Generic;
using System.Linq;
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
    /// Wraps one soapbox driver: the local player's <see cref="SetupCar"/>, or an online player's ghost
    /// (<see cref="NetworkedZeepkistGhost"/> and its SetupModelCar). Finds the default character's renderers so they
    /// can be hidden (on this machine only), and measures where its torso, hands, feet and head are, alive or crashed.
    /// Nothing here changes gameplay, physics or anything that is sent over the network.
    /// All game fields are read by reflection (see <see cref="GameFields"/>).
    /// </summary>
    public sealed class GameRig
    {
        /// <summary>SetupCar (local) or SetupModelCar (online player).</summary>
        public readonly Component Setup;
        /// <summary>NetworkedZeepkistGhost for online players, null for the local player.</summary>
        public readonly Component Ghost;
        readonly HashSet<Renderer> _hidden = new HashSet<Renderer>();
        readonly List<Renderer> _scratch = new List<Renderer>();
        bool _swapSides;
        float _nextRefresh;
        bool _lastHideVehicle, _loggedExtras;
        Vector3 _lastPos, _velocity;
        int _velFrame = -1;
        bool _haveLastPos;

        GameRig(Component setup, Component ghost) { Setup = setup; Ghost = ghost; }

        public static GameRig ForLocal(SetupCar car) => new GameRig(car, null);

        public static GameRig ForGhost(NetworkedZeepkistGhost ghost)
        {
            var model = GameFields.Get<Component>(ghost, "ghostModel");
            return model != null ? new GameRig(model, ghost) : null;
        }

        public bool IsLocal => Ghost == null;
        public string Name => Ghost != null ? Ghost.name : Setup.name;
        public bool Alive => Setup != null && (Ghost == null || Ghost);

        // ---- game fields
        Component CC => IsLocal ? GameFields.Get<Component>(Setup, "cc") : null;
        Component Damage => IsLocal ? GameFields.Get<Component>(Setup, "characterDamage") : null;
        SkinnedMeshRenderer Character => GameFields.Get<SkinnedMeshRenderer>(Setup, "character");
        SkinnedMeshRenderer RagdollCharacter => IsLocal ? GameFields.Get<SkinnedMeshRenderer>(Setup, "ragdollCharacter") : null;
        MeshRenderer Soapbox => GameFields.Get<MeshRenderer>(Setup, "soapbox");
        Transform HatParent => GameFields.Get<Transform>(Setup, "hatParent");
        Component TheHat => GameFields.Get<Component>(Setup, "theHat");
        Component TheGlasses => GameFields.Get<Component>(Setup, "theGlasses");
        GameObject DeadRagdoll => IsLocal ? GameFields.Get<GameObject>(Setup, "deadRagdoll") : null;

        /// <summary>Limb pieces: SetupCar has lists ("leftArms"), SetupModelCar single renderers ("leftArm").</summary>
        List<Renderer> Limb(string listName, string singleName)
        {
            var l = new List<Renderer>();
            var o = GameFields.Get<object>(Setup, IsLocal ? listName : singleName);
            if (o is Renderer r) l.Add(r);
            else if (o is System.Collections.IEnumerable e) foreach (var x in e) if (x is Renderer rr && rr != null) l.Add(rr);
            return l;
        }
        List<Renderer> LeftArms => Limb("leftArms", "leftArm");
        List<Renderer> RightArms => Limb("rightArms", "rightArm");
        List<Renderer> LeftLegs => Limb("leftLegs", "leftLeg");
        List<Renderer> RightLegs => Limb("rightLegs", "rightLeg");

        /// <summary>The crashed character's pieces: top, bottom, left arm, right arm, left leg, right leg.</summary>
        Transform[] DeadParts()
        {
            if (IsLocal)
            {
                var d = Damage;
                if (d == null) return null;
                Transform T(string n) { var rb = GameFields.Get<Rigidbody>(d, n); return rb != null ? rb.transform : null; }
                return new[] { T("topRB"), T("bottomRB"), T("leftArmRB"), T("rightArmRB"), T("leftLegRB"), T("rightLegRB") };
            }
            Transform G(string n) => GameFields.Get<Transform>(Ghost, n);
            return new[] { G("visualTop"), G("visualBottom"), G("visualLeftArm"), G("visualRightArm"), G("visualLeftLeg"), G("visualRightLeg") };
        }

        /// <summary>Transform that moves like the soapbox.</summary>
        public Transform CarTransform
        {
            get
            {
                var cc = CC;
                return cc != null ? cc.transform : Setup.transform;
            }
        }

        /// <summary>Everything that belongs to this soapbox (for hiding and for ignoring it in ground checks).</summary>
        public Transform HierarchyRoot => Ghost != null ? Ghost.transform : Setup.transform;

        public Rigidbody Body => CC != null ? GameFields.Get<Rigidbody>(CC, "rb") : null;

        public Vector3 Velocity
        {
            get
            {
                var rb = Body;
                if (rb != null) return rb.velocity;
                // online players: derive from movement (smoothed)
                if (_velFrame != Time.frameCount)
                {
                    _velFrame = Time.frameCount;
                    var p = CarTransform.position;
                    if (_haveLastPos && Time.deltaTime > 1e-4f)
                    {
                        var v = (p - _lastPos) / Time.deltaTime;
                        if (v.magnitude > 200f) v = _velocity; // teleport / respawn
                        _velocity = Vector3.Lerp(_velocity, v, 1f - Mathf.Exp(-10f * Time.deltaTime));
                    }
                    _lastPos = p; _haveLastPos = true;
                }
                return _velocity;
            }
        }

        public bool IsDead => IsLocal ? GameFields.Get<bool>(Damage, "isdead") : GameFields.Get<bool>(Ghost, "isDead");

        /// <summary>For online players: false while the game itself hides them (spectating, hidden ghosts...).</summary>
        public bool ShownByGame
        {
            get
            {
                if (IsLocal) return true;
                if (!Setup.gameObject.activeInHierarchy) return false;
                var sb = Soapbox;
                return sb == null || (sb.enabled && sb.gameObject.activeInHierarchy);
            }
        }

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

        /// <summary>The skinned body of the default driver that is actually being drawn.</summary>
        public SkinnedMeshRenderer VisibleCharacter
        {
            get
            {
                var c = Character;
                if (Shown(c)) return c;
                var rag = RagdollCharacter;
                foreach (var smr in Setup.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                    if (Shown(smr) && smr != rag) return smr;
                var cc = CC;
                if (cc != null)
                    foreach (var smr in cc.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                        if (Shown(smr) && smr != rag) return smr;
                return c;
            }
        }

        // ------------------------------------------------------------------ hiding (client side only)

        static bool IsText(Renderer r)
        {
            foreach (var c in r.GetComponents<Component>())
                if (c != null && (c.GetType().Name.Contains("TextMesh") || c.GetType().Name.StartsWith("TMP"))) return true;
            return false;
        }

        void Collect(bool hideVehicle)
        {
            _scratch.Clear();
            void Add(Renderer r) { if (r != null) _scratch.Add(r); }
            void AddAll(Component c) { if (c != null) _scratch.AddRange(c.GetComponentsInChildren<Renderer>(true)); }

            var soapbox = Soapbox;
            Add(Character);
            Add(RagdollCharacter);
            foreach (var smr in Setup.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Add(smr);
            var cc = CC;
            if (cc != null) foreach (var smr in cc.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Add(smr);
            foreach (var r in LeftArms) Add(r);
            foreach (var r in RightArms) Add(r);
            foreach (var r in LeftLegs) Add(r);
            foreach (var r in RightLegs) Add(r);
            AddAll(HatParent);
            AddAll(TheHat);
            AddAll(TheGlasses);
            var dr = DeadRagdoll;
            if (dr != null) AddAll(dr.transform);
            var parts = DeadParts();
            if (parts != null)
                foreach (var t in parts)
                    if (t != null && (soapbox == null || !soapbox.transform.IsChildOf(t))) AddAll(t);

            var dmg = Damage;
            if (dmg != null)
            {
                Add(GameFields.Get<MeshRenderer>(dmg, "fakeLegL"));
                Add(GameFields.Get<MeshRenderer>(dmg, "fakeLegR"));
                var rends = GameFields.Get<List<Renderer>>(dmg, "ragdollBodyRends");
                if (rends != null) foreach (var r in rends) Add(r);
                var rt = GameFields.Get<Transform>(dmg, "ragdollTransform");
                // the ragdoll root, unless it is (or contains) the soapbox itself
                if (rt != null && (soapbox == null || !soapbox.transform.IsChildOf(rt))) AddAll(rt);
            }

            // Extra character pieces that are not in the game's limb lists: the face mesh (TalkingFace), the heart and
            // anything else attached to the character's skeleton.
            int before = _scratch.Count;
            bool InVehicle(Transform t) => soapbox != null && (t == soapbox.transform || t.IsChildOf(soapbox.transform) || soapbox.transform.IsChildOf(t));
            void AddAttached(SkinnedMeshRenderer smr)
            {
                if (smr == null || smr.bones == null) return;
                var bones = new HashSet<Transform>(smr.bones.Where(b => b != null));
                if (smr.rootBone != null) bones.Add(smr.rootBone);
                foreach (var b in bones)
                {
                    foreach (var r in b.GetComponents<Renderer>()) if (!IsText(r)) Add(r);
                    for (int i = 0; i < b.childCount; i++)
                    {
                        var child = b.GetChild(i);
                        if (bones.Contains(child) || InVehicle(child)) continue;
                        foreach (var r in child.GetComponentsInChildren<Renderer>(true)) if (!IsText(r)) Add(r);
                    }
                }
            }
            AddAttached(Character);
            AddAttached(RagdollCharacter);
            foreach (var face in HierarchyRoot.GetComponentsInChildren<TalkingFace>(true))
            {
                var ff = GameFields.Get<MeshFilter>(face, "faceFilter");
                if (ff != null) foreach (var r in ff.GetComponents<Renderer>()) Add(r);
                foreach (var r in face.GetComponents<Renderer>()) Add(r);
            }
            foreach (var r in HierarchyRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || IsText(r) || InVehicle(r.transform)) continue;
                var n = r.name.ToLowerInvariant();
                if (n.Contains("face") || n.Contains("heart") || n.Contains("eye") || n.Contains("mouth")) Add(r);
            }
            if (!_loggedExtras && IsLocal)
            {
                _loggedExtras = true;
                var extra = _scratch.Skip(before).Where(r => r != null).Select(r => r.name).Distinct().ToArray();
                if (extra.Length > 0) Plugin.Log.LogInfo($"Also hiding character pieces on '{Name}': {string.Join(", ", extra)}");
            }

            if (hideVehicle)
            {
                void AddVehicle(Component root)
                {
                    foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                        if ((r is MeshRenderer || r is SkinnedMeshRenderer || r is LineRenderer) && !IsText(r)) Add(r);
                }
                AddVehicle(HierarchyRoot);
                if (cc != null && !cc.transform.IsChildOf(HierarchyRoot)) AddVehicle(cc);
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

        static IEnumerable<Renderer> Rends(Transform t) => t != null ? t.GetComponentsInChildren<Renderer>(true) : new Renderer[0];

        static Vector3 Center(Transform t)
        {
            if (t == null) return Vector3.zero;
            var rb = t.GetComponent<Rigidbody>();
            if (rb != null) return rb.worldCenterOfMass;
            var r = t.GetComponentInChildren<Renderer>();
            return r != null ? r.bounds.center : t.position;
        }

        public bool TryGetAnchors(out Anchors a)
        {
            a = new Anchors();
            var car = CarTransform;
            if (car == null) return false;
            bool dead = IsDead;
            var parts = dead ? DeadParts() : null;
            bool deadParts = parts != null && parts[0] != null && parts[1] != null;
            if (dead && !deadParts) dead = false; // no ragdoll info: treat as seated

            Vector3 torso;
            if (dead)
                torso = (Center(parts[0]) + Center(parts[1])) * 0.5f;
            else
            {
                var ch = VisibleCharacter;
                torso = ch != null && ch.gameObject.activeInHierarchy ? ch.bounds.center : car.position + car.up * 0.5f;
                if (!Valid(torso) || (torso - car.position).sqrMagnitude > 16f) torso = car.position + car.up * 0.5f;
            }

            Vector3 sL, sR, hL, hR, pL, pR, fL, fR;
            bool arms, legs;
            if (dead)
            {
                arms = Limb(Rends(parts[2]), torso, out sL, out hL) & Limb(Rends(parts[3]), torso, out sR, out hR);
                legs = Limb(Rends(parts[4]), torso, out pL, out fL) & Limb(Rends(parts[5]), torso, out pR, out fR);
            }
            else
            {
                arms = Limb(LeftArms, torso, out sL, out hL) & Limb(RightArms, torso, out sR, out hR);
                legs = Limb(LeftLegs, torso, out pL, out fL) & Limb(RightLegs, torso, out pR, out fR);
            }

            // body frame
            Vector3 up, right;
            Vector3 pelvis = legs ? (pL + pR) * 0.5f : torso - car.up * 0.15f;
            Vector3 chest = arms ? (sL + sR) * 0.5f : torso + car.up * 0.15f;
            if (dead)
                up = Center(parts[0]) - Center(parts[1]);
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
            else if (dead)
            {
                a.HasHead = true; a.Head = Center(parts[0]) + up * 0.2f;
            }
            return true;
        }

        static bool Valid(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        /// <summary>Writes the soapbox hierarchy to the log so problems can be diagnosed from LogOutput.log.</summary>
        public void DumpHierarchy()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[VRoidZeepkist] {(IsLocal ? "SetupCar" : "Online player")} '{Name}' at {Setup.transform.position}, cc={(CC != null ? CC.name + " at " + CC.transform.position : "null")}");
            sb.AppendLine($"  character={Describe(Character)} ragdollCharacter={Describe(RagdollCharacter)} visible={Describe(VisibleCharacter)}");
            sb.AppendLine($"  arms L/R={LeftArms.Count}/{RightArms.Count} legs L/R={LeftLegs.Count}/{RightLegs.Count} hatParent={(HatParent != null ? HatParent.name : "null")} soapbox={Describe(Soapbox)} dead={IsDead}");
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
            Walk(HierarchyRoot, 0);
            if (CC != null && !CC.transform.IsChildOf(HierarchyRoot)) Walk(CC.transform, 0);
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
