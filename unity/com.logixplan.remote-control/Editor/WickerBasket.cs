// A woven wicker basket for the test workcell, generated in the editor: a rounded-rectangle basket with walls that
// flare out a little, a thick rolled rim and a floor, textured with a procedural weave (strands over and under
// upright stakes) and a matching normal map. It is only the look: the basket's physics stay the invisible floor and
// wall boxes the workcell builder makes (a hollow container needs several colliders).
//
// Assets go to Assets/TaskWorkcell: wicker_basket.asset (mesh), wicker_albedo.png, wicker_normal.png, wicker.mat.

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RobotMarket.RemoteControl.Editor
{
    static class WickerBasket
    {
        const string Dir = "Assets/TaskWorkcell";
        const int TexSize = 256;
        const float TileMetres = 0.08f;          // one texture tile: 8 stakes, 16 strands (5 mm each)

        /// <summary>Add the basket's look as a child of `parent`, a box `size` metres (x width, y height, z depth)
        /// centred on the parent (whose scale may be the box size - it is cancelled).</summary>
        public static GameObject AddVisual(Transform parent, Vector3 size)
        {
            var old = parent.Find("basket_visual");
            if (old != null) Object.DestroyImmediate(old.gameObject);
            var go = new GameObject("basket_visual");
            go.transform.SetParent(parent, false);
            var s = parent.lossyScale;
            go.transform.localScale = new Vector3(1f / s.x, 1f / s.y, 1f / s.z);    // build in metres
            go.AddComponent<MeshFilter>().sharedMesh = MakeMesh(size);
            go.AddComponent<MeshRenderer>().sharedMaterial = MakeMaterial();
            return go;
        }

        // ── shape ─────────────────────────────────────────────────────────────

        // a rounded rectangle (x, z), counter-clockwise from above, and the arc length at each point
        static List<Vector2> Outline(float w, float d, float r, int perCorner, List<float> arc)
        {
            r = Mathf.Min(r, w / 2f - 1e-4f, d / 2f - 1e-4f);
            var pts = new List<Vector2>();
            var centres = new[] { new Vector2(w / 2 - r, d / 2 - r), new Vector2(-w / 2 + r, d / 2 - r),
                                  new Vector2(-w / 2 + r, -d / 2 + r), new Vector2(w / 2 - r, -d / 2 + r) };
            for (int c = 0; c < 4; c++)
                for (int i = 0; i <= perCorner; i++)
                {
                    float a = (c + i / (float)perCorner) * Mathf.PI / 2f;
                    pts.Add(centres[c] + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r);
                }
            arc.Clear();
            float total = 0f;
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0) total += Vector2.Distance(pts[i], pts[i - 1]);
                arc.Add(total);
            }
            return pts;
        }

        static Mesh MakeMesh(Vector3 size)
        {
            float W = size.x, H = size.y, D = size.z;
            float y0 = -H / 2f, rim = 0.0075f, wall = 0.007f, floorT = 0.008f;
            float yTop = H / 2f - rim;
            const int corner = 8, rows = 6, tube = 12;
            var arcB = new List<float>();
            var arcT = new List<float>();
            // the bottom a little smaller than the top: a flared basket
            var bottom = Outline(W * 0.9f, D * 0.9f, 0.03f, corner, arcB);
            var top = Outline(W * 1.02f, D * 1.02f, 0.036f, corner, arcT);
            int n = bottom.Count;
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var tri = new List<int>();

            Vector2 Inset(List<Vector2> o, int i, float by)
            {
                var prev = o[(i - 1 + o.Count) % o.Count];
                var next = o[(i + 1) % o.Count];
                var t = (next - prev).normalized;
                return o[i] - new Vector2(t.y, -t.x) * by;          // outward normal is (t.y, -t.x) for CCW
            }

            void Wall(float inset, bool inward, float yA, float yB)
            {
                int start = v.Count;
                for (int k = 0; k <= rows; k++)
                {
                    float f = k / (float)rows;
                    float y = Mathf.Lerp(yA, yB, f);
                    float ty = Mathf.InverseLerp(y0, yTop, y);
                    for (int i = 0; i < n; i++)
                    {
                        var p = Vector2.Lerp(Inset(bottom, i, inset), Inset(top, i, inset), ty);
                        v.Add(new Vector3(p.x, y, p.y));
                        uv.Add(new Vector2(Mathf.Lerp(arcB[i], arcT[i], ty) / TileMetres, (y - y0) / TileMetres));
                    }
                }
                for (int k = 0; k < rows; k++)
                    for (int i = 0; i < n; i++)
                    {
                        int a = start + k * n + i, b = start + k * n + (i + 1) % n;
                        int c = a + n, d = b + n;
                        // Unity: front faces wind clockwise (normal = cross(b - a, c - a))
                        if (inward) { tri.AddRange(new[] { a, b, c, b, d, c }); }
                        else { tri.AddRange(new[] { a, c, b, b, c, d }); }
                    }
            }

            void Disc(float inset, float y, bool up)
            {
                int centre = v.Count;
                v.Add(new Vector3(0f, y, 0f));
                uv.Add(new Vector2(0.5f, 0.5f));
                float ty = Mathf.InverseLerp(y0, yTop, y);
                for (int i = 0; i < n; i++)
                {
                    var p = Vector2.Lerp(Inset(bottom, i, inset), Inset(top, i, inset), ty);
                    v.Add(new Vector3(p.x, y, p.y));
                    uv.Add(new Vector2(p.x / TileMetres, p.y / TileMetres));
                }
                for (int i = 0; i < n; i++)
                {
                    int a = centre + 1 + i, b = centre + 1 + (i + 1) % n;
                    if (up) tri.AddRange(new[] { centre, b, a });
                    else tri.AddRange(new[] { centre, a, b });
                }
            }

            Wall(0f, false, y0, yTop);                               // outside
            Wall(wall, true, y0 + floorT, yTop);                     // inside
            Disc(wall, y0 + floorT, true);                           // floor (inside)
            Disc(0f, y0, false);                                     // underside
            // the rolled rim: a tube along the top, between the outer and the inner wall
            int rimStart = v.Count;
            for (int i = 0; i <= n; i++)
            {
                int j = i % n;
                var centre = Inset(top, j, wall / 2f);
                var prev = top[(j - 1 + n) % n];
                var next = top[(j + 1) % n];
                var t = (next - prev).normalized;
                var outward = new Vector3(t.y, 0f, -t.x);
                for (int k = 0; k <= tube; k++)
                {
                    float a = k / (float)tube * Mathf.PI * 2f;
                    var p = new Vector3(centre.x, yTop, centre.y) + outward * (Mathf.Cos(a) * rim) + Vector3.up * (Mathf.Sin(a) * rim);
                    v.Add(p);
                    uv.Add(new Vector2((i < n ? arcT[j] : arcT[n - 1] + Vector2.Distance(top[n - 1], top[0])) / TileMetres * 2f,
                                       k / (float)tube * 0.25f));
                }
            }
            for (int i = 0; i < n; i++)
                for (int k = 0; k < tube; k++)
                {
                    int a = rimStart + i * (tube + 1) + k, b = a + 1;
                    int c = a + tube + 1, d = c + 1;
                    tri.AddRange(new[] { a, b, c, b, d, c });
                }

            var mesh = new Mesh { name = "wicker_basket" };
            mesh.SetVertices(v);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tri, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            if (!AssetDatabase.IsValidFolder(Dir)) AssetDatabase.CreateFolder("Assets", "TaskWorkcell");
            var path = $"{Dir}/wicker_basket.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        // ── material ──────────────────────────────────────────────────────────

        // One texel of the weave: horizontal canes (16 per tile) passing over and under upright stakes (8 per tile);
        // where a cane dips behind, the stake shows in front. Returns the colour and the height (for the normal map).
        static Color Weave(int x, int y, float[] tint, out float height)
        {
            const int band = TexSize / 16, step = TexSize / 8;
            var cane = new Color(0.80f, 0.64f, 0.42f);
            var stakeCol = new Color(0.70f, 0.55f, 0.36f);
            int row = y / band;
            float across = (y % band + 0.5f) / band;                                    // 0…1 across a cane
            float profile = Mathf.Sqrt(Mathf.Max(0f, Mathf.Sin(Mathf.PI * across)));    // full, round cane
            int shift = (row % 2) * step;                                               // rows alternate
            float phase = (x + shift) % (2 * step);
            float over = Mathf.Cos(2f * Mathf.PI * phase / (2f * step));                // +1 over a stake, -1 behind
            float caneHeight = profile * (0.78f + 0.22f * over);
            float dxs = Mathf.Abs(phase - step), sw = step * 0.42f;
            float stakeProfile = dxs < sw ? Mathf.Cos(Mathf.PI / 2f * dxs / sw) : 0f;
            float front = stakeProfile * Mathf.Clamp01(-over * 1.6f);                  // the stake in front
            float grain = 0.95f + 0.05f * Mathf.Sin(y * 1.7f + row) * Mathf.Sin(x * 0.35f + row * 2);
            var caneColour = cane * tint[row % tint.Length] * grain * (0.25f + 0.75f * caneHeight);
            var stakeColour = stakeCol * (0.45f + 0.55f * stakeProfile) * (0.97f + 0.03f * Mathf.Sin(y * 0.9f));
            height = Mathf.Max(caneHeight, front * 1.05f);
            var c = Color.Lerp(caneColour, stakeColour, front);
            c.a = 1f;
            return c;
        }

        static Material MakeMaterial()
        {
            if (!AssetDatabase.IsValidFolder(Dir)) AssetDatabase.CreateFolder("Assets", "TaskWorkcell");
            var height = new float[TexSize, TexSize];
            var albedo = new Texture2D(TexSize, TexSize, TextureFormat.RGB24, true);
            var rng = new System.Random(7);
            var tint = new float[16];
            for (int i = 0; i < tint.Length; i++) tint[i] = 0.9f + 0.2f * (float)rng.NextDouble();
            for (int y = 0; y < TexSize; y++)
                for (int x = 0; x < TexSize; x++)
                {
                    albedo.SetPixel(x, y, Weave(x, y, tint, out float h));
                    height[x, y] = h;
                }
            albedo.Apply();
            var normal = new Texture2D(TexSize, TexSize, TextureFormat.RGB24, true);
            const float strength = 3.0f;
            for (int y = 0; y < TexSize; y++)
                for (int x = 0; x < TexSize; x++)
                {
                    float dx = height[(x + 1) % TexSize, y] - height[(x - 1 + TexSize) % TexSize, y];
                    float dy = height[x, (y + 1) % TexSize] - height[x, (y - 1 + TexSize) % TexSize];
                    var nrm = new Vector3(-dx * strength, -dy * strength, 1f).normalized;
                    normal.SetPixel(x, y, new Color(nrm.x * 0.5f + 0.5f, nrm.y * 0.5f + 0.5f, nrm.z * 0.5f + 0.5f));
                }
            normal.Apply();
            var albedoTex = SavePng(albedo, $"{Dir}/wicker_albedo.png", false);
            var normalTex = SavePng(normal, $"{Dir}/wicker_normal.png", true);
            Object.DestroyImmediate(albedo);
            Object.DestroyImmediate(normal);

            var path = $"{Dir}/wicker.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.color = Color.white;
            foreach (var prop in new[] { "_BaseMap", "_MainTex", "_BaseColorMap" })
                if (mat.HasProperty(prop)) mat.SetTexture(prop, albedoTex);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            foreach (var prop in new[] { "_BumpMap", "_NormalMap" })
                if (mat.HasProperty(prop)) mat.SetTexture(prop, normalTex);
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_NORMALMAP_TANGENT_SPACE");
            if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 1.2f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.18f);
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.18f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Texture2D SavePng(Texture2D tex, string assetPath, bool normalMap)
        {
            var full = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? "", assetPath);
            File.WriteAllBytes(full, tex.EncodeToPNG());
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                importer.textureType = normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
                importer.sRGBTexture = !normalMap;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.mipmapEnabled = true;
                importer.anisoLevel = 4;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }
    }
}
