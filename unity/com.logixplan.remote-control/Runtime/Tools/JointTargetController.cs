using System;
using UnityEngine;

namespace RoboSynth.UnityTools
{
    // Attached to the robot root by OneClickUrdfImporter.
    // Exposes per-joint target sliders that drive xDrive.target in Play mode.
    // Unity's URDF Importer always puts the active DOF on xDrive regardless of
    // the cosmetic "Axis" label shown in the Inspector.
    //
    // Units match the URDF: radians for revolute joints, meters for prismatic joints. (Unity's revolute
    // drives take degrees — the conversion happens here.) Targets are clamped to [lowerLimit, upperLimit].
    public class JointTargetController : MonoBehaviour
    {
        [Serializable]
        public class JointEntry
        {
            public string name;
            public ArticulationBody body;
            [Tooltip("True for revolute joints (rad), false for prismatic (m)")]
            public bool revolute;
            [Tooltip("rad or m")] public float lowerLimit;
            [Tooltip("rad or m")] public float upperLimit;
            [Tooltip("rad or m, clamped to the limits")]
            [Range(-3.1416f, 3.1416f)] public float target;
        }

        public float stiffness  = 10000f;
        public float damping    = 1000f;
        public float forceLimit = 10000f;

        public JointEntry[] joints;

        private void Start()
        {
            // Anchor root so robot doesn't fall.
            foreach (var ab in GetComponentsInChildren<ArticulationBody>(true))
            {
                if (ab.isRoot) { ab.immovable = true; break; }
            }

            if (joints == null) return;
            foreach (var j in joints)
            {
                if (j.body == null) continue;
                // Re-apply drive parameters — editor-time SetDirty may not survive play mode.
                // Do NOT touch lowerLimit/upperLimit: the URDF importer already set them on xDrive.
                var drive = j.body.xDrive;
                drive.stiffness  = stiffness;
                drive.damping    = damping;
                drive.forceLimit = forceLimit;
                drive.driveType  = ArticulationDriveType.Acceleration;
                drive.target     = 0f;
                j.body.xDrive    = drive;
                Debug.Log($"[JointTargetController] {j.name} xDrive limits=[{drive.lowerLimit},{drive.upperLimit}] stiffness={drive.stiffness}");
            }
        }

        private void Update()
        {
            if (joints == null) return;
            foreach (var j in joints)
            {
                if (j.body == null) continue;
                float target = j.target;
                if (j.upperLimit > j.lowerLimit)
                    target = Mathf.Clamp(target, j.lowerLimit, j.upperLimit);
                // xDrive getter returns serialized (pre-play) values so stiffness reads as 0.
                // Must re-apply drive parameters every frame or the write overwrites them.
                var drive = j.body.xDrive;
                drive.stiffness  = stiffness;
                drive.damping    = damping;
                drive.forceLimit = forceLimit;
                drive.driveType  = ArticulationDriveType.Acceleration;
                drive.target     = j.revolute ? target * Mathf.Rad2Deg : target;
                j.body.xDrive    = drive;
            }
        }
    }
}
