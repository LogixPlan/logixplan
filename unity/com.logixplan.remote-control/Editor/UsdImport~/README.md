# USD scene import (LogixPlan > Import USD Scene…)

Any USD / Omniverse / Isaac Sim scene into Unity: the robots as URDF (kinematics, limits, visuals, collisions, home pose),
everything else as one glTF, a new Unity scene with the robots where the USD has them.

- `usd_to_unity.py` reads the stage (units, up axis), finds robots from the physics joints (rigid bodies connected by
  revolute / prismatic / fixed joints; a robot is named after the prim that holds it), writes `robots/<name>/<name>.urdf`
  with `meshes/*.stl`, and runs Blender (`blender_export.py`) for `environment/<name>_environment.glb` (the scene without the
  robots). `scene.json` lists what is where (Z-up, metres). Run it by hand:
  `python usd_to_unity.py scene.usd OUT_DIR [--blender blender.exe] [--no-environment]`.
- Needs Python 3.9–3.13 (a private virtual environment with `usd-core` is made on first use), Blender 4.x or newer for the
  environment (Unity checks for it first and, if it is missing, stops and offers the download page
  https://www.blender.org/download/), and in the Unity project the glTFast package and the Unity URDF Importer.
- In Unity: each robot gets a LogixPlan Client (it connects to the Toolbox in Play mode as project = Unity project folder,
  stage = scene name, robot id = robot name); the scene is checked against the USD (`scene.json` has the robots' link
  positions and a few landmarks of the building; the Console shows the errors); Play mode is cancelled while the import runs.
- Tools: an Xform below a link that is not a rigid body and holds geometry (a gripper, a welding gun) or is named like a
  tool frame (`tool0`, `TcpLink`, `flange`, `mount…`) becomes a link of its own with a fixed joint to the link above, named
  as in the USD (`scene.json`: `parts`). Containers named visuals / collisions / geometry / Looks are not parts.
- Suction grippers: Import USD Scene adds a Suction Cup component to every link named for suction / vacuum (the loader's
  `SuctionGripper`), its face at the `TcpLink` below it; LogixPlan > Add Suction Cups to Robots does it for an existing scene.
- Not carried over: USD physics solver settings and drive gains, Omniverse MDL material graphs (approximated by name), joints
  other than revolute / prismatic / fixed (exported fixed, with a warning), closed kinematic chains.
