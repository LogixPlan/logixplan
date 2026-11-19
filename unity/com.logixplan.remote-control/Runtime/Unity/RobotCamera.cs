// A depth camera on the robot (e.g. the head camera on the lift): put this on an empty object at the lens, z (blue)
// pointing where the camera looks, as a child of the link that carries it so it moves with the robot.
//
// On a `describe {"capture": ...}` request it reports a depth image (metres along the optical axis, from physics
// ray casts against the scene's colliders - exact, independent of the render pipeline) and, when the render
// pipeline allows, a colour image of the same size. Pinhole model: fx = fy, principal point at the image centre.
// The optical frame (x right, y down, z forward - OpenCV / ROS convention) is reported in the root link's frame.

using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [AddComponentMenu("LogixPlan/Robot Camera")]
    public sealed class RobotCamera : MonoBehaviour
    {
        [Tooltip("Name the controller asks for (\"head\", \"wrist\" …)")]
        public string cameraName = "head";
        [Tooltip("Vertical field of view in degrees (Intel RealSense D435 depth: about 58)")]
        [Range(10f, 120f)] public float verticalFov = 58f;
        [Min(16)] public int width = 320;
        [Min(12)] public int height = 240;
        [Tooltip("Farthest measured distance (m); farther pixels report 0 (no data)")]
        [Min(0.1f)] public float maxRange = 3f;
        [Tooltip("Also render a colour image (needs a camera render; turn off if the render pipeline complains)")]
        public bool colour = true;
        [Tooltip("Colour image: hide the link that carries the camera (its housing / torso), like the depth image")]
        public bool hideOwnLink = true;
        [Tooltip("Colour image: hide line markers (targets, chains) drawn for the Toolbox")]
        public bool hideMarkers = true;
        [Tooltip("Draw the view frustum in the Scene view")]
        public bool drawFrustum = true;

        Camera _cam;
        RenderTexture _rt;

        public float Focal => height * 0.5f / Mathf.Tan(verticalFov * 0.5f * Mathf.Deg2Rad);

        static JArray Arr(Vector3 v) => new JArray(Math.Round(v.x, 6), Math.Round(v.y, 6), Math.Round(v.z, 6));

        /// <summary>Depth (and colour) image with intrinsics and the optical frame relative to `root` (ROS axes).</summary>
        public JObject Capture(Transform root)
        {
            float f = Focal, cx = width * 0.5f, cy = height * 0.5f;
            var depth = new float[width * height];
            var origin = transform.position;
            var rot = transform.rotation;
            // the link carrying the camera (its housing) does not block the view
            var carrier = GetComponentInParent<ArticulationBody>();
            var hits = new RaycastHit[16];
            for (int v = 0; v < height; v++)
                for (int u = 0; u < width; u++)
                {
                    // pixel centre in camera space (Unity: x right, y up, z forward), z = 1
                    var local = new Vector3((u + 0.5f - cx) / f, -(v + 0.5f - cy) / f, 1f);
                    float len = local.magnitude;
                    int n = Physics.RaycastNonAlloc(origin, rot * (local / len), hits, maxRange, ~0,
                                                    QueryTriggerInteraction.Ignore);
                    float best = float.MaxValue;
                    for (int i = 0; i < n; i++)
                    {
                        if (carrier != null && hits[i].collider.attachedArticulationBody == carrier) continue;
                        if (hits[i].distance < best) best = hits[i].distance;
                    }
                    if (best < float.MaxValue) depth[v * width + u] = best / len;   // distance along the optical axis
                }
            var bytes = new byte[depth.Length * 4];
            Buffer.BlockCopy(depth, 0, bytes, 0, bytes.Length);
            if (!BitConverter.IsLittleEndian) throw new InvalidOperationException("big-endian host");

            Vector3 Dir(Vector3 world) => ArticulationDescriber.ToRos(Quaternion.Inverse(root.rotation) * world);
            var result = new JObject
            {
                ["name"] = cameraName,
                ["width"] = width,
                ["height"] = height,
                ["fx"] = f, ["fy"] = f, ["cx"] = cx, ["cy"] = cy,
                ["frame"] = root.name,
                ["optical"] = new JObject
                {
                    ["origin"] = Arr(Dir(origin - root.position)),
                    ["x"] = Arr(Dir(rot * Vector3.right)),
                    ["y"] = Arr(Dir(rot * Vector3.down)),
                    ["z"] = Arr(Dir(rot * Vector3.forward)),
                },
                ["depth"] = Convert.ToBase64String(bytes),       // float32 little-endian, row-major, top row first
                ["depth_encoding"] = "32FC1",
            };
            if (colour)
            {
                try
                {
                    var rgb = RenderColour();
                    if (rgb != null) { result["rgb"] = Convert.ToBase64String(rgb); result["rgb_encoding"] = "rgb8"; }
                }
                catch (Exception e)
                {
                    result["rgb_error"] = e.Message;
                }
            }
            return result;
        }

        byte[] RenderColour()
        {
            if (_cam == null)
            {
                var go = new GameObject("RobotCamera render") { hideFlags = HideFlags.HideAndDontSave };
                go.transform.SetParent(transform, false);
                _cam = go.AddComponent<Camera>();
                _cam.enabled = false;
            }
            if (_rt == null || _rt.width != width || _rt.height != height)
            {
                if (_rt != null) _rt.Release();
                _rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            }
            _cam.fieldOfView = verticalFov;
            _cam.aspect = (float)width / height;
            _cam.nearClipPlane = 0.02f;
            _cam.farClipPlane = Mathf.Max(maxRange, 1f);
            _cam.targetTexture = _rt;
            // what a vision model should not see: the robot's own housing in front of the lens, and our markers
            var hidden = new System.Collections.Generic.List<Renderer>();
            var carrier = GetComponentInParent<ArticulationBody>();
            if (hideOwnLink && carrier != null)
                foreach (var r in carrier.GetComponentsInChildren<Renderer>())
                    if (r.enabled && r.GetComponentInParent<ArticulationBody>() == carrier) { r.enabled = false; hidden.Add(r); }
            if (hideMarkers)
            {
                // all scene line renderers - also the target axes, which are DontSave objects that
                // FindObjectsByType does not return - and the markers' handles
                foreach (var r in Resources.FindObjectsOfTypeAll<LineRenderer>())
                    if (r.enabled && r.gameObject.scene.IsValid() && r.gameObject.activeInHierarchy)
                    { r.enabled = false; hidden.Add(r); }
                foreach (var m in Resources.FindObjectsOfTypeAll<RemoteControlMarker>())
                    if (m.gameObject.scene.IsValid())
                        foreach (var r in m.GetComponentsInChildren<Renderer>())
                            if (r.enabled) { r.enabled = false; hidden.Add(r); }
            }
            try
            {
                _cam.Render();
            }
            finally
            {
                foreach (var r in hidden) if (r != null) r.enabled = true;
            }
            var prev = RenderTexture.active;
            RenderTexture.active = _rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            var raw = tex.GetRawTextureData();
            Destroy(tex);
            // Texture rows run bottom-up; images run top-down
            var flipped = new byte[raw.Length];
            int row = width * 3;
            for (int v = 0; v < height; v++)
                Buffer.BlockCopy(raw, (height - 1 - v) * row, flipped, v * row, row);
            return flipped;
        }

        void OnDestroy()
        {
            if (_rt != null) _rt.Release();
            if (_cam != null) Destroy(_cam.gameObject);
        }

        void OnDrawGizmosSelected()
        {
            if (!drawFrustum) return;
            Gizmos.color = Color.cyan;
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawFrustum(Vector3.zero, verticalFov, Mathf.Min(maxRange, 1.5f), 0.05f, (float)width / height);
        }
    }
}
