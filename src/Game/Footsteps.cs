using System;
using UnityEngine;

namespace VRoidZeepkist.Game
{
    /// <summary>
    /// Light footstep sounds, synthesised at start-up (soft filtered-noise tap + a small low thump), in a few
    /// variations so consecutive steps never sound identical. Played through the game's own FMOD audio engine
    /// (so it uses the game's output device), falling back to Unity audio if FMOD is not usable.
    /// </summary>
    public static class Footsteps
    {
        const int SampleRate = 44100;
        const int Variants = 4;
        static float[][] _pcm;
        static bool _initDone;
        static FmodFootsteps _fmod;
        static UnityFootsteps _unity;
        static int _next;
        const float MinDistance = 3f, MaxDistance = 45f;
        static readonly System.Random Rng = new System.Random();

        static void Init()
        {
            if (_initDone) return;
            _initDone = true;
            _pcm = new float[Variants][];
            for (int v = 0; v < Variants; v++) _pcm[v] = Synth(v);
            try
            {
                _fmod = new FmodFootsteps();
                if (!_fmod.Init(_pcm, SampleRate)) _fmod = null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("FMOD footsteps unavailable, using Unity audio: " + e.Message);
                _fmod = null;
            }
            if (_fmod == null)
            {
                try { _unity = new UnityFootsteps(_pcm, SampleRate); }
                catch (Exception e) { Plugin.Log.LogWarning("Footstep audio unavailable: " + e.Message); }
            }
        }

        /// <summary>A light step: short soft tap with a gentle low "thud" underneath.</summary>
        static float[] Synth(int variant)
        {
            var rng = new System.Random(1234 + variant * 977);
            int n = (int)(0.12f * SampleRate);
            var d = new float[n];
            float lp = 0, lp2 = 0, peak = 0;
            float thumpHz = 85f + variant * 9f;
            float lpCoef = 0.28f + 0.05f * variant;   // brightness differs per variation
            float scuffAt = 0.018f + 0.004f * variant; // heel then toe
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)SampleRate;
                float noise = (float)(rng.NextDouble() * 2 - 1);
                lp += (noise - lp) * lpCoef;          // soften the noise
                lp2 += (lp - lp2) * 0.03f;            // remove rumble
                float hp = lp - lp2;
                float attack = 1f - Mathf.Exp(-t / 0.0015f);
                float env = attack * Mathf.Exp(-t / 0.016f);
                float env2 = t > scuffAt ? 0.45f * Mathf.Exp(-(t - scuffAt) / 0.022f) : 0f;
                float thump = Mathf.Sin(2f * Mathf.PI * thumpHz * t) * attack * Mathf.Exp(-t / 0.03f) * 0.5f;
                float x = hp * (env + env2) + thump;
                d[i] = x;
                peak = Mathf.Max(peak, Mathf.Abs(x));
            }
            float norm = peak > 1e-5f ? 0.55f / peak : 1f;
            for (int i = 0; i < n; i++) d[i] *= norm;
            // tiny fade at the end
            for (int i = 0; i < 200 && i < n; i++) d[n - 1 - i] *= i / 200f;
            return d;
        }

        /// <param name="pitch">base pitch for this foot (left and right differ slightly)</param>
        public static void Play(Vector3 position, float pitch, float volume)
        {
            if (volume <= 0.001f) return;
            // distance and direction from the camera are applied here, so it works no matter how the game's 3D listener is set up
            float pan = 0f;
            var cam = Camera.main;
            if (cam != null)
            {
                var to = position - cam.transform.position;
                float dist = to.magnitude;
                if (dist > MaxDistance) return;
                if (dist > MinDistance) { float k = 1f - (dist - MinDistance) / (MaxDistance - MinDistance); volume *= k * k; }
                if (dist > 0.01f) pan = Mathf.Clamp(Vector3.Dot(to / dist, cam.transform.right), -1f, 1f) * 0.6f;
            }
            if (volume <= 0.001f) return;
            Init();
            int v = _next = (_next + 1 + Rng.Next(Variants - 1)) % Variants; // never the same sample twice in a row
            float p = pitch * (1f + ((float)Rng.NextDouble() * 2f - 1f) * 0.035f);
            float vol = volume * (0.85f + 0.15f * (float)Rng.NextDouble());
            try
            {
                if (_fmod != null) _fmod.Play(v, pan, p, vol);
                else _unity?.Play(v, pan, p, vol);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Footstep playback failed, switching to Unity audio: " + e.Message);
                _fmod = null;
                if (_unity == null) try { _unity = new UnityFootsteps(_pcm, SampleRate); } catch { }
            }
        }
    }

    /// <summary>FMOD playback (kept in its own class so a missing FMOD never breaks anything else).</summary>
    sealed class FmodFootsteps
    {
        FMOD.Sound[] _sounds;
        FMOD.ChannelGroup _group;

        public bool Init(float[][] pcm, int rate)
        {
            var core = FMODUnity.RuntimeManager.CoreSystem;
            _sounds = new FMOD.Sound[pcm.Length];
            for (int i = 0; i < pcm.Length; i++)
            {
                var bytes = new byte[pcm[i].Length * 4];
                Buffer.BlockCopy(pcm[i], 0, bytes, 0, bytes.Length);
                var ex = new FMOD.CREATESOUNDEXINFO
                {
                    cbsize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(FMOD.CREATESOUNDEXINFO)),
                    length = (uint)bytes.Length,
                    numchannels = 1,
                    defaultfrequency = rate,
                    format = FMOD.SOUND_FORMAT.PCMFLOAT,
                };
                var res = core.createSound(bytes, FMOD.MODE.OPENMEMORY | FMOD.MODE.OPENRAW | FMOD.MODE.CREATESAMPLE, ref ex, out _sounds[i]);
                if (res != FMOD.RESULT.OK) { Plugin.Log.LogWarning("FMOD createSound failed: " + res); return false; }
            }
            _group = FindSfxGroup(core);
            return true;
        }

        /// <summary>Route through the game's sound-effects bus if we can find it, so the game's volume slider applies.</summary>
        static FMOD.ChannelGroup FindSfxGroup(FMOD.System core)
        {
            try
            {
                var studio = FMODUnity.RuntimeManager.StudioSystem;
                if (studio.getBankList(out var banks) == FMOD.RESULT.OK)
                {
                    FMOD.Studio.Bus best = default; string bestPath = null; int bestScore = 0;
                    foreach (var bank in banks)
                    {
                        if (bank.getBusList(out var buses) != FMOD.RESULT.OK) continue;
                        foreach (var bus in buses)
                        {
                            bus.getPath(out var path);
                            if (string.IsNullOrEmpty(path)) continue;
                            var l = path.ToLowerInvariant();
                            int score = l.Contains("sfx") ? 3 : l.Contains("effect") ? 2 : l.Contains("sound") && !l.Contains("music") ? 1 : 0;
                            if (score > bestScore) { bestScore = score; best = bus; bestPath = path; }
                        }
                    }
                    if (bestScore > 0)
                    {
                        best.lockChannelGroup();
                        studio.flushCommands();
                        if (best.getChannelGroup(out var g) == FMOD.RESULT.OK && g.hasHandle())
                        {
                            Plugin.Log.LogInfo("Footsteps routed through FMOD bus " + bestPath);
                            return g;
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Could not find the game's SFX bus: " + e.Message); }
            core.getMasterChannelGroup(out var master);
            Plugin.Log.LogInfo("Footsteps routed through the FMOD master channel group");
            return master;
        }

        public void Play(int variant, float pan, float pitch, float volume)
        {
            var core = FMODUnity.RuntimeManager.CoreSystem;
            var res = core.playSound(_sounds[variant], _group, true, out var ch);
            if (res != FMOD.RESULT.OK) throw new InvalidOperationException("playSound " + res);
            ch.setPan(pan);
            ch.setPitch(pitch);
            ch.setVolume(volume);
            ch.setPaused(false);
        }
    }

    sealed class UnityFootsteps
    {
        readonly AudioClip[] _clips;
        readonly AudioSource[] _sources = new AudioSource[12];
        int _next;

        public UnityFootsteps(float[][] pcm, int rate)
        {
            _clips = new AudioClip[pcm.Length];
            for (int i = 0; i < pcm.Length; i++)
            {
                _clips[i] = AudioClip.Create("vroid_step" + i, pcm[i].Length, 1, rate, false);
                _clips[i].SetData(pcm[i], 0);
            }
            var go = new GameObject("VRoidZeepkist_Footsteps");
            UnityEngine.Object.DontDestroyOnLoad(go);
            for (int i = 0; i < _sources.Length; i++)
            {
                var c = new GameObject("step" + i);
                c.transform.SetParent(go.transform, false);
                var s = c.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.spatialBlend = 0f;
                s.dopplerLevel = 0f;
                _sources[i] = s;
            }
        }

        public void Play(int variant, float pan, float pitch, float volume)
        {
            var s = _sources[_next = (_next + 1) % _sources.Length];
            s.panStereo = pan;
            s.clip = _clips[variant];
            s.pitch = pitch;
            s.volume = volume;
            s.Play();
        }
    }
}
