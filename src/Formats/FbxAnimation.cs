using System;
using System.Collections.Generic;

namespace VRoidZeepkist.Formats
{
    /// <summary>
    /// A skeleton + its baked animation, pulled out of an FBX file (e.g. a Mixamo download).
    /// All positions / rotations returned are already converted into Unity's left-handed space, in meters.
    /// </summary>
    public sealed class FbxSkeletonClip
    {
        public sealed class Curve
        {
            public double[] Times;  // seconds
            public double[] Values;

            public double Eval(double t)
            {
                int n = Times.Length;
                if (n == 0) return 0;
                if (t <= Times[0]) return Values[0];
                if (t >= Times[n - 1]) return Values[n - 1];
                int lo = 0, hi = n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) >> 1;
                    if (Times[mid] <= t) lo = mid; else hi = mid;
                }
                double span = Times[hi] - Times[lo];
                double f = span > 1e-12 ? (t - Times[lo]) / span : 0;
                return Values[lo] + (Values[hi] - Values[lo]) * f;
            }
        }

        public sealed class Bone
        {
            public string Name;      // as written in the file, e.g. "mixamorig:Hips"
            public string CleanName; // without namespace prefix, e.g. "Hips"
            public int Parent = -1;
            public V3 LclT, LclR, LclS = new V3(1, 1, 1);      // static values stored on the model (rest pose)
            public V3 AnimT, AnimR, AnimS = new V3(1, 1, 1);   // values used for channels without a curve
            public Q Pre = Q.Identity, Post = Q.Identity;
            public int RotationOrder;
            public readonly Curve[] T = new Curve[3], R = new Curve[3], S = new Curve[3];
            public V3 RestPos;  // unity space
            public Q RestRot;   // unity space
            public V3 RestScale = new V3(1, 1, 1);
            public bool Animated => T[0] != null || T[1] != null || T[2] != null || R[0] != null || R[1] != null || R[2] != null;
        }

        public readonly List<Bone> Bones = new List<Bone>();
        public double Length;
        public double PositionScale = 0.01;
        public int UpAxis = 1;
        public string SourceName;

        public int IndexOf(string cleanName)
        {
            for (int i = 0; i < Bones.Count; i++)
                if (string.Equals(Bones[i].CleanName, cleanName, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        static double Ch(Curve c, double def, double t) => c == null ? def : c.Eval(t);

        /// <summary>Local transform of a bone at time t (seconds) in FBX space.</summary>
        void LocalFbx(Bone b, double t, out V3 pos, out Q rot, out V3 scale)
        {
            pos = new V3(Ch(b.T[0], b.AnimT.X, t), Ch(b.T[1], b.AnimT.Y, t), Ch(b.T[2], b.AnimT.Z, t));
            var r = new V3(Ch(b.R[0], b.AnimR.X, t), Ch(b.R[1], b.AnimR.Y, t), Ch(b.R[2], b.AnimR.Z, t));
            rot = b.Pre * Q.FromFbxEuler(r.X, r.Y, r.Z, b.RotationOrder) * b.Post.Inverse();
            scale = new V3(Ch(b.S[0], b.AnimS.X, t), Ch(b.S[1], b.AnimS.Y, t), Ch(b.S[2], b.AnimS.Z, t));
        }

        public static V3 ToUnityPos(V3 p, double scale) => new V3(-p.X * scale, p.Y * scale, p.Z * scale);
        public static Q ToUnityRot(Q q) => new Q(q.X, -q.Y, -q.Z, q.W);

        /// <summary>Samples every bone's local transform (Unity space) at time t.</summary>
        public void Sample(double t, V3[] pos, Q[] rot)
        {
            for (int i = 0; i < Bones.Count; i++)
            {
                var b = Bones[i];
                LocalFbx(b, t, out var p, out var r, out _);
                pos[i] = ToUnityPos(p, PositionScale);
                rot[i] = ToUnityRot(r).Normalized();
            }
        }

        // ------------------------------------------------------------------ loading

        const double KTimeUnit = 46186158000.0;

        static string CleanObjectName(string raw)
        {
            if (raw == null) return "";
            int sep = raw.IndexOf("\0\u0001", StringComparison.Ordinal);
            if (sep >= 0) raw = raw.Substring(0, sep);        // binary: Name\0\x01Class
            int dc = raw.IndexOf("::", StringComparison.Ordinal);
            if (dc >= 0) raw = raw.Substring(dc + 2);          // ascii: Class::Name
            return raw;
        }

        public static string StripNamespace(string name)
        {
            int c = name.LastIndexOf(':');
            return c >= 0 ? name.Substring(c + 1) : name;
        }

        static void ReadProps70(FbxNode obj, Action<string, List<object>> visit)
        {
            var p70 = obj.Child("Properties70");
            if (p70 == null) return;
            foreach (var p in p70.ChildrenNamed("P"))
                if (p.Props.Count > 0) visit(FbxReader.S(p.Props[0]), p.Props);
        }

        static V3 Vec(List<object> props) => props.Count >= 7
            ? new V3(FbxReader.D(props[4]), FbxReader.D(props[5]), FbxReader.D(props[6]))
            : new V3();

        public static FbxSkeletonClip Load(FbxNode root, string sourceName)
        {
            var clip = new FbxSkeletonClip { SourceName = sourceName };

            var global = root.Child("GlobalSettings");
            if (global != null)
            {
                ReadProps70(global, (name, p) =>
                {
                    if (name == "UnitScaleFactor" && p.Count > 4) clip.PositionScale = FbxReader.D(p[4]) / 100.0;
                    if (name == "UpAxis" && p.Count > 4) clip.UpAxis = (int)FbxReader.L(p[4]);
                });
            }
            if (clip.PositionScale <= 0) clip.PositionScale = 0.01;

            var objects = root.Child("Objects");
            if (objects == null) throw new InvalidOperationException("FBX file has no Objects section");

            var models = new Dictionary<long, Bone>();
            var modelOrder = new List<long>();
            var curveNodes = new Dictionary<long, Dictionary<string, double>>(); // id -> default channel values
            var curves = new Dictionary<long, Curve>();

            foreach (var o in objects.Children)
            {
                if (o.Props.Count == 0) continue;
                long id = FbxReader.L(o.Props[0]);
                switch (o.Name)
                {
                    case "Model":
                    {
                        string type = o.Props.Count > 2 ? FbxReader.S(o.Props[2]) : "";
                        if (type == "Mesh" || type == "Camera" || type == "Light") break;
                        var b = new Bone { Name = CleanObjectName(FbxReader.S(o.Props.Count > 1 ? o.Props[1] : "")) };
                        b.CleanName = StripNamespace(b.Name);
                        V3 pre = new V3(), post = new V3();
                        ReadProps70(o, (name, p) =>
                        {
                            switch (name)
                            {
                                case "Lcl Translation": b.LclT = Vec(p); break;
                                case "Lcl Rotation": b.LclR = Vec(p); break;
                                case "Lcl Scaling": b.LclS = Vec(p); break;
                                case "PreRotation": pre = Vec(p); break;
                                case "PostRotation": post = Vec(p); break;
                                case "RotationOrder": if (p.Count > 4) b.RotationOrder = (int)FbxReader.L(p[4]); break;
                            }
                        });
                        b.AnimT = b.LclT; b.AnimR = b.LclR; b.AnimS = b.LclS;
                        b.Pre = Q.FromFbxEuler(pre.X, pre.Y, pre.Z, 0);
                        b.Post = Q.FromFbxEuler(post.X, post.Y, post.Z, 0);
                        models[id] = b;
                        modelOrder.Add(id);
                        break;
                    }
                    case "AnimationCurveNode":
                    {
                        var defs = new Dictionary<string, double>();
                        ReadProps70(o, (name, p) => { if (name.StartsWith("d|", StringComparison.Ordinal) && p.Count > 4) defs[name] = FbxReader.D(p[4]); });
                        curveNodes[id] = defs;
                        break;
                    }
                    case "AnimationCurve":
                    {
                        var kt = o.Child("KeyTime");
                        var kv = o.Child("KeyValueFloat") ?? o.Child("KeyValueDouble");
                        if (kt == null || kv == null || kt.Props.Count == 0 || kv.Props.Count == 0) break;
                        var times = FbxReader.DArr(kt.Props[0]);
                        var vals = FbxReader.DArr(kv.Props[0]);
                        if (times == null || vals == null) break;
                        int n = Math.Min(times.Length, vals.Length);
                        var c = new Curve { Times = new double[n], Values = new double[n] };
                        for (int i = 0; i < n; i++) { c.Times[i] = times[i] / KTimeUnit; c.Values[i] = vals[i]; }
                        curves[id] = c;
                        break;
                    }
                }
            }

            // ---- connections
            var parentOf = new Dictionary<long, long>();
            var curveToNode = new List<(long curve, long node, string prop)>();
            var nodeToModel = new List<(long node, long model, string prop)>();
            var conns = root.Child("Connections");
            if (conns != null)
            {
                foreach (var c in conns.ChildrenNamed("C"))
                {
                    if (c.Props.Count < 3) continue;
                    string kind = FbxReader.S(c.Props[0]);
                    long child = FbxReader.L(c.Props[1]);
                    long parent = FbxReader.L(c.Props[2]);
                    string prop = c.Props.Count > 3 ? FbxReader.S(c.Props[3]) : null;
                    if (kind == "OO" && models.ContainsKey(child) && models.ContainsKey(parent)) parentOf[child] = parent;
                    else if (kind == "OP" && curves.ContainsKey(child) && curveNodes.ContainsKey(parent)) curveToNode.Add((child, parent, prop));
                    else if (kind == "OP" && curveNodes.ContainsKey(child) && models.ContainsKey(parent)) nodeToModel.Add((child, parent, prop));
                }
            }

            // ---- order bones so that parents come first
            var index = new Dictionary<long, int>();
            var visiting = new HashSet<long>();
            void Add(long id)
            {
                if (index.ContainsKey(id) || visiting.Contains(id)) return;
                visiting.Add(id);
                if (parentOf.TryGetValue(id, out var p)) Add(p);
                index[id] = clip.Bones.Count;
                clip.Bones.Add(models[id]);
            }
            foreach (var id in modelOrder) Add(id);
            foreach (var kv in index)
                if (parentOf.TryGetValue(kv.Key, out var p)) clip.Bones[kv.Value].Parent = index[p];

            // ---- attach curves
            foreach (var (node, model, prop) in nodeToModel)
            {
                var b = models[model];
                Curve[] target = prop == "Lcl Translation" ? b.T : prop == "Lcl Rotation" ? b.R : prop == "Lcl Scaling" ? b.S : null;
                if (target == null) continue;
                var defs = curveNodes[node];
                // Defaults from the curve node override the model's static value for that channel
                if (defs.TryGetValue("d|X", out var dx) && defs.TryGetValue("d|Y", out var dy) && defs.TryGetValue("d|Z", out var dz))
                {
                    var v = new V3(dx, dy, dz);
                    if (target == b.T) b.AnimT = v; else if (target == b.R) b.AnimR = v; else b.AnimS = v;
                }
                foreach (var (curve, cnode, cprop) in curveToNode)
                {
                    if (cnode != node) continue;
                    int axis = cprop == "d|X" ? 0 : cprop == "d|Y" ? 1 : cprop == "d|Z" ? 2 : -1;
                    if (axis >= 0) target[axis] = curves[curve];
                }
            }

            // ---- time range (shift so the clip starts at 0)
            double tMin = double.MaxValue, tMax = double.MinValue;
            foreach (var c in curves.Values)
            {
                if (c.Times.Length == 0) continue;
                tMin = Math.Min(tMin, c.Times[0]);
                tMax = Math.Max(tMax, c.Times[c.Times.Length - 1]);
            }
            if (tMin == double.MaxValue) { tMin = 0; tMax = 0; }
            foreach (var c in curves.Values)
                for (int i = 0; i < c.Times.Length; i++) c.Times[i] -= tMin;
            clip.Length = tMax - tMin;

            // ---- rest pose: the static Lcl values of each model.
            // (Bind-pose matrices are deliberately ignored: Mixamo writes them in a different joint
            // convention than the animation curves. The Unity side straightens the rest pose into a T-pose.)
            foreach (var b in clip.Bones)
            {
                var rot = b.Pre * Q.FromFbxEuler(b.LclR.X, b.LclR.Y, b.LclR.Z, b.RotationOrder) * b.Post.Inverse();
                b.RestPos = ToUnityPos(b.LclT, clip.PositionScale);
                b.RestRot = ToUnityRot(rot).Normalized();
                b.RestScale = b.LclS;
            }
            return clip;
        }
    }
}
