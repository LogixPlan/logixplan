// Leaves the version of this project's LogixPlan package (and the project, and Unity's version) in the config folder - unity_gui.json
// next to remote_control.json - each time the Editor loads, so the Robotic Toolbox's About dialog can say which LogixPlan GUI in Unity
// it works with even when no robot is connected.

using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using RobotMarket.RemoteControl.Unity;

namespace RobotMarket.RemoteControl.Editor
{
    [InitializeOnLoad]
    static class UnityGuiInfo
    {
        public const string FileName = "unity_gui.json";

        static UnityGuiInfo()
        {
            EditorApplication.delayCall += Write;
        }

        /// <summary>The folder remote_control.json is in (null when there is no config to find).</summary>
        public static string ConfigFolder()
        {
            try { return Path.GetDirectoryName(RemoteControlConfig.SystemConfigPath()); }
            catch (Exception) { return null; }
        }

        static void Write()
        {
            try
            {
                var folder = ConfigFolder();
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
                var info = new JObject
                {
                    ["version"] = LogixPlanVersion.Package,
                    ["project"] = Application.productName,
                    ["unity"] = Application.unityVersion,
                    ["written"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                };
                File.WriteAllText(Path.Combine(folder, FileName), info.ToString());
            }
            catch (Exception) { }                          // only a convenience for the Toolbox's About dialog
        }
    }
}
