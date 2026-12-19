using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRoidZeepkist.Avatar
{
    /// <summary>One live copy of the VRM avatar, with its humanoid bones, rest pose, spring bones and blinking.</summary>
    public sealed class AvatarInstance
    {
        public readonly GameObject Go;
        public readonly Transform Root;
        public readonly VrmTemplate Template;
        public readonly Dictionary<HumanBodyBones, Transform> Bones = new Dictionary<HumanBodyBones, Transform>();
        readonly Dictionary<Transform, Quaternion> _restLocalRot = new Dictionary<Transform, Quaternion>();
        readonly Dictionary<Transform, Vector3> _restLocalPos = new Dictionary<Transform, Vector3>();
        readonly List<Transform> _humanOrdered = new List<Transform>();
        public readonly Renderer[] Renderers;
        public SpringBones Springs;
        public UnityEngine.Avatar MecanimAvatar;
        public HumanPoseHandler PoseHandler;

        // rest-pose measurements in root space (unscaled)
        public Vector3 RestHips, RestLegMid, RestHead;
        public float ArmLength, LegLength;
        public float RestFootY = 0.08f;   // foot bone height above the ground in the T-pose (root space)

        readonly List<(SkinnedMeshRenderer smr, int index, float weight)> _blink = new List<(SkinnedMeshRenderer, int, float)>();
        float _nextBlink, _blinkT = -1;

        public AvatarInstance(VrmTemplate template, int layer, Transform parent)
        {
            Template = template;
            Go = UnityEngine.Object.Instantiate(template.Root);
            Go.name = template.Root.name;
            Root = Go.transform;
            Root.SetParent(parent, false);
            Root.position = Vector3.zero;
            Root.rotation = Quaternion.identity;
            Root.localScale = Vector3.one;
            foreach (var t in Go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            Renderers = Go.GetComponentsInChildren<Renderer>(true);

            foreach (var kv in template.BonePaths)
            {
                var b = Root.Find(kv.Value);
                if (b != null) Bones[kv.Key] = b;
            }
            foreach (var t in Go.GetComponentsInChildren<Transform>(true))
            {
                _restLocalRot[t] = t.localRotation;
                _restLocalPos[t] = t.localPosition;
            }
            foreach (HumanBodyBones hb in Enum.GetValues(typeof(HumanBodyBones)))
                if (hb != HumanBodyBones.LastBone && Bones.TryGetValue(hb, out var t)) _humanOrdered.Add(t);
            _humanOrdered.Sort((a, b) => Depth(a).CompareTo(Depth(b)));

            RestHips = Root.InverseTransformPoint(Bones[HumanBodyBones.Hips].position);
            RestHead = Root.InverseTransformPoint(Bones[HumanBodyBones.Head].position);
            RestLegMid = RestHips;
            if (Bones.TryGetValue(HumanBodyBones.LeftUpperLeg, out var lul) && Bones.TryGetValue(HumanBodyBones.RightUpperLeg, out var rul))
                RestLegMid = Root.InverseTransformPoint((lul.position + rul.position) * 0.5f);
            if (Bones.TryGetValue(HumanBodyBones.LeftFoot, out var lf)) RestFootY = Root.InverseTransformPoint(lf.position).y;
            ArmLength = ChainLength(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
            LegLength = ChainLength(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);

            // node index -> transform, for spring bones and expressions
            var nodes = new Dictionary<int, Transform>();
            var data = template.Data;
            var byName = new Dictionary<string, Transform>();
            foreach (var t in Go.GetComponentsInChildren<Transform>(true)) byName[t.name] = t;
            for (int i = 0; i < data.Nodes.Count; i++)
                if (byName.TryGetValue(data.Nodes[i].Name, out var t)) nodes[i] = t;

            try { Springs = new SpringBones(Root, data, nodes); }
            catch (Exception e) { Plugin.Log.LogWarning("Spring bones disabled: " + e.Message); Springs = null; }

            foreach (var b in data.Blink)
            {
                if (b.Node >= 0)
                {
                    if (nodes.TryGetValue(b.Node, out var t) && t.GetComponent<SkinnedMeshRenderer>() is SkinnedMeshRenderer smr) AddBlink(smr, b.Index, b.Weight);
                }
                else if (b.Mesh >= 0)
                {
                    for (int i = 0; i < data.Nodes.Count; i++)
                        if (data.Nodes[i].Mesh == b.Mesh && nodes.TryGetValue(i, out var t) && t.GetComponent<SkinnedMeshRenderer>() is SkinnedMeshRenderer smr)
                            AddBlink(smr, b.Index, b.Weight);
                }
            }
            _nextBlink = Time.time + UnityEngine.Random.Range(1f, 4f);
            Go.SetActive(true);
        }

        void AddBlink(SkinnedMeshRenderer smr, int index, float weight)
        {
            if (smr.sharedMesh != null && index >= 0 && index < smr.sharedMesh.blendShapeCount) _blink.Add((smr, index, weight));
        }

        static int Depth(Transform t) { int d = 0; for (; t != null; t = t.parent) d++; return d; }

        float ChainLength(HumanBodyBones a, HumanBodyBones b, HumanBodyBones c)
        {
            if (!Bones.TryGetValue(a, out var ta) || !Bones.TryGetValue(b, out var tb) || !Bones.TryGetValue(c, out var tc)) return 0.5f;
            return (Root.InverseTransformPoint(tb.position) - Root.InverseTransformPoint(ta.position)).magnitude +
                   (Root.InverseTransformPoint(tc.position) - Root.InverseTransformPoint(tb.position)).magnitude;
        }

        public Transform Bone(HumanBodyBones b) => Bones.TryGetValue(b, out var t) ? t : null;

        /// <summary>Puts every humanoid bone back into the T-pose (local space).</summary>
        public void ResetHumanoidToRest()
        {
            foreach (var t in _humanOrdered)
            {
                t.localRotation = _restLocalRot[t];
                t.localPosition = _restLocalPos[t];
            }
        }

        /// <summary>Mecanim avatar + pose handler, used for Mixamo retargeting (built on first use).</summary>
        public bool EnsurePoseHandler()
        {
            if (PoseHandler != null) return true;
            try
            {
                var savedPos = Root.position; var savedRot = Root.rotation; var savedScale = Root.localScale;
                Root.position = Vector3.zero; Root.rotation = Quaternion.identity; Root.localScale = Vector3.one;
                Springs?.RestoreInitial();
                ResetHumanoidToRest();
                MecanimAvatar = HumanoidUtil.BuildAvatar(Root.gameObject, Bones);
                Root.position = savedPos; Root.rotation = savedRot; Root.localScale = savedScale;
                if (MecanimAvatar == null || !MecanimAvatar.isValid || !MecanimAvatar.isHuman)
                {
                    Plugin.Log.LogWarning("Could not build a humanoid avatar for " + Template.Title);
                    return false;
                }
                PoseHandler = new HumanPoseHandler(MecanimAvatar, Root);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Building humanoid avatar failed: " + e);
                return false;
            }
        }

        public void SetVisible(bool visible)
        {
            foreach (var r in Renderers) if (r) r.enabled = visible;
        }

        public void UpdateBlink(bool enabled)
        {
            if (_blink.Count == 0) return;
            float w = 0;
            if (enabled)
            {
                if (_blinkT < 0 && Time.time >= _nextBlink) _blinkT = 0;
                if (_blinkT >= 0)
                {
                    _blinkT += Time.deltaTime;
                    const float close = 0.06f, hold = 0.04f, open = 0.1f;
                    if (_blinkT < close) w = _blinkT / close;
                    else if (_blinkT < close + hold) w = 1;
                    else if (_blinkT < close + hold + open) w = 1 - (_blinkT - close - hold) / open;
                    else { _blinkT = -1; _nextBlink = Time.time + UnityEngine.Random.Range(2f, 6f); }
                }
            }
            foreach (var (smr, index, weight) in _blink) if (smr) smr.SetBlendShapeWeight(index, w * weight * 100f);
        }

        public void Destroy()
        {
            if (Go) UnityEngine.Object.Destroy(Go);
            if (MecanimAvatar) UnityEngine.Object.Destroy(MecanimAvatar);
            PoseHandler?.Dispose();
            PoseHandler = null;
        }
    }
}
