using UnityEngine;

/// <summary>
/// Simple joint jogger for imported URDF robots.
/// In Play mode: Left/Right arrows cycle joints, Up/Down arrows drive the selected joint.
/// </summary>
public class RobotJogController : MonoBehaviour
{
    public float stiffness  = 10000f;
    public float damping    =   100f;
    public float forceLimit =  1000f;
    public float speed      =     1f; // m/s or rad/s target step per second

    private ArticulationBody[] _chain;
    private int _idx  = 1;
    private int _prev = -1;

    private static readonly Color _highlight = new Color(1f, 0.2f, 0.2f, 1f);

    void Start()
    {
        _chain = GetComponentsInChildren<ArticulationBody>();
        foreach (var ab in _chain)
        {
            if (ab.isRoot) continue;
            foreach (var drive in new[] { "x", "y", "z" })
            {
                ArticulationDrive d = drive == "x" ? ab.xDrive : drive == "y" ? ab.yDrive : ab.zDrive;
                d.stiffness  = stiffness;
                d.damping    = damping;
                d.forceLimit = forceLimit;
                if (drive == "x") ab.xDrive = d;
                else if (drive == "y") ab.yDrive = d;
                else ab.zDrive = d;
            }
        }
        for (int i = 0; i < _chain.Length; i++)
        {
            var ab = _chain[i];
            var d = ab.xDrive;
            Debug.Log($"[JogController] [{i}] {ab.name}  jointType={ab.jointType}  lower={d.lowerLimit:F3}  upper={d.upperLimit:F3}  stiff={d.stiffness}  damp={d.damping}");
        }
        if (_chain.Length > 1)
            Highlight(1);
    }

    void Update()
    {
        if (_chain == null || _chain.Length <= 1) return;

        if (Input.GetKeyDown(KeyCode.RightArrow))
            Highlight((_idx + 1) % _chain.Length == 0 ? 1 : (_idx + 1) % _chain.Length);
        else if (Input.GetKeyDown(KeyCode.LeftArrow))
            Highlight(_idx - 1 < 1 ? _chain.Length - 1 : _idx - 1);

        float dir = Input.GetAxis("Vertical");
        if (Mathf.Abs(dir) > 0.01f && _idx < _chain.Length)
        {
            var ab = _chain[_idx];
            var d  = ab.xDrive;
            float delta = dir * speed * Time.deltaTime;
            // Only clamp when limits are actually set (non-zero range)
            if (Mathf.Abs(d.upperLimit - d.lowerLimit) > 0.001f)
                d.target = Mathf.Clamp(d.target + delta, d.lowerLimit, d.upperLimit);
            else
                d.target += delta;
            ab.xDrive = d;
        }
    }

    void OnDrawGizmosSelected()
    {
        // Show joint info in editor even outside play mode
    }

    void OnGUI()
    {
        if (_chain == null) return;
        string name = _idx < _chain.Length ? _chain[_idx].name : "?";
        var s = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, fontSize = 14 };
        GUI.Label(new Rect(Screen.width / 2 - 300, 8,  600, 24), "← → select joint    ↑ ↓ jog", s);
        GUI.Label(new Rect(Screen.width / 2 - 300, 30, 600, 24), $"Selected: {name}  [{_idx}/{_chain.Length - 1}]", s);
    }

    private void Highlight(int newIdx)
    {
        if (_chain == null) return;
        if (_prev >= 0 && _prev < _chain.Length)
            foreach (var r in _chain[_prev].GetComponentsInChildren<Renderer>())
                r.material.color = Color.white;
        _idx = newIdx;
        _prev = _idx;
        if (_idx < _chain.Length)
            foreach (var r in _chain[_idx].GetComponentsInChildren<Renderer>())
                r.material.color = _highlight;
    }
}
