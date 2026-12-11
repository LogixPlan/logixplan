// A robot's suction gripper (a link named for suction / vacuum, e.g. the loader's SuctionGripper) holds objects only with
// a Suction Cup component on it. This adds it - when a USD scene is imported (UsdSceneImporter), and on demand with
// LogixPlan > Add Suction Cups to Robots for a scene that is already built. The cup's face is the TcpLink frame below it
// when there is one (SuctionCup.Face). Saved with the scene, unlike the one the Chat adds in Play mode.

using System.Collections.Generic;
using System.Text.RegularExpressions;
using RobotMarket.RemoteControl.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RoboSynth.UnityTools.Editor
{
    public static class SuctionCupSetup
    {
        static readonly Regex SuctionName = new Regex("suction|vacuum", RegexOptions.IgnoreCase);

        /// <summary>Adds a Suction Cup to each link of the robot named for suction (the outermost one, not its meshes or
        /// its own parts). Returns the links that got one now.</summary>
        public static List<Transform> AddTo(GameObject robot)
        {
            var added = new List<Transform>();
            foreach (var body in robot.GetComponentsInChildren<ArticulationBody>(true))
            {
                if (!SuctionName.IsMatch(body.name) || body.GetComponent<SuctionCup>() != null)
                    continue;
                if (HasSuctionAncestorLink(body.transform, robot.transform))
                    continue;
                Undo.AddComponent<SuctionCup>(body.gameObject);
                added.Add(body.transform);
            }
            return added;
        }

        static bool HasSuctionAncestorLink(Transform t, Transform root)
        {
            for (var p = t.parent; p != null && p != root.parent; p = p.parent)
                if (p.GetComponent<ArticulationBody>() != null && SuctionName.IsMatch(p.name))
                    return true;
            return false;
        }

        [MenuItem("LogixPlan/Add Suction Cups to Robots", false, 22)]
        static void AddToScene()
        {
            if (EditorApplication.isPlaying)
            {
                EditorUtility.DisplayDialog("Add Suction Cups", "Stop Play mode first: a component added in Play mode is lost when it stops.", "OK");
                return;
            }
            int robots = 0, cups = 0;
            foreach (var robot in Object.FindObjectsByType<RemoteControlRobot>(FindObjectsSortMode.None))
            {
                robots++;
                foreach (var link in AddTo(robot.gameObject))
                {
                    cups++;
                    Debug.Log($"[SuctionCup] added to '{robot.name}/{link.name}'", link);
                }
            }
            if (cups > 0)
                EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            EditorUtility.DisplayDialog("Add Suction Cups",
                cups > 0 ? $"Added {cups} Suction Cup(s) on {robots} robot(s). Save the scene to keep them."
                         : robots == 0 ? "No robot (LogixPlan Client) in this scene."
                                       : "Every suction gripper (a link named for suction / vacuum) already has one, or there is none.", "OK");
        }
    }
}
