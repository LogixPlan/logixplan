// Picking up objects without contact physics: when a gripper closes with a Graspable object between its fingers,
// the object follows the gripper's hand link; when the gripper opens again it is released (and falls, if it has a
// Rigidbody). Like the "attach" of Isaac Sim's surface gripper - repeatable, no slipping or squeezing out.
//
// Grippers are found in the robot: prismatic joints (or joints named finger / grip / jaw) grouped by the link they
// hang from (the hand, e.g. L_claw). A gripper's openness is how far its fingers are from their closed position
// (the limit nearest 0, as the Toolbox's "gripper" action uses). It grabs when the fingers close past
// `closedBelow`, or when they stop closing part-way (a grip sized to the object, e.g. grasp_can) - in both cases
// only with an object between them. It releases when they open by `releaseOpening` beyond where they gripped, or
// past `openAbove`.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [AddComponentMenu("LogixPlan/Grasp Attach")]
    [DefaultExecutionOrder(110)]
    public sealed class GraspAttach : MonoBehaviour
    {
        [Tooltip("An object is grabbed when its surface is at most this far from the point between the fingertips (m). " +
                 "Keep it small: a gripper closing in the air next to an object must not pick it up")]
        [Min(0f)] public float grabDistance = 0.02f;
        [Tooltip("Grab when the fingers close past this fraction of their travel (1 = fully open)")]
        [Range(0.05f, 0.95f)] public float closedBelow = 0.6f;
        [Tooltip("Release when the fingers open past this fraction of their travel")]
        [Range(0.05f, 1f)] public float openAbove = 0.75f;
        [Tooltip("Release when the fingers open this fraction of their travel beyond where they gripped")]
        [Range(0.01f, 0.5f)] public float releaseOpening = 0.08f;
        [Tooltip("The robot ignores collisions with every collider under these objects (tables, fixtures), so it " +
                 "can't be pushed around by them. Graspable objects are always ignored.")]
        public List<Transform> ignoreCollisionsWith = new List<Transform>();
        [Tooltip("An object just released is not grabbed again by the same gripper for this long (s)")]
        [Min(0f)] public float regrabDelay = 3f;
        public bool logGrasps = true;

        sealed class Gripper
        {
            public string name;
            public Transform hand;
            public List<ArticulationBody> fingers;
            public float lastOpen = 1f;
            public bool wasClosing;
            public int stillSteps;
            public float gripOpen;          // openness when it grabbed
            public Graspable held;
            public Vector3 localPos;
            public Quaternion localRot;
            public bool wasKinematic;
            public Graspable lastReleased;  // not grabbed again for regrabDelay s (it may still be between the fingers)
            public float releasedAt, releasedAtReal;
            public bool pinned;             // held until ReleaseObject, whatever the fingers do (a hold with both arms)
        }

        readonly List<Gripper> _grippers = new List<Gripper>();
        Collider[] _robotColliders = new Collider[0];
        readonly HashSet<Collider> _ignored = new HashSet<Collider>();

        public IEnumerable<string> GripperNames => _grippers.Select(g => g.name);

        /// <summary>Is there a gripper (fingers) on the hand link `hand`?</summary>
        public bool HasGripper(string hand) =>
            _grippers.Any(x => string.Equals(x.name, hand, System.StringComparison.OrdinalIgnoreCase));

        /// <summary>(hand link, object) for every object held now (collision geometry: part of the hand).</summary>
        public IEnumerable<(Transform hand, Graspable obj)> Held =>
            _grippers.Where(g => g.held != null).Select(g => (g.hand, g.held));

        void Start()
        {
            var robot = GetComponent<RemoteControlRobot>();
            var root = robot != null && robot.articulationRoot != null ? robot.articulationRoot.transform : transform;
            FindGrippers(root);
            _robotColliders = root.GetComponentsInChildren<Collider>(true);
            IgnoreCollisions();
            if (_grippers.Count == 0)
                Debug.LogWarning("[GraspAttach] no gripper found (prismatic / finger joints)", this);
            else
                Debug.Log("[GraspAttach] grippers: " + string.Join(", ", _grippers.Select(g =>
                    $"{g.name} ({string.Join(" + ", g.fingers.Select(f => f.name))})")), this);
        }

        static bool IsFinger(ArticulationBody b)
        {
            // a finger carries no other moving joint (that rules out e.g. a lift carrying both arms)
            foreach (var c in b.GetComponentsInChildren<ArticulationBody>(true))
                if (c != b && c.jointType != ArticulationJointType.FixedJoint) return false;
            if (b.jointType == ArticulationJointType.PrismaticJoint) return true;
            if (b.jointType != ArticulationJointType.RevoluteJoint) return false;
            var n = b.name.ToLowerInvariant();
            return n.Contains("finger") || n.Contains("grip") || n.Contains("jaw");
        }

        void FindGrippers(Transform root)
        {
            _grippers.Clear();
            var byHand = new Dictionary<Transform, List<ArticulationBody>>();
            foreach (var b in root.GetComponentsInChildren<ArticulationBody>(true))
            {
                if (!IsFinger(b)) continue;
                var hand = b.transform.parent;
                while (hand != null)    // a finger on a finger (two-joint finger): the hand is further up
                {
                    var hb = hand.GetComponent<ArticulationBody>();
                    if (hb == null || !IsFinger(hb)) break;   // Unity null check (no 'is' pattern: fake nulls)
                    hand = hand.parent;
                }
                if (hand == null) continue;
                if (!byHand.TryGetValue(hand, out var list)) byHand[hand] = list = new List<ArticulationBody>();
                list.Add(b);
            }
            foreach (var kv in byHand)
                _grippers.Add(new Gripper { name = kv.Key.name, hand = kv.Key, fingers = kv.Value });
        }

        void IgnoreCollisions()
        {
            var others = new List<Collider>();
            foreach (var g in Graspable.All) if (g != null) others.AddRange(g.GetComponentsInChildren<Collider>(true));
            foreach (var t in ignoreCollisionsWith) if (t != null) others.AddRange(t.GetComponentsInChildren<Collider>(true));
            foreach (var o in others)
            {
                if (!_ignored.Add(o)) continue;
                foreach (var r in _robotColliders) Physics.IgnoreCollision(r, o, true);
            }
        }

        // 0 = closed, 1 = fully open (mean over the fingers)
        static float Openness(Gripper g)
        {
            float sum = 0f;
            int n = 0;
            foreach (var f in g.fingers)
            {
                if (f.jointPosition.dofCount < 1) continue;
                float pos = f.jointPosition[0];
                float lo = f.xDrive.lowerLimit, hi = f.xDrive.upperLimit;
                if (f.jointType == ArticulationJointType.RevoluteJoint) { lo *= Mathf.Deg2Rad; hi *= Mathf.Deg2Rad; }
                float closed = lo <= 0f && hi >= 0f ? 0f : (Mathf.Abs(lo) < Mathf.Abs(hi) ? lo : hi);
                float open = Mathf.Abs(hi) >= Mathf.Abs(lo) ? hi : lo;
                if (Mathf.Approximately(open, closed)) continue;
                sum += Mathf.Clamp01((pos - closed) / (open - closed));
                n++;
            }
            return n > 0 ? sum / n : 1f;
        }

        // the point between the fingertips (where a grip holds an object): from the middle of the fingers' rendered
        // shapes, most of the way out towards their tips
        static Vector3 GripPoint(Gripper g)
        {
            var boxes = new List<Bounds>();
            foreach (var f in g.fingers)
            {
                var rs = f.GetComponentsInChildren<Renderer>();
                if (rs.Length == 0) { boxes.Add(new Bounds(f.transform.position, Vector3.zero)); continue; }
                var b = rs[0].bounds;
                foreach (var r in rs) b.Encapsulate(r.bounds);
                boxes.Add(b);
            }
            if (boxes.Count == 0) return g.hand.position;
            var centre = boxes.Aggregate(Vector3.zero, (a, b) => a + b.center) / boxes.Count;
            var out_ = centre - g.hand.position;
            if (out_.sqrMagnitude < 1e-8f) return centre;
            var a = out_.normalized;
            float half = boxes.Average(b => Mathf.Abs(b.extents.x * a.x) + Mathf.Abs(b.extents.y * a.y) +
                                            Mathf.Abs(b.extents.z * a.z));
            return centre + a * (0.6f * half);
        }

        void FixedUpdate()
        {
            foreach (var g in _grippers)
            {
                float open = Openness(g);
                bool closing = open < g.lastOpen - 1e-4f;
                if (g.held == null)
                {
                    if (closing)
                    {
                        g.wasClosing = true;
                        g.stillSteps = 0;
                        if (open < closedBelow) TryGrab(g, open);
                    }
                    else if (g.wasClosing && ++g.stillSteps >= 3)    // stopped closing part-way: a sized grip
                    {
                        g.wasClosing = false;
                        TryGrab(g, open);
                    }
                }
                else if (!g.pinned && open > Mathf.Min(openAbove, g.gripOpen + releaseOpening)
                         && open > g.gripOpen + 0.01f)
                    Release(g);
                g.lastOpen = open;
                if (g.held != null) Carry(g);
            }
        }

        void TryGrab(Gripper g, float open)
        {
            var p = GripPoint(g);
            Graspable best = null;
            float bestD = grabDistance;
            foreach (var o in Graspable.All)
            {
                if (o == null || o.HeldBy != "") continue;
                // in simulated and in real time: the controller's next move comes in real time, whatever the
                // simulation speed (Time.timeScale)
                if (o == g.lastReleased && (Time.time - g.releasedAt < regrabDelay ||
                                            Time.unscaledTime - g.releasedAtReal < regrabDelay)) continue;
                float d = o.Distance(p);
                if (d <= bestD) { best = o; bestD = d; }
            }
            if (best == null) return;
            if (!_ignored.Contains(best.GetComponentInChildren<Collider>())) IgnoreCollisions();   // added since Start
            g.held = best;
            g.gripOpen = open;
            g.wasClosing = false;
            best.HeldBy = g.name;
            var t = best.transform;
            g.localPos = Quaternion.Inverse(g.hand.rotation) * (t.position - g.hand.position);
            g.localRot = Quaternion.Inverse(g.hand.rotation) * t.rotation;
            var rb = best.Body;
            if (rb != null)
            {
                g.wasKinematic = rb.isKinematic;
                rb.isKinematic = true;
            }
            if (logGrasps)
                Debug.Log($"[GraspAttach] {g.name} grabbed '{best.name}' at {best.transform.position.y:F3} m high " +
                          $"(fingers {open:P0} open, {bestD * 1000:F0} mm from the grip point)", best);
        }

        void Carry(Gripper g)
        {
            var pos = g.hand.position + g.hand.rotation * g.localPos;
            var rot = g.hand.rotation * g.localRot;
            var rb = g.held.Body;
            if (rb != null) { rb.MovePosition(pos); rb.MoveRotation(rot); }
            else g.held.transform.SetPositionAndRotation(pos, rot);
        }

        void Release(Gripper g)
        {
            var o = g.held;
            g.held = null;
            g.pinned = false;
            if (o == null) return;
            o.HeldBy = "";
            g.lastReleased = o;
            g.releasedAt = Time.time;
            g.releasedAtReal = Time.unscaledTime;
            var rb = o.Body;
            if (rb != null)
            {
                rb.isKinematic = g.wasKinematic;
                if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; rb.WakeUp(); }
            }
            if (logGrasps)
                Debug.Log($"[GraspAttach] {g.name} released '{o.name}' at {o.transform.position.y:F3} m high", o);
        }

        void OnDisable()
        {
            foreach (var g in _grippers) if (g.held != null) Release(g);
        }

        /// <summary>Every gripper lets go of what it holds (a scene snapshot being restored). Returns how many.</summary>
        public int ReleaseAll()
        {
            int n = 0;
            foreach (var g in _grippers)
                if (g.held != null) { Release(g); g.lastReleased = null; n++; }
            return n;
        }

        /// <summary>The gripper on the hand link `hand` holds `obj` from now on, where it is now relative to the hand (a
        /// scene snapshot restored: the robot and the object are back where they were). False: no such gripper here.</summary>
        public bool Attach(string hand, Graspable obj, bool pinned = false)
        {
            var g = _grippers.FirstOrDefault(x => string.Equals(x.name, hand, System.StringComparison.OrdinalIgnoreCase));
            if (g == null || obj == null) return false;
            if (g.held != null) Release(g);
            if (!_ignored.Contains(obj.GetComponentInChildren<Collider>())) IgnoreCollisions();
            g.held = obj;
            g.pinned = pinned;          // pinned: the fingers opening (pressed by the other hand) does not let go
            g.gripOpen = Openness(g);
            g.wasClosing = false;
            obj.HeldBy = g.name;
            g.localPos = Quaternion.Inverse(g.hand.rotation) * (obj.transform.position - g.hand.position);
            g.localRot = Quaternion.Inverse(g.hand.rotation) * obj.transform.rotation;
            var rb = obj.Body;
            if (rb != null) { g.wasKinematic = rb.isKinematic; rb.isKinematic = true; }
            if (logGrasps) Debug.Log($"[GraspAttach] {g.name} holds '{obj.name}'", obj);
            return true;
        }

        /// <summary>The gripper holding `obj` lets go of it (only of it - not of the tools other grippers hold).
        /// Returns the hand link's name, or null if no gripper here holds it.</summary>
        public string ReleaseObject(Graspable obj)
        {
            var g = _grippers.FirstOrDefault(x => x.held != null && x.held == obj);
            if (g == null) return null;
            Release(g);
            g.lastReleased = null;
            return g.name;
        }
    }
}
