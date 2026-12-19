using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VRoidZeepkist.Animation
{
    /// <summary>The Mixamo clips used by the "On Foot" mode, picked by file name.</summary>
    public sealed class AnimationLibrary
    {
        public HumanoidClip Idle, Walk, Run, Sprint, Fall, Sit;
        public readonly List<string> Messages = new List<string>();

        public bool HasLocomotion => Walk != null || Run != null;

        static readonly (string slot, string[] words)[] Slots =
        {
            ("Sprint", new[] { "sprint" }),
            ("Run", new[] { "run", "jog" }),
            ("Walk", new[] { "walk" }),
            ("Sit", new[] { "sit", "driv", "seat" }),
            ("Fall", new[] { "fall", "jump", "air" }),
            ("Idle", new[] { "idle", "stand", "breath" }),
        };

        public static AnimationLibrary Load(string folder)
        {
            var lib = new AnimationLibrary();
            if (!Directory.Exists(folder)) return lib;
            var files = Directory.GetFiles(folder, "*.fbx", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                string slot = null;
                foreach (var (s, words) in Slots)
                {
                    foreach (var w in words) if (name.Contains(w)) { slot = s; break; }
                    if (slot != null) break;
                }
                if (slot == null)
                {
                    lib.Messages.Add($"{Path.GetFileName(file)}: ignored (name it Idle / Walk / Run / Sprint / Fall / Sit)");
                    continue;
                }
                if (lib.Get(slot) != null) { lib.Messages.Add($"{Path.GetFileName(file)}: ignored, already have a {slot} clip"); continue; }
                try
                {
                    var clip = HumanoidClip.FromFbx(file);
                    lib.Set(slot, clip);
                    lib.Messages.Add($"{slot}: {Path.GetFileName(file)} ({clip.Length:0.00}s)");
                }
                catch (Exception e)
                {
                    lib.Messages.Add($"{Path.GetFileName(file)}: FAILED - {e.Message}");
                    Plugin.Log.LogError($"Failed to load animation {file}: {e}");
                }
            }
            return lib;
        }

        HumanoidClip Get(string slot)
        {
            switch (slot)
            {
                case "Idle": return Idle;
                case "Walk": return Walk;
                case "Run": return Run;
                case "Sprint": return Sprint;
                case "Fall": return Fall;
                case "Sit": return Sit;
            }
            return null;
        }

        void Set(string slot, HumanoidClip c)
        {
            switch (slot)
            {
                case "Idle": Idle = c; break;
                case "Walk": Walk = c; break;
                case "Run": Run = c; break;
                case "Sprint": Sprint = c; break;
                case "Fall": Fall = c; break;
                case "Sit": Sit = c; break;
            }
        }

        public string Summary()
        {
            var sb = new StringBuilder();
            void S(string n, HumanoidClip c) { sb.Append(n).Append(c != null ? " ✓  " : " –  "); }
            S("Idle", Idle); S("Walk", Walk); S("Run", Run); S("Sprint", Sprint); S("Fall", Fall); S("Sit", Sit);
            return sb.ToString();
        }
    }
}
