// Builds a small test workcell for the robify robot (robot_0625_ros2): two side tables with cups, a tray and a
// basket (each with a Remote Control Target), and three cans of different diameters for grasp_can (66 mm and 53 mm
// on the right table, an 80 mm one on the left that is meant to be too wide), placed where the arms reach from above.
// Menus: LogixPlan > Samples > Build Task Workcell (select the robot first if the scene has several), and
// LogixPlan > Samples > Add Head Camera (a Robot Camera on the robot's lift, aimed at the tables). On robots
// without these links the menus say so and do nothing.
//
// Positions are in the robot's "base" link frame (ROS convention: x forward, y left, z up - the base link of this
// robot is flipped, so table tops are at negative z). They were checked with the Toolbox's IK: every target is
// reachable with full orientation, also 10 cm above it (the approach), and the tables start 15 cm in front of the
// robot so the arms hanging at home (all joints 0) stay clear of them. Cups and cans are Graspable: the robot's
// Grasp Attach (added here) carries them while a gripper is closed on them and drops them when it opens.

using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using RobotMarket.RemoteControl.Unity;

namespace RobotMarket.RemoteControl.Editor
{
    static class TaskWorkcellBuilder
    {
        const string RootName = "TaskWorkcell";
        const string MaterialDir = "Assets/TaskWorkcell";

        struct Prop
        {
            public string name;
            public PrimitiveType shape;
            public Vector3 baseRos;     // centre, base frame (ROS)
            public Vector3 size;        // width (left-right), height, depth (forward) in metres
            public Color color;
            public string target;       // target name, or null
            public Vector3 targetRos;
            public Quaternion targetRosRot;
            public bool graspable;      // picked up by Grasp Attach; falls when released
        }

        static readonly Quaternion LeftDown = new Quaternion(0f, 0f, -0.70711f, 0.70711f);
        static readonly Quaternion RightDown = new Quaternion(0f, 0f, -0.86603f, 0.5f);

        static readonly Prop[] Props =
        {
            new Prop { name = "LeftTable", shape = PrimitiveType.Cube, baseRos = new Vector3(0.45f, -0.55f, -0.115f),
                       size = new Vector3(0.4f, 0.66f, 0.6f), color = new Color(0.55f, 0.42f, 0.3f) },
            new Prop { name = "RightTable", shape = PrimitiveType.Cube, baseRos = new Vector3(0.45f, 0.55f, -0.115f),
                       size = new Vector3(0.4f, 0.66f, 0.6f), color = new Color(0.55f, 0.42f, 0.3f) },
            new Prop { name = "cup_1", shape = PrimitiveType.Cylinder, baseRos = new Vector3(0.25f, -0.45f, -0.505f),
                       size = new Vector3(0.07f, 0.12f, 0.07f), color = new Color(0.85f, 0.2f, 0.2f),
                       target = "cup_1_grasp", targetRos = new Vector3(0.25f, -0.45f, -0.585f), targetRosRot = LeftDown, graspable = true },
            new Prop { name = "cup_2", shape = PrimitiveType.Cylinder, baseRos = new Vector3(0.4f, -0.45f, -0.505f),
                       size = new Vector3(0.07f, 0.12f, 0.07f), color = new Color(0.2f, 0.45f, 0.85f),
                       target = "cup_2_grasp", targetRos = new Vector3(0.4f, -0.45f, -0.585f), targetRosRot = LeftDown, graspable = true },
            new Prop { name = "cup_3", shape = PrimitiveType.Cylinder, baseRos = new Vector3(0.55f, -0.45f, -0.505f),
                       size = new Vector3(0.07f, 0.12f, 0.07f), color = new Color(0.25f, 0.7f, 0.3f),
                       target = "cup_3_grasp", targetRos = new Vector3(0.55f, -0.45f, -0.585f), targetRosRot = LeftDown, graspable = true },
            new Prop { name = "tray", shape = PrimitiveType.Cube, baseRos = new Vector3(0.4f, -0.62f, -0.455f),
                       size = new Vector3(0.18f, 0.02f, 0.3f), color = new Color(0.8f, 0.8f, 0.8f),
                       target = "tray_place", targetRos = new Vector3(0.4f, -0.62f, -0.625f), targetRosRot = LeftDown },
            // cans for grasp_can: no targets - the head camera finds and measures them
            new Prop { name = "can_soda", shape = PrimitiveType.Cylinder, baseRos = new Vector3(0.5f, 0.5f, -0.506f),
                       size = new Vector3(0.066f, 0.122f, 0.066f), color = new Color(0.8f, 0.1f, 0.12f), graspable = true },
            new Prop { name = "can_slim", shape = PrimitiveType.Cylinder, baseRos = new Vector3(0.2f, 0.68f, -0.5125f),
                       size = new Vector3(0.053f, 0.135f, 0.053f), color = new Color(0.25f, 0.4f, 0.85f), graspable = true },
            new Prop { name = "can_wide", shape = PrimitiveType.Cylinder, baseRos = new Vector3(0.2f, -0.68f, -0.495f),
                       size = new Vector3(0.08f, 0.1f, 0.08f), color = new Color(0.95f, 0.8f, 0.15f), graspable = true },
            // a box for grasp_box / grasp_object: 5 cm along x, 3.5 cm across (Unity size: across, height, along)
            new Prop { name = "box_small", shape = PrimitiveType.Cube, baseRos = new Vector3(0.5f, 0.38f, -0.485f),
                       size = new Vector3(0.035f, 0.08f, 0.05f), color = new Color(0.2f, 0.55f, 0.3f), graspable = true },
            new Prop { name = "basket", shape = PrimitiveType.Cube, baseRos = new Vector3(0.35f, 0.62f, -0.495f),
                       size = new Vector3(0.2f, 0.1f, 0.2f), color = new Color(0.75f, 0.6f, 0.25f),
                       target = "basket_place", targetRos = new Vector3(0.35f, 0.62f, -0.685f), targetRosRot = RightDown },
        };

        // ROS (x forward, y left, z up) -> Unity (x right, y up, z forward); same as RemoteControlRobot.FromRos
        static Vector3 FromRos(Vector3 v) => new Vector3(-v.y, v.z, v.x);
        static Quaternion FromRos(Quaternion r) => new Quaternion(r.y, -r.z, -r.x, r.w);

        [MenuItem("LogixPlan/Samples/Build Task Workcell")]
        static void Build()
        {
            var baseLink = FindBaseLink();
            if (baseLink == null)
            {
                EditorUtility.DisplayDialog("Task workcell", "No robot with a 'base' link and an 'L_claw' link found " +
                                            "(select the robot if the scene has several).", "OK");
                return;
            }
            var scene = baseLink.gameObject.scene;
            var old = scene.GetRootGameObjects().FirstOrDefault(g => g.name == RootName);
            if (old != null) Undo.DestroyObjectImmediate(old);

            var root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, "Build task workcell");
            SceneManager_Move(root, scene);

            var up = baseLink.TransformDirection(FromRos(new Vector3(0, 0, -1)));          // robot up: base -z
            var fwd = Vector3.ProjectOnPlane(baseLink.TransformDirection(FromRos(Vector3.right)), up).normalized;
            var upright = Quaternion.LookRotation(fwd, up);

            foreach (var p in Props)
            {
                var go = GameObject.CreatePrimitive(p.shape);
                go.name = p.name;
                go.transform.SetParent(root.transform, false);
                go.transform.SetPositionAndRotation(baseLink.TransformPoint(FromRos(p.baseRos)), upright);
                go.transform.localScale = p.shape == PrimitiveType.Cylinder
                    ? new Vector3(p.size.x, p.size.y / 2f, p.size.z)          // a Unity cylinder is 2 high
                    : p.size;
                // a Unity cylinder comes with a capsule collider (rounded ends): the depth camera would measure a can with
                // a domed top and a too small diameter. A convex mesh collider has the real flat-topped shape.
                if (p.shape == PrimitiveType.Cylinder)
                {
                    var capsule = go.GetComponent<CapsuleCollider>();
                    if (capsule != null) Object.DestroyImmediate(capsule);
                    var mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
                    mc.convex = true;
                }
                // solid, so released objects land on the tables / tray; Grasp Attach makes the robot ignore them
                if (p.graspable)
                {
                    var rb = go.AddComponent<Rigidbody>();
                    rb.mass = 0.2f;
                    rb.interpolation = RigidbodyInterpolation.Interpolate;
                    go.AddComponent<Graspable>();
                }
                go.GetComponent<Renderer>().sharedMaterial = MaterialFor(p.name, p.color);
                if (p.name == "basket") MakeOpenBox(go, MaterialFor(p.name, p.color));

                if (p.target != null)
                {
                    var t = new GameObject(p.target);
                    t.transform.SetParent(go.transform, true);
                    t.transform.SetPositionAndRotation(baseLink.TransformPoint(FromRos(p.targetRos)),
                                                       baseLink.rotation * FromRos(p.targetRosRot));
                    t.transform.localScale = new Vector3(1f / go.transform.localScale.x, 1f / go.transform.localScale.y,
                                                         1f / go.transform.localScale.z);   // keep the target unscaled
                    t.AddComponent<RemoteControlTarget>().size = 0.08f;
                }
            }
            // the robot picks objects up with Grasp Attach, and ignores collisions with the whole workcell
            var robot = baseLink.GetComponentInParent<RemoteControlRobot>();
            if (robot != null)
            {
                var grasp = robot.GetComponent<GraspAttach>();
                if (grasp == null) grasp = Undo.AddComponent<GraspAttach>(robot.gameObject);
                Undo.RecordObject(grasp, "Build task workcell");
                grasp.ignoreCollisionsWith.RemoveAll(t => t == null);
                grasp.grabDistance = 0.02f;                  // older components kept 5 cm: too far, re-grabs released objects
                grasp.ignoreCollisionsWith.Add(root.transform);
                EditorUtility.SetDirty(grasp);
                if (robot.GetComponentInChildren<RobotCamera>(true) == null) AddHeadCamera(robot.transform);
                // wheels (revolute joints named wheel_L / wheel_R …): the robot's mobile base lets the toolbox drive it,
                // e.g. closer to an object no arm reaches; it finds the wheels by name
                var wheels = robot.GetComponentsInChildren<ArticulationBody>(true).Count(b =>
                    b.jointType == ArticulationJointType.RevoluteJoint && b.name.ToLowerInvariant().Contains("wheel"));
                if (wheels >= 2 && !robot.mobileBase.drive)
                {
                    Undo.RecordObject(robot, "Build task workcell");
                    robot.mobileBase.drive = true;
                    robot.mobileBase.FindParts(robot);
                    EditorUtility.SetDirty(robot);
                    Debug.Log($"[TaskWorkcell] switched on the mobile base of '{robot.name}' ({wheels} wheel joints)", robot);
                }
            }
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = root;
            Debug.Log($"[TaskWorkcell] built under '{RootName}' next to '{baseLink.root.name}': tables, cup_1..3, tray, " +
                      "basket with targets *_grasp / *_place, cans can_soda / can_slim / can_wide, box_small. Save the scene to keep it.", root);
        }

        // The head camera of robot_0625_ros2: the oval head on top of the lift body. From the body mesh (lift link frame,
        // URDF: x = world down, z = forward): front face centre 23.3 cm above the link origin, 7.1 cm forward. Tilted 78°
        // down with a D435-like 424 x 240 depth image (70° vertical) it sees both side tables.
        static readonly Vector3 HeadCameraRos = new Vector3(-0.233f, 0f, 0.075f);
        const float HeadCameraTiltDown = 78f;

        [MenuItem("LogixPlan/Samples/Add Head Camera")]
        static void AddHeadCameraMenu()
        {
            var baseLink = FindBaseLink();
            var robot = baseLink != null ? baseLink.GetComponentInParent<RemoteControlRobot>() : null;
            if (robot == null || AddHeadCamera(robot.transform) == null)
                EditorUtility.DisplayDialog("Head camera", "No robot with a 'lift' (or 'body') link found.", "OK");
        }

        static RobotCamera AddHeadCamera(Transform robot)
        {
            var carrier = robot.GetComponentsInChildren<ArticulationBody>(true)
                .FirstOrDefault(b => b.name == "lift") ?? robot.GetComponentsInChildren<ArticulationBody>(true)
                .FirstOrDefault(b => b.name == "body");
            if (carrier == null) return null;
            var existing = carrier.transform.Find("head_camera");
            var go = existing != null ? existing.gameObject : new GameObject("head_camera");
            if (existing == null) Undo.RegisterCreatedObjectUndo(go, "Add head camera");
            Undo.RecordObject(go.transform, "Add head camera");
            go.transform.SetParent(carrier.transform, false);
            go.transform.localPosition = FromRos(HeadCameraRos);
            go.transform.localRotation = Quaternion.Euler(-(90f - HeadCameraTiltDown), 0f, 0f);
            var cam = go.GetComponent<RobotCamera>();
            if (cam == null) cam = Undo.AddComponent<RobotCamera>(go);
            cam.cameraName = "head";
            cam.width = 424;
            cam.height = 240;
            cam.verticalFov = 70f;
            cam.maxRange = 3f;
            EditorUtility.SetDirty(cam);
            EditorSceneManager.MarkSceneDirty(go.scene);
            Selection.activeGameObject = go;
            Debug.Log($"[TaskWorkcell] head camera on '{carrier.name}': 424 x 240, 70° vertical, {HeadCameraTiltDown}° down", go);
            return cam;
        }

        // A container: bottom and four thin walls instead of a solid block, so a released object drops inside (a solid box
        // would hold it embedded, and physics would shoot it out). Children work in the box's unit space (it is scaled).
        static void MakeOpenBox(GameObject box, Material mat)
        {
            Object.DestroyImmediate(box.GetComponent<MeshRenderer>());
            Object.DestroyImmediate(box.GetComponent<MeshFilter>());
            Object.DestroyImmediate(box.GetComponent<Collider>());
            var s = box.transform.localScale;
            float t = 0.008f;                                   // wall thickness (m)
            var parts = new (string name, Vector3 pos, Vector3 scale)[]
            {
                ("bottom", new Vector3(0f, -0.5f + t / s.y / 2f, 0f), new Vector3(1f, t / s.y, 1f)),
                ("wall_left", new Vector3(-0.5f + t / s.x / 2f, 0f, 0f), new Vector3(t / s.x, 1f, 1f)),
                ("wall_right", new Vector3(0.5f - t / s.x / 2f, 0f, 0f), new Vector3(t / s.x, 1f, 1f)),
                ("wall_back", new Vector3(0f, 0f, -0.5f + t / s.z / 2f), new Vector3(1f, 1f, t / s.z)),
                ("wall_front", new Vector3(0f, 0f, 0.5f - t / s.z / 2f), new Vector3(1f, 1f, t / s.z)),
            };
            foreach (var (name, pos, scale) in parts)
            {
                var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
                part.name = name;
                part.transform.SetParent(box.transform, false);
                part.transform.localPosition = pos;
                part.transform.localScale = scale;
                // the boxes are the physics; the woven basket below is the look
                Object.DestroyImmediate(part.GetComponent<MeshRenderer>());
                Object.DestroyImmediate(part.GetComponent<MeshFilter>());
            }
            WickerBasket.AddVisual(box.transform, s);
        }

        static void SceneManager_Move(GameObject go, UnityEngine.SceneManagement.Scene scene) =>
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);

        static Transform FindBaseLink()
        {
            var robots = Selection.activeTransform != null
                ? Selection.activeTransform.GetComponentsInParent<RemoteControlRobot>(true)
                    .Concat(Selection.activeTransform.GetComponentsInChildren<RemoteControlRobot>(true)).ToArray()
                : new RemoteControlRobot[0];
            if (robots.Length == 0) robots = Object.FindObjectsByType<RemoteControlRobot>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var r in robots)
            {
                var links = r.GetComponentsInChildren<ArticulationBody>(true);
                var b = links.FirstOrDefault(l => l.name == "base");
                if (b != null && links.Any(l => l.name == "L_claw")) return b.transform;
            }
            return null;
        }

        static Material MaterialFor(string name, Color color)
        {
            if (!AssetDatabase.IsValidFolder(MaterialDir)) AssetDatabase.CreateFolder("Assets", "TaskWorkcell");
            var path = $"{MaterialDir}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.color = color;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
