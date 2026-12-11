# Changes

## 0.5.2 (December 2026)

**PLCs and cells**
- Simulated PLCs and PLC signals: a cell of several robots and a conveyor runs on signals, like a real one.
- **PLC** tabs in the Toolbox: the PLC program, its signals, an operator panel with Start, Stop and E-stop, and a
  flowchart that lights each robot's running step.
- Describe a cell's sequence in plain words and the Toolbox writes the PLC program and every robot's task from it.

**Chat and tasks**
- **Help ▸ Connect a language model…** walks you through a local model (LM Studio, Ollama) or a hosted service.
- The Chat reads the last run's log, explains what went wrong and proposes the change to the task.
- Common commands run at once without the model: go to a pose, grasp, attach, place, release, list targets.
- The **Tasks** tab opens several tasks at once, of any robot, as tabs or side by side; task backups for one robot or
  all of them.
- Pause, Resume and Stop reach a task that another robot started.

**Motion**
- Placing a carried object onto another: on top, at its centre, or in its exact pose, with the fit measured and
  corrected.
- Arm configurations kept on targets (ABB, FANUC and KUKA notation), cycling through an arm's inverse solutions, via
  points for moves that find no direct path.
- Planned paths checked against the real meshes, not only the simplified collision model.
- Better places to stand for mobile robots, and a reason when none is found.

**Unity**
- **LogixPlan ▸ Import USD Scene…**: robots and their surroundings from a USD file.
- Suction cups added to suction grippers automatically; **Ctrl+Shift+click** puts the tool centre point on a surface.
- **LogixPlan ▸ About LogixPlan…** and **Show World Position**.

**Demos**
- Two demo packages, each with an installer for Windows, macOS and Ubuntu: the **LogixPlan Demo** project (nine
  scenes) and the **LogixPlan Plant** spot-welding cell run by a PLC.
- A 4½-minute demo video with narration.

**Toolbox**
- **View ▸ Keep Toolbox on top** (was Keep Unity in front).
- The Motion, Drive, Control and Workcell tabs are behind the **Advanced** button.
- Faster start and close; the preview runs until March 1, 2027.
- Fixed: on Ubuntu, the Advanced and PLC tabs could not be chosen.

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
