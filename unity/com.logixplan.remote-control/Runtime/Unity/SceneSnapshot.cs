// Snapshots of a running scene for the Toolbox (the `scene` requests "snapshot", "restore", "release_all",
// "attach", PROTOCOL.md): where every object is that a robot may move (objects with a collider, a Rigidbody or a
// Graspable that are not part of a robot), whether it is active, the state of the tape strips (cut or not), and what
// each gripper and suction cup holds - so a simulation can be put back to that moment, also after Play was stopped
// and started again. The robots themselves (root pose, joints) are put back by the Toolbox.
//
// The format is the protocol's, not Unity's, so the same snapshot works with other simulators (Isaac Sim …):
// positions and orientations in the ROS world frame (x forward, y left, z up; quaternions x y z w), objects by
// their path, held objects by the hand link's name and the suction device's name.

using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RobotMarket.RemoteControl.Unity
{
    public static class SceneSnapshot
    {
        public static string PathOf(Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;

        // ROS world frame in the snapshot (as everywhere in the protocol), Unity's inside
        static JArray Arr(Vector3 v) { var r = ArticulationDescriber.ToRos(v); return new JArray(r.x, r.y, r.z); }
        static JArray Arr(Quaternion q) { var r = ArticulationDescriber.ToRos(q); return new JArray(r.x, r.y, r.z, r.w); }
        static Vector3 V3(JToken a) => new Vector3(-a[1].Value<float>(), a[2].Value<float>(), a[0].Value<float>());
        static Quaternion Q(JToken a) => new Quaternion(a[1].Value<float>(), -a[2].Value<float>(), -a[0].Value<float>(),
                                                        a[3].Value<float>());

        /// <summary>Part of a robot (an articulation): the robot is not a scene object here.</summary>
        static bool OfRobot(Transform t) => t.GetComponentInParent<ArticulationBody>(true) != null;

        static bool Movable(Transform t) =>
            t.GetComponent<Collider>() != null || t.GetComponent<Rigidbody>() != null || t.GetComponent<Graspable>() != null;

        /// <summary>The scene's movable objects, tape strips, cuts and what is held, now.</summary>
        public static JObject Capture(Scene scene)
        {
            var objects = new JArray();
            var tape = new JArray();
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (OfRobot(t)) continue;
                    if (CutterBlade.IsTapeName(t.name))
                        tape.Add(new JObject
                        {
                            ["path"] = PathOf(t), ["active"] = t.gameObject.activeSelf,
                            ["visible"] = t.GetComponentsInChildren<Renderer>(true).Any(r => r.enabled),
                        });
                    if (!Movable(t)) continue;
                    objects.Add(new JObject
                    {
                        ["path"] = PathOf(t), ["p"] = Arr(t.position), ["r"] = Arr(t.rotation),
                        ["active"] = t.gameObject.activeSelf,
                    });
                }
            var cuts = new JObject();
            foreach (var kv in CutterBlade.Progress()) cuts[PathOf(kv.Key)] = kv.Value;
            var grips = new JArray();
            foreach (var ga in Object.FindObjectsByType<GraspAttach>(FindObjectsSortMode.None))
                foreach (var (hand, obj) in ga.Held)
                    grips.Add(new JObject { ["hand"] = hand.name, ["object"] = PathOf(obj.transform) });
            var cups = new JArray();
            foreach (var cup in SuctionCup.All.Where(c => c != null && c.On && c.Attached != null))
                cups.Add(new JObject { ["cup"] = cup.name, ["object"] = PathOf(cup.Attached) });
            return new JObject
            {
                ["scene"] = scene.name, ["objects"] = objects, ["tape"] = tape, ["cuts"] = cuts,
                ["held"] = new JObject { ["grippers"] = grips, ["suction"] = cups },
            };
        }

        static Dictionary<string, Transform> Index(Scene scene)
        {
            var map = new Dictionary<string, Transform>();
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    map[PathOf(t)] = t;
            return map;
        }

        /// <summary>Let go of everything: grippers release, suction cups switch off.</summary>
        public static int ReleaseAll()
        {
            int n = 0;
            foreach (var ga in Object.FindObjectsByType<GraspAttach>(FindObjectsSortMode.None)) n += ga.ReleaseAll();
            foreach (var cup in SuctionCup.All.Where(c => c != null && c.On)) { cup.Set(false); n++; }
            return n;
        }

        /// <summary>Objects, tape and cuts as captured (not what is held: Attach, after the robots are back).
        /// Returns what could not be found.</summary>
        public static JArray Restore(Scene scene, JObject state)
        {
            var map = Index(scene);
            var missing = new JArray();
            foreach (var o in state["objects"] as JArray ?? new JArray())
            {
                var path = o["path"]?.Value<string>() ?? "";
                if (!map.TryGetValue(path, out var t)) { missing.Add(path); continue; }
                bool active = o["active"]?.Value<bool>() ?? true;
                if (t.gameObject.activeSelf != active) t.gameObject.SetActive(active);
                var p = V3(o["p"]);
                var r = Q(o["r"]);
                var rb = t.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.position = p;
                    rb.rotation = r;
                    if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
                }
                t.SetPositionAndRotation(p, r);
            }
            foreach (var s in state["tape"] as JArray ?? new JArray())
            {
                if (!map.TryGetValue(s["path"]?.Value<string>() ?? "", out var t)) continue;
                bool active = s["active"]?.Value<bool>() ?? true;
                if (t.gameObject.activeSelf != active) t.gameObject.SetActive(active);
                bool visible = s["visible"]?.Value<bool>() ?? true;
                foreach (var rend in t.GetComponentsInChildren<Renderer>(true)) rend.enabled = visible;
            }
            var cuts = state["cuts"] as JObject ?? new JObject();
            var owners = new HashSet<Transform>(CutterBlade.Progress().Keys);
            foreach (var kv in cuts)
                if (map.TryGetValue(kv.Key, out var owner)) { CutterBlade.SetProgress(owner, kv.Value.Value<float>()); owners.Remove(owner); }
            foreach (var owner in owners) CutterBlade.SetProgress(owner, 0f);     // cut since: not cut then
            Physics.SyncTransforms();
            return missing;
        }

        /// <summary>Hold again what was held (the robots back where they were): grippers take their objects where
        /// they are now, suction cups switch on. Returns what could not be attached.</summary>
        public static JArray Attach(Scene scene, JObject held)
        {
            var map = Index(scene);
            var failed = new JArray();
            var attachers = Object.FindObjectsByType<GraspAttach>(FindObjectsSortMode.None);
            foreach (var g in held?["grippers"] as JArray ?? new JArray())
            {
                var hand = g["hand"]?.Value<string>() ?? "";
                var path = g["object"]?.Value<string>() ?? "";
                var obj = map.TryGetValue(path, out var t) ? t.GetComponent<Graspable>() : null;
                if (obj == null || !attachers.Any(a => a.Attach(hand, obj))) failed.Add($"{hand}: {path}");
            }
            foreach (var c in held?["suction"] as JArray ?? new JArray())
            {
                var cupPath = c["cup"]?.Value<string>() ?? "";
                var cup = SuctionCup.All.FirstOrDefault(x => x != null && x.Answers(cupPath));
                if (cup == null) { failed.Add(cupPath); continue; }
                var state = cup.Set(true);
                if (string.IsNullOrEmpty(state["attached"]?.Value<string>())) failed.Add($"{cupPath}: {c["object"]}");
            }
            return failed;
        }
    }
}
