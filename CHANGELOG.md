# Changes

## 0.5.1 (November 2026)

First public preview on GitHub.

**Platforms**
- The Robotic Toolbox for **macOS** (Apple Silicon) and **Ubuntu** (24.04 and later), next to Windows.
- The Unity package is one file for Unity on Windows, macOS and Linux.
- A demo robot (a Unity arm that runs without the Unity Editor) in the Windows and Ubuntu releases; on Ubuntu,
  **Help ▸ Start demo robot** in the Toolbox opens it in its own window.

**Toolbox**
- **View ▸ Keep Unity in front** on Windows, macOS and Linux: the Toolbox stays on top and hands the focus to the
  Unity Editor while the robot moves, so the Editor runs at full speed. Robots in a built player (such as the demo
  robot) are left alone: they do not slow down without the focus.
- One Toolbox per configuration: starting it again brings the running Toolbox to the front.
- Several robots at once, faster planning, remembered places.
- A choice of arm planner (**File ▸ Settings ▸ Arm planner**), with the optional OMPL planners on Windows.

**Unity**
- Everything is under the **LogixPlan** menu and **Add Component ▸ LogixPlan**.
- One status box per robot in the Game view, stacked down the left edge; click a box to fold it, **F1** folds them
  all.
- One-click URDF robot import and a robot jog panel are part of the Remote Control package.

**Installers**
- On macOS and Ubuntu, `sh install.sh` works as well as `./install.sh`. The uninstaller removes only the installed
  copy, never the downloaded folder it was started from.
