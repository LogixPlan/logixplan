using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public class RobotJogWindow : EditorWindow
{
    [MenuItem("LogixPlan/Robot Jog Panel", false, 40)]
    public static void ShowWindow() => GetWindow<RobotJogWindow>("Robot Jog");

    private struct JointInfo
    {
        public ArticulationBody ab;
        public string           name;
        public float            min, max, value;
    }

    private List<JointInfo> _joints = new();
    private Vector2         _scroll;

    void OnEnable()
    {
        EditorApplication.update += Repaint;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }
    void OnDisable()
    {
        EditorApplication.update -= Repaint;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
    }
    void OnPlayModeChanged(PlayModeStateChange s)
    {
        if (s == PlayModeStateChange.EnteredPlayMode) RefreshJoints();
    }

    void OnGUI()
    {
        if (GUILayout.Button("Refresh Joints"))
            RefreshJoints();

        // Show all ArticulationBodies found for diagnostics
        var allABs = FindObjectsByType<ArticulationBody>(FindObjectsSortMode.None);
        EditorGUILayout.LabelField($"ArticulationBodies in scene: {allABs.Length}", EditorStyles.miniLabel);

        if (_joints.Count == 0)
        {
            if (allABs.Length == 0)
                EditorGUILayout.HelpBox("No ArticulationBodies found. Load a robot ZIP first.", MessageType.Warning);
            else
            {
                EditorGUILayout.HelpBox($"Found {allABs.Length} ArticulationBodies but no drivable joints (non-fixed, non-root).\nJoint types:", MessageType.Warning);
                foreach (var ab in allABs)
                    EditorGUILayout.LabelField($"  {ab.name}  isRoot={ab.isRoot}  type={ab.jointType}", EditorStyles.miniLabel);
            }
            return;
        }

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play mode to drive joints.", MessageType.Warning);
            return;
        }

        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        for (int i = 0; i < _joints.Count; i++)
        {
            var j = _joints[i];
            if (j.ab == null) continue;

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField(j.name, EditorStyles.boldLabel);

            float sliderMin = j.min;
            float sliderMax = j.max;
            if (Mathf.Abs(sliderMax - sliderMin) < 0.001f)
            {
                // No limits set — use ±1m / ±180°
                sliderMin = j.ab.jointType == ArticulationJointType.PrismaticJoint ? -1f : -180f;
                sliderMax = -sliderMin;
            }

            EditorGUI.BeginChangeCheck();
            float newVal = EditorGUILayout.Slider(j.value, sliderMin, sliderMax);
            if (EditorGUI.EndChangeCheck())
            {
                var d = j.ab.xDrive;
                d.target = newVal;
                j.ab.xDrive = d;
                j.value = newVal;
                _joints[i] = j;
            }
            else
            {
                // Sync displayed value from actual drive
                j.value = j.ab.xDrive.target;
                _joints[i] = j;
            }

            EditorGUILayout.LabelField($"range [{sliderMin:F3}, {sliderMax:F3}]  type: {j.ab.jointType}",
                EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(2);
        }
        EditorGUILayout.EndScrollView();
    }

    void RefreshJoints()
    {
        _joints.Clear();
        foreach (var ab in FindObjectsByType<ArticulationBody>(FindObjectsSortMode.None))
        {
            if (ab.isRoot) continue;
            if (ab.jointType == ArticulationJointType.FixedJoint) continue;
            var d = ab.xDrive;
            _joints.Add(new JointInfo
            {
                ab    = ab,
                name  = ab.name,
                min   = d.lowerLimit,
                max   = d.upperLimit,
                value = d.target,
            });
        }
        Debug.Log($"[RobotJog] Found {_joints.Count} drivable joints.");
    }
}
