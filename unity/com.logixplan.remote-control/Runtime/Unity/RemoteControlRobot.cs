// Put this on the root ArticulationBody of a robot. It connects to a Remote Control controller,
// announces the robot's joints, and executes motion goals (pause / resume / cancel / stop included).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [DisallowMultipleComponent]
    [AddComponentMenu("LogixPlan/LogixPlan Client")]
    public sealed class RemoteControlRobot : MonoBehaviour
    {
        public enum ConnectionSource
        {
            [Tooltip("%RC_CONFIG_DIR%\\remote_control.json - the one config file shared with the controller")]
            ConfigFile,
            [Tooltip("The Controller Url field below (quick tests)")]
            ControllerUrl,
        }

        [Header("Connection")]
        [Tooltip("Where the communication type and parameters come from. Config File reads " +
                 "%RC_CONFIG_DIR%\\remote_control.json, the same file the controller uses.")]
        public ConnectionSource connectionSource = ConnectionSource.ConfigFile;
        [Tooltip("Used when Connection Source = Controller Url: ws://host:8765/motion, or mqtt://[user:pass@]broker:1883/<prefix>")]
        public string controllerUrl = "ws://localhost:8765/motion";
        [Tooltip("Identifies this robot to the controller (and names its data folder). Empty = generated from the " +
                 "GameObject name, unique in the scene; the controller also renames robots whose id is already online")]
        public string robotId = "";
        [Tooltip("Human-readable name shown by the controller. Empty = the robot id")]
        public string displayName = "";

        /// <summary>Robot id in use: the session's (the controller may have renamed it), else the Robot Id field,
        /// else one generated from the GameObject name (lowercase, '-' for unusual characters, '-2', '-3' … for
        /// robots in the loaded scenes that would get the same id).</summary>
        public string RobotId => Session != null ? Session.RobotId
            : !string.IsNullOrWhiteSpace(robotId) ? robotId.Trim() : AutoRobotId();

        static string Slug(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in (name ?? "").Trim().ToLowerInvariant())
                sb.Append(char.IsLetterOrDigit(c) && c < 128 || c == '_' || c == '-' ? c : '-');
            var slug = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-{2,}", "-").Trim('-');
            return slug.Length > 0 ? slug : "robot";
        }

        static string HierarchyPath(Transform t)
        {
            var path = t.GetSiblingIndex().ToString("D4");
            for (var p = t.parent; p != null; p = p.parent) path = p.GetSiblingIndex().ToString("D4") + "/" + path;
            return t.gameObject.scene.buildIndex.ToString("D4") + ":" + t.gameObject.scene.name + "/" + path;
        }

        string AutoRobotId()
        {
            var baseId = Slug(gameObject.name);
            var taken = new HashSet<string>();
            foreach (var r in FindObjectsByType<RemoteControlRobot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (r != this && !string.IsNullOrWhiteSpace(r.robotId)) taken.Add(r.robotId.Trim());
            var same = FindObjectsByType<RemoteControlRobot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(r => string.IsNullOrWhiteSpace(r.robotId) && Slug(r.gameObject.name) == baseId)
                .OrderBy(r => HierarchyPath(r.transform), StringComparer.Ordinal).ToList();
            int n = 1;
            foreach (var r in same)
            {
                var candidate = n == 1 ? baseId : $"{baseId}-{n}";
                while (taken.Contains(candidate)) candidate = $"{baseId}-{++n}";
                taken.Add(candidate);
                n++;
                if (r == this) return candidate;
            }
            return baseId;
        }

        /// <summary>Display name actually used: the Display Name field, else the robot id.</summary>
        public string DisplayName => !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : RobotId;

        [Header("Data names")]
        [Tooltip("Project name reported to the controller, which files this robot's data (description, saved poses) " +
                 "under <data_dir>/<project>/<stage>/<robot id>. Empty = the Unity project's folder name")]
        public string projectName = "";
        [Tooltip("Stage name reported to the controller. Empty = the name of the scene this robot is in")]
        public string stageName = "";

        [Header("Joints")]
        [Tooltip("Root of the articulation; defaults to this GameObject's ArticulationBody")]
        public ArticulationBody articulationRoot;
        [Tooltip("Used for joints without an override (rad/s or m/s). 0 = unlimited")]
        public float defaultMaxVelocity = 2.0f;
        public List<JointOverride> jointOverrides = new List<JointOverride>();

        [Tooltip("Keep Unity running when its window loses focus (e.g. while you type in the controller's " +
                 "terminal). Without it Unity pauses, heartbeats stop, and the controller drops the robot.")]
        public bool runInBackground = true;

        [Tooltip("Turn off gravity on the robot's own links while this component runs (like Isaac Sim's position-" +
                 "controlled robots). Light links on Acceleration drives otherwise sag under gravity, giving pose-dependent " +
                 "tracking errors. Other objects keep their gravity; the scene file is not changed.")]
        public bool disableRobotGravity = true;

        [Tooltip("Ignore collisions between this robot's own links (like Isaac Sim). Imported convex collision " +
                 "shapes often overlap neighbouring links and would jam the joints. Contact with other objects is kept.")]
        public bool ignoreSelfCollisions = true;

        [Header("Motion")]
        [Tooltip("Also drive each joint with the target's speed, not just its position. Removes most of the lag " +
                 "of damped drives behind moving targets.")]
        public bool velocityFeedForward = true;

        [Tooltip("Seconds to slow to a halt on pause / cancel / stop")]
        [Min(0.01f)] public float decelTime = 0.4f;

        [Header("Mobile base")]
        [Tooltip("A robot on wheels: switch Drive on and turning its drive wheels moves it over the floor (before " +
                 "2026-11 the separate Mobile Base Drive component)")]
        public MobileBase mobileBase = new MobileBase();

        [Header("Debug")]
        [Tooltip("Write commanded vs measured joint motion for every physics step to Logs/rc_tracking.csv")]
        public bool recordTracking = false;
        public bool showOverlay = true;
        [Tooltip("Overlay starts expanded (joint list, recent messages) or as one summary line; click it or press the toggle key to switch")]
        public bool overlayExpanded = true;
        [Tooltip("The overlay is collapsed whenever Play starts, whatever the setting above was left at (it takes too much room " +
                 "of the Game view otherwise), and with several robots the collapsed overlays are one line for all of them")]
        public bool startCollapsed = true;
        [Tooltip("Key that opens / closes the overlay while the Game view has focus (None = click only)")]
        public KeyCode overlayToggleKey = KeyCode.F1;
        [Tooltip("Overlay text size in pixels at 1080p (scaled up for larger Game view resolutions)")]
        [Range(8, 40)] public int overlayFontSize = 14;
        public bool logMessages = false;

        [Header("Markers")]
        [Tooltip("Draw the frames and kinematic chains the controller sends (TCP, targets, user frames). Click a " +
                 "frame in the Game view, or select it in the Hierarchy, to pick it as the target in the controller")]
        public bool showMarkers = true;

        [Header("Targets")]
        [Tooltip("Ctrl+click on an object creates a target there. On: the target is attached to the clicked object " +
                 "(moves with it). Off: it goes under the scene's \"Targets\" object")]
        public bool attachNewTargets = false;
        [Tooltip("Orientation of targets made by Ctrl+click. Approach: z into the surface, x towards the robot. " +
                 "Surface: z out of the surface. Keep TCP: the TCP's current orientation")]
        public ClickOrientation clickTargetOrientation = ClickOrientation.Approach;

        /// <summary>World rotation of the TCP marker currently shown (null if none).</summary>
        public Quaternion? TcpRotation => _markers?.TcpRotation();

        MarkerLayer _markers;

        public RobotSession Session { get; private set; }

        /// <summary>Project name actually reported (Inspector value, else the project folder / product name).</summary>
        public string ProjectName => !string.IsNullOrWhiteSpace(projectName) ? projectName.Trim()
            : Application.isEditor ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Application.dataPath))
            : Application.productName;

        /// <summary>Stage name actually reported (Inspector value, else this robot's scene).</summary>
        public string StageName => !string.IsNullOrWhiteSpace(stageName) ? stageName.Trim()
            : !string.IsNullOrEmpty(gameObject.scene.name) ? gameObject.scene.name : RobotSession.DefaultName;

        readonly Queue<string> _recent = new Queue<string>();
        string _endpoint = "";
        ArticulationJointDriver _driver;
        GUIStyle _style;
        Vector2 _overlaySize;                 // the box's size last drawn (unscaled GUI units)

        // every robot drawing an overlay, in the order they are stacked down the Game view's left edge (each one had
        // its box at the same place before: with several robots they lay on top of each other)
        static readonly List<RemoteControlRobot> Overlays = new List<RemoteControlRobot>();
        const float OverlayMargin = 10f, OverlayGap = 4f;

        void OnEnable()
        {
            if (startCollapsed && Application.isPlaying) overlayExpanded = false;
            if (!Overlays.Contains(this)) Overlays.Add(this);
            StartStallRecorders();
            ApplyCommandLine();
            if (articulationRoot == null) articulationRoot = FindArticulationRoot();
            if (articulationRoot == null)
            {
                Debug.LogError("[RemoteControl] no ArticulationBody on this object or its children — " +
                               "put this component on (or above) a robot built from ArticulationBody joints", this);
                enabled = false;
                return;
            }
            IRobotTransport transport;
            try
            {
                if (connectionSource == ConnectionSource.ConfigFile)
                {
                    string path = RemoteControlConfig.SystemConfigPath();
                    var config = RemoteControlConfig.Load(path);
                    transport = RemoteControlConfig.RobotTransportFromConfig(config);
                    _endpoint = RemoteControlConfig.Describe(config);
                    Debug.Log($"[RemoteControl] config: {path} → {_endpoint}", this);
                }
                else
                {
                    transport = TransportFactory.FromUrl(controllerUrl);
                    _endpoint = controllerUrl;
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[RemoteControl] {e.Message}", this);
                enabled = false;
                return;
            }
            if (runInBackground) Application.runInBackground = true;
            DisableConflictingControllers();
            if (ignoreSelfCollisions) IgnoreSelfCollisions();
            if (disableRobotGravity) DisableRobotGravity();
            var driver = new ArticulationJointDriver(articulationRoot, jointOverrides, defaultMaxVelocity)
            {
                VelocityFeedForward = velocityFeedForward,
            };
            _driver = driver;
            EnsureMobileBase();
            if (recordTracking)
            {
                // one file per robot (several robots in a scene must not share it); a file that cannot be opened only
                // skips the recording - it must never keep the robot from connecting
                var path = $"Logs/rc_tracking_{Slug(RobotId)}.csv";
                try
                {
                    System.IO.Directory.CreateDirectory("Logs");
                    driver.Trace = new System.IO.StreamWriter(path, false) { AutoFlush = false };
                    Debug.Log($"[RemoteControl] recording joint tracking to {path}", this);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RemoteControl] not recording joint tracking: cannot write {path} ({e.Message})", this);
                }
            }
            Session = new RobotSession(transport, driver, RobotId, DisplayName, decelTime)
            {
                Project = ProjectName,
                Stage = StageName,
                InEditor = Application.isEditor,
            };
            var root = articulationRoot;
            Session.Describer = tree =>
            {
                var d = ArticulationDescriber.Describe(root, driver, tree, gameObject);
                // a mobile base carries the robot instance's frame along (its own Transform stays where it was placed)
                var drive = mobileBase;
                d["robot_pose"] = drive.drive
                    ? ArticulationDescriber.Pose(drive.TravelRotation * transform.position + drive.TravelOffset,
                                                 drive.TravelRotation * transform.rotation)
                    : ArticulationDescriber.Pose(transform.position, transform.rotation);
                var mobile = drive.Describe(driver);
                if (mobile != null) d["mobile_base"] = mobile;      // the Toolbox's Drive tab uses it
                d["targets"] = ListTargets();
                d["camera_names"] = new JArray(GetComponentsInChildren<RobotCamera>().Select(c => c.cameraName));
                d["io"] = new JArray(SuctionCup.All.Where(c => c != null).Select(c => c.State())
                    .Concat(SceneDevices.All(gameObject.scene).Select(SceneDevices.State)));
                // a robot asset brings its Toolbox setup along: used where nothing is saved for it yet
                var setup = tree ? GetComponent<RobotSetup>()?.Json() : null;
                if (setup != null) d["setup"] = setup;
                return d;
            };
            Session.GeometryDescriber = () => CollisionDescriber.Describe(root, GetComponent<GraspAttach>());
            // io: the scene's suction cups, by name (the cup's or a tool's above it) - and devices (SceneDevices)
            Session.IoHandler = payload =>
            {
                var name = payload["name"]?.Value<string>() ?? "";
                var value = payload["value"];
                bool on = value != null && (value.Type == JTokenType.Boolean ? value.Value<bool>()
                                            : value.Type == JTokenType.String ? value.Value<string>() == "on"
                                            : value.Value<double>() != 0);
                var cup = SuctionCup.All.FirstOrDefault(c => c != null && c.Answers(name));
                if (cup == null)
                {
                    // not a cup: a device in the scene (a conveyor belt …) - anything with Run / Stop
                    var device = SceneDevices.Find(FindSceneObject(name));
                    if (device != null)
                    {
                        var st = SceneDevices.Switch(device, value);
                        st["ok"] = true;
                        return st;
                    }
                    var known = SceneDevices.All(gameObject.scene).Select(d => d.name)
                        .Concat(SuctionCup.All.Where(c => c != null).Select(c => c.name)).Distinct().ToList();
                    return new JObject { ["ok"] = false, ["message"] = $"no suction cup or device '{name}'" +
                        (known.Count > 0 ? $" (there are: {string.Join(", ", known)})"
                                         : " (a device is a component with Run and Stop methods)") };
                }
                var state = cup.Set(on);
                state["ok"] = true;
                return state;
            };
            Session.SceneHandler = HandleScene;
            Session.CameraCapture = request =>
            {
                // true = every camera, "name" or ["name", …] = those
                var wanted = request.Type == JTokenType.Boolean ? null
                    : request.Type == JTokenType.Array ? request.Values<string>().ToList()
                    : new List<string> { request.Value<string>() };
                var images = new JObject();
                foreach (var cam in GetComponentsInChildren<RobotCamera>())
                    if (cam.isActiveAndEnabled && (wanted == null || wanted.Contains(cam.cameraName)))
                        images[cam.cameraName] = cam.Capture(root.transform);
                return images;
            };
            Session.MobileBaseForHello = () =>
            {
                try
                {
                    var mb = mobileBase.Describe(driver);
                    Debug.Log($"[RemoteControl] hello mobile_base for '{RobotId}': {(mb != null ? "included" : "null (no drive or not ready)")}", this);
                    return mb;
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[RemoteControl] MobileBaseForHello threw for '{RobotId}': {ex.Message}", this);
                    return null;
                }
            };
            Session.TeleportRootHandler = (pos, ori) =>
            {
                // pos in ROS convention. FromRos: Unity.x=-ros.y, Unity.y=ros.z, Unity.z=ros.x
                var p = new UnityEngine.Vector3(-(float)pos[1], (float)pos[2], (float)pos[0]);
                // ori null = position-only move, keep current rotation
                var q = ori != null
                    ? new UnityEngine.Quaternion((float)ori[1], -(float)ori[2], -(float)ori[0], (float)ori[3])
                    : root.transform.rotation;
                // a mobile base holds its root where it was driven: it moves the hold (and mounted robots) along
                if (mobileBase.Active)
                {
                    mobileBase.TeleportTo(p, q);
                    return;
                }
                var wasImmovable = root.immovable;
                if (wasImmovable) root.immovable = false;
                root.TeleportRoot(p, q);
                if (wasImmovable) root.immovable = true;
            };
            RobotSession.SoftwareVersion = "remote-control-unity/" + LogixPlanVersion.Package;      // the Toolbox's About lists it
            Session.TargetHandler = HandleTarget;
            RemoteControlTarget.AttachNewTargets = attachNewTargets;
            RemoteControlTarget.NewTargetOrientation = clickTargetOrientation;
            RemoteControlTarget.AdoptChildrenOfRoot(gameObject.scene);
            Session.MessageTraced += Trace;
            Session.ConnectionChanged += OnConnectionChanged;
            Session.Renamed += (oldId, newId) =>
                Debug.LogWarning($"[RemoteControl] the controller already has a robot '{oldId}' - this robot is now '{newId}'", this);
            if (showMarkers)
            {
                _markers = new MarkerLayer(this);
                Session.Visualizer = payload => _markers.Apply(payload);
                _markers.Edited += (itemId, parent, pose) =>
                {
                    Session?.Edited(itemId, parent, pose, "editor");
                    if (logMessages) Debug.Log($"[RemoteControl] edited {itemId} in {parent}: {pose.ToString(Newtonsoft.Json.Formatting.None)}", this);
                };
            }
            Session.Start();
            Debug.Log($"[RemoteControl] '{RobotId}' in {Session.Project} / {Session.Stage} with {driver.Joints.Count} joints " +
                      $"({string.Join(", ", driver.Joints.Select(j => j.Name))}) → {_endpoint}", this);
        }

        /// <summary>
        /// This object's ArticulationBody, else the first chain root among its children
        /// (URDF Importer robots: the top object has none; the chain starts at e.g. base_link).
        /// </summary>
        ArticulationBody FindArticulationRoot()
        {
            var own = GetComponent<ArticulationBody>();
            if (own != null) return own;
            foreach (var body in GetComponentsInChildren<ArticulationBody>(true))
                if (body.isRoot) return body;
            return null;
        }

        // Other components that write ArticulationBody drive targets every frame would fight the remote control.
        // Matched by type name so this package doesn't depend on theirs.
        static readonly string[] ConflictingControllers =
        {
            "Unity.Robotics.UrdfImporter.Control.Controller",   // URDF Importer keyboard jogging
            "RoboSynth.UnityTools.JointTargetController",       // RoboSynth inspector sliders
            "RobotJogController",                               // RoboSynth jog window helper (global namespace)
        };

        void DisableConflictingControllers()
        {
            foreach (var mb in GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || mb == this || !mb.enabled) continue;
                if (Array.IndexOf(ConflictingControllers, mb.GetType().FullName) < 0) continue;
                mb.enabled = false;
                Debug.Log($"[RemoteControl] disabled {mb.GetType().Name} on '{mb.name}' — it would fight the remote control " +
                          "over the joint targets (re-enable it when you remove LogixPlan Client)", mb);
            }
        }

        void DisableRobotGravity()
        {
            int n = 0;
            foreach (var body in articulationRoot.GetComponentsInChildren<ArticulationBody>(true))
                if (body.useGravity) { body.useGravity = false; n++; }
            if (n > 0)
                Debug.Log($"[RemoteControl] gravity off on {n} robot link(s) — drives hold the pose like real servos", this);
        }

        void IgnoreSelfCollisions()
        {
            var colliders = articulationRoot.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
                for (int j = i + 1; j < colliders.Length; j++)
                    Physics.IgnoreCollision(colliders[i], colliders[j], true);
            if (colliders.Length > 1)
                Debug.Log($"[RemoteControl] ignoring collisions between the robot's own {colliders.Length} colliders", this);
        }

        void Reset()   // when the component is added in the editor: pre-fill the root and auto-generate ID
        {
            articulationRoot = FindArticulationRoot();
            GenerateRobotId();
        }

        /// <summary>Player builds: -controllerUrl ws://host:8765/motion  -robotId my-arm</summary>
        void ApplyCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-controllerUrl") { controllerUrl = args[i + 1]; connectionSource = ConnectionSource.ControllerUrl; }
                else if (args[i] == "-robotId") robotId = args[i + 1];
            }
        }

        void FixedUpdate()
        {
            if (Session == null)
            {
                mobileBase.Step();              // not connected: the base is still held where it stands
                return;
            }
            double now = Time.realtimeSinceStartupAsDouble;
            // only stalls while the robot moves matter (an idle robot does not jerk)
            if (_lastStep > 0 && now - _lastStep > 1.0 && Session.Executor.ActiveGoalIds.Count > 0)
                ReportHitch(now - _lastStep, now);
            _lastStep = now;
            Session.Update(Time.fixedDeltaTime, now);
            _driver?.EndStep();
            // after this step's joint targets were written: the wheels move the base (and hold it between drives)
            mobileBase.Step();
        }

        void Start()
        {
            // in Start, not OnEnable: an old scene's Mobile Base Drive moves its settings in from its Awake first
            if (mobileBase.drive) mobileBase.Start(this);
        }

        double _lastStep, _lastHitchLog = double.NegativeInfinity, _worstHitch;
        int _hitches;
        string _worstBreakdown = "";

        // Profiler markers read when Unity stalls, to say where the time went (the Editor records them without the
        // Profiler window). Names that do not exist in this Unity version are skipped.
        static readonly string[] StallMarkers =
        {
            "PlayerLoop", "EditorLoop", "FixedUpdate.PhysicsFixedUpdate", "Update.ScriptRunBehaviourUpdate",
            "PreLateUpdate.ScriptRunBehaviourLateUpdate", "PostLateUpdate.FinishFrameRendering",
            "Gfx.WaitForPresentOnGfxThread", "WaitForTargetFPS", "Application.Idle", "GUI.Repaint",
            "EditorApplication.update", "Inspector.Repaint", "SceneView.Repaint", "GameView.Repaint",
        };
        List<(string name, global::Unity.Profiling.ProfilerRecorder rec)> _stallRecorders;

        void StartStallRecorders()
        {
            _stallRecorders = new List<(string, global::Unity.Profiling.ProfilerRecorder)>();
            var handles = new List<global::Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle>();
            global::Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle.GetAvailable(handles);
            foreach (var h in handles)
            {
                var name = global::Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle.GetDescription(h).Name;
                if (Array.IndexOf(StallMarkers, name) >= 0 && _stallRecorders.All(r => r.name != name))
                    _stallRecorders.Add((name, new global::Unity.Profiling.ProfilerRecorder(h, 1,
                        global::Unity.Profiling.ProfilerRecorderOptions.Default)));
            }
            foreach (var r in _stallRecorders) r.rec.Start();
        }

        void StopStallRecorders()
        {
            if (_stallRecorders == null) return;
            foreach (var r in _stallRecorders) r.rec.Dispose();
            _stallRecorders = null;
        }

        /// <summary>Where the last (stalled) frame spent its time: markers above 50 ms, plus frame-rate settings.</summary>
        string StallBreakdown()
        {
            var parts = new List<string>();
            if (_stallRecorders != null)
                foreach (var (name, rec) in _stallRecorders)
                    if (rec.Valid && rec.LastValue > 50_000_000)        // nanoseconds
                        parts.Add($"{name} {rec.LastValue / 1e9:0.00} s");
            parts.Add($"targetFrameRate {Application.targetFrameRate}, vSync {QualitySettings.vSyncCount}, " +
                      $"runInBackground {Application.runInBackground}, focused {Application.isFocused}");
            return string.Join("; ", parts);
        }

        /// <summary>Unity went a while without a physics step (slow render / Editor frame). The session keeps the
        /// link alive from a background thread; motion just takes longer. Logged at most every 30 s, with where the
        /// worst stalled frame spent its time.</summary>
        void ReportHitch(double seconds, double now)
        {
            _hitches++;
            if (seconds > _worstHitch) _worstBreakdown = StallBreakdown();
            _worstHitch = Math.Max(_worstHitch, seconds);
            if (now - _lastHitchLog < 30) return;
            Debug.LogWarning($"[RemoteControl] Unity stalled {_hitches}x while the robot moved, up to {_worstHitch:0.0} s " +
                             "without a physics step. If 'focused False' below: the Editor throttles itself when it is not the " +
                             "focused window - click into Unity, use the Toolbox's View > Keep Toolbox on top, or a built " +
                             "player. Otherwise see Window > Analysis > Profiler. The connection is kept alive.\n" +
                             $"Worst stall: {_worstBreakdown}", this);
            _lastHitchLog = now;
            _hitches = 0;
            _worstHitch = 0;
        }

        void OnConnectionChanged(bool connected, string reason)
        {
            if (connected) Debug.Log($"[RemoteControl] connected → {_endpoint}", this);
            else Debug.LogWarning($"[RemoteControl] disconnected: {reason ?? "unknown reason"}", this);
        }

        void LateUpdate()
        {
            if (_markers == null) return;
            _markers.LateUpdate();
            var focus = _markers.TakeFocusRequest();
            if (focus != null) FocusInEditor(focus);
        }

        /// <summary>Editor: select a marker (TCP, frame) and show it in the Scene view, ready for the Move / Rotate
        /// tools. Clicking it in the Scene view often hits the robot's mesh instead (the TCP sits inside the tool).</summary>
        public void FocusInEditor(string itemId) => FocusInEditor(_markers?.GameObjectOf(itemId));

        public void FocusInEditor(GameObject go)
        {
#if UNITY_EDITOR
            if (go == null) return;
            UnityEditor.Selection.activeGameObject = go;
            UnityEditor.EditorGUIUtility.PingObject(go);
            var view = UnityEditor.SceneView.lastActiveSceneView;
            if (view != null)
            {
                view.Focus();
                view.Frame(new Bounds(go.transform.position, Vector3.one * 0.5f), false);
            }
            if (UnityEditor.Tools.current != UnityEditor.Tool.Rotate) UnityEditor.Tools.current = UnityEditor.Tool.Move;
#endif
        }

        /// <summary>Pick a marker as the target: highlights it and reports `selected` to the controller.</summary>
        public void SelectMarker(string itemId, string source)
        {
            if (_markers == null || !_markers.IsSelectable(itemId)) return;
            _markers.Highlight(itemId);
            Session?.Select(itemId, source);
            if (logMessages) Debug.Log($"[RemoteControl] selected {itemId} ({source})", this);
        }

        void OnValidate()
        {
            RemoteControlTarget.AttachNewTargets = attachNewTargets;
            RemoteControlTarget.NewTargetOrientation = clickTargetOrientation;
#if UNITY_EDITOR
            // Auto-populate empty fields: defer so RecordObject/SetDirty work outside serialization context.
            if (string.IsNullOrWhiteSpace(robotId))
                UnityEditor.EditorApplication.delayCall += () => { if (this != null) GenerateRobotId(); };
#endif
        }

        [ContextMenu("Generate Robot ID")]
        void GenerateRobotId()
        {
#if UNITY_EDITOR
            UnityEditor.Undo.RecordObject(this, "Generate Robot ID");
#endif
            if (string.IsNullOrWhiteSpace(robotId))     robotId     = AutoRobotId();
            if (string.IsNullOrWhiteSpace(displayName)) displayName = robotId.Trim();
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        }

        /// <summary>Rotation for a target clicked at `point` (uses this robot's settings, TCP and position).</summary>
        public Quaternion ClickTargetRotation(Vector3 point, Vector3 normal, Vector3 viewForward) =>
            RemoteControlTarget.Orientation(clickTargetOrientation, point, normal, viewForward, TcpRotation,
                                            articulationRoot != null ? articulationRoot.transform.position : transform.position);

        // ── targets (owned by the scene) ─────────────────────────────────────

        static JObject LocalPose(Transform frame, Vector3 position, Quaternion rotation) =>
            ArticulationDescriber.Pose(frame.InverseTransformPoint(position), Quaternion.Inverse(frame.rotation) * rotation);

        /// <summary>op "hold": the hands `hands` (link names) hold the object `name` together - a box pressed between
        /// two hands. `mode` how: "attach" (the object moves rigidly with the first hand; the others press on it, the
        /// Toolbox moves them along) - no contact physics, works for any object with a collider. "friction" (held by
        /// the hands' contact forces) and "under" (lifted on fingers under its edges) are not built yet.
        /// A first hand without a gripper (a welder's flange, a link without fingers; or a robot without Grasp Attach):
        /// the object is fixed to that link as it is (SceneAttachment) - it needs no collider then.</summary>
        JObject Hold(Transform t, JObject payload)
        {
            var mode = payload["mode"]?.Value<string>() ?? "attach";
            var hands = (payload["hands"] as JArray)?.Values<string>().ToList() ?? new List<string>();
            if (mode != "attach")
                return new JObject { ["ok"] = false, ["message"] = $"hold mode '{mode}' is not built yet (attach is)" };
            if (hands.Count == 0)
                return new JObject { ["ok"] = false, ["message"] = "hold needs 'hands': the hand links that hold it" };
            var link = FindLinkOfRobot(hands[0]);
            if (link == null)
                return new JObject { ["ok"] = false, ["message"] = $"this robot has no link '{hands[0]}'" };
            var grasp = GetComponent<GraspAttach>();
            var g = t.GetComponent<Graspable>();
            if (grasp != null && grasp.HasGripper(link.name))
            {
                if (g == null)
                {
                    if (t.GetComponentInChildren<Collider>(true) == null)
                        return new JObject { ["ok"] = false, ["message"] = $"'{t.name}' has no collider" };
                    g = t.gameObject.AddComponent<Graspable>();
                }
                t.GetComponent<SceneAttachment>()?.Detach();
                if (grasp.Attach(link.name, g, pinned: true))
                    return new JObject { ["ok"] = true, ["path"] = PathOfTransform(t), ["mode"] = mode,
                                         ["held_by"] = new JArray(hands) };
            }
            // no gripper on this link: fixed to it as it is
            if (g != null && grasp != null) grasp.ReleaseObject(g);
            if (link.IsChildOf(t))
                return new JObject { ["ok"] = false, ["message"] = $"'{t.name}' is part of the robot's link '{link.name}'" };
            bool snapped = payload["snap"]?.Type == JTokenType.Boolean && payload["snap"].Value<bool>() && SnapToLink(t, link);
            var attachment = t.GetComponent<SceneAttachment>() ?? t.gameObject.AddComponent<SceneAttachment>();
            attachment.Attach(link, transform);
            Debug.Log($"[RemoteControl] '{PathOfTransform(t)}' fixed to the link '{link.name}' (no gripper there)", t);
            return new JObject { ["ok"] = true, ["path"] = PathOfTransform(t), ["mode"] = mode,
                                 ["held_by"] = new JArray(hands), ["fixed_to_link"] = true, ["snapped"] = snapped };
        }

        /// <summary>The object moved - turned as it is - so that the middle of its top is at the gripper: the cup's face
        /// (a Suction Cup, its TcpLink frame), else the TcpLink / tool frame below the link, else the link itself. What
        /// "picking it up" without driving the arm to it means; the carried object then reaches where the arm reaches.</summary>
        bool SnapToLink(Transform t, Transform link)
        {
            Vector3 target;
            var cup = link.GetComponent<SuctionCup>();
            if (cup != null)
                target = cup.Face();
            else
            {
                var tcp = link.GetComponentsInChildren<Transform>(true).FirstOrDefault(
                    x => x != link && x.name.IndexOf("tcp", System.StringComparison.OrdinalIgnoreCase) >= 0);
                target = tcp != null ? tcp.position : link.position;
            }
            bool any = false;
            var box = new Bounds();
            foreach (var r in t.GetComponentsInChildren<Renderer>(false))
            {
                if (!any) { box = r.bounds; any = true; }
                else box.Encapsulate(r.bounds);
            }
            if (!any) return false;
            var top = new Vector3(box.center.x, box.max.y, box.center.z);
            t.position += target - top;
            Debug.Log($"[RemoteControl] '{PathOfTransform(t)}' brought to the gripper '{link.name}' before it is fixed to it", t);
            return true;
        }

        /// <summary>op "release": whatever holds the object `name` lets go of it (only of it).</summary>
        JObject ReleaseHeld(Transform t)
        {
            var fixedTo = t.GetComponent<SceneAttachment>();
            if (fixedTo != null)
            {
                string link = fixedTo.Link != null ? fixedTo.Link.name : "";
                fixedTo.Detach();
                Destroy(fixedTo);
                return new JObject { ["ok"] = true, ["path"] = PathOfTransform(t), ["released"] = true, ["hand"] = link };
            }
            var g = t.GetComponent<Graspable>();
            var hand = g != null ? GetComponent<GraspAttach>()?.ReleaseObject(g) : null;
            return new JObject { ["ok"] = true, ["path"] = PathOfTransform(t), ["released"] = hand != null,
                                 ["hand"] = hand ?? "" };
        }

        /// <summary>op "bounds": where a scene object is and how tall - its meshes' (else colliders') world box: the
        /// centre in the robot's root frame (ROS: x forward, y left, z up, m) and the box's extent along the world's up
        /// (Unity y) with the height of its bottom: what placing a carried object on another needs. Works on a carried
        /// object (it has no collider the planner sees). `pose` is the object's own transform in the same frame.</summary>
        JObject HandleBounds(JObject payload)
        {
            var name = payload["name"]?.Value<string>() ?? "";
            var t = FindSceneObject(name);
            if (t == null) return new JObject { ["ok"] = false, ["message"] = $"no scene object '{name}'" };
            bool any = false;
            var box = new Bounds();
            foreach (var r in t.GetComponentsInChildren<Renderer>(false))
            {
                if (!any) { box = r.bounds; any = true; }
                else box.Encapsulate(r.bounds);
            }
            if (!any)
                foreach (var c in t.GetComponentsInChildren<Collider>(false))
                {
                    if (!any) { box = c.bounds; any = true; }
                    else box.Encapsulate(c.bounds);
                }
            if (!any) return new JObject { ["ok"] = false, ["message"] = $"'{t.name}' has no mesh or collider to measure" };
            var root = articulationRoot != null ? articulationRoot.transform : transform;
            var reply = new JObject
            {
                ["ok"] = true, ["name"] = t.name, ["path"] = PathOfTransform(t),
                ["center"] = LocalPose(root, box.center, Quaternion.identity)["position"],
                ["size"] = new JArray((double)box.size.z, (double)box.size.x, (double)box.size.y),   // ROS-like: x, y, z
                ["height"] = (double)box.size.y, ["bottom_up"] = (double)box.min.y,
                ["pose"] = LocalPose(root, t.position, t.rotation),       // the object's own frame: where it is, how it is turned
                // absolute: the middle of its box in Unity's world, and in the USD / Omniverse scene's frame (Z up, metres:
                // Unity = (-x, z, -y) of it, the frame the USD import places everything in)
                ["world"] = new JArray((double)box.center.x, (double)box.center.y, (double)box.center.z),
                ["scene"] = new JArray((double)-box.center.x, (double)-box.center.z, (double)box.center.y),
            };
            PrincipalBox(t, root, reply);
            return reply;
        }

        /// <summary>
        /// The principal axes of an object's vertices (its shape, whatever its own frame): "axes" - three unit vectors, the
        /// longest direction first, in the robot's root frame (ROS) - "extents" along them and "obb_center", the middle of
        /// that oriented box. A CAD part's own frame can be anywhere (a roof panel's is the world origin); its shape is
        /// what says where it is and how it is turned. Left out when it has no mesh.
        /// </summary>
        static void PrincipalBox(Transform t, Transform root, JObject reply)
        {
            var meshes = new List<(Mesh mesh, Matrix4x4 toWorld)>();
            foreach (var mf in t.GetComponentsInChildren<MeshFilter>(false))
            {
                var r = mf.GetComponent<Renderer>();
                if (mf.sharedMesh != null && r != null && r.enabled && mf.sharedMesh.vertexCount > 0)
                    meshes.Add((mf.sharedMesh, mf.transform.localToWorldMatrix));
            }
            if (meshes.Count == 0) return;
            double n = 0, mx = 0, my = 0, mz = 0;
            foreach (var (mesh, m) in meshes)
                foreach (var v in mesh.vertices)
                {
                    var w = m.MultiplyPoint3x4(v);
                    n++; mx += w.x; my += w.y; mz += w.z;
                }
            if (n < 4) return;
            mx /= n; my /= n; mz /= n;
            var cov = new double[3, 3];
            foreach (var (mesh, m) in meshes)
                foreach (var v in mesh.vertices)
                {
                    var w = m.MultiplyPoint3x4(v);
                    double dx = w.x - mx, dy = w.y - my, dz = w.z - mz;
                    cov[0, 0] += dx * dx; cov[0, 1] += dx * dy; cov[0, 2] += dx * dz;
                    cov[1, 1] += dy * dy; cov[1, 2] += dy * dz; cov[2, 2] += dz * dz;
                }
            cov[1, 0] = cov[0, 1]; cov[2, 0] = cov[0, 2]; cov[2, 1] = cov[1, 2];
            JacobiEigen(cov, out double[] values, out double[,] vectors);
            var order = new[] { 0, 1, 2 };
            System.Array.Sort(order, (a, b) => values[b].CompareTo(values[a]));          // the largest spread first
            var axes = new Vector3[3];
            for (int k = 0; k < 3; k++)
                axes[k] = new Vector3((float)vectors[0, order[k]], (float)vectors[1, order[k]], (float)vectors[2, order[k]]).normalized;
            var lo = new float[] { float.MaxValue, float.MaxValue, float.MaxValue };
            var hi = new float[] { float.MinValue, float.MinValue, float.MinValue };
            foreach (var (mesh, m) in meshes)
                foreach (var v in mesh.vertices)
                {
                    var w = m.MultiplyPoint3x4(v);
                    for (int k = 0; k < 3; k++)
                    {
                        float d = Vector3.Dot(w, axes[k]);
                        if (d < lo[k]) lo[k] = d;
                        if (d > hi[k]) hi[k] = d;
                    }
                }
            var centre = Vector3.zero;
            var extents = new JArray();
            var axesOut = new JArray();
            for (int k = 0; k < 3; k++)
            {
                centre += axes[k] * ((lo[k] + hi[k]) / 2f);
                extents.Add((double)(hi[k] - lo[k]));
                var ros = ArticulationDescriber.ToRos(root.InverseTransformDirection(axes[k])).normalized;
                axesOut.Add(new JArray((double)ros.x, (double)ros.y, (double)ros.z));
            }
            reply["axes"] = axesOut;
            reply["extents"] = extents;
            reply["obb_center"] = ((JObject)LocalPose(root, centre, Quaternion.identity))["position"];
            // a sample of the shape in the box's own coordinates (along the axes, from its middle): of the four ways to turn
            // a box onto another the one whose shape matches is the right one (a roof panel is not the same upside down)
            int stride = Mathf.Max(1, (int)(n / 2000));
            var samples = new JArray();
            long index = 0;
            foreach (var (mesh, m) in meshes)
                foreach (var v in mesh.vertices)
                {
                    if (index++ % stride != 0) continue;
                    var d = m.MultiplyPoint3x4(v) - centre;
                    samples.Add(new JArray(Mathf.Round(Vector3.Dot(d, axes[0]) * 10000f) / 10000.0,
                                           Mathf.Round(Vector3.Dot(d, axes[1]) * 10000f) / 10000.0,
                                           Mathf.Round(Vector3.Dot(d, axes[2]) * 10000f) / 10000.0));
                }
            reply["samples"] = samples;
            reply["vertex_count"] = (long)n;                  // equal counts: very likely the same mesh - then samples pair up one to one
        }

        /// <summary>Eigenvalues and eigenvectors (columns) of a symmetric 3 x 3 matrix, by Jacobi rotations.</summary>
        static void JacobiEigen(double[,] a, out double[] values, out double[,] vectors)
        {
            vectors = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 50; sweep++)
            {
                double off = System.Math.Abs(a[0, 1]) + System.Math.Abs(a[0, 2]) + System.Math.Abs(a[1, 2]);
                if (off < 1e-12) break;
                for (int p = 0; p < 2; p++)
                    for (int q = p + 1; q < 3; q++)
                    {
                        if (System.Math.Abs(a[p, q]) < 1e-18) continue;
                        double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                        double t = System.Math.Sign(theta) / (System.Math.Abs(theta) + System.Math.Sqrt(theta * theta + 1));
                        if (theta == 0) t = 1;
                        double c = 1 / System.Math.Sqrt(t * t + 1), sn = t * c;
                        for (int k = 0; k < 3; k++)
                        {
                            double akp = a[k, p], akq = a[k, q];
                            a[k, p] = c * akp - sn * akq;
                            a[k, q] = sn * akp + c * akq;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double apk = a[p, k], aqk = a[q, k];
                            a[p, k] = c * apk - sn * aqk;
                            a[q, k] = sn * apk + c * aqk;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double vkp = vectors[k, p], vkq = vectors[k, q];
                            vectors[k, p] = c * vkp - sn * vkq;
                            vectors[k, q] = sn * vkp + c * vkq;
                        }
                    }
            }
            values = new[] { a[0, 0], a[1, 1], a[2, 2] };
        }

        /// <summary>op "suction_cup": does the link of this robot (or the scene object) `name` have a Suction Cup
        /// component - the part that holds objects by suction? `value` true adds one (Play mode: not saved to the
        /// scene), false removes it; without `value` it only answers: {name, path, suction_cup, link, face}.</summary>
        JObject HandleSuctionCup(JObject payload)
        {
            var name = payload["name"]?.Value<string>() ?? "";
            var link = FindLinkOfRobot(name);
            var t = link ?? FindSceneObject(name);
            if (t == null) return new JObject { ["ok"] = false, ["message"] = $"no link of this robot or scene object '{name}'" };
            var cup = t.GetComponent<SuctionCup>();
            var value = payload["value"];
            if (value != null && value.Type != JTokenType.Null)
            {
                bool want = value.Type == JTokenType.Boolean ? value.Value<bool>()
                          : value.Type == JTokenType.String ? value.Value<string>() is "true" or "on" or "yes"
                          : value.Value<double>() != 0;
                if (want && cup == null)
                {
                    cup = t.gameObject.AddComponent<SuctionCup>();
                    Debug.Log($"[RemoteControl] Suction Cup added to '{PathOfTransform(t)}' (Play mode: not saved to the scene)", t);
                }
                else if (!want && cup != null)
                {
                    cup.Set(false);
                    Destroy(cup);
                    cup = null;
                }
            }
            return new JObject
            {
                ["ok"] = true, ["name"] = t.name, ["path"] = PathOfTransform(t), ["suction_cup"] = cup != null,
                ["link"] = link != null, ["face"] = cup != null && cup.faceFrame != null ? cup.faceFrame.name : "",
            };
        }

        /// <summary>A Box Collider on `t` around all the meshes below it (an object of the imported building has none).
        /// False if there is no mesh to fit one to. Play mode: not saved to the scene.</summary>
        bool AddFittedCollider(Transform t)
        {
            bool any = false;
            var box = new Bounds();
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var lb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var local = t.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!any) { box = new Bounds(local, Vector3.zero); any = true; }
                    else box.Encapsulate(local);
                }
            }
            if (!any) return false;
            var c = t.gameObject.AddComponent<BoxCollider>();
            c.center = box.center;
            c.size = box.size;
            Debug.Log($"[RemoteControl] '{PathOfTransform(t)}' had no collider: a Box Collider fitted to its meshes " +
                      "(Play mode: not saved to the scene)", t);
            return true;
        }

        /// <summary>A link of this robot by name (case ignored; underscores too: link6 finds link_6).</summary>
        Transform FindLinkOfRobot(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string Key(string n) => new string(n.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            var all = GetComponentsInChildren<Transform>(true);
            var exact = all.FirstOrDefault(x => string.Equals(x.name, name.Trim(), System.StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var same = all.Where(x => Key(x.name) == Key(name)).ToList();
            return same.Count == 1 ? same[0] : null;
        }

        /// <summary>`scene` requests. op "graspable": the object (by name or path, case ignored) made graspable
        /// (value true: a Graspable component added - it needs a collider), not graspable (false: removed), or only
        /// asked (no value). Reply: {name, path, graspable, has_collider}. Changes made in Play mode are not saved
        /// to the scene. Ops "snapshot", "restore", "release_all", "attach": scene snapshots (SceneSnapshot).
        /// Op "time_scale": how fast the simulation runs (value: 1 = real time; no value: only asked) - the reply
        /// also gives the simulation's time, "sim_time" (s since Play started).</summary>
        /// <summary>Motions and physics follow fixed steps, so they all run this many times faster; heartbeats and the
        /// connection follow real time. Goes back to the project's setting when Play stops.</summary>
        JObject SetTimeScale(JToken value)
        {
            if (value != null && value.Type != JTokenType.Null)
            {
                double scale = value.Value<double>();
                if (scale <= 0 || scale > 100)
                    return new JObject { ["ok"] = false, ["message"] = $"time_scale {scale} is not within 0..100" };
                Time.timeScale = (float)scale;
            }
            // and the simulation's own clock (s since Play started, at its speed): the Toolbox's Run info window
            return new JObject { ["ok"] = true, ["time_scale"] = Time.timeScale, ["sim_time"] = Time.timeAsDouble };
        }

        JObject HandleScene(JObject payload)
        {
            var op = payload["op"]?.Value<string>() ?? "";
            // snapshots of the scene (SceneSnapshot): what is where, what is held - to put the simulation back later
            switch (op)
            {
                case "snapshot":
                    return new JObject { ["ok"] = true, ["state"] = SceneSnapshot.Capture(gameObject.scene) };
                case "release_all":
                    return new JObject { ["ok"] = true, ["released"] = SceneSnapshot.ReleaseAll() };
                case "restore":
                    if (!(payload["state"] is JObject state))
                        return new JObject { ["ok"] = false, ["message"] = "restore needs a 'state' (a snapshot)" };
                    return new JObject { ["ok"] = true, ["missing"] = SceneSnapshot.Restore(gameObject.scene, state) };
                case "attach":
                    return new JObject { ["ok"] = true,
                                         ["failed"] = SceneSnapshot.Attach(gameObject.scene, payload["held"] as JObject) };
                case "time_scale":
                    return SetTimeScale(payload["value"]);
            }
            if (op == "suction_cup") return HandleSuctionCup(payload);
            if (op == "bounds") return HandleBounds(payload);
            if (op == "obstacle_meshes")
            {
                var wanted = (payload["names"] as JArray)?.Values<string>().ToList() ?? new List<string>();
                return new JObject { ["ok"] = true, ["obstacles"] = CollisionDescriber.ObstacleMeshes(articulationRoot, wanted) };
            }
            if (op == "link_meshes")
            {
                var link = payload["link"]?.Value<string>();
                var found = CollisionDescriber.LinkMeshes(articulationRoot, string.IsNullOrEmpty(link) ? null : link);
                if (found == null) return new JObject { ["ok"] = false, ["message"] = $"no link '{link}' in this robot" };
                if (string.IsNullOrEmpty(link)) return new JObject { ["ok"] = true, ["links"] = found };
                found["ok"] = true;
                return found;
            }
            var name = payload["name"]?.Value<string>() ?? "";
            var t = FindSceneObject(name);
            if (t == null) return new JObject { ["ok"] = false, ["message"] = $"no scene object '{name}'" };
            if (op == "hold") return Hold(t, payload);
            if (op == "release") return ReleaseHeld(t);
            if (op != "graspable")
                return new JObject { ["ok"] = false, ["message"] = $"unknown scene op '{op}' (graspable, hold, release, " +
                                                                    "snapshot, restore, release_all, attach, time_scale, link_meshes, obstacle_meshes)" };
            var g = t.GetComponent<Graspable>();
            bool hasCollider = t.GetComponentInChildren<Collider>(true) != null;
            var value = payload["value"];
            if (value != null && value.Type != JTokenType.Null)
            {
                bool want = value.Type == JTokenType.Boolean ? value.Value<bool>()
                          : value.Type == JTokenType.String ? value.Value<string>() is "true" or "on" or "yes"
                          : value.Value<double>() != 0;
                if (want && g == null)
                {
                    if (!hasCollider)
                    {
                        // an object of the imported building has meshes and no collider: one box around them
                        hasCollider = AddFittedCollider(t);
                        if (!hasCollider)
                            return new JObject { ["ok"] = false, ["message"] = $"'{t.name}' has no collider and no mesh to fit one to - " +
                                                                                "add one (e.g. a Box Collider) before it can be graspable" };
                    }
                    g = t.gameObject.AddComponent<Graspable>();
                    Debug.Log($"[RemoteControl] '{PathOfTransform(t)}' made graspable (Play mode: not saved to the scene)", t);
                }
                else if (!want && g != null)
                {
                    if (!string.IsNullOrEmpty(g.HeldBy))
                        return new JObject { ["ok"] = false, ["message"] = $"'{t.name}' is held by {g.HeldBy} - release it first" };
                    Destroy(g);
                    g = null;
                    Debug.Log($"[RemoteControl] '{PathOfTransform(t)}' no longer graspable (Play mode: not saved)", t);
                }
            }
            return new JObject
            {
                ["ok"] = true, ["name"] = t.name, ["path"] = PathOfTransform(t), ["graspable"] = g != null,
                ["has_collider"] = hasCollider, ["held_by"] = g != null ? g.HeldBy : "",
            };
        }

        static string PathOfTransform(Transform t) => t.parent == null ? t.name : PathOfTransform(t.parent) + "/" + t.name;

        /// <summary>A scene object by name or path (case ignored): exactly, else the one whose path ends with it.</summary>
        Transform FindSceneObject(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var key = name.Trim().Trim('/').ToLowerInvariant();
            var tails = new List<Transform>();
            foreach (var root in gameObject.scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    var path = PathOfTransform(t).ToLowerInvariant();
                    if (path == key) return t;
                    if (t.name.ToLowerInvariant() == key || path.EndsWith("/" + key)) tails.Add(t);
                }
            if (tails.Count == 1) return tails[0];
            // several of that name (welder1 and welder2 both have a spark2): the one on this robot is meant
            var mine = tails.Where(x => x.IsChildOf(transform)).ToList();
            if (mine.Count == 1) return mine[0];
            // an object and its mesh of the same name (a USD Xform "RoofPiece" with a Mesh "RoofPiece" below it, as a
            // glTF import makes them): the one on top is the object
            var top = tails.OrderBy(x => PathOfTransform(x).Length).FirstOrDefault();
            return top != null && tails.All(x => x == top || x.IsChildOf(top)) ? top : null;
        }

        /// <summary>The scene's targets with their pose in the scene, in this robot and in its root link
        /// (ROS convention), for `describe` replies.</summary>
        JArray ListTargets()
        {
            var list = new JArray();
            foreach (var t in RemoteControlTarget.All)
            {
                if (t == null || !t.isActiveAndEnabled) continue;
                var tr = t.transform;
                list.Add(new JObject
                {
                    ["id"] = t.Id,
                    ["name"] = t.name,
                    ["path"] = RemoteControlTarget.PathOf(tr),
                    ["parent"] = tr.parent != null ? RemoteControlTarget.PathOf(tr.parent) : "",
                    ["pose_in_scene"] = ArticulationDescriber.Pose(tr.position, tr.rotation),
                    ["pose_in_robot"] = LocalPose(transform, tr.position, tr.rotation),
                    ["pose_in_root"] = LocalPose(articulationRoot.transform, tr.position, tr.rotation),
                });
            }
            return list;
        }

        static Vector3 FromRos(Vector3 v) => new Vector3(-v.y, v.z, v.x);
        static Quaternion FromRos(Quaternion r) => new Quaternion(r.y, -r.z, -r.x, r.w);

        /// <summary>`target` requests from the controller. op: create (name, reference, pose, parent?),
        /// update (id, reference, pose), delete (id), select (id), settings (attach).
        /// reference: "scene", "robot" or "link:&lt;name&gt;"; pose in ROS convention.</summary>
        string HandleTarget(JObject p)
        {
            var op = p["op"]?.Value<string>() ?? "";
            if (op == "settings")
            {
                if (p["attach"] != null) attachNewTargets = RemoteControlTarget.AttachNewTargets = p["attach"].Value<bool>();
                var orientation = p["orientation"]?.Value<string>();
                if (orientation != null)
                {
                    if (orientation == "approach") clickTargetOrientation = ClickOrientation.Approach;
                    else if (orientation == "surface") clickTargetOrientation = ClickOrientation.Surface;
                    else if (orientation == "tcp") clickTargetOrientation = ClickOrientation.KeepTcp;
                    else return $"unknown orientation '{orientation}' (approach, surface, tcp)";
                    RemoteControlTarget.NewTargetOrientation = clickTargetOrientation;
                }
                return null;
            }
            RemoteControlTarget target = null;
            if (op != "create")
            {
                var id = p["id"]?.Value<string>();
                target = RemoteControlTarget.Find(id);
                if (target == null) return $"no target '{id}'";
            }
            if (op == "delete")
            {
                Destroy(target.gameObject);
                return null;
            }
            if (op == "rename")
            {
                var newName = p["name"]?.Value<string>()?.Trim();
                if (string.IsNullOrEmpty(newName)) return "rename needs a 'name'";
                if (newName.Contains("/")) return "a target's name must not contain '/'";
                var siblings = target.transform.parent;
                if (siblings != null)
                    foreach (Transform s in siblings)
                        if (s != target.transform && s.name == newName) return $"there is already '{newName}' next to this target";
                target.gameObject.name = newName;
#if UNITY_EDITOR
                if (!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(target.gameObject);
#endif
                return null;
            }
            if (op == "select")
            {
                foreach (var t in RemoteControlTarget.All) if (t != null) t.SetHighlighted(t == target);
                FocusInEditor(target.gameObject);
                return null;
            }
            if (op != "create" && op != "update") return $"unknown target op '{op}'";

            // world pose from the reference frame
            Transform reference = null;
            var refName = p["reference"]?.Value<string>() ?? "scene";
            if (refName == "robot") reference = transform;
            else if (refName.StartsWith("link:"))
            {
                var link = refName.Substring(5);
                reference = GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == link);
                if (reference == null) return $"no link '{link}'";
            }
            else if (refName != "scene") return $"unknown reference '{refName}'";
            var pose = p["pose"] as JObject;
            var pa = pose?["position"] as JArray;
            var qa = pose?["orientation"] as JArray;
            var pos = FromRos(pa != null ? new Vector3(pa[0].Value<float>(), pa[1].Value<float>(), pa[2].Value<float>()) : Vector3.zero);
            var rot = FromRos(qa != null ? new Quaternion(qa[0].Value<float>(), qa[1].Value<float>(), qa[2].Value<float>(), qa[3].Value<float>())
                                         : Quaternion.identity);
            if (reference != null)
            {
                pos = reference.TransformPoint(pos);
                rot = reference.rotation * rot;
            }

            if (op == "create")
            {
                var name = p["name"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(name)) return "target needs a name";
                Transform parent = null;
                var parentPath = p["parent"]?.Value<string>();
                if (!string.IsNullOrEmpty(parentPath))
                {
                    parent = FindByPath(parentPath);
                    if (parent == null) return $"no scene object '{parentPath}'";
                }
                parent = parent != null ? parent : RemoteControlTarget.Root(gameObject.scene, true);
                var existing = parent.Find(name.Trim());
                var go = existing != null ? existing.gameObject : new GameObject(name.Trim());
                go.transform.SetParent(parent, true);
                target = go.GetComponent<RemoteControlTarget>() ?? go.AddComponent<RemoteControlTarget>();
            }
            target.transform.SetPositionAndRotation(pos, rot);
            return null;
        }

        static Transform FindByPath(string path)
        {
            foreach (var go in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (RemoteControlTarget.PathOf(go) == path) return go;
            return null;
        }

        /// <summary>Ctrl+Shift+click: the TCP of the arm goes to the clicked point (on an object or a surface) - saved by the
        /// Toolbox like a dragged TCP. Its rotation is kept. False (and a log line) when no TCP is shown.</summary>
        public bool SetTcpAt(Vector3 point, string what)
        {
            if (_markers != null && _markers.MoveTcpTo(point))
            {
                Debug.Log($"[RemoteControl] TCP set on {what} at ({point.x:F3}, {point.y:F3}, {point.z:F3}) - the Toolbox saves it", this);
                return true;
            }
            Debug.LogWarning("[RemoteControl] no TCP is shown to move - turn on 'Show chain and TCP in the viewer' in the Toolbox (Tool & Targets)", this);
            return false;
        }

        /// <summary>Ctrl+Shift+click in the Game view: the TCP onto the clicked point.</summary>
        void SetTcpAtClick(Vector2 guiPosition, Camera cam)
        {
            var ray = cam.ScreenPointToRay(new Vector3(guiPosition.x, Screen.height - guiPosition.y, 0));
            if (!RemoteControlTarget.Pick(ray, out var point, out _, out var hitObject))
            {
                Debug.Log("[RemoteControl] Ctrl+Shift+click: nothing there to put the TCP on", this);
                return;
            }
            SetTcpAt(point, hitObject.name);
        }

        /// <summary>Ctrl+click: make a target on the clicked object (Game view).</summary>
        void CreateTargetAt(Vector2 guiPosition, Camera cam)
        {
            var ray = cam.ScreenPointToRay(new Vector3(guiPosition.x, Screen.height - guiPosition.y, 0));
            if (!RemoteControlTarget.Pick(ray, out var point, out var normal, out var hitObject))
            {
                Debug.Log("[RemoteControl] Ctrl+click: nothing there to put a target on", this);
                return;
            }
            var t = RemoteControlTarget.CreateAt(point, ClickTargetRotation(point, normal, cam.transform.forward),
                                                 hitObject, attachNewTargets);
            Debug.Log($"[RemoteControl] new target '{RemoteControlTarget.PathOf(t.transform)}' on {hitObject.name}", this);
            SelectTarget(t);
        }

        void SelectTarget(RemoteControlTarget target)
        {
            foreach (var t in RemoteControlTarget.All) if (t != null) t.SetHighlighted(t == target);
            Session?.Select(target.Id, "click");
            FocusInEditor(target.gameObject);
        }

        /// <summary>Game view: the target whose origin is nearest a click (within 16 px).</summary>
        static RemoteControlTarget TargetAt(Vector2 guiPosition, Camera cam)
        {
            RemoteControlTarget best = null;
            float bestDistance = 16f;
            foreach (var t in RemoteControlTarget.All)
            {
                if (t == null || !t.isActiveAndEnabled) continue;
                var sp = cam.WorldToScreenPoint(t.transform.position);
                if (sp.z <= 0) continue;
                float d = Vector2.Distance(new Vector2(sp.x, Screen.height - sp.y), guiPosition);
                if (d < bestDistance) { bestDistance = d; best = t; }
            }
            return best;
        }

        void EnsureMobileBase()
        {
            if (mobileBase.drive) return;
            ArticulationBody left = null, right = null;
            foreach (var body in articulationRoot.GetComponentsInChildren<ArticulationBody>(true))
            {
                if (body.jointType != ArticulationJointType.RevoluteJoint) continue;
                var n = body.name.ToLowerInvariant();
                if (!n.Contains("wheel")) continue;
                if (left == null && (n.EndsWith("_l") || n.Contains("left"))) left = body;
                else if (right == null && (n.EndsWith("_r") || n.Contains("right"))) right = body;
            }
            if (left == null || right == null) return;
            // Wheels detected — mobile_base info is reported via ArticulationDescriber auto-detection.
            // Driving is NOT switched on automatically: keeping the root immovable lets arm joints
            // actuate without reaction forces drifting the base. Switch on Mobile Base › Drive when
            // wheel-driven base movement is needed.
            Debug.Log($"[RemoteControl] Detected drive wheels '{left.name}' / '{right.name}' — mobile_base reported " +
                      "in describe(); switch on LogixPlan Client › Mobile Base › Drive for wheel-driven movement.", this);
        }

        void OnDisable()
        {
            Overlays.Remove(this);
            StopStallRecorders();
            _markers?.Dispose();
            _markers = null;
            if (Session == null) return;
            if (_driver?.Trace != null) { _driver.Trace.Flush(); _driver.Trace.Dispose(); _driver.Trace = null; }
            Session.MessageTraced -= Trace;
            Session.ConnectionChanged -= OnConnectionChanged;
            Session.Shutdown();
            Session = null;
        }

        void Trace(Envelope env, bool outgoing)
        {
            // Routine traffic is never logged: feedback streams during goals, and controllers poll positions with
            // describe several times a second. Logged with stack traces, they flood the Console and slow the Editor.
            if (env.Type == MsgType.Feedback || env.Type == MsgType.Describe || env.Type == MsgType.Description) return;
            string line = (outgoing ? "→ " : "← ") + env.Type + (env.GoalId != null ? " " + env.GoalId : "");
            if (env.Type == MsgType.Result || env.Type == MsgType.Rejected || env.Type == MsgType.Ack)
            {
                var p = env.Payload;
                string extra = (string)p["status"] ?? (string)p["reason"] ?? ((bool?)p["ok"] == false ? (string)p["message"] : null);
                if (!string.IsNullOrEmpty(extra)) line += ": " + extra;
            }
            _recent.Enqueue(line);
            while (_recent.Count > 8) _recent.Dequeue();
            if (logMessages) Debug.Log("[RemoteControl] " + line, this);
        }

        const int OverlayMaxChars = 44;

        /// <summary>"localhost:8765/motion", "127.0.0.1:1883/rc": the address without scheme or credentials.</summary>
        static string ShortAddress(IRobotTransport t)
        {
            string url = t is WebSocketRobotTransport ws ? ws.Url : t is MqttRobotTransport mq ? mq.Url : null;
            if (string.IsNullOrEmpty(url)) return "";
            int scheme = url.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) url = url.Substring(scheme + 3);
            int at = url.IndexOf('@');
            return at >= 0 ? url.Substring(at + 1) : url;
        }

        static string CommName(IRobotTransport t) =>
            t is MqttRobotTransport ? "MQTT" : t is WebSocketRobotTransport ? "WebSocket" : t?.GetType().Name ?? "none";

        string StatusText() =>
            Session.Connected
                ? (Session.Welcomed ? "● connected" : "◐ connecting")
                : "○ offline" + (Session.LastDisconnectReason != null ? "  (" + Session.LastDisconnectReason + ")" : "");

        /// <summary>Where this robot's overlay goes: below the overlays of the robots before it, in a new column when
        /// the Game view (`height`, unscaled GUI units) is full.</summary>
        Vector2 OverlayPosition(float height)
        {
            float x = OverlayMargin, y = OverlayMargin, column = 0f;
            foreach (var r in Overlays)
            {
                if (r == null || !r.showOverlay || r.Session == null) continue;
                var s = r._overlaySize;
                if (y > OverlayMargin && y + s.y > height - OverlayMargin)
                {
                    x += column + OverlayGap;
                    y = OverlayMargin;
                    column = 0f;
                }
                if (r == this) return new Vector2(x, y);
                y += s.y + OverlayGap;
                column = Mathf.Max(column, s.x);
            }
            return new Vector2(x, y);
        }

        /// <summary>Several robots, all collapsed: one line for them all - "[+] 6 robots: loader ●  welder1 ●  welder2 ○" -
        /// drawn by the first of them. null: this robot draws its own; "": another one draws the line.</summary>
        string MergedOverlayText()
        {
            if (overlayExpanded) return null;
            var shown = Overlays.Where(r => r != null && r.showOverlay && r.Session != null).ToList();
            if (shown.Count < 2 || shown.Any(r => r.overlayExpanded)) return null;
            if (shown[0] != this) return "";
            return $"[+] {shown.Count} robots   " + string.Join("   ", shown.Select(r =>
                r.DisplayName + (r.Session.Connected && r.Session.Welcomed ? " ●" : r.Session.Connected ? " ◐" : " ○")));
        }

        void OnGUI()
        {
            if (Session == null) return;
            var ev = Event.current;
            var cam = Camera.main;
            if (ev.type == EventType.MouseDown && ev.button == 0 && cam != null)
            {
                if (ev.control)
                {
                    if (ev.shift) SetTcpAtClick(ev.mousePosition, cam);
                    else CreateTargetAt(ev.mousePosition, cam);
                    ev.Use();
                    return;
                }
                var hitTarget = TargetAt(ev.mousePosition, cam);
                if (hitTarget != null)
                {
                    SelectTarget(hitTarget);
                    ev.Use();
                }
            }
            var clicked = _markers?.OnGUI(cam);
            if (clicked != null)
            {
                if (_markers.IsSelectable(clicked)) SelectMarker(clicked, "click");   // target in the controller
                if (_markers.IsEditable(clicked)) FocusInEditor(clicked);              // Move / Rotate it in the Scene view
            }
            if (!showOverlay) return;
            if (_style == null || _style.fontSize != overlayFontSize)
                _style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = overlayFontSize, wordWrap = false };

            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == overlayToggleKey && overlayToggleKey != KeyCode.None)
            {
                // the first robot to see the key uses it up: it opens / closes every robot's overlay
                bool open = !overlayExpanded;
                foreach (var r in Overlays) r.overlayExpanded = open;
                e.Use();
            }

            var merged = MergedOverlayText();
            if (merged == "") { _overlaySize = Vector2.zero; return; }        // the first robot draws the line for all
            var ex = Session.Executor;
            var lines = new List<string>();
            if (merged != null)
            {
                lines.Add(merged);
            }
            else if (!overlayExpanded)
            {
                lines.Add($"[+] {DisplayName}   {CommName(Session.Transport)}   {StatusText()}   {ex.State}");
            }
            else
            {
                lines.Add($"[-] {DisplayName} ({RobotId})");
                lines.Add($"data: {Session.Project} / {Session.Stage} / {RobotId}");
                lines.Add($"comm: {CommName(Session.Transport)} {ShortAddress(Session.Transport)}");
                lines.Add(StatusText());
                lines.Add($"state: {ex.State}" + (ex.ActiveGoalId != null ? $"  goal {ex.ActiveGoalId}" : "")
                    + (ex.PauseReason != null ? $"  [{ex.PauseReason}]" : "")
                    + (ex.QueuedCount > 0 ? $"  +{ex.QueuedCount} queued" : ""));
                var pos = ex.StatePayload()["positions"];
                foreach (var j in ex.JointMap.Values)
                {
                    double x = pos?[j.Name]?.ToObject<double?>() ?? 0;
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,-14} {1,8:0.000} {2}",
                        j.Name, x, j.Type == "prismatic" ? "m" : "rad"));
                }
                if (_recent.Count > 0)
                {
                    lines.Add("recent:");
                    lines.AddRange(_recent.Reverse().Select(l => "  " + l));
                }
            }
            var text = string.Join("\n", lines.Select(l => merged != null || l.Length <= OverlayMaxChars ? l : l.Substring(0, OverlayMaxChars - 1) + "…"));
            // keep the text readable on high-resolution Game views (e.g. QHD / 4K)
            var scale = Mathf.Max(1f, Screen.height / 1080f);
            var saved = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            var size = _style.CalcSize(new GUIContent(text));
            _overlaySize = new Vector2(size.x + 12, size.y + 8);
            if (GUI.Button(new Rect(OverlayPosition(Screen.height / scale), _overlaySize), text, _style))   // click anywhere on it to open / close
            {
                if (merged != null) foreach (var r in Overlays) r.overlayExpanded = true;                      // the one line: open all
                else overlayExpanded = !overlayExpanded;
            }
            GUI.matrix = saved;
        }
    }
}
