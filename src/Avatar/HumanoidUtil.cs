using System.Collections.Generic;
using UnityEngine;

namespace VRoidZeepkist.Avatar
{
    public static class HumanoidUtil
    {
        static readonly HumanBodyBones[] Required =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
        };

        public static bool HasRequired(Dictionary<HumanBodyBones, Transform> bones, out string missing)
        {
            foreach (var b in Required)
                if (!bones.ContainsKey(b) || bones[b] == null) { missing = b.ToString(); return false; }
            missing = null;
            return true;
        }

        /// <summary>Builds a Mecanim humanoid avatar from the current (T-)pose of the hierarchy.</summary>
        public static UnityEngine.Avatar BuildAvatar(GameObject root, Dictionary<HumanBodyBones, Transform> bones)
        {
            if (!HasRequired(bones, out var missing))
            {
                Plugin.Log.LogWarning("Humanoid is missing bone " + missing);
                return null;
            }
            var human = new List<HumanBone>();
            foreach (var kv in bones)
            {
                if (kv.Value == null || (int)kv.Key >= HumanTrait.BoneName.Length) continue;
                var hb = new HumanBone { boneName = kv.Value.name, humanName = HumanTrait.BoneName[(int)kv.Key] };
                hb.limit.useDefaultValues = true;
                human.Add(hb);
            }
            var skeleton = new List<SkeletonBone>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                skeleton.Add(new SkeletonBone
                {
                    name = t.name,
                    position = t.localPosition,
                    rotation = t.localRotation,
                    scale = t.localScale,
                });
            }
            var desc = new HumanDescription
            {
                human = human.ToArray(),
                skeleton = skeleton.ToArray(),
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                armStretch = 0.05f,
                legStretch = 0.05f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
            avatar.name = root.name + "_Avatar";
            return avatar;
        }

        /// <summary>
        /// Straightens a skeleton into a proper T-pose (character facing +Z): spine up, arms out to
        /// the sides, legs straight down. Animation retargeting relies on both rigs being in a T-pose.
        /// </summary>
        public static void EnforceTPose(Transform root, Dictionary<HumanBodyBones, Transform> b)
        {
            var up = root.up; var right = root.right;
            void Aim(HumanBodyBones from, HumanBodyBones to, Vector3 dir)
            {
                if (!b.TryGetValue(from, out var f) || !b.TryGetValue(to, out var t) || f == null || t == null) return;
                var cur = t.position - f.position;
                if (cur.sqrMagnitude < 1e-10f) return;
                f.rotation = Quaternion.FromToRotation(cur, dir) * f.rotation;
            }
            HumanBodyBones Next(params HumanBodyBones[] options)
            {
                foreach (var o in options) if (b.ContainsKey(o)) return o;
                return HumanBodyBones.LastBone;
            }

            // spine chain
            var chain = new List<HumanBodyBones> { HumanBodyBones.Hips, HumanBodyBones.Spine };
            foreach (var x in new[] { HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head })
                if (b.ContainsKey(x)) chain.Add(x);
            for (int i = 1; i + 1 < chain.Count; i++) Aim(chain[i], chain[i + 1], up);

            foreach (var side in new[] { -1, 1 })
            {
                bool left = side < 0;
                var dir = right * side;
                var shoulder = left ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder;
                var upper = left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
                var lower = left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
                var hand = left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
                var finger = Next(left ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal,
                                  left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
                Aim(shoulder, upper, dir);
                Aim(upper, lower, dir);
                Aim(lower, hand, dir);
                if (finger != HumanBodyBones.LastBone) Aim(hand, finger, dir);

                var ul = left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg;
                var ll = left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg;
                var ft = left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot;
                Aim(ul, ll, -up);
                Aim(ll, ft, -up);
            }
        }

        /// <summary>Unity humanoid bone for a Mixamo joint name (namespace prefix already stripped).</summary>
        public static readonly Dictionary<string, HumanBodyBones> Mixamo = BuildMixamo();

        static Dictionary<string, HumanBodyBones> BuildMixamo()
        {
            var d = new Dictionary<string, HumanBodyBones>(System.StringComparer.OrdinalIgnoreCase)
            {
                { "Hips", HumanBodyBones.Hips }, { "Spine", HumanBodyBones.Spine }, { "Spine1", HumanBodyBones.Chest },
                { "Spine2", HumanBodyBones.UpperChest }, { "Neck", HumanBodyBones.Neck }, { "Head", HumanBodyBones.Head },
            };
            foreach (var s in new[] { "Left", "Right" })
            {
                bool l = s == "Left";
                d[s + "Shoulder"] = l ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder;
                d[s + "Arm"] = l ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
                d[s + "ForeArm"] = l ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
                d[s + "Hand"] = l ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
                d[s + "UpLeg"] = l ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg;
                d[s + "Leg"] = l ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg;
                d[s + "Foot"] = l ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot;
                d[s + "ToeBase"] = l ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes;
                string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Pinky" };
                string[] unityFingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
                string[] seg = { "Proximal", "Intermediate", "Distal" };
                for (int f = 0; f < 5; f++)
                    for (int k = 0; k < 3; k++)
                        if (System.Enum.TryParse<HumanBodyBones>(s + unityFingers[f] + seg[k], out var hb))
                            d[s + "Hand" + fingers[f] + (k + 1)] = hb;
            }
            return d;
        }
    }
}
