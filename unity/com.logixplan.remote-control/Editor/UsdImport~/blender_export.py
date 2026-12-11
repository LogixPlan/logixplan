"""
Runs inside Blender (usd_to_unity.py starts it):  blender --background --python blender_export.py -- scene.usd out.glb

Imports the USD (Blender 4.x or newer reads hierarchy, meshes, instances, UsdPreviewSurface materials, textures, lights,
cameras) and writes a glTF binary for Unity's glTFast. Materials Blender could not read (Omniverse MDL: no fallback
colour) get a plausible PBR look by name; meshes without a material get one neutral grey; light intensities (Omniverse
units) are set to values Unity can use.
"""
import json
import os
import sys
import time

import bpy

argv = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = argv[0], argv[1]
METERS_PER_UNIT = float(argv[2]) if len(argv) > 2 else 1.0     # the stage's: Blender's own unit conversion is not used
t0 = time.time()

bpy.ops.wm.read_factory_settings(use_empty=True)
props_in = set(bpy.ops.wm.usd_import.get_rna_type().properties.keys())
bpy.ops.wm.usd_import(filepath=SRC, **({"apply_unit_conversion_scale": False} if "apply_unit_conversion_scale" in props_in else {}))
print("imported in %.1f s" % (time.time() - t0), flush=True)

# the stage's units -> metres: the whole scene is scaled about the origin (every root object: its scale and its place),
# done here because Blender's importer does not scale nested hierarchies consistently
if abs(METERS_PER_UNIT - 1.0) > 1e-12:
    for o in bpy.data.objects:
        if o.parent is None:
            o.scale = o.scale * METERS_PER_UNIT
            o.location = o.location * METERS_PER_UNIT
    bpy.context.view_layer.update()

GUESS = [  # (name contains, base colour, metallic, roughness)
    ("cast_metal", (0.62, 0.63, 0.65), 0.9, 0.45), ("steel_blued", (0.30, 0.33, 0.40), 0.85, 0.35),
    ("steel", (0.55, 0.56, 0.58), 0.9, 0.4), ("aluminum_anodized_red", (0.60, 0.05, 0.04), 0.8, 0.35),
    ("aluminum", (0.78, 0.79, 0.80), 0.9, 0.35), ("aluminium", (0.78, 0.79, 0.80), 0.9, 0.35),
    ("iron", (0.35, 0.35, 0.37), 0.8, 0.5), ("chrome", (0.8, 0.8, 0.82), 1.0, 0.1), ("copper", (0.72, 0.45, 0.2), 0.9, 0.35),
    ("brass", (0.71, 0.6, 0.25), 0.9, 0.4), ("rubber", (0.03, 0.03, 0.03), 0.0, 0.9), ("plastic", (0.6, 0.6, 0.62), 0.0, 0.5),
    ("glass", (0.8, 0.9, 0.95), 0.0, 0.05), ("paint", (0.7, 0.7, 0.7), 0.0, 0.6), ("floor", (0.12, 0.12, 0.13), 0.0, 0.7),
    ("concrete", (0.5, 0.5, 0.5), 0.0, 0.9), ("wood", (0.5, 0.35, 0.2), 0.0, 0.7), ("metal", (0.60, 0.60, 0.62), 0.9, 0.4),
]
guessed = []
for m in bpy.data.materials:
    node = next((n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None) if m.node_tree else None
    if node is not None:
        continue
    low = m.name.lower()
    colour, metal, rough = next(((c, mt, r) for key, c, mt, r in GUESS if key in low), ((0.6, 0.6, 0.6), 0.0, 0.6))
    m.use_nodes = True
    tree = m.node_tree
    for n in list(tree.nodes):
        tree.nodes.remove(n)
    bsdf = tree.nodes.new("ShaderNodeBsdfPrincipled")
    out = tree.nodes.new("ShaderNodeOutputMaterial")
    bsdf.inputs["Base Color"].default_value = (*colour, 1.0)
    bsdf.inputs["Metallic"].default_value = metal
    bsdf.inputs["Roughness"].default_value = rough
    tree.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    guessed.append(m.name)

grey = bpy.data.materials.new("DefaultGrey")
grey.use_nodes = True
grey.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.55, 0.55, 0.57, 1.0)
grey.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.6
bare = 0
for o in bpy.data.objects:
    if o.type == "MESH" and not o.material_slots:
        o.data.materials.append(grey)
        bare += 1

# Light intensities: Omniverse's are in other units than anything Unity takes. glTFast puts a light's value straight into
# Unity's Light.intensity, and Blender's default glTF export turns watts into candela / lux (a sun of 3 -> 2049 lux, a
# 800 W spot -> 43000 cd): a white screen. So the export writes the raw number ("RAW" lighting mode) and the numbers are
# the usual ones of a Unity scene: a sun of 1, other lights of 2.
for l in bpy.data.lights:
    l.energy = {"SUN": 1.0}.get(l.type, 2.0)

os.makedirs(os.path.dirname(OUT), exist_ok=True)
props = set(bpy.ops.export_scene.gltf.get_rna_type().properties.keys())
base = dict(filepath=OUT, export_format="GLB", export_import_convert_lighting_mode="RAW", export_cameras=True, export_lights=True, export_extras=True, export_yup=True,
            export_apply=False, export_materials="EXPORT", use_selection=False, export_animations=False,
            export_skins=False, export_morph=False)
notes = []
try:
    bpy.ops.export_scene.gltf(**{k: v for k, v in base.items() if k in props})
except Exception as exc:                                   # Blender 5.0.1's glTF light export fails; keep the rest
    notes.append("lights not exported (%s)" % str(exc).splitlines()[-1][:120])
    base["export_lights"] = False
    bpy.ops.export_scene.gltf(**{k: v for k, v in base.items() if k in props})

stats = {"objects": len(bpy.data.objects), "meshes": len(bpy.data.meshes), "materials": len(bpy.data.materials),
         "lights": len(bpy.data.lights), "cameras": len(bpy.data.cameras), "images": len(bpy.data.images),
         "materials_guessed": guessed, "meshes_given_grey": bare, "notes": notes, "blender": bpy.app.version_string,
         "seconds": round(time.time() - t0, 1), "size_mb": round(os.path.getsize(OUT) / 1e6, 1)}
print("RESULT " + json.dumps(stats), flush=True)
