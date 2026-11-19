// Builds the geometry part of a `description` reply from an ArticulationBody chain: where the robot is
// (base_pose), every link's pose, and the kinematic tree (joint origins, axes, limits, positions).
//
// Everything is converted to the ROS / URDF convention (x forward, y left, z up, right-handed), so the
// result can be compared with the robot's URDF and used by ROS tools. Joint origins come from the
// articulation anchors (the joint frame at zero position), not from the current pose, so they match the URDF.

using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    public static class ArticulationDescriber
    {
        /// <summary>Unity (x right, y up, z forward; left-handed) → ROS (x forward, y left, z up).</summary>
        public static Vector3 ToRos(Vector3 v) => new Vector3(v.z, -v.x, v.y);

        public static Quaternion ToRos(Quaternion q) => new Quaternion(-q.z, q.x, -q.y, q.w);

        static JArray Arr(Vector3 v) => new JArray(R(v.x), R(v.y), R(v.z));
        static JArray Arr(Quaternion q) => new JArray(R(q.x), R(q.y), R(q.z), R(q.w));
        static double R(double x) => Math.Round(x, 6);

        public static JObject Pose(Vector3 position, Quaternion rotation) => new JObject
        {
            ["position"] = Arr(ToRos(position)),
            ["orientation"] = Arr(ToRos(rotation)),
        };

        /// <summary>URDF rpy (fixed-axis roll x, pitch y, yaw z) of a ROS-frame rotation.</summary>
        public static Vector3 Rpy(Quaternion q)
        {
            double x = q.x, y = q.y, z = q.z, w = q.w;
            double n = Math.Sqrt(x * x + y * y + z * z + w * w);
            x /= n; y /= n; z /= n; w /= n;
            // rotation matrix of R = Rz(yaw) · Ry(pitch) · Rx(roll)
            double r00 = 1 - 2 * (y * y + z * z), r10 = 2 * (x * y + w * z), r20 = 2 * (x * z - w * y);
            double r21 = 2 * (y * z + w * x), r22 = 1 - 2 * (x * x + y * y);
            double r11 = 1 - 2 * (x * x + z * z), r12 = 2 * (y * z - w * x);
            double cp = Math.Sqrt(r00 * r00 + r10 * r10);
            double pitch = Math.Atan2(-r20, cp);
            double roll, yaw;
            if (cp > 1e-5)
            {
                roll = Math.Atan2(r21, r22);
                yaw = Math.Atan2(r10, r00);
            }
            else   // pitch = ±90°: only roll ∓ yaw is defined; put it all in roll (URDF exporters do the same)
            {
                yaw = 0;
                roll = Math.Atan2(-r12, r11);
            }
            return new Vector3((float)roll, (float)pitch, (float)yaw);
        }

        public static JObject Describe(ArticulationBody root, ArticulationJointDriver driver, bool tree,
                                       GameObject robotObject)
        {
            var d = new JObject
            {
                ["model"] = robotObject != null ? robotObject.name : root.name,
                ["base_pose"] = Pose(root.transform.position, root.transform.rotation),
            };
            if (!tree) return d;

            var pos = driver.ReadPositions();
            var bodies = root.GetComponentsInChildren<ArticulationBody>(true);
            d["root"] = root.name;
            d["links"] = new JArray(bodies.Select(b => new JObject
            {
                ["name"] = b.name,
                ["pose"] = Pose(b.transform.position, b.transform.rotation),
            }));

            var joints = new JArray();
            foreach (var b in bodies)
            {
                if (b == root) continue;
                var parent = b.transform.parent != null ? b.transform.parent.GetComponentInParent<ArticulationBody>() : null;
                var joint = driver.JointOf(b);
                string type;
                switch (b.jointType)
                {
                    case ArticulationJointType.RevoluteJoint:
                        type = b.twistLock == ArticulationDofLock.FreeMotion ? "continuous" : "revolute"; break;
                    case ArticulationJointType.PrismaticJoint: type = "prismatic"; break;
                    case ArticulationJointType.SphericalJoint: type = "spherical"; break;
                    default: type = "fixed"; break;
                }

                // Child pose relative to the parent, in ROS coordinates (current joint position included)
                var pRot = ToRos(parent != null ? parent.transform.rotation : Quaternion.identity);
                var pPos = ToRos(parent != null ? parent.transform.position : Vector3.zero);
                var pInv = Quaternion.Inverse(pRot);
                var relRot = pInv * ToRos(b.transform.rotation);
                var relPos = pInv * (ToRos(b.transform.position) - pPos);

                // The joint moves along / about the anchor's x axis, given in the child link's frame.
                // URDF Importer revolute joints point the anchor at -axis (Unity is left-handed), so a positive
                // joint position turns the URDF way round the negated vector; prismatic joints use +axis.
                bool moving = type == "revolute" || type == "continuous" || type == "prismatic";
                var axis = ToRos(b.anchorRotation * Vector3.right).normalized;
                if (type != "prismatic") axis = -axis;
                double q = moving && b.jointPosition.dofCount > 0 ? b.jointPosition[0] : 0.0;

                // URDF origin = the relative pose at joint position 0: undo the current motion
                // (child = origin · motion, with motion = rotation q about the axis or translation q along it)
                Quaternion originRot = relRot;
                Vector3 originPos = relPos;
                if (type == "revolute" || type == "continuous")
                {
                    float s = (float)Math.Sin(-q / 2), c = (float)Math.Cos(-q / 2);
                    originRot = relRot * new Quaternion(axis.x * s, axis.y * s, axis.z * s, c);
                }
                else if (type == "prismatic")
                {
                    originPos = relPos - relRot * (axis * (float)q);
                }
                var j = new JObject
                {
                    ["name"] = UrdfJointName(b) ?? b.name,
                    ["type"] = type,
                    ["parent"] = parent != null ? parent.name : null,
                    ["child"] = b.name,
                    ["origin"] = new JObject { ["xyz"] = Arr(originPos), ["rpy"] = Arr(Rpy(originRot)) },
                };
                if (moving)
                {
                    j["axis"] = Arr(axis);
                    j["lower"] = joint?.Lower;
                    j["upper"] = joint?.Upper;
                    j["max_velocity"] = joint?.MaxVelocity;
                    j["command_name"] = joint?.Name;
                    j["position"] = joint != null && pos.TryGetValue(joint.Name, out var x) ? R(x) : (double?)null;
                }
                else
                {
                    j["command_name"] = null;
                }
                joints.Add(j);
            }
            d["joints"] = joints;

            // Auto-detect differential drive wheels — used by the Toolbox Drive tab when the robot's Mobile Base is off.
            var mobile = DetectMobileBase(root, bodies);
            if (mobile != null) d["mobile_base"] = mobile;

            return d;
        }

        static JObject DetectMobileBase(ArticulationBody root, ArticulationBody[] bodies)
        {
            ArticulationBody left = null, right = null;
            foreach (var b in bodies)
            {
                if (b.jointType != ArticulationJointType.RevoluteJoint) continue;
                var n = b.name.ToLowerInvariant();
                if (!n.Contains("wheel")) continue;
                if (left == null && (n.EndsWith("_l") || n.Contains("left"))) left = b;
                else if (right == null && (n.EndsWith("_r") || n.Contains("right"))) right = b;
            }
            if (left == null || right == null) return null;

            // Radius from renderer bounds (upright wheel height = diameter).
            static float MeasureRadius(ArticulationBody w)
            {
                var rs = w.GetComponentsInChildren<Renderer>();
                if (rs.Length == 0) return 0.05f;
                var b = rs[0].bounds;
                foreach (var r in rs) b.Encapsulate(r.bounds);
                return Math.Max(0.001f, b.size.y * 0.5f);
            }
            float radius = MeasureRadius(left);

            Vector3 pL = Vector3.ProjectOnPlane(left.transform.position, Vector3.up);
            Vector3 pR = Vector3.ProjectOnPlane(right.transform.position, Vector3.up);
            float track = Vector3.Distance(pL, pR);

            var forward = Vector3.Cross(Vector3.ProjectOnPlane(pR - pL, Vector3.up), Vector3.up).normalized;

            int Sign(ArticulationBody wheel)
            {
                var axis = wheel.transform.rotation * (wheel.anchorRotation * Vector3.right);
                var roll = Quaternion.AngleAxis(1f, axis) * Vector3.up - Vector3.up;
                return Vector3.Dot(roll, forward) >= 0f ? 1 : -1;
            }

            var forwardInBase = ToRos(Quaternion.Inverse(root.transform.rotation) * forward);
            var mid = Vector3.ProjectOnPlane((left.transform.position + right.transform.position) * 0.5f
                                             - root.transform.position, Vector3.up) + root.transform.position;
            var centerInBase = ToRos(Quaternion.Inverse(root.transform.rotation) * (mid - root.transform.position));

            return new JObject
            {
                ["type"]         = "differential",
                ["left_wheel"]   = left.name,
                ["right_wheel"]  = right.name,
                ["wheel_radius"] = (double)radius,
                ["track"]        = (double)track,
                ["left_sign"]    = Sign(left),
                ["right_sign"]   = Sign(right),
                ["forward"]      = new JArray(R(forwardInBase.x), R(forwardInBase.y), R(forwardInBase.z)),
                ["center"]       = new JArray(R(centerInBase.x), R(centerInBase.y), R(centerInBase.z)),
                ["casters"]      = new JArray(),
            };
        }

        /// <summary>The URDF joint name kept by the URDF Importer (UrdfJoint.jointName), found by reflection
        /// so this package doesn't depend on the importer.</summary>
        static string UrdfJointName(ArticulationBody body)
        {
            foreach (var c in body.GetComponents<Component>())
            {
                if (c == null) continue;
                for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                {
                    if (t.Name != "UrdfJoint") continue;
                    var f = t.GetField("jointName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f?.GetValue(c) is string s && !string.IsNullOrEmpty(s)) return s;
                }
            }
            return null;
        }
    }
}
