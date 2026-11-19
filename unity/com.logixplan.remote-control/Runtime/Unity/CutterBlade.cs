// A cutter tool's blade (put it on the cutter tool, e.g. Tool_Cutter): as the blade's tip - the tool's lowest point -
// passes over tape segments (objects named Tape_0, Tape_1 … from one end of a seam to the other, with a collider or
// just a mesh), they count as cut. The object the tape belongs to hears of it through a SetProperty(string, JToken)
// method of one of its components (a LogixPlan Carton Box: "tape.cut_progress" 0 … 1, its tape opens from Tape_0
// on); objects without one get their cut segments hidden. Uncut segments are counted from Tape_0: the progress is how
// far, without a gap.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    [AddComponentMenu("LogixPlan/Cutter Blade")]
    [DefaultExecutionOrder(130)]                     // after the tool has moved this step
    public sealed class CutterBlade : MonoBehaviour
    {
        [Tooltip("A tape segment is cut when the blade's tip passes this close to it (m)")]
        [Min(0f)] public float reach = 0.008f;
        [Tooltip("Name prefix of tape segments")]
        public string tapePrefix = "Tape";
        public bool logCuts = true;

        static readonly Regex Index = new Regex(@"(\d+)\s*$");
        const float Rescan = 2f;                         // s between looks for tape segments (boxes come and go)
        readonly Dictionary<Transform, HashSet<int>> _cut = new Dictionary<Transform, HashSet<int>>();
        readonly Dictionary<Transform, float> _progress = new Dictionary<Transform, float>();
        readonly List<Transform> _tape = new List<Transform>();
        float _scannedAt = float.NegativeInfinity;
        static readonly List<CutterBlade> _all = new List<CutterBlade>();

        void OnEnable() { if (!_all.Contains(this)) _all.Add(this); }
        void OnDisable() => _all.Remove(this);

        /// <summary>A tape segment's name: "Tape" (or a blade's tapePrefix) and its index (Tape_0, Tape_1 …).</summary>
        public static bool IsTapeName(string name) =>
            Index.IsMatch(name) && (name.StartsWith("Tape", System.StringComparison.OrdinalIgnoreCase) ||
                                    _all.Any(b => b != null && name.StartsWith(b.tapePrefix, System.StringComparison.OrdinalIgnoreCase)));

        /// <summary>How far each box's tape is cut (0 … 1), over every blade (scene snapshots).</summary>
        public static Dictionary<Transform, float> Progress()
        {
            var out_ = new Dictionary<Transform, float>();
            foreach (var b in _all)
                if (b != null)
                    foreach (var kv in b._progress)
                        if (kv.Key != null && (!out_.TryGetValue(kv.Key, out var p) || kv.Value > p)) out_[kv.Key] = kv.Value;
            return out_;
        }

        /// <summary>Put a box's tape back to `progress` cut (a scene snapshot restored): the blades remember it, and
        /// the box is told as when it was cut.</summary>
        public static void SetProgress(Transform owner, float progress)
        {
            if (owner == null) return;
            int total = 0;
            foreach (var t in owner.GetComponentsInChildren<Transform>(true))
                if (IsTapeName(t.name)) total = Mathf.Max(total, int.Parse(Index.Match(t.name).Groups[1].Value) + 1);
            int k = progress >= 0.999f ? total : Mathf.Clamp(Mathf.RoundToInt(progress * total + 0.01f - 0.5f), 0, total);
            foreach (var b in _all)
            {
                if (b == null) continue;
                b._cut[owner] = new HashSet<int>(Enumerable.Range(0, k));
                if (progress <= 0f) b._progress.Remove(owner); else b._progress[owner] = progress;
            }
            Tell(owner, "tape.cut_progress", progress);
        }

        /// <summary>The blade's tip: the middle of the tool's lowest face (world).</summary>
        public Vector3 Tip()
        {
            var rs = GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return transform.position;
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            return new Vector3(b.center.x, b.min.y, b.center.z);
        }

        bool IsTape(Transform t) =>
            t.name.StartsWith(tapePrefix, System.StringComparison.OrdinalIgnoreCase) && Index.IsMatch(t.name);

        void Scan()
        {
            _tape.Clear();
            var seen = new HashSet<Transform>();
            foreach (var mf in FindObjectsByType<MeshFilter>(FindObjectsSortMode.None))
                if (IsTape(mf.transform) && !mf.transform.IsChildOf(transform) && seen.Add(mf.transform)) _tape.Add(mf.transform);
            foreach (var c in FindObjectsByType<Collider>(FindObjectsSortMode.None))
                if (IsTape(c.transform) && !c.transform.IsChildOf(transform) && seen.Add(c.transform)) _tape.Add(c.transform);
            _scannedAt = Time.time;
        }

        /// <summary>How far `p` is from the tape segment's shape (its collider, else its mesh's box).</summary>
        static float Distance(Transform t, Vector3 p)
        {
            var c = t.GetComponent<Collider>();
            if (c != null && c.enabled) return Vector3.Distance(p, c.ClosestPoint(p));
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return Vector3.Distance(p, t.position);
            var b = mf.sharedMesh.bounds;
            var local = t.InverseTransformPoint(p);
            var closest = new Vector3(Mathf.Clamp(local.x, b.min.x, b.max.x), Mathf.Clamp(local.y, b.min.y, b.max.y),
                                      Mathf.Clamp(local.z, b.min.z, b.max.z));
            return Vector3.Distance(p, t.TransformPoint(closest));
        }

        void FixedUpdate()
        {
            if (Time.time - _scannedAt > Rescan) Scan();
            var tip = Tip();
            foreach (var t in _tape)
            {
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                if (Distance(t, tip) > reach) continue;
                var owner = Owner(t);
                if (owner == null) continue;
                if (!_cut.TryGetValue(owner, out var cut)) _cut[owner] = cut = new HashSet<int>();
                if (!cut.Add(int.Parse(Index.Match(t.name).Groups[1].Value))) continue;
                Report(owner, cut, t);
            }
        }

        void Report(Transform owner, HashSet<int> cut, Transform seg)
        {
            int total = 0;
            foreach (var t in owner.GetComponentsInChildren<Transform>(true))
                if (IsTape(t)) total = Mathf.Max(total, int.Parse(Index.Match(t.name).Groups[1].Value) + 1);
            if (total == 0) return;
            int k = 0;
            while (cut.Contains(k)) k++;                            // cut without a gap from Tape_0
            float progress = k >= total ? 1f : (k + 0.5f) / total - 0.01f;
            if (k == 0) progress = 0f;
            if (_progress.TryGetValue(owner, out var was) && progress <= was) return;
            _progress[owner] = progress;
            if (!Tell(owner, "tape.cut_progress", progress))
                foreach (var r in seg.GetComponentsInChildren<Renderer>()) r.enabled = false;   // no receiver: hide it
            if (logCuts) Debug.Log($"[CutterBlade] {owner.name}: tape cut {progress:P0}", owner);
        }

        /// <summary>The object the tape belongs to: the nearest object above it with a SetProperty method, else the
        /// tape's parent's parent (the flap's object).</summary>
        static Transform Owner(Transform tape)
        {
            for (var t = tape.parent; t != null; t = t.parent)
                foreach (var mb in t.GetComponents<MonoBehaviour>())
                    if (mb != null && Receiver(mb) != null) return t;
            return tape.parent != null && tape.parent.parent != null ? tape.parent.parent : tape.parent;
        }

        static MethodInfo Receiver(MonoBehaviour mb) =>
            mb.GetType().GetMethod("SetProperty", BindingFlags.Public | BindingFlags.Instance, null,
                                   new[] { typeof(string), typeof(JToken) }, null);

        static bool Tell(Transform owner, string property, float value)
        {
            foreach (var mb in owner.GetComponents<MonoBehaviour>())
            {
                var m = mb != null ? Receiver(mb) : null;
                if (m == null) continue;
                try
                {
                    m.Invoke(mb, new object[] { property, new JValue(value) });
                    return true;
                }
                catch (TargetInvocationException e)
                {
                    Debug.LogWarning($"[CutterBlade] {owner.name}: {property} = {value}: {e.InnerException?.Message}", owner);
                    return true;
                }
            }
            return false;
        }
    }
}
