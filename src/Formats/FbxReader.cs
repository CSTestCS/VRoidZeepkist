using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace VRoidZeepkist.Formats
{
    public sealed class FbxNode
    {
        public string Name;
        public readonly List<object> Props = new List<object>();
        public readonly List<FbxNode> Children = new List<FbxNode>();

        public FbxNode Child(string name)
        {
            foreach (var c in Children) if (c.Name == name) return c;
            return null;
        }

        public IEnumerable<FbxNode> ChildrenNamed(string name)
        {
            foreach (var c in Children) if (c.Name == name) yield return c;
        }

        public override string ToString() => Name + " (" + Props.Count + " props, " + Children.Count + " children)";
    }

    /// <summary>Reads both binary and ASCII FBX files into a generic node tree.</summary>
    public static class FbxReader
    {
        const string BinaryMagic = "Kaydara FBX Binary";

        public static FbxNode Read(string path) => Read(File.ReadAllBytes(path));

        public static FbxNode Read(byte[] data)
        {
            if (data.Length > 27 && Encoding.ASCII.GetString(data, 0, BinaryMagic.Length) == BinaryMagic)
                return ReadBinary(data);
            return ReadAscii(Encoding.UTF8.GetString(data));
        }

        // ------------------------------------------------------------------ binary

        static FbxNode ReadBinary(byte[] data)
        {
            uint version = BitConverter.ToUInt32(data, 23);
            bool wide = version >= 7500;
            var root = new FbxNode { Name = "" };
            int pos = 27;
            while (pos < data.Length)
            {
                var n = ReadBinaryNode(data, ref pos, wide);
                if (n == null) break;
                root.Children.Add(n);
            }
            root.Props.Add((long)version);
            return root;
        }

        static FbxNode ReadBinaryNode(byte[] d, ref int pos, bool wide)
        {
            long endOffset, numProps;
            if (wide)
            {
                if (pos + 25 > d.Length) return null;
                endOffset = (long)BitConverter.ToUInt64(d, pos);
                numProps = (long)BitConverter.ToUInt64(d, pos + 8);
                pos += 24;
            }
            else
            {
                if (pos + 13 > d.Length) return null;
                endOffset = BitConverter.ToUInt32(d, pos);
                numProps = BitConverter.ToUInt32(d, pos + 4);
                pos += 12;
            }
            int nameLen = d[pos++];
            if (endOffset == 0) return null; // null record terminates a list
            var node = new FbxNode { Name = Encoding.ASCII.GetString(d, pos, nameLen) };
            pos += nameLen;
            for (long i = 0; i < numProps; i++) node.Props.Add(ReadBinaryProp(d, ref pos));
            while (pos < endOffset)
            {
                var child = ReadBinaryNode(d, ref pos, wide);
                if (child == null) break;
                node.Children.Add(child);
            }
            pos = (int)endOffset;
            return node;
        }

        static object ReadBinaryProp(byte[] d, ref int pos)
        {
            char t = (char)d[pos++];
            switch (t)
            {
                case 'Y': { var v = BitConverter.ToInt16(d, pos); pos += 2; return (long)v; }
                case 'C': { var v = d[pos] != 0; pos += 1; return v; }
                case 'I': { var v = BitConverter.ToInt32(d, pos); pos += 4; return (long)v; }
                case 'F': { var v = BitConverter.ToSingle(d, pos); pos += 4; return (double)v; }
                case 'D': { var v = BitConverter.ToDouble(d, pos); pos += 8; return v; }
                case 'L': { var v = BitConverter.ToInt64(d, pos); pos += 8; return v; }
                case 'S':
                case 'R':
                {
                    int len = BitConverter.ToInt32(d, pos);
                    pos += 4;
                    object v;
                    if (t == 'S') v = Encoding.UTF8.GetString(d, pos, len);
                    else { var b = new byte[len]; Buffer.BlockCopy(d, pos, b, 0, len); v = b; }
                    pos += len;
                    return v;
                }
                case 'f': case 'd': case 'l': case 'i': case 'b':
                {
                    int count = BitConverter.ToInt32(d, pos);
                    int encoding = BitConverter.ToInt32(d, pos + 4);
                    int clen = BitConverter.ToInt32(d, pos + 8);
                    pos += 12;
                    byte[] raw;
                    int elem = t == 'f' || t == 'i' ? 4 : t == 'b' ? 1 : 8;
                    if (encoding == 1)
                    {
                        raw = new byte[count * elem];
                        // zlib stream: skip the 2-byte header, the rest is raw deflate (+ adler32 trailer which we ignore)
                        using (var ms = new MemoryStream(d, pos + 2, clen - 2))
                        using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                        {
                            int read = 0;
                            while (read < raw.Length)
                            {
                                int r = ds.Read(raw, read, raw.Length - read);
                                if (r <= 0) break;
                                read += r;
                            }
                        }
                    }
                    else
                    {
                        raw = new byte[count * elem];
                        Buffer.BlockCopy(d, pos, raw, 0, raw.Length);
                    }
                    pos += clen;
                    switch (t)
                    {
                        case 'f': { var a = new double[count]; for (int i = 0; i < count; i++) a[i] = BitConverter.ToSingle(raw, i * 4); return a; }
                        case 'd': { var a = new double[count]; for (int i = 0; i < count; i++) a[i] = BitConverter.ToDouble(raw, i * 8); return a; }
                        case 'l': { var a = new long[count]; for (int i = 0; i < count; i++) a[i] = BitConverter.ToInt64(raw, i * 8); return a; }
                        case 'i': { var a = new long[count]; for (int i = 0; i < count; i++) a[i] = BitConverter.ToInt32(raw, i * 4); return a; }
                        default: { var a = new long[count]; for (int i = 0; i < count; i++) a[i] = raw[i]; return a; }
                    }
                }
                default:
                    throw new InvalidDataException("Unknown FBX property type '" + t + "'");
            }
        }

        // ------------------------------------------------------------------ ascii

        enum Tok { Key, Str, Num, Word, LBrace, RBrace, Comma, Star, End }

        sealed class Lexer
        {
            readonly string _s;
            int _i;
            public Tok Type;
            public string Text;

            public Lexer(string s) { _s = s; Next(); }

            public void Next()
            {
                while (true)
                {
                    while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
                    if (_i < _s.Length && _s[_i] == ';') { while (_i < _s.Length && _s[_i] != '\n') _i++; continue; }
                    break;
                }
                if (_i >= _s.Length) { Type = Tok.End; Text = null; return; }
                char c = _s[_i];
                if (c == '{') { _i++; Type = Tok.LBrace; return; }
                if (c == '}') { _i++; Type = Tok.RBrace; return; }
                if (c == ',') { _i++; Type = Tok.Comma; return; }
                if (c == '*') { _i++; Type = Tok.Star; return; }
                if (c == '"')
                {
                    int start = ++_i;
                    while (_i < _s.Length && _s[_i] != '"') _i++;
                    Text = _s.Substring(start, _i - start);
                    _i++;
                    Type = Tok.Str;
                    return;
                }
                if (c == '-' || c == '+' || c == '.' || char.IsDigit(c))
                {
                    int start = _i;
                    _i++;
                    while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.' || _s[_i] == 'e' || _s[_i] == 'E' || _s[_i] == '-' || _s[_i] == '+')) _i++;
                    Text = _s.Substring(start, _i - start);
                    Type = Tok.Num;
                    return;
                }
                {
                    int start = _i;
                    while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_' || _s[_i] == '|' || _s[_i] == '.' || _s[_i] == '-')) _i++;
                    if (_i == start) _i++; // unknown char, skip it
                    Text = _s.Substring(start, _i - start);
                    if (_i < _s.Length && _s[_i] == ':') { _i++; Type = Tok.Key; }
                    else Type = Tok.Word;
                }
            }
        }

        static FbxNode ReadAscii(string text)
        {
            var lx = new Lexer(text);
            var root = new FbxNode { Name = "" };
            while (lx.Type == Tok.Key) root.Children.Add(ParseAsciiNode(lx));
            return root;
        }

        static object ParseNumber(string s)
        {
            if (s.IndexOf('.') < 0 && s.IndexOf('e') < 0 && s.IndexOf('E') < 0 &&
                long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d);
            return d;
        }

        static FbxNode ParseAsciiNode(Lexer lx)
        {
            var node = new FbxNode { Name = lx.Text };
            lx.Next();
            // properties
            while (true)
            {
                if (lx.Type == Tok.Num) { node.Props.Add(ParseNumber(lx.Text)); lx.Next(); }
                else if (lx.Type == Tok.Str || lx.Type == Tok.Word) { node.Props.Add(lx.Text); lx.Next(); }
                else if (lx.Type == Tok.Comma) { lx.Next(); }
                else if (lx.Type == Tok.Star)
                {
                    // *N { a: v, v, v }
                    lx.Next(); // count
                    lx.Next(); // {
                    if (lx.Type == Tok.LBrace) lx.Next();
                    if (lx.Type == Tok.Key) lx.Next(); // a:
                    var vals = new List<double>();
                    while (lx.Type == Tok.Num || lx.Type == Tok.Comma)
                    {
                        if (lx.Type == Tok.Num) vals.Add(Convert.ToDouble(ParseNumber(lx.Text), CultureInfo.InvariantCulture));
                        lx.Next();
                    }
                    if (lx.Type == Tok.RBrace) lx.Next();
                    node.Props.Add(vals.ToArray());
                }
                else break;
            }
            if (lx.Type == Tok.LBrace)
            {
                lx.Next();
                while (lx.Type == Tok.Key) node.Children.Add(ParseAsciiNode(lx));
                if (lx.Type == Tok.RBrace) lx.Next();
            }
            return node;
        }

        // ------------------------------------------------------------------ helpers

        public static double D(object o)
        {
            switch (o)
            {
                case double d: return d;
                case long l: return l;
                case bool b: return b ? 1 : 0;
                case string s: double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var r); return r;
            }
            return 0;
        }

        public static long L(object o)
        {
            switch (o)
            {
                case long l: return l;
                case double d: return (long)d;
                case string s: long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r); return r;
            }
            return 0;
        }

        public static double[] DArr(object o)
        {
            switch (o)
            {
                case double[] d: return d;
                case long[] l: { var r = new double[l.Length]; for (int i = 0; i < l.Length; i++) r[i] = l[i]; return r; }
            }
            return null;
        }

        public static string S(object o) => o as string ?? "";
    }
}
