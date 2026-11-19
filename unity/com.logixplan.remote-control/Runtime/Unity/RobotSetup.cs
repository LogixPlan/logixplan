// The Robotic Toolbox setup that travels with a robot asset: its chains, joint groups, poses, tasks and actions, as
// saved by the Toolbox for the scene the robot was exported from (LogixPlan › Remote Control › Export Robot as
// Asset… writes it). The robot sends it with its description; when the Toolbox has nothing saved yet for this robot
// in the new project / scene, it starts from this setup instead of from scratch.

using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [AddComponentMenu("LogixPlan/Robot Setup")]
    public sealed class RobotSetup : MonoBehaviour
    {
        [Tooltip("The Toolbox setup (JSON: chains, groups, poses, tasks, actions) - written by Export Robot as Asset")]
        public TextAsset setup;

        /// <summary>The setup as JSON, or null if there is none or it cannot be read.</summary>
        public JObject Json()
        {
            if (setup == null || string.IsNullOrWhiteSpace(setup.text)) return null;
            try { return JObject.Parse(setup.text); }
            catch (Newtonsoft.Json.JsonException e)
            {
                Debug.LogWarning($"[RemoteControl] Robot Setup '{setup.name}' is not valid JSON: {e.Message}", this);
                return null;
            }
        }
    }
}
