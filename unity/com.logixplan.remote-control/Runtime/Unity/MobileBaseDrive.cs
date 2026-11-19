// Mobile Base Drive was merged into LogixPlan Client (its "Mobile Base" section). This component is kept only so
// scenes and prefabs that still have it load: it moves its settings into the robot's LogixPlan Client and removes
// itself - in the Editor when the scene (or the prefab, in Prefab Mode) is opened, otherwise at Play. A Mobile Base
// Drive without a LogixPlan Client still drives on its own, as before. Not in the Add Component menu any more.

using System.Collections.Generic;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [AddComponentMenu("")]
    [DefaultExecutionOrder(100)]    // (on its own) after the joint targets of this step were written
    public class MobileBaseDrive : MonoBehaviour
    {
        // the same fields (and names) as before, so what scenes saved still loads into them
        public ArticulationBody leftWheel;
        public ArticulationBody rightWheel;
        public float wheelRadius = 0f;
        public List<ArticulationBody> casters = new List<ArticulationBody>();
        public bool steerCasters = true;
        public float wheelDriveStiffness = 100000f;
        public float wheelDriveDamping = 1000f;
        public List<ArticulationBody> mountedRobots = new List<ArticulationBody>();
        [Min(0f)] public float rootMass = 2000f;

        MobileBase _own;                // driving on its own: no LogixPlan Client to move into

        RemoteControlRobot Robot()
        {
            // (not ??: in the Editor a missing component comes back as a "fake null" object that ?? takes as found)
            var robot = GetComponent<RemoteControlRobot>();
            if (robot == null) robot = GetComponentInChildren<RemoteControlRobot>(true);
            if (robot == null) robot = GetComponentInParent<RemoteControlRobot>(true);
            return robot;
        }

        /// <summary>Its settings into `target`; it drives if this component was enabled.</summary>
        void CopyTo(MobileBase target)
        {
            target.drive = enabled;
            target.leftWheel = leftWheel;
            target.rightWheel = rightWheel;
            target.wheelRadius = wheelRadius;
            target.casters = new List<ArticulationBody>(casters);
            target.steerCasters = steerCasters;
            target.wheelDriveStiffness = wheelDriveStiffness;
            target.wheelDriveDamping = wheelDriveDamping;
            target.mountedRobots = new List<ArticulationBody>(mountedRobots);
            target.rootMass = rootMass;
        }

        void Awake()
        {
            // before any Start (LogixPlan Client starts its mobile base in Start). Once the robot's own Mobile Base
            // is switched on, its settings win: this one is only dropped.
            var robot = Robot();
            if (robot != null)
            {
                if (!robot.mobileBase.drive) CopyTo(robot.mobileBase);
                Destroy(this);
                return;
            }
            _own = new MobileBase();
            CopyTo(_own);
        }

        void Start() => _own?.Start(this);

        void FixedUpdate() => _own?.Step();

#if UNITY_EDITOR
        void OnValidate()
        {
            if (!Application.isPlaying) UnityEditor.EditorApplication.delayCall += MoveIntoRobot;
        }

        void MoveIntoRobot()
        {
            if (this == null || Application.isPlaying || UnityEditor.EditorUtility.IsPersistent(this)) return;
            var robot = Robot();
            if (robot == null) return;
            // a component that comes with a prefab cannot be removed from its instance: the prefab itself is updated
            // when opened in Prefab Mode; until then Awake moves it at Play
            if (UnityEditor.PrefabUtility.IsPartOfPrefabInstance(this) &&
                !UnityEditor.PrefabUtility.IsAddedComponentOverride(this))
                return;
            UnityEditor.Undo.RecordObject(robot, "Move Mobile Base Drive into LogixPlan Client");
            if (!robot.mobileBase.drive) CopyTo(robot.mobileBase);
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(robot);
            var scene = robot.gameObject.scene;
            Debug.Log($"[RemoteControl] '{robot.name}': Mobile Base Drive moved into LogixPlan Client › Mobile Base " +
                      "(save the scene to keep it)", robot);
            UnityEditor.Undo.DestroyObjectImmediate(this);
            if (scene.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
        }
#endif
    }
}
