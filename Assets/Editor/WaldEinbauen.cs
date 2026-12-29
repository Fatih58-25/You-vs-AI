#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Random = UnityEngine.Random;

/// <summary>Macht aus dem Garten um das Haus einen Wald: Baeume, Unterholz, Waldboden, Nebel und einen Weg vom Ausgang zum Ziel.
/// Danach "Charaktere 2 einbauen" ausfuehren, damit das Wegenetz passt.</summary>
public static class WaldEinbauen
{
    private const string Ordner = "Assets/Blender/Forest/", Protokoll = "Logs/WaldEinbauen.txt";
    private static StringBuilder log;
    private static void Schreibe(string s) { log.AppendLine(s); File.WriteAllText(Protokoll, log.ToString()); }
    private static T Lade<T>(string name) where T : UnityEngine.Object => AssetDatabase.LoadAssetAtPath<T>(Ordner + name);

    // Masse in Unity: Haus x -18..22, z -25..4.7, Startfluegel x -4.4..8.4 bis z 25, Zaun x -29..33, z -36.3..15.7, Gelaende x -33..37, z -40.3..34.7
    private const float Boden = 0.07f;
    private static readonly Rect Gelaende = Rect.MinMaxRect(-33.1f, -40.4f, 37.1f, 34.7f);
    private static float WegX(float z) => 18.7f + 0.9f * Mathf.Sin((z - 16f) * 0.33f) * Mathf.InverseLerp(15.7f, 19f, z);

    [MenuItem("Tools/Game/Wald einbauen")]
    private static void Einbauen()
    {
        log = new StringBuilder(); Schreibe("Start " + DateTime.Now);
        try
        {
            Importieren();
            EditorSceneManager.SaveOpenScenes();
            Scene s = EditorSceneManager.OpenScene("Assets/Scenes/Level1.unity");
            Random.InitState(12);
            foreach (GameObject alt in s.GetRootGameObjects()) if (alt.name == "Forest") UnityEngine.Object.DestroyImmediate(alt);
            var wald = new GameObject("Forest"); SceneManager.MoveGameObjectToScene(wald, s);
            AssetDatabase.DeleteAsset(Ordner + "ForestMeshes.asset");
            netzDatei = false;

            Transform haus = GameObject.Find("Game_area1").transform; Transform[] teile = haus.GetComponentsInChildren<Transform>(true);
            foreach (Transform t in teile) if (t.name.StartsWith("Garden_Tree") || t.name.StartsWith("Garden_Bush") || t.name.StartsWith("Garden_Rock")) t.gameObject.SetActive(false);
            Physics.SyncTransforms();
            MeshFilter grund = teile.First(t => t.name == "Terrain").GetComponent<MeshFilter>();
            BodenBauen(grund, wald.transform);
            Pflanzen(wald.transform, grund.transform);
            Laternen(teile, wald.transform);
            Grenzen(wald.transform);
            HausLichter lichter = UnityEngine.Object.FindFirstObjectByType<HausLichter>(); lichter.wald = wald; EditorUtility.SetDirty(lichter);

            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.ExponentialSquared; RenderSettings.fogDensity = 0.03f; RenderSettings.fogColor = new Color(0.085f, 0.11f, 0.155f);
            EditorSceneManager.MarkSceneDirty(s); EditorSceneManager.SaveScene(s); AssetDatabase.SaveAssets();
            Fotos();
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
    }

    private static Material Stoff(string name, string shader, string bild, string normal, Vector2 kacheln, Color farbe)
    {
        Material m = Lade<Material>(name + ".mat");
        if (m == null) { m = new Material(Shader.Find(shader)); AssetDatabase.CreateAsset(m, Ordner + name + ".mat"); }
        m.shader = Shader.Find(shader); m.mainTexture = Lade<Texture2D>(bild + ".png"); m.mainTextureScale = kacheln; m.color = farbe; m.enableInstancing = true;
        if (normal != null) { m.SetTexture("_BumpMap", Lade<Texture2D>(normal + ".png")); m.EnableKeyword("_NORMALMAP"); m.SetFloat("_BumpScale", 1.1f); m.SetFloat("_Glossiness", 0.08f); }
        EditorUtility.SetDirty(m);
        return m;
    }

    private static void Importieren()
    {
        AssetDatabase.Refresh();
        foreach (string p in Directory.GetFiles(Ordner, "*.png").Select(p => p.Replace('\\', '/')))
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(p); bool normal = p.EndsWith("Normal.png"), karte = p.EndsWith("Twigs.png") || p.EndsWith("Needles.png") || p.EndsWith("Plants.png");
            if (imp.anisoLevel == 6) continue;
            imp.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default; imp.anisoLevel = 6; imp.maxTextureSize = 2048;
            if (karte) { imp.alphaIsTransparency = true; imp.mipMapsPreserveCoverage = true; imp.alphaTestReferenceValue = 0.35f; imp.wrapMode = TextureWrapMode.Clamp; }
            imp.SaveAndReimport();
        }
        Material rinde = Stoff("Bark", "Standard", "Bark", "BarkNormal", Vector2.one, Color.white), stein = Stoff("Rock", "Standard", "Bark", "BarkNormal", Vector2.one, new Color(0.75f, 0.85f, 0.9f));
        Stoff("ForestFloor", "Standard", "ForestFloor", "ForestFloorNormal", Vector2.one, new Color(0.9f, 0.9f, 0.9f));
        Material zweige = Stoff("Twigs", "Forest/Foliage", "Twigs", null, Vector2.one, new Color(0.8f, 0.78f, 0.76f)), nadeln = Stoff("Needles", "Forest/Foliage", "Needles", null, Vector2.one, new Color(1.25f, 1.25f, 1.25f)); Stoff("Plants", "Forest/Foliage", "Plants", null, Vector2.one, new Color(1.15f, 1.15f, 1.1f));
        foreach (string p in Directory.GetFiles(Ordner, "*.obj").Select(p => p.Replace('\\', '/')))
        {
            var imp = (ModelImporter)AssetImporter.GetAtPath(p);
            if (imp.materialImportMode == ModelImporterMaterialImportMode.None) continue;
            imp.materialImportMode = ModelImporterMaterialImportMode.None; imp.importAnimation = false; imp.animationType = ModelImporterAnimationType.None; imp.isReadable = true; imp.SaveAndReimport();
        }
        Directory.CreateDirectory(Ordner + "Prefabs"); AssetDatabase.DeleteAsset(Ordner + "ForestTrees.asset");
        foreach (string name in Baeume.Concat(Einzeln))
        {
            var g = new GameObject(name); bool baum = Baeume.Contains(name);
            var stufen = new List<Renderer>();
            for (int l = 0; l < (baum ? 2 : 1); l++)
            {
                Mesh m = baum ? Baumnetz($"{name}_LOD{l}") : Lade<Mesh>(name + ".obj"); if (l == 0) Schreibe($"{name}: {m.triangles.Length / 3} Dreiecke, {m.subMeshCount} Stoffe");
                GameObject t = baum ? new GameObject("LOD" + l) : g; if (baum) t.transform.SetParent(g.transform);
                t.AddComponent<MeshFilter>().sharedMesh = m; MeshRenderer r = t.AddComponent<MeshRenderer>();
                r.sharedMaterials = m.subMeshCount == 2 ? new[] { rinde, name.StartsWith("Pine") ? nadeln : zweige } : new[] { name.StartsWith("Rock") ? stein : rinde };
                r.shadowCastingMode = l == 0 ? ShadowCastingMode.On : ShadowCastingMode.Off; stufen.Add(r);
            }
            if (baum)
            {
                LODGroup lod = g.AddComponent<LODGroup>(); lod.SetLODs(new[] { new LOD(0.42f, new[] { stufen[0] }), new LOD(0.1f, new[] { stufen[1] }) }); lod.RecalculateBounds();
                CapsuleCollider c = g.AddComponent<CapsuleCollider>(); c.radius = name.StartsWith("Pine") ? 0.32f : 0.42f; c.height = 6f; c.center = Vector3.up * 2.6f;
            }
            else { MeshCollider c = g.AddComponent<MeshCollider>(); c.convex = false; }
            PrefabUtility.SaveAsPrefabAsset(g, $"{Ordner}Prefabs/{name}.prefab"); UnityEngine.Object.DestroyImmediate(g);
        }
    }

    /// <summary>Rinde und Zweige stehen in der Datei als zwei Gruppen, daraus wird ein Netz mit zwei Stoffen.</summary>
    private static Mesh Baumnetz(string name)
    {
        Mesh[] teile = AssetDatabase.LoadAllAssetsAtPath($"{Ordner}{name}.obj").OfType<Mesh>().OrderBy(t => t.name.Contains("Card") ? 1 : 0).ToArray();
        var m = new Mesh { name = name }; m.CombineMeshes(teile.Select(t => new CombineInstance { mesh = t, transform = Matrix4x4.identity }).ToArray(), false); m.RecalculateTangents(); m.RecalculateBounds();
        if (File.Exists(Ordner + "ForestTrees.asset")) AssetDatabase.AddObjectToAsset(m, Ordner + "ForestTrees.asset"); else AssetDatabase.CreateAsset(m, Ordner + "ForestTrees.asset");
        return m;
    }

    private static readonly string[] Baeume = { "BareTree1", "BareTree2", "BareTree3", "BareTree4", "Pine1", "Pine2", "Pine3" }, Einzeln = { "Log1", "Rock1", "Rock2" };
    private static bool netzDatei;
    private static void Merke(Mesh m) { if (!netzDatei) AssetDatabase.CreateAsset(m, Ordner + "ForestMeshes.asset"); else AssetDatabase.AddObjectToAsset(m, Ordner + "ForestMeshes.asset"); netzDatei = true; }

    /// <summary>Im Gelaende bleibt der flache Boden, dahinter steigt der Wald huegelig an.</summary>
    private static void BodenBauen(MeshFilter grund, Transform wald)
    {
        Material boden = Lade<Material>("ForestFloor.mat");
        Mesh alt = PrefabUtility.GetCorrespondingObjectFromOriginalSource(grund) is MeshFilter o && o != null ? o.sharedMesh : grund.sharedMesh;
        Mesh m = UnityEngine.Object.Instantiate(alt); m.name = "Terrain"; m.uv = m.vertices.Select(v => grund.transform.TransformPoint(v)).Select(v => new Vector2(v.x, v.z) / 3.2f).ToArray(); m.RecalculateTangents(); Merke(m);
        grund.sharedMesh = m; grund.GetComponent<Renderer>().sharedMaterials = Enumerable.Repeat(boden, m.subMeshCount).ToArray();

        const float weit = 45f, schritt = 2.5f; var v2 = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
        int nx = Mathf.CeilToInt((Gelaende.width + 2 * weit) / schritt), nz = Mathf.CeilToInt((Gelaende.height + 2 * weit) / schritt);
        for (int z = 0; z <= nz; z++) for (int x = 0; x <= nx; x++) { float px = Gelaende.xMin - weit + x * schritt, pz = Gelaende.yMin - weit + z * schritt; v2.Add(new Vector3(px, Hoehe(px, pz), pz)); uv.Add(new Vector2(px, pz) / 3.2f); }
        for (int z = 0; z < nz; z++)
            for (int x = 0; x < nx; x++)
            {
                int a = z * (nx + 1) + x, b = a + nx + 1; Vector3 mitte = (v2[a] + v2[b + 1]) * 0.5f;
                if (Rect.MinMaxRect(Gelaende.xMin + 1.6f, Gelaende.yMin + 1.6f, Gelaende.xMax - 1.6f, Gelaende.yMax - 1.6f).Contains(new Vector2(mitte.x, mitte.z))) continue;
                tri.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            }
        var aussen = new Mesh { name = "Hills", vertices = v2.ToArray(), uv = uv.ToArray(), triangles = tri.ToArray() }; aussen.RecalculateNormals(); aussen.RecalculateTangents(); aussen.RecalculateBounds(); Merke(aussen);
        var go = new GameObject("Hills"); go.transform.SetParent(wald); go.AddComponent<MeshFilter>().sharedMesh = aussen; go.AddComponent<MeshRenderer>().sharedMaterial = boden; go.AddComponent<MeshCollider>().sharedMesh = aussen;
    }

    private static float Hoehe(float x, float z)
    {
        float weg = Mathf.Max(Mathf.Max(Gelaende.xMin - x, x - Gelaende.xMax), Mathf.Max(Gelaende.yMin - z, z - Gelaende.yMax));
        if (z > 34f) weg *= Mathf.Lerp(0.35f, 1f, Mathf.InverseLerp(5f, 14f, Mathf.Abs(x - 18.4f)));
        return weg <= 0f ? Boden - 0.06f : Boden - 0.06f + Mathf.Min(weg, 30f) * 0.13f + (Mathf.PerlinNoise(x * 0.09f + 50f, z * 0.09f + 50f) - 0.35f) * Mathf.Min(1f, weg / 8f) * 2.6f;
    }

    private static bool Frei(Vector3 p, Transform grund, float abstand)
    {
        if (!Gelaende.Contains(new Vector2(p.x, p.z))) return true;
        if (!Physics.Raycast(new Vector3(p.x, 40f, p.z), Vector3.down, out RaycastHit h, 60f, ~0, QueryTriggerInteraction.Ignore) || h.transform != grund) return false;
        return Physics.OverlapCapsule(p + Vector3.up * (abstand + 0.15f), p + Vector3.up * 4f, abstand, ~0, QueryTriggerInteraction.Ignore).All(c => c.transform == grund || c.name.StartsWith("Garden_Fence") && abstand < 0.7f);
    }

    private static float VomWeg(Vector3 p) => p.z < 4f || Mathf.Abs(p.x - 18.7f) > 12f ? 99f : p.z < 15.7f ? Mathf.Abs(p.x - Mathf.Lerp(20f, 18.7f, Mathf.InverseLerp(6f, 14f, p.z))) : Mathf.Abs(p.x - WegX(p.z)) + Mathf.Max(0f, p.z - 32f);

    private static void Pflanzen(Transform wald, Transform grund)
    {
        // Baeume: dicht hinter dem Zaun, lockerer im Garten
        Transform unter = new GameObject("Trees").transform; unter.SetParent(wald); var orte = new List<Vector3>(); int[] zahl = new int[Baeume.Length];
        var vorlagen = Baeume.Select(n => Lade<GameObject>($"Prefabs/{n}.prefab")).ToArray();
        for (int versuch = 0; versuch < 9000 && orte.Count < 330; versuch++)
        {
            float rand = 26f; var p = new Vector3(Random.Range(Gelaende.xMin - rand, Gelaende.xMax + rand), 0f, Random.Range(Gelaende.yMin - rand, Gelaende.yMax + rand));
            if (p.z > 30f && Mathf.Abs(p.x - 18.4f) < 3.6f + (p.z - 30f) * 0.09f) continue; // Schneise, durch die der Mond scheint
            // Die Aeste duerfen nicht durch die Wand ins Haus ragen
            if (new Vector2(Mathf.Max(-18.1f - p.x, p.x - 22f, 0f), Mathf.Max(-25.3f - p.z, p.z - 4.7f, 0f)).magnitude < 7f) continue;
            bool garten = p.x > -28.4f && p.x < 32.4f && p.z > -35.7f && p.z < 15f; if (garten && Random.value < 0.72f) continue;
            float eng = garten ? 4.2f : 2.7f; if (VomWeg(p) < (p.z > 15.7f ? 1.9f : 2.6f) || orte.Any(q => (q - p).sqrMagnitude < eng * eng) || !Frei(new Vector3(p.x, Boden, p.z), grund, 1.9f)) continue;
            orte.Add(p); p.y = Gelaende.Contains(new Vector2(p.x, p.z)) ? Boden : Hoehe(p.x, p.z);
            int art = Random.value < (garten ? 0.75f : 0.45f) ? Random.Range(0, 4) : Random.Range(4, 7); zahl[art]++;
            Setze(vorlagen[art], p, Random.Range(0.75f, 1.2f), unter, 5f);
        }
        Schreibe($"Baeume: {string.Join(", ", Baeume.Select((n, i) => $"{n} {zahl[i]}"))}");

        int steine = 0;
        for (int versuch = 0; versuch < 900 && steine < 46; versuch++)
        {
            var p = new Vector3(Random.Range(Gelaende.xMin, Gelaende.xMax), Boden, Random.Range(Gelaende.yMin, Gelaende.yMax)); bool holz = steine % 5 == 0;
            if (VomWeg(p) < (holz ? 3.2f : 1.7f) || !Frei(p, grund, holz ? 2f : 0.9f)) continue;
            steine++; Setze(Lade<GameObject>($"Prefabs/{(holz ? "Log1" : Random.value < 0.5f ? "Rock1" : "Rock2")}.prefab"), p + Vector3.down * 0.06f, holz ? Random.Range(0.8f, 1.2f) : Random.Range(0.35f, 1.5f), unter, holz ? 3f : 20f);
        }

        // Kleines Gruen zusammengefasst, damit es nicht hunderte einzelne Objekte sind
        Mesh Netz(string n) => Lade<Mesh>(n + ".obj"); Mesh[] gras = { Netz("Grass1"), Netz("Grass2"), Netz("Grass1") }, farn = { Netz("Fern1"), Netz("Fern2"), Netz("Shrub1") };
        var felder = new Dictionary<Vector2Int, List<CombineInstance>>(); int busch = 0;
        for (int versuch = 0; versuch < 16000 && busch < 4200; versuch++)
        {
            var p = new Vector3(Random.Range(Gelaende.xMin - 6f, Gelaende.xMax + 6f), Boden, Random.Range(Gelaende.yMin - 6f, Gelaende.yMax + 6f)); float dicht = Mathf.PerlinNoise(p.x * 0.17f + 9f, p.z * 0.17f + 3f); bool gross = Random.value < 0.24f; float ab = VomWeg(p);
            if (Random.value > dicht * 1.7f - 0.25f && ab > 5f || ab < (gross ? 1.5f : 0.95f) || !Frei(p, grund, gross ? 0.45f : 0.25f)) continue;
            if (!Gelaende.Contains(new Vector2(p.x, p.z))) p.y = Hoehe(p.x, p.z); busch++;
            var feld = new Vector2Int(Mathf.FloorToInt(p.x / 12f), Mathf.FloorToInt(p.z / 12f)); if (!felder.TryGetValue(feld, out var l)) felder[feld] = l = new List<CombineInstance>();
            Mesh m = gross ? farn[Random.Range(0, 3)] : gras[Random.Range(0, 3)]; l.Add(new CombineInstance { mesh = m, transform = Matrix4x4.TRS(p, Quaternion.Euler(0, Random.Range(0f, 360f), 0), Vector3.one * Random.Range(0.7f, 1.35f)) });
        }
        Transform gruen = new GameObject("Plants").transform; gruen.SetParent(wald); Material stoff = Lade<Material>("Plants.mat"); int nr = 0;
        foreach (var f in felder)
        {
            var m = new Mesh { name = "Plants " + nr }; m.CombineMeshes(f.Value.ToArray()); m.RecalculateBounds(); Merke(m);
            var go = new GameObject("Plants " + nr++); go.transform.SetParent(gruen); go.AddComponent<MeshFilter>().sharedMesh = m; MeshRenderer r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = stoff; r.shadowCastingMode = ShadowCastingMode.Off;
        }
        Schreibe($"Steine und Holz {steine}, Pflanzen {busch} in {felder.Count} Feldern");
    }

    private static void Setze(GameObject vorlage, Vector3 p, float gross, Transform unter, float schief)
    {
        var g = (GameObject)PrefabUtility.InstantiatePrefab(vorlage, unter);
        g.transform.SetPositionAndRotation(p, Quaternion.Euler(Random.Range(-schief, schief), Random.Range(0f, 360f), Random.Range(-schief, schief))); g.transform.localScale = Vector3.one * gross;
    }

    /// <summary>Statt der leuchtenden Stangen richtige Laternen, dazu drei am Weg. Sie brennen auch ohne Strom (Name enthaelt "Laterne").</summary>
    private static void Laternen(Transform[] teile, Transform wald)
    {
        HausLichter licht = UnityEngine.Object.FindFirstObjectByType<HausLichter>();
        for (int i = licht.lampen.Count - 1; i >= 0; i--) if (licht.lampen[i] == null) { licht.lampen.RemoveAt(i); licht.staerken.RemoveAt(i); }
        Material eisen = Lade<Material>("Iron.mat"), glas = Lade<Material>("LanternGlass.mat");
        if (eisen == null) { eisen = new Material(Shader.Find("Standard")) { color = new Color(0.06f, 0.06f, 0.065f) }; eisen.SetFloat("_Metallic", 0.6f); eisen.SetFloat("_Glossiness", 0.35f); AssetDatabase.CreateAsset(eisen, Ordner + "Iron.mat"); }
        if (glas == null) { glas = new Material(Shader.Find("Unlit/Color")) { color = new Color(1f, 0.74f, 0.36f) }; AssetDatabase.CreateAsset(glas, Ordner + "LanternGlass.mat"); }
        glas.shader = Shader.Find("Unlit/Color"); EditorUtility.SetDirty(glas);
        GameObject Bauen(string name, Vector3 ort)
        {
            var g = new GameObject(name); g.transform.SetParent(wald); g.transform.SetPositionAndRotation(ort, Quaternion.Euler(Random.Range(-2.5f, 2.5f), Random.Range(0f, 90f), Random.Range(-2.5f, 2.5f)));
            void Teil(PrimitiveType art, Vector3 p, Vector3 gross, Material m, bool hart = false)
            {
                GameObject t = GameObject.CreatePrimitive(art); if (!hart) UnityEngine.Object.DestroyImmediate(t.GetComponent<Collider>());
                t.transform.SetParent(g.transform, false); t.transform.localPosition = p; t.transform.localScale = gross; Renderer r = t.GetComponent<Renderer>(); r.sharedMaterial = m; r.shadowCastingMode = ShadowCastingMode.Off;
            }
            Teil(PrimitiveType.Cylinder, new Vector3(0, 0.1f, 0), new Vector3(0.2f, 0.1f, 0.2f), eisen); Teil(PrimitiveType.Cylinder, new Vector3(0, 1.05f, 0), new Vector3(0.07f, 1.05f, 0.07f), eisen, true); Teil(PrimitiveType.Sphere, new Vector3(0, 0.95f, 0), Vector3.one * 0.12f, eisen);
            Teil(PrimitiveType.Cube, new Vector3(0, 2.12f, 0), new Vector3(0.25f, 0.03f, 0.25f), eisen); foreach (int x in new[] { -1, 1 }) foreach (int z in new[] { -1, 1 }) Teil(PrimitiveType.Cube, new Vector3(x * 0.11f, 2.29f, z * 0.11f), new Vector3(0.018f, 0.32f, 0.018f), eisen);
            Teil(PrimitiveType.Cube, new Vector3(0, 2.46f, 0), new Vector3(0.31f, 0.03f, 0.31f), eisen); Teil(PrimitiveType.Cube, new Vector3(0, 2.5f, 0), new Vector3(0.2f, 0.06f, 0.2f), eisen); Teil(PrimitiveType.Sphere, new Vector3(0, 2.57f, 0), Vector3.one * 0.07f, eisen); Teil(PrimitiveType.Capsule, new Vector3(0, 2.25f, 0), new Vector3(0.07f, 0.09f, 0.07f), glas);
            return g;
        }
        foreach (Transform t in teile) if ((t.name.StartsWith("Garten_Laterne") || t.name.StartsWith("Garden_Lantern")) && t.TryGetComponent(out MeshRenderer alt)) { alt.enabled = false; Bauen("Old " + t.name, t.position); }
        int nr = 0;
        foreach ((float z, float seite) in new[] { (13.6f, -1.75f), (20.5f, 1.7f), (28.5f, -1.8f) })
        {
            GameObject g = Bauen("Laterne Weg " + ++nr, new Vector3(WegX(z) + seite, Boden, z));
            Licht(licht, g.transform, "Laterne Weg Licht " + nr, g.transform.position + Vector3.up * 2.3f, new Color(1f, 0.66f, 0.34f), 10f, 2.4f, LightShadows.Soft);
        }
        // Kaltes Mondlicht zwischen den Baeumen
        nr = 0; foreach (Vector3 p in new[] { new Vector3(14f, 7f, 13f), new Vector3(24f, 8f, 20f), new Vector3(15f, 8f, 29f), new Vector3(23f, 7f, 34f) }) Licht(licht, wald, "Moon Forest " + ++nr, p, new Color(0.5f, 0.66f, 1f), 18f, 1.25f, LightShadows.None);
        EditorUtility.SetDirty(licht);

        // Der Mond selbst, tief ueber den Baeumen am Ende des Weges
        Material mond = Lade<Material>("Moon.mat"); if (mond == null) { mond = new Material(Shader.Find("Sprites/Default")); AssetDatabase.CreateAsset(mond, Ordner + "Moon.mat"); } mond.mainTexture = Lade<Texture2D>("Moon.png"); mond.color = new Color(0.85f, 0.88f, 0.95f, 1f); mond.renderQueue = 2600; EditorUtility.SetDirty(mond);
        GameObject scheibe = GameObject.CreatePrimitive(PrimitiveType.Quad); UnityEngine.Object.DestroyImmediate(scheibe.GetComponent<Collider>()); scheibe.name = "Moon"; scheibe.transform.SetParent(wald); scheibe.transform.position = new Vector3(17.5f, 88f, 330f); scheibe.transform.rotation = Quaternion.LookRotation(scheibe.transform.position - new Vector3(18f, 1f, 10f)); scheibe.transform.localScale = Vector3.one * 105f;
        MeshRenderer mr = scheibe.GetComponent<MeshRenderer>(); mr.sharedMaterial = mond; mr.shadowCastingMode = ShadowCastingMode.Off;

        // Klare Scheiben, sonst sieht man im Mondlicht nur Milchglas statt den Wald
        Material fenster = Lade<Material>("Window.mat");
        if (fenster == null) { fenster = new Material(Shader.Find("Standard")); AssetDatabase.CreateAsset(fenster, Ordner + "Window.mat"); }
        fenster.color = new Color(0.02f, 0.025f, 0.03f, 0.18f); fenster.SetFloat("_Mode", 3f); fenster.SetInt("_SrcBlend", (int)BlendMode.One); fenster.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha); fenster.SetInt("_ZWrite", 0); fenster.EnableKeyword("_ALPHAPREMULTIPLY_ON"); fenster.renderQueue = 3000; fenster.SetFloat("_Glossiness", 0.8f); fenster.SetFloat("_SpecularHighlights", 0f); fenster.EnableKeyword("_SPECULARHIGHLIGHTS_OFF"); EditorUtility.SetDirty(fenster);
        foreach (Transform t in teile) if (t.name.EndsWith("_WindowGlass") && t.TryGetComponent(out MeshRenderer scheiben)) scheiben.sharedMaterial = fenster;
    }

    private static void Licht(HausLichter licht, Transform unter, string name, Vector3 ort, Color farbe, float weit, float stark, LightShadows schatten)
    {
        Light l = new GameObject(name).AddComponent<Light>(); l.transform.SetParent(unter); l.transform.position = ort;
        l.type = LightType.Point; l.color = farbe; l.range = weit; l.intensity = stark; l.shadows = schatten; l.renderMode = LightRenderMode.ForcePixel; licht.lampen.Add(l); licht.staerken.Add(stark);
    }

    private static void Grenzen(Transform wald)
    {
        foreach ((Vector3 m, Vector3 g) in new[] { (new Vector3(2f, 3f, 34.2f), new Vector3(72f, 6f, 0.6f)), (new Vector3(2f, 3f, -39.9f), new Vector3(72f, 6f, 0.6f)), (new Vector3(-32.6f, 3f, -3f), new Vector3(0.6f, 6f, 76f)), (new Vector3(36.6f, 3f, -3f), new Vector3(0.6f, 6f, 76f)) })
        { var go = new GameObject("Border"); go.transform.SetParent(wald); go.transform.position = m; go.AddComponent<BoxCollider>().size = g; }
    }

    [MenuItem("Tools/Game/Test/Wald fotografieren")]
    private static void Fotos()
    {
        var go = new GameObject("_Foto"); Camera k = go.AddComponent<Camera>(); k.nearClipPlane = 0.05f; k.farClipPlane = 1000f; k.fieldOfView = 72f; k.allowMSAA = true;
        HausLichter licht = UnityEngine.Object.FindFirstObjectByType<HausLichter>(); var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
        try
        {
            foreach ((string name, Vector3 von, Vector3 zu) in new[] { ("Ausgang", new Vector3(20.2f, 1.7f, 6.2f), new Vector3(18.7f, 1.7f, 18f)), ("Weg", new Vector3(18.7f, 1.7f, 15f), new Vector3(18.7f, 2.2f, 30f)), ("Mond", new Vector3(18.4f, 1.7f, 23f), new Vector3(18.2f, 6f, 45f)), ("Zurueck", new Vector3(18.9f, 1.7f, 27f), new Vector3(19f, 3f, 5f)), ("Fenster", new Vector3(15.2f, 1.7f, 3.2f), new Vector3(15.2f, 1.9f, 12f)), ("Fenster_oben", new Vector3(-15.5f, 5.1f, -2.6f), new Vector3(-30f, 5f, -2.4f)), ("Oben", new Vector3(34f, 24f, 40f), new Vector3(5f, 0f, 0f)) })
            {
                k.transform.position = von; k.transform.LookAt(zu); if (licht != null) licht.Zeige(von); k.targetTexture = rt; k.Render();
                RenderTexture.active = rt; var t = new Texture2D(1280, 720, TextureFormat.RGB24, false); t.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0); File.WriteAllBytes($"Logs/Testbilder/Wald_{name}.png", t.EncodeToPNG()); RenderTexture.active = null; UnityEngine.Object.DestroyImmediate(t);
            }
        }
        finally { k.targetTexture = null; rt.Release(); UnityEngine.Object.DestroyImmediate(go); }
    }
}
#endif
