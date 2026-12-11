// Entry point of python/systest's `unity` driver (docs/systest.md): open a scene, enter Play mode and stay there,
// so the scene's robots (LogixPlan Client) connect to the test run's controller.
//
//   Unity.exe -batchmode -nographics -projectPath <project> -logFile run.log
//       -executeMethod RobotMarket.RemoteControl.Editor.SysTestEntry.Play
//       -systestScene Assets/Scenes/A.unity      the scene to play
//       -systestInfo  <file>                     written once every robot of the scene is connected (JSON)
//       -systestStop  <file>                     the Editor leaves Play mode and exits when this file exists
//       -controllerUrl ws://127.0.0.1:PORT/motion  (read by every LogixPlan Client, Editor or player)
//
// The run's connector is the one on the command line, never %RC_CONFIG_DIR%, so a test run does not touch the
// Toolbox the user has open. Without -systestStop nothing here is active (a normal Editor is not affected).

using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RobotMarket.RemoteControl.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RobotMarket.RemoteControl.Editor
{
    [InitializeOnLoad]
    public static class SysTestEntry
    {
        static readonly string StopFile = Arg("-systestStop");
        static readonly string InfoFile = Arg("-systestInfo");
        static bool _infoWritten;
        static double _playingSince, _lastNote, _lastStep;

        static SysTestEntry()
        {
            if (StopFile == null) return;        // not started by systest
            EditorApplication.update += Update;
        }

        /// <summary>Batch entry point: opens -systestScene and enters Play mode (the Editor keeps running).</summary>
        public static void Play()
        {
            var scene = Arg("-systestScene");
            try
            {
                if (string.IsNullOrEmpty(scene)) throw new ArgumentException("-systestScene <path of the .unity file> is missing");
                if (!File.Exists(scene)) throw new FileNotFoundException($"scene not found: {scene}");
                EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
                Debug.Log($"[systest] opened {scene}, entering Play mode");
                EditorApplication.EnterPlaymode();
            }
            catch (Exception e)
            {
                Debug.LogError($"[systest] {e.Message}");
                WriteInfo(new JObject { ["error"] = e.Message });
                EditorApplication.Exit(2);
            }
        }

        static void Update()
        {
            if (StopFile != null && File.Exists(StopFile))
            {
                Debug.Log("[systest] stop file found, leaving");
                EditorApplication.update -= Update;
                EditorApplication.isPlaying = false;
                EditorApplication.Exit(0);
                return;
            }
            if (!EditorApplication.isPlaying || InfoFile == null) return;
            // A batch-mode Editor does not run the player loop by itself (Time.frameCount stays at 1, no FixedUpdate,
            // so the robots never say hello): paused, one frame per Editor update with Step().
            // At the fixed time step's pace, so simulated time runs at the speed of the wall clock (stepping as fast as
            // the Editor loops makes a goal end before a test can pause it).
            if (!EditorApplication.isPaused) EditorApplication.isPaused = true;
            else if (EditorApplication.timeSinceStartup - _lastStep >= Time.fixedDeltaTime)
            {
                _lastStep = EditorApplication.timeSinceStartup;
                EditorApplication.Step();
            }
            if (_playingSince == 0) _playingSince = EditorApplication.timeSinceStartup;
            var robots = UnityEngine.Object.FindObjectsByType<RemoteControlRobot>(FindObjectsInactive.Exclude,
                                                                                 FindObjectsSortMode.None);
            int connected = robots.Count(r => r.Session != null && r.Session.Connected);
            if (EditorApplication.timeSinceStartup - _lastNote > 5)
            {
                _lastNote = EditorApplication.timeSinceStartup;
                Debug.Log($"[systest] play {EditorApplication.timeSinceStartup - _playingSince:F0} s: frame {Time.frameCount}, " +
                          $"fixedTime {Time.fixedTime:F2}, {connected}/{robots.Length} robots connected");
            }
            if (_infoWritten) return;
            // every robot connected - or 60 s in Play mode: report what there is
            if (!(robots.Length > 0 && connected == robots.Length) && EditorApplication.timeSinceStartup - _playingSince < 60) return;
            _infoWritten = true;
            WriteInfo(new JObject
            {
                ["scene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                ["robots"] = new JArray(robots.Select(r => (object)r.RobotId).OrderBy(s => (string)s)),
                ["unity"] = Application.unityVersion,
            });
        }

        static void WriteInfo(JObject info)
        {
            if (InfoFile == null) return;
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(InfoFile));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(InfoFile + ".tmp", info.ToString());
                if (File.Exists(InfoFile)) File.Delete(InfoFile);
                File.Move(InfoFile + ".tmp", InfoFile);      // the driver never reads half a file
            }
            catch (Exception e) { Debug.LogWarning($"[systest] cannot write {InfoFile}: {e.Message}"); }
        }

        static string Arg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }
}
