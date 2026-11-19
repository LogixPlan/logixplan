// An object a robot gripper can pick up (see Grasp Attach). Give it a collider, and a Rigidbody if it should fall
// when released; collisions between it and the robot are ignored, so closing fingers never push it away.

using System.Collections.Generic;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [DisallowMultipleComponent]
    [AddComponentMenu("LogixPlan/Graspable")]
    public sealed class Graspable : MonoBehaviour
    {
        static readonly List<Graspable> _all = new List<Graspable>();
        public static IReadOnlyList<Graspable> All => _all;

        /// <summary>The gripper holding it ("" when free).</summary>
        public string HeldBy { get; internal set; } = "";

        public Rigidbody Body => GetComponent<Rigidbody>();

        void OnEnable()
        {
            if (!_all.Contains(this)) _all.Add(this);
        }

        void OnDisable() => _all.Remove(this);

        /// <summary>Distance from `point` to the object's surface (0 inside); renderer bounds without colliders.</summary>
        public float Distance(Vector3 point)
        {
            float best = float.MaxValue;
            foreach (var c in GetComponentsInChildren<Collider>())
            {
                if (!c.enabled) continue;
                best = Mathf.Min(best, Vector3.Distance(point, c.ClosestPoint(point)));
            }
            if (best < float.MaxValue) return best;
            foreach (var r in GetComponentsInChildren<Renderer>())
                best = Mathf.Min(best, Vector3.Distance(point, r.bounds.ClosestPoint(point)));
            return best;
        }
    }
}
