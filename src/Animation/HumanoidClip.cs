using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VRoidZeepkist.Avatar;
using VRoidZeepkist.Formats;

namespace VRoidZeepkist.Animation
{
    /// <summary>
    /// A Mixamo animation converted to Unity humanoid muscle space, sampled at a fixed rate.
    /// Muscle space is rig independent, so it can be applied to any VRM avatar.
    /// </summary>
    public sealed class HumanoidClip
    {
        public string Name;
        public float Length;
        public float FrameRate = 30f;
        public float[][] Muscles;
        public Vector3[] BodyPos;
        public Quaternion[] BodyRot;

        public int Frames => Muscles.Length;

        public void Sample(float time, ref HumanPose pose, bool loop = true)
        {
            if (pose.muscles == null || pose.muscles.Length != HumanTrait.MuscleCount) pose.muscles = new float[HumanTrait.MuscleCount];
            if (Frames == 1 || Length <= 0)
            {
                Array.Copy(Muscles[0], pose.muscles, pose.muscles.Length);
                pose.bodyPosition = BodyPos[0];
                pose.bodyRotation = BodyRot[0];
                return;
            }
            if (loop) time = Mathf.Repeat(time, Length); else time = Mathf.Clamp(time, 0, Length);
            float f = time * FrameRate;
            int a = Mathf.Clamp((int)f, 0, Frames - 1);
            int b = Mathf.Min(a + 1, Frames - 1);
            if (loop && b == Frames - 1 && a == b) b = 0;
            float t = f - a;
            var ma = Muscles[a]; var mb = Muscles[b];
            for (int i = 0; i < pose.muscles.Length; i++) pose.muscles[i] = ma[i] + (mb[i] - ma[i]) * t;
            pose.bodyPosition = Vector3.Lerp(BodyPos[a], BodyPos[b], t);
            pose.bodyRotation = Quaternion.Slerp(BodyRot[a], BodyRot[b], t);
        }

        /// <summary>Blends pose b into pose a by weight w (result in a).</summary>
        public static void Blend(ref HumanPose a, ref HumanPose b, float w)
        {
            if (w <= 0) return;
            for (int i = 0; i < a.muscles.Length; i++) a.muscles[i] += (b.muscles[i] - a.muscles[i]) * w;
            a.bodyPosition = Vector3.Lerp(a.bodyPosition, b.bodyPosition, w);
            a.bodyRotation = Quaternion.Slerp(a.bodyRotation, b.bodyRotation, w);
        }

        // ------------------------------------------------------------------ Mixamo FBX import

        public static HumanoidClip FromFbx(string path)
        {
            var fbx = FbxSkeletonClip.Load(FbxReader.Read(path), Path.GetFileName(path));
            if (fbx.UpAxis != 1) Plugin.Log.LogWarning($"{Path.GetFileName(path)}: up axis is not Y; the animation may be rotated.");

            var root = new GameObject("MixamoBake");
            root.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Avatar avatar = null;
            HumanPoseHandler handler = null;
            try
            {
                var tfs = new Transform[fbx.Bones.Count];
                for (int i = 0; i < tfs.Length; i++)
                {
                    var name = fbx.Bones[i].Name;
                    tfs[i] = new GameObject(string.IsNullOrEmpty(name) ? "bone" + i : name).transform;
                }
                for (int i = 0; i < tfs.Length; i++)
                {
                    var b = fbx.Bones[i];
                    tfs[i].SetParent(b.Parent >= 0 ? tfs[b.Parent] : root.transform, false);
                }

                var map = new Dictionary<HumanBodyBones, Transform>();
                for (int i = 0; i < tfs.Length; i++)
                    if (HumanoidUtil.Mixamo.TryGetValue(fbx.Bones[i].CleanName, out var hb) && !map.ContainsKey(hb)) map[hb] = tfs[i];
                if (!HumanoidUtil.HasRequired(map, out var missing))
                    throw new InvalidDataException($"Not a Mixamo skeleton (missing '{missing}'). Download the animation from mixamo.com as FBX.");

                // rest pose -> T-pose -> humanoid avatar
                for (int i = 0; i < tfs.Length; i++)
                {
                    var b = fbx.Bones[i];
                    tfs[i].localPosition = ToV(b.RestPos);
                    tfs[i].localRotation = ToQ(b.RestRot);
                    tfs[i].localScale = Vector3.one;
                }
                HumanoidUtil.EnforceTPose(root.transform, map);
                avatar = HumanoidUtil.BuildAvatar(root, map);
                if (avatar == null || !avatar.isValid) throw new InvalidDataException("Could not build a humanoid from the Mixamo skeleton.");
                handler = new HumanPoseHandler(avatar, root.transform);

                var clip = new HumanoidClip { Name = Path.GetFileNameWithoutExtension(path), Length = (float)fbx.Length };
                int frames = Mathf.Max(1, Mathf.CeilToInt(clip.Length * clip.FrameRate) + 1);
                clip.Muscles = new float[frames][];
                clip.BodyPos = new Vector3[frames];
                clip.BodyRot = new Quaternion[frames];
                var pos = new V3[tfs.Length];
                var rot = new Q[tfs.Length];
                var pose = new HumanPose();
                for (int f = 0; f < frames; f++)
                {
                    fbx.Sample(Math.Min(f / (double)clip.FrameRate, fbx.Length), pos, rot);
                    for (int i = 0; i < tfs.Length; i++)
                    {
                        tfs[i].localPosition = ToV(pos[i]);
                        tfs[i].localRotation = ToQ(rot[i]);
                    }
                    handler.GetHumanPose(ref pose);
                    clip.Muscles[f] = (float[])pose.muscles.Clone();
                    clip.BodyPos[f] = pose.bodyPosition;
                    clip.BodyRot[f] = pose.bodyRotation;
                }
                return clip;
            }
            finally
            {
                handler?.Dispose();
                if (avatar) UnityEngine.Object.Destroy(avatar);
                UnityEngine.Object.Destroy(root);
            }
        }

        static Vector3 ToV(V3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);
        static Quaternion ToQ(Q q) => new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
    }
}
