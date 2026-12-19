using System;
using System.Collections.Generic;
using System.Linq;
using VRoidZeepkist.Formats;
using UnityEngine;

namespace VRoidZeepkist.Game
{
    /// <summary>
    /// Footstep sounds: one of several synthesised presets (see StepSynth) or the player's own .wav files, in a few
    /// variations so consecutive steps never sound identical. Played through the game's own FMOD audio engine
    /// (so it uses the game's output device), falling back to Unity audio if FMOD is not usable.
    /// </summary>
    public static class Footsteps
    {
        const int Variants = 4;
        const float MinDistance = 3f, MaxDistance = 45f;
        static List<StepSample> _samples;
        static StepSound _loaded = (StepSound)(-1);
        static FmodFootsteps _fmod;
        static UnityFootsteps _unity;
        static bool _fmodBroken;
        static int _next;
        static readonly System.Random Rng = new System.Random();

        /// <summary>Text shown in the menu about the current sound set (e.g. which custom files were found).</summary>
        public static string Info = "";

        /// <summary>Forget the current sounds; they are rebuilt with the chosen preset on the next step.</summary>
        public static void Reset()
        {
            try { _fmod?.Release(); } catch { }
            _fmod = null;
            _unity?.Release();
            _unity = null;
            _samples = null;
            _loaded = (StepSound)(-1);
        }

        static void Init()
        {
            var want = Plugin.FootstepSound.Value;
            if (_samples != null && want == _loaded) return;
            Reset();
            _loaded = want;
            if (want == StepSound.Custom)
            {
                var msgs = new List<string>();
                _samples = StepSynth.LoadFolder(Plugin.FootstepFolder, msgs);
                foreach (var m in msgs) Plugin.Log.LogWarning("Footstep sound " + m);
                Info = _samples.Count > 0
                    ? $"{_samples.Count} custom sound(s): {string.Join(", ", _samples.Select(x => x.Name).Take(6).ToArray())}{(_samples.Count > 6 ? ", ..." : "")}"
                    : "No .wav files in the Footsteps folder, using Sneakers.";
                if (msgs.Count > 0) Info += "  Problems: " + string.Join("; ", msgs.ToArray());
                if (_samples.Count == 0) _samples = StepSynth.Make(StepSound.Sneakers, Variants);
            }
            else
            {
                _samples = StepSynth.Make(want, Variants);
                Info = "";
            }
            if (!_fmodBroken)
            {
                try
                {
                    _fmod = new FmodFootsteps();
                    if (!_fmod.Init(_samples)) { _fmod = null; _fmodBroken = true; }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("FMOD footsteps unavailable, using Unity audio: " + e.Message);
                    _fmod = null;
                    _fmodBroken = true;
                }
            }
            if (_fmod == null)
            {
                try { _unity = new UnityFootsteps(_samples); }
                catch (Exception e) { Plugin.Log.LogWarning("Footstep audio unavailable: " + e.Message); }
            }
        }

        /// <summary>Plays one step at full volume in front of the camera (menu preview button).</summary>
        public static void Preview(float pitch)
        {
            var cam = Camera.main;
            Play(cam != null ? cam.transform.position : Vector3.zero, pitch, Mathf.Max(Plugin.FootstepVolume.Value, 0.05f));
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
            int count = _samples.Count;
            int v = count <= 1 ? 0 : _next = (_next + 1 + Rng.Next(count - 1)) % count; // never the same sample twice in a row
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
                _fmodBroken = true;
                if (_unity == null) try { _unity = new UnityFootsteps(_samples); } catch { }
            }
        }
    }

    /// <summary>FMOD playback (kept in its own class so a missing FMOD never breaks anything else).</summary>
    sealed class FmodFootsteps
    {
        FMOD.Sound[] _sounds;
        FMOD.ChannelGroup _group;

        public bool Init(List<StepSample> samples)
        {
            var core = FMODUnity.RuntimeManager.CoreSystem;
            _sounds = new FMOD.Sound[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                var bytes = new byte[samples[i].Pcm.Length * 4];
                Buffer.BlockCopy(samples[i].Pcm, 0, bytes, 0, bytes.Length);
                var ex = new FMOD.CREATESOUNDEXINFO
                {
                    cbsize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(FMOD.CREATESOUNDEXINFO)),
                    length = (uint)bytes.Length,
                    numchannels = 1,
                    defaultfrequency = samples[i].Rate,
                    format = FMOD.SOUND_FORMAT.PCMFLOAT,
                };
                var res = core.createSound(bytes, FMOD.MODE.OPENMEMORY | FMOD.MODE.OPENRAW | FMOD.MODE.CREATESAMPLE, ref ex, out _sounds[i]);
                if (res != FMOD.RESULT.OK) { Plugin.Log.LogWarning("FMOD createSound failed: " + res); return false; }
            }
            _group = FindSfxGroup(core);
            return true;
        }

        public void Release()
        {
            if (_sounds == null) return;
            foreach (var snd in _sounds) if (snd.hasHandle()) snd.release();
            _sounds = null;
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

        GameObject _go;

        public UnityFootsteps(List<StepSample> samples)
        {
            _clips = new AudioClip[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                _clips[i] = AudioClip.Create("vroid_step" + i, samples[i].Pcm.Length, 1, samples[i].Rate, false);
                _clips[i].SetData(samples[i].Pcm, 0);
            }
            var go = _go = new GameObject("VRoidZeepkist_Footsteps");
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

        public void Release()
        {
            if (_go) UnityEngine.Object.Destroy(_go);
            foreach (var c in _clips) if (c) UnityEngine.Object.Destroy(c);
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
