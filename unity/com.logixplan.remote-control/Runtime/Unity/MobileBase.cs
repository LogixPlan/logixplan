// Kinematic differential drive: turning the drive wheels moves the whole robot over the floor. Part of Remote Control
// Robot (its "Mobile base" section; until 2026-11 a component of its own, Mobile Base Drive).
//
// The wheels are ordinary revolute joints (driven by LogixPlan Client). Every physics step this measures how far
// each drive wheel actually turned, rolls it without slip, and moves the articulation root by the resulting rigid
// motion in the floor plane (forward from the mean wheel travel, turning from the difference). No wheel-floor physics:
// the base goes exactly where the wheels say, which keeps positions repeatable. Swivel casters are steered to follow
// the motion.
//
// Geometry comes from the model: each wheel's axle direction and position are read from the scene, so the track width
// and the sign of each wheel need no setup; the wheel radius is measured from the wheel's renderers (or set by hand).
// The articulation root is made movable (Unity 6 ignores TeleportRoot on an immovable root) but is held: between
// drives it is put back where the last drive left it every physics step, so an arm swinging or touching a table
// cannot push or tilt the robot (gravity is off - a free root would drift).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [Serializable]
    public sealed class MobileBase
    {
        [Tooltip("The robot drives on its wheels: turning the drive wheels moves it over the floor (the Toolbox's " +
                 "Drive tab, and tasks that drive to an object)")]
        public bool drive = false;
        [Tooltip("Left drive wheel: a revolute ArticulationBody (found automatically by name when empty)")]
        public ArticulationBody leftWheel;
        [Tooltip("Right drive wheel: a revolute ArticulationBody (found automatically by name when empty)")]
        public ArticulationBody rightWheel;
        [Tooltip("Wheel radius in metres; 0 = measure it from the wheel's renderers")]
        public float wheelRadius = 0f;
        [Tooltip("Swivel casters (revolute joints about the vertical) to steer along the motion; found by name when empty")]
        public List<ArticulationBody> casters = new List<ArticulationBody>();
        [Tooltip("Steer the casters to follow the motion")]
        public bool steerCasters = true;
        [Tooltip("Drive stiffness applied to wheel joints whose xDrive.stiffness is 0 (default articulation bodies have no stiffness)")]
        public float wheelDriveStiffness = 100000f;
        [Tooltip("Drive damping applied to wheel joints whose xDrive.stiffness is 0")]
        public float wheelDriveDamping = 1000f;
        [Tooltip("Other articulation roots to move with the base (e.g. arm robots mounted on this platform)")]
        public List<ArticulationBody> mountedRobots = new List<ArticulationBody>();
        [Tooltip("Mass given to the base's root body (kg): the base is moved kinematically, so a heavy root only " +
                 "keeps the arms' reaction forces from shaking it while they work")]
        [Min(0f)] public float rootMass = 2000f;

        /// <summary>The rigid motion the base has made since Play started (rotation about the vertical, then
        /// translation): a point p of the robot at the start is now at TravelRotation * p + TravelOffset.</summary>
        public Quaternion TravelRotation { get; private set; } = Quaternion.identity;
        public Vector3 TravelOffset { get; private set; } = Vector3.zero;

        /// <summary>Driving: switched on, and Start found its wheels.</summary>
        public bool Active => drive && !_failed;

        Component _owner;                     // the LogixPlan Client (logs, finding parts)
        ArticulationBody _root;
        Vector3 _holdPos;                     // where the root stays between drives
        Quaternion _holdRot;
        readonly Dictionary<ArticulationBody, (Vector3 pos, Quaternion rot)> _holdMounted =
            new Dictionary<ArticulationBody, (Vector3, Quaternion)>();
        float _radius;
        Quaternion _lastLeft, _lastRight;     // wheel rotation relative to its parent body, last step
        float _lastLeftTargetDeg, _lastRightTargetDeg;
        bool _ready, _failed;

        /// <summary>The wheels and casters under `owner`, by name, where not set.</summary>
        public void FindParts(Component owner)
        {
            foreach (var body in owner.GetComponentsInChildren<ArticulationBody>(true))
            {
                if (body.jointType != ArticulationJointType.RevoluteJoint) continue;
                var n = body.name.ToLowerInvariant();
                if (n.Contains("caster"))
                {
                    if (!casters.Contains(body)) casters.Add(body);
                }
                else if (n.Contains("wheel"))
                {
                    if (leftWheel == null && (n.EndsWith("_l") || n.Contains("left"))) leftWheel = body;
                    else if (rightWheel == null && (n.EndsWith("_r") || n.Contains("right"))) rightWheel = body;
                }
            }
        }

        public void Start(Component owner)
        {
            _owner = owner;
            if (leftWheel == null || rightWheel == null) FindParts(owner);
            _root = FindRoot();
            if (leftWheel == null || rightWheel == null || _root == null)
            {
                Debug.LogError("[RemoteControl] Mobile base needs a left and a right wheel (revolute joints) under " +
                               "an articulation root - set them in LogixPlan Client › Mobile Base", owner);
                _failed = true;
                return;
            }
            _radius = wheelRadius > 0f ? wheelRadius : MeasureRadius(leftWheel);
            // TeleportRoot is silently ignored on immovable bodies in Unity 6 even after toggling.
            // Gravity is disabled by RemoteControlRobot so the base won't drift with immovable = false.
            if (_root.immovable) _root.immovable = false;
            foreach (var mr in mountedRobots)
                if (mr != null && mr.immovable) mr.immovable = false;
            if (rootMass > 0f && _root.mass < rootMass) _root.mass = rootMass;
            ConfigureWheelDrive(leftWheel);
            ConfigureWheelDrive(rightWheel);
            Debug.Log($"[RemoteControl] Mobile base: wheels {leftWheel.name} / {rightWheel.name}, radius " +
                      $"{_radius:0.###} m, track {Vector3.Distance(leftWheel.transform.position, rightWheel.transform.position):0.###} m, " +
                      $"{casters.Count} caster(s)", owner);
        }

        /// <summary>For the robot's description ("mobile_base", see PROTOCOL.md): which joints are the wheels and how
        /// they move the robot, in the ROS convention of the rest of the description. Null when it does not drive.</summary>
        public Newtonsoft.Json.Linq.JObject Describe(ArticulationJointDriver driver)
        {
            if (!Active) return null;
            // Lazy-init in case Describe() is called before Start() runs (e.g. from HelloPayload on connect).
            if (_root == null && leftWheel != null && rightWheel != null)
            {
                _root = FindRoot();
                if (_root != null && _radius <= 0f)
                    _radius = wheelRadius > 0f ? wheelRadius : MeasureRadius(leftWheel);
            }
            if (_root == null || leftWheel == null || rightWheel == null)
            {
                return null;
            }
            string Name(ArticulationBody b) => driver?.JointOf(b)?.Name ?? b.name;
            Vector3 pL = leftWheel.transform.position, pR = rightWheel.transform.position;
            // forward: perpendicular to the axle line, with the left wheel on the left (Unity is left-handed)
            var forward = Vector3.Cross(Vector3.ProjectOnPlane(pR - pL, Vector3.up), Vector3.up).normalized;
            int Sign(ArticulationBody wheel)
            {
                // a positive joint angle turns the wheel about its anchor X axis; where does its centre roll?
                var axis = wheel.transform.rotation * (wheel.anchorRotation * Vector3.right);
                var roll = Quaternion.AngleAxis(1f, axis) * Vector3.up - Vector3.up;
                return Vector3.Dot(roll, forward) >= 0f ? 1 : -1;
            }
            var forwardInBase = ArticulationDescriber.ToRos(Quaternion.Inverse(_root.transform.rotation) * forward);
            // the point it turns about in place: midway between the wheels, on the floor (base frame)
            var mid = Vector3.ProjectOnPlane((pL + pR) * 0.5f - _root.transform.position, Vector3.up) + _root.transform.position;
            var centerInBase = ArticulationDescriber.ToRos(Quaternion.Inverse(_root.transform.rotation) * (mid - _root.transform.position));
            var casterNames = new Newtonsoft.Json.Linq.JArray();
            foreach (var c in casters) if (c != null) casterNames.Add(Name(c));
            return new Newtonsoft.Json.Linq.JObject
            {
                ["type"] = "differential",
                ["left_wheel"] = Name(leftWheel),
                ["right_wheel"] = Name(rightWheel),
                ["wheel_radius"] = _radius,
                ["track"] = Vector3.Distance(Vector3.ProjectOnPlane(pL, Vector3.up), Vector3.ProjectOnPlane(pR, Vector3.up)),
                ["left_sign"] = Sign(leftWheel),       // +1: a positive wheel angle drives the robot forward
                ["right_sign"] = Sign(rightWheel),
                ["forward"] = new Newtonsoft.Json.Linq.JArray(forwardInBase.x, forwardInBase.y, forwardInBase.z),
                ["center"] = new Newtonsoft.Json.Linq.JArray(centerInBase.x, centerInBase.y, centerInBase.z),
                ["casters"] = casterNames,
            };
        }

        void ConfigureWheelDrive(ArticulationBody wheel)
        {
            // Articulation bodies default to stiffness=0 which means xDrive.target is ignored.
            // Only patch when unconfigured so hand-authored drives are preserved.
            if (wheel.xDrive.stiffness > 0f) return;
            var drive = wheel.xDrive;
            drive.stiffness = wheelDriveStiffness;
            drive.damping = wheelDriveDamping;
            drive.forceLimit = float.MaxValue;
            wheel.xDrive = drive;
        }

        /// <summary>Radius from the wheel's renderers: an upright wheel's height is its diameter.</summary>
        static float MeasureRadius(ArticulationBody wheel)
        {
            var renderers = wheel.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return 0.05f;
            var b = renderers[0].bounds;
            foreach (var r in renderers) b.Encapsulate(r.bounds);
            return Mathf.Max(0.001f, b.size.y * 0.5f);
        }

        /// <summary>Find the articulation root by walking up from the left wheel.</summary>
        ArticulationBody FindRoot()
        {
            if (leftWheel == null) return null;
            var ab = leftWheel;
            while (ab != null && !ab.isRoot)
                ab = ab.transform.parent != null ? ab.transform.parent.GetComponentInParent<ArticulationBody>(true) : null;
            return ab;
        }

        static Quaternion Relative(ArticulationBody wheel)
        {
            var parent = wheel.transform.parent;
            return parent != null ? Quaternion.Inverse(parent.rotation) * wheel.transform.rotation : wheel.transform.rotation;
        }

        /// <summary>Where the wheel's centre moved this step when it rolls without slipping: its rotation since the
        /// last step (in world space, relative to the base) turns the vector from the floor contact to the centre.</summary>
        Vector3 Roll(ArticulationBody wheel, ref Quaternion last)
        {
            var now = Relative(wheel);
            var delta = now * Quaternion.Inverse(last);            // in the parent body's frame
            last = now;
            var parent = wheel.transform.parent;
            var q = parent != null ? parent.rotation * delta * Quaternion.Inverse(parent.rotation) : delta;
            var up = Vector3.up * _radius;
            var d = q * up - up;
            return Vector3.ProjectOnPlane(d, Vector3.up);
        }

        /// <summary>Compute the same roll-without-slip displacement as Roll(), but driven by the change in
        /// xDrive.target rather than actual physical rotation. Used when wheel joints are locked or not simulated.</summary>
        Vector3 RollFromTarget(ArticulationBody wheel, ref float lastTargetDeg)
        {
            float curDeg = wheel.xDrive.target;
            float deltaDeg = curDeg - lastTargetDeg;
            lastTargetDeg = curDeg;
            if (Mathf.Abs(deltaDeg) < 1e-6f) return Vector3.zero;
            var axisLocal = wheel.anchorRotation * Vector3.right;
            var delta = Quaternion.AngleAxis(deltaDeg, axisLocal);
            var parent = wheel.transform.parent;
            var q = parent != null ? parent.rotation * delta * Quaternion.Inverse(parent.rotation) : delta;
            var up = Vector3.up * _radius;
            return Vector3.ProjectOnPlane(q * up - up, Vector3.up);
        }

        /// <summary>Every physics step, after this step's joint targets were written.</summary>
        public void Step()
        {
            if (!Active || _root == null) return;
            if (!_ready)
            {
                _lastLeft = Relative(leftWheel);
                _lastRight = Relative(rightWheel);
                _lastLeftTargetDeg = leftWheel.xDrive.target;
                _lastRightTargetDeg = rightWheel.xDrive.target;
                CaptureHold();
                _ready = true;
                return;
            }
            var dL = Roll(leftWheel, ref _lastLeft);
            var dR = Roll(rightWheel, ref _lastRight);
            if (dL.sqrMagnitude < 1e-14f && dR.sqrMagnitude < 1e-14f)
            {
                // Wheels didn't physically rotate — move the base directly from commanded targets
                dL = RollFromTarget(leftWheel, ref _lastLeftTargetDeg);
                dR = RollFromTarget(rightWheel, ref _lastRightTargetDeg);
                if (dL.sqrMagnitude < 1e-14f && dR.sqrMagnitude < 1e-14f)
                {
                    Hold();                     // not driving: the base stays exactly where it is
                    return;
                }
            }
            else
            {
                // Physical rotation happened — keep target tracking in sync to avoid double-counting
                _lastLeftTargetDeg = leftWheel.xDrive.target;
                _lastRightTargetDeg = rightWheel.xDrive.target;
            }

            // rigid planar motion that carries both wheel centres: turn about the vertical, then translate
            Vector3 pL = Vector3.ProjectOnPlane(leftWheel.transform.position, Vector3.up);
            Vector3 pR = Vector3.ProjectOnPlane(rightWheel.transform.position, Vector3.up);
            float angle = Vector3.SignedAngle(pR - pL, (pR + dR) - (pL + dL), Vector3.up);
            var turn = Quaternion.AngleAxis(angle, Vector3.up);
            Vector3 mid = (pL + pR) * 0.5f;
            Vector3 move = (dL + dR) * 0.5f;

            // from the held pose (not wherever contacts may have nudged the root since)
            var rootPos = _holdPos;
            var pivot = new Vector3(mid.x, rootPos.y, mid.z);
            var newPos = pivot + move + turn * (rootPos - pivot);
            _root.TeleportRoot(newPos, turn * _holdRot);
            Still(_root);
            foreach (var mr in mountedRobots)
            {
                if (mr == null) continue;
                (Vector3 pos, Quaternion rot) held = _holdMounted.TryGetValue(mr, out var h)
                    ? h : (mr.transform.position, mr.transform.rotation);
                mr.TeleportRoot(pivot + move + turn * (held.pos - pivot), turn * held.rot);
                Still(mr);
            }
            _holdPos = newPos;
            _holdRot = turn * _holdRot;
            foreach (var mr in mountedRobots)
                if (mr != null && _holdMounted.TryGetValue(mr, out var h))
                    _holdMounted[mr] = (pivot + move + turn * (h.pos - pivot), turn * h.rot);

            // the same motion for TravelRotation / TravelOffset: p' = turn * (p - pivot) + pivot + move
            TravelRotation = turn * TravelRotation;
            TravelOffset = turn * (TravelOffset - pivot) + pivot + move;

            if (steerCasters) SteerCasters(turn, pivot, move);
        }

        /// <summary>Put the base (and the robots mounted on it) at a new root pose at once - a jump, not a drive: the
        /// held pose and the travel so far move with it, so the hold keeps it there and the robot frame follows.</summary>
        public void TeleportTo(Vector3 position, Quaternion rotation)
        {
            if (_root == null) _root = FindRoot();
            if (_root == null) return;
            if (!_ready)
            {
                var was = _root.immovable;
                _root.immovable = false;
                _root.TeleportRoot(position, rotation);
                _root.immovable = was;
                return;
            }
            // the rigid motion from the held pose to the new one: p' = delta * (p - from) + to
            var from = _holdPos;
            var delta = rotation * Quaternion.Inverse(_holdRot);
            _root.TeleportRoot(position, rotation);
            Still(_root);
            foreach (var mr in mountedRobots)
            {
                if (mr == null) continue;
                (Vector3 pos, Quaternion rot) held = _holdMounted.TryGetValue(mr, out var h)
                    ? h : (mr.transform.position, mr.transform.rotation);
                var moved = (delta * (held.pos - from) + position, delta * held.rot);
                mr.TeleportRoot(moved.Item1, moved.Item2);
                Still(mr);
                _holdMounted[mr] = moved;
            }
            _holdPos = position;
            _holdRot = rotation;
            TravelRotation = delta * TravelRotation;
            TravelOffset = delta * (TravelOffset - from) + position;
        }

        void CaptureHold()
        {
            _holdPos = _root.transform.position;
            _holdRot = _root.transform.rotation;
            _holdMounted.Clear();
            foreach (var mr in mountedRobots)
                if (mr != null) _holdMounted[mr] = (mr.transform.position, mr.transform.rotation);
        }

        /// <summary>Put the root (and mounted robots) back at the held pose if anything moved it noticeably, and stop
        /// it. Not for every tiny nudge: snapping back each physics step makes the robot shake while its arms work.</summary>
        void Hold()
        {
            if ((_root.transform.position - _holdPos).sqrMagnitude > 2.5e-7f ||
                Quaternion.Angle(_root.transform.rotation, _holdRot) > 0.05f)
                _root.TeleportRoot(_holdPos, _holdRot);
            Still(_root);
            foreach (var mr in mountedRobots)
            {
                if (mr == null || !_holdMounted.TryGetValue(mr, out var h)) continue;
                if ((mr.transform.position - h.pos).sqrMagnitude > 1e-10f || Quaternion.Angle(mr.transform.rotation, h.rot) > 0.01f)
                    mr.TeleportRoot(h.pos, h.rot);
                Still(mr);
            }
        }

        static void Still(ArticulationBody body)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        /// <summary>Turn each caster so its wheel rolls along the direction its pivot moves (either way round).</summary>
        void SteerCasters(Quaternion turn, Vector3 pivot, Vector3 move)
        {
            foreach (var caster in casters)
            {
                if (caster == null || caster.jointPosition.dofCount == 0) continue;
                var p = caster.transform.position;
                var v = Vector3.ProjectOnPlane(pivot + move + turn * (p - pivot) - p, Vector3.up);
                if (v.sqrMagnitude < 1e-12f) continue;
                // the caster wheel's axle is the caster link's X axis (URDF cylinders along X); it rolls across it
                var axle = caster.transform.right;
                var roll = Vector3.ProjectOnPlane(Vector3.Cross(Vector3.up, axle), Vector3.up);
                if (roll.sqrMagnitude < 1e-12f) continue;
                float delta = Vector3.SignedAngle(roll, v, Vector3.up);
                if (delta > 90f) delta -= 180f;                     // rolling backwards is as good as forwards
                else if (delta < -90f) delta += 180f;
                var swivelAxis = caster.transform.TransformDirection(caster.anchorRotation * Vector3.right);
                float sign = Vector3.Dot(swivelAxis, Vector3.up) >= 0f ? 1f : -1f;
                var drive = caster.xDrive;
                drive.target = caster.jointPosition[0] * Mathf.Rad2Deg + sign * delta;
                drive.targetVelocity = 0f;
                caster.xDrive = drive;
            }
        }
    }
}
