using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using VRoidZeepkist.Animation;
using VRoidZeepkist.Avatar;
using VRoidZeepkist.Formats;
using VRoidZeepkist.Game;

namespace VRoidZeepkist
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.vroidzeepkist.avatar";
        public const string Name = "VRoid Zeepkist";
        public const string Version = "1.0.6";
        public const float FallbackHeight = 1.0f;

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        public static ConfigEntry<AvatarMode> Mode;
        public static ConfigEntry<string> AvatarFile;
        public static ConfigEntry<float> HeightMultiplier, HeightOverride, ArmReach;
        public static ConfigEntry<Vector3> SeatOffset;
        public static ConfigEntry<bool> SpringBones, AutoBlink, Unlit;
        public static ConfigEntry<string> ShaderOverride;
        public static ConfigEntry<float> IdleSpeed, WalkSpeed, RunSpeed, SprintSpeed, MaxAnimationSpeed;
        public static ConfigEntry<bool> Footsteps;
        public static ConfigEntry<StepSound> FootstepSound;
        public static ConfigEntry<float> FootstepVolume, FootstepPitch, FootstepPitchDifference;
        public static ConfigEntry<bool> OtherPlayersAsAvatars, OtherPlayersFootsteps;
        public static ConfigEntry<KeyboardShortcut> MenuKey;

        public static AnimationLibrary Animations;
        public static string RootFolder, AvatarFolder, AnimationFolder, ConfigFolder, FootstepFolder;

        /// <summary>One loaded (or loading) avatar file. Several can be loaded at once when other players get avatars too.</summary>
        sealed class Entry
        {
            public string File;
            public Task<VrmData> Loading;
            public VrmData Data;
            public VrmTemplate Template;
            public string Error;
        }

        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<Component, AvatarDriver> _drivers = new Dictionary<Component, AvatarDriver>();
        readonly Dictionary<int, string> _ghostAvatar = new Dictionary<int, string>();
        string _status = "";
        float _nextScan;
        Transform _holder;

        // UI
        bool _menuOpen, _matOpen;
        Rect _window = new Rect(40, 40, 460, 600);
        Rect _matWindow = new Rect(520, 40, 470, 600);
        Vector2 _scroll, _matListScroll, _matScroll;
        string[] _avatarFiles = new string[0];
        float _toastUntil;
        bool _savedCursorVisible;
        CursorLockMode _savedLock;
        string _matEditFile;
        int _matIndex;
        bool _matDirty;
        float _matSaveAt;

        void Awake()
        {
            Log = Logger;
            Instance = this;

            Mode = Config.Bind("Avatar", "Mode", AvatarMode.Seated, "Off = default character. Seated = VRoid avatar drives the soapbox. OnFoot = soapbox hidden, avatar walks/runs using your Mixamo animations.");
            AvatarFile = Config.Bind("Avatar", "AvatarFile", "", "File name of the .vrm in the Avatars folder. Empty = first file found.");
            HeightMultiplier = Config.Bind("Avatar", "HeightMultiplier", 1f, new ConfigDescription("Multiplies the height the avatar is scaled to (1 = same height as the default character).", new AcceptableValueRange<float>(0.25f, 4f)));
            HeightOverride = Config.Bind("Avatar", "HeightOverrideMeters", 0f, "If above 0, scale the avatar to this standing height in meters instead of measuring the default character.");
            SeatOffset = Config.Bind("Avatar", "SeatOffset", Vector3.zero, "Moves the seated avatar (x = right, y = up, z = forward), in avatar-sized meters.");
            ArmReach = Config.Bind("Avatar", "ArmReach", 0.9f, new ConfigDescription("How far the arms stretch compared to the default character's arms.", new AcceptableValueRange<float>(0.5f, 1f)));
            SpringBones = Config.Bind("Avatar", "SpringBones", true, "Simulate hair / clothes physics from the VRM.");
            AutoBlink = Config.Bind("Avatar", "AutoBlink", true, "Let the avatar blink.");
            Unlit = Config.Bind("Rendering", "Unlit", false, "Use flat unlit shading (closer to the VRoid look) instead of lit shading.");
            ShaderOverride = Config.Bind("Rendering", "ShaderOverride", "", "Advanced: name of a shader in the game to use for every avatar material.");
            IdleSpeed = Config.Bind("OnFoot", "IdleSpeed", 0.3f, "Below this speed (m/s) only the Idle clip plays. Between this and WalkSpeed, Idle fades into Walk.");
            WalkSpeed = Config.Bind("OnFoot", "WalkSpeed", 1.6f, "Speed (m/s) at which the Walk clip plays at normal speed.");
            RunSpeed = Config.Bind("OnFoot", "RunSpeed", 5f, "Speed (m/s) at which the Run clip plays at normal speed.");
            SprintSpeed = Config.Bind("OnFoot", "SprintSpeed", 9f, "Speed (m/s) at which the Sprint clip plays at normal speed.");
            MaxAnimationSpeed = Config.Bind("OnFoot", "MaxAnimationSpeed", 3f, "Fastest the run cycle may be sped up when the soapbox goes very fast.");
            Footsteps = Config.Bind("Footsteps", "Enabled", true, "Play a light footstep sound whenever a foot touches the ground in On Foot mode.");
            FootstepSound = Config.Bind("Footsteps", "Sound", StepSound.Sneakers, "Which footstep sound to use. Custom = your own .wav files from VRoidZeepkist\\Footsteps (one is picked at random for each step).");
            FootstepVolume = Config.Bind("Footsteps", "Volume", 0.5f, new ConfigDescription("Footstep volume.", new AcceptableValueRange<float>(0f, 1f)));
            FootstepPitch = Config.Bind("Footsteps", "Pitch", 1f, new ConfigDescription("Base pitch of the footsteps.", new AcceptableValueRange<float>(0.5f, 2f)));
            FootstepPitchDifference = Config.Bind("Footsteps", "PitchDifference", 0.07f, new ConfigDescription("How much higher the right foot sounds than the left foot (0.07 = 7%).", new AcceptableValueRange<float>(0f, 0.3f)));
            OtherPlayersFootsteps = Config.Bind("Footsteps", "OtherPlayers", true, "Also play footsteps for other players' avatars.");
            OtherPlayersAsAvatars = Config.Bind("OtherPlayers", "ShowAsRandomAvatars", false, "Show every other player as a randomly picked avatar from your Avatars folder, using the same mode as you. Only you see this.");
            MenuKey = Config.Bind("General", "MenuKey", new KeyboardShortcut(KeyCode.F8), "Opens the VRoid Zeepkist menu.");

            RootFolder = Path.Combine(Paths.GameRootPath, "VRoidZeepkist");
            AvatarFolder = Path.Combine(RootFolder, "Avatars");
            AnimationFolder = Path.Combine(RootFolder, "Animations");
            ConfigFolder = Path.Combine(RootFolder, "AvatarConfigs");
            FootstepFolder = Path.Combine(RootFolder, "Footsteps");
            try
            {
                Directory.CreateDirectory(AvatarFolder);
                Directory.CreateDirectory(AnimationFolder);
                Directory.CreateDirectory(ConfigFolder);
                Directory.CreateDirectory(FootstepFolder);
            }
            catch (Exception e) { Log.LogError("Could not create folders: " + e.Message); }

            var holder = new GameObject("VRoidZeepkist_Templates");
            holder.SetActive(false);
            DontDestroyOnLoad(holder);
            _holder = holder.transform;

            Unlit.SettingChanged += (_, __) => RebuildAll();
            ShaderOverride.SettingChanged += (_, __) => RebuildAll();
            OtherPlayersAsAvatars.SettingChanged += (_, __) => _nextScan = 0;
            Mode.SettingChanged += (_, __) => _nextScan = 0;
            FootstepSound.SettingChanged += (_, __) => VRoidZeepkist.Game.Footsteps.Reset();

            RefreshFileList();
            ReloadAnimations();
            ReloadAvatar();
            _toastUntil = Time.unscaledTime + 10f;
            Log.LogInfo($"{Name} {Version} loaded. Avatars: {AvatarFolder}");
        }

        // ------------------------------------------------------------------ loading

        void RefreshFileList()
        {
            try
            {
                _avatarFiles = Directory.Exists(AvatarFolder)
                    ? Directory.GetFiles(AvatarFolder, "*.vrm").Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()
                    : new string[0];
            }
            catch { _avatarFiles = new string[0]; }
        }

        string SelectedFile()
        {
            if (_avatarFiles.Length == 0) return null;
            var f = AvatarFile.Value;
            if (string.IsNullOrEmpty(f)) return _avatarFiles[0];
            var match = _avatarFiles.FirstOrDefault(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase));
            return match ?? _avatarFiles[0];
        }

        /// <summary>Returns the built template for a file, starting to load it if needed (null while loading or on error).</summary>
        VrmTemplate Request(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            if (!_entries.TryGetValue(file, out var e))
            {
                var path = Path.Combine(AvatarFolder, file);
                e = new Entry { File = file };
                // heavy parsing on a worker thread, Unity objects are created on the main thread afterwards
                e.Loading = Task.Run(() => VrmData.Load(path));
                _entries[file] = e;
                if (string.Equals(file, SelectedFile(), StringComparison.OrdinalIgnoreCase)) _status = "Loading " + file + " ...";
            }
            return e.Template;
        }

        void FinishLoading(Entry e)
        {
            var task = e.Loading;
            e.Loading = null;
            if (task.IsFaulted || task.Result == null)
            {
                e.Error = task.Exception?.GetBaseException().Message ?? "unknown error";
                Log.LogError($"Failed to load {e.File}: {e.Error}\n{task.Exception}");
                if (IsSelected(e.File)) { _status = $"Failed to load {e.File}: {e.Error}"; _menuOpen = true; }
                return;
            }
            e.Data = task.Result;
            Build(e);
        }

        bool IsSelected(string file) => string.Equals(file, SelectedFile(), StringComparison.OrdinalIgnoreCase);

        /// <summary>Creates the Unity objects for an avatar from already parsed data (also used to rebuild after material changes).</summary>
        void Build(Entry e)
        {
            try
            {
                Shader fallback = null;
                var anyCar = FindObjectOfType<SetupCar>();
                var anyChar = anyCar != null ? GameFields.Get<SkinnedMeshRenderer>(anyCar, "character") : null;
                if (anyChar != null && anyChar.sharedMaterial != null) fallback = anyChar.sharedMaterial.shader;
                var shaders = ShaderSet.Create(Unlit.Value, ShaderOverride.Value, fallback);
                // keep material edits that are in memory, otherwise read the avatar's config file
                var config = e.Template?.Config ?? AvatarMaterialConfig.Load(AvatarMaterialConfig.PathFor(ConfigFolder, e.File));
                var t = VrmBuilder.Build(e.Data, _holder, shaders, config, e.File);
                DestroyDriversUsing(e.Template);
                e.Template?.Destroy();
                e.Template = t;
                e.Error = null;
                var msg = $"Loaded '{t.Title}' ({e.File}), {t.Height:0.00} m tall. Shaders: {shaders.Description}" +
                          (config.Materials.Values.Any(o => !o.IsDefault) ? ". Material settings: " + Path.GetFileName(config.Path) : "");
                if (IsSelected(e.File)) _status = msg;
                Log.LogInfo(msg);
            }
            catch (Exception ex)
            {
                e.Error = ex.Message;
                Log.LogError($"Failed to build {e.File}: {ex}");
                if (IsSelected(e.File)) { _status = $"Failed to build {e.File}: {ex.Message}"; _menuOpen = true; }
            }
            _nextScan = 0;
        }

        /// <summary>Reloads the selected avatar file from disk.</summary>
        public void ReloadAvatar()
        {
            RefreshFileList();
            var file = SelectedFile();
            if (file == null)
            {
                _status = "No .vrm files found. Put your VRoid avatar in the Avatars folder.";
                _nextScan = 0;
                return;
            }
            Unload(file);
            Request(file);
            _nextScan = 0;
        }

        void RebuildAll()
        {
            foreach (var e in _entries.Values.ToList())
                if (e.Data != null && e.Loading == null) Build(e);
        }

        void Unload(string file)
        {
            if (!_entries.TryGetValue(file, out var e)) return;
            DestroyDriversUsing(e.Template);
            e.Template?.Destroy();
            _entries.Remove(file);
        }

        public void ReloadAnimations()
        {
            try
            {
                Animations = AnimationLibrary.Load(AnimationFolder);
                foreach (var m in Animations.Messages) Log.LogInfo("Animation " + m);
            }
            catch (Exception e)
            {
                Log.LogError("Loading animations failed: " + e);
                Animations = new AnimationLibrary();
            }
        }

        void DestroyDriver(Component key)
        {
            if (_drivers.TryGetValue(key, out var d) && d != null) Destroy(d.gameObject);
            _drivers.Remove(key);
        }

        void DestroyDriversUsing(VrmTemplate t)
        {
            if (t == null) return;
            foreach (var k in _drivers.Where(kv => kv.Value != null && kv.Value.Template == t).Select(kv => kv.Key).ToList()) DestroyDriver(k);
        }

        void DestroyDrivers()
        {
            foreach (var d in _drivers.Values) if (d != null) Destroy(d.gameObject);
            _drivers.Clear();
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            foreach (var e in _entries.Values.ToList())
                if (e.Loading != null && e.Loading.IsCompleted) FinishLoading(e);

            if (MenuKey.Value.IsDown()) SetMenu(!_menuOpen);
            if (_menuOpen) { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; }

            if (_matDirty && Time.unscaledTime >= _matSaveAt) SaveMaterialConfig();

            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 0.5f;
            try { Scan(); }
            catch (Exception e) { Log.LogError("Scan failed: " + e); }
        }

        void Scan()
        {
            // forget drivers whose car is gone
            foreach (var k in _drivers.Where(kv => kv.Key == null || kv.Value == null).Select(kv => kv.Key).ToList())
            {
                if (_drivers.TryGetValue(k, out var d) && d != null) Destroy(d.gameObject);
                _drivers.Remove(k);
            }

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var selected = SelectedFile();
            if (selected != null) wanted.Add(selected); // keep it loaded for the menu even in Off mode

            if (Mode.Value == AvatarMode.Off || selected == null)
            {
                DestroyDrivers();
                UnloadUnused(wanted);
                return;
            }

            // your own soapbox(es): SetupCar only exists for local players
            var mine = Request(selected);
            foreach (var car in FindObjectsOfType<SetupCar>())
            {
                if (car == null) continue;
                if (_drivers.TryGetValue(car, out var d) && d != null && d.Template == mine) continue;
                DestroyDriver(car);
                if (mine == null) continue;
                try { _drivers[car] = AvatarDriver.Create(GameRig.ForLocal(car), mine, selected); }
                catch (Exception e) { Log.LogError("Could not attach avatar: " + e); _status = "Error: " + e.Message; }
            }

            // other players (online ghosts): purely visual and only on this computer
            var ghosts = OtherPlayersAsAvatars.Value ? FindObjectsOfType<NetworkedZeepkistGhost>() : new NetworkedZeepkistGhost[0];
            var live = new HashSet<Component>(ghosts);
            foreach (var k in _drivers.Keys.Where(k => k is NetworkedZeepkistGhost && !live.Contains(k)).ToList()) DestroyDriver(k);
            foreach (var ghost in ghosts)
            {
                if (ghost == null) continue;
                var file = GhostAvatar(ghost);
                if (file == null) continue;
                wanted.Add(file);
                var t = Request(file);
                if (_drivers.TryGetValue(ghost, out var d) && d != null && d.Template == t) continue;
                DestroyDriver(ghost);
                if (t == null) continue;
                try
                {
                    var rig = GameRig.ForGhost(ghost);
                    if (rig != null) _drivers[ghost] = AvatarDriver.Create(rig, t, file);
                }
                catch (Exception e) { Log.LogError("Could not attach avatar to online player: " + e); }
            }

            UnloadUnused(wanted);
        }

        /// <summary>Random avatar per online player, stable for as long as that player stays in the game.</summary>
        string GhostAvatar(NetworkedZeepkistGhost ghost)
        {
            if (_avatarFiles.Length == 0) return null;
            int id = ghost.GetInstanceID();
            if (_ghostAvatar.TryGetValue(id, out var f) && _avatarFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) return f;
            var rnd = new System.Random(id ^ Environment.TickCount);
            f = _avatarFiles[rnd.Next(_avatarFiles.Length)];
            _ghostAvatar[id] = f;
            return f;
        }

        void UnloadUnused(HashSet<string> wanted)
        {
            if (_matEditFile != null && _matOpen) wanted.Add(_matEditFile);
            foreach (var e in _entries.Values.ToList())
                if (e.Loading == null && !wanted.Contains(e.File)) Unload(e.File);
        }

        void SetMenu(bool open)
        {
            if (open == _menuOpen) return;
            _menuOpen = open;
            if (open)
            {
                _savedCursorVisible = Cursor.visible;
                _savedLock = Cursor.lockState;
                RefreshFileList();
            }
            else
            {
                if (_matDirty) SaveMaterialConfig();
                Cursor.visible = _savedCursorVisible;
                Cursor.lockState = _savedLock;
            }
        }

        VrmTemplate SelectedTemplate()
        {
            var f = SelectedFile();
            return f != null && _entries.TryGetValue(f, out var e) ? e.Template : null;
        }

        // ------------------------------------------------------------------ UI

        void OnGUI()
        {
            if (!_menuOpen)
            {
                if (Time.unscaledTime < _toastUntil)
                {
                    var t = SelectedTemplate();
                    var msg = t == null ? $"VRoid Zeepkist: press {MenuKey.Value} to choose your avatar" : $"VRoid Zeepkist: '{t.Title}' ready ({MenuKey.Value} for options)";
                    GUI.Box(new Rect(10, Screen.height - 40, 520, 28), msg);
                }
                return;
            }
            _window = GUILayout.Window(0x5650, _window, DrawWindow, $"VRoid Zeepkist {Version}   ({MenuKey.Value} to close)");
            if (_matOpen) _matWindow = GUILayout.Window(0x5651, _matWindow, DrawMaterialWindow, "Materials: " + (_matEditFile ?? "-"));
        }

        void DrawWindow(int id)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);

            GUILayout.Label("<b>Mode</b>");
            GUILayout.BeginHorizontal();
            foreach (AvatarMode m in Enum.GetValues(typeof(AvatarMode)))
            {
                string label = m == AvatarMode.OnFoot ? "On Foot" : m.ToString();
                if (GUILayout.Toggle(Mode.Value == m, label, "Button")) if (Mode.Value != m) Mode.Value = m;
            }
            GUILayout.EndHorizontal();
            if (Mode.Value == AvatarMode.OnFoot && (Animations == null || !Animations.HasLocomotion))
                GUILayout.Label("<color=yellow>On Foot needs Mixamo animations (Idle / Walk / Run) in the Animations folder.</color>");

            GUILayout.Space(6);
            GUILayout.Label("<b>Avatar</b>  (VRoid .vrm files)");
            if (_avatarFiles.Length == 0) GUILayout.Label("No avatars yet. Click 'Open Avatars Folder' and copy your .vrm file there, then 'Refresh'.");
            var selected = SelectedFile();
            foreach (var f in _avatarFiles)
            {
                bool isSel = string.Equals(f, selected, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Toggle(isSel, f, "Button") && !isSel)
                {
                    if (_matDirty) SaveMaterialConfig();
                    AvatarFile.Value = f;
                    Request(f);
                    if (_matOpen) _matEditFile = f;
                    _status = _entries.TryGetValue(f, out var e) && e.Template != null ? $"Selected '{e.Template.Title}'." : "Loading " + f + " ...";
                    _nextScan = 0;
                }
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Avatars Folder")) OpenFolder(AvatarFolder);
            if (GUILayout.Button("Refresh")) { RefreshFileList(); ReloadAvatar(); }
            GUILayout.EndHorizontal();
            if (GUILayout.Button(_matOpen ? "Close Materials Editor" : "Materials Editor (fix glowing / see-through parts)"))
            {
                _matOpen = !_matOpen;
                _matEditFile = SelectedFile();
                _matIndex = 0;
            }

            GUILayout.Space(6);
            GUILayout.Label($"<b>Height</b>  x{HeightMultiplier.Value:0.00}  (1.00 = same height as the default character)");
            float hm = GUILayout.HorizontalSlider(HeightMultiplier.Value, 0.25f, 3f);
            if (Mathf.Abs(hm - HeightMultiplier.Value) > 0.001f) HeightMultiplier.Value = Mathf.Round(hm * 100f) / 100f;
            if (GUILayout.Button("Reset height")) HeightMultiplier.Value = 1f;

            GUILayout.Space(6);
            SpringBones.Value = GUILayout.Toggle(SpringBones.Value, " Hair & clothes physics");
            AutoBlink.Value = GUILayout.Toggle(AutoBlink.Value, " Blinking");
            bool unlit = GUILayout.Toggle(Unlit.Value, " Flat (unlit) shading");
            if (unlit != Unlit.Value) Unlit.Value = unlit;

            GUILayout.Space(6);
            GUILayout.Label("<b>Footsteps</b>  (On Foot mode)");
            Footsteps.Value = GUILayout.Toggle(Footsteps.Value, " Footstep sounds");
            if (Footsteps.Value)
            {
                GUILayout.Label("Sound:");
                var sounds = (StepSound[])Enum.GetValues(typeof(StepSound));
                for (int i = 0; i < sounds.Length; i += 2)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = i; j < i + 2 && j < sounds.Length; j++)
                    {
                        bool on = FootstepSound.Value == sounds[j];
                        if (GUILayout.Toggle(on, StepSynth.Label(sounds[j]), "Button") && !on)
                        {
                            FootstepSound.Value = sounds[j];
                            VRoidZeepkist.Game.Footsteps.Preview(FootstepPitch.Value);
                        }
                    }
                    GUILayout.EndHorizontal();
                }
                if (FootstepSound.Value == StepSound.Custom)
                {
                    GUILayout.Label("Put .wav files in VRoidZeepkist\\Footsteps (one is picked at random per step).");
                    if (!string.IsNullOrEmpty(VRoidZeepkist.Game.Footsteps.Info)) GUILayout.Label(VRoidZeepkist.Game.Footsteps.Info);
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Open Footsteps Folder")) OpenFolder(FootstepFolder);
                    if (GUILayout.Button("Reload sounds")) VRoidZeepkist.Game.Footsteps.Reset();
                    GUILayout.EndHorizontal();
                }
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Play left foot")) VRoidZeepkist.Game.Footsteps.Preview(FootstepPitch.Value);
                if (GUILayout.Button("Play right foot")) VRoidZeepkist.Game.Footsteps.Preview(FootstepPitch.Value * (1f + FootstepPitchDifference.Value));
                GUILayout.EndHorizontal();
                Slider("Volume", FootstepVolume, 0f, 1f, "0%");
                Slider("Pitch", FootstepPitch, 0.5f, 2f, "x0.00");
                Slider("Left / right foot difference", FootstepPitchDifference, 0f, 0.3f, "0%");
                OtherPlayersFootsteps.Value = GUILayout.Toggle(OtherPlayersFootsteps.Value, " Footsteps for other players too");
            }

            GUILayout.Space(6);
            GUILayout.Label("<b>Other players</b>");
            bool others = GUILayout.Toggle(OtherPlayersAsAvatars.Value, " Show other players as random avatars from my Avatars folder");
            if (others != OtherPlayersAsAvatars.Value) OtherPlayersAsAvatars.Value = others;
            if (OtherPlayersAsAvatars.Value)
            {
                GUILayout.Label($"They use the same mode as you ({(Mode.Value == AvatarMode.OnFoot ? "On Foot" : Mode.Value.ToString())}). Only you see this.");
                if (GUILayout.Button("Shuffle their avatars")) { _ghostAvatar.Clear(); _nextScan = 0; }
            }

            GUILayout.Space(6);
            GUILayout.Label("<b>Animation speeds</b>  (On Foot mode)");
            GUILayout.Label("Each animation plays fully, at normal speed, at the speed set here. In between, they blend.");
            SpeedSlider("Idle only below", IdleSpeed, 0f, 15f, null, WalkSpeed);
            SpeedSlider("Walk at", WalkSpeed, 0.5f, 40f, IdleSpeed, RunSpeed);
            SpeedSlider("Run at", RunSpeed, 2f, 100f, WalkSpeed, SprintSpeed);
            SpeedSlider("Sprint at", SprintSpeed, 5f, 200f, RunSpeed, null);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Max animation speed-up: x{MaxAnimationSpeed.Value:0.0}", GUILayout.Width(220));
            float mas = GUILayout.HorizontalSlider(MaxAnimationSpeed.Value, 1f, 8f);
            if (Mathf.Abs(mas - MaxAnimationSpeed.Value) > 0.01f) MaxAnimationSpeed.Value = Mathf.Round(mas * 10f) / 10f;
            GUILayout.EndHorizontal();
            var me = _drivers.Values.FirstOrDefault(d => d != null && d.Rig.IsLocal);
            if (me != null && Mode.Value == AvatarMode.OnFoot && !string.IsNullOrEmpty(me.AnimationInfo))
                GUILayout.Label($"Now: {me.CurrentSpeed * 3.6f:0} km/h  ->  {me.AnimationInfo}");
            if (GUILayout.Button("Reset animation speeds"))
            {
                IdleSpeed.Value = (float)IdleSpeed.DefaultValue; WalkSpeed.Value = (float)WalkSpeed.DefaultValue;
                RunSpeed.Value = (float)RunSpeed.DefaultValue; SprintSpeed.Value = (float)SprintSpeed.DefaultValue;
                MaxAnimationSpeed.Value = (float)MaxAnimationSpeed.DefaultValue;
            }

            GUILayout.Space(6);
            GUILayout.Label("<b>Animations</b>  (Mixamo .fbx, for On Foot mode)");
            GUILayout.Label(Animations != null ? Animations.Summary() : "-");
            if (Animations != null) foreach (var m in Animations.Messages) GUILayout.Label("  " + m);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Animations Folder")) OpenFolder(AnimationFolder);
            if (GUILayout.Button("Reload Animations")) ReloadAnimations();
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label("<b>Status</b>");
            bool loading = _entries.Values.Any(e => e.Loading != null);
            GUILayout.Label(_status + (loading ? "  (loading...)" : ""));
            var mine = _drivers.Where(kv => kv.Value != null && kv.Value.Rig.IsLocal).Select(kv => kv.Value).ToList();
            int others2 = _drivers.Count(kv => kv.Value != null && !kv.Value.Rig.IsLocal);
            GUILayout.Label(mine.Count == 0
                ? (Mode.Value == AvatarMode.Off ? "Mode is Off." : SelectedTemplate() == null ? "No avatar loaded yet." : "No soapbox in this scene yet (start a level).")
                : $"Avatar attached to your soapbox" + (others2 > 0 ? $", and to {others2} other player(s)." : "."));
            foreach (var d in mine) if (!string.IsNullOrEmpty(d.DebugLine)) GUILayout.Label("  " + d.DebugLine);
            if (GUILayout.Button("Write diagnostics to log")) WriteDiagnostics();
            GUILayout.Label("Everything here is only visible to you. Other players still see the normal Zeepkist characters.");

            GUILayout.EndScrollView();
            if (GUILayout.Button("Close")) SetMenu(false);
            GUI.DragWindow();
        }

        /// <summary>Slider in km/h for a speed stored in m/s; keeps the speeds in order (pushes its neighbours).</summary>
        static void SpeedSlider(string label, ConfigEntry<float> e, float minKmh, float maxKmh, ConfigEntry<float> lower, ConfigEntry<float> higher)
        {
            const float Gap = 0.1f; // m/s
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {e.Value * 3.6f:0.#} km/h", GUILayout.Width(220));
            float kmh = GUILayout.HorizontalSlider(e.Value * 3.6f, minKmh, maxKmh);
            GUILayout.EndHorizontal();
            float v = Mathf.Round(kmh * 2f) / 2f / 3.6f; // 0.5 km/h steps
            if (Mathf.Abs(v - e.Value) < 0.01f) return;
            e.Value = v;
            if (higher != null && higher.Value < v + Gap) higher.Value = v + Gap;
            if (lower != null && lower.Value > v - Gap) lower.Value = Mathf.Max(0f, v - Gap);
        }

        static void Slider(string label, ConfigEntry<float> entry, float min, float max, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {entry.Value.ToString(fmt)}", GUILayout.Width(220));
            float v = GUILayout.HorizontalSlider(entry.Value, min, max);
            if (Mathf.Abs(v - entry.Value) > 0.0005f) entry.Value = Mathf.Round(v * 100f) / 100f;
            GUILayout.EndHorizontal();
        }

        // ------------------------------------------------------------------ materials editor

        void DrawMaterialWindow(int id)
        {
            Entry entry = null;
            if (_matEditFile != null) _entries.TryGetValue(_matEditFile, out entry);
            var t = entry?.Template;
            if (t == null)
            {
                GUILayout.Label(entry != null && entry.Loading != null ? "Loading avatar..." : "Select and load an avatar first.");
                if (GUILayout.Button("Close")) _matOpen = false;
                GUI.DragWindow();
                return;
            }

            GUILayout.Label($"Settings are saved to AvatarConfigs\\{Path.GetFileName(t.Config.Path)} and load with this avatar.");
            _matListScroll = GUILayout.BeginScrollView(_matListScroll, GUILayout.Height(170));
            for (int i = 0; i < t.Slots.Count; i++)
            {
                var s = t.Slots[i];
                var o = t.Config.Get(s.Data.Name);
                string tag = o.Hidden ? "  [hidden]" : o.IsDefault ? "" : "  *";
                if (GUILayout.Toggle(_matIndex == i, Pretty(s.Data.Name) + tag, "Button") && _matIndex != i) _matIndex = i;
            }
            GUILayout.EndScrollView();
            if (_matIndex >= t.Slots.Count) _matIndex = 0;
            if (t.Slots.Count == 0) { GUI.DragWindow(); return; }

            var slot = t.Slots[_matIndex];
            var md = slot.Data;
            var ov = t.Config.Get(md.Name);
            var before = ov.Clone();
            string geomBefore = ov.GeometryKey;

            _matScroll = GUILayout.BeginScrollView(_matScroll);
            GUILayout.Label($"<b>{Pretty(md.Name)}</b>   VRM: {md.Alpha}{(md.DoubleSided ? ", double sided" : "")}{(slot.Emission != null ? ", has glow map" : "")}" +
                            ((md.Emissive[0] + md.Emissive[1] + md.Emissive[2]) > 0.001f ? ", glow colour set" : ""));

            GUILayout.Label("Transparency");
            ov.Mode = Choice(ov.Mode, new[] { "Auto", "Solid", "Cutout", "Blended" });
            if (ShaderSet.EffectiveAlpha(md, ov) == VrmData.AlphaMode.Mask)
            {
                float cut = ov.Cutoff >= 0 ? ov.Cutoff : md.Cutoff;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Cutout threshold: {cut:0.00}", GUILayout.Width(160));
                float nc = GUILayout.HorizontalSlider(cut, 0.01f, 0.99f);
                if (Mathf.Abs(nc - cut) > 0.001f) ov.Cutoff = Mathf.Round(nc * 100f) / 100f;
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("Glow (emission)");
            ov.Emission = Choice(ov.Emission, new[] { "Auto (glow map only)", "Off", "On" });
            if (ov.Emission != EmissionMode.Off)
                ov.EmissionStrength = FloatRow("Glow strength", ov.EmissionStrength, 0f, 3f);

            GUILayout.Space(4);
            ov.Brightness = FloatRow("Brightness", ov.Brightness, 0.2f, 2f);
            var tint = ov.Tint;
            tint.r = FloatRow("Tint red", tint.r, 0f, 1f);
            tint.g = FloatRow("Tint green", tint.g, 0f, 1f);
            tint.b = FloatRow("Tint blue", tint.b, 0f, 1f);
            ov.Tint = tint;
            ov.Smoothness = FloatRow("Shininess", ov.Smoothness, 0f, 1f);

            GUILayout.Space(4);
            GUILayout.Label("Back faces");
            ov.DoubleSided = Choice(ov.DoubleSided, new[] { "Auto", "Double sided", "Single sided" });
            ov.TrimTransparent = GUILayout.Toggle(ov.TrimTransparent, " Trim fully transparent triangles (fixes see-through edges)");
            ov.Hidden = GUILayout.Toggle(ov.Hidden, " Hide this material");

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            bool reset = false;
            if (GUILayout.Button("Reset this material")) { t.Config.Materials[md.Name] = new MaterialOverride(); ov = t.Config.Get(md.Name); reset = true; }
            if (GUILayout.Button("Reset all")) { t.Config.Materials.Clear(); ov = t.Config.Get(md.Name); reset = true; }
            GUILayout.EndHorizontal();
            GUILayout.EndScrollView();

            if (reset || !Same(before, ov))
            {
                t.ApplyMaterialSettings();
                _matDirty = true;
                _matSaveAt = Time.unscaledTime + 1f;
            }
            if ((reset || ov.GeometryKey != geomBefore) && t.NeedsRebuild)
            {
                // transparency, back faces, trimming and hiding change the mesh itself
                if (entry.Data != null) Build(entry);
                _matDirty = true;
                _matSaveAt = Time.unscaledTime + 1f;
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Configs Folder")) OpenFolder(ConfigFolder);
            if (GUILayout.Button("Close")) { if (_matDirty) SaveMaterialConfig(); _matOpen = false; }
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }

        static string Pretty(string name)
        {
            int k = name.LastIndexOf('#');
            return k > 0 ? name.Substring(0, k) : name;
        }

        static bool Same(MaterialOverride a, MaterialOverride b) =>
            a.Mode == b.Mode && Mathf.Approximately(a.Cutoff, b.Cutoff) && a.Tint == b.Tint && Mathf.Approximately(a.Brightness, b.Brightness) &&
            a.Emission == b.Emission && Mathf.Approximately(a.EmissionStrength, b.EmissionStrength) && Mathf.Approximately(a.Smoothness, b.Smoothness) &&
            a.DoubleSided == b.DoubleSided && a.Hidden == b.Hidden && a.TrimTransparent == b.TrimTransparent;

        static T Choice<T>(T value, string[] labels) where T : struct, Enum
        {
            var values = (T[])Enum.GetValues(typeof(T));
            GUILayout.BeginHorizontal();
            for (int i = 0; i < values.Length && i < labels.Length; i++)
            {
                bool on = EqualityComparer<T>.Default.Equals(value, values[i]);
                if (GUILayout.Toggle(on, labels[i], "Button") && !on) value = values[i];
            }
            GUILayout.EndHorizontal();
            return value;
        }

        static float FloatRow(string label, float v, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {v:0.00}", GUILayout.Width(160));
            float n = GUILayout.HorizontalSlider(v, min, max);
            GUILayout.EndHorizontal();
            return Mathf.Abs(n - v) > 0.001f ? Mathf.Round(n * 100f) / 100f : v;
        }

        void SaveMaterialConfig()
        {
            _matDirty = false;
            if (_matEditFile == null || !_entries.TryGetValue(_matEditFile, out var e) || e.Template?.Config == null) return;
            try
            {
                e.Template.Config.Save(_matEditFile);
                Log.LogInfo("Saved material settings to " + e.Template.Config.Path);
            }
            catch (Exception ex) { Log.LogError("Could not save material settings: " + ex.Message); }
        }

        void WriteDiagnostics()
        {
            var t = SelectedTemplate();
            Log.LogInfo($"Diagnostics: mode={Mode.Value} template={(t != null ? t.Title + " h=" + t.Height : "none")} status={_status} loaded={string.Join(", ", _entries.Keys)}");
            Log.LogInfo($"Diagnostics: SetupCar objects: {FindObjectsOfType<SetupCar>().Length}, online players: {FindObjectsOfType<NetworkedZeepkistGhost>().Length}, drivers: {_drivers.Count}");
            foreach (var d in _drivers.Values)
                if (d != null)
                {
                    Log.LogInfo("Diagnostics: " + d.DebugLine);
                    if (d.Rig.IsLocal) d.Dump();
                }
            _status = "Diagnostics written to BepInEx\\LogOutput.log";
        }

        static void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Application.OpenURL("file:///" + path.Replace('\\', '/'));
            }
            catch (Exception e) { Log.LogError("Could not open folder: " + e.Message); }
        }

        void OnDestroy()
        {
            if (_matDirty) SaveMaterialConfig();
            DestroyDrivers();
            foreach (var e in _entries.Values) e.Template?.Destroy();
            _entries.Clear();
        }
    }
}
