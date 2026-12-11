// Menu: LogixPlan → Open Robotic Toolbox, → Robotic Toolbox Settings… (the Toolbox's Settings window alone), → About LogixPlan… (the
// Toolbox's About dialog with this package's version), and
// → Advanced → Locate the Robotic Toolbox… (say where it is). Starts the LogixPlan Robotic Toolbox named in the "toolbox" section
// of %RC_CONFIG_DIR%\remote_control.json:
//
//     "toolbox": { "command": "C:\\...\\RoboticToolbox\\python\\pythonw.exe",
//                  "args": "-m robotic_toolbox",
//                  "working_dir": "C:\\...\\RoboticToolbox" }          (working_dir is optional)
//
// The installer writes this section; with none, or a program that is not there, the menu offers to locate it (a file
// dialog) and writes it. The Toolbox gets this Editor's RC_CONFIG_DIR, so both use the same config, and it is
// single-instance per config: if it already runs, the running window comes to the front instead.
//
// A Toolbox that fails while starting (pythonw has no console: a missing package, a broken Python left no trace)
// writes its error to the file RC_START_ERROR names (robotic_toolbox/__main__.py); a Toolbox that ends within
// StartupWatch seconds with an error is reported here, with that error.

using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace RobotMarket.RemoteControl.Editor
{
    public static class RoboticToolboxMenu
    {
        const string Title = "Robotic Toolbox";
        const string StartErrorEnv = "RC_START_ERROR";
        const double StartupWatch = 15.0;     // s: ending within this long with an error is a failed start

        [MenuItem("LogixPlan/Open Robotic Toolbox", priority = 0)]
        public static void Open() => Start("");

        // remote_control.json in the Toolbox's Settings window, on its own (no robots connect to it): the one place
        // to edit what this Editor and the Toolbox share - the connection, where the Toolbox is
        [MenuItem("LogixPlan/Robotic Toolbox Settings…", priority = 1)]
        public static void Settings() => Start(" --settings");

        // the Toolbox's own About dialog (the one under its Help menu), which also says the version of this LogixPlan package (the GUI in
        // Unity): asked of the running Toolbox by a request file in the config folder - one that is not running is started, and shows it
        [MenuItem("LogixPlan/About LogixPlan…", priority = 2)]
        public static void About()
        {
            try
            {
                var folder = UnityGuiInfo.ConfigFolder();
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    var request = new JObject
                    {
                        ["command"] = "about",
                        ["unity_version"] = RobotMarket.RemoteControl.Unity.LogixPlanVersion.Package,
                        ["project"] = UnityEngine.Application.productName,
                        ["time"] = System.DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    };
                    File.WriteAllText(Path.Combine(folder, "toolbox_request.json"), request.ToString(Formatting.None));
                }
            }
            catch (System.Exception) { }
            Start("");
        }

        [MenuItem("LogixPlan/Advanced/Locate the Robotic Toolbox…", priority = 64)]
        public static void LocateMenu()
        {
            if (!ReadConfig(out var configPath, out _)) return;
            if (Locate(configPath, null) != null)
                EditorUtility.DisplayDialog(Title, $"Saved in {configPath}.\n\nLogixPlan → Open " +
                                                   "Robotic Toolbox starts it from now on.", "OK");
        }

        static bool ReadConfig(out string configPath, out JObject config)
        {
            configPath = null;
            config = null;
            try
            {
                configPath = RemoteControlConfig.SystemConfigPath();
                config = RemoteControlConfig.Load(configPath);
                return true;
            }
            catch (ConfigException e)
            {
                EditorUtility.DisplayDialog(Title, "Cannot read the Remote Control config:\n\n" + e.Message, "OK");
                return false;
            }
        }

        static void Start(string extraArgs)
        {
            if (!ReadConfig(out var configPath, out var config)) return;

            var toolbox = config["toolbox"] as JObject;
            string command = toolbox?["command"]?.Value<string>();
            // a bare program name (python3 on macOS / Linux) is looked up on the PATH; a path must exist
            bool bare = !string.IsNullOrEmpty(command) && command.IndexOfAny(new[] { '/', '\\' }) < 0;
            if (string.IsNullOrEmpty(command) || (!bare && !File.Exists(command)))
            {
                string why = string.IsNullOrEmpty(command)
                    ? $"{configPath} does not say where the Robotic Toolbox is (no \"toolbox\" section)."
                    : $"The Robotic Toolbox was not found:\n\n{command}\n\n(from \"toolbox\" in {configPath}).";
                if (!EditorUtility.DisplayDialog(Title, why + "\n\nLocate its Python program - pythonw.exe in its " +
                                                 "python\\.venv\\Scripts folder (macOS / Linux: python3 in .venv/bin)?",
                                                 "Locate…", "Cancel"))
                    return;
                toolbox = Locate(configPath, command);
                if (toolbox == null) return;
                command = toolbox["command"].Value<string>();
                bare = false;
            }

            string errorFile = Path.Combine(Path.GetTempPath(), $"robotic_toolbox_start_{System.Guid.NewGuid():N}.txt");
            var start = new ProcessStartInfo(command, (toolbox["args"]?.Value<string>() ?? "") + extraArgs)
            {
                WorkingDirectory = toolbox["working_dir"]?.Value<string>() ??
                                   (bare ? System.Environment.CurrentDirectory : Path.GetDirectoryName(command)),
                UseShellExecute = false,      // needed to pass the environment below
            };
            // The Editor may have found RC_CONFIG_DIR only in the user settings (see RemoteControlConfig.ConfigDir):
            // hand it on explicitly so the Toolbox reads the same config as this Editor's robots.
            start.EnvironmentVariables[RemoteControlConfig.DirEnv] = Path.GetDirectoryName(configPath);
            start.EnvironmentVariables[StartErrorEnv] = errorFile;
            Process process;
            try
            {
                process = Process.Start(start);
            }
            catch (System.Exception e)
            {
                EditorUtility.DisplayDialog(Title, $"Could not start the Robotic Toolbox:\n\n{e.Message}\n\n" +
                    "LogixPlan → Advanced → Locate the Robotic Toolbox… sets where it is.", "OK");
                return;
            }
            Watch(process, command, errorFile);
        }

        // The first seconds after starting: a Toolbox that ends with an error then failed to start - say why
        static void Watch(Process process, string command, string errorFile)
        {
            if (process == null) return;
            double until = EditorApplication.timeSinceStartup + StartupWatch;
            EditorApplication.CallbackFunction check = null;
            check = () =>
            {
                bool ended;
                try { ended = process.HasExited; }
                catch { ended = true; }
                if (!ended && EditorApplication.timeSinceStartup < until) return;
                EditorApplication.update -= check;
                if (!ended) { TryDelete(errorFile); return; }          // it runs: started
                int code;
                try { code = process.ExitCode; }
                catch { code = 0; }
                string error = "";
                try { if (File.Exists(errorFile)) error = File.ReadAllText(errorFile).Trim(); }
                catch { }
                TryDelete(errorFile);
                if (code == 0 && error.Length == 0) return;          // (another one ran already: it came to the front)
                if (error.Length > 1500) error = "…" + error.Substring(error.Length - 1500);
                EditorUtility.DisplayDialog(Title,
                    "The Robotic Toolbox did not start" + (code != 0 ? $" (exit code {code})" : "") + ".\n\n" +
                    (error.Length > 0
                        ? error
                        : $"It gave no reason - its Python may be broken or moved: {command}\n(a venv's Python needs " +
                          "the Python it was made from, named in pyvenv.cfg)") +
                    "\n\nLogixPlan → Advanced → Locate the Robotic Toolbox… sets where it is.", "OK");
            };
            EditorApplication.update += check;
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }

        /// <summary>Robotic Toolbox.app's program (macOS): it starts the Toolbox by itself, without arguments.</summary>
        static bool IsApp(string program) => Path.GetFileName(program) == "robotic-toolbox";

        /// <summary>The working folder for the Toolbox's Python: the one with the robotic_toolbox package (a checkout:
        /// …/python, beside .venv), or the install folder (its Python has the package in site-packages). Null: neither.
        /// </summary>
        static string ToolboxFolder(string python)
        {
            for (string d = Path.GetDirectoryName(python); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            {
                if (Directory.Exists(Path.Combine(d, "robotic_toolbox"))) return d;
                if (File.Exists(Path.Combine(d, "release.json")) && Directory.Exists(Path.Combine(d, "python"))) return d;
            }
            return null;
        }

        // A file dialog for the Toolbox's Python program; written to the "toolbox" section of remote_control.json (the
        // file as it is - ${VAR} references and all - with only that section changed; the previous one kept as .bak).
        // The section, or null if cancelled or not written.
        static JObject Locate(string configPath, string current)
        {
            string startDir = !string.IsNullOrEmpty(current) && Directory.Exists(Path.GetDirectoryName(current) ?? "")
                ? Path.GetDirectoryName(current) : "";
            string ext = UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsEditor ? "exe" : "";
            string picked = EditorUtility.OpenFilePanel("Locate the Robotic Toolbox's Python program", startDir, ext);
            if (string.IsNullOrEmpty(picked)) return null;
            picked = Path.GetFullPath(picked);
            string inApp = Path.Combine(picked, "Contents", "MacOS", "robotic-toolbox");
            if (File.Exists(inApp)) picked = inApp;             // macOS: Robotic Toolbox.app itself was chosen

            string workDir = ToolboxFolder(picked);
            if (workDir == null && !IsApp(picked) &&
                !EditorUtility.DisplayDialog(Title, $"No robotic_toolbox folder was found near\n\n{picked}\n\n" +
                                             "Is it the Toolbox's Python? Use it anyway?", "Use it", "Cancel"))
                return null;

            var toolbox = new JObject
            {
                ["command"] = picked,
                ["args"] = IsApp(picked) ? "" : "-m robotic_toolbox",
                ["working_dir"] = workDir ?? Path.GetDirectoryName(picked),
            };
            try
            {
                var raw = JObject.Parse(File.ReadAllText(configPath));
                string own = (raw["toolbox"] as JObject)?["args"]?.Value<string>();
                if (!IsApp(picked) && !string.IsNullOrWhiteSpace(own))
                    toolbox["args"] = own;                      // (arguments of one's own: kept. None: the macOS app's)
                raw["toolbox"] = toolbox;
                File.Copy(configPath, configPath + ".bak", true);
                File.WriteAllText(configPath, raw.ToString(Formatting.Indented));
            }
            catch (System.Exception e)
            {
                EditorUtility.DisplayDialog(Title, $"Could not write {configPath}:\n\n{e.Message}", "OK");
                return null;
            }
            return toolbox;
        }
    }
}
