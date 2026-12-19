using UnityEngine;
using VRoidZeepkist.Animation;
using VRoidZeepkist.Avatar;

namespace VRoidZeepkist.Game
{
    public enum AvatarMode { Off, Seated, OnFoot }

    /// <summary>
    /// Drives one VRM avatar for one local soapbox. Purely visual: it only reads the game's objects,
    /// hides the default character's renderers on this machine and poses its own, collider-free model.
    /// </summary>
    [DefaultExecutionOrder(32000)]
    public sealed class AvatarDriver : MonoBehaviour
    {
        public GameRig Rig => _rig;
        public string AvatarFile;
        GameRig _rig;
        AvatarInstance _av;
        VrmTemplate _template;

        float _gameHeight;
        int _heightSamples;
        float _armMaxL, _armMaxR, _legMaxL, _legMaxR;
        Quaternion _headRestLocal = Quaternion.identity;
        bool _headRestSet;
        bool _wasDead;
        AvatarMode _lastMode;

        // on-foot state
        HumanPose _pose, _poseB;
        float _phase, _idleTime, _fallW, _airTime, _groundDist = 0.35f, _sitTime;
        Vector3 _facing;
        readonly RaycastHit[] _hits = new RaycastHit[16];

        public static AvatarDriver Create(GameRig rig, VrmTemplate template, string avatarFile)
        {
            var go = new GameObject("VRoidZeepkist_Driver");
            DontDestroyOnLoad(go); // removes itself when its soapbox is gone
            var d = go.AddComponent<AvatarDriver>();
            d.AvatarFile = avatarFile;
            d._template = template;
            d._rig = rig;
            d._av = new AvatarInstance(template, d._rig.AvatarLayer, go.transform);
            Plugin.Log.LogInfo($"Attached avatar '{template.Title}' to {(rig.IsLocal ? "your soapbox" : "online player")} '{rig.Name}' (layer {d._rig.AvatarLayer}, {d._av.Renderers.Length} renderers)");
            if (rig.IsLocal) try { d._rig.DumpHierarchy(); } catch (System.Exception e) { Plugin.Log.LogWarning("Hierarchy dump failed: " + e.Message); }
            d._pose = new HumanPose { muscles = new float[HumanTrait.MuscleCount] };
            d._poseB = new HumanPose { muscles = new float[HumanTrait.MuscleCount] };
            return d;
        }

        public VrmTemplate Template => _template;

        public void Dump()
        {
            _rig.DumpHierarchy();
            foreach (var r in _av.Renderers)
                if (r != null) Plugin.Log.LogInfo($"  avatar renderer {r.name}: enabled={r.enabled} active={r.gameObject.activeInHierarchy} layer={r.gameObject.layer} bounds={r.bounds.center}/{r.bounds.size} shader={(r.sharedMaterial != null ? r.sharedMaterial.shader.name : "none")}");
        }

        void OnDestroy()
        {
            _rig?.RestoreAll();
            _av?.Destroy();
        }

        float Scale
        {
            get
            {
                float target = Plugin.HeightOverride.Value > 0.05f ? Plugin.HeightOverride.Value
                             : _gameHeight > 0.05f ? _gameHeight : Plugin.FallbackHeight;
                target *= Mathf.Clamp(Plugin.HeightMultiplier.Value, 0.1f, 10f);
                return target / Mathf.Max(_av.Template.Height, 0.05f);
            }
        }

        int _errors;
        int _frames;
        Vector3 _lastPelvisLocal;
        bool _havePelvisLocal;
        public string DebugLine = "";
        /// <summary>On-foot mode: current speed (m/s) and which clips are playing, for the menu.</summary>
        public float CurrentSpeed;
        public string AnimationInfo = "";

        void LateUpdate()
        {
            if (_rig == null || !_rig.Alive || _av == null) { Destroy(gameObject); return; }
            try { Tick(); }
            catch (System.Exception e)
            {
                if (_errors++ < 5) Plugin.Log.LogError("Avatar update failed: " + e);
                DebugLine = "Error: " + e.Message;
                // never leave the player invisible: show the default character again
                _rig.RestoreAll();
            }
        }

        void Tick()
        {
            var mode = Plugin.Mode.Value;
            if (mode == AvatarMode.Off) { Destroy(gameObject); return; }

            bool dead = _rig.IsDead;
            var lib = Plugin.Animations;
            bool onFoot = mode == AvatarMode.OnFoot && !dead;
            _rig.ApplyHiding(mode == AvatarMode.OnFoot);

            bool shown = _rig.ShownByGame;
            _av.SetVisible(shown);
            if (!shown) { _rig.RestoreAll(); return; }

            bool haveAnchors = _rig.TryGetAnchors(out var a);
            var carT = _rig.CarTransform;
            if (haveAnchors && !dead) { _lastPelvisLocal = carT.InverseTransformPoint(a.Pelvis); _havePelvisLocal = true; }
            if (!haveAnchors && !dead)
            {
                // could not measure the default driver: sit in the soapbox using its own frame
                a = new Anchors
                {
                    Up = carT.up, Forward = carT.forward, Right = carT.right,
                    Pelvis = _havePelvisLocal ? carT.TransformPoint(_lastPelvisLocal) : carT.position + carT.up * 0.25f,
                };
                haveAnchors = true;
            }
            if (haveAnchors && !dead)
            {
                // the default character's height, averaged over the first frames
                if (_heightSamples < 30)
                {
                    float h = _rig.MeasureStandingHeight(a);
                    if (h > 0.2f && h < 5f)
                    {
                        _gameHeight = (_gameHeight * _heightSamples + h) / (_heightSamples + 1);
                        _heightSamples++;
                        if (_heightSamples == 30) Plugin.Log.LogInfo($"Default character height measured at {_gameHeight:0.000} m; avatar scale {Scale:0.000}");
                    }
                }
                if (!_headRestSet && a.HasHeadRotation)
                {
                    _headRestLocal = Quaternion.Inverse(Quaternion.LookRotation(a.Forward, a.Up)) * a.HeadRotation;
                    _headRestSet = true;
                }
            }

            float s = Scale;
            var root = _av.Root;
            root.localScale = Vector3.one * s;
            _av.Springs?.RestoreInitial();

            bool teleported = dead != _wasDead || mode != _lastMode;
            _wasDead = dead; _lastMode = mode;

            if (onFoot) SolveOnFoot(lib, s);
            else if (haveAnchors) SolveFromAnchors(a, s, dead, lib);
            else { root.position = carT.position; root.rotation = carT.rotation; _av.ResetHumanoidToRest(); }

            _frames++;
            DebugLine = $"{(_rig.IsLocal ? "You" : _rig.Name)} [{_av.Template.Title}]: avatar {(root.position - carT.position).magnitude:0.00} m from soapbox, scale {s:0.000}, measured {(_gameHeight > 0 ? _gameHeight.ToString("0.00") + " m" : "-")}, anchors {(haveAnchors ? "ok" : "none")}{(dead ? ", crashed" : "")}";
            if (_frames == 5 || _frames == 300) Plugin.Log.LogInfo("Avatar status: " + DebugLine + $", root {root.position}, car {carT.position}");

            if (_av.Springs != null)
            {
                if (!Plugin.SpringBones.Value) _av.Springs.RestoreInitial();
                else if (teleported) _av.Springs.Reset();
                else _av.Springs.Update(Time.deltaTime);
            }
            _av.UpdateBlink(Plugin.AutoBlink.Value);
        }

        // ------------------------------------------------------------------ in the soapbox / ragdoll

        void SolveFromAnchors(in Anchors a, float s, bool dead, AnimationLibrary lib)
        {
            var root = _av.Root;
            var bodyRot = Quaternion.LookRotation(a.Forward, a.Up);
            root.rotation = bodyRot;

            // base pose: optional Mixamo "Sit" clip, else the T-pose (limbs are aimed below)
            bool sitClip = !dead && lib?.Sit != null && _av.EnsurePoseHandler();
            if (sitClip)
            {
                _sitTime += Time.deltaTime;
                root.position = a.Pelvis;
                lib.Sit.Sample(_sitTime, ref _pose);
                _pose.bodyPosition.x = 0; _pose.bodyPosition.z = 0;
                _av.PoseHandler.SetHumanPose(ref _pose);
                root.rotation = bodyRot; // SetHumanPose leaves the root alone, but be safe
            }
            else _av.ResetHumanoidToRest();

            // place the avatar so its hip joints sit where the default character's hips are
            var off = Plugin.SeatOffset.Value;
            Vector3 legMid = LegMid();
            root.position += a.Pelvis + bodyRot * (off * s) - legMid;

            float reach = Mathf.Clamp(Plugin.ArmReach.Value, 0.5f, 1f);
            Vector3 up = a.Up, fwd = a.Forward, right = a.Right;

            // legs
            if (!sitClip)
            {
                if (a.HasLegs)
                {
                    _legMaxL = Mathf.Max(_legMaxL, (a.FootL - a.HipL).magnitude);
                    _legMaxR = Mathf.Max(_legMaxR, (a.FootR - a.HipR).magnitude);
                    AimLimb(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
                        a.FootL - a.HipL, _legMaxL, _av.LegLength * s, 0.97f, fwd + up * 0.3f);
                    AimLimb(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
                        a.FootR - a.HipR, _legMaxR, _av.LegLength * s, 0.97f, fwd + up * 0.3f);
                }
                else
                {
                    // generic seated legs: thighs forward, shins down
                    var dir = (fwd * 0.85f - up * 0.45f).normalized;
                    AimLimb(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, dir - right * 0.05f, 1, _av.LegLength * s, 0.8f, fwd + up);
                    AimLimb(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, dir + right * 0.05f, 1, _av.LegLength * s, 0.8f, fwd + up);
                }
                LevelFoot(HumanBodyBones.LeftFoot, HumanBodyBones.LeftLowerLeg, fwd, up);
                LevelFoot(HumanBodyBones.RightFoot, HumanBodyBones.RightLowerLeg, fwd, up);
            }

            // arms
            if (a.HasArms)
            {
                _armMaxL = Mathf.Max(_armMaxL, (a.HandL - a.ShoulderL).magnitude);
                _armMaxR = Mathf.Max(_armMaxR, (a.HandR - a.ShoulderR).magnitude);
                AimLimb(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
                    a.HandL - a.ShoulderL, _armMaxL, _av.ArmLength * s, reach, -up * 0.6f - fwd * 0.3f - right * 0.4f);
                AimLimb(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
                    a.HandR - a.ShoulderR, _armMaxR, _av.ArmLength * s, reach, -up * 0.6f - fwd * 0.3f + right * 0.4f);
            }
            else if (!sitClip)
            {
                // hands resting forward
                var dir = (fwd * 0.6f - up * 0.6f).normalized;
                AimLimb(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, dir - right * 0.2f, 1, _av.ArmLength * s, 0.8f, -up - right);
                AimLimb(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, dir + right * 0.2f, 1, _av.ArmLength * s, 0.8f, -up + right);
            }

            // head follows the default character's head (looking around, leaning)
            if (!dead && a.HasHeadRotation && _headRestSet)
            {
                var head = _av.Bone(HumanBodyBones.Head);
                if (head != null)
                {
                    var deltaLocal = Quaternion.Inverse(bodyRot) * a.HeadRotation * Quaternion.Inverse(_headRestLocal);
                    deltaLocal = Quaternion.RotateTowards(Quaternion.identity, deltaLocal, 60f);
                    var deltaWorld = bodyRot * deltaLocal * Quaternion.Inverse(bodyRot);
                    var neck = _av.Bone(HumanBodyBones.Neck);
                    if (neck != null)
                    {
                        var half = Quaternion.Slerp(Quaternion.identity, deltaWorld, 0.4f);
                        neck.rotation = half * neck.rotation;
                        head.rotation = Quaternion.Inverse(half) * deltaWorld * head.rotation;
                    }
                    else head.rotation = deltaWorld * head.rotation;
                }
            }
        }

        Vector3 LegMid()
        {
            var l = _av.Bone(HumanBodyBones.LeftUpperLeg);
            var r = _av.Bone(HumanBodyBones.RightUpperLeg);
            if (l != null && r != null) return (l.position + r.position) * 0.5f;
            return _av.Bone(HumanBodyBones.Hips).position;
        }

        /// <summary>
        /// Points an avatar limb the same way as the game's limb. The reach is proportional
        /// (fully stretched game limb = nearly stretched avatar limb), so different proportions still look natural.
        /// </summary>
        void AimLimb(HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones end, Vector3 gameVec, float gameMax,
                     float avatarLen, float reach, Vector3 pole)
        {
            var a = _av.Bone(upper); var b = _av.Bone(lower); var c = _av.Bone(end);
            if (a == null || b == null || c == null || gameVec.sqrMagnitude < 1e-8f) return;
            float ratio = gameMax > 1e-4f ? Mathf.Clamp(gameVec.magnitude / gameMax, 0.2f, 1f) : 1f;
            var target = a.position + gameVec.normalized * (avatarLen * ratio * reach);
            TwoBoneIK(a, b, c, target, pole);
        }

        static void TwoBoneIK(Transform a, Transform b, Transform c, Vector3 target, Vector3 pole)
        {
            Vector3 A = a.position;
            float la = (b.position - A).magnitude, lb = (c.position - b.position).magnitude;
            if (la < 1e-5f || lb < 1e-5f) return;
            Vector3 toT = target - A;
            float d = Mathf.Clamp(toT.magnitude, Mathf.Abs(la - lb) + 1e-4f, (la + lb) * 0.9999f);
            Vector3 n = toT.sqrMagnitude > 1e-10f ? toT.normalized : a.forward;
            float x = (la * la - lb * lb + d * d) / (2f * d);
            float h = Mathf.Sqrt(Mathf.Max(0f, la * la - x * x));
            Vector3 m = pole - Vector3.Dot(pole, n) * n;
            if (m.sqrMagnitude < 1e-8f) m = Vector3.Cross(n, Vector3.up);
            if (m.sqrMagnitude < 1e-8f) m = Vector3.Cross(n, Vector3.right);
            m.Normalize();
            Vector3 elbow = A + n * x + m * h;
            a.rotation = Quaternion.FromToRotation(b.position - A, elbow - A) * a.rotation;
            Vector3 end = A + n * d;
            b.rotation = Quaternion.FromToRotation(c.position - b.position, end - b.position) * b.rotation;
        }

        void LevelFoot(HumanBodyBones foot, HumanBodyBones shin, Vector3 fwd, Vector3 up)
        {
            // keep the sole roughly perpendicular to the shin, toes pointing forward
            var f = _av.Bone(foot);
            var toes = _av.Bone(foot == HumanBodyBones.LeftFoot ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
            if (f == null || toes == null) return;
            var cur = toes.position - f.position;
            if (cur.sqrMagnitude < 1e-8f) return;
            var want = Vector3.ProjectOnPlane(fwd, up).normalized * cur.magnitude - up * cur.magnitude * 0.25f;
            f.rotation = Quaternion.FromToRotation(cur, want) * f.rotation;
        }

        // ------------------------------------------------------------------ on foot (soapbox hidden)

        void SolveOnFoot(AnimationLibrary lib, float s)
        {
            var root = _av.Root;
            var car = _rig.CarTransform;
            var rb = _rig.Body;
            Vector3 up = car.up;
            Vector3 vel = _rig.Velocity;
            Vector3 planar = Vector3.ProjectOnPlane(vel, up);
            float speed = planar.magnitude;
            float dt = Time.deltaTime;

            // ground under the soapbox (ignoring the soapbox itself)
            Vector3 origin = car.position + up * 0.5f;
            int n = Physics.RaycastNonAlloc(origin, -up, _hits, 3f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; Vector3 ground = Vector3.zero; bool grounded = false;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.collider == null) continue;
                if (rb != null && h.rigidbody == rb) continue;
                if (h.transform.IsChildOf(_rig.HierarchyRoot) || h.transform.IsChildOf(car)) continue;
                if (h.distance < best) { best = h.distance; ground = h.point; grounded = true; }
            }
            if (grounded)
            {
                float gd = Vector3.Dot(car.position - ground, up);
                if (gd > 0.05f && gd < 1.5f) _groundDist = Mathf.Lerp(_groundDist, gd, 0.1f);
                _airTime = grounded && best < 0.5f + _groundDist + 0.4f ? 0 : _airTime + dt;
            }
            else _airTime += dt;
            Vector3 feet = car.position - up * _groundDist;

            // facing: direction of travel, or the soapbox's nose when standing still
            Vector3 want = speed > 0.6f ? planar / speed : Vector3.ProjectOnPlane(car.forward, up).normalized;
            if (want.sqrMagnitude < 1e-6f) want = Vector3.ProjectOnPlane(car.forward, up);
            if (_facing.sqrMagnitude < 1e-6f) _facing = want;
            _facing = Vector3.Slerp(_facing, want, 1f - Mathf.Exp(-12f * dt));
            _facing = Vector3.ProjectOnPlane(_facing, up);
            if (_facing.sqrMagnitude < 1e-6f) _facing = want;

            root.position = feet;
            root.rotation = Quaternion.LookRotation(_facing.normalized, up);

            bool clips = lib != null && (lib.HasLocomotion || lib.Idle != null) && _av.EnsurePoseHandler();
            if (!clips)
            {
                // no animations provided: stand with arms down
                _av.ResetHumanoidToRest();
                var fwd = root.forward; var r = root.right;
                AimLimb(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, -up - r * 0.15f, 1, _av.ArmLength * s, 0.98f, -fwd);
                AimLimb(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, -up + r * 0.15f, 1, _av.ArmLength * s, 0.98f, -fwd);
                return;
            }

            // --- locomotion blend: each clip has a speed (adjustable in the menu) where it plays fully and at
            // normal rate; between two of those speeds the clips cross-fade.
            float idleS = Mathf.Max(0f, Plugin.IdleSpeed.Value);
            float walkS = Mathf.Max(idleS + 0.05f, Plugin.WalkSpeed.Value);
            float runS = Mathf.Max(walkS + 0.05f, Plugin.RunSpeed.Value);
            float sprintS = Mathf.Max(runS + 0.05f, Plugin.SprintSpeed.Value);
            var walk = lib.Walk ?? lib.Run;
            var run = lib.Run ?? lib.Walk;
            var sprint = lib.Sprint ?? run;
            var idle = lib.Idle;

            HumanoidClip ca, cb; float w, natural;
            string na, nb;
            if (speed <= idleS) { ca = idle; cb = walk; w = 0; natural = walkS; na = "Idle"; nb = "Walk"; }
            else if (speed < walkS) { ca = idle; cb = walk; w = (speed - idleS) / (walkS - idleS); natural = walkS; na = "Idle"; nb = "Walk"; }
            else if (speed < runS) { ca = walk; cb = run; w = (speed - walkS) / (runS - walkS); natural = Mathf.Lerp(walkS, runS, w); na = "Walk"; nb = "Run"; }
            else { ca = run; cb = sprint; w = Mathf.Clamp01((speed - runS) / (sprintS - runS)); natural = Mathf.Lerp(runS, sprintS, w); na = "Run"; nb = "Sprint"; }
            if (ca == null && cb == null) { ca = cb = idle; w = 0; }
            if (ca == null) { ca = cb; w = 1; }
            if (cb == null) { cb = ca; w = 0; }
            if (ca == null) { _av.ResetHumanoidToRest(); return; }
            CurrentSpeed = speed;
            AnimationInfo = w < 0.02f ? na : w > 0.98f ? nb : $"{na} {Mathf.RoundToInt((1 - w) * 100)}% / {nb} {Mathf.RoundToInt(w * 100)}%";
            if (_airTime > 0.25f && lib.Fall != null) AnimationInfo = "Fall";

            float rate = Mathf.Clamp(speed / natural, 0.6f, Mathf.Max(1f, Plugin.MaxAnimationSpeed.Value));
            float cycle = Mathf.Lerp(ca == idle ? cb.Length : ca.Length, cb.Length, w);
            if (cycle > 0.01f) _phase = Mathf.Repeat(_phase + dt * rate / cycle, 1f);
            _idleTime += dt;

            SampleNormalized(ca, ca == idle ? -1 : _phase, ref _pose);
            if (cb != ca && w > 0.001f)
            {
                SampleNormalized(cb, cb == idle ? -1 : _phase, ref _poseB);
                HumanoidClip.Blend(ref _pose, ref _poseB, w);
            }

            // airborne
            float fallTarget = _airTime > 0.25f && lib.Fall != null ? 1f : 0f;
            _fallW = Mathf.MoveTowards(_fallW, fallTarget, dt * 5f);
            if (_fallW > 0.001f)
            {
                lib.Fall.Sample(_idleTime, ref _poseB);
                HumanoidClip.Blend(ref _pose, ref _poseB, _fallW);
            }

            _pose.bodyPosition.x = 0; _pose.bodyPosition.z = 0; // keep clips in place
            _av.PoseHandler.SetHumanPose(ref _pose);
            root.position = feet;
            root.rotation = Quaternion.LookRotation(_facing.normalized, up);

            UpdateFootsteps(speed, _airTime < 0.12f, runS);
        }

        // ------------------------------------------------------------------ footsteps

        bool _footDownL = true, _footDownR = true, _wasAirborne;
        float _lastStepL, _lastStepR;

        void UpdateFootsteps(float speed, bool grounded, float runSpeed)
        {
            if (!Plugin.Footsteps.Value || (!_rig.IsLocal && !Plugin.OtherPlayersFootsteps.Value)) return;
            var root = _av.Root;
            float h = _av.Template.Height;
            float lo = _av.RestFootY + 0.022f * h, hi = _av.RestFootY + 0.05f * h;
            float vol = Plugin.FootstepVolume.Value * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(speed / Mathf.Max(runSpeed, 0.1f)));
            float basePitch = Mathf.Clamp(Plugin.FootstepPitch.Value, 0.3f, 3f);
            float pitchL = basePitch;
            float pitchR = basePitch * (1f + Plugin.FootstepPitchDifference.Value);

            if (grounded && _wasAirborne)
            {
                // landing: both feet
                var lf = _av.Bone(HumanBodyBones.LeftFoot); var rf = _av.Bone(HumanBodyBones.RightFoot);
                if (lf != null) Footsteps.Play(lf.position, pitchL * 0.95f, vol);
                if (rf != null) Footsteps.Play(rf.position, pitchR * 0.95f, vol * 0.8f);
                _lastStepL = _lastStepR = Time.time;
            }
            _wasAirborne = !grounded;

            Step(HumanBodyBones.LeftFoot, ref _footDownL, ref _lastStepL, pitchL, vol, lo, hi, grounded && speed > 0.25f);
            Step(HumanBodyBones.RightFoot, ref _footDownR, ref _lastStepR, pitchR, vol, lo, hi, grounded && speed > 0.25f);
        }

        void Step(HumanBodyBones bone, ref bool down, ref float last, float pitch, float vol, float lo, float hi, bool allowed)
        {
            var f = _av.Bone(bone);
            if (f == null) return;
            float y = _av.Root.InverseTransformPoint(f.position).y;
            if (down) { if (y > hi) down = false; return; }
            if (y < lo)
            {
                down = true;
                if (allowed && Time.time - last > 0.12f)
                {
                    last = Time.time;
                    Footsteps.Play(f.position, pitch, vol);
                }
            }
        }

        void SampleNormalized(HumanoidClip c, float phase, ref HumanPose pose)
        {
            if (phase < 0) c.Sample(_idleTime, ref pose);
            else c.Sample(phase * c.Length, ref pose);
        }
    }
}
