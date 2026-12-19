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
        public const string Version = "1.0.2";
        public const float FallbackHeight = 1.0f;

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        public static ConfigEntry<AvatarMode> Mode;
        public static ConfigEntry<string> AvatarFile;
        public static ConfigEntry<float> HeightMultiplier, HeightOverride, ArmReach;
        public static ConfigEntry<Vector3> SeatOffset;
        public static ConfigEntry<bool> SpringBones, AutoBlink, Unlit;
        public static ConfigEntry<string> ShaderOverride;
        public static ConfigEntry<float> WalkSpeed, RunSpeed, SprintSpeed, MaxAnimationSpeed;
        public static ConfigEntry<KeyboardShortcut> MenuKey;

        public static AnimationLibrary Animations;
        public static string RootFolder, AvatarFolder, AnimationFolder;

        VrmTemplate _template;
        Task<VrmData> _loading;
        string _loadingFile;
        string _status = "";
        readonly Dictionary<SetupCar, AvatarDriver> _drivers = new Dictionary<SetupCar, AvatarDriver>();
        float _nextScan;
        Transform _holder;

        // UI
        bool _menuOpen;
        Rect _window = new Rect(40, 40, 460, 560);
        Vector2 _scroll;
        string[] _avatarFiles = new string[0];
        float _toastUntil;
        bool _savedCursorVisible;
        CursorLockMode _savedLock;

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
            WalkSpeed = Config.Bind("OnFoot", "WalkSpeed", 1.6f, "Speed (m/s) at which the Walk clip plays at normal speed.");
            RunSpeed = Config.Bind("OnFoot", "RunSpeed", 5f, "Speed (m/s) at which the Run clip plays at normal speed.");
            SprintSpeed = Config.Bind("OnFoot", "SprintSpeed", 9f, "Speed (m/s) at which the Sprint clip plays at normal speed.");
            MaxAnimationSpeed = Config.Bind("OnFoot", "MaxAnimationSpeed", 3f, "Fastest the run cycle may be sped up when the soapbox goes very fast.");
            MenuKey = Config.Bind("General", "MenuKey", new KeyboardShortcut(KeyCode.F8), "Opens the VRoid Zeepkist menu.");

            RootFolder = Path.Combine(Paths.GameRootPath, "VRoidZeepkist");
            AvatarFolder = Path.Combine(RootFolder, "Avatars");
            AnimationFolder = Path.Combine(RootFolder, "Animations");
            try
            {
                Directory.CreateDirectory(AvatarFolder);
                Directory.CreateDirectory(AnimationFolder);
            }
            catch (Exception e) { Log.LogError("Could not create folders: " + e.Message); }

            var holder = new GameObject("VRoidZeepkist_Templates");
            holder.SetActive(false);
            DontDestroyOnLoad(holder);
            _holder = holder.transform;

            Unlit.SettingChanged += (_, __) => ReloadAvatar();
            ShaderOverride.SettingChanged += (_, __) => ReloadAvatar();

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

        string SelectedPath()
        {
            if (_avatarFiles.Length == 0) return null;
            var f = AvatarFile.Value;
            if (string.IsNullOrEmpty(f) || !_avatarFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) f = _avatarFiles[0];
            return Path.Combine(AvatarFolder, f);
        }

        public void ReloadAvatar()
        {
            RefreshFileList();
            var path = SelectedPath();
            if (path == null)
            {
                DestroyDrivers();
                _template?.Destroy();
                _template = null;
                _status = "No .vrm files found. Put your VRoid avatar in the Avatars folder.";
                return;
            }
            _loadingFile = path;
            _status = "Loading " + Path.GetFileName(path) + " ...";
            // heavy parsing on a worker thread, Unity objects are created on the main thread afterwards
            _loading = Task.Run(() => VrmData.Load(path));
        }

        void FinishLoading()
        {
            var task = _loading;
            _loading = null;
            if (task.IsFaulted || task.Result == null)
            {
                var err = task.Exception?.GetBaseException().Message ?? "unknown error";
                _status = $"Failed to load {Path.GetFileName(_loadingFile)}: {err}";
                Log.LogError(_status + "\n" + task.Exception);
                _menuOpen = true;
                return;
            }
            try
            {
                Shader fallback = null;
                var anyCar = FindObjectOfType<SetupCar>();
                var anyChar = GameFields.Get<SkinnedMeshRenderer>(anyCar, "character");
                if (anyChar != null && anyChar.sharedMaterial != null) fallback = anyChar.sharedMaterial.shader;
                var shaders = ShaderSet.Create(Unlit.Value, ShaderOverride.Value, fallback);
                var t = VrmBuilder.Build(task.Result, _holder, shaders);
                DestroyDrivers();
                _template?.Destroy();
                _template = t;
                _status = $"Loaded '{t.Title}' ({Path.GetFileName(_loadingFile)}), {t.Height:0.00} m tall. Shaders: {shaders.Description}";
                Log.LogInfo(_status);
            }
            catch (Exception e)
            {
                _status = $"Failed to build {Path.GetFileName(_loadingFile)}: {e.Message}";
                Log.LogError(e);
                _menuOpen = true;
            }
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

        void DestroyDrivers()
        {
            foreach (var d in _drivers.Values) if (d != null) Destroy(d.gameObject);
            _drivers.Clear();
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            if (_loading != null && _loading.IsCompleted) FinishLoading();

            if (MenuKey.Value.IsDown()) SetMenu(!_menuOpen);
            if (_menuOpen) { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; }

            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 0.5f;

            // forget drivers whose car is gone
            foreach (var k in _drivers.Where(kv => kv.Key == null || kv.Value == null).Select(kv => kv.Key).ToList()) _drivers.Remove(k);

            if (Mode.Value == AvatarMode.Off || _template == null) { DestroyDrivers(); return; }

            // SetupCar only exists for local players (online players use SetupModelCar), so this never touches anyone else.
            foreach (var car in FindObjectsOfType<SetupCar>())
            {
                if (car == null || _drivers.ContainsKey(car)) continue;
                try { _drivers[car] = AvatarDriver.Create(car, _template); }
                catch (Exception e) { Log.LogError("Could not attach avatar: " + e); _status = "Error: " + e.Message; }
            }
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
                Cursor.visible = _savedCursorVisible;
                Cursor.lockState = _savedLock;
            }
        }

        // ------------------------------------------------------------------ UI

        void OnGUI()
        {
            if (!_menuOpen)
            {
                if (Time.unscaledTime < _toastUntil)
                {
                    var msg = _template == null ? $"VRoid Zeepkist: press {MenuKey.Value} to choose your avatar" : $"VRoid Zeepkist: '{_template.Title}' ready ({MenuKey.Value} for options)";
                    GUI.Box(new Rect(10, Screen.height - 40, 520, 28), msg);
                }
                return;
            }
            _window = GUILayout.Window(0x5650, _window, DrawWindow, $"VRoid Zeepkist {Version}   ({MenuKey.Value} to close)");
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
            var selected = SelectedPath() != null ? Path.GetFileName(SelectedPath()) : null;
            foreach (var f in _avatarFiles)
            {
                bool isSel = string.Equals(f, selected, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Toggle(isSel, f, "Button") && !isSel)
                {
                    AvatarFile.Value = f;
                    ReloadAvatar();
                }
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Avatars Folder")) OpenFolder(AvatarFolder);
            if (GUILayout.Button("Refresh")) { RefreshFileList(); ReloadAvatar(); }
            GUILayout.EndHorizontal();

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
            GUILayout.Label("<b>Animations</b>  (Mixamo .fbx, for On Foot mode)");
            GUILayout.Label(Animations != null ? Animations.Summary() : "-");
            if (Animations != null) foreach (var m in Animations.Messages) GUILayout.Label("  " + m);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Animations Folder")) OpenFolder(AnimationFolder);
            if (GUILayout.Button("Reload Animations")) ReloadAnimations();
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label("<b>Status</b>");
            GUILayout.Label(_loading != null ? "Loading..." : _status);
            int live = _drivers.Values.Count(d => d != null);
            GUILayout.Label(live == 0
                ? (Mode.Value == AvatarMode.Off ? "Mode is Off." : _template == null ? "No avatar loaded yet." : "No soapbox in this scene yet (start a level).")
                : $"Avatar attached to {live} soapbox(es):");
            foreach (var d in _drivers.Values) if (d != null && !string.IsNullOrEmpty(d.DebugLine)) GUILayout.Label("  " + d.DebugLine);
            if (GUILayout.Button("Write diagnostics to log")) WriteDiagnostics();
            GUILayout.Label("Only you see your avatar. Other players still see the normal Zeepkist character.");

            GUILayout.EndScrollView();
            if (GUILayout.Button("Close")) SetMenu(false);
            GUI.DragWindow();
        }

        void WriteDiagnostics()
        {
            Log.LogInfo($"Diagnostics: mode={Mode.Value} template={(_template != null ? _template.Title + " h=" + _template.Height : "none")} status={_status}");
            Log.LogInfo($"Diagnostics: SetupCar objects in scene: {FindObjectsOfType<SetupCar>().Length}, drivers: {_drivers.Count}");
            foreach (var d in _drivers.Values)
                if (d != null) { Log.LogInfo("Diagnostics: " + d.DebugLine); d.Dump(); }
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
            DestroyDrivers();
            _template?.Destroy();
        }
    }
}
