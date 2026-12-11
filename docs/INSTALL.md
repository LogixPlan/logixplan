# Installing LogixPlan 0.5.2

Back to the [overview](../README.md).

## Download

Get the files from the [latest release](../../../releases/latest).

| You need | File | For |
|---|---|---|
| **Robotic Toolbox**, one per computer | `LogixPlan-RoboticToolbox-0.5.2-win64.zip` | Windows 10 / 11, 64-bit |
| | `LogixPlan-RoboticToolbox-0.5.2-macos-arm64.tar.gz` | macOS on Apple Silicon (M1 or later) |
| | `LogixPlan-RoboticToolbox-0.5.2-ubuntu24.04-x86_64.tar.gz` | Ubuntu 24.04 or later, 64-bit Intel / AMD |
| **Unity packages**, for every platform | `com.unity.robotics.urdf-importer-0.5.2-preview.tgz` | Unity's URDF Importer (install first) |
| | `com.logixplan.remote-control-0.5.2.tgz` | LogixPlan Remote Control: one package for Unity on Windows, macOS and Linux |
| **Demo packages** (optional) | `LogixPlan-Demo-0.5.2-robots.zip` | Nine ready-made Unity scenes with their robot data |
| | `LogixPlan-Demo-0.5.2-plant.zip` | A spot-welding cell run by a PLC, with its robot data |
| **Demo video** | `LogixPlan-reel-0.5.2.mp4` | LogixPlan in seven clips, 4½ minutes |
| **Setup guide** | `setup-guide.html` | Everything below, in more detail |

`SHA256SUMS.txt` in the release lists the checksum of every file.

---

## 1. Install the Robotic Toolbox

No administrator rights and no internet connection are needed: Python and every library are in the download.

**Windows**
1. Unzip `LogixPlan-RoboticToolbox-0.5.2-win64.zip`.
2. Double-click `install.cmd` in the unzipped folder.
3. Start it from **Start menu ▸ LogixPlan ▸ Robotic Toolbox**.

**macOS**
```
tar xzf LogixPlan-RoboticToolbox-0.5.2-macos-arm64.tar.gz
cd LogixPlan-RoboticToolbox-0.5.2-macos-arm64
./install.sh
```
Start it from **Launchpad ▸ Robotic Toolbox**. The app is not signed by Apple yet; if macOS says it "cannot be
opened", right-click **Robotic Toolbox.app ▸ Open** once.

**Ubuntu**
```
tar xzf LogixPlan-RoboticToolbox-0.5.2-ubuntu24.04-x86_64.tar.gz
cd LogixPlan-RoboticToolbox-0.5.2-ubuntu24.04-x86_64
sh install.sh
```
If the system lacks a library the Toolbox needs, the installer names it and offers to install it (`sudo`). Start it
from the app grid: **Robotic Toolbox**.

The Windows and Ubuntu releases also install a **demo robot**, a Unity arm that runs without the Unity Editor:
**Start menu ▸ LogixPlan ▸ Demo robot (Unity)** on Windows, **Help ▸ Start demo robot** in the Toolbox on Ubuntu.

Each release has an `INSTALL.txt` with the options and the uninstall steps.

## 2. Install the Unity packages

In **Unity 6**, with your project open:

1. **Window ▸ Package Manager ▸ + ▸ Install package from tarball…**
2. Pick `com.unity.robotics.urdf-importer-0.5.2-preview.tgz` first, then `com.logixplan.remote-control-0.5.2.tgz`.

Or add the Remote Control package by git URL (**+ ▸ Install package from git URL…**), after the URDF Importer:
```
https://github.com/LogixPlan/logixplan.git?path=/unity/com.logixplan.remote-control#v0.5.2
```

The packages add the **LogixPlan** menu (Open Robotic Toolbox, Robotic Toolbox Settings…, Import URDF…, Import USD
Scene…, Robot Jog Panel, Remote Control, …) and the **LogixPlan** components under **Add Component**.

## 3. Connect a robot

1. Put **Add Component ▸ LogixPlan ▸ LogixPlan Client** on a robot built from ArticulationBody joints (for example
   one imported with **LogixPlan ▸ Import URDF…**).
2. **LogixPlan ▸ Open Robotic Toolbox**, then press **Play**.
3. The robot appears in the Toolbox's robot list. Jog its joints, teach poses, or describe a task in the Chat tab.

Tip: **View ▸ Keep Toolbox on top** in the Toolbox. The Unity Editor runs slowly while another window has the focus;
with this option the Toolbox stays in sight and hands the Editor the focus while the robot moves.

For the Chat, connect a language model: **Help ▸ Connect a language model…** in the Toolbox, a local one (LM Studio,
Ollama) or a hosted service. The [setup guide](setup-guide.html#llm) has the details.

## Demo packages

Two Unity projects with their scenes, and everything the Toolbox needs to run them: the robots' tasks, actions,
poses, chains, snapshots and PLCs. Each package installs on its own.

- `LogixPlan-Demo-0.5.2-robots.zip`, the **LogixPlan Demo** project: two robots putting boxes on a conveyor, two arms
  with two tools cutting a box open and carrying it, 3 boxes onto the conveyor, picking cans and cups, two robots
  avoiding each other, and more (nine scenes)
- `LogixPlan-Demo-0.5.2-plant.zip`, the **LogixPlan Plant** project: a loader and two welders fit roofs on car bodies,
  run by a simulated PLC

1. Install the Robotic Toolbox and **Unity 6000.5.7f1** (or later). Close the Toolbox.
2. Unzip the package and run `install.cmd` (Windows) or `./install.sh` (macOS, Ubuntu). It copies the Unity project to
   `Documents/LogixPlan/Unity` and the robot data to the Toolbox's data folder; files of yours that it replaces are
   kept in a `_demo_backup_` folder. `--help` lists the options (other folders, a trial run).
3. **Unity Hub ▸ Add ▸ Add project from disk**: the project's folder. The first open takes several minutes.
4. Start the Toolbox, open a scene in Unity and press **Play**. The robots appear in the Toolbox; their tasks are on
   its **Tasks** tab. The package's `README.txt` says which task each scene runs.

## System requirements

- **Toolbox:** Windows 10 / 11 (64-bit), macOS 11 or later on Apple Silicon, or Ubuntu 24.04 or later (x86-64,
  desktop session).
- **Unity:** Unity 6 (6000.x) on Windows, macOS or Linux.
- The Toolbox and Unity can run on different computers: the robot connects to `ws://<toolbox computer>:8765/motion`.
