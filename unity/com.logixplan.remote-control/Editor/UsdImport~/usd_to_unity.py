#!/usr/bin/env python
"""
USD scene -> what Unity can import: the robots as URDF (kinematics, limits, visuals, collisions) and everything else
as one glTF (.glb). Any USD / Omniverse / Isaac Sim scene: units and up-axis are read from the stage, robots are found
from the physics joints (nothing is looked up by name).

    python usd_to_unity.py scene.usd OUT_DIR [--blender blender.exe] [--no-environment] [--name NAME]

OUT_DIR gets
    scene.json                      what is in it and where the robots stand (see below)
    robots/<name>/<name>.urdf       one per articulation, with meshes/*.stl (one per link, role and material)
    environment/<name>_environment.glb   the scene without the robots (Blender does the USD -> glTF part)
scene.json:  frame "z_up_meters" (positions in metres, Z up, right-handed: the stage's own units and up axis converted),
    robots: [{name, urdf, base_world_xyz, base_world_rpy, home_joint_angles_rad, link_world_xyz_zero, ...}], warnings.

Needs the usd-core Python package (installed into a private virtual environment on first use) and numpy; Blender (4.x
or newer) only for the environment.
"""
from __future__ import annotations

import argparse
import glob
import json
import math
import os
import re
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

HERE = Path(__file__).resolve().parent


def ensure_pxr() -> None:
    """usd-core + numpy: use them if importable, else make a private venv, install them, and run this script in it."""
    try:
        import numpy  # noqa: F401
        import pxr  # noqa: F401
        return
    except ImportError:
        pass
    base = Path(os.environ.get("LOCALAPPDATA") or Path.home() / ".cache") / "LogixPlan" / "usd-venv"
    py = base / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
    try:
        if not py.exists():
            print("PROGRESS creating a Python environment for USD (first time only) ...", flush=True)
            subprocess.check_call([sys.executable, "-m", "venv", str(base)])
        probe = subprocess.run([str(py), "-c", "import pxr, numpy"], capture_output=True)
        if probe.returncode != 0:
            print("PROGRESS installing usd-core (first time only; needs internet) ...", flush=True)
            subprocess.check_call([str(py), "-m", "pip", "install", "--quiet", "--disable-pip-version-check", "usd-core", "numpy"])
    except subprocess.CalledProcessError as exc:
        print(f"ERROR could not set up usd-core ({exc}). Python {sys.version.split()[0]} may be too old or too new for a "
              "usd-core wheel (3.9 to 3.13 have one): install a Python 3.12 and point Unity at it (EditorPrefs "
              "LogixPlan.UsdPython), or run: pip install usd-core numpy", flush=True)
        sys.exit(3)
    sys.exit(subprocess.call([str(py), str(Path(__file__).resolve())] + sys.argv[1:]))


if __name__ == "__main__":
    ensure_pxr()

import numpy as np  # noqa: E402
from pxr import Gf, Sdf, Usd, UsdGeom, UsdPhysics, UsdShade  # noqa: E402

WARNINGS: list = []


def warn(msg: str) -> None:
    WARNINGS.append(msg)
    print("WARNING", msg, flush=True)


def progress(msg: str) -> None:
    print("PROGRESS", msg, flush=True)


# ── small maths ───────────────────────────────────────────────────────────────

def M(g) -> np.ndarray:
    return np.array(g, dtype=float).T                      # pxr matrices are row-vector: column-vector 4x4


def rigid(m: np.ndarray) -> np.ndarray:
    """The pose of a transform without its scale (columns of the rotation normalised)."""
    out = np.eye(4)
    r = m[:3, :3].copy()
    s = np.linalg.norm(r, axis=0)
    s[s == 0] = 1.0
    out[:3, :3] = r / s
    out[:3, 3] = m[:3, 3]
    return out


def frame(pos, rot) -> np.ndarray:
    w, (x, y, z) = rot.GetReal(), rot.GetImaginary()
    n = math.sqrt(w * w + x * x + y * y + z * z) or 1.0
    w, x, y, z = w / n, x / n, y / n, z / n
    m = np.eye(4)
    m[:3, :3] = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                          [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                          [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
    m[:3, 3] = [float(pos[0]), float(pos[1]), float(pos[2])]
    return m


def rpy(R: np.ndarray):
    sy = math.hypot(R[0, 0], R[1, 0])
    if sy > 1e-9:
        return (math.atan2(R[2, 1], R[2, 2]), math.atan2(-R[2, 0], sy), math.atan2(R[1, 0], R[0, 0]))
    return (math.atan2(-R[1, 2], R[1, 1]), math.atan2(-R[2, 0], sy), 0.0)


def safe(name: str) -> str:
    return re.sub(r"[^A-Za-z0-9_]+", "_", name).strip("_") or "x"


def fmt(v) -> str:
    return " ".join(f"{float(x):.6f}" for x in v)


def unlimited(v) -> bool:
    return v is None or not math.isfinite(float(v)) or abs(float(v)) > 1e6


# ── the stage ─────────────────────────────────────────────────────────────────

def stage_to_scene(stage) -> np.ndarray:
    """4x4: the stage's frame -> Z-up, metres."""
    mpu = UsdGeom.GetStageMetersPerUnit(stage) or 0.01
    c = np.diag([mpu, mpu, mpu, 1.0])
    if UsdGeom.GetStageUpAxis(stage) == UsdGeom.Tokens.y:
        rot = np.eye(4)
        rot[:3, :3] = np.array([[1, 0, 0], [0, 0, -1], [0, 1, 0]])      # Y-up -> Z-up: (x, y, z) -> (x, -z, y)
        c = c @ rot
    return c


def instance_range(prim):
    return Usd.PrimRange(prim, Usd.TraverseInstanceProxies())


def targets(rel):
    return [str(t) for t in rel.GetTargets()]


class Articulation:
    def __init__(self):
        self.bodies: list = []                   # prim paths
        self.joints: list = []                   # (joint prim, parent path, child path, reversed)
        self.root = None
        self.owner = None                        # the prim that holds the robot (and only it)
        self.name = ""


def find_articulations(stage) -> list:
    bodies, joints = {}, []
    for prim in Usd.PrimRange(stage.GetPseudoRoot(), Usd.TraverseInstanceProxies()):
        if not prim.IsActive():
            continue
        if prim.HasAPI(UsdPhysics.RigidBodyAPI):
            bodies[str(prim.GetPath())] = prim
        if prim.IsA(UsdPhysics.Joint):
            joints.append(prim)
    adjacency = defaultdict(list)                # body -> [(joint, other body, joint's body0 is this body)]
    grounded = set()                             # bodies fixed to the world by a joint
    for j in joints:
        jt = UsdPhysics.Joint(j)
        t0, t1 = targets(jt.GetBody0Rel()), targets(jt.GetBody1Rel())
        b0 = t0[0] if t0 and t0[0] in bodies else None
        b1 = t1[0] if t1 and t1[0] in bodies else None
        if b0 and b1:
            adjacency[b0].append((j, b1, True))
            adjacency[b1].append((j, b0, False))
        elif b0 or b1:
            grounded.add(b0 or b1)
    out, seen = [], set()
    for start in sorted(adjacency):
        if start in seen:
            continue
        comp, stack = [], [start]
        while stack:
            b = stack.pop()
            if b in seen:
                continue
            seen.add(b)
            comp.append(b)
            stack.extend(o for _, o, _ in adjacency[b] if o not in seen)
        if len(comp) < 2:
            continue
        art = Articulation()
        art.bodies = sorted(comp)
        roots = [b for b in art.bodies if b in grounded] or \
                [b for b in art.bodies if all(f for _, _, f in adjacency[b])] or [art.bodies[0]]
        art.root = roots[0]
        visited, queue = {art.root}, [art.root]
        used = set()
        while queue:
            p = queue.pop(0)
            for j, other, p_is_body0 in adjacency[p]:
                if str(j.GetPath()) in used:
                    continue
                used.add(str(j.GetPath()))
                if other in visited:
                    warn(f"{j.GetPath()}: closes a loop - left out (URDF has no closed chains)")
                    continue
                visited.add(other)
                art.joints.append((j, p, other, not p_is_body0))
                queue.append(other)
        out.append(art)
    return out


def mesh_count(prim) -> int:
    return sum(1 for d in instance_range(prim) if d.IsA(UsdGeom.Mesh))


def name_articulations(stage, arts: list) -> None:
    """The prim that holds a robot = the highest ancestor of its bodies that adds no geometry (and no other robot)."""
    for art in arts:
        paths = [Sdf.Path(b) for b in art.bodies]
        common = paths[0]
        for p in paths[1:]:
            common = common.GetCommonPrefix(p)
        prim = stage.GetPrimAtPath(common)
        count = mesh_count(prim)
        others = [b for a in arts if a is not art for b in a.bodies]
        while True:
            parent = prim.GetParent()
            if not parent or not parent.IsValid() or parent.GetPath() == Sdf.Path.absoluteRootPath:
                break
            if any(Sdf.Path(b).HasPrefix(parent.GetPath()) for b in others) or mesh_count(parent) != count:
                break
            prim = parent
        art.owner = str(prim.GetPath())
    names = {}
    for art in arts:
        base = safe(Sdf.Path(art.owner).name)
        names[base] = names.get(base, 0) + 1
        art.name = base if names[base] == 1 else f"{base}_{names[base]}"


# ── materials, meshes ─────────────────────────────────────────────────────────

GREY = ("default", (0.6, 0.6, 0.6))


def material_of(mesh):
    colour, name = None, "default"
    try:
        bound, _ = UsdShade.MaterialBindingAPI(mesh).ComputeBoundMaterial()
    except Exception:
        bound = None
    if bound:
        name = safe(bound.GetPrim().GetName())
        for child in Usd.PrimRange(bound.GetPrim(), Usd.TraverseInstanceProxies()):
            if not child.IsA(UsdShade.Shader):
                continue
            sh = UsdShade.Shader(child)
            for key in ("diffuseColor", "diffuse_color_constant", "base_color", "baseColor", "diffuse_tint"):
                inp = sh.GetInput(key)
                if inp and colour is None and inp.Get() is not None and not inp.HasConnectedSource():
                    v = inp.Get()
                    colour = (float(v[0]), float(v[1]), float(v[2]))
    if colour is None:
        dc = UsdGeom.PrimvarsAPI(mesh).GetPrimvar("displayColor")
        v = dc.Get() if dc else None
        if v is not None and len(v):
            colour, name = (float(v[0][0]), float(v[0][1]), float(v[0][2])), "displaycolor"
    return (name, colour) if colour else GREY


def triangles(mesh):
    pts = np.array(mesh.GetPointsAttr().Get() or [], dtype=float).reshape(-1, 3)
    counts = np.array(mesh.GetFaceVertexCountsAttr().Get() or [], dtype=int)
    idx = np.array(mesh.GetFaceVertexIndicesAttr().Get() or [], dtype=int)
    if len(pts) == 0 or len(counts) == 0:
        return pts, np.zeros((0, 3), dtype=int)
    tris, o = [], 0
    for c in counts:
        for k in range(1, c - 1):
            tris.append((idx[o], idx[o + k], idx[o + k + 1]))
        o += c
    tris = np.array(tris, dtype=int).reshape(-1, 3)
    if mesh.GetOrientationAttr().Get() == "leftHanded":
        tris = tris[:, ::-1]
    return pts, tris


def write_stl(path, verts, tris) -> None:
    v = verts[tris]
    n = np.cross(v[:, 1] - v[:, 0], v[:, 2] - v[:, 0])
    ln = np.linalg.norm(n, axis=1, keepdims=True)
    n = np.divide(n, ln, out=np.zeros_like(n), where=ln > 1e-20)
    rec = np.zeros(len(tris), dtype=[("n", "<f4", 3), ("v", "<f4", (3, 3)), ("a", "<u2")])
    rec["n"], rec["v"] = n, v
    with open(path, "wb") as f:
        f.write(b"usd_to_unity".ljust(80, b" "))
        f.write(struct.pack("<I", len(tris)))
        f.write(rec.tobytes())


def is_collision_mesh(prim, body_prim) -> bool:
    p = prim
    while p and p.IsValid() and p.GetPath() != body_prim.GetPath():
        if re.match(r"collision", p.GetName(), re.I):
            return True
        p = p.GetParent()
    return False


# ── the parts of a link: a gripper, a tool, a tool frame ──────────────────────────────────────────────────────

# An Xform below a link that is not a rigid body itself and holds geometry (a gripper, a welding gun) - or is named like
# a tool frame (tool0, TcpLink, flange) - becomes a link of its own, fixed to the one above it: a robot's tool stays a
# separate named object in Unity (the Toolbox finds its frame, a suction gripper can be switched), not merged into the
# link's mesh.
FRAME_NAME = re.compile(r"^(tool\d*|tcp\w*|\w*tcp(link)?|flange|ee|eef|end_?effector|mount\w*)$", re.I)
SKIP_PART = re.compile(r"^(visuals?|collisions?|looks|joints|geometry|materials?|materiallibrary|meshes?|geom\w*|shapes?)$", re.I)


def under_collision(prim, stop_path) -> bool:
    p = prim
    while p and p.IsValid() and p.GetPath() != stop_path:
        if re.match(r"collision", p.GetName(), re.I):
            return True
        p = p.GetParent()
    return False


def exportable_mesh(prim, stop_path) -> bool:
    """Would this mesh become geometry of its link: a collision mesh, or a visible one that is not a guide / proxy."""
    if not prim.IsA(UsdGeom.Mesh):
        return False
    if under_collision(prim, stop_path):
        return True
    img = UsdGeom.Imageable(prim)
    return not (img.ComputeVisibility() == UsdGeom.Tokens.invisible or img.GetPurposeAttr().Get() in ("guide", "proxy"))


def find_parts(body_prim, body_set) -> list:
    """[(part prim, parent path)] below a link, parents first."""
    found = []
    top = body_prim.GetPath()

    def has_geometry(prim) -> bool:
        return any(exportable_mesh(d, top) for d in instance_range(prim))

    def walk(prim, parent_path: str) -> None:
        for child in prim.GetFilteredChildren(Usd.TraverseInstanceProxies()):
            cp = str(child.GetPath())
            if (cp in body_set or not child.IsActive() or child.IsA(UsdGeom.Mesh) or not child.IsA(UsdGeom.Xformable)
                    or SKIP_PART.match(child.GetName())):
                continue
            if has_geometry(child) or FRAME_NAME.match(child.GetName()):
                found.append((child, parent_path))
                walk(child, cp)
            else:
                walk(child, parent_path)

    walk(body_prim, str(top))
    return found


# ── one robot -> URDF ─────────────────────────────────────────────────────────

def export_robot(stage, cache, art: Articulation, out_dir: Path, c_scene: np.ndarray) -> dict:
    mpu = UsdGeom.GetStageMetersPerUnit(stage) or 0.01
    name = art.name
    folder = out_dir / "robots" / name
    (folder / "meshes").mkdir(parents=True, exist_ok=True)
    body_prims = {b: stage.GetPrimAtPath(b) for b in art.bodies}
    link_of, used = {}, set()
    for b in art.bodies:
        base = safe(body_prims[b].GetName())
        n, k = base, 1
        while n in used:
            k += 1
            n = f"{base}_{k}"
        used.add(n)
        link_of[b] = n
    body_set = set(art.bodies)
    node_prims = dict(body_prims)                  # bodies and parts: path -> prim (the frame their geometry is in)
    tool_parts = []                                # (path, parent path), parents first
    for b in art.bodies:
        for part_prim, parent_path in find_parts(body_prims[b], body_set):
            pp = str(part_prim.GetPath())
            base = safe(part_prim.GetName())
            n, k = base, 1
            while n in used:
                k += 1
                n = f"{base}_{k}"
            used.add(n)
            link_of[pp] = n
            node_prims[pp] = part_prim
            tool_parts.append((pp, parent_path))

    def W(prim):
        return M(cache.GetLocalToWorldTransform(prim))

    # meshes -> (link, role, material)
    groups = defaultdict(list)
    colours = {}
    owner = stage.GetPrimAtPath(art.owner)
    n_mesh = 0
    for prim in instance_range(owner):
        if not prim.IsA(UsdGeom.Mesh):
            continue
        body, p = None, prim.GetParent()
        while p and p.IsValid():
            if str(p.GetPath()) in node_prims:
                body = str(p.GetPath())
                break
            p = p.GetParent()
        body = body or art.root
        collision = is_collision_mesh(prim, node_prims[body])
        img = UsdGeom.Imageable(prim)
        if not collision and (img.ComputeVisibility() == UsdGeom.Tokens.invisible
                              or img.GetPurposeAttr().Get() in ("guide", "proxy")):
            continue
        pts, tris = triangles(UsdGeom.Mesh(prim))
        if len(tris) == 0:
            continue
        to_link = np.linalg.inv(rigid(W(node_prims[body]))) @ W(prim)
        verts = (np.c_[pts, np.ones(len(pts))] @ to_link.T)[:, :3] * mpu
        if collision:
            key = (link_of[body], "collision", "collision")
        else:
            mname, colour = material_of(UsdGeom.Mesh(prim))
            colours[mname] = colour
            key = (link_of[body], "visual", mname)
        groups[key].append((verts, tris))
        n_mesh += 1

    urdf = ET.Element("robot", name=name)
    used_mats = {}
    for b in list(art.bodies) + [pp for pp, _ in tool_parts]:
        link = ET.SubElement(urdf, "link", name=link_of[b])
        mass_attr = node_prims[b].GetAttribute("physics:mass")
        mass = float(mass_attr.Get()) if mass_attr and mass_attr.Get() else 0.0
        mass = mass if mass > 0 else (1.0 if b in body_set else 0.05)
        inertial = ET.SubElement(link, "inertial")
        ET.SubElement(inertial, "origin", xyz="0 0 0", rpy="0 0 0")
        ET.SubElement(inertial, "mass", value=f"{mass:.5f}")
        i = max(1e-3, mass * 0.01)
        ET.SubElement(inertial, "inertia", ixx=f"{i:.6f}", ixy="0", ixz="0", iyy=f"{i:.6f}", iyz="0", izz=f"{i:.6f}")
        for (ln, role, mat), parts in sorted((k, v) for k, v in groups.items() if k[0] == link_of[b]):
            verts = np.vstack([v for v, _ in parts])
            offs, tl = 0, []
            for v, t in parts:
                tl.append(t + offs)
                offs += len(v)
            fname = f"{ln}__{mat}.stl"
            write_stl(folder / "meshes" / fname, verts, np.vstack(tl))
            if role == "collision":
                col = ET.SubElement(link, "collision", name=f"{ln}_collision")
                ET.SubElement(col, "origin", xyz="0 0 0", rpy="0 0 0")
                ET.SubElement(ET.SubElement(col, "geometry"), "mesh", filename=f"meshes/{fname}")
            else:
                vis = ET.SubElement(link, "visual", name=f"{ln}_{mat}")
                ET.SubElement(vis, "origin", xyz="0 0 0", rpy="0 0 0")
                ET.SubElement(ET.SubElement(vis, "geometry"), "mesh", filename=f"meshes/{fname}")
                ET.SubElement(vis, "material", name=f"{name}_{mat}")
                used_mats[f"{name}_{mat}"] = colours[mat]
    for mname, col in used_mats.items():
        ET.SubElement(ET.SubElement(urdf, "material", name=mname), "color", rgba=f"{col[0]:.4f} {col[1]:.4f} {col[2]:.4f} 1")

    # joints
    fk_zero, fk_home = {art.root: rigid(W(body_prims[art.root]))}, {art.root: rigid(W(body_prims[art.root]))}
    home, check, joint_info = {}, [], []
    for j, par, child, reversed_ in art.joints:
        jt = UsdPhysics.Joint(j)
        p0, r0 = jt.GetLocalPos0Attr().Get(), jt.GetLocalRot0Attr().Get()
        p1, r1 = jt.GetLocalPos1Attr().Get(), jt.GetLocalRot1Attr().Get()
        F0, F1 = frame(p0, r0), frame(p1, r1)
        Fp, Fc = (F1, F0) if reversed_ else (F0, F1)            # the joint's frame in the parent, in the child
        zero = Fp @ np.linalg.inv(Fc)                             # the child's frame in the parent's at joint value 0
        jname = safe(j.GetName())
        sign = -1.0 if reversed_ else 1.0
        if j.IsA(UsdPhysics.RevoluteJoint):
            rj = UsdPhysics.RevoluteJoint(j)
            axis_name, lo, hi = rj.GetAxisAttr().Get(), rj.GetLowerLimitAttr().Get(), rj.GetUpperLimitAttr().Get()
            if unlimited(lo) or unlimited(hi):
                jtype, lower, upper = "continuous", 0.0, 0.0
            else:
                lower, upper = sorted((math.radians(sign * lo), math.radians(sign * hi)))
                jtype = "revolute"
        elif j.IsA(UsdPhysics.PrismaticJoint):
            pj = UsdPhysics.PrismaticJoint(j)
            axis_name, lo, hi = pj.GetAxisAttr().Get(), pj.GetLowerLimitAttr().Get(), pj.GetUpperLimitAttr().Get()
            jtype = "prismatic"
            if unlimited(lo) or unlimited(hi):
                lower, upper = -10.0, 10.0
                warn(f"{j.GetPath()}: prismatic joint without limits - exported as +-10 m")
            else:
                lower, upper = sorted((sign * lo * mpu, sign * hi * mpu))
        else:
            axis_name, jtype, lower, upper = None, "fixed", 0.0, 0.0
            if not j.IsA(UsdPhysics.FixedJoint):
                warn(f"{j.GetPath()}: {j.GetTypeName()} has no URDF equivalent - exported as a fixed joint")
        axis = Fc[:3, :3] @ np.array({"X": [1, 0, 0], "Y": [0, 1, 0], "Z": [0, 0, 1]}.get(axis_name, [1, 0, 0]), dtype=float)
        je = ET.SubElement(urdf, "joint", name=jname, type=jtype)
        ET.SubElement(je, "parent", link=link_of[par])
        ET.SubElement(je, "child", link=link_of[child])
        ET.SubElement(je, "origin", xyz=fmt(zero[:3, 3] * mpu), rpy=fmt(rpy(zero[:3, :3])))
        rel_now = np.linalg.inv(rigid(W(body_prims[par]))) @ rigid(W(body_prims[child]))
        delta = np.linalg.inv(zero) @ rel_now
        theta = 0.0
        if jtype != "fixed":
            ET.SubElement(je, "axis", xyz=fmt(axis))
            if jtype != "continuous":
                vel_attr = j.GetAttribute("physxJoint:maxJointVelocity")
                vmax = float(vel_attr.Get()) if vel_attr and vel_attr.Get() else 180.0
                vmax = math.radians(vmax) if jtype == "revolute" else 1.0
                ET.SubElement(je, "limit", lower=f"{lower:.6f}", upper=f"{upper:.6f}", effort="5000", velocity=f"{vmax:.4f}")
            else:
                ET.SubElement(je, "limit", effort="5000", velocity="3.14")
            ET.SubElement(je, "dynamics", damping="1.0", friction="0.0")
            if jtype in ("revolute", "continuous"):
                skew = np.array([delta[2, 1] - delta[1, 2], delta[0, 2] - delta[2, 0], delta[1, 0] - delta[0, 1]]) / 2.0
                theta = math.atan2(float(skew @ axis), (np.trace(delta[:3, :3]) - 1) / 2.0)
            else:
                theta = float(delta[:3, 3] @ axis) * mpu
            home[jname] = theta
        else:
            home[jname] = 0.0
        # the URDF's own forward kinematics against the scene
        rj_ = np.eye(4)
        if jtype in ("revolute", "continuous"):
            a = axis / (np.linalg.norm(axis) or 1.0)
            K = np.array([[0, -a[2], a[1]], [a[2], 0, -a[0]], [-a[1], a[0], 0]])
            rj_[:3, :3] = np.eye(3) + math.sin(theta) * K + (1 - math.cos(theta)) * (K @ K)
        elif jtype == "prismatic":
            rj_[:3, 3] = axis * (theta / mpu)
        fk_zero[child] = fk_zero[par] @ zero
        fk_home[child] = fk_home[par] @ zero @ rj_
        world = rigid(W(body_prims[child]))
        check.append(float(np.linalg.norm(fk_home[child][:3, 3] - world[:3, 3])) * mpu
                     + float(np.linalg.norm(fk_home[child][:3, :3] - world[:3, :3])))
        joint_info.append({"name": jname, "type": jtype, "parent": link_of[par], "child": link_of[child]})
    for pp, parent_path in tool_parts:                             # tools and frames: fixed to the link above
        rel = np.linalg.inv(rigid(W(node_prims[parent_path]))) @ rigid(W(node_prims[pp]))
        je = ET.SubElement(urdf, "joint", name=f"{link_of[pp]}_fixed", type="fixed")
        ET.SubElement(je, "parent", link=link_of[parent_path])
        ET.SubElement(je, "child", link=link_of[pp])
        ET.SubElement(je, "origin", xyz=fmt(rel[:3, 3] * mpu), rpy=fmt(rpy(rel[:3, :3])))
        fk_zero[pp] = fk_zero[parent_path] @ rel
    worst = max(check) if check else 0.0
    if worst > 0.005:
        warn(f"{name}: the URDF's forward kinematics differ from the scene by up to {worst:.4f} (m / unit rotation) - "
             "the joint frames of this robot use a convention this converter does not read the same way")

    ET.indent(urdf)
    urdf_path = folder / f"{name}.urdf"
    ET.ElementTree(urdf).write(urdf_path, encoding="utf-8", xml_declaration=True)
    base_world = c_scene @ rigid(W(body_prims[art.root]))
    return {
        "name": name, "urdf": f"robots/{name}/{name}.urdf", "usd_path": art.owner, "base_link": link_of[art.root],
        "base_world_xyz": [round(float(v), 6) for v in base_world[:3, 3]],
        "base_world_rpy": [round(float(v), 6) for v in rpy(base_world[:3, :3])],
        "home_joint_angles_rad": {k: round(v, 6) for k, v in home.items()},
        "link_world_xyz_zero": {link_of[b]: [round(float(v), 6) for v in (c_scene @ fk_zero[b])[:3, 3]] for b in fk_zero},
        "joints": joint_info, "links": list(link_of.values()), "meshes": n_mesh, "fk_error": round(worst, 8),
        "parts": [{"name": link_of[pp], "parent": link_of[par], "usd_path": pp} for pp, par in tool_parts],
    }


# ── Omniverse MDL materials -> UsdPreviewSurface (what Blender reads) ───────────────────────────────────────────

def convert_mdl_materials(layer) -> dict:
    """Omniverse materials (OmniPBR and friends) are MDL: Blender reads UsdPreviewSurface only, so their colours and
    textures would be lost. Adds a UsdPreviewSurface network next to the MDL one (diffuse colour / texture, metallic,
    roughness, ORM and normal maps, emission, opacity, UV scale) on a stage over the flattened `layer`."""
    stage = Usd.Stage.Open(layer)
    mats = []

    def visit(p):
        if p.IsPrimPath():
            spec = layer.GetPrimAtPath(p)
            if spec and spec.typeName == "Material":
                mats.append(p)
    layer.Traverse(Sdf.Path.absoluteRootPath, visit)
    stats = {"materials": 0, "converted": 0, "textures": 0, "skipped": 0}
    # materials inside instances cannot be edited: un-instance the branches that hold them (top-down)
    ancestors = sorted({a for p in mats for a in p.GetParentPath().GetPrefixes()}, key=lambda a: a.pathElementCount)
    for a in ancestors:
        prim = stage.GetPrimAtPath(a)
        if prim and prim.IsValid() and prim.IsInstanceable():
            prim.SetInstanceable(False)
    for path in mats:
        prim = stage.GetPrimAtPath(path)
        if not prim or not prim.IsValid():
            continue
        stats["materials"] += 1
        material = UsdShade.Material(prim)
        surface = material.GetSurfaceOutput()
        if surface and surface.HasConnectedSource():
            src = surface.GetConnectedSource()
            if src and src[0] and UsdShade.Shader(src[0].GetPrim()).GetIdAttr().Get() == "UsdPreviewSurface":
                continue                                           # already readable
        shader = None
        for child in Usd.PrimRange(prim):
            if child.IsA(UsdShade.Shader) and (child.GetAttribute("info:mdl:sourceAsset").HasValue()
                                               or UsdShade.Shader(child).GetIdAttr().Get() in (None, "")):
                shader = UsdShade.Shader(child)
                break
        if shader is None:
            stats["skipped"] += 1
            continue

        def val(name, default=None):
            inp = shader.GetInput(name)
            return inp.Get() if inp is not None and inp.Get() is not None else default

        def tex_path(name):
            v = val(name)
            if isinstance(v, Sdf.AssetPath) and (v.resolvedPath or v.path):
                return (v.resolvedPath or v.path).replace(chr(92), "/")
            return None

        pbr = UsdShade.Shader.Define(stage, path.AppendChild("PreviewSurface_LogixPlan"))
        pbr.CreateIdAttr("UsdPreviewSurface")
        converted = False

        def texture(name, file, colorspace, scale=None, bias=None, tile=None, channels=("rgb",)):
            uv = UsdShade.Shader.Define(stage, path.AppendChild(f"Tex_{name}"))
            uv.CreateIdAttr("UsdUVTexture")
            uv.CreateInput("file", Sdf.ValueTypeNames.Asset).Set(Sdf.AssetPath(file))
            uv.CreateInput("sourceColorSpace", Sdf.ValueTypeNames.Token).Set(colorspace)
            uv.CreateInput("wrapS", Sdf.ValueTypeNames.Token).Set("repeat")
            uv.CreateInput("wrapT", Sdf.ValueTypeNames.Token).Set("repeat")
            if scale is not None:
                uv.CreateInput("scale", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(*scale))
            if bias is not None:
                uv.CreateInput("bias", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(*bias))
            if tile is not None and (abs(tile[0] - 1) > 1e-6 or abs(tile[1] - 1) > 1e-6):
                reader = UsdShade.Shader.Define(stage, path.AppendChild(f"ST_{name}"))
                reader.CreateIdAttr("UsdPrimvarReader_float2")
                reader.CreateInput("varname", Sdf.ValueTypeNames.Token).Set("st")
                reader.CreateOutput("result", Sdf.ValueTypeNames.Float2)
                tr = UsdShade.Shader.Define(stage, path.AppendChild(f"Tf_{name}"))
                tr.CreateIdAttr("UsdTransform2d")
                tr.CreateInput("in", Sdf.ValueTypeNames.Float2).ConnectToSource(reader.ConnectableAPI(), "result")
                tr.CreateInput("scale", Sdf.ValueTypeNames.Float2).Set(Gf.Vec2f(float(tile[0]), float(tile[1])))
                tr.CreateOutput("result", Sdf.ValueTypeNames.Float2)
                uv.CreateInput("st", Sdf.ValueTypeNames.Float2).ConnectToSource(tr.ConnectableAPI(), "result")
            for chan in channels:
                uv.CreateOutput(chan, Sdf.ValueTypeNames.Float3 if chan == "rgb" else Sdf.ValueTypeNames.Float)
            stats["textures"] += 1
            return uv

        tile = val("texture_scale")
        tile = (float(tile[0]), float(tile[1])) if tile is not None else None
        diffuse_tex = tex_path("diffuse_texture")
        colour = val("diffuse_color_constant") or val("diffuse_tint") or Gf.Vec3f(0.8, 0.8, 0.8)
        if diffuse_tex and os.path.exists(diffuse_tex):
            tint = val("diffuse_tint")
            scale = (float(tint[0]), float(tint[1]), float(tint[2]), 1.0) if tint is not None else None
            uv = texture("diffuse", diffuse_tex, "sRGB", scale=scale, tile=tile)
            pbr.CreateInput("diffuseColor", Sdf.ValueTypeNames.Color3f).ConnectToSource(uv.ConnectableAPI(), "rgb")
            converted = True
        else:
            pbr.CreateInput("diffuseColor", Sdf.ValueTypeNames.Color3f).Set(Gf.Vec3f(float(colour[0]), float(colour[1]), float(colour[2])))
            converted = converted or val("diffuse_color_constant") is not None
        orm = tex_path("ORM_texture")
        if orm and os.path.exists(orm):
            uv = texture("orm", orm, "raw", tile=tile, channels=("r", "g", "b"))
            for chan, target in (("g", "roughness"), ("b", "metallic"), ("r", "occlusion")):
                pbr.CreateInput(target, Sdf.ValueTypeNames.Float).ConnectToSource(uv.ConnectableAPI(), chan)
            converted = True
        else:
            pbr.CreateInput("metallic", Sdf.ValueTypeNames.Float).Set(float(val("metallic_constant", 0.0)))
            pbr.CreateInput("roughness", Sdf.ValueTypeNames.Float).Set(float(val("reflection_roughness_constant", 0.5)))
        normal = tex_path("normalmap_texture")
        if normal and os.path.exists(normal):
            uv = texture("normal", normal, "raw", scale=(2, 2, 2, 1), bias=(-1, -1, -1, 0), tile=tile)
            pbr.CreateInput("normal", Sdf.ValueTypeNames.Normal3f).ConnectToSource(uv.ConnectableAPI(), "rgb")
        if val("enable_emission", False):
            ec = tex_path("emissive_color_texture")
            if ec and os.path.exists(ec):
                uv = texture("emissive", ec, "sRGB", tile=tile)
                pbr.CreateInput("emissiveColor", Sdf.ValueTypeNames.Color3f).ConnectToSource(uv.ConnectableAPI(), "rgb")
            else:
                e = val("emissive_color", Gf.Vec3f(0, 0, 0))
                pbr.CreateInput("emissiveColor", Sdf.ValueTypeNames.Color3f).Set(Gf.Vec3f(float(e[0]), float(e[1]), float(e[2])))
        if val("enable_opacity", False):
            pbr.CreateInput("opacity", Sdf.ValueTypeNames.Float).Set(float(val("opacity_constant", 1.0)))
        pbr.CreateOutput("surface", Sdf.ValueTypeNames.Token)
        material.CreateSurfaceOutput().ConnectToSource(pbr.ConnectableAPI(), "surface")
        if converted:
            stats["converted"] += 1
    stats["stage"] = stage
    return stats


# ── a few objects of the scene, to check the import against ────────────────────────────────────────────────

def env_landmarks(stage, cache, arts: list, c_scene: np.ndarray, count: int = 6) -> list:
    """Large, uniquely named meshes of the scene (not robots) with where their bounding box centre is (Z-up, metres): the
    Unity import compares them with the building it imported - a rotated or mirrored environment shows at once."""
    skip = tuple(a.owner for a in arts)
    names = defaultdict(int)
    found = []
    for prim in instance_range(stage.GetPseudoRoot()):
        if not prim.IsA(UsdGeom.Mesh) or str(prim.GetPath()).startswith(skip) if skip else not prim.IsA(UsdGeom.Mesh):
            continue
        img = UsdGeom.Imageable(prim)
        if img.ComputePurpose() not in ("default", "render") or img.ComputeVisibility() == UsdGeom.Tokens.invisible:
            continue
        names[prim.GetName()] += 1
        pts = np.array(UsdGeom.Mesh(prim).GetPointsAttr().Get() or [], dtype=float).reshape(-1, 3)
        if len(pts) < 8:
            continue
        w = (np.c_[pts, np.ones(len(pts))] @ M(cache.GetLocalToWorldTransform(prim)).T)[:, :3]
        lo, hi = w.min(axis=0), w.max(axis=0)
        found.append((float(np.linalg.norm((hi - lo) * 1.0)), prim.GetName(), (lo + hi) / 2))
    out = []
    mpu = UsdGeom.GetStageMetersPerUnit(stage) or 0.01
    for diag, name, centre in sorted(found, key=lambda f: -f[0]):
        if names[name] != 1 or diag * mpu > 150.0 or diag * mpu < 0.3:
            continue
        c = (c_scene @ np.append(centre, 1.0))[:3]
        out.append({"name": name, "center_xyz": [round(float(v), 4) for v in c]})
        if len(out) >= count:
            break
    return out


# ── the rest of the scene ─────────────────────────────────────────────────────

def find_blenders(explicit: str | None) -> list:
    found = []
    if explicit:
        found.append(explicit)
    if os.environ.get("BLENDER"):
        found.append(os.environ["BLENDER"])
    pats = [r"C:\Program Files\Blender Foundation\Blender *\blender.exe", r"D:\Program Files\Blender Foundation\Blender *\blender.exe",
            r"C:\Program Files (x86)\Blender Foundation\Blender *\blender.exe",
            "/Applications/Blender.app/Contents/MacOS/Blender", "/usr/bin/blender", "/snap/bin/blender", "/usr/local/bin/blender"]
    cand = []
    for pat in pats:
        cand += glob.glob(pat)

    def version(p):
        m = re.search(r"Blender (\d+)\.(\d+)", p)
        return (int(m.group(1)), int(m.group(2))) if m else (0, 0)
    # 4.x first, newest of them: a 5.0.1 glTF exporter fails on lights; any version works, this is only the order tried
    cand.sort(key=lambda p: (version(p)[0] >= 5, tuple(-v for v in version(p))))
    return found + [c for c in cand if c not in found]


def export_environment(stage, arts: list, src: str, out_dir: Path, name: str, blender: str | None) -> dict | None:
    mpu = UsdGeom.GetStageMetersPerUnit(stage) or 0.01
    (out_dir / "environment").mkdir(parents=True, exist_ok=True)
    glb = out_dir / "environment" / f"{name}_environment.glb"
    with tempfile.TemporaryDirectory() as tmp:
        for art in arts:
            prim = stage.GetPrimAtPath(art.owner)
            if prim and prim.IsValid():
                prim.SetActive(False)
        # always through a copy without the robots (a flattened composition: one file, nothing to resolve); the units are
        # scaled by blender_export.py, so Blender is told 1.0 here
        UsdGeom.SetStageMetersPerUnit(stage, 1.0)
        UsdGeom.SetStageUpAxis(stage, UsdGeom.GetStageUpAxis(stage))
        env_usd = str(Path(tmp) / "environment.usdc")
        progress("writing the scene" + (" without the robots" if arts else "") + " ...")
        flat = stage.Flatten()
        try:
            conv = convert_mdl_materials(flat)
            progress(f"materials: {conv['converted']} Omniverse (MDL) materials converted, {conv['textures']} textures")
            conv["stage"].GetRootLayer().Export(env_usd)
        except Exception as exc:                                    # keep going with the plain flattened scene
            warn(f"the Omniverse materials were not converted ({exc}); colours come from what Blender can read")
            flat.Export(env_usd)
        script = HERE / "blender_export.py"
        errors = []
        for exe in find_blenders(blender):
            if not Path(exe).exists():
                continue
            progress(f"Blender: {exe} ...")
            r = subprocess.run([exe, "--background", "--factory-startup", "--python", str(script), "--", env_usd, str(glb),
                                repr(mpu)],
                               capture_output=True, text=True, timeout=3600)
            result = next((l for l in r.stdout.splitlines() if l.startswith("RESULT ")), None)
            if r.returncode == 0 and result and glb.exists():
                return json.loads(result[len("RESULT "):])
            errors.append(f"{exe}: " + (r.stderr or r.stdout)[-300:].strip().replace("\n", " | "))
        warn("the environment was not exported: " + ("; ".join(errors) if errors else "Blender was not found "
             "(install Blender 4.x or newer, or pass --blender / set the BLENDER environment variable)"))
        return None


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("usd")
    ap.add_argument("out")
    ap.add_argument("--blender", default=None)
    ap.add_argument("--no-environment", action="store_true", help="robots only (no Blender needed)")
    ap.add_argument("--name", default=None)
    args = ap.parse_args()

    src = str(Path(args.usd).resolve())
    out_dir = Path(args.out).resolve()
    name = safe(args.name or Path(src).stem)
    out_dir.mkdir(parents=True, exist_ok=True)

    progress("opening the USD ...")
    stage = Usd.Stage.Open(src)
    if not stage:
        print("ERROR cannot open", src, flush=True)
        return 2
    cache = UsdGeom.XformCache(Usd.TimeCode.Default())
    c_scene = stage_to_scene(stage)
    mpu = UsdGeom.GetStageMetersPerUnit(stage)
    up = UsdGeom.GetStageUpAxis(stage)
    if not stage.HasAuthoredMetadata("metersPerUnit"):
        warn("the stage has no metersPerUnit: 0.01 (centimetres, the USD default) is assumed")
    progress("looking for robots (physics joints) ...")
    arts = find_articulations(stage)
    name_articulations(stage, arts)
    progress(f"{len(arts)} robot(s) found: {', '.join(a.name for a in arts) or 'none'}")

    robots = []
    for art in arts:
        progress(f"exporting robot {art.name} ({len(art.bodies)} links, {len(art.joints)} joints) ...")
        robots.append(export_robot(stage, cache, art, out_dir, c_scene))

    env_stats = None
    if not args.no_environment:
        progress("exporting the scene ...")
        env_stats = export_environment(stage, arts, src, out_dir, name, args.blender)

    landmarks = env_landmarks(stage, cache, arts, c_scene) if env_stats is not None else []
    manifest = {
        "source": src, "name": name, "frame": "z_up_meters", "stage_up_axis": str(up), "stage_meters_per_unit": mpu,
        "environment": f"environment/{name}_environment.glb" if env_stats is not None else None,
        "environment_stats": env_stats, "landmarks": landmarks, "robots": robots, "warnings": WARNINGS,
    }
    (out_dir / "scene.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print("DONE", json.dumps({"robots": [r["name"] for r in robots], "environment": manifest["environment"]}), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
