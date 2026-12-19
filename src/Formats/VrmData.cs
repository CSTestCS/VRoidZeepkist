using System;
using System.Collections.Generic;
using System.IO;

namespace VRoidZeepkist.Formats
{
    /// <summary>
    /// Everything we need from a .vrm file (VRM 0.x or 1.0), decoded into plain arrays and already converted to
    /// Unity's left-handed coordinates. Unity-free so it can be built on a worker thread and unit tested.
    /// </summary>
    public sealed class VrmData
    {
        public sealed class Node
        {
            public string Name;
            public int Parent = -1;
            public readonly List<int> Children = new List<int>();
            public float[] T = { 0, 0, 0 };
            public float[] R = { 0, 0, 0, 1 };
            public float[] S = { 1, 1, 1 };
            public int Mesh = -1, Skin = -1;
        }

        public sealed class SubMesh
        {
            public int[] Indices;
            public int Material;
        }

        public sealed class Morph
        {
            public string Name;
            public float[] DPos, DNorm;
        }

        public sealed class MeshData
        {
            public string Name;
            public float[] Positions, Normals, UV;
            public int[] Joints;     // 4 per vertex
            public float[] Weights;  // 4 per vertex
            public readonly List<SubMesh> SubMeshes = new List<SubMesh>();
            public readonly List<Morph> Morphs = new List<Morph>();
            public int VertexCount => Positions.Length / 3;
        }

        public sealed class SkinData
        {
            public int[] Joints;
            public float[] InverseBind; // 16 per joint, column-major, unity space
            public int Skeleton = -1;
        }

        public enum AlphaMode { Opaque, Mask, Blend }

        public sealed class MaterialData
        {
            public string Name;
            public float[] BaseColor = { 1, 1, 1, 1 }; // linear
            public int Image = -1;
            public AlphaMode Alpha;
            public float Cutoff = 0.5f;
            public bool DoubleSided;
            public float[] Emissive = { 0, 0, 0 };
            public int EmissiveImage = -1;
            public float EmissiveStrength = 1;
        }

        public sealed class SpringJoint
        {
            public int Node;
            public int Tail = -1;          // node index of the tail, or -1 for a virtual tail
            public float Stiffness = 1, GravityPower, DragForce = 0.4f, HitRadius = 0.02f;
            public float[] GravityDir = { 0, -1, 0 };
            public int[] ColliderGroups = new int[0];
        }

        public sealed class Collider
        {
            public int Node;
            public float[] Offset = { 0, 0, 0 };
            public float Radius;
            public bool Capsule;
            public float[] Tail = { 0, 0, 0 };
        }

        public sealed class ExpressionBind
        {
            public int Mesh = -1;   // glTF mesh index (VRM 0)
            public int Node = -1;   // node index (VRM 1)
            public int Index;       // morph target index
            public float Weight;    // 0..1
        }

        public bool IsVrm0;
        public string Title;
        public readonly List<Node> Nodes = new List<Node>();
        public readonly List<int> SceneRoots = new List<int>();
        public readonly List<MeshData> Meshes = new List<MeshData>();
        public readonly List<SkinData> Skins = new List<SkinData>();
        public readonly List<MaterialData> Materials = new List<MaterialData>();
        public readonly List<byte[]> Images = new List<byte[]>();
        public readonly Dictionary<string, int> Humanoid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public readonly List<SpringJoint> SpringJoints = new List<SpringJoint>();
        public readonly List<Collider> Colliders = new List<Collider>();
        public readonly List<int[]> ColliderGroups = new List<int[]>();
        public readonly List<ExpressionBind> Blink = new List<ExpressionBind>();

        // ------------------------------------------------------------------ coordinate conversion

        int _flip; // axis that is mirrored: 0 = X (glTF / VRM 1.0), 2 = Z (VRM 0.x)

        float[] Pos(float x, float y, float z)
        {
            var p = new[] { x, y, z };
            p[_flip] = -p[_flip];
            return p;
        }

        float[] Rot(float x, float y, float z, float w)
        {
            var q = new[] { x, y, z, w };
            for (int i = 0; i < 3; i++) if (i != _flip) q[i] = -q[i];
            return q;
        }

        void FlipVectors(float[] v)
        {
            if (v == null) return;
            for (int i = _flip; i < v.Length; i += 3) v[i] = -v[i];
        }

        void FlipMatrix(float[] m, int offset)
        {
            for (int c = 0; c < 4; c++)
                for (int r = 0; r < 4; r++)
                    if ((r == _flip) != (c == _flip)) m[offset + c * 4 + r] = -m[offset + c * 4 + r];
        }

        // ------------------------------------------------------------------ loading

        public static VrmData Load(string path) => Load(Gltf.Load(path), Path.GetFileNameWithoutExtension(path));

        public static VrmData Load(Gltf g, string fallbackTitle)
        {
            var d = new VrmData { Title = fallbackTitle };
            var ext = g.Extensions;
            var vrm0 = J.Obj(ext, "VRM");
            var vrm1 = J.Obj(ext, "VRMC_vrm");
            if (vrm0 == null && vrm1 == null) throw new InvalidDataException("This file is not a VRM avatar (no VRM extension found).");
            d.IsVrm0 = vrm1 == null;
            d._flip = d.IsVrm0 ? 2 : 0;

            var meta = d.IsVrm0 ? J.Obj(vrm0, "meta") : J.Obj(vrm1, "meta");
            var title = J.Str(meta, d.IsVrm0 ? "title" : "name");
            if (!string.IsNullOrEmpty(title)) d.Title = title;

            d.ReadNodes(g);
            d.ReadMeshes(g);
            d.ReadSkins(g);
            d.ReadMaterials(g, vrm0);
            d.ReadImages(g);
            d.ReadHumanoid(vrm0, vrm1);
            if (d.IsVrm0) d.ReadSprings0(vrm0); else d.ReadSprings1(J.Obj(ext, "VRMC_springBone"));
            d.ReadBlink(vrm0, vrm1);
            return d;
        }

        void ReadNodes(Gltf g)
        {
            var nodes = g.Nodes;
            var used = new HashSet<string>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                var node = new Node();
                string name = J.Str(n, "name");
                if (string.IsNullOrEmpty(name)) name = "node" + i;
                string unique = name;
                for (int k = 1; !used.Add(unique); k++) unique = name + "_" + k;
                node.Name = unique;
                node.Mesh = J.Int(n, "mesh", -1);
                node.Skin = J.Int(n, "skin", -1);

                var matrix = J.Floats(n, "matrix");
                if (matrix != null && matrix.Length == 16)
                {
                    var md = new double[16];
                    for (int k = 0; k < 16; k++) md[k] = matrix[k];
                    var q = Q.FromMatrix(md);
                    node.T = Pos(matrix[12], matrix[13], matrix[14]);
                    node.R = Rot((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                    node.S = new[]
                    {
                        (float)Math.Sqrt(matrix[0] * matrix[0] + matrix[1] * matrix[1] + matrix[2] * matrix[2]),
                        (float)Math.Sqrt(matrix[4] * matrix[4] + matrix[5] * matrix[5] + matrix[6] * matrix[6]),
                        (float)Math.Sqrt(matrix[8] * matrix[8] + matrix[9] * matrix[9] + matrix[10] * matrix[10]),
                    };
                }
                else
                {
                    var t = J.Floats(n, "translation");
                    var r = J.Floats(n, "rotation");
                    var s = J.Floats(n, "scale");
                    if (t != null && t.Length == 3) node.T = Pos(t[0], t[1], t[2]);
                    if (r != null && r.Length == 4) node.R = Rot(r[0], r[1], r[2], r[3]);
                    if (s != null && s.Length == 3) node.S = s;
                }
                Nodes.Add(node);
            }
            for (int i = 0; i < nodes.Count; i++)
            {
                var ch = J.Arr(nodes[i], "children");
                if (ch == null) continue;
                foreach (var c in ch)
                {
                    int ci = (int)(double)c;
                    if (ci < 0 || ci >= Nodes.Count) continue;
                    Nodes[ci].Parent = i;
                    Nodes[i].Children.Add(ci);
                }
            }
            var scenes = J.Arr(g.Root, "scenes");
            int sceneIndex = J.Int(g.Root, "scene", 0);
            var sceneNodes = scenes != null && sceneIndex < scenes.Count ? J.Arr(scenes[sceneIndex], "nodes") : null;
            if (sceneNodes != null) foreach (var n in sceneNodes) SceneRoots.Add((int)(double)n);
            else for (int i = 0; i < Nodes.Count; i++) if (Nodes[i].Parent < 0) SceneRoots.Add(i);
        }

        void ReadMeshes(Gltf g)
        {
            foreach (var m in g.Meshes)
            {
                var md = new MeshData { Name = J.Str(m, "name") ?? "mesh" };
                var prims = J.Arr(m, "primitives") ?? new List<object>();
                var targetNames = J.Arr(J.Obj(m, "extras"), "targetNames");

                // Do all primitives share one vertex buffer (typical UniVRM / VRoid export)?
                bool shared = prims.Count > 0;
                int pos0 = prims.Count > 0 ? J.Int(J.Obj(prims[0], "attributes"), "POSITION", -1) : -1;
                foreach (var p in prims)
                    if (J.Int(J.Obj(p, "attributes"), "POSITION", -1) != pos0) shared = false;

                var pos = new List<float>(); var nrm = new List<float>(); var uv = new List<float>();
                var jnt = new List<int>(); var wgt = new List<float>();
                int morphCount = 0;
                foreach (var p in prims) morphCount = Math.Max(morphCount, J.Arr(p, "targets")?.Count ?? 0);
                var mPos = new List<float>[morphCount]; var mNrm = new List<float>[morphCount];
                for (int k = 0; k < morphCount; k++) { mPos[k] = new List<float>(); mNrm[k] = new List<float>(); }

                for (int pi = 0; pi < prims.Count; pi++)
                {
                    var p = prims[pi];
                    var attr = J.Obj(p, "attributes");
                    int baseVertex = pos.Count / 3;
                    bool appendVerts = !shared || pi == 0;
                    int vcount = g.AccessorCount(J.Int(attr, "POSITION"));

                    if (appendVerts)
                    {
                        pos.AddRange(g.ReadFloats(J.Int(attr, "POSITION"), out _));
                        if (J.Has(attr, "NORMAL")) nrm.AddRange(g.ReadFloats(J.Int(attr, "NORMAL"), out _));
                        else nrm.AddRange(new float[vcount * 3]);
                        if (J.Has(attr, "TEXCOORD_0")) uv.AddRange(g.ReadFloats(J.Int(attr, "TEXCOORD_0"), out _));
                        else uv.AddRange(new float[vcount * 2]);
                        if (J.Has(attr, "JOINTS_0") && J.Has(attr, "WEIGHTS_0"))
                        {
                            jnt.AddRange(g.ReadInts(J.Int(attr, "JOINTS_0")));
                            wgt.AddRange(g.ReadFloats(J.Int(attr, "WEIGHTS_0"), out _));
                        }
                        else
                        {
                            jnt.AddRange(new int[vcount * 4]);
                            var w = new float[vcount * 4];
                            for (int k = 0; k < vcount; k++) w[k * 4] = 1;
                            wgt.AddRange(w);
                        }
                        var targets = J.Arr(p, "targets");
                        for (int k = 0; k < morphCount; k++)
                        {
                            var t = targets != null && k < targets.Count ? targets[k] : null;
                            if (t != null && J.Has(t, "POSITION")) mPos[k].AddRange(g.ReadFloats(J.Int(t, "POSITION"), out _));
                            else mPos[k].AddRange(new float[vcount * 3]);
                            if (t != null && J.Has(t, "NORMAL")) mNrm[k].AddRange(g.ReadFloats(J.Int(t, "NORMAL"), out _));
                            else mNrm[k].AddRange(new float[vcount * 3]);
                        }
                    }
                    else baseVertex = 0;

                    int[] idx;
                    if (J.Has(p, "indices")) idx = g.ReadInts(J.Int(p, "indices"));
                    else { idx = new int[vcount]; for (int k = 0; k < vcount; k++) idx[k] = k; }
                    int mode = J.Int(p, "mode", 4);
                    if (mode != 4) continue; // only triangle lists
                    for (int k = 0; k < idx.Length; k++) idx[k] += baseVertex;
                    // mirrored coordinates => flip winding
                    for (int k = 0; k + 2 < idx.Length; k += 3) { int tmp = idx[k + 1]; idx[k + 1] = idx[k + 2]; idx[k + 2] = tmp; }
                    md.SubMeshes.Add(new SubMesh { Indices = idx, Material = J.Int(p, "material", -1) });

                    if (targetNames == null) targetNames = J.Arr(J.Obj(p, "extras"), "targetNames");
                }

                md.Positions = pos.ToArray(); FlipVectors(md.Positions);
                md.Normals = nrm.ToArray(); FlipVectors(md.Normals);
                md.UV = uv.ToArray();
                for (int k = 1; k < md.UV.Length; k += 2) md.UV[k] = 1f - md.UV[k];
                md.Joints = jnt.ToArray();
                md.Weights = wgt.ToArray();
                for (int k = 0; k < morphCount; k++)
                {
                    var morph = new Morph
                    {
                        Name = targetNames != null && k < targetNames.Count && targetNames[k] is string s ? s : "morph" + k,
                        DPos = mPos[k].ToArray(),
                        DNorm = mNrm[k].ToArray(),
                    };
                    FlipVectors(morph.DPos);
                    FlipVectors(morph.DNorm);
                    md.Morphs.Add(morph);
                }
                // unique morph names (Unity requires them)
                var seen = new HashSet<string>();
                foreach (var mo in md.Morphs)
                {
                    string n = mo.Name;
                    for (int k = 1; !seen.Add(n); k++) n = mo.Name + "_" + k;
                    mo.Name = n;
                }
                Meshes.Add(md);
            }
        }

        void ReadSkins(Gltf g)
        {
            foreach (var s in g.Skins)
            {
                var sd = new SkinData { Skeleton = J.Int(s, "skeleton", -1) };
                var joints = J.Arr(s, "joints") ?? new List<object>();
                sd.Joints = new int[joints.Count];
                for (int i = 0; i < joints.Count; i++) sd.Joints[i] = (int)(double)joints[i];
                if (J.Has(s, "inverseBindMatrices"))
                {
                    sd.InverseBind = g.ReadFloats(J.Int(s, "inverseBindMatrices"), out _);
                }
                else
                {
                    sd.InverseBind = new float[16 * joints.Count];
                    for (int i = 0; i < joints.Count; i++) { sd.InverseBind[i * 16] = sd.InverseBind[i * 16 + 5] = sd.InverseBind[i * 16 + 10] = sd.InverseBind[i * 16 + 15] = 1; }
                }
                for (int i = 0; i < joints.Count; i++) FlipMatrix(sd.InverseBind, i * 16);
                Skins.Add(sd);
            }
        }

        void ReadMaterials(Gltf g, Dictionary<string, object> vrm0)
        {
            var mats = g.Materials;
            var props0 = J.Arr(vrm0, "materialProperties");
            var textures = g.Textures;
            for (int i = 0; i < mats.Count; i++)
            {
                var m = mats[i];
                var md = new MaterialData { Name = J.Str(m, "name") ?? "material" + i };
                string original = md.Name;
                var pbr = J.Obj(m, "pbrMetallicRoughness");
                var bc = J.Floats(pbr, "baseColorFactor");
                if (bc != null && bc.Length == 4) md.BaseColor = bc;
                var tex = J.Obj(pbr, "baseColorTexture");
                if (tex != null)
                {
                    int ti = J.Int(tex, "index", -1);
                    if (ti >= 0 && ti < textures.Count) md.Image = J.Int(textures[ti], "source", -1);
                }
                switch (J.Str(m, "alphaMode", "OPAQUE"))
                {
                    case "MASK": md.Alpha = AlphaMode.Mask; break;
                    case "BLEND": md.Alpha = AlphaMode.Blend; break;
                }
                md.Cutoff = (float)J.Num(m, "alphaCutoff", 0.5);
                md.DoubleSided = J.Bool(m, "doubleSided");
                var em = J.Floats(m, "emissiveFactor");
                if (em != null && em.Length == 3) md.Emissive = em;
                var etex = J.Obj(m, "emissiveTexture");
                if (etex != null)
                {
                    int ti = J.Int(etex, "index", -1);
                    if (ti >= 0 && ti < textures.Count) md.EmissiveImage = J.Int(textures[ti], "source", -1);
                }
                var es = J.Obj(J.Obj(m, "extensions"), "KHR_materials_emissive_strength");
                if (es != null) md.EmissiveStrength = (float)J.Num(es, "emissiveStrength", 1);

                // VRM 0.x stores the MToon settings separately; they are more reliable for cull / blend mode.
                if (props0 != null)
                {
                    foreach (var p in props0)
                    {
                        if (J.Str(p, "name") != md.Name) continue;
                        var fp = J.Obj(p, "floatProperties");
                        if (fp != null)
                        {
                            if (J.Has(fp, "_CullMode")) md.DoubleSided = J.Num(fp, "_CullMode") < 0.5;
                            if (J.Has(fp, "_BlendMode"))
                            {
                                int bm = (int)J.Num(fp, "_BlendMode");
                                md.Alpha = bm == 0 ? AlphaMode.Opaque : bm == 1 ? AlphaMode.Mask : AlphaMode.Blend;
                            }
                            if (J.Has(fp, "_Cutoff")) md.Cutoff = (float)J.Num(fp, "_Cutoff");
                        }
                        var tp = J.Obj(p, "textureProperties");
                        var vp = J.Obj(p, "vectorProperties");
                        if (tp != null && J.Has(tp, "_EmissionMap"))
                        {
                            int ti = J.Int(tp, "_EmissionMap", -1);
                            if (ti >= 0 && ti < textures.Count) md.EmissiveImage = J.Int(textures[ti], "source", -1);
                        }
                        var ec = J.Floats(vp, "_EmissionColor");
                        if (ec != null && ec.Length >= 3) md.Emissive = new[] { ec[0], ec[1], ec[2] };
                        if (md.Image < 0 && tp != null && J.Has(tp, "_MainTex"))
                        {
                            int ti = J.Int(tp, "_MainTex", -1);
                            if (ti >= 0 && ti < textures.Count) md.Image = J.Int(textures[ti], "source", -1);
                        }
                        break;
                    }
                }
                Materials.Add(md);
                md.Name = original; // VRM 0 property lookup above used the file's name; make it unique now
                for (int k = 1; Materials.Exists(x => x != md && x.Name == md.Name); k++) md.Name = original + "#" + k;
            }
        }

        void ReadImages(Gltf g)
        {
            foreach (var img in g.Images)
            {
                byte[] bytes = null;
                try
                {
                    if (J.Has(img, "bufferView")) bytes = g.BufferViewBytes(J.Int(img, "bufferView"));
                    else
                    {
                        var uri = J.Str(img, "uri");
                        if (uri != null && uri.StartsWith("data:", StringComparison.Ordinal))
                            bytes = Convert.FromBase64String(uri.Substring(uri.IndexOf(',') + 1));
                    }
                }
                catch { bytes = null; }
                Images.Add(bytes);
            }
        }

        void ReadHumanoid(Dictionary<string, object> vrm0, Dictionary<string, object> vrm1)
        {
            if (IsVrm0)
            {
                var bones = J.Arr(J.Obj(vrm0, "humanoid"), "humanBones");
                if (bones == null) return;
                foreach (var b in bones)
                {
                    var name = J.Str(b, "bone");
                    int node = J.Int(b, "node", -1);
                    if (name != null && node >= 0 && node < Nodes.Count) Humanoid[name] = node;
                }
            }
            else
            {
                var bones = J.Obj(J.Obj(vrm1, "humanoid"), "humanBones");
                if (bones == null) return;
                foreach (var kv in bones)
                {
                    int node = J.Int(kv.Value, "node", -1);
                    if (node < 0 || node >= Nodes.Count) continue;
                    // VRM 1.0 renamed the thumb bones; translate to the VRM 0 / Unity naming.
                    string name = kv.Key;
                    if (name.EndsWith("ThumbMetacarpal", StringComparison.Ordinal)) name = name.Replace("ThumbMetacarpal", "ThumbProximal");
                    else if (name.EndsWith("ThumbProximal", StringComparison.Ordinal)) name = name.Replace("ThumbProximal", "ThumbIntermediate");
                    Humanoid[name] = node;
                }
            }
        }

        void ReadSprings0(Dictionary<string, object> vrm0)
        {
            var sec = J.Obj(vrm0, "secondaryAnimation");
            if (sec == null) return;

            foreach (var cg in J.Arr(sec, "colliderGroups") ?? new List<object>())
            {
                int node = J.Int(cg, "node", -1);
                var list = new List<int>();
                foreach (var c in J.Arr(cg, "colliders") ?? new List<object>())
                {
                    var off = J.Obj(c, "offset");
                    // VRM 0 offsets were written by UniVRM with the Z axis reversed.
                    var col = new Collider
                    {
                        Node = node,
                        Offset = new[] { (float)J.Num(off, "x"), (float)J.Num(off, "y"), -(float)J.Num(off, "z") },
                        Radius = (float)J.Num(c, "radius"),
                    };
                    list.Add(Colliders.Count);
                    Colliders.Add(col);
                }
                ColliderGroups.Add(list.ToArray());
            }

            foreach (var bg in J.Arr(sec, "boneGroups") ?? new List<object>())
            {
                var gd = J.Obj(bg, "gravityDir");
                var groups = new List<int>();
                foreach (var x in J.Arr(bg, "colliderGroups") ?? new List<object>()) groups.Add((int)(double)x);
                var proto = new SpringJoint
                {
                    Stiffness = (float)J.Num(bg, "stiffiness", 1),
                    GravityPower = (float)J.Num(bg, "gravityPower", 0),
                    GravityDir = gd != null ? new[] { (float)J.Num(gd, "x"), (float)J.Num(gd, "y", -1), -(float)J.Num(gd, "z") } : new float[] { 0, -1, 0 },
                    DragForce = (float)J.Num(bg, "dragForce", 0.4),
                    HitRadius = (float)J.Num(bg, "hitRadius", 0.02),
                    ColliderGroups = groups.ToArray(),
                };
                foreach (var r in J.Arr(bg, "bones") ?? new List<object>())
                {
                    int root = (int)(double)r;
                    if (root >= 0 && root < Nodes.Count) AddSpringTree(root, proto);
                }
            }
        }

        void AddSpringTree(int node, SpringJoint proto)
        {
            var n = Nodes[node];
            SpringJoints.Add(new SpringJoint
            {
                Node = node,
                Tail = n.Children.Count > 0 ? n.Children[0] : -1,
                Stiffness = proto.Stiffness, GravityPower = proto.GravityPower, GravityDir = proto.GravityDir,
                DragForce = proto.DragForce, HitRadius = proto.HitRadius, ColliderGroups = proto.ColliderGroups,
            });
            foreach (var c in n.Children) AddSpringTree(c, proto);
        }

        void ReadSprings1(Dictionary<string, object> sb)
        {
            if (sb == null) return;
            foreach (var c in J.Arr(sb, "colliders") ?? new List<object>())
            {
                var shape = J.Obj(c, "shape");
                var sphere = J.Obj(shape, "sphere");
                var capsule = J.Obj(shape, "capsule");
                var s = sphere ?? capsule;
                var col = new Collider { Node = J.Int(c, "node", -1) };
                if (s != null)
                {
                    var off = J.Floats(s, "offset") ?? new float[] { 0, 0, 0 };
                    col.Offset = Pos(off[0], off[1], off[2]);
                    col.Radius = (float)J.Num(s, "radius");
                    if (capsule != null)
                    {
                        col.Capsule = true;
                        var tail = J.Floats(s, "tail") ?? new float[] { 0, 0, 0 };
                        col.Tail = Pos(tail[0], tail[1], tail[2]);
                    }
                }
                Colliders.Add(col);
            }
            foreach (var cg in J.Arr(sb, "colliderGroups") ?? new List<object>())
            {
                var list = new List<int>();
                foreach (var x in J.Arr(cg, "colliders") ?? new List<object>()) list.Add((int)(double)x);
                ColliderGroups.Add(list.ToArray());
            }
            foreach (var spring in J.Arr(sb, "springs") ?? new List<object>())
            {
                var groups = new List<int>();
                foreach (var x in J.Arr(spring, "colliderGroups") ?? new List<object>()) groups.Add((int)(double)x);
                var joints = J.Arr(spring, "joints") ?? new List<object>();
                for (int i = 0; i + 1 < joints.Count; i++)
                {
                    var j = joints[i];
                    var gd = J.Floats(j, "gravityDir") ?? new float[] { 0, -1, 0 };
                    SpringJoints.Add(new SpringJoint
                    {
                        Node = J.Int(j, "node", -1),
                        Tail = J.Int(joints[i + 1], "node", -1),
                        Stiffness = (float)J.Num(j, "stiffness", 1),
                        GravityPower = (float)J.Num(j, "gravityPower", 0),
                        GravityDir = Pos(gd[0], gd[1], gd[2]),
                        DragForce = (float)J.Num(j, "dragForce", 0.5),
                        HitRadius = (float)J.Num(j, "hitRadius", 0),
                        ColliderGroups = groups.ToArray(),
                    });
                }
            }
            SpringJoints.RemoveAll(j => j.Node < 0 || j.Node >= Nodes.Count);
        }

        void ReadBlink(Dictionary<string, object> vrm0, Dictionary<string, object> vrm1)
        {
            if (IsVrm0)
            {
                foreach (var grp in J.Arr(J.Obj(vrm0, "blendShapeMaster"), "blendShapeGroups") ?? new List<object>())
                {
                    var preset = (J.Str(grp, "presetName") ?? "").ToLowerInvariant();
                    if (preset != "blink") continue;
                    foreach (var b in J.Arr(grp, "binds") ?? new List<object>())
                        Blink.Add(new ExpressionBind { Mesh = J.Int(b, "mesh", -1), Index = J.Int(b, "index"), Weight = (float)J.Num(b, "weight", 100) / 100f });
                    break;
                }
            }
            else
            {
                var blink = J.Obj(J.Obj(J.Obj(vrm1, "expressions"), "preset"), "blink");
                foreach (var b in J.Arr(blink, "morphTargetBinds") ?? new List<object>())
                    Blink.Add(new ExpressionBind { Node = J.Int(b, "node", -1), Index = J.Int(b, "index"), Weight = (float)J.Num(b, "weight", 1) });
            }
        }
    }
}
