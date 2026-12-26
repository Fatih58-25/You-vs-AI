#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Baut Assets/Blender/Game_area1 in die Szene Level1 ein: Haus, Collider, Lichter, Spawnpunkte.
/// Kann nach jedem neuen Blender-Export noch einmal ausgefuehrt werden.
/// </summary>
public static class HausEinbauen
{
    private const string Ordner = "Assets/Blender/Game_area1";
    private const string Modell = Ordner + "/Game_area1.gltf";
    private const string LichtDatei = Ordner + "/Game_area1_Lichter.json";
    private const string Szene = "Assets/Scenes/Level1.unity";
    private const string SpielerPrefab = "Assets/Prefabs/Player.prefab";
    private const string Protokoll = "Logs/HausEinbauen.txt";
    private static readonly Vector3 HausPosition = new Vector3(21.99f, 0.07f, 4.7f);

    private static readonly Regex Beweglich = new Regex(@"^([BGU]_Door_|Kammer_\d+_(Tuer|LED|Portraet|Bildschirme)|Aufzug_\d+(_Kabine|_Tuer)|Ausgangstuer)");
    private static readonly Regex Tuerblatt = new Regex(@"^([BGU]_Door_|Kammer_\d+_Tuer|Aufzug_\d+_Tuer|Ausgangstuer)");
    private static readonly Regex OhneCollider = new Regex(@"Blood|Web_|Cobweb|Rug|Runner|Laeufer|Paper|Drawing|Splat|Curtain|Sigil|Tally|Scratch|flame|Candle|Book_|Embers|String|Cable|Bush|Shrub|Leaves|Wandlampen|handelier|Chain|picture_frame|Portraet|Gemaelde|Bildschirme|_LED|Lampe|Laterne|Sconce|Crown|Beams|Joists|Schild|Nummer|Sacks|Meat|Bulb|Hang|vase|Vase|Moss", RegexOptions.IgnoreCase);

    // Waende, Boeden, Decken, Treppen usw. immer mit genauem Mesh-Collider
    private static readonly Regex Bau = new Regex(@"_Walls|_Floor|_Ceiling|Stairs|treppe|Frames|Raum|Schacht|Startflur|Fluchthalle|Terrain|Roof|Wainscot|Railing|gelaender|anschlaege|Anschlag|Checker|WindowGlass|Starttrakt", RegexOptions.IgnoreCase);

    [Serializable] private class Licht { public string name, typ, eltern; public float watt, r, g, b, x, y, z, dx, dy, dz, winkel; }
    [Serializable] private class LichtListe { public Licht[] lichter; public string pruefName; public float px, py, pz; }

    private static StringBuilder log;

    private static void Schreibe(string text)
    {
        log.AppendLine(text);
        Directory.CreateDirectory("Logs");
        File.WriteAllText(Protokoll, log.ToString());
    }

    // Blender (x, y, z) -> Unity
    private static Vector3 Um(float x, float y, float z) => new Vector3(-x, z, -y);

    [MenuItem("Tools/Game/Haus in Level1 einbauen")]
    private static void Einbauen()
    {
        log = new StringBuilder();
        Schreibe("Start " + DateTime.Now);
        try
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Schreibe("ABBRUCH: Play Mode laeuft."); return; }
            AssetDatabase.Refresh();

            // Erst die Texturen, dann das Modell, sonst findet glTFast sie beim ersten Import nicht.
            AssetDatabase.ImportAsset(Modell, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            GameObject quelle = AssetDatabase.LoadAssetAtPath<GameObject>(Modell);
            if (quelle == null) { Schreibe("ABBRUCH: Modell konnte nicht geladen werden."); return; }

            EditorSceneManager.SaveOpenScenes();
            Scene szene = EditorSceneManager.OpenScene(Szene, OpenSceneMode.Single);

            foreach (GameObject alt in szene.GetRootGameObjects())
            {
                if (alt.name == "YouVsAI_Mansion" || alt.name == "Game_area1" || alt.name == "Haus_Lichter" || alt.name == "Haus_Spawnpunkte" || alt.name == "Lobby_Licht")
                {
                    Schreibe("Entfernt: " + alt.name);
                    UnityEngine.Object.DestroyImmediate(alt);
                }
                else if (alt.name == "Plane" || alt.name == "lobby")
                {
                    // Plane lag quer durch die Aufzugschaechte, die alte Lobby wird durch die Kellerhalle ersetzt.
                    alt.SetActive(false);
                    Schreibe("Deaktiviert: " + alt.name);
                }
            }

            GameObject haus = (GameObject)PrefabUtility.InstantiatePrefab(quelle, szene);
            haus.name = "Game_area1";
            haus.transform.SetPositionAndRotation(HausPosition, Quaternion.identity);

            var teile = new Dictionary<string, Transform>();
            foreach (Transform t in haus.GetComponentsInChildren<Transform>(true)) teile[t.name] = t;
            Schreibe("Objekte: " + teile.Count);

            LichtListe daten = JsonUtility.FromJson<LichtListe>(File.ReadAllText(LichtDatei));
            Vector3 soll = haus.transform.TransformPoint(Um(daten.px, daten.py, daten.pz));
            Vector3 ist = teile[daten.pruefName].position;
            Schreibe("Pruefpunkt soll " + soll + " ist " + ist);
            if (Vector3.Distance(soll, ist) > 0.05f) { Schreibe("ABBRUCH: Koordinaten passen nicht."); return; }

            MaterialienPruefen(haus);
            Collider(haus);
            Lichter(daten, haus.transform, teile, szene);
            Spawnpunkte(teile, szene);
            Stimmung(szene);
            SpielerEinstellen();

            EditorSceneManager.MarkSceneDirty(szene);
            Schreibe("Gespeichert: " + EditorSceneManager.SaveScene(szene));
            AssetDatabase.SaveAssets();
            Items(szene);
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
    }

    private static void MaterialienPruefen(GameObject haus)
    {
        var alle = new HashSet<Material>();
        int leer = 0;
        foreach (Renderer r in haus.GetComponentsInChildren<Renderer>(true))
            foreach (Material m in r.sharedMaterials) { if (m == null) leer++; else alle.Add(m); }
        int mit = 0;
        var ohne = new List<string>();
        foreach (Material m in alle)
        {
            bool hat = m.GetTexturePropertyNames().Any(n => m.GetTexture(n) != null);
            if (hat) mit++; else ohne.Add(m.name);
        }
        Schreibe($"Materialien: {alle.Count}, mit Textur: {mit}, leere Slots: {leer}, Shader: {string.Join(", ", alle.Select(m => m.shader.name).Distinct())}");
        Schreibe("Ohne Textur: " + string.Join(", ", ohne));
    }

    private static void Collider(GameObject haus)
    {
        int netz = 0, kasten = 0, ohne = 0;
        const StaticEditorFlags statisch = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic;
        foreach (MeshFilter mf in haus.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh mesh = mf.sharedMesh;
            Renderer r = mf.GetComponent<Renderer>();
            if (mesh == null || r == null) continue;
            string n = mf.name;
            bool bewegt = Beweglich.IsMatch(n);
            bool transparent = r.sharedMaterials.All(m => m != null && m.renderQueue >= (int)RenderQueue.Transparent);
            r.shadowCastingMode = transparent ? ShadowCastingMode.Off : ShadowCastingMode.TwoSided;
            if (!bewegt) GameObjectUtility.SetStaticEditorFlags(mf.gameObject, statisch);

            Vector3 g = r.bounds.size;
            bool glas = n.Contains("WindowGlass");
            if (Tuerblatt.IsMatch(n)) { mf.gameObject.AddComponent<BoxCollider>(); kasten++; }
            else if (!glas && (OhneCollider.IsMatch(n) || transparent || Mathf.Max(g.x, g.y, g.z) < 0.35f)) ohne++;
            else if (mesh.vertexCount > 12000 && !Bau.IsMatch(n) && Mathf.Max(g.x, g.y, g.z) < 2.6f) { Schreibe($"Box statt Mesh: {n} {g:F1}"); mf.gameObject.AddComponent<BoxCollider>(); kasten++; }
            else { mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mesh; netz++; }
        }
        Schreibe($"Collider: {netz} Mesh, {kasten} Box, {ohne} ohne");
    }

    private static void Lichter(LichtListe daten, Transform haus, Dictionary<string, Transform> teile, Scene szene)
    {
        var wurzel = new GameObject("Haus_Lichter");
        SceneManager.MoveGameObjectToScene(wurzel, szene);
        wurzel.transform.SetPositionAndRotation(haus.position, haus.rotation);
        HausLichter steuerung = wurzel.AddComponent<HausLichter>();
        foreach (Licht e in daten.lichter)
        {
            var go = new GameObject(e.name);
            Transform eltern = !string.IsNullOrEmpty(e.eltern) && teile.ContainsKey(e.eltern) ? teile[e.eltern] : wurzel.transform;
            go.transform.SetParent(eltern, false);
            go.transform.position = haus.TransformPoint(Um(e.x, e.y, e.z));
            Light l = go.AddComponent<Light>();
            bool spot = e.typ == "SPOT";
            l.type = spot ? LightType.Spot : LightType.Point;
            if (spot)
            {
                Vector3 richtung = haus.TransformDirection(Um(e.dx, e.dy, e.dz));
                go.transform.rotation = Quaternion.LookRotation(richtung, Mathf.Abs(richtung.y) > 0.99f ? Vector3.forward : Vector3.up);
                l.spotAngle = Mathf.Clamp(e.winkel, 10f, 170f);
                l.innerSpotAngle = l.spotAngle * 0.6f;
            }
            l.color = new Color(Mathf.LinearToGammaSpace(e.r), Mathf.LinearToGammaSpace(e.g), Mathf.LinearToGammaSpace(e.b));
            l.intensity = Mathf.Min(1.2f * Mathf.Pow(e.watt / 40f, 0.3f), 2.6f);
            l.range = Mathf.Clamp(2.2f * Mathf.Pow(e.watt, 0.4f), 3.5f, spot ? 18f : 14f);
            l.shadows = LightShadows.Soft;
            l.shadowStrength = 1f;
            l.shadowBias = 0.03f;
            l.shadowNormalBias = 0.2f;
            l.shadowNearPlane = 0.1f;
            l.renderMode = LightRenderMode.ForcePixel;
            steuerung.lampen.Add(l);
            steuerung.staerken.Add(l.intensity);
        }
        Schreibe("Lichter: " + steuerung.lampen.Count);
    }

    private static void Spawnpunkte(Dictionary<string, Transform> teile, Scene szene)
    {
        var wurzel = new GameObject("Haus_Spawnpunkte");
        SceneManager.MoveGameObjectToScene(wurzel, szene);
        var punkte = new List<Transform>();
        for (int i = 1; i <= 8; i++)
        {
            Transform quelle = teile[$"SPAWN_Spieler_{i:00}"];
            Transform kammer = teile[$"Startkammer_{i:00}"];
            Transform aufzug = teile[$"Aufzug_{i:00}"];
            var p = new GameObject($"Spawn_Kammer_{i:00}").transform;
            p.SetParent(wurzel.transform, false);
            p.position = quelle.position + Vector3.up * 1.05f;
            Vector3 blick = aufzug.position - kammer.position;
            blick.y = 0f;
            p.rotation = Quaternion.LookRotation(blick.normalized, Vector3.up);
            punkte.Add(p);
        }
        // Treffpunkt vor dem Match: die grosse Halle unter den Kammern
        var halle = new List<Transform>();
        float[] reihen = { -7.2f, -9.2f, -11.8f, -13.8f };
        foreach (float y in reihen)
            foreach (float x in new[] { 18.6f, 21.4f })
            {
                var p = new GameObject($"Spawn_Halle_{halle.Count + 1:00}").transform;
                p.SetParent(wurzel.transform, false);
                p.position = HausPosition + Um(x, y, -5f) + Vector3.up * 1.05f;
                p.rotation = Quaternion.LookRotation(Um(20f - x, 0f, 0f).normalized, Vector3.up);
                halle.Add(p);
            }

        MatchManager mm = UnityEngine.Object.FindFirstObjectByType<MatchManager>();
        if (mm == null) { Schreibe("WARNUNG: kein MatchManager gefunden."); return; }
        var so = new SerializedObject(mm);
        Eintragen(so.FindProperty("mansionSpawnPoints"), punkte);
        Eintragen(so.FindProperty("lobbySpawnPoints"), halle);
        so.ApplyModifiedPropertiesWithoutUndo();
        Schreibe("Treffpunkte Halle: " + string.Join(" ", halle.Select(p => p.position.ToString("F1"))));
        Schreibe("Spawnpunkte: " + string.Join(" ", punkte.Select(p => p.position.ToString("F1"))));
    }

    private static void Eintragen(SerializedProperty liste, List<Transform> werte)
    {
        liste.arraySize = werte.Count;
        for (int i = 0; i < werte.Count; i++) liste.GetArrayElementAtIndex(i).objectReferenceValue = werte[i];
    }

    private static void Stimmung(Scene szene)
    {
        const string pfad = "Assets/Blender/Nachthimmel.mat";
        Material himmel = AssetDatabase.LoadAssetAtPath<Material>(pfad);
        if (himmel == null)
        {
            himmel = new Material(Shader.Find("Skybox/Procedural"));
            himmel.SetFloat("_SunSize", 0f);
            himmel.SetFloat("_AtmosphereThickness", 0.35f);
            himmel.SetColor("_SkyTint", new Color(0.25f, 0.32f, 0.5f));
            himmel.SetColor("_GroundColor", new Color(0.03f, 0.035f, 0.05f));
            himmel.SetFloat("_Exposure", 0.12f);
            AssetDatabase.CreateAsset(himmel, pfad);
        }
        RenderSettings.skybox = himmel;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.075f, 0.08f, 0.1f);
        RenderSettings.reflectionIntensity = 0.2f;
        foreach (GameObject go in szene.GetRootGameObjects())
        {
            Light l = go.GetComponent<Light>();
            if (l == null || l.type != LightType.Directional) continue;
            l.color = new Color(0.55f, 0.66f, 1f);
            l.intensity = 0.25f;
            l.shadows = LightShadows.Soft;
            Schreibe("Sonne -> Mondlicht: " + go.name);
        }
    }

    private static void SpielerEinstellen()
    {
        // Deferred: jede Lampe wird pro Pixel berechnet, auch auf den grossen Wand-Meshes.
        GameObject spieler = PrefabUtility.LoadPrefabContents(SpielerPrefab);
        foreach (Camera c in spieler.GetComponentsInChildren<Camera>(true)) c.renderingPath = RenderingPath.DeferredShading;
        // Schmaler, damit die Figur durch die 1 m breiten Tueren passt.
        CharacterController cc = spieler.GetComponent<CharacterController>();
        cc.radius = 0.3f;
        cc.skinWidth = 0.03f;
        Transform koerper = spieler.transform.Find("Capsule");
        if (koerper != null) koerper.localScale = new Vector3(0.6f, 1f, 0.6f);
        PrefabUtility.SaveAsPrefabAsset(spieler, SpielerPrefab);
        PrefabUtility.UnloadPrefabContents(spieler);
        Schreibe("Spieler: Deferred-Kamera, Radius 0.3 m");
    }

    private static void Items(Scene szene)
    {
        Physics.SyncTransforms();
        foreach (GameObject go in szene.GetRootGameObjects())
        {
            if (go.GetComponentInChildren<WorldItem>(true) == null) continue;
            string unten = Physics.Raycast(go.transform.position + Vector3.up * 0.25f, Vector3.down, out RaycastHit h, 5f, ~0, QueryTriggerInteraction.Ignore) ? h.collider.name + " " + (go.transform.position.y - h.point.y).ToString("F2") + "m darunter" : "nichts darunter";
            Schreibe($"Item {go.name} {go.transform.position:F2}: {unten}");
        }
    }

    [MenuItem("Tools/Game/Haus begehen (Collider-Test)")]
    private static void Begehen()
    {
        log = new StringBuilder();
        Schreibe("Collider-Test " + DateTime.Now);
        var aus = new List<UnityEngine.Collider>();
        GameObject figur = null;
        try
        {
            Transform haus = GameObject.Find("Game_area1").transform;
            Physics.SyncTransforms();
            Vector3 W(float x, float y, float z) => haus.TransformPoint(Um(x, y, z));

            // 1) Boeden: Raster in jedem Raum (x0, y0, x1, y1, Bodenhoehe)
            var raeume = new (string, float, float, float, float, float)[]
            {
                ("Heizraum", 0, 0, 12, 12, -3.4f), ("Generator", 12, 0, 24, 12, -3.4f), ("Weinkeller", 24, 0, 40, 12, -3.4f), ("Kellerflur", 0, 12, 40, 16, -3.4f), ("Leichenhalle", 0, 16, 14, 30, -3.4f), ("Kontrollraum", 14, 16, 26, 30, -3.4f), ("Lager", 26, 16, 40, 30, -3.4f),
                ("Salon", 0, 0, 14, 11, 0), ("Bibliothek", 0, 11, 14, 23, 0), ("Arbeitszimmer", 0, 23, 14, 30, 0), ("Foyer", 14, 0, 26, 9, 0), ("Halle", 14, 9, 26, 19, 0), ("Hinterflur", 14, 19, 34, 22, 0), ("Wintergarten", 14, 22, 34, 30, 0), ("Speisesaal", 26, 0, 40, 11, 0), ("Kueche", 26, 11, 40, 19, 0), ("Vorratskammer", 34, 19, 40, 30, 0),
                ("Kinderzimmer", 0, 0, 14, 9, 3.4f), ("Schlafzimmer", 14, 0, 26, 9, 3.4f), ("Atelier", 26, 0, 40, 12, 3.4f), ("Bad", 0, 9, 8, 16, 3.4f), ("Ankleide", 8, 9, 14, 16, 3.4f), ("Galerie", 14, 15, 26, 19, 3.4f), ("Gaestezimmer", 0, 16, 14, 30, 3.4f), ("Hinterflur OG", 14, 19, 26, 22, 3.4f), ("Puppenzimmer", 14, 22, 26, 30, 3.4f), ("Kapelle", 26, 12, 40, 22, 3.4f), ("Serverraum", 26, 22, 40, 30, 3.4f),
                ("Startflur", 18.4f, -20, 21.6f, 0, 0), ("Kammern rechts", 21.8f, -20, 26.2f, -3.6f, 0), ("Kammern links", 13.8f, -20, 18.2f, -3.6f, 0), ("Fluchthalle", 13.6f, -20, 26.4f, -0.2f, -5), ("Garten", -10, -10, 3.5f, 40, 0),
            };
            foreach ((string name, float x0, float y0, float x1, float y1, float h) in raeume)
            {
                int n = 0, loch = 0; string wo = "";
                for (float x = x0 + 0.25f; x < x1 - 0.2f; x += 0.25f)
                    for (float y = y0 + 0.25f; y < y1 - 0.2f; y += 0.25f)
                    {
                        n++;
                        bool treffer = Physics.Raycast(W(x, y, h + 2.6f), Vector3.down, out RaycastHit t, 30f, ~0, QueryTriggerInteraction.Ignore);
                        if (!treffer || t.point.y < haus.position.y + h - 0.1f) { loch++; if (loch <= 3) wo += $" ({x:F1},{y:F1})->{(treffer ? t.collider.name : "nichts")}"; }
                    }
                // 2) Waende: rundum Strahlen in zwei Hoehen
                int offen = 0, durch = 0; string raus = "";
                if (name != "Garten")
                    foreach (float hoehe in new[] { 0.4f, 1.3f })
                        for (int k = 0; k < 180; k++)
                        {
                            float w = k * Mathf.PI / 90f;
                            Vector3 von = W((x0 + x1) / 2f, (y0 + y1) / 2f, h + hoehe);
                            Vector3 richtung = haus.TransformDirection(Um(Mathf.Cos(w), Mathf.Sin(w), 0f));
                            if (!Physics.Raycast(von, richtung, out RaycastHit t, 45f, ~0, QueryTriggerInteraction.Ignore)) { offen++; if (offen <= 2) raus += $" {k * 2}Grad"; }
                            else
                            {
                                Vector3 l = haus.InverseTransformPoint(t.point);
                                if (-l.x < x0 - 0.6f || -l.x > x1 + 0.6f || -l.z < y0 - 0.6f || -l.z > y1 + 0.6f) { durch++; if (durch <= 3) raus += $" {k * 2}Grad->{t.collider.name}"; }
                            }
                        }
                Schreibe($"{name}: Boden {n - loch}/{n} ok{(loch > 0 ? ", Loecher:" + wo : "")}{(offen + durch > 0 ? $", Wand offen {offen}, in Nachbarraum {durch}:" + raus : "")}");
            }

            // 3) Wege mit einer Figur wie der Spieler ablaufen, Tueren dafuer kurz aus
            foreach (UnityEngine.Collider c in haus.GetComponentsInChildren<UnityEngine.Collider>())
                if (Tuerblatt.IsMatch(c.name) && c.enabled) { c.enabled = false; aus.Add(c); }
            figur = new GameObject("_TestFigur") { hideFlags = HideFlags.HideAndDontSave };
            CharacterController cc = figur.AddComponent<CharacterController>();
            cc.height = 2f; cc.radius = 0.3f; cc.skinWidth = 0.03f; cc.stepOffset = 0.3f; cc.slopeLimit = 45f;
            var wege = new (string, Vector3[])[]
            {
                ("Kammer - Startflur - Foyer - grosse Treppe - Galerie", new[] { new Vector3(24, -5.2f, 0), new Vector3(22.4f, -5.65f, 0), new Vector3(20.3f, -5.65f, 0), new Vector3(20, -1, 0), new Vector3(20, 2, 0), new Vector3(20, 8, 0), new Vector3(20, 9.7f, 0), new Vector3(15.2f, 9.7f, 0), new Vector3(15.2f, 15.5f, 3.4f), new Vector3(17, 16.8f, 3.4f) }),
                ("Dienstbotentreppe", new[] { new Vector3(8, 21.5f, 0), new Vector3(8, 24.5f, 0), new Vector3(7.4f, 26.8f, 0), new Vector3(3.2f, 26.8f, 0), new Vector3(3, 29.2f, 0), new Vector3(1.3f, 29.2f, 0), new Vector3(1.3f, 23, 3.4f), new Vector3(1.3f, 21, 3.4f) }),
                ("Kellertreppe", new[] { new Vector3(36, 17.5f, 0), new Vector3(36, 20, 0), new Vector3(38.7f, 20.2f, 0), new Vector3(38.7f, 27.4f, -3.4f), new Vector3(35, 28.2f, -3.4f), new Vector3(30.5f, 25, -3.4f), new Vector3(30.5f, 17.5f, -3.4f), new Vector3(33, 17, -3.4f), new Vector3(33, 14.6f, -3.4f), new Vector3(24, 14.6f, -3.4f) }),
                ("Halle - Ausgang - Fluchttreppe - Garten", new[] { new Vector3(18.6f, -7.2f, -5), new Vector3(16, -2.2f, -5), new Vector3(14.6f, -2, -5), new Vector3(2.5f, -2, 0) }),
                ("Aufzug unten - Halle", new[] { new Vector3(26, -9.75f, -5), new Vector3(24.5f, -9.75f, -5), new Vector3(21.4f, -9.2f, -5) }),
                ("Kammer - Aufzug", new[] { new Vector3(24, -5.4f, 0), new Vector3(27.2f, -5.65f, 0) }),
            };
            foreach ((string name, Vector3[] p) in wege)
            {
                cc.enabled = false;
                figur.transform.position = W(p[0].x, p[0].y, p[0].z) + Vector3.up * 1.1f;
                Physics.SyncTransforms();
                cc.enabled = true;
                string fehler = "";
                for (int i = 1; i < p.Length && fehler == ""; i++)
                {
                    Vector3 ziel = W(p[i].x, p[i].y, p[i].z);
                    int s = 0;
                    for (; s < 1500; s++)
                    {
                        Vector3 d = ziel - figur.transform.position; d.y = 0f;
                        if (d.magnitude < 0.12f) break;
                        cc.Move(Vector3.ClampMagnitude(d, 0.05f));
                        cc.Move(Vector3.down * 0.06f);
                    }
                    Vector3 lokal = haus.InverseTransformPoint(figur.transform.position);
                    float fuss = lokal.y - 1.03f;
                    if (s >= 1500 || Mathf.Abs(fuss - p[i].z) > 0.25f)
                    {
                        Vector3 r = ziel - figur.transform.position; r.y = 0f;
                        string an = Physics.CapsuleCast(figur.transform.position + Vector3.up * 0.6f, figur.transform.position - Vector3.up * 0.35f, 0.28f, r.normalized, out RaycastHit t, 0.6f) ? t.collider.name : "?";
                        foreach (UnityEngine.Collider b in Physics.OverlapCapsule(figur.transform.position + Vector3.up * 0.7f, figur.transform.position - Vector3.up * 0.75f, 0.36f)) if (b != cc) an += " / " + b.name + "(" + b.GetType().Name + ")";
                        fehler = $"haengt vor Punkt {i} bei x={-lokal.x:F2} y={-lokal.z:F2} Fuss={fuss:F2} an {an}";
                    }
                }
                Schreibe("Weg " + name + ": " + (fehler == "" ? "frei" : fehler));
            }
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
        finally
        {
            foreach (UnityEngine.Collider c in aus) if (c != null) c.enabled = true;
            if (figur != null) UnityEngine.Object.DestroyImmediate(figur);
        }
    }

    [MenuItem("Tools/Game/Testbilder vom Haus")]
    private static void Testbilder()
    {
        log = new StringBuilder();
        Schreibe("Testbilder " + DateTime.Now);
        try
        {
            GameObject haus = GameObject.Find("Game_area1");
            HausLichter licht = UnityEngine.Object.FindFirstObjectByType<HausLichter>();
            var go = new GameObject("_TestKamera") { hideFlags = HideFlags.HideAndDontSave };
            Camera c = go.AddComponent<Camera>();
            c.renderingPath = RenderingPath.DeferredShading;
            c.fieldOfView = 70f; c.nearClipPlane = 0.05f; c.farClipPlane = 300f;
            var rt = new RenderTexture(960, 540, 24);
            c.targetTexture = rt;
            Directory.CreateDirectory("Logs/Testbilder");
            // Name, Kamera (Blender-Koordinaten), Blickziel
            var orte = new (string, Vector3, Vector3)[]
            {
                ("01_Startflur", new Vector3(20f, -0.6f, 1.65f), new Vector3(20f, -12f, 1.35f)),
                ("02_Kammer", new Vector3(22f, -7.2f, 1.7f), new Vector3(25.5f, -5f, 0.9f)),
                ("03_Foyer", new Vector3(15f, 1f, 1.75f), new Vector3(23f, 7f, 1.6f)),
                ("04_Halle", new Vector3(24.5f, 10f, 1.7f), new Vector3(15f, 13.5f, 2f)),
                ("05_Kueche", new Vector3(39f, 18f, 1.7f), new Vector3(29f, 13f, 1.2f)),
                ("06_Puppen", new Vector3(24.5f, 28.8f, 5.1f), new Vector3(16f, 24f, 4f)),
                ("07_Kapelle", new Vector3(27f, 13f, 5.1f), new Vector3(38f, 18f, 4.5f)),
                ("11_Treffpunkt", new Vector3(18.6f, -7.2f, -3.3f), new Vector3(20f, -10.5f, -3.6f)),
                ("08_Fluchthalle", new Vector3(25.5f, -19f, -3.2f), new Vector3(15f, -3f, -4f)),
                ("09_Garten", new Vector3(-5f, -9f, 2.2f), new Vector3(10f, -1f, 2f)),
                ("10_Keller", new Vector3(3f, 14f, -1.8f), new Vector3(20f, 14f, -2.2f)),
            };
            foreach ((string name, Vector3 von, Vector3 nach) in orte)
            {
                Vector3 p = haus.transform.TransformPoint(Um(von.x, von.y, von.z));
                Vector3 z = haus.transform.TransformPoint(Um(nach.x, nach.y, nach.z));
                go.transform.position = p;
                go.transform.LookAt(z);
                licht.Zeige(p);
                c.Render();
                RenderTexture.active = rt;
                var bild = new Texture2D(960, 540, TextureFormat.RGB24, false);
                bild.ReadPixels(new Rect(0, 0, 960, 540), 0, 0);
                bild.Apply();
                File.WriteAllBytes($"Logs/Testbilder/{name}.jpg", bild.EncodeToJPG(88));
                RenderTexture.active = null;
                UnityEngine.Object.DestroyImmediate(bild);
            }
            c.targetTexture = null;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(go);
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
    }
}
#endif
