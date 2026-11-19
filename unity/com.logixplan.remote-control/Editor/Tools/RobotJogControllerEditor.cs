using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(RobotJogController))]
public class RobotJogControllerEditor : Editor
{
    private Vector2 _scroll;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var ctrl = (RobotJogController)target;

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Joint Jog", EditorStyles.boldLabel);

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play mode to drive joints.", MessageType.Info);
            return;
        }

        var abs = ctrl.GetComponentsInChildren<ArticulationBody>();
        if (abs.Length <= 1)
        {
            EditorGUILayout.HelpBox("No drivable joints found.", MessageType.Warning);
            return;
        }

        // ---- Debug: show all ABs ----
        EditorGUILayout.LabelField("All ArticulationBodies:", EditorStyles.boldLabel);
        foreach (var ab in abs)
        {
            string flag = ab.isRoot ? "[ROOT]" : ab.jointType == ArticulationJointType.FixedJoint ? "[FIXED]" : ab.dofCount == 0 ? "[DOF=0]" : "[OK]";
            EditorGUILayout.LabelField($"  {flag} {ab.name}  type={ab.jointType}  dof={ab.dofCount}  lockX={ab.linearLockX}  lockY={ab.linearLockY}  lockZ={ab.linearLockZ}", EditorStyles.miniLabel);
        }
        EditorGUILayout.Space(4);
        // ---- End Debug ----

        _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MaxHeight(400));
        foreach (var ab in abs)
        {
            if (ab.isRoot) continue;
            if (ab.jointType == ArticulationJointType.FixedJoint) continue;
            if (ab.dofCount == 0) continue;

            // Determine which drive axis is free
            ArticulationDrive d;
            string driveAxis;
            if (ab.linearLockY == ArticulationDofLock.LimitedMotion || ab.linearLockY == ArticulationDofLock.FreeMotion)
            { d = ab.yDrive; driveAxis = "Y"; }
            else if (ab.linearLockZ == ArticulationDofLock.LimitedMotion || ab.linearLockZ == ArticulationDofLock.FreeMotion)
            { d = ab.zDrive; driveAxis = "Z"; }
            else
            { d = ab.xDrive; driveAxis = "X"; }

            float lo = d.lowerLimit, hi = d.upperLimit;
            if (Mathf.Abs(hi - lo) < 0.001f)
            {
                lo = ab.jointType == ArticulationJointType.PrismaticJoint ? -1f : -180f;
                hi = -lo;
            }

            // Keep stiffness alive
            d.stiffness  = ctrl.stiffness;
            d.damping    = ctrl.damping;
            d.forceLimit = ctrl.forceLimit;

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField(
                $"{ab.name}  [{ab.jointType}/{driveAxis}]  dof={ab.dofCount}  lo={lo:F3} hi={hi:F3}  target={d.target:F3}",
                EditorStyles.miniLabel);

            EditorGUI.BeginChangeCheck();
            float newVal = EditorGUILayout.Slider(d.target, lo, hi);
            if (EditorGUI.EndChangeCheck())
                d.target = newVal;

            if (driveAxis == "Y") ab.yDrive = d;
            else if (driveAxis == "Z") ab.zDrive = d;
            else ab.xDrive = d;

            EditorGUILayout.EndVertical();
        }
        EditorGUILayout.EndScrollView();
    }

    public override bool RequiresConstantRepaint() => Application.isPlaying;
}
