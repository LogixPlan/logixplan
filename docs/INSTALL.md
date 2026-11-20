# Installing LogixPlan 0.5.1

Back to the [overview](../README.md).

## Download

Get the files from the [latest release](../../../releases/latest).

| You need | File | For |
|---|---|---|
| **Robotic Toolbox**, one per computer | `LogixPlan-RoboticToolbox-0.5.1-win64.zip` | Windows 10 / 11, 64-bit |
| | `LogixPlan-RoboticToolbox-0.5.1-macos-arm64.tar.gz` | macOS on Apple Silicon (M1 or later) |
| | `LogixPlan-RoboticToolbox-0.5.1-ubuntu24.04-x86_64.tar.gz` | Ubuntu 24.04 or later, 64-bit Intel / AMD |
| **Unity packages**, for every platform | `com.unity.robotics.urdf-importer-0.5.2-preview.tgz` | Unity's URDF Importer (install first) |
| | `com.logixplan.remote-control-0.5.1.tgz` | LogixPlan Remote Control: one package for Unity on Windows, macOS and Linux |
| **Sample project** (optional) | `LogixPlan-Samples-0.5.1.zip` | Four ready-made Unity scenes with their robot data |
| **Setup guide** | `setup-guide.html` | Everything below, in more detail |

`SHA256SUMS.txt` in the release lists the checksum of every file.

---

## 1. Install the Robotic Toolbox

No administrator rights and no internet connection are needed: Python and every library are in the download.

**Windows**
1. Unzip `LogixPlan-RoboticToolbox-0.5.1-win64.zip`.
2. Double-click `install.cmd` in the unzipped folder.
3. Start it from **Start menu ▸ LogixPlan ▸ Robotic Toolbox**.

**macOS**
```
tar xzf LogixPlan-RoboticToolbox-0.5.1-macos-arm64.tar.gz
cd LogixPlan-RoboticToolbox-0.5.1-macos-arm64
./install.sh
```
Start it from **Launchpad ▸ Robotic Toolbox**. The app is not signed by Apple yet; if macOS says it "cannot be
opened", right-click **Robotic Toolbox.app ▸ Open** once.

**Ubuntu**
```
tar xzf LogixPlan-RoboticToolbox-0.5.1-ubuntu24.04-x86_64.tar.gz
cd LogixPlan-RoboticToolbox-0.5.1-ubuntu24.04-x86_64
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
2. Pick `com.unity.robotics.urdf-importer-0.5.2-preview.tgz` first, then `com.logixplan.remote-control-0.5.1.tgz`.

Or add the Remote Control package by git URL (**+ ▸ Install package from git URL…**), after the URDF Importer:
```
https://github.com/LogixPlan/logixplan.git?path=/unity/com.logixplan.remote-control#v0.5.1
```

The packages add the **LogixPlan** menu (Robotic Toolbox, Remote Control, URDF Import, Samples, Robot Jog Panel) and
the **LogixPlan** components under **Add Component**.

## 3. Connect a robot

1. Put **Add Component ▸ LogixPlan ▸ LogixPlan Client** on a robot built from ArticulationBody joints (for example
   one imported with **LogixPlan ▸ URDF Import ▸ One-Click Robot Import…**).
2. **LogixPlan ▸ Robotic Toolbox ▸ Open Robotic Toolbox**, then press **Play**.
3. The robot appears in the Toolbox's robot list. Jog its joints, teach poses, or describe a task in the Chat tab.

Tip: **View ▸ Keep Unity in front** in the Toolbox. The Unity Editor runs slowly while another window has the focus;
with this option the Toolbox hands it the focus while the robot moves.

## Sample project

`LogixPlan-Samples-0.5.1.zip` holds a small Unity project, **LogixPlan Samples** (Unity 6000.5 or later), with four
scenes, and the robot data the Toolbox uses for them (taught poses, tasks, routes):

- **simultaneous_motions**: two mobile two-arm robots working at the same time
- **collision_avoidance**: collision-free planning with two robots
- **box_cutting_robify**: two arms, two tools: cut a box open and carry it (task `cut_and_carry`)
- **put_on_conveyor** (in `Assets`): put 3 boxes on the conveyor (task `put_3_boxes_on_conveyor`)

1. Unzip it. Open `LogixPlan Samples` in Unity and install the two Unity packages (step 2). Until they are
   installed Unity reports compile errors; if it offers Safe Mode, choose **Ignore**.
2. In the Toolbox, **File ▸ Settings ▸ Data folder**: choose the unzipped `data` folder (or copy
   `data/LogixPlan Samples` into the data folder you already use).
3. Open a scene (listed above), then press **Play**.

## System requirements

- **Toolbox:** Windows 10 / 11 (64-bit), macOS 11 or later on Apple Silicon, or Ubuntu 24.04 or later (x86-64,
  desktop session).
- **Unity:** Unity 6 (6000.x) on Windows, macOS or Linux.
- The Toolbox and Unity can run on different computers: the robot connects to `ws://<toolbox computer>:8765/motion`.
