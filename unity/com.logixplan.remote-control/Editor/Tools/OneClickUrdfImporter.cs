using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Unity.EditorCoroutines.Editor;
using Unity.Robotics.UrdfImporter;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace RoboSynth.UnityTools.Editor
{
    // One-click pipeline: pick a .urdf or .xacro file anywhere on disk, and this
    // flattens xacro if needed, copies the robot's package folder into Assets
    // (preserving the folder name so package:// mesh refs resolve), imports the
    // raw mesh assets, then builds the robot GameObject via URDF Importer's own
    // Create() API - skipping the axis-selection popup and manual file copying.
    public class OneClickUrdfImporter : EditorWindow
    {
        private const string LastFolderPrefKey = "RoboSynth.OneClickUrdfImporter.LastFolder";

        // Menu: LogixPlan → URDF Import. The URDF Importer's own items stay where the package puts them
        // (Assets → Import Robot from Selected URDF file, GameObject → 3D Object → URDF Model); the shortcut below
        // runs the first one so all robot import is in one place.
        [MenuItem("LogixPlan/Advanced/Import URDF (Unity URDF Importer, selected file)", false, 67)]
        private static void ImportSelectedUrdf() =>
            EditorApplication.ExecuteMenuItem("Assets/Import Robot from Selected URDF file");

        [MenuItem("LogixPlan/Advanced/Import URDF (Unity URDF Importer, selected file)", true)]
        private static bool ImportSelectedUrdfValid() =>
            Selection.activeObject != null &&
            AssetDatabase.GetAssetPath(Selection.activeObject).EndsWith(".urdf", StringComparison.OrdinalIgnoreCase);

        [MenuItem("LogixPlan/Advanced/Debug - Test All Joints", false, 65)]
        private static void TestAllJoints()
        {
            if (!Application.isPlaying) { Debug.LogError("Enter Play mode first."); return; }
            foreach (var body in UnityEngine.Object.FindObjectsOfType<ArticulationBody>())
            {
                if (body.isRoot) { Debug.Log($"[TestMove] Root={body.gameObject.name} immovable={body.immovable}"); continue; }
                if (body.jointType != ArticulationJointType.PrismaticJoint) continue;
                var d = body.xDrive;
                Debug.Log($"[TestMove] {body.name} xDrive stiffness={d.stiffness} limits=[{d.lowerLimit},{d.upperLimit}]");
                d.stiffness = 10000f; d.damping = 1000f; d.forceLimit = 10000f;
                d.driveType = ArticulationDriveType.Acceleration;
                // Move to midpoint of range
                d.target = (d.lowerLimit + d.upperLimit) * 0.5f;
                body.xDrive = d;
                Debug.Log($"[TestMove] {body.name} → target={d.target:F3}");
            }
        }

        [MenuItem("LogixPlan/Import URDF…", false, 20)]
        private static void Open()
        {
            string lastFolder = EditorPrefs.GetString(LastFolderPrefKey, Application.dataPath);
            string sourcePath = EditorUtility.OpenFilePanel(
                "Select .urdf or .xacro file", lastFolder, "urdf,xacro");

            if (string.IsNullOrEmpty(sourcePath))
                return;

            EditorPrefs.SetString(LastFolderPrefKey, Path.GetDirectoryName(sourcePath));
            ImportFile(sourcePath);
        }

        /// <summary>
        /// Imports a URDF (or xacro) into the open scene, as the menu does after its file dialog. `onDone` gets the
        /// robot's root GameObject when it is built and fixed up, or null if the import failed - so a script can
        /// import several robots one after the other (Omniverse scene builder).
        /// </summary>
        public static void ImportFile(string sourcePath, Action<GameObject> onDone = null)
        {
            var window = CreateInstance<OneClickUrdfImporter>();
            window.titleContent = new GUIContent("Import URDF");
            window.minSize = new Vector2(440, 120);
            window.ShowUtility();
            EditorCoroutineUtility.StartCoroutine(window.Run(sourcePath, onDone), window);
        }

        private string status = "Starting...";
        private bool failed;

        private void OnGUI()
        {
            GUILayout.Space(10);
            var style = new GUIStyle(EditorStyles.wordWrappedLabel);
            if (failed) style.normal.textColor = Color.red;
            EditorGUILayout.LabelField(status, style);
        }

        private IEnumerator Run(string sourcePath, Action<GameObject> onDone = null)
        {
            status = "Locating ROS package root...";
            Repaint();
            yield return null;

            string packageDir = FindPackageRoot(sourcePath) ?? FindPackageByReference(sourcePath);
            string robotName = SanitizeName(Path.GetFileNameWithoutExtension(sourcePath));
            string importFolderAbs = Path.Combine(Application.dataPath, "Robots", robotName);

            // Stage the source file (and its package folder, if any) into a temp dir BEFORE
            // touching importFolderAbs. The picked file may already live inside a previous
            // import's Assets/Robots/<name>/ folder - deleting that folder first would delete
            // the very file/meshes we're about to copy.
            string stagingRoot = Path.Combine(Path.GetTempPath(), "RoboSynthUrdfStaging_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingRoot);

            string stagedSourcePath = Path.Combine(stagingRoot, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, stagedSourcePath, true);
            StageRelativeMeshes(sourcePath, stagingRoot);     // meshes the URDF names relative to itself (no ROS package)

            string stagedPackageDir = null;
            string packageName = null;
            if (packageDir != null)
            {
                packageName = new DirectoryInfo(packageDir).Name;
                // Keep the original package folder name (no prefix) - the xacro search shim
                // matches package:// lookups by exact folder basename.
                stagedPackageDir = Path.Combine(stagingRoot, packageName);
                CopyDirectory(packageDir, stagedPackageDir);
            }

            if (Directory.Exists(importFolderAbs))
                Directory.Delete(importFolderAbs, true);
            Directory.CreateDirectory(importFolderAbs);
            string stagedRelative = Path.Combine(stagingRoot, RelativeMeshFolder);
            if (Directory.Exists(stagedRelative))
                CopyDirectory(stagedRelative, importFolderAbs);

            string flatUrdfAbsPath;
            bool isXacro = string.Equals(Path.GetExtension(sourcePath), ".xacro", StringComparison.OrdinalIgnoreCase);

            if (isXacro)
            {
                status = "Running xacro to flatten macros...";
                Repaint();
                yield return null;

                if (!RunXacro(stagedSourcePath, stagedPackageDir, out string flattened, out string error))
                {
                    failed = true;
                    status = "xacro failed:\n" + error;
                    Debug.LogError("[OneClickUrdfImporter] xacro failed: " + error);
                    Directory.Delete(stagingRoot, true);
                    onDone?.Invoke(null);
                    yield break;
                }

                flatUrdfAbsPath = Path.Combine(importFolderAbs, robotName + ".urdf");
                File.WriteAllText(flatUrdfAbsPath, flattened);
            }
            else
            {
                flatUrdfAbsPath = Path.Combine(importFolderAbs, Path.GetFileName(stagedSourcePath));
                File.Copy(stagedSourcePath, flatUrdfAbsPath, true);
            }

            status = "Copying package assets (meshes)...";
            Repaint();
            yield return null;

            if (stagedPackageDir != null)
            {
                string destPackageDir = Path.Combine(importFolderAbs, packageName);
                CopyDirectory(stagedPackageDir, destPackageDir);
            }

            Directory.Delete(stagingRoot, true);

            status = "Importing mesh assets into Unity...";
            Repaint();
            yield return null;

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            yield return null;

            status = "Converting STL meshes (once each)...";
            Repaint();
            yield return null;
            PreconvertStlMeshes(flatUrdfAbsPath, importFolderAbs);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            yield return null;

            string relativeUrdfPath = "Assets" + flatUrdfAbsPath.Substring(Application.dataPath.Length);
            relativeUrdfPath = relativeUrdfPath.Replace('\\', '/');

            status = "Building robot GameObject...";
            Repaint();
            yield return null;

            var settings = ImportSettings.DefaultSettings();
            settings.chosenAxis = ImportSettings.axisType.yAxis;
            // Must stay false: with true, the URDF Importer regenerates an STL's mesh assets every time the STL is
            // referenced, so a link whose <visual> and <collision> share one STL gets its meshes replaced mid-import
            // and the first objects end up pointing at destroyed meshes (invisible parts until a manual Reimport).
            // Not needed anyway: the robot's folder is deleted and re-copied above, so nothing stale exists.
            settings.OverwriteExistingPrefabs = false;
            // The VHACD native plugin throws NullReferenceException in Unity 6 for many meshes;
            // Unity's own convex hull is reliable (one hull per collision mesh, slightly coarser).
            settings.convexMethod = ImportSettings.convexDecomposer.unity;

            // The URDF Importer parents the new robot under the current selection — import at the scene root.
            Selection.activeObject = null;

            GameObject createdRobot = null;
            var importRoutine = UrdfRobotExtensions.Create(relativeUrdfPath, settings, false);
            while (true)
            {
                bool moved;
                try
                {
                    moved = importRoutine.MoveNext();
                }
                catch (Exception e)
                {
                    failed = true;
                    status = "Import failed:\n" + e.Message;
                    Debug.LogError("[OneClickUrdfImporter] Robot import failed: " + e);
                    onDone?.Invoke(null);
                    yield break;
                }

                if (!moved)
                    break;
                if (importRoutine.Current != null)
                    createdRobot = importRoutine.Current;

                status = $"Importing links... {settings.linksLoaded}/{settings.totalLinks}";
                Repaint();
                yield return null;
            }

            // Post-import fixup: anchor root + set joint drives so robot doesn't collapse in Play mode.
            // Search by file stem first, then fall back to finding any root ArticulationBody in the scene.
            var robotRoot = createdRobot != null ? createdRobot : GameObject.Find(Path.GetFileNameWithoutExtension(flatUrdfAbsPath));
            if (robotRoot == null)
            {
                // URDF <robot name="…"> may differ from the file name — find the root ArticulationBody.
                foreach (var ab in UnityEngine.Object.FindObjectsOfType<ArticulationBody>())
                {
                    if (ab.isRoot) { robotRoot = ab.gameObject; break; }
                }
                // Walk up to the true scene root GameObject.
                if (robotRoot != null)
                    while (robotRoot.transform.parent != null)
                        robotRoot = robotRoot.transform.parent.gameObject;
            }
            if (robotRoot != null)
            {
                FixupRobot(robotRoot);
                RepairMissingMeshes(robotRoot);
                RepairMissingMaterials(robotRoot, importFolderAbs);
            }
            else
                Debug.LogWarning("[OneClickUrdfImporter] Could not find robot root for post-import fixup.");

            status = "Done - robot imported at " + relativeUrdfPath;
            Repaint();
            Debug.Log($"[OneClickUrdfImporter] Imported robot from {relativeUrdfPath}");

            onDone?.Invoke(robotRoot);
            yield return new EditorWaitForSeconds(1.2f);
            Close();
        }

        private const string RelativeMeshFolder = "_relative_meshes";

        /// <summary>
        /// A URDF without a ROS package (converters write meshes/foo.stl next to the .urdf) names its meshes relative to
        /// itself. Copies those files, with their relative paths, into stagingRoot/_relative_meshes: staged before the
        /// import folder is cleared (the URDF may sit inside it), then copied next to the imported URDF.
        /// </summary>
        private static void StageRelativeMeshes(string urdfPath, string stagingRoot)
        {
            string text;
            try { text = File.ReadAllText(urdfPath); }
            catch (Exception) { return; }
            string sourceDir = Path.GetDirectoryName(urdfPath);
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(text, @"filename\s*=\s*""([^""]+)"""))
            {
                string rel = m.Groups[1].Value;
                if (rel.Contains("://") || Path.IsPathRooted(rel) || rel.Contains(".."))
                    continue;                                    // package:// and file:// are handled elsewhere
                string from = Path.Combine(sourceDir, rel);
                if (!File.Exists(from))
                    continue;
                string to = Path.Combine(stagingRoot, RelativeMeshFolder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(from, to, true);
            }
        }

        private const float JointStiffness  = 10000f;
        private const float JointDamping    = 1000f;
        private const float JointForceLimit = 10000f;

        private static void FixupRobot(GameObject robotRoot)
        {
            var allBodies = robotRoot.GetComponentsInChildren<ArticulationBody>(true);
            foreach (var ab in allBodies)
            {
                // Mark ALL root bodies immovable — covers both the true root and any
                // bodies that ended up as accidental roots due to hierarchy gaps.
                if (ab.isRoot || ab.gameObject.name == "world")
                {
                    Undo.RecordObject(ab, "FixupRobot immovable");
                    ab.immovable = true;
                    EditorUtility.SetDirty(ab);
                    continue;
                }

                ApplyDrive(ab, ab.jointType);
            }

            // Attach a runtime controller so joint targets can be driven in Play mode.
            // (The Inspector "Z Drive" / "X Drive" label is cosmetic; physics always uses xDrive.)
            var ctrl = robotRoot.GetComponent<JointTargetController>()
                ?? robotRoot.AddComponent<JointTargetController>();
            var entries = new List<JointTargetController.JointEntry>();
            foreach (var ab in allBodies)
            {
                bool revolute  = ab.jointType == ArticulationJointType.RevoluteJoint;
                bool prismatic = ab.jointType == ArticulationJointType.PrismaticJoint;
                if (ab.isRoot || ab.gameObject.name == "world" || (!revolute && !prismatic))
                    continue;
                // Limits in URDF units: Unity stores revolute limits in degrees.
                float scale = revolute ? Mathf.Deg2Rad : 1f;
                bool limited = revolute ? ab.twistLock == ArticulationDofLock.LimitedMotion : true;
                entries.Add(new JointTargetController.JointEntry
                {
                    name       = ab.gameObject.name,
                    body       = ab,
                    revolute   = revolute,
                    lowerLimit = limited ? ab.xDrive.lowerLimit * scale : -Mathf.PI,
                    upperLimit = limited ? ab.xDrive.upperLimit * scale : Mathf.PI,
                    target     = 0f,
                });
            }
            ctrl.joints = entries.ToArray();
            EditorUtility.SetDirty(ctrl);

            Debug.Log($"[OneClickUrdfImporter] FixupRobot: {allBodies.Length} ArticulationBodies configured, {entries.Count} joints in JointTargetController");
        }

        private static void ApplyDrive(ArticulationBody ab, ArticulationJointType jointType)
        {
            Undo.RecordObject(ab, "FixupRobot drives");
            var xd = ab.xDrive;
            var yd = ab.yDrive;
            var zd = ab.zDrive;

            Debug.Log($"[FixupRobot] {ab.name} RAW drives: X=[{xd.lowerLimit},{xd.upperLimit}] Y=[{yd.lowerLimit},{yd.upperLimit}] Z=[{zd.lowerLimit},{zd.upperLimit}] locks: X={ab.linearLockX} Y={ab.linearLockY} Z={ab.linearLockZ}");

            // Read limits from whichever drive is actually LimitedMotion — the importer may
            // put them on xDrive OR on the matching axis drive depending on the URDF axis.
            float lo, hi;
            if (ab.linearLockZ == ArticulationDofLock.LimitedMotion)
            { lo = zd.lowerLimit; hi = zd.upperLimit; }
            else if (ab.linearLockY == ArticulationDofLock.LimitedMotion)
            { lo = yd.lowerLimit; hi = yd.upperLimit; }
            else
            { lo = xd.lowerLimit; hi = xd.upperLimit; }

            // Fall back to xDrive limits if the active drive has none (importer quirk).
            if (lo == 0f && hi == 0f && (xd.lowerLimit != 0f || xd.upperLimit != 0f))
            { lo = xd.lowerLimit; hi = xd.upperLimit; }

            xd.stiffness = JointStiffness; xd.damping = JointDamping; xd.forceLimit = JointForceLimit; xd.driveType = ArticulationDriveType.Acceleration; ab.xDrive = xd;
            yd.stiffness = JointStiffness; yd.damping = JointDamping; yd.forceLimit = JointForceLimit; yd.driveType = ArticulationDriveType.Acceleration; ab.yDrive = yd;
            zd.stiffness = JointStiffness; zd.damping = JointDamping; zd.forceLimit = JointForceLimit; zd.driveType = ArticulationDriveType.Acceleration; ab.zDrive = zd;

            if (ab.jointType == ArticulationJointType.PrismaticJoint)
            {
                Debug.Log($"[FixupRobot] {ab.name} locks: X={ab.linearLockX} Y={ab.linearLockY} Z={ab.linearLockZ} limits=[{lo},{hi}]");
                if (ab.linearLockZ == ArticulationDofLock.LimitedMotion)
                { var d = ab.zDrive; d.lowerLimit = lo; d.upperLimit = hi; ab.zDrive = d; }
                else if (ab.linearLockY == ArticulationDofLock.LimitedMotion)
                { var d = ab.yDrive; d.lowerLimit = lo; d.upperLimit = hi; ab.yDrive = d; }
                else
                { var d = ab.xDrive; d.lowerLimit = lo; d.upperLimit = hi; ab.xDrive = d; }
            }

            EditorUtility.SetDirty(ab);
        }

        // Unity's URDF Importer decides whether an STL still needs converting with RuntimeUrdf.AssetExists, which
        // compares a backslash path against AssetDatabase's forward-slash paths — on Windows it never matches, so
        // every reference re-converts the STL. A link whose <visual> and <collision> share an STL then has its mesh
        // assets replaced mid-import (objects built first keep references to destroyed meshes: invisible parts),
        // and each conversion leaves the prefab without a material (pink under URP).
        // Work-around: convert every referenced STL exactly once here, then point the URDF copy at the resulting
        // .prefab files — the importer loads those directly and never converts anything itself.
        private static void PreconvertStlMeshes(string urdfAbsPath, string importFolderAbs)
        {
            string text = File.ReadAllText(urdfAbsPath);
            var refs = new HashSet<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         text, @"filename\s*=\s*""(package://[^""]+?\.stl)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                refs.Add(m.Groups[1].Value);

            int converted = 0;
            foreach (string reference in refs)
            {
                // package://<package>/meshes/x.STL → Assets/Robots/<robot>/<package>/meshes/x.STL
                string rel = reference.Substring("package://".Length);
                string stlAbs = Path.Combine(importFolderAbs, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(stlAbs))
                {
                    Debug.LogWarning($"[OneClickUrdfImporter] mesh not found: {stlAbs}");
                    continue;
                }
                string stlAsset = ("Assets" + stlAbs.Substring(Application.dataPath.Length)).Replace('\\', '/');
                StlAssetPostProcessor.PostprocessStlFile(stlAsset);
                converted++;
                text = text.Replace(reference, reference.Substring(0, reference.Length - 4) + ".prefab");
            }
            AssetDatabase.SaveAssets();
            File.WriteAllText(urdfAbsPath, text);
            Debug.Log($"[OneClickUrdfImporter] converted {converted} STL mesh(es) once; URDF now references their prefabs");
        }

        // For a robot already in the scene that came out pink (imported before this repair existed).
        [MenuItem("LogixPlan/Fix Pink Materials (Selection)", false, 22)]
        private static void FixPinkMaterialsOfSelection()
        {
            foreach (var go in Selection.gameObjects)
                RepairMissingMaterials(go, Path.Combine(Application.dataPath, "Robots"));
            AssetDatabase.SaveAssets();
        }

        [MenuItem("LogixPlan/Fix Pink Materials (Selection)", true)]
        private static bool FixPinkMaterialsOfSelectionValid() => Selection.gameObjects.Length > 0;

        // STL prefabs carry no material (the URDF Importer's default-material lookup fails under URP/HDRP) and
        // URDFs without <material> leave them empty — pink. Give such renderers a plain lit material. Built-in
        // shaders under URP (the importer's Standard Default.mat) are upgraded to URP Lit, keeping colour/texture.
        private static void RepairMissingMaterials(GameObject robot, string importFolderAbs)
        {
            Material fallback = null;
            int fixedCount = 0, upgradedCount = 0;
            foreach (var r in robot.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != null && mats[i].shader != null && mats[i].shader.isSupported)
                    {
                        // Built-in shaders (the importer's Default.mat is "Standard") compile fine but render pink
                        // under URP: carry their colour/texture over to URP Lit instead of leaving them.
                        if (NeedsUrpUpgrade(mats[i]))
                        {
                            var upgraded = UpgradeToUrpLit(mats[i], importFolderAbs);
                            if (upgraded != mats[i]) { mats[i] = upgraded; changed = true; }
                            upgradedCount++;
                        }
                        continue;
                    }
                    if (fallback == null)
                        fallback = GetFallbackMaterial(importFolderAbs);
                    mats[i] = fallback;
                    changed = true;
                }
                if (mats.Length == 0)
                {
                    if (fallback == null)
                        fallback = GetFallbackMaterial(importFolderAbs);
                    mats = new[] { fallback };
                    changed = true;
                }
                if (changed)
                {
                    r.sharedMaterials = mats;
                    fixedCount++;
                }
            }
            if (fixedCount > 0)
                Debug.Log($"[OneClickUrdfImporter] gave {fixedCount} renderer(s) without a usable material the default lit material");
            if (upgradedCount > 0)
                Debug.Log($"[OneClickUrdfImporter] upgraded {upgradedCount} built-in material slot(s) to URP Lit");
        }

        private static bool UsingUrp()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            return pipeline != null && pipeline.GetType().Name.Contains("Universal");
        }

        // A shader URP can draw has one of its own passes; Standard / Legacy / Unlit built-ins have none.
        private static bool NeedsUrpUpgrade(Material m)
        {
            if (!UsingUrp() || m.shader == null)
                return false;
            return m.FindPass("UniversalForward") < 0 && m.FindPass("UniversalForwardOnly") < 0
                && m.FindPass("SRPDefaultUnlit") < 0;
        }

        // Standard → URP Lit, keeping colour, main/normal texture, metallic, smoothness, emission and transparency.
        // A material that is an asset (the importer's Materials/Default.mat) is converted in place so every user
        // keeps its reference; an in-memory one becomes a new asset in the import folder.
        private static Material UpgradeToUrpLit(Material m, string importFolderAbs)
        {
            var urp = Shader.Find("Universal Render Pipeline/Lit");
            if (urp == null)
                return m;

            Color color = m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
            Texture main = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
            Texture bump = m.HasProperty("_BumpMap") ? m.GetTexture("_BumpMap") : null;
            float metallic = m.HasProperty("_Metallic") ? m.GetFloat("_Metallic") : 0f;
            float smooth = m.HasProperty("_Glossiness") ? m.GetFloat("_Glossiness") : 0.5f;
            Color emission = m.HasProperty("_EmissionColor") ? m.GetColor("_EmissionColor") : Color.black;
            bool blend = m.HasProperty("_Mode") && m.GetFloat("_Mode") >= 2f || color.a < 0.99f;

            if (!AssetDatabase.Contains(m))
            {
                string folder = ("Assets" + Path.Combine(importFolderAbs, "Materials").Substring(Application.dataPath.Length)).Replace('\\', '/');
                Directory.CreateDirectory(Path.Combine(importFolderAbs, "Materials"));
                m = new Material(m) { name = m.name + "_URP" };
                AssetDatabase.CreateAsset(m, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + m.name + ".mat"));
            }

            Undo.RecordObject(m, "Upgrade material to URP Lit");
            m.shader = urp;
            m.SetColor("_BaseColor", color);
            m.SetTexture("_BaseMap", main);
            m.SetFloat("_Metallic", metallic);
            m.SetFloat("_Smoothness", smooth);
            if (bump != null)
            {
                m.SetTexture("_BumpMap", bump);
                m.EnableKeyword("_NORMALMAP");
            }
            if (emission.maxColorComponent > 0f)
            {
                m.SetColor("_EmissionColor", emission);
                m.EnableKeyword("_EMISSION");
            }
            if (blend)
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            EditorUtility.SetDirty(m);
            AssetDatabase.SaveAssetIfDirty(m);
            return m;
        }

        private static Material GetFallbackMaterial(string importFolderAbs)
        {
            string folder = ("Assets" + Path.Combine(importFolderAbs, "Materials").Substring(Application.dataPath.Length)).Replace('\\', '/');
            string path = folder + "/RobotDefault.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
                return existing;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
            var mat = new Material(shader) { name = "RobotDefault" };
            var grey = new Color(0.75f, 0.76f, 0.78f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", grey);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", grey);
            Directory.CreateDirectory(Path.Combine(importFolderAbs, "Materials"));
            AssetDatabase.Refresh();
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        // Safety net: any visual whose mesh reference came out empty is reconnected to the mesh asset its prefab
        // (or the "<part>_<n>.asset" next to that prefab) provides. Reports what it found.
        private static void RepairMissingMeshes(GameObject robot)
        {
            int missing = 0, repaired = 0;
            foreach (var mf in robot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh != null)
                    continue;
                missing++;
                Mesh mesh = null;
                var source = PrefabUtility.GetCorrespondingObjectFromSource(mf);
                if (source != null)
                    mesh = source.sharedMesh;
                if (mesh == null)
                {
                    string prefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(mf.gameObject);
                    if (!string.IsNullOrEmpty(prefabPath))
                        mesh = AssetDatabase.LoadAssetAtPath<Mesh>(
                            Path.Combine(Path.GetDirectoryName(prefabPath) ?? "", mf.gameObject.name + ".asset").Replace('\\', '/'));
                }
                if (mesh != null)
                {
                    mf.sharedMesh = mesh;
                    repaired++;
                }
                else
                {
                    Debug.LogError($"[OneClickUrdfImporter] No mesh for '{mf.gameObject.name}' under '{mf.transform.parent?.name}' — " +
                                   "right-click the robot's folder in Assets → Reimport, then reopen the scene.", mf);
                }
            }
            if (missing == 0)
                Debug.Log("[OneClickUrdfImporter] All visual meshes resolved.");
            else
                Debug.LogWarning($"[OneClickUrdfImporter] {missing} empty mesh reference(s), {repaired} repaired.");
        }

        // Walks up from the source file looking for package.xml, which marks a ROS package root.
        // Returns null if no package.xml is found — caller treats null as "no ROS package".
        private static string FindPackageRoot(string filePath)
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(filePath) ?? filePath);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "package.xml")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }

        // Fallback for packages without package.xml (e.g. URDF datasets): take the names used in
        // package://<name>/... references and return the nearest enclosing folder with that name.
        private static string FindPackageByReference(string filePath)
        {
            string text;
            try { text = File.ReadAllText(filePath); }
            catch (IOException) { return null; }
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(text, @"package://([^/""'\s]+)/"))
            {
                string name = m.Groups[1].Value;
                var dir = new DirectoryInfo(Path.GetDirectoryName(filePath) ?? filePath);
                while (dir != null)
                {
                    if (string.Equals(dir.Name, name, StringComparison.OrdinalIgnoreCase))
                        return dir.FullName;
                    string sibling = Path.Combine(dir.FullName, name);
                    if (Directory.Exists(sibling))
                        return sibling;
                    dir = dir.Parent;
                }
            }
            return null;
        }

        private static bool RunXacro(string xacroPath, string packageDir, out string flattenedUrdf, out string error)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "xacro",
                Arguments = $"\"{xacroPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // Lets xacro/rospkg resolve package:// and find-package lookups against the local clone.
            if (packageDir != null)
            {
                string searchRoot = Directory.GetParent(packageDir)?.FullName ?? packageDir;
                psi.EnvironmentVariables["ROS_PACKAGE_PATH"] = searchRoot;
                psi.EnvironmentVariables["ROBOSYNTH_XACRO_SEARCH_ROOT"] = searchRoot;

                // The pip-installed 'xacro' package resolves $(find pkg) exclusively via
                // ament_index_python, which expects a real colcon/ament build output - a plain
                // git clone doesn't have that. This shim intercepts the import and resolves
                // $(find pkg) by scanning ROBOSYNTH_XACRO_SEARCH_ROOT for a folder named `pkg`
                // that contains a package.xml, same lookup FindPackageRoot does on the C# side.
                string shimDir = WriteAmentIndexShim();
                string existingPythonPath = Environment.GetEnvironmentVariable("PYTHONPATH");
                psi.EnvironmentVariables["PYTHONPATH"] = string.IsNullOrEmpty(existingPythonPath)
                    ? shimDir
                    : shimDir + Path.PathSeparator + existingPythonPath;
            }

            try
            {
                using var process = Process.Start(psi);
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                {
                    flattenedUrdf = null;
                    error = string.IsNullOrWhiteSpace(stderr) ? "xacro exited with code " + process.ExitCode : stderr;
                    return false;
                }

                flattenedUrdf = stdout;
                error = null;
                return true;
            }
            catch (Exception e)
            {
                flattenedUrdf = null;
                error = "Could not run 'xacro'. Is it installed and on PATH? (" + e.Message + ")";
                return false;
            }
        }

        // Writes a fake ament_index_python module that resolves get_package_share_directory()
        // by scanning ROBOSYNTH_XACRO_SEARCH_ROOT for <root>/**/<pkg>/package.xml, and returns
        // the folder containing that Python module (for prepending to PYTHONPATH).
        private static string WriteAmentIndexShim()
        {
            string shimRoot = Path.Combine(Path.GetTempPath(), "RoboSynthXacroShim");
            string pkgDir = Path.Combine(shimRoot, "ament_index_python");
            Directory.CreateDirectory(pkgDir);

            File.WriteAllText(Path.Combine(pkgDir, "__init__.py"), string.Empty);

            File.WriteAllText(Path.Combine(pkgDir, "packages.py"),
@"import os

def get_package_share_directory(package_name):
    root = os.environ.get('ROBOSYNTH_XACRO_SEARCH_ROOT')
    if not root:
        raise Exception(""package '"" + package_name + ""' not found (no search root configured)"")
    for dirpath, dirnames, filenames in os.walk(root):
        if os.path.basename(dirpath) == package_name and 'package.xml' in filenames:
            return dirpath
    raise Exception(""package '"" + package_name + ""' not found under "" + root)
");

            return shimRoot;
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string dirPath in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            {
                if (dirPath.Contains(Path.DirectorySeparatorChar + ".git"))
                    continue;
                Directory.CreateDirectory(dirPath.Replace(sourceDir, destDir));
            }

            foreach (string filePath in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                if (filePath.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar))
                    continue;
                File.Copy(filePath, filePath.Replace(sourceDir, destDir), true);
            }
        }

        private static string SanitizeName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }
    }
}
