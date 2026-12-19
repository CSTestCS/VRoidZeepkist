using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VRoidZeepkist.Formats
{
    /// <summary>
    /// Reads a binary glTF (.glb / .vrm) container and decodes accessors into plain arrays.
    /// Contains no Unity types so it can be tested outside the game.
    /// </summary>
    public sealed class Gltf
    {
        public Dictionary<string, object> Root;
        public byte[] Bin;
        readonly List<byte[]> _buffers = new List<byte[]>();

        public List<object> Nodes => J.Arr(Root, "nodes") ?? new List<object>();
        public List<object> Meshes => J.Arr(Root, "meshes") ?? new List<object>();
        public List<object> Skins => J.Arr(Root, "skins") ?? new List<object>();
        public List<object> Materials => J.Arr(Root, "materials") ?? new List<object>();
        public List<object> Textures => J.Arr(Root, "textures") ?? new List<object>();
        public List<object> Images => J.Arr(Root, "images") ?? new List<object>();
        public List<object> Accessors => J.Arr(Root, "accessors") ?? new List<object>();
        public Dictionary<string, object> Extensions => J.Obj(Root, "extensions");

        public static Gltf Load(string path) => Load(File.ReadAllBytes(path));

        public static Gltf Load(byte[] data)
        {
            var g = new Gltf();
            if (data.Length >= 12 && data[0] == (byte)'g' && data[1] == (byte)'l' && data[2] == (byte)'T' && data[3] == (byte)'F')
            {
                int length = BitConverter.ToInt32(data, 8);
                int pos = 12;
                string json = null;
                while (pos + 8 <= Math.Min(length, data.Length))
                {
                    int chunkLen = BitConverter.ToInt32(data, pos);
                    uint chunkType = BitConverter.ToUInt32(data, pos + 4);
                    pos += 8;
                    if (chunkType == 0x4E4F534A) json = Encoding.UTF8.GetString(data, pos, chunkLen);
                    else if (chunkType == 0x004E4942)
                    {
                        g.Bin = new byte[chunkLen];
                        Buffer.BlockCopy(data, pos, g.Bin, 0, chunkLen);
                    }
                    pos += chunkLen;
                }
                if (json == null) throw new InvalidDataException("GLB file has no JSON chunk");
                g.Root = (Dictionary<string, object>)Json.Parse(json);
            }
            else
            {
                g.Root = (Dictionary<string, object>)Json.Parse(Encoding.UTF8.GetString(data));
            }

            foreach (var b in J.Arr(g.Root, "buffers") ?? new List<object>())
            {
                string uri = J.Str(b, "uri");
                if (uri == null) g._buffers.Add(g.Bin);
                else if (uri.StartsWith("data:", StringComparison.Ordinal))
                    g._buffers.Add(Convert.FromBase64String(uri.Substring(uri.IndexOf(',') + 1)));
                else throw new InvalidDataException("External buffer files are not supported; export as .vrm / .glb");
            }
            return g;
        }

        public ArraySegment<byte> BufferView(int index)
        {
            var bv = J.Arr(Root, "bufferViews")[index];
            var buf = _buffers[J.Int(bv, "buffer")];
            return new ArraySegment<byte>(buf, J.Int(bv, "byteOffset"), J.Int(bv, "byteLength"));
        }

        public byte[] BufferViewBytes(int index)
        {
            var seg = BufferView(index);
            var r = new byte[seg.Count];
            Buffer.BlockCopy(seg.Array, seg.Offset, r, 0, seg.Count);
            return r;
        }

        public static int ComponentCount(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                case "MAT2": return 4;
                case "MAT3": return 9;
                case "MAT4": return 16;
                default: throw new InvalidDataException("Unknown accessor type " + type);
            }
        }

        static int ComponentSize(int componentType)
        {
            switch (componentType)
            {
                case 5120: case 5121: return 1;
                case 5122: case 5123: return 2;
                case 5125: case 5126: return 4;
                default: throw new InvalidDataException("Unknown component type " + componentType);
            }
        }

        static float ReadComponent(byte[] b, int o, int componentType, bool normalized)
        {
            switch (componentType)
            {
                case 5126: return BitConverter.ToSingle(b, o);
                case 5121: return normalized ? b[o] / 255f : b[o];
                case 5120: return normalized ? Math.Max((sbyte)b[o] / 127f, -1f) : (sbyte)b[o];
                case 5123: { ushort v = BitConverter.ToUInt16(b, o); return normalized ? v / 65535f : v; }
                case 5122: { short v = BitConverter.ToInt16(b, o); return normalized ? Math.Max(v / 32767f, -1f) : v; }
                case 5125: return BitConverter.ToUInt32(b, o);
            }
            return 0;
        }

        /// <summary>Reads any accessor as a flat float array (count * components).</summary>
        public float[] ReadFloats(int accessorIndex, out int components)
        {
            var acc = Accessors[accessorIndex];
            components = ComponentCount(J.Str(acc, "type"));
            int count = J.Int(acc, "count");
            int ct = J.Int(acc, "componentType");
            bool norm = J.Bool(acc, "normalized");
            var result = new float[count * components];

            if (J.Has(acc, "bufferView"))
            {
                var bvIndex = J.Int(acc, "bufferView");
                var bv = J.Arr(Root, "bufferViews")[bvIndex];
                var seg = BufferView(bvIndex);
                int csize = ComponentSize(ct);
                int stride = J.Int(bv, "byteStride", 0);
                if (stride == 0) stride = csize * components;
                int baseOffset = seg.Offset + J.Int(acc, "byteOffset");
                for (int i = 0; i < count; i++)
                {
                    int o = baseOffset + i * stride;
                    for (int c = 0; c < components; c++)
                        result[i * components + c] = ReadComponent(seg.Array, o + c * csize, ct, norm);
                }
            }

            var sparse = J.Obj(acc, "sparse");
            if (sparse != null)
            {
                int scount = J.Int(sparse, "count");
                var idx = J.Obj(sparse, "indices");
                var vals = J.Obj(sparse, "values");
                var iseg = BufferView(J.Int(idx, "bufferView"));
                var vseg = BufferView(J.Int(vals, "bufferView"));
                int ict = J.Int(idx, "componentType");
                int isz = ComponentSize(ict);
                int csize = ComponentSize(ct);
                int ioff = iseg.Offset + J.Int(idx, "byteOffset");
                int voff = vseg.Offset + J.Int(vals, "byteOffset");
                for (int s = 0; s < scount; s++)
                {
                    int target = (int)ReadComponent(iseg.Array, ioff + s * isz, ict, false);
                    for (int c = 0; c < components; c++)
                        result[target * components + c] = ReadComponent(vseg.Array, voff + (s * components + c) * csize, ct, norm);
                }
            }
            return result;
        }

        public int[] ReadInts(int accessorIndex)
        {
            var f = ReadFloats(accessorIndex, out _);
            var r = new int[f.Length];
            for (int i = 0; i < f.Length; i++) r[i] = (int)f[i];
            return r;
        }

        public int AccessorCount(int accessorIndex) => J.Int(Accessors[accessorIndex], "count");
    }
}
