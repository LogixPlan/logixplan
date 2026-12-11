// LogixPlan > Show World Position: the absolute position and rotation of the selected object. The Inspector shows an object's
// LOCAL transform (relative to its parent: an attached RoofPiece shows its offset from the gripper); this shows where it is in
// Unity's world, in the USD / Omniverse scene's frame (Z up, metres: Unity = (-x, z, -y) of it - what the USD import uses),
// and the middle of its meshes' box. Updates as the selection or the object moves, also in Play mode. For debugging.

using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace RoboSynth.UnityTools.Editor
{
    public sealed class WorldPositionWindow : EditorWindow
    {
        Vector2 _scroll;
        readonly StringBuilder _all = new StringBuilder();      // everything shown, for "Copy all"

        [MenuItem("LogixPlan/Show World Position", false, 23)]
        static void Open()
        {
            var window = GetWindow<WorldPositionWindow>("World Position");
            window.minSize = new Vector2(380, 260);
            window.Show();
        }

        void OnEnable() => EditorApplication.update += OnUpdate;
        void OnDisable() => EditorApplication.update -= OnUpdate;

        double _last;
        void OnUpdate()
        {
            if (EditorApplication.timeSinceStartup - _last < 0.1) return;      // a few times a second is enough
            _last = EditorApplication.timeSinceStartup;
            Repaint();
        }

        /// <summary>Unity's world position in the USD / Omniverse scene frame (Z up): Unity = (-x, z, -y) of it.</summary>
        public static Vector3 ToScene(Vector3 unity) => new Vector3(-unity.x, -unity.z, unity.y);

        static string N(float v) => v.ToString("F4", CultureInfo.InvariantCulture);

        static string Path(Transform t) => t.parent == null ? t.name : Path(t.parent) + "/" + t.name;

        /// <summary>A line of three numbers: each one in a field you can select (double-click) and copy, Copy puts all three
        /// on the clipboard as "x, y, z".</summary>
        void Row(string label, Vector3 v)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(170));
            foreach (var x in new[] { v.x, v.y, v.z })
                EditorGUILayout.SelectableLabel(N(x), EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (GUILayout.Button("Copy", GUILayout.Width(48)))
                EditorGUIUtility.systemCopyBuffer = N(v.x) + ", " + N(v.y) + ", " + N(v.z);
            EditorGUILayout.EndHorizontal();
            _all.AppendLine(label + ": " + N(v.x) + ", " + N(v.y) + ", " + N(v.z));
        }

        void Row4(string label, Quaternion q)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(170));
            foreach (var x in new[] { q.x, q.y, q.z, q.w })
                EditorGUILayout.SelectableLabel(N(x), EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            string text = N(q.x) + ", " + N(q.y) + ", " + N(q.z) + ", " + N(q.w);
            if (GUILayout.Button("Copy", GUILayout.Width(48)))
                EditorGUIUtility.systemCopyBuffer = text;
            EditorGUILayout.EndHorizontal();
            _all.AppendLine(label + ": " + text);
        }

        void OnGUI()
        {
            var t = Selection.activeTransform;
            if (t == null)
            {
                EditorGUILayout.HelpBox("Select an object in the Hierarchy or the Scene view.", MessageType.Info);
                return;
            }
            _all.Clear();
            _all.AppendLine(Path(t));
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(t.name, EditorStyles.boldLabel);
            bool copyAll = GUILayout.Button("Copy all", GUILayout.Width(80));
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.SelectableLabel(Path(t), EditorStyles.miniLabel, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.Space(4);

            EditorGUILayout.LabelField("Absolute (its own origin)", EditorStyles.boldLabel);
            Row("Unity world  x y z", t.position);
            Row("Scene / Omniverse  x y z", ToScene(t.position));
            Row("Rotation (Unity world)", t.eulerAngles);
            Row4("Quaternion  x y z w", t.rotation);
            Row("Scale (lossy)", t.lossyScale);

            var box = new Bounds();
            bool any = false;
            foreach (var r in t.GetComponentsInChildren<Renderer>(false))
            {
                if (!any) { box = r.bounds; any = true; }
                else box.Encapsulate(r.bounds);
            }
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("The middle of its meshes' box", EditorStyles.boldLabel);
            if (any)
            {
                Row("Unity world  x y z", box.center);
                Row("Scene / Omniverse  x y z", ToScene(box.center));
                Row("Size (Unity x y z)", box.size);
                Row("Top middle (Unity world)", new Vector3(box.center.x, box.max.y, box.center.z));
            }
            else
                EditorGUILayout.LabelField("(no mesh)", EditorStyles.miniLabel);

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Relative to its parent (what the Inspector shows)", EditorStyles.boldLabel);
            Row("Local position", t.localPosition);
            Row("Local rotation", t.localEulerAngles);
            Row("Local scale", t.localScale);
            EditorGUILayout.LabelField(t.parent != null ? "Parent: " + Path(t.parent) : "No parent: local = world.",
                EditorStyles.miniLabel);

            var robot = t.GetComponentInParent<RobotMarket.RemoteControl.Unity.RemoteControlRobot>();
            if (robot != null && robot.articulationRoot != null)
            {
                var root = robot.articulationRoot.transform;
                var local = root.InverseTransformPoint(t.position);
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField($"In the robot's root frame ({robot.name}, ROS: x forward, y left, z up)",
                    EditorStyles.boldLabel);
                Row("Position  x y z", new Vector3(local.z, -local.x, local.y));
            }
            EditorGUILayout.EndScrollView();
            if (copyAll)
                EditorGUIUtility.systemCopyBuffer = _all.ToString();
        }
    }
}
