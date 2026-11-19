// Menu: LogixPlan → Remote Control → Export Robot as Asset…
//
// Select a robot in the scene (the object with LogixPlan Client) and export it for other projects and scenes:
//   1. a prefab of the robot as it is now - joints, LogixPlan Client (with its mobile base), Grasp Attach, cameras …
//   2. its Robotic Toolbox setup (chains, joint groups, poses, tasks, actions saved for this project / scene), as a
//      JSON file the prefab's Robot Setup component points to - the robot sends it, and the Toolbox starts from it
//      wherever nothing is saved for the robot yet
//   3. a README naming the packages the robot's components come from (they are not in the .unitypackage)
// all in Assets/Robots/Exported/<robot>/ and written to a .unitypackage with every asset they use (meshes,
// materials …). The scene is not changed. References to objects outside the robot (e.g. the tables Grasp Attach
// ignores) cannot be kept in a prefab: they are listed so they can be set again in the new scene.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using RobotMarket.RemoteControl.Unity;
using UnityEditor;
using UnityEngine;

namespace RobotMarket.RemoteControl.Editor
{
    public static class RobotAssetExporter
    {
        const string Menu = "LogixPlan/Remote Control/Export Robot as Asset…";
        const string Title = "Export Robot as Asset";
        // the Toolbox's files for a robot: <data_dir>/<project>/<stage>/<robot>/<name>.json → the key that holds it
        static readonly (string file, string[] keys)[] SetupFiles =
        {
            ("chains.json", new[] { "chains" }), ("groups.json", new[] { "groups" }),
            ("hidden_groups.json", new[] { "hidden", "show_suggested" }), ("poses.json", new[] { "poses" }),
            ("tasks.json", new[] { "tasks" }), ("actions.json", new[] { "actions" }),
        };

        [MenuItem(Menu, true)]
        static bool Validate() => Selected() != null;

        [MenuItem(Menu, false, 40)]
        static void Export()
        {
            var robot = Selected();
            if (robot == null) return;
            var go = robot.gameObject;
            var name = Safe(robot.RobotId);
            string file = EditorUtility.SaveFilePanel(Title, "", name, "unitypackage");
            if (string.IsNullOrEmpty(file)) return;

            string folder = $"Assets/Robots/Exported/{name}";
            Directory.CreateDirectory(folder);
            var report = new StringBuilder();

            // the Toolbox setup for this robot, where the Toolbox saved it
            string setupPath = $"{folder}/{name}_setup.json";
            var setup = ToolboxSetup(robot, report);
            if (setup != null)
                File.WriteAllText(setupPath, setup.ToString(Newtonsoft.Json.Formatting.Indented));
            else if (File.Exists(setupPath))
                AssetDatabase.DeleteAsset(setupPath);

            // the prefab: a copy of the robot as it is, plus the setup (the scene keeps its robot unchanged)
            string prefabPath = $"{folder}/{name}.prefab";
            var outside = OutsideReferences(go);
            PrefabUtility.SaveAsPrefabAsset(go, prefabPath, out bool ok);
            if (!ok)
            {
                EditorUtility.DisplayDialog(Title, $"Could not save the prefab {prefabPath} - see the Console.", "OK");
                return;
            }
            AssetDatabase.ImportAsset(setupPath);
            var contents = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                var rs = contents.GetComponent<RobotSetup>();
                if (setup != null)
                {
                    if (rs == null) rs = contents.AddComponent<RobotSetup>();
                    rs.setup = AssetDatabase.LoadAssetAtPath<TextAsset>(setupPath);
                }
                else if (rs != null)
                    UnityEngine.Object.DestroyImmediate(rs);
                PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }

            // the packages its scripts come from: needed in the other project, not inside the .unitypackage
            var packages = Packages(go);
            string readmePath = $"{folder}/README.txt";
            File.WriteAllText(readmePath, Readme(robot, name, packages, setup != null, outside));
            AssetDatabase.ImportAsset(readmePath);
            AssetDatabase.SaveAssets();

            var roots = new List<string> { prefabPath, readmePath };
            if (setup != null) roots.Add(setupPath);
            AssetDatabase.ExportPackage(roots.ToArray(), file,
                ExportPackageOptions.IncludeDependencies | ExportPackageOptions.Recurse);

            float mb = new FileInfo(file).Length / (1024f * 1024f);
            report.Insert(0, $"Wrote {file} ({mb:0.0} MB)\nPrefab: {prefabPath}\n");
            if (packages.Count > 0)
                report.AppendLine("The other project needs these packages:\n  " + string.Join("\n  ", packages));
            if (outside.Count > 0)
                report.AppendLine("Not kept (outside the robot - set them again in the new scene):\n  " +
                                  string.Join("\n  ", outside));
            Debug.Log($"[RemoteControl] Export Robot as Asset: {report}", go);
            EditorUtility.DisplayDialog(Title, report.ToString(), "OK");
            EditorUtility.RevealInFinder(file);
        }

        static RemoteControlRobot Selected()
        {
            var go = Selection.activeGameObject;
            if (go == null || EditorUtility.IsPersistent(go)) return null;      // a scene object, not an asset
            return go.GetComponentInParent<RemoteControlRobot>();
        }

        /// <summary>The Toolbox's saved setup for this robot (null if it saved nothing), from the data_dir of the
        /// Remote Control config.</summary>
        static JObject ToolboxSetup(RemoteControlRobot robot, StringBuilder report)
        {
            string dir;
            try
            {
                string configPath = RemoteControlConfig.SystemConfigPath();
                var config = RemoteControlConfig.Load(configPath);
                var dataDir = config["data_dir"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(dataDir))
                {
                    report.AppendLine("No Toolbox setup included: the config has no data_dir.");
                    return null;
                }
                dataDir = Environment.ExpandEnvironmentVariables(dataDir);
                if (!Path.IsPathRooted(dataDir))
                    dataDir = Path.Combine(Path.GetDirectoryName(configPath) ?? "", dataDir);
                dir = Path.Combine(dataDir, DirName(robot.ProjectName), DirName(robot.StageName),
                                   DirName(robot.RobotId));
            }
            catch (Exception e)
            {
                report.AppendLine($"No Toolbox setup included: {e.Message}");
                return null;
            }
            var setup = new JObject
            {
                ["format"] = "robot-setup/1",
                ["from"] = new JObject { ["project"] = robot.ProjectName, ["stage"] = robot.StageName,
                                         ["robot"] = robot.RobotId, ["exported_at"] = DateTime.Now.ToString("s") },
            };
            var found = new List<string>();
            foreach (var (fileName, keys) in SetupFiles)
            {
                string path = Path.Combine(dir, fileName);
                if (!File.Exists(path)) continue;
                try
                {
                    var doc = JObject.Parse(File.ReadAllText(path));
                    var part = new JObject();
                    foreach (var k in keys)
                        if (doc[k] != null) part[k] = doc[k];
                    if (part.Count == 0) continue;
                    setup[Path.GetFileNameWithoutExtension(fileName)] = part;
                    found.Add($"{Path.GetFileNameWithoutExtension(fileName)} ({Count(part[keys[0]])})");
                }
                catch (Exception e)
                {
                    report.AppendLine($"Skipped {path}: {e.Message}");
                }
            }
            if (found.Count == 0)
            {
                report.AppendLine($"No Toolbox setup included: nothing saved in {dir}.");
                return null;
            }
            report.AppendLine("Toolbox setup included: " + string.Join(", ", found) + $"\n  from {dir}");
            return setup;
        }

        static int Count(JToken t) => t is JObject o ? o.Count : t is JArray a ? a.Count : 0;

        /// <summary>Fields of the robot's components that point at scene objects outside the robot: a prefab
        /// cannot keep them.</summary>
        static List<string> OutsideReferences(GameObject root)
        {
            var outside = new List<string>();
            foreach (var c in root.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c is Transform) continue;
                var so = new SerializedObject(c);
                var it = so.GetIterator();
                while (it.NextVisible(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var obj = it.objectReferenceValue;
                    if (obj == null || EditorUtility.IsPersistent(obj)) continue;       // an asset: travels along
                    var t = obj is GameObject g ? g.transform : obj is Component k ? k.transform : null;
                    if (t != null && !t.IsChildOf(root.transform))
                        outside.Add($"{c.gameObject.name} › {c.GetType().Name}.{it.displayName} → {t.name}");
                }
            }
            return outside;
        }

        /// <summary>Packages (name@version, or their source) the robot's scripts come from.</summary>
        static List<string> Packages(GameObject root)
        {
            var names = new SortedSet<string>();
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var script = MonoScript.FromMonoBehaviour(mb);
                var path = script != null ? AssetDatabase.GetAssetPath(script) : null;
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Packages/")) continue;
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                if (info == null) continue;
                bool registry = info.source == UnityEditor.PackageManager.PackageSource.Registry ||
                                info.source == UnityEditor.PackageManager.PackageSource.BuiltIn;
                names.Add(registry ? $"{info.name}@{info.version}"
                                   : $"{info.name} {info.version} ({info.packageId.Substring(info.name.Length + 1)})");
            }
            return names.ToList();
        }

        static string Readme(RemoteControlRobot robot, string name, List<string> packages, bool withSetup,
                             List<string> outside)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Robot asset: {name}  (exported {DateTime.Now:yyyy-MM-dd HH:mm} from project " +
                          $"'{robot.ProjectName}', scene '{robot.StageName}')");
            sb.AppendLine();
            sb.AppendLine("Use it in another project / scene:");
            sb.AppendLine("  1. Add the packages below to the project (Package Manager › + › Add package from disk / git URL).");
            sb.AppendLine("  2. Import this .unitypackage (Assets › Import Package › Custom Package…).");
            sb.AppendLine($"  3. Drag Assets/Robots/Exported/{name}/{name}.prefab into the scene and press Play;");
            sb.AppendLine("     the Robotic Toolbox connects to it as for the original robot.");
            if (withSetup)
            {
                sb.AppendLine();
                sb.AppendLine("Its Robotic Toolbox setup (chains, joint groups, poses, tasks, actions) comes along in");
                sb.AppendLine($"{name}_setup.json (the prefab's Robot Setup component). The Toolbox uses it for a project /");
                sb.AppendLine("scene where nothing is saved for this robot yet; what is saved there is never overwritten.");
            }
            if (packages.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Packages the robot's components come from:");
                foreach (var p in packages) sb.AppendLine("  " + p);
            }
            if (outside.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Set again in the new scene (they pointed at objects outside the robot):");
                foreach (var o in outside) sb.AppendLine("  " + o);
            }
            return sb.ToString();
        }

        // the Toolbox's directory names (remote_control/data.py safe_name)
        static string DirName(string s)
        {
            s = Regex.Replace((s ?? "").Trim(), "[<>:\"/\\\\|?*\\x00-\\x1f]", "_");
            if (s.Length == 0) return "default";
            s = s.TrimEnd('.', ' ');
            return s.Length == 0 ? "_" : s;
        }

        static string Safe(string s)
        {
            s = Regex.Replace(s ?? "robot", @"[^A-Za-z0-9_\-]", "_");
            return s.Length == 0 ? "robot" : s;
        }
    }
}
