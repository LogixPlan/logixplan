// Collision geometry for `describe {"geometry": true}`, so a controller can plan collision-free motion:
//  - links:     every robot link's colliders, in that link's frame (objects the robot holds count as part of the hand)
//  - obstacles: the solid colliders of the loaded scenes that are not part of this robot, in the root link's frame
//  - objects:   the same colliders grouped into the scene's objects (a basket = its floor and walls), each with its
//               name, class label, oriented box, shape, colour, graspable and parts - exact object positions for the
//               controller's skills (other simulators report the same, see PROTOCOL.md)
// ROS convention (x forward, y left, z up, metres). Shapes: box (pose, size), sphere (center, radius),
// capsule (a, b, radius), points (convex mesh vertices, a few dozen; the controller wraps them).

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    public static class CollisionDescriber
    {
        const int MaxPoints = 64;
        const int MaxObstacles = 500;

        static readonly System.Text.RegularExpressions.Regex TapeName =
            new System.Text.RegularExpressions.Regex(@"^tape[_ ]?\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static JArray Arr(Vector3 v) => new JArray(R(v.x), R(v.y), R(v.z));
        static JArray Arr(Quaternion q) => new JArray(R(q.x), R(q.y), R(q.z), R(q.w));
        static double R(double x) => Math.Round(x, 5);

        // position / rotation of world-space things relative to `frame`, in ROS axes
        static Vector3 Rel(Transform frame, Vector3 world) =>
            ArticulationDescriber.ToRos(Quaternion.Inverse(frame.rotation) * (world - frame.position));
        static Quaternion Rel(Transform frame, Quaternion world) =>
            ArticulationDescriber.ToRos(Quaternion.Inverse(frame.rotation) * world);

        // Unity box size (x right, y up, z forward) -> ROS order (x forward, y left, z up)
        static Vector3 RosSize(Vector3 s) => new Vector3(Mathf.Abs(s.z), Mathf.Abs(s.x), Mathf.Abs(s.y));

        static Vector3 Mul(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);

        static JObject Box(Transform frame, Vector3 worldCenter, Quaternion worldRot, Vector3 sizeUnity) => new JObject
        {
            ["type"] = "box",
            ["pose"] = new JObject { ["position"] = Arr(Rel(frame, worldCenter)), ["orientation"] = Arr(Rel(frame, worldRot)) },
            ["size"] = Arr(RosSize(sizeUnity)),
        };

        /// <summary>One collider as a shape relative to `frame`; `meshPoints`: convex meshes as points (robot
        /// links, where tight shapes matter) or as their bounding box (obstacles).</summary>
        public static JObject Shape(Collider c, Transform frame, bool meshPoints)
        {
            var t = c.transform;
            var scale = t.lossyScale;
            switch (c)
            {
                case BoxCollider b:
                    return Box(frame, t.TransformPoint(b.center), t.rotation, Mul(b.size, scale));
                case SphereCollider s:
                    return new JObject
                    {
                        ["type"] = "sphere",
                        ["center"] = Arr(Rel(frame, t.TransformPoint(s.center))),
                        ["radius"] = R(s.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))),
                    };
                case CapsuleCollider k:
                {
                    var axis = k.direction == 0 ? Vector3.right : k.direction == 1 ? Vector3.up : Vector3.forward;
                    float axisScale = Mathf.Abs(k.direction == 0 ? scale.x : k.direction == 1 ? scale.y : scale.z);
                    float radScale = k.direction == 0 ? Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))
                                   : k.direction == 1 ? Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z))
                                   : Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
                    float r = k.radius * radScale;
                    float half = Mathf.Max(0f, k.height * axisScale / 2f - r);
                    var center = t.TransformPoint(k.center);
                    var dir = (t.rotation * axis).normalized * half;
                    return new JObject
                    {
                        ["type"] = "capsule",
                        ["a"] = Arr(Rel(frame, center - dir)),
                        ["b"] = Arr(Rel(frame, center + dir)),
                        ["radius"] = R(r),
                    };
                }
                case MeshCollider m when m.sharedMesh != null:
                {
                    var mesh = m.sharedMesh;
                    if (meshPoints)
                    {
                        var pts = MeshPoints(mesh, t, frame);
                        if (pts != null) return new JObject { ["type"] = "points", ["points"] = pts };
                    }
                    var mb = mesh.bounds;
                    return Box(frame, t.TransformPoint(mb.center), t.rotation, Mul(mb.size, scale));
                }
                default:   // terrain, wheel …: the world-space bounds
                    var wb = c.bounds;
                    return Box(frame, wb.center, Quaternion.identity, wb.size);
            }
        }

        /// <summary>A mesh as a few dozen of its vertices plus its extreme vertices in 26 directions (so faces a
        /// stride would skip - a finger's inner face - are kept), relative to `frame`. Null if not readable.</summary>
        static JArray MeshPoints(Mesh mesh, Transform t, Transform frame)
        {
            Vector3[] v;
            try { v = mesh.vertices; }                  // needs a readable mesh (always in the Editor)
            catch (Exception) { return null; }
            if (v == null || v.Length == 0) return null;
            var pts = new JArray();
            int step = Math.Max(1, v.Length / MaxPoints);
            for (int i = 0; i < v.Length; i += step) pts.Add(Arr(Rel(frame, t.TransformPoint(v[i]))));
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        var dir = new Vector3(dx, dy, dz);
                        int best = 0;
                        float bestDot = float.MinValue;
                        for (int i = 0; i < v.Length; i++)
                        {
                            float d = Vector3.Dot(v[i], dir);
                            if (d > bestDot) { bestDot = d; best = i; }
                        }
                        pts.Add(Arr(Rel(frame, t.TransformPoint(v[best]))));
                    }
            return pts;
        }

        const int MaxMeshVertices = 80000;

        /// <summary>The meshes of the robot's links, for a controller that checks collisions on the real surfaces: with `link` null a
        /// summary {link: {meshes, triangles, source}}; with a link (an articulation body's name) its triangles - the collision
        /// meshes (MeshColliders), else the visual meshes - in that link's frame, ROS axes: {"link", "source", "vertices": [x, y, z,
        /// ...] (m, 0.1 mm), "triangles": [i, j, k, ...]}. Null if the link is not found.</summary>
        public static JObject LinkMeshes(ArticulationBody root, string link)
        {
            var summary = new JObject();
            foreach (var body in root.GetComponentsInChildren<ArticulationBody>(true))
            {
                if (link != null && body.name != link) continue;
                var meshes = new List<(Mesh mesh, Transform t)>();
                string source = "collider";
                foreach (var c in body.GetComponentsInChildren<MeshCollider>(true))
                    if (c.attachedArticulationBody == body && c.enabled && !c.isTrigger && c.sharedMesh != null)
                        meshes.Add((c.sharedMesh, c.transform));
                if (meshes.Count == 0)
                {
                    source = "visual";
                    foreach (var mf in body.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh == null || mf.GetComponentInParent<ArticulationBody>() != body) continue;
                        var r = mf.GetComponent<Renderer>();
                        if (r != null && r.enabled) meshes.Add((mf.sharedMesh, mf.transform));
                    }
                }
                if (link == null)
                {
                    int tris = 0;
                    foreach (var (m, _) in meshes) tris += (int)(m.GetIndexCount(0) / 3);
                    summary[body.name] = new JObject { ["meshes"] = meshes.Count, ["triangles"] = tris, ["source"] = source };
                    continue;
                }
                var vertices = new JArray();
                var triangles = new JArray();
                int offset = 0;
                foreach (var (mesh, t) in meshes)
                {
                    Vector3[] v;
                    int[] idx;
                    try { v = mesh.vertices; idx = mesh.triangles; }          // needs a readable mesh (always in the Editor)
                    catch (Exception) { continue; }
                    if (v == null || idx == null || offset + v.Length > MaxMeshVertices) continue;
                    foreach (var p in v)
                    {
                        var q = Rel(body.transform, t.TransformPoint(p));
                        vertices.Add(R4(q.x)); vertices.Add(R4(q.y)); vertices.Add(R4(q.z));
                    }
                    foreach (var i in idx) triangles.Add(i + offset);
                    offset += v.Length;
                }
                return new JObject { ["link"] = body.name, ["source"] = source, ["vertices"] = vertices, ["triangles"] = triangles };
            }
            return link == null ? summary : null;
        }

        static double R4(double x) => Math.Round(x, 4);

        /// <summary>The meshes of scene obstacles (the collision report's obstacles are boxes for a mesh collider), by the names the
        /// report gives them (the collider's path): {name: [{"vertices": [x, y, z, ...], "triangles": [...]}]} in the robot's root frame,
        /// ROS axes, for the names that are mesh colliders (the others are the primitives the report already has).</summary>
        public static JObject ObstacleMeshes(ArticulationBody root, IEnumerable<string> names)
        {
            var want = new HashSet<string>(names);
            var found = new JObject();
            int budget = MaxMeshVertices * 4;
            foreach (var c in UnityEngine.Object.FindObjectsByType<MeshCollider>(FindObjectsSortMode.None))
            {
                if (budget <= 0) break;
                if (!c.enabled || c.isTrigger || c.sharedMesh == null || !c.gameObject.activeInHierarchy) continue;
                var name = PathOf(c.transform);
                if (!want.Contains(name) || c.GetComponentInParent<ArticulationBody>() == root) continue;
                Vector3[] v;
                int[] idx;
                try { v = c.sharedMesh.vertices; idx = c.sharedMesh.triangles; }
                catch (Exception) { continue; }
                if (v == null || idx == null || v.Length > MaxMeshVertices) continue;
                var vertices = new JArray();
                foreach (var p in v)
                {
                    var q = Rel(root.transform, c.transform.TransformPoint(p));
                    vertices.Add(R4(q.x)); vertices.Add(R4(q.y)); vertices.Add(R4(q.z));
                }
                var triangles = new JArray();
                foreach (var i in idx) triangles.Add(i);
                if (!(found[name] is JArray list)) found[name] = list = new JArray();
                list.Add(new JObject { ["vertices"] = vertices, ["triangles"] = triangles });
                budget -= v.Length;
            }
            return found;
        }

        static string PathOf(Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;

        public static JObject Describe(ArticulationBody root, GraspAttach grasp)
        {
            var links = new JObject();
            var own = new HashSet<Collider>();
            foreach (var body in root.GetComponentsInChildren<ArticulationBody>(true))
            {
                var shapes = new JArray();
                foreach (var c in body.GetComponentsInChildren<Collider>(true))
                {
                    if (c.attachedArticulationBody != body) continue;    // belongs to a child link
                    own.Add(c);
                    if (!c.enabled || c.isTrigger) continue;
                    shapes.Add(Shape(c, body.transform, true));
                }
                if (shapes.Count == 0)
                {
                    // no colliders (URDFs often give fingers and grippers visuals only): the visual meshes stand in,
                    // so the controller still knows the link's shape (gripper size, collision checking)
                    foreach (var mf in body.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh == null || mf.GetComponentInParent<ArticulationBody>() != body) continue;
                        var r = mf.GetComponent<Renderer>();
                        if (r == null || !r.enabled) continue;
                        var pts = MeshPoints(mf.sharedMesh, mf.transform, body.transform);
                        if (pts != null) shapes.Add(new JObject { ["type"] = "points", ["points"] = pts, ["visual"] = true });
                    }
                }
                links[body.name] = shapes;
            }

            // held objects move with the hand: part of the hand's geometry, not obstacles
            var held = new HashSet<Collider>();
            var heldList = new JArray();     // what each hand holds: the controller then adds nothing itself
            if (grasp != null)
                foreach (var (hand, obj) in grasp.Held)
                {
                    heldList.Add(new JObject { ["hand"] = hand.name, ["name"] = PathOf(obj.transform) });
                    var shapes = links[hand.name] as JArray ?? new JArray();
                    foreach (var c in obj.GetComponentsInChildren<Collider>(true))
                    {
                        held.Add(c);
                        if (c.enabled && !c.isTrigger) shapes.Add(Shape(c, hand, true));
                    }
                    links[hand.name] = shapes;
                }

            // what a suction cup holds is part of the hand that carries the cup (the hand holding the suction tool, or
            // the link the cup is mounted on)
            foreach (var cup in SuctionCup.All)
            {
                if (cup == null || cup.Attached == null) continue;
                Transform hand = null;
                if (grasp != null)
                    foreach (var (h, obj) in grasp.Held)
                        if (cup.transform.IsChildOf(obj.transform)) hand = h;
                if (hand == null)
                {
                    var link = cup.GetComponentInParent<ArticulationBody>();
                    if (link != null && link.transform.IsChildOf(root.transform)) hand = link.transform;
                }
                if (hand == null) continue;
                heldList.Add(new JObject { ["hand"] = hand.name, ["name"] = PathOf(cup.Attached), ["by"] = "suction" });
                var shapes = links[hand.name] as JArray ?? new JArray();
                foreach (var c in cup.Attached.GetComponentsInChildren<Collider>(true))
                {
                    held.Add(c);
                    if (c.enabled && !c.isTrigger) shapes.Add(Shape(c, hand, true));
                }
                links[hand.name] = shapes;
            }

            // what is fixed to a link of the robot (attach_object: a roof piece on a welder's flange) is carried by it
            foreach (var att in UnityEngine.Object.FindObjectsByType<SceneAttachment>(FindObjectsSortMode.None))
            {
                if (att == null || att.Link == null || !att.Link.IsChildOf(root.transform)) continue;
                var hand = att.Link;
                heldList.Add(new JObject { ["hand"] = hand.name, ["name"] = PathOf(att.transform), ["by"] = "attach" });
                var shapes = links[hand.name] as JArray ?? new JArray();
                foreach (var c in att.GetComponentsInChildren<Collider>(true))
                {
                    held.Add(c);
                    if (c.enabled && !c.isTrigger) shapes.Add(Shape(c, hand, true));
                }
                links[hand.name] = shapes;
            }

            var obstacles = new JArray();
            var groups = new Dictionary<Transform, List<Collider>>();
            foreach (var c in UnityEngine.Object.FindObjectsByType<Collider>(FindObjectsSortMode.None))
            {
                if (obstacles.Count >= MaxObstacles) break;
                if (!c.enabled || c.isTrigger || own.Contains(c) || held.Contains(c)) continue;
                if (!c.gameObject.activeInHierarchy) continue;
                var shape = Shape(c, root.transform, false);
                shape["name"] = PathOf(c.transform);
                if (c.GetComponentInParent<Graspable>() != null) shape["graspable"] = true;
                obstacles.Add(shape);
                var owner = ObjectRoot(c.transform);
                if (!groups.TryGetValue(owner, out var list)) groups[owner] = list = new List<Collider>();
                list.Add(c);
            }
            var objects = new JArray();
            foreach (var kv in groups)
            {
                if (objects.Count >= MaxObjects) break;
                objects.Add(DescribeObject(kv.Key, kv.Value, root.transform));
            }
            return new JObject { ["frame"] = root.name, ["links"] = links, ["obstacles"] = obstacles, ["held"] = heldList,
                                 ["objects"] = objects };
        }

        const int MaxObjects = 200;

        /// <summary>The scene object a collider belongs to: the owner of its Rigidbody or Graspable, else the topmost
        /// ancestor that is still part of the same thing (has a renderer or a collider) - a basket for its walls.</summary>
        static Transform ObjectRoot(Transform t)
        {
            var rb = t.GetComponentInParent<Rigidbody>();
            if (rb != null) return rb.transform;
            var g = t.GetComponentInParent<Graspable>();
            if (g != null) return g.transform;
            var cur = t;
            while (cur.parent != null && (cur.parent.GetComponent<Renderer>() != null || cur.parent.GetComponent<Collider>() != null))
                cur = cur.parent;
            return cur;
        }

        /// <summary>World-space corners of a collider's shape (exact for boxes and meshes, its bounds otherwise).</summary>
        static IEnumerable<Vector3> Corners(Collider c)
        {
            Vector3 center, size;
            Transform t = c.transform;
            switch (c)
            {
                case BoxCollider b: center = b.center; size = b.size; break;
                case MeshCollider m when m.sharedMesh != null: center = m.sharedMesh.bounds.center; size = m.sharedMesh.bounds.size; break;
                default:
                    var wb = c.bounds;
                    for (int i = 0; i < 8; i++)
                        yield return wb.center + Vector3.Scale(wb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    yield break;
            }
            for (int i = 0; i < 8; i++)
                yield return t.TransformPoint(center + Vector3.Scale(size / 2f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
        }

        static string ShapeOf(List<Collider> cs)
        {
            if (cs.Count > 1) return "composite";
            var c = cs[0];
            if (c is SphereCollider) return "sphere";
            if (c is CapsuleCollider) return "cylinder";
            if (c is BoxCollider) return "box";
            if (c is MeshCollider m && m.sharedMesh != null && m.sharedMesh.name.ToLowerInvariant().Contains("cylinder")) return "cylinder";
            return "mesh";
        }

        /// <summary>Name without its number: cup_1 → cup, Cube (2) → cube.</summary>
        static string LabelOf(string name)
        {
            var n = System.Text.RegularExpressions.Regex.Replace(name, @"[\s_\-]*(\(\d+\)|\d+)$", "");
            return (n.Length > 0 ? n : name).ToLowerInvariant();
        }

        static JObject DescribeObject(Transform obj, List<Collider> colliders, Transform frame)
        {
            // an oriented box in the object's own rotation around all its colliders
            var inv = Quaternion.Inverse(obj.rotation);
            Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
            foreach (var c in colliders)
                foreach (var w in Corners(c))
                {
                    var l = inv * (w - obj.position);
                    lo = Vector3.Min(lo, l);
                    hi = Vector3.Max(hi, l);
                }
            var center = obj.position + obj.rotation * ((lo + hi) / 2f);
            var parts = new JArray();
            foreach (var c in colliders) parts.Add(Shape(c, frame, false));
            var doc = new JObject
            {
                ["name"] = obj.name,
                ["path"] = PathOf(obj),
                ["label"] = LabelOf(obj.name),
                ["pose"] = new JObject { ["position"] = Arr(Rel(frame, center)), ["orientation"] = Arr(Rel(frame, obj.rotation)) },
                ["size"] = Arr(RosSize(hi - lo)),
                ["shape"] = ShapeOf(colliders),
                ["graspable"] = obj.GetComponentInParent<Graspable>() != null,
                ["parts"] = parts,
            };
            // tape strips on it (Tape_0, Tape_1 … - often without a collider): where a cutter cuts it open
            var tape = new JArray();
            foreach (var t in obj.GetComponentsInChildren<Transform>(true))
            {
                if (!TapeName.IsMatch(t.name) || !t.gameObject.activeInHierarchy) continue;
                var mf = t.GetComponent<MeshFilter>();
                var b = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds : new Bounds(Vector3.zero, Vector3.zero);
                tape.Add(new JObject
                {
                    ["name"] = t.name,
                    ["pose"] = new JObject { ["position"] = Arr(Rel(frame, t.TransformPoint(b.center))),
                                             ["orientation"] = Arr(Rel(frame, t.rotation)) },
                    ["size"] = Arr(RosSize(Vector3.Scale(b.size, t.lossyScale))),
                });
            }
            if (tape.Count > 0) doc["tape"] = tape;
            var r = obj.GetComponentInChildren<Renderer>();
            if (r != null && r.sharedMaterial != null)
            {
                var m = r.sharedMaterial;
                var col = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.HasProperty("_Color") ? m.color : Color.gray;
                doc["rgb"] = new JArray((int)(col.r * 255), (int)(col.g * 255), (int)(col.b * 255));
            }
            return doc;
        }
    }
}
