// LogixPlan > Import USD Scene…
// Any USD / Omniverse / Isaac Sim scene into Unity, in one go: the converter (Editor/UsdImport~/usd_to_unity.py) reads the
// stage - its units and up axis - finds the robots from their physics joints, writes each as a URDF and the rest of the
// scene as one glTF (Blender does that part), into Assets/Imported/<name>/; then a new scene <name>.unity is built:
// the environment, and every robot imported (Import URDF) and placed where the USD has it, joints at the USD's angles.
//
// Needs: Python 3.9+ (the converter makes its own virtual environment with the usd-core package the first time),
// Blender 4.x or newer for the environment (found in the usual places, else asked for once), and in the project the
// glTFast package (.glb import) and the Unity URDF Importer. Settings are kept in EditorPrefs: LogixPlan.UsdPython,
// LogixPlan.Blender.
//
// Frames: the manifest (scene.json) is Z-up, metres, right-handed. The environment glb is glTF = (x, z, -y) of that;
// glTFast makes it left-handed by negating X, so Unity = (-x, z, -y). The URDF importer turns a robot into
// Unity = (-y, z, x) (ROS). A robot's root therefore gets Euler(0, -90, 0) to land in the environment's frame, and its
// yaw about the scene's Z is Euler(0, -yaw, 0) in Unity.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using RobotMarket.RemoteControl.Unity;
using Unity.Robotics.UrdfImporter;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace RoboSynth.UnityTools.Editor
{
    public static class UsdSceneImporter
    {
        const string Title = "Import USD Scene";
        const string PythonPref = "LogixPlan.UsdPython";
        const string BlenderPref = "LogixPlan.Blender";
        const float WarnMeters = 0.02f;
        const double EnvironmentWaitSeconds = 300;

        static Vector3 ToUnity(float x, float y, float z) => new Vector3(-x, z, -y);  // the manifest's frame -> the environment's

        // ── the menu ──────────────────────────────────────────────────────────

        [MenuItem("LogixPlan/Import USD Scene…", false, 21)]
        static void Open()
        {
            string usd = EditorUtility.OpenFilePanel("Select a USD scene", EditorPrefs.GetString("LogixPlan.UsdLastFolder", ""),
                "usd,usda,usdc,usdz");
            if (string.IsNullOrEmpty(usd))
                return;
            EditorPrefs.SetString("LogixPlan.UsdLastFolder", Path.GetDirectoryName(usd));
            Import(usd);
        }

        /// <summary>Imports a USD scene (see the header). Returns at once; the work goes on in the editor's update loop.</summary>
        public static void Import(string usdPath)
        {
            string script = FindConverter();
            if (script == null)
            {
                EditorUtility.DisplayDialog(Title, "The converter (Editor/UsdImport~/usd_to_unity.py) was not found in the LogixPlan package.", "OK");
                return;
            }
            if (!FindPython(out string python, out string pythonArgs))
            {
                string picked = EditorUtility.OpenFilePanel("Where is Python 3? (python.exe)", "", "exe");
                if (string.IsNullOrEmpty(picked))
                    return;
                EditorPrefs.SetString(PythonPref, picked);
                python = picked;
                pythonArgs = "";
            }
            // the building needs Blender: without it nothing is imported, and the person is told where to get it
            string blender = FindBlender();
            if (blender == null && !AskForBlender(out blender))
                return;
            string name = Sanitize(Path.GetFileNameWithoutExtension(usdPath));
            string relOut = "Assets/Imported/" + name;
            string absOut = Path.GetFullPath(Path.Combine(Application.dataPath, "Imported", name));
            if (Directory.Exists(absOut))
            {
                if (!EditorUtility.DisplayDialog(Title, $"{relOut} exists. Replace it?", "Replace", "Cancel"))
                    return;
                AssetDatabase.DeleteAsset(relOut);
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            var args = new StringBuilder();
            args.Append(pythonArgs).Append(' ').Append(Quote(script)).Append(' ').Append(Quote(usdPath)).Append(' ').Append(Quote(absOut));
            args.Append(" --blender ").Append(Quote(blender));
            var info = new ProcessStartInfo(python, args.ToString().Trim())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            info.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var lines = new ConcurrentQueue<string>();
            process.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Enqueue(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lines.Enqueue("ERR " + e.Data); };
            try
            {
                process.Start();
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog(Title, "Could not start Python:\n\n" + e.Message, "OK");
                return;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Debug.Log($"[USD] converting {usdPath} -> {relOut} ...");

            var log = new List<string>();
            string status = "starting ...";
            double started = EditorApplication.timeSinceStartup;
            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                while (lines.TryDequeue(out string line))
                {
                    log.Add(line);
                    if (line.StartsWith("PROGRESS ")) status = line.Substring(9);
                    else if (line.StartsWith("WARNING ")) Debug.LogWarning("[USD] " + line.Substring(8));
                }
                float seconds = (float)(EditorApplication.timeSinceStartup - started);
                if (!process.HasExited)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(Title, status, Mathf.Clamp01(seconds / 240f)))
                    {
                        try { process.Kill(); } catch { }
                        EditorUtility.ClearProgressBar();
                        EditorApplication.update -= tick;
                        Debug.Log("[USD] cancelled");
                    }
                    return;
                }
                if (lines.Count > 0)
                    return;                                              // the last lines are still arriving
                EditorUtility.ClearProgressBar();
                EditorApplication.update -= tick;
                Converted(process.ExitCode, absOut, name, log);
            };
            EditorApplication.update += tick;
        }

        const string BlenderDownload = "https://www.blender.org/download/";

        /// <summary>blender.exe: the one chosen earlier, the BLENDER variable, else the usual install folders (4.x before 5.x).</summary>
        static string FindBlender()
        {
            var candidates = new List<string> { EditorPrefs.GetString(BlenderPref, ""), Environment.GetEnvironmentVariable("BLENDER") };
            var folders = new List<string>
            {
                @"C:\Program Files\Blender Foundation", @"D:\Program Files\Blender Foundation", @"C:\Program Files (x86)\Blender Foundation",
            };
            var found = new List<(Version version, string exe)>();
            foreach (var folder in folders)
                if (Directory.Exists(folder))
                    foreach (var dir in Directory.GetDirectories(folder, "Blender *"))
                    {
                        string exe = Path.Combine(dir, "blender.exe");
                        string v = Path.GetFileName(dir).Substring("Blender ".Length);
                        if (File.Exists(exe) && Version.TryParse(v, out Version version))
                            found.Add((version, exe));
                    }
            found.Sort((a, b) => (a.version.Major >= 5 ? 1 : 0) != (b.version.Major >= 5 ? 1 : 0)
                ? (a.version.Major >= 5 ? 1 : 0) - (b.version.Major >= 5 ? 1 : 0) : b.version.CompareTo(a.version));
            foreach (var f in found) candidates.Add(f.exe);
            candidates.AddRange(new[] { "/Applications/Blender.app/Contents/MacOS/Blender", "/usr/bin/blender", "/snap/bin/blender", "/usr/local/bin/blender" });
            foreach (var c in candidates)
                if (!string.IsNullOrEmpty(c) && File.Exists(c))
                    return c;
            return null;
        }

        /// <summary>Blender is missing: offers the download page, or the place of an install in an unusual folder. False = stop.</summary>
        static bool AskForBlender(out string exe)
        {
            exe = null;
            int choice = EditorUtility.DisplayDialogComplex(Title,
                "Blender is not installed (or not found).\n\nThe import needs it to convert the scene (the building, floors, machines, " +
                "lights) to glTF. It is free: install Blender 4.x or newer, then run Import USD Scene again.",
                "Download Blender", "Cancel", "I have it - choose blender.exe…");
            if (choice == 0)
                Application.OpenURL(BlenderDownload);
            if (choice != 2)
                return false;
            string picked = EditorUtility.OpenFilePanel("Where is Blender? (blender.exe)", "", "exe");
            if (string.IsNullOrEmpty(picked))
                return false;
            EditorPrefs.SetString(BlenderPref, picked);
            exe = picked;
            return true;
        }

        static void Converted(int exitCode, string absOut, string name, List<string> log)
        {
            string manifestPath = Path.Combine(absOut, "scene.json");
            if (exitCode != 0 || !File.Exists(manifestPath))
            {
                string tail = string.Join("\n", log.GetRange(Math.Max(0, log.Count - 12), Math.Min(12, log.Count)));
                Debug.LogError("[USD] the conversion failed:\n" + string.Join("\n", log));
                EditorUtility.DisplayDialog(Title, "The conversion failed (details in the Console):\n\n" + tail, "OK");
                return;
            }
            var manifest = JObject.Parse(File.ReadAllText(manifestPath));
            AssetDatabase.Refresh();
            string envRel = (string)manifest["environment"];
            if (string.IsNullOrEmpty(envRel))
            {
                Debug.LogWarning("[USD] no environment was exported (see the warnings above); the scene gets the robots only");
            }
            // wait for Unity to import the glb (glTFast), then build
            string envAsset = envRel == null ? null : "Assets/Imported/" + name + "/" + envRel;
            double until = EditorApplication.timeSinceStartup + EnvironmentWaitSeconds;
            EditorApplication.CallbackFunction waitFor = null;
            waitFor = () =>
            {
                bool ready = envAsset == null || AssetDatabase.LoadAssetAtPath<GameObject>(envAsset) != null;
                if (!ready && EditorApplication.timeSinceStartup < until)
                {
                    EditorUtility.DisplayProgressBar(Title, "Unity is importing the scene ...", 0.9f);
                    return;
                }
                EditorUtility.ClearProgressBar();
                EditorApplication.update -= waitFor;
                if (!ready)
                {
                    EditorUtility.DisplayDialog(Title, $"{envAsset} is not imported yet (is the glTFast package installed?).\n\n" +
                        "Import it, then run Import USD Scene again.", "OK");
                    return;
                }
                BuildScene(manifest, name, envAsset);
            };
            EditorApplication.update += waitFor;
        }

        // ── the scene ─────────────────────────────────────────────────────────

        static void BuildScene(JObject manifest, string name, string envAsset)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // an empty scene has the default bright sky: a neutral, even ambient light and a dark background instead
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.42f, 0.42f, 0.46f);
            if (envAsset != null)
            {
                var env = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(envAsset));
                env.name = name + "_environment";
                CheckEnvironment(env, manifest);
            }
            var robots = (JArray)manifest["robots"];
            Debug.Log($"[USD] environment added; importing {robots.Count} robot(s) ...");
            importing = true;
            EditorApplication.playModeStateChanged -= GuardPlayMode;
            EditorApplication.playModeStateChanged += GuardPlayMode;
            string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "Imported", name));
            ImportNext(0, robots, folder, name, manifest, new List<GameObject>());
        }

        /// <summary>
        /// The building against the USD: a few large objects (landmarks in scene.json) where the USD has them. An error
        /// of metres means the environment is mirrored or rotated against the robots, which are placed from the same
        /// numbers.
        /// </summary>
        static void CheckEnvironment(GameObject env, JObject manifest)
        {
            var landmarks = manifest["landmarks"] as JArray;
            if (landmarks == null || landmarks.Count == 0)
                return;
            var centres = new Dictionary<string, Vector3>();
            foreach (var renderer in env.GetComponentsInChildren<Renderer>(true))
                if (!centres.ContainsKey(renderer.name))
                    centres[renderer.name] = renderer.bounds.center;
            float worst = 0f;
            string worstName = "";
            int checkedCount = 0;
            foreach (var l in landmarks)
            {
                string lname = (string)l["name"];
                if (!centres.TryGetValue(lname, out Vector3 centre))
                    continue;
                var c = l["center_xyz"];
                float err = Vector3.Distance(centre, ToUnity((float)c[0], (float)c[1], (float)c[2]));
                checkedCount++;
                if (err > worst) { worst = err; worstName = lname; }
            }
            if (checkedCount == 0)
                return;
            string msg = $"[USD] environment check: {checkedCount} objects compared, largest position error {worst:F2} m ({worstName})";
            if (worst > 0.5f)
                Debug.LogWarning(msg + " - the environment is not where the USD has it (mirrored or rotated?); the robots are placed from the same numbers");
            else
                Debug.Log(msg);
        }

        static bool importing;

        /// <summary>
        /// Entering Play mode reloads the scripts and ends the import after the first robot (the chain of imports lives in
        /// the editor's memory). While the import runs, Play is cancelled; the message names what asked for it.
        /// </summary>
        static void GuardPlayMode(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingEditMode || !importing)
                return;
            EditorApplication.isPlaying = false;
            Debug.LogWarning("[USD] Play mode was requested while the scene is being imported; cancelled. Press Play again when the " +
                             "import has finished. Asked for by: " + System.Environment.StackTrace);
        }

        static void ImportNext(int i, JArray robots, string folder, string name, JObject manifest, List<GameObject> done)
        {
            if (i >= robots.Count)
            {
                Finish(name, manifest, done);
                return;
            }
            var info = (JObject)robots[i];
            Debug.Log($"[USD] importing robot {i + 1} of {robots.Count}: {(string)info["name"]} ...");
            string urdf = Path.GetFullPath(Path.Combine(folder, (string)info["urdf"]));
            try
            {
                OneClickUrdfImporter.ImportFile(urdf, root =>
                {
                    try
                    {
                        if (root == null)
                            Debug.LogError($"[USD] {(string)info["name"]}: the URDF import failed (see the messages above)");
                        else
                        {
                            Place(root, info);
                            done.Add(root);
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                    Later(() => ImportNext(i + 1, robots, folder, name, manifest, done));
                });
            }
            catch (Exception e)                          // the chain must not end silently, nor keep Play cancelled
            {
                Debug.LogException(e);
                AbortImport($"the import of {(string)info["name"]} could not start");
            }
        }

        /// <summary>Runs `action` on the editor's next update tick (and asks for one: an unfocused editor ticks rarely).</summary>
        static void Later(Action action)
        {
            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                EditorApplication.update -= tick;
                try { action(); }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    AbortImport("an error ended the import");
                }
            };
            EditorApplication.update += tick;
            EditorApplication.QueuePlayerLoopUpdate();
        }

        static void AbortImport(string why)
        {
            importing = false;
            EditorApplication.playModeStateChanged -= GuardPlayMode;
            Debug.LogError($"[USD] {why}; the scene is incomplete (see the messages above). Run Import USD Scene again.");
        }

        static void Place(GameObject root, JObject info)
        {
            string name = (string)info["name"];
            var xyz = info["base_world_xyz"];
            float yawDeg = (float)info["base_world_rpy"][2] * Mathf.Rad2Deg;
            root.name = name;
            root.transform.SetPositionAndRotation(ToUnity((float)xyz[0], (float)xyz[1], (float)xyz[2]),
                Quaternion.Euler(0f, -yawDeg, 0f) * Quaternion.Euler(0f, -90f, 0f));

            // the joint values of the scene: an articulation drive's target is degrees (revolute) or metres (prismatic)
            var types = new Dictionary<string, string>();
            foreach (var j in (JArray)info["joints"])
                types[(string)j["name"]] = (string)j["type"];
            var home = (JObject)info["home_joint_angles_rad"];
            foreach (var joint in root.GetComponentsInChildren<UrdfJoint>(true))
            {
                var body = joint.GetComponent<ArticulationBody>();
                if (body == null || !home.TryGetValue(joint.jointName, out JToken value))
                    continue;
                bool linear = types.TryGetValue(joint.jointName, out string type) && type == "prismatic";
                var drive = body.xDrive;
                drive.target = linear ? (float)value : (float)value * Mathf.Rad2Deg;
                body.xDrive = drive;
            }

            // the check: every link where the scene has it with all joints at zero (the drives only act in Play mode)
            float worst = 0f;
            string worstLink = "";
            var byName = new Dictionary<string, Transform>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (!byName.ContainsKey(t.name))
                    byName[t.name] = t;
            foreach (var kv in (JObject)info["link_world_xyz_zero"])
            {
                if (!byName.TryGetValue(kv.Key, out Transform link))
                    continue;
                float err = Vector3.Distance(link.position, ToUnity((float)kv.Value[0], (float)kv.Value[1], (float)kv.Value[2]));
                if (err > worst) { worst = err; worstLink = kv.Key; }
            }
            string msg = $"[USD] {name} placed at {root.transform.position}: largest link position error {worst * 1000f:F1} mm ({worstLink})";
            if (worst > WarnMeters)
                Debug.LogWarning(msg + " - the robot is not where the USD has it");
            else
                Debug.Log(msg);
        }

        static void Finish(string name, JObject manifest, List<GameObject> robots)
        {
            importing = false;
            EditorApplication.playModeStateChanged -= GuardPlayMode;
            string scenePath = "Assets/Scenes/" + name + ".unity";
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Scenes"));
            foreach (var root in robots)
            {
                var client = root.GetComponent<RemoteControlRobot>() != null ? root.GetComponent<RemoteControlRobot>() : root.AddComponent<RemoteControlRobot>();
                client.robotId = root.name;
                client.displayName = root.name;
                foreach (var link in SuctionCupSetup.AddTo(root))        // a suction gripper holds objects with a Suction Cup
                    Debug.Log($"[USD] {root.name}: Suction Cup added to '{link.name}'", link);
            }
            AddCamera(robots);
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), scenePath);
            if (SceneView.lastActiveSceneView != null)
            {
                var bounds = new Bounds(Vector3.zero, Vector3.one);
                bool any = false;
                foreach (var r in robots)
                    foreach (var renderer in r.GetComponentsInChildren<Renderer>())
                    {
                        if (!any) { bounds = renderer.bounds; any = true; }
                        else bounds.Encapsulate(renderer.bounds);
                    }
                if (any)
                    SceneView.lastActiveSceneView.Frame(bounds, false);
            }
            var warnings = (JArray)manifest["warnings"];
            foreach (var w in warnings)
                Debug.LogWarning("[USD] " + (string)w);
            int expected = ((JArray)manifest["robots"]).Count;
            Debug.Log($"[USD] {name}: scene built and saved: {scenePath} ({robots.Count} of {expected} robots)");
            EditorUtility.DisplayDialog(Title, $"The scene is built and saved as {scenePath}.\n\n" +
                $"{robots.Count} of {expected} robots imported and placed" +
                (manifest["environment"].Type == JTokenType.Null ? ", no environment (see the Console)" : "") + ".\n" +
                (warnings.Count > 0 ? $"{warnings.Count} warning(s) in the Console.\n" : "") +
                "Each robot's placement check is in the Console. Joint angles take effect in Play mode, where each robot\n" +
                "(it has a LogixPlan Client) connects to the Toolbox under its own name.", "OK");
        }

        /// <summary>A Main Camera on a dark background, looking at the robots (the scene's centre when there are none).</summary>
        static void AddCamera(List<GameObject> robots)
        {
            Vector3 target = Vector3.zero;
            float radius = 4f;
            var bounds = new Bounds(Vector3.zero, Vector3.one);
            bool any = false;
            foreach (var r in robots)
                foreach (var renderer in r.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { bounds = renderer.bounds; any = true; }
                    else bounds.Encapsulate(renderer.bounds);
                }
            if (any) { target = bounds.center; radius = Mathf.Max(3f, bounds.extents.magnitude * 1.6f); }
            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            var camera = go.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.07f, 0.07f, 0.09f);
            camera.farClipPlane = 4000f;
            go.AddComponent<AudioListener>();
            go.transform.position = target + new Vector3(-0.6f, 0.55f, -1f).normalized * radius;
            go.transform.LookAt(target);
        }

        // ── finding things ────────────────────────────────────────────────────

        static string FindConverter()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UsdSceneImporter).Assembly);
            if (package != null)
            {
                string path = Path.Combine(package.resolvedPath, "Editor", "UsdImport~", "usd_to_unity.py");
                if (File.Exists(path))
                    return path;
            }
            foreach (var path in Directory.GetFiles(Application.dataPath, "usd_to_unity.py", SearchOption.AllDirectories))
                return path;
            return null;
        }

        static bool FindPython(out string exe, out string args)
        {
            exe = EditorPrefs.GetString(PythonPref, "");
            args = "";
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                return true;
            var candidates = Application.platform == RuntimePlatform.WindowsEditor
                ? new[] { ("py", "-3"), ("python", ""), ("python3", "") }
                : new[] { ("python3", ""), ("python", "") };
            foreach (var (candidate, extra) in candidates)
            {
                try
                {
                    var probe = Process.Start(new ProcessStartInfo(candidate, (extra + " --version").Trim())
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    });
                    probe.WaitForExit(5000);
                    if (probe.HasExited && probe.ExitCode == 0)
                    {
                        exe = candidate;
                        args = extra;
                        return true;
                    }
                }
                catch (Exception) { }
            }
            return false;
        }

        static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

        static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
                sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
            return sb.Length == 0 ? "scene" : sb.ToString();
        }
    }
}
