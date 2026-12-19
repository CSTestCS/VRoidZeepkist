using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace VRoidZeepkist.Avatar
{
    public enum MatRenderMode { Auto, Opaque, Cutout, Transparent }
    public enum TriState { Auto, On, Off }
    public enum EmissionMode { Auto, Off, On }

    /// <summary>User overrides for one material of an avatar.</summary>
    public sealed class MaterialOverride
    {
        // applied live
        public MatRenderMode Mode = MatRenderMode.Auto;
        public float Cutoff = -1f;              // < 0 = from the VRM
        public Color Tint = Color.white;
        public float Brightness = 1f;
        public EmissionMode Emission = EmissionMode.Auto;
        public float EmissionStrength = 1f;
        public float Smoothness = 0f;
        // need a rebuild (they change the mesh)
        public TriState DoubleSided = TriState.Auto;
        public bool Hidden;
        public bool TrimTransparent = true;

        public bool IsDefault => Mode == MatRenderMode.Auto && Cutoff < 0 && Tint == Color.white && Mathf.Approximately(Brightness, 1f) &&
                                 Emission == EmissionMode.Auto && Mathf.Approximately(EmissionStrength, 1f) && Smoothness <= 0f &&
                                 DoubleSided == TriState.Auto && !Hidden && TrimTransparent;

        public MaterialOverride Clone() => (MaterialOverride)MemberwiseClone();

        /// <summary>Signature of the settings that need the mesh rebuilt.</summary>
        public string GeometryKey => $"{DoubleSided}|{Hidden}|{TrimTransparent}|{Mode}";
    }

    /// <summary>
    /// Per-avatar material settings, stored as VRoidZeepkist/AvatarConfigs/&lt;avatar file name&gt;.cfg and loaded
    /// automatically whenever that avatar is loaded.
    /// </summary>
    public sealed class AvatarMaterialConfig
    {
        public readonly Dictionary<string, MaterialOverride> Materials = new Dictionary<string, MaterialOverride>();
        public string Path;

        public MaterialOverride Get(string material)
        {
            if (!Materials.TryGetValue(material, out var o)) Materials[material] = o = new MaterialOverride();
            return o;
        }

        public static string PathFor(string configFolder, string avatarFile) =>
            System.IO.Path.Combine(configFolder, System.IO.Path.GetFileNameWithoutExtension(avatarFile) + ".cfg");

        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static float P(string s, float def) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;
        static T E<T>(string s, T def) where T : struct => Enum.TryParse<T>(s, true, out var v) ? v : def;

        public static AvatarMaterialConfig Load(string path)
        {
            var cfg = new AvatarMaterialConfig { Path = path };
            if (!File.Exists(path)) return cfg;
            MaterialOverride cur = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    cur = cfg.Get(line.Substring(1, line.Length - 2));
                    continue;
                }
                int eq = line.IndexOf('=');
                if (cur == null || eq < 0) continue;
                var k = line.Substring(0, eq).Trim();
                var v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "Mode": cur.Mode = E(v, MatRenderMode.Auto); break;
                    case "Cutoff": cur.Cutoff = P(v, -1); break;
                    case "Tint":
                        var parts = v.Split(',');
                        if (parts.Length >= 3) cur.Tint = new Color(P(parts[0], 1), P(parts[1], 1), P(parts[2], 1), 1);
                        break;
                    case "Brightness": cur.Brightness = P(v, 1); break;
                    case "Emission": cur.Emission = E(v, EmissionMode.Auto); break;
                    case "EmissionStrength": cur.EmissionStrength = P(v, 1); break;
                    case "Smoothness": cur.Smoothness = P(v, 0); break;
                    case "DoubleSided": cur.DoubleSided = E(v, TriState.Auto); break;
                    case "Hidden": cur.Hidden = v.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                    case "TrimTransparent": cur.TrimTransparent = !v.Equals("false", StringComparison.OrdinalIgnoreCase); break;
                }
            }
            return cfg;
        }

        public void Save(string avatarFile)
        {
            if (string.IsNullOrEmpty(Path)) return;
            var sb = new StringBuilder();
            sb.AppendLine("# VRoid Zeepkist material settings for " + avatarFile);
            sb.AppendLine("# Edited from the in-game Materials menu (F8). Loaded automatically with the avatar.");
            sb.AppendLine("# Mode: Auto|Opaque|Cutout|Transparent  DoubleSided: Auto|On|Off  Emission: Auto|Off|On");
            foreach (var kv in Materials)
            {
                var o = kv.Value;
                if (o.IsDefault) continue;
                sb.AppendLine();
                sb.AppendLine("[" + kv.Key + "]");
                sb.AppendLine("Mode=" + o.Mode);
                sb.AppendLine("Cutoff=" + F(o.Cutoff));
                sb.AppendLine($"Tint={F(o.Tint.r)},{F(o.Tint.g)},{F(o.Tint.b)}");
                sb.AppendLine("Brightness=" + F(o.Brightness));
                sb.AppendLine("Emission=" + o.Emission);
                sb.AppendLine("EmissionStrength=" + F(o.EmissionStrength));
                sb.AppendLine("Smoothness=" + F(o.Smoothness));
                sb.AppendLine("DoubleSided=" + o.DoubleSided);
                sb.AppendLine("Hidden=" + (o.Hidden ? "true" : "false"));
                sb.AppendLine("TrimTransparent=" + (o.TrimTransparent ? "true" : "false"));
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            File.WriteAllText(Path, sb.ToString());
        }
    }
}
