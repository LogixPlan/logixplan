// Menu: LogixPlan → Robotic Toolbox → Open Robotic Toolbox, → Settings… (the Toolbox's Settings window alone), and
// → Locate the Robotic Toolbox… (say where it is). Starts the LogixPlan Robotic Toolbox named in the "toolbox" section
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

        [MenuItem("LogixPlan/Robotic Toolbox/Open Robotic Toolbox", priority = 0)]
        public static void Open() => Start("");

        // remote_control.json in the Toolbox's Settings window, on its own (no robots connect to it): the one place
        // to edit what this Editor and the Toolbox share - the connection, where the Toolbox is
        [MenuItem("LogixPlan/Robotic Toolbox/Settings…", priority = 1)]
        public static void Settings() => Start(" --settings");

        [MenuItem("LogixPlan/Robotic Toolbox/Locate the Robotic Toolbox…", priority = 2)]
        public static void LocateMenu()
        {
            if (!ReadConfig(out var configPath, out _)) return;
            if (Locate(configPath, null) != null)
                EditorUtility.DisplayDialog(Title, $"Saved in {configPath}.\n\nLogixPlan → Robotic Toolbox → Open " +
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
                    "LogixPlan → Robotic Toolbox → Locate the Robotic Toolbox… sets where it is.", "OK");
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
                    "\n\nLogixPlan → Robotic Toolbox → Locate the Robotic Toolbox… sets where it is.", "OK");
            };
            EditorApplication.update += check;
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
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

            // where the robotic_toolbox package is: the working folder (…\python, beside .venv)
            string workDir = Path.GetDirectoryName(picked);
            for (string d = workDir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            {
                if (Directory.Exists(Path.Combine(d, "robotic_toolbox"))) { workDir = d; break; }
                if (Path.GetDirectoryName(d) == d) break;
            }
            if (!Directory.Exists(Path.Combine(workDir, "robotic_toolbox")) &&
                !EditorUtility.DisplayDialog(Title, $"No robotic_toolbox folder was found near\n\n{picked}\n\n" +
                                             "Is it the Toolbox's Python? Use it anyway?", "Use it", "Cancel"))
                return null;

            var toolbox = new JObject
            {
                ["command"] = picked,
                ["args"] = "-m robotic_toolbox",
                ["working_dir"] = workDir,
            };
            try
            {
                var raw = JObject.Parse(File.ReadAllText(configPath));
                if (raw["toolbox"] is JObject old && old["args"] != null)
                    toolbox["args"] = old["args"];              // (arguments of one's own: kept)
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
