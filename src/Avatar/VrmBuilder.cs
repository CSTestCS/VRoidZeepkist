using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VRoidZeepkist.Formats;

namespace VRoidZeepkist.Avatar
{
    /// <summary>A built VRM avatar, kept hidden and cloned for every local soapbox.</summary>
    public sealed class VrmTemplate
    {
        public string Title;
        public GameObject Root;               // inactive template
        public VrmData Data;
        public readonly Dictionary<HumanBodyBones, string> BonePaths = new Dictionary<HumanBodyBones, string>();
        public float Height = 1.6f;           // meters, unscaled
        public readonly List<UnityEngine.Object> OwnedAssets = new List<UnityEngine.Object>();
        public string FileName;
        public ShaderSet Shaders;
        public AvatarMaterialConfig Config;
        public readonly List<MaterialSlot> Slots = new List<MaterialSlot>();
        /// <summary>Geometry-affecting settings this template was built with, per material.</summary>
        public readonly Dictionary<string, string> BuiltGeometry = new Dictionary<string, string>();

        public sealed class MaterialSlot
        {
            public VrmData.MaterialData Data;
            public Material Material;
            public Texture2D Main, Emission;
        }

        /// <summary>Re-applies the (edited) material settings to the live materials, shared by every copy of this avatar.</summary>
        public void ApplyMaterialSettings()
        {
            foreach (var s in Slots)
                if (s.Material != null) Shaders.Configure(s.Material, s.Data, Config?.Get(s.Data.Name), s.Main, s.Emission);
        }

        /// <summary>True if a setting that changes the mesh differs from what this template was built with.</summary>
        public bool NeedsRebuild
        {
            get
            {
                if (Config == null) return false;
                foreach (var s in Slots)
                {
                    BuiltGeometry.TryGetValue(s.Data.Name, out var built);
                    if (Config.Get(s.Data.Name).GeometryKey != built) return true;
                }
                return false;
            }
        }

        public void Destroy()
        {
            if (Root) UnityEngine.Object.Destroy(Root);
            foreach (var a in OwnedAssets) if (a) UnityEngine.Object.Destroy(a);
            OwnedAssets.Clear();
        }
    }

    public static class VrmBuilder
    {
        static readonly Dictionary<string, HumanBodyBones> BoneNames = BuildBoneNames();

        static Dictionary<string, HumanBodyBones> BuildBoneNames()
        {
            var d = new Dictionary<string, HumanBodyBones>(StringComparer.OrdinalIgnoreCase);
            foreach (HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
                if (b != HumanBodyBones.LastBone) d[b.ToString()] = b;
            return d;
        }

        public static VrmTemplate Build(VrmData data, Transform holder, ShaderSet shaders, AvatarMaterialConfig config, string fileName)
        {
            var t = new VrmTemplate { Title = data.Title, Data = data, Shaders = shaders, Config = config, FileName = fileName };
            // geometry settings per material (VRM values with the user's overrides applied)
            var eff = new List<VrmData.MaterialData>();
            var hidden = new bool[data.Materials.Count];
            var trim = new bool[data.Materials.Count];
            for (int i = 0; i < data.Materials.Count; i++)
            {
                var src = data.Materials[i];
                var o = config?.Get(src.Name) ?? new MaterialOverride();
                eff.Add(new VrmData.MaterialData
                {
                    Name = src.Name, BaseColor = src.BaseColor, Image = src.Image,
                    Alpha = ShaderSet.EffectiveAlpha(src, o),
                    Cutoff = o.Cutoff >= 0 ? o.Cutoff : src.Cutoff,
                    DoubleSided = o.DoubleSided == TriState.Auto ? src.DoubleSided : o.DoubleSided == TriState.On,
                });
                hidden[i] = o.Hidden;
                trim[i] = o.TrimTransparent;
                t.BuiltGeometry[src.Name] = o.GeometryKey;
            }
            var root = new GameObject("VRoidAvatar_" + data.Title);
            root.SetActive(false);
            root.transform.SetParent(holder, false);
            t.Root = root;

            // ---- hierarchy
            var tfs = new Transform[data.Nodes.Count];
            for (int i = 0; i < data.Nodes.Count; i++) tfs[i] = new GameObject(data.Nodes[i].Name).transform;
            for (int i = 0; i < data.Nodes.Count; i++)
            {
                var n = data.Nodes[i];
                tfs[i].SetParent(n.Parent >= 0 ? tfs[n.Parent] : root.transform, false);
                tfs[i].localPosition = new Vector3(n.T[0], n.T[1], n.T[2]);
                tfs[i].localRotation = new Quaternion(n.R[0], n.R[1], n.R[2], n.R[3]);
                tfs[i].localScale = new Vector3(n.S[0], n.S[1], n.S[2]);
            }

            // ---- textures & materials
            var images = new Texture2D[data.Images.Count];
            var pixels = new Color32[data.Images.Count][];
            var widths = new int[data.Images.Count];
            for (int i = 0; i < images.Length; i++)
            {
                if (data.Images[i] == null) continue;
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { name = "vrm_tex" + i };
                if (!ImageConversion.LoadImage(tex, data.Images[i], false)) { UnityEngine.Object.Destroy(tex); continue; }
                tex.wrapMode = TextureWrapMode.Repeat;
                tex.filterMode = FilterMode.Bilinear;
                tex.anisoLevel = 2;
                images[i] = tex;
                widths[i] = tex.width;
                t.OwnedAssets.Add(tex);
            }
            bool NeedPixels(VrmData.MaterialData m) => m.Alpha != VrmData.AlphaMode.Opaque && m.Image >= 0 && m.Image < images.Length && images[m.Image] != null;
            for (int i = 0; i < eff.Count; i++)
                if (trim[i] && NeedPixels(eff[i]) && pixels[eff[i].Image] == null) pixels[eff[i].Image] = images[eff[i].Image].GetPixels32();

            var mats = new Material[data.Materials.Count];
            for (int i = 0; i < mats.Length; i++)
            {
                var md = data.Materials[i];
                var main = md.Image >= 0 && md.Image < images.Length ? images[md.Image] : null;
                var emis = md.EmissiveImage >= 0 && md.EmissiveImage < images.Length ? images[md.EmissiveImage] : null;
                mats[i] = shaders.Create(md, main, emis, config?.Get(md.Name));
                t.OwnedAssets.Add(mats[i]);
                t.Slots.Add(new VrmTemplate.MaterialSlot { Data = md, Material = mats[i], Main = main, Emission = emis });
            }
            var defaultMat = shaders.Create(new VrmData.MaterialData { Name = "default" }, null);
            t.OwnedAssets.Add(defaultMat);

            // ---- meshes
            var meshCache = new Dictionary<int, Mesh>();
            var meshMats = new Dictionary<int, Material[]>();
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int ni = 0; ni < data.Nodes.Count; ni++)
            {
                var node = data.Nodes[ni];
                if (node.Mesh < 0 || node.Mesh >= data.Meshes.Count) continue;
                var md = data.Meshes[node.Mesh];
                if (!meshCache.TryGetValue(node.Mesh, out var mesh))
                {
                    mesh = BuildMesh(md, eff, hidden, trim, pixels, widths, node.Skin >= 0 && node.Skin < data.Skins.Count, out var subMats);
                    meshCache[node.Mesh] = mesh;
                    var arr = new Material[subMats.Count];
                    for (int k = 0; k < arr.Length; k++) arr[k] = subMats[k] >= 0 && subMats[k] < mats.Length ? mats[subMats[k]] : defaultMat;
                    meshMats[node.Mesh] = arr;
                    t.OwnedAssets.Add(mesh);
                }

                // height measurement (vertices are in bind space == root space for VRM exports)
                for (int k = 1; k < md.Positions.Length; k += 3)
                {
                    if (md.Positions[k] < minY) minY = md.Positions[k];
                    if (md.Positions[k] > maxY) maxY = md.Positions[k];
                }

                var go = tfs[ni].gameObject;
                bool skinned = node.Skin >= 0 && node.Skin < data.Skins.Count;
                if (skinned || md.Morphs.Count > 0)
                {
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    if (skinned)
                    {
                        var skin = data.Skins[node.Skin];
                        var bones = new Transform[skin.Joints.Length];
                        var binds = new Matrix4x4[skin.Joints.Length];
                        for (int j = 0; j < bones.Length; j++)
                        {
                            bones[j] = tfs[skin.Joints[j]];
                            var m = new Matrix4x4();
                            for (int c = 0; c < 4; c++)
                                for (int r = 0; r < 4; r++)
                                    m[r, c] = skin.InverseBind[j * 16 + c * 4 + r];
                            binds[j] = m;
                        }
                        if (mesh.bindposes == null || mesh.bindposes.Length != binds.Length) mesh.bindposes = binds;
                        smr.bones = bones;
                        smr.rootBone = data.Humanoid.TryGetValue("hips", out var hips) ? tfs[hips] : bones.Length > 0 ? bones[0] : go.transform;
                    }
                    smr.sharedMesh = mesh;
                    smr.sharedMaterials = meshMats[node.Mesh];
                    smr.updateWhenOffscreen = true;
                    smr.quality = SkinQuality.Bone4;
                    smr.shadowCastingMode = ShadowCastingMode.On;
                }
                else
                {
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = meshMats[node.Mesh];
                }
            }
            if (maxY > minY) t.Height = maxY - minY;
            foreach (var tex in images) if (tex) tex.Apply(true, true); // upload and free the CPU copy

            // ---- humanoid bone paths
            foreach (var kv in data.Humanoid)
            {
                if (!BoneNames.TryGetValue(kv.Key, out var hb)) continue;
                t.BonePaths[hb] = PathOf(tfs[kv.Value], root.transform);
            }
            if (!t.BonePaths.ContainsKey(HumanBodyBones.Hips) || !t.BonePaths.ContainsKey(HumanBodyBones.Head))
                throw new InvalidOperationException("The VRM file has no usable humanoid bone mapping.");
            return t;
        }

        public static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Insert(0, x.name);
            return string.Join("/", parts.ToArray());
        }

        static float SampleAlpha(Color32[] px, int w, int h, float u, float v)
        {
            u -= Mathf.Floor(u); v -= Mathf.Floor(v);
            int x = Mathf.Clamp((int)(u * w), 0, w - 1);
            int y = Mathf.Clamp((int)(v * h), 0, h - 1);
            return px[y * w + x].a / 255f;
        }

        /// <summary>
        /// Builds a Unity mesh. Double-sided materials get a mirrored copy of their triangles
        /// (so they work with any shader), and fully transparent triangles of cut-out / blended
        /// materials are dropped (so they look right even if the shader cannot do transparency).
        /// </summary>
        static Mesh BuildMesh(VrmData.MeshData md, List<VrmData.MaterialData> materials, bool[] hidden, bool[] trim, Color32[][] pixels, int[] widths, bool skinned, out List<int> subMaterials)
        {
            int vc = md.VertexCount;
            var pos = new List<Vector3>(vc);
            var nrm = new List<Vector3>(vc);
            var uv = new List<Vector2>(vc);
            var bw = new List<BoneWeight>(vc);
            var srcIndex = new List<int>(vc); // original vertex for each output vertex
            var flipNormal = new List<bool>(vc);
            for (int i = 0; i < vc; i++)
            {
                pos.Add(new Vector3(md.Positions[i * 3], md.Positions[i * 3 + 1], md.Positions[i * 3 + 2]));
                nrm.Add(new Vector3(md.Normals[i * 3], md.Normals[i * 3 + 1], md.Normals[i * 3 + 2]));
                uv.Add(new Vector2(md.UV[i * 2], md.UV[i * 2 + 1]));
                bw.Add(MakeWeight(md, i));
                srcIndex.Add(i);
                flipNormal.Add(false);
            }

            var subs = new List<int[]>();
            subMaterials = new List<int>();
            foreach (var sm in md.SubMeshes)
            {
                var mat = sm.Material >= 0 && sm.Material < materials.Count ? materials[sm.Material] : null;
                var idx = sm.Indices;
                bool inRange = sm.Material >= 0 && sm.Material < materials.Count;
                if (inRange && hidden[sm.Material]) idx = new int[0];

                if (mat != null && inRange && trim[sm.Material] && mat.Alpha != VrmData.AlphaMode.Opaque && mat.Image >= 0 && mat.Image < pixels.Length && pixels[mat.Image] != null)
                {
                    var px = pixels[mat.Image];
                    int w = Mathf.Max(1, widths[mat.Image]);
                    int h = px.Length / w;
                    float threshold = mat.Alpha == VrmData.AlphaMode.Mask ? mat.Cutoff : 0.02f;
                    threshold /= Mathf.Max(mat.BaseColor[3], 0.001f);
                    var kept = new List<int>(idx.Length);
                    for (int k = 0; k + 2 < idx.Length; k += 3)
                    {
                        Vector2 a = uv[idx[k]], b = uv[idx[k + 1]], c = uv[idx[k + 2]];
                        float best = 0;
                        best = Mathf.Max(best, SampleAlpha(px, w, h, a.x, a.y));
                        best = Mathf.Max(best, SampleAlpha(px, w, h, b.x, b.y));
                        best = Mathf.Max(best, SampleAlpha(px, w, h, c.x, c.y));
                        var ctr = (a + b + c) / 3f;
                        best = Mathf.Max(best, SampleAlpha(px, w, h, ctr.x, ctr.y));
                        var ab = (a + b) * 0.5f; var bc = (b + c) * 0.5f; var ca = (c + a) * 0.5f;
                        best = Mathf.Max(best, SampleAlpha(px, w, h, ab.x, ab.y));
                        best = Mathf.Max(best, SampleAlpha(px, w, h, bc.x, bc.y));
                        best = Mathf.Max(best, SampleAlpha(px, w, h, ca.x, ca.y));
                        if (best >= threshold) { kept.Add(idx[k]); kept.Add(idx[k + 1]); kept.Add(idx[k + 2]); }
                    }
                    idx = kept.ToArray();
                }

                if (mat != null && mat.DoubleSided && idx.Length > 0)
                {
                    var remap = new Dictionary<int, int>();
                    var back = new int[idx.Length];
                    for (int k = 0; k < idx.Length; k++)
                    {
                        int v = idx[k];
                        if (!remap.TryGetValue(v, out var nv))
                        {
                            nv = pos.Count;
                            pos.Add(pos[v]); nrm.Add(-nrm[v]); uv.Add(uv[v]); bw.Add(bw[v]);
                            srcIndex.Add(srcIndex[v]); flipNormal.Add(true);
                            remap[v] = nv;
                        }
                        back[k] = nv;
                    }
                    for (int k = 0; k + 2 < back.Length; k += 3) { int tmp = back[k + 1]; back[k + 1] = back[k + 2]; back[k + 2] = tmp; }
                    var combined = new int[idx.Length * 2];
                    Array.Copy(idx, combined, idx.Length);
                    Array.Copy(back, 0, combined, idx.Length, back.Length);
                    idx = combined;
                }

                subs.Add(idx);
                subMaterials.Add(sm.Material);
            }

            var mesh = new Mesh { name = md.Name };
            if (pos.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(pos);
            mesh.SetNormals(nrm);
            mesh.SetUVs(0, uv);
            if (skinned) mesh.boneWeights = bw.ToArray();
            mesh.subMeshCount = subs.Count;
            for (int s = 0; s < subs.Count; s++) mesh.SetTriangles(subs[s], s, false);

            int outCount = pos.Count;
            foreach (var morph in md.Morphs)
            {
                var dp = new Vector3[outCount];
                var dn = new Vector3[outCount];
                for (int i = 0; i < outCount; i++)
                {
                    int s = srcIndex[i];
                    dp[i] = new Vector3(morph.DPos[s * 3], morph.DPos[s * 3 + 1], morph.DPos[s * 3 + 2]);
                    var n = new Vector3(morph.DNorm[s * 3], morph.DNorm[s * 3 + 1], morph.DNorm[s * 3 + 2]);
                    dn[i] = flipNormal[i] ? -n : n;
                }
                mesh.AddBlendShapeFrame(morph.Name, 100f, dp, dn, null);
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        static BoneWeight MakeWeight(VrmData.MeshData md, int i)
        {
            float w0 = md.Weights[i * 4], w1 = md.Weights[i * 4 + 1], w2 = md.Weights[i * 4 + 2], w3 = md.Weights[i * 4 + 3];
            float sum = w0 + w1 + w2 + w3;
            if (sum <= 1e-6f) { w0 = 1; sum = 1; }
            return new BoneWeight
            {
                boneIndex0 = md.Joints[i * 4], weight0 = w0 / sum,
                boneIndex1 = md.Joints[i * 4 + 1], weight1 = w1 / sum,
                boneIndex2 = md.Joints[i * 4 + 2], weight2 = w2 / sum,
                boneIndex3 = md.Joints[i * 4 + 3], weight3 = w3 / sum,
            };
        }
    }
}
