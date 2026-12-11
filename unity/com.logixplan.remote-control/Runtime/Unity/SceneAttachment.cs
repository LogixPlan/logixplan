// A scene object fixed to a link of a robot (scene op "hold" on a link without a gripper): it follows the link from
// where it is now, as if bolted on - a roof piece on a welder's flange, a camera on a wrist. "release" (or destroying
// this component) puts it back: its old parent, its Rigidbody as it was, its collisions with the robot as they were.
// No contact physics: the object is kinematic and ignores the robot's colliders while it is attached.

using System.Collections.Generic;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [DisallowMultipleComponent]
    public sealed class SceneAttachment : MonoBehaviour
    {
        Transform _oldParent;
        bool _hadBody, _wasKinematic, _wasGravity;
        bool _attached;
        readonly List<(Collider a, Collider b)> _ignored = new List<(Collider, Collider)>();

        public Transform Link { get; private set; }

        /// <summary>Fixes the object to `link`, keeping its place in the world. `robot`: its colliders are ignored.</summary>
        public void Attach(Transform link, Transform robot)
        {
            if (!_attached)
            {
                _oldParent = transform.parent;
                var body = GetComponent<Rigidbody>();
                _hadBody = body != null;
                if (body != null)
                {
                    _wasKinematic = body.isKinematic;
                    _wasGravity = body.useGravity;
                    body.useGravity = false;
                    if (!body.isKinematic)
                    {
                        body.linearVelocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                    }
                    body.isKinematic = true;
                }
                _attached = true;
            }
            IgnoreRobot(robot != null ? robot : link);
            Link = link;
            transform.SetParent(link, true);
        }

        void IgnoreRobot(Transform robot)
        {
            RestoreCollisions();
            var mine = GetComponentsInChildren<Collider>(true);
            foreach (var other in robot.GetComponentsInChildren<Collider>(true))
            {
                if (other.transform.IsChildOf(transform)) continue;
                foreach (var m in mine)
                {
                    Physics.IgnoreCollision(m, other, true);
                    _ignored.Add((m, other));
                }
            }
        }

        void RestoreCollisions()
        {
            foreach (var (a, b) in _ignored)
                if (a != null && b != null) Physics.IgnoreCollision(a, b, false);
            _ignored.Clear();
        }

        /// <summary>Lets go: back under the old parent, the Rigidbody as before (it falls again if it has gravity).</summary>
        public void Detach()
        {
            if (!_attached) return;
            RestoreCollisions();
            transform.SetParent(_oldParent, true);
            var body = GetComponent<Rigidbody>();
            if (_hadBody && body != null)
            {
                body.isKinematic = _wasKinematic;
                body.useGravity = _wasGravity;
            }
            _attached = false;
            Link = null;
        }

        void OnDestroy() => RestoreCollisions();   // (Detach does the rest; the hierarchy is not changed while destroying)
    }
}
