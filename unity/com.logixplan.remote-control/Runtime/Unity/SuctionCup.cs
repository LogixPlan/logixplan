// A suction cup: on a tool's cup (a suction tool the robot picks up), or on a robot's flange. The controller switches
// it on and off (protocol `io`, by this object's name or the name of an object above it, e.g. the tool's). Switched
// on, the object whose surface is within `reach` of the cup's face is attached and moves rigidly with the cup (like
// Grasp Attach: repeatable, no slipping); switched off, it is let go (and falls, if it has a Rigidbody).
//
// What is attached is the whole object, not just the collider touched: the nearest Graspable or Rigidbody above
// that collider, else the nearest object above it that carries a script of its own (a carton with its flaps), else
// the object its colliders form (as the collision describer groups them). While attached it is part of the hand
// that holds the tool, for collision checking ("held" in the collision document).

using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [AddComponentMenu("LogixPlan/Suction Cup")]
    [DefaultExecutionOrder(120)]                 // after Grasp Attach has moved the tool this step
    public sealed class SuctionCup : MonoBehaviour
    {
        static readonly List<SuctionCup> _all = new List<SuctionCup>();
        public static IReadOnlyList<SuctionCup> All => _all;

        [Tooltip("An object is taken when its surface is at most this far from the cup's face (m)")]
        [Min(0f)] public float reach = 0.01f;
        public bool logSuction = true;

        [Tooltip("The frame at the cup's face (a TcpLink below it, found by name when empty). Empty and none found: the " +
                 "lowest point of the cup's renderers along its own down axis")]
        public Transform faceFrame;

        public bool On { get; private set; }
        /// <summary>The object held by suction now (null if none).</summary>
        public Transform Attached { get; private set; }

        Vector3 _localPos;
        Quaternion _localRot;
        Rigidbody _body;
        bool _wasKinematic;
        readonly List<(Collider, Collider)> _ignored = new List<(Collider, Collider)>();

        void OnEnable() { if (!_all.Contains(this)) _all.Add(this); }
        void OnDisable() { Release(); _all.Remove(this); }

        /// <summary>The middle of the cup's face: its lowest point along its own down (-up) axis.</summary>
        public Vector3 Face()
        {
            if (faceFrame == null)
                foreach (var t in GetComponentsInChildren<Transform>(true))
                    if (t != transform && t.name.IndexOf("tcp", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        faceFrame = t;
                        break;
                    }
            if (faceFrame != null) return faceFrame.position;
            var rs = GetComponentsInChildren<Renderer>();
            Bounds b;
            if (rs.Length > 0)
            {
                b = rs[0].bounds;
                foreach (var r in rs) b.Encapsulate(r.bounds);
            }
            else
            {
                var cs = GetComponentsInChildren<Collider>();
                if (cs.Length == 0) return transform.position;
                b = cs[0].bounds;
                foreach (var c in cs) b.Encapsulate(c.bounds);
            }
            var down = -transform.up;
            float ext = Mathf.Abs(down.x) * b.extents.x + Mathf.Abs(down.y) * b.extents.y + Mathf.Abs(down.z) * b.extents.z;
            return b.center + down * ext;
        }

        /// <summary>Whether `name` names this cup: its own name or the name of an object above it.</summary>
        public bool Answers(string name)
        {
            // a name (this cup's or an object's above it: its tool), or the end of a path to one of them -
            // "ToolStand_1/Tool_Suction" tells apart two tools of one name on two stands
            var parts = (name ?? "").Trim().Trim('/').Split('/');
            if (parts.Length == 0 || parts[0].Length == 0) return false;
            for (var t = transform; t != null; t = t.parent)
            {
                var p = t;
                var k = parts.Length - 1;
                while (p != null && k >= 0 && string.Equals(p.name, parts[k], System.StringComparison.OrdinalIgnoreCase))
                {
                    p = p.parent;
                    k--;
                }
                if (k < 0) return true;
            }
            return false;
        }

        /// <summary>Switch on (take what is under the cup) or off (let go). Returns the state as JSON.</summary>
        public JObject Set(bool on)
        {
            if (!on) Release();
            else if (!On || Attached == null) Grab();
            On = on;
            return State();
        }

        public JObject State() => new JObject
        {
            ["name"] = name, ["kind"] = "suction", ["on"] = On,
            ["attached"] = Attached != null ? PathOf(Attached) : "",
        };

        void Grab()
        {
            var face = Face();
            Collider best = null;
            float bestD = reach;
            foreach (var c in Physics.OverlapSphere(face, reach + 0.05f))
            {
                if (!c.enabled || c.isTrigger || IsMine(c)) continue;
                float d = Vector3.Distance(face, c.ClosestPoint(face));
                if (d <= bestD) { best = c; bestD = d; }
            }
            if (best == null)
            {
                if (logSuction) Debug.Log($"[SuctionCup] {name}: on - nothing within {reach * 1000:F0} mm of the cup", this);
                return;
            }
            var obj = ObjectOf(best.transform);
            Attached = obj;
            _localPos = Quaternion.Inverse(transform.rotation) * (obj.position - transform.position);
            _localRot = Quaternion.Inverse(transform.rotation) * obj.rotation;
            _body = obj.GetComponent<Rigidbody>();
            if (_body != null)
            {
                _wasKinematic = _body.isKinematic;
                _body.isKinematic = true;
            }
            // the robot (and the tool) must not push what it carries
            foreach (var robot in FindObjectsByType<RemoteControlRobot>(FindObjectsSortMode.None))
                foreach (var rc in robot.GetComponentsInChildren<Collider>(true))
                    foreach (var oc in obj.GetComponentsInChildren<Collider>(true))
                        if (!Physics.GetIgnoreCollision(rc, oc))
                        {
                            Physics.IgnoreCollision(rc, oc, true);
                            _ignored.Add((rc, oc));
                        }
            if (logSuction)
                Debug.Log($"[SuctionCup] {name}: on - holds '{obj.name}' ({bestD * 1000:F0} mm from the cup)", obj);
        }

        void Release()
        {
            if (Attached == null) return;
            var obj = Attached;
            Attached = null;
            if (_body != null)
            {
                _body.isKinematic = _wasKinematic;
                if (!_body.isKinematic) { _body.linearVelocity = Vector3.zero; _body.angularVelocity = Vector3.zero; _body.WakeUp(); }
            }
            foreach (var (a, b) in _ignored)
                if (a != null && b != null) Physics.IgnoreCollision(a, b, false);
            _ignored.Clear();
            if (logSuction) Debug.Log($"[SuctionCup] {name}: off - let go of '{obj.name}' at {obj.position.y:F3} m high", obj);
        }

        void FixedUpdate()
        {
            if (Attached == null) return;
            var pos = transform.position + transform.rotation * _localPos;
            var rot = transform.rotation * _localRot;
            if (_body != null) { _body.MovePosition(pos); _body.MoveRotation(rot); }
            else Attached.SetPositionAndRotation(pos, rot);
        }

        /// <summary>The cup's own colliders, its tool's and the robot's are never taken.</summary>
        bool IsMine(Collider c)
        {
            var tool = ToolRoot();
            if (c.transform.IsChildOf(tool)) return true;
            return c.GetComponentInParent<ArticulationBody>() != null;
        }

        /// <summary>The tool this cup belongs to: the Graspable above it, else its top-most parent below the scene
        /// root that is not a robot.</summary>
        public Transform ToolRoot()
        {
            var g = GetComponentInParent<Graspable>();
            if (g != null) return g.transform;
            return transform.parent != null ? transform.parent : transform;
        }

        static Transform ObjectOf(Transform t)
        {
            var g = t.GetComponentInParent<Graspable>();
            if (g != null) return g.transform;
            var rb = t.GetComponentInParent<Rigidbody>();
            if (rb != null) return rb.transform;
            for (var cur = t; cur != null; cur = cur.parent)       // the nearest object with a script of its own
                foreach (var mb in cur.GetComponents<MonoBehaviour>())
                    if (mb != null && !(mb.GetType().Namespace ?? "").StartsWith("UnityEngine")) return cur;
            var o = t;
            while (o.parent != null && (o.parent.GetComponent<Renderer>() != null || o.parent.GetComponent<Collider>() != null))
                o = o.parent;
            return o;
        }

        static string PathOf(Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;
    }
}
