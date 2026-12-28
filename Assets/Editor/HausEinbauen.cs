#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Netcode;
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

            // Schrank in der Bibliothek: vertauschte Tuerfluegel, ragten in die Zimmertuer
            foreach (string t in new[] { "04", "05", "07" })
                if (teile.TryGetValue($"vintage_cabinet_01_door_{t}.001", out Transform falsch) && teile.TryGetValue($"vintage_cabinet_01_door_{t}.003", out Transform richtig))
                    falsch.GetComponent<MeshFilter>().sharedMesh = richtig.GetComponent<MeshFilter>().sharedMesh;
            MaterialienPruefen(haus);
            Collider(haus);
            Lichter(daten, haus.transform, teile, szene);
            Spawnpunkte(teile, szene);
            Tueren(haus.transform, teile);
            ItemsEinrichten(haus.transform, szene);
            Musik(haus.transform, szene);
            Stimmung(szene);
            SpielerEinstellen();

            EditorSceneManager.MarkSceneDirty(szene);
            Schreibe("Gespeichert: " + EditorSceneManager.SaveScene(szene));
            AssetDatabase.SaveAssets();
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
        StoffEntschaerfen(haus.transform);
    }

    // In Faltenwurf und offenen Huellen klemmt der Spieler fest: von aussen kommt er hinein, von innen ist es zu
    private static readonly Regex Stoff = new Regex(@"DropCloth|Drape|Blanket|Quilt|Tarp|Towel|Tablecloth", RegexOptions.IgnoreCase);
    private static readonly Regex Huelle = new Regex(@"_Bride|_Form_|Shrouded|Easel|Mannequin|Dummy", RegexOptions.IgnoreCase);

    /// <summary>Flache Sachen auf dem Boden und haengender Stoff bekommen keinen Collider, Kleiderpuppen und Staffeleien eine glatte Huelle.
    /// Was ueber Kopfhoehe haengt (Lampenschirme!) bekommt auch keinen: beim Stufensteigen stiess der Kopf hinein und klemmte.</summary>
    private static void StoffEntschaerfen(Transform haus)
    {
        foreach (MeshFilter stein in haus.GetComponentsInChildren<MeshFilter>(true).Where(m => m.name.StartsWith("Garden_Rock") && m.GetComponent<UnityEngine.Collider>() == null))
            stein.gameObject.AddComponent<MeshCollider>().sharedMesh = stein.sharedMesh;
        foreach (MeshCollider c in haus.GetComponentsInChildren<MeshCollider>(true))
        {
            string n = c.name; Vector3 g = c.GetComponent<Renderer>().bounds.size;
            if (Bau.IsMatch(n) || c.convex) continue;
            float unten = c.GetComponent<Renderer>().bounds.min.y - haus.position.y, boden = new[] { 3.4f, 0f, -3.4f, -5f }.FirstOrDefault(h => unten > h - 0.1f);
            if (!n.StartsWith("Garden_") && unten - boden > 1.85f && Mathf.Max(g.x, g.z) < 3f) { Schreibe($"  haengt ueber Kopf: {n} {unten - boden:F2} m"); UnityEngine.Object.DestroyImmediate(c); }
            else if (g.y < 0.08f || Stoff.IsMatch(n)) { Schreibe($"  ohne Collider: {n} {g:F2}"); UnityEngine.Object.DestroyImmediate(c); }
            else if (Huelle.IsMatch(n) && Mathf.Max(g.x, g.z) < 2f) { Schreibe($"  glatte Huelle: {n} {g:F2}"); c.convex = true; EditorUtility.SetDirty(c); }
        }
    }

    [MenuItem("Tools/Game/Collider nachbessern")]
    private static void Nachbessern()
    {
        log = new StringBuilder(); Schreibe("Nachbessern " + DateTime.Now);
        EditorSceneManager.SaveOpenScenes(); Scene s = EditorSceneManager.OpenScene(Szene, OpenSceneMode.Single);
        StoffEntschaerfen(GameObject.Find("Game_area1").transform);
        EditorSceneManager.MarkSceneDirty(s); Schreibe("Gespeichert: " + EditorSceneManager.SaveScene(s)); Schreibe("FERTIG");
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
            l.shadowBias = 0.005f; // groesser: Licht blitzt an Fensterrahmen und Fugen durch
            l.shadowNormalBias = 0f;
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
            l.shadowNormalBias = 0f;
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

    // ---------------------------------------------------------------- Tueren

    [Serializable] private class TuerEintrag { public string name; public string[] blaetter; public float dx, dy; public bool zu, kammer; }
    [Serializable] private class TuerListe { public TuerEintrag[] tueren; }

    private static void Tueren(Transform haus, Dictionary<string, Transform> teile)
    {
        TuerListe daten = JsonUtility.FromJson<TuerListe>(File.ReadAllText(Ordner + "/Game_area1_Tueren.json"));
        MatchManager mm = UnityEngine.Object.FindFirstObjectByType<MatchManager>();
        DoorManager verwaltung = mm.GetComponent<DoorManager>();
        if (verwaltung == null) verwaltung = mm.gameObject.AddComponent<DoorManager>();
        Physics.SyncTransforms();

        var tueren = new List<Door>();
        string eng = "";
        foreach (TuerEintrag e in daten.tueren)
        {
            Transform[] blaetter = e.blaetter.Where(teile.ContainsKey).Select(n => teile[n]).ToArray();
            if (blaetter.Length != e.blaetter.Length) { Schreibe("Tuer fehlt: " + e.name); continue; }

            Vector3 auf = haus.TransformDirection(Um(e.dx, e.dy, 0f)).normalized;
            Door tuer = blaetter[0].gameObject.AddComponent<Door>();
            tuer.index = tueren.Count;
            tuer.leaves = blaetter;
            tuer.openAngles = new float[blaetter.Length];
            tuer.locked = e.zu;
            tuer.openFromInsideOnly = e.kammer;
            tuer.insideDirection = auf;
            tuer.autoCloseSeconds = e.kammer ? 5f : 0f;
            for (int i = 0; i < blaetter.Length; i++)
            {
                Transform b = blaetter[i];
                Vector3 mitte = b.GetComponent<Renderer>().bounds.center;
                Vector3 arm = mitte - b.position; arm.y = 0f; arm *= 2f; // Scharnier -> freie Kante
                float vz = Vector3.Dot(Quaternion.AngleAxis(90f, Vector3.up) * arm, auf) > 0f ? 1f : -1f;
                float frei = 0f;
                string grund = "";
                for (float w = 5f; w <= 95f; w += 5f)
                {
                    Vector3 r = Quaternion.AngleAxis(vz * w, Vector3.up) * arm;
                    bool stoesst = false;
                    foreach (float weit in new[] { 0.55f, 0.75f, 0.95f })
                        foreach (float hoch in new[] { 0.35f, 1f, 1.75f })
                            foreach (UnityEngine.Collider c in Physics.OverlapSphere(b.position + r * weit + Vector3.up * hoch, 0.04f, ~0, QueryTriggerInteraction.Ignore))
                                if (!blaetter.Contains(c.transform) && !c.name.Contains("schlaege") && !c.name.Contains("Frames")) { stoesst = true; grund = c.name; }
                    if (stoesst && w > 15f) break;
                    frei = w;
                }
                tuer.openAngles[i] = vz * frei;
                if (frei < 85f) eng += $" {b.name}({frei:F0}, {grund})";
                if (i == 0) tuer.handleLocal = b.InverseTransformPoint(b.position + arm * (blaetter.Length > 1 ? 0.97f : 0.88f) + Vector3.up * 1.05f);
            }
            tueren.Add(tuer);
        }
        verwaltung.doors = tueren.ToArray();
        EditorUtility.SetDirty(verwaltung);
        Schreibe($"Tueren: {tueren.Count}, verschlossen: {tueren.Count(t => t.locked)}, oeffnen wegen Moebeln nicht ganz:{(eng == "" ? " keine" : eng)}");
    }

    // ---------------------------------------------------------------- Items

    private static ItemData ItemAnlegen(string id, string name, string text, ItemType typ, string modell, string icon, int stapel)
    {
        string datenPfad = $"Assets/Items/Item_{modell}.asset", prefabPfad = $"Assets/Prefabs/{name}.prefab", iconPfad = $"Assets/Items/Icons/{icon}.png";
        GameObject quelle = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Items/{modell}/{modell}.gltf");
        if (quelle == null)
        {
            AssetDatabase.ImportAsset($"Assets/Items/{modell}/{modell}.gltf", ImportAssetOptions.ForceUpdate);
            quelle = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Items/{modell}/{modell}.gltf");
        }
        ItemData d = AssetDatabase.LoadAssetAtPath<ItemData>(datenPfad);
        if (d == null) { d = ScriptableObject.CreateInstance<ItemData>(); AssetDatabase.CreateAsset(d, datenPfad); }
        d.itemId = id; d.itemName = name; d.description = text; d.itemType = typ;
        d.isStackable = stapel > 1; d.maxStack = stapel; d.canUse = d.canInspect = d.canDrop = true;

        if (AssetDatabase.LoadAssetAtPath<GameObject>(prefabPfad) == null)
        {
            var go = new GameObject(name);
            var bild = (GameObject)PrefabUtility.InstantiatePrefab(quelle);
            bild.transform.SetParent(go.transform, false);
            Bounds b = Grenzen(go);
            BoxCollider bc = go.AddComponent<BoxCollider>();
            bc.center = b.center; bc.size = b.size;
            go.AddComponent<NetworkObject>();
            WorldItem wi = go.AddComponent<WorldItem>();
            var so = new SerializedObject(wi);
            so.FindProperty("itemData").objectReferenceValue = d;
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(go, prefabPfad);
            UnityEngine.Object.DestroyImmediate(go);
        }
        d.worldPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPfad);
        // Netcode vergibt die eindeutige Kennung erst am fertigen Prefab, nicht beim Anlegen
        NetworkObject netz = d.worldPrefab.GetComponent<NetworkObject>();
        typeof(NetworkObject).GetMethod("OnValidate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(netz, null);
        PrefabUtility.SavePrefabAsset(d.worldPrefab);
        IconRendern(quelle, iconPfad);
        d.icon = AssetDatabase.LoadAssetAtPath<Sprite>(iconPfad);
        EditorUtility.SetDirty(d);
        return d;
    }

    private static Bounds Grenzen(GameObject go)
    {
        Renderer[] r = go.GetComponentsInChildren<Renderer>();
        Bounds b = r[0].bounds;
        foreach (Renderer x in r) b.Encapsulate(x.bounds);
        // Genau ueber die Eckpunkte messen, Renderer.bounds ist bei gedrehten Teilen zu gross
        var min = Vector3.positiveInfinity; var max = Vector3.negativeInfinity;
        foreach (MeshFilter f in go.GetComponentsInChildren<MeshFilter>())
            foreach (Vector3 v in f.sharedMesh.vertices) { Vector3 w = f.transform.TransformPoint(v); min = Vector3.Min(min, w); max = Vector3.Max(max, w); }
        if (min.x < max.x) b.SetMinMax(min, max);
        return b;
    }

    private static void IconRendern(GameObject quelle, string pfad)
    {
        const int n = 512, ebene = 31;
        var wurzel = new GameObject("_Icon");
        wurzel.transform.position = new Vector3(0f, -900f, 0f);
        GameObject o = UnityEngine.Object.Instantiate(quelle, wurzel.transform);
        o.transform.localRotation = quelle.name.Contains("snack") ? Quaternion.Euler(50f, 180f, 0f) : Quaternion.Euler(0f, 152f, 0f);
        foreach (Transform t in wurzel.GetComponentsInChildren<Transform>()) t.gameObject.layer = ebene;
        Bounds b = Grenzen(o);
        Camera c = new GameObject("k").AddComponent<Camera>();
        c.transform.SetParent(wurzel.transform);
        c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = Color.clear; c.cullingMask = 1 << ebene;
        c.renderingPath = RenderingPath.Forward; c.allowHDR = false; c.fieldOfView = 24f; c.nearClipPlane = 0.01f;
        Vector3 richtung = new Vector3(0.3f, 0.38f, -1f).normalized;
        float abstand = b.extents.magnitude * 1.12f / Mathf.Sin(12f * Mathf.Deg2Rad);
        c.transform.position = b.center + richtung * abstand;
        c.transform.LookAt(b.center);
        foreach ((Vector3 v, float i) in new[] { (new Vector3(35f, -30f, 0f), 1.1f), (new Vector3(20f, 120f, 0f), 0.6f), (new Vector3(10f, 30f, 0f), 0.5f) })
        {
            Light l = new GameObject("l").AddComponent<Light>();
            l.transform.SetParent(wurzel.transform);
            l.type = LightType.Directional; l.transform.rotation = Quaternion.Euler(v); l.intensity = i; l.cullingMask = 1 << ebene;
        }
        var rt = new RenderTexture(n, n, 24, RenderTextureFormat.ARGB32) { antiAliasing = 8 };
        c.targetTexture = rt; c.Render();
        RenderTexture.active = rt;
        var bild = new Texture2D(n, n, TextureFormat.RGBA32, false);
        bild.ReadPixels(new Rect(0, 0, n, n), 0, 0); bild.Apply();
        File.WriteAllBytes(pfad, bild.EncodeToPNG());
        RenderTexture.active = null; c.targetTexture = null; rt.Release();
        UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(bild); UnityEngine.Object.DestroyImmediate(wurzel);
        AssetDatabase.ImportAsset(pfad);
        var imp = (TextureImporter)AssetImporter.GetAtPath(pfad);
        imp.textureType = TextureImporterType.Sprite; imp.spriteImportMode = SpriteImportMode.Single; imp.alphaIsTransparency = true;
        imp.SaveAndReimport();
    }

    private static ItemSpawner.Entry Eintrag(string prefab, int proSpieler, bool aufrecht)
    {
        GameObject p = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/{prefab}.prefab");
        var e = new ItemSpawner.Entry { prefab = p, perPlayer = proSpieler };
        float best = float.MaxValue;
        Vector3 groesse = Vector3.zero;
        foreach (Vector3 w in aufrecht ? new[] { Vector3.zero } : new[] { Vector3.zero, new Vector3(90f, 0f, 0f), new Vector3(-90f, 0f, 0f), new Vector3(0f, 0f, 90f) })
        {
            GameObject go = UnityEngine.Object.Instantiate(p, new Vector3(0f, -500f, 0f), Quaternion.Euler(w) * p.transform.rotation);
            Bounds b = Grenzen(go);
            if (b.size.y < best - 0.002f)
            {
                best = b.size.y; groesse = b.size;
                e.restRotation = go.transform.rotation;
                e.heightOffset = go.transform.position.y - b.min.y + 0.002f;
            }
            UnityEngine.Object.DestroyImmediate(go);
        }
        Schreibe($"  {prefab}: {proSpieler} pro Spieler, Groesse {groesse.x * 100f:F0} x {groesse.y * 100f:F0} x {groesse.z * 100f:F0} cm");
        return e;
    }

    // Raeume, in denen Items liegen duerfen (nicht: Startkammern, Startflur, Aufzuege, Fluchthalle, Garten)
    private static readonly (string, float, float, float, float, float)[] ItemRaeume =
    {
        ("Heizraum", 0, 0, 12, 12, -3.4f), ("Generator", 12, 0, 24, 12, -3.4f), ("Weinkeller", 24, 0, 40, 12, -3.4f), ("Kellerflur", 0, 12, 40, 16, -3.4f), ("Leichenhalle", 0, 16, 14, 30, -3.4f), ("Kontrollraum", 14, 16, 26, 30, -3.4f), ("Lager", 26, 16, 40, 30, -3.4f),
        ("Salon", 0, 0, 14, 11, 0), ("Bibliothek", 0, 11, 14, 23, 0), ("Arbeitszimmer", 0, 23, 14, 30, 0), ("Foyer", 14, 0, 26, 9, 0), ("Halle", 14, 9, 26, 19, 0), ("Hinterflur", 14, 19, 34, 22, 0), ("Wintergarten", 14, 22, 34, 30, 0), ("Speisesaal", 26, 0, 40, 11, 0), ("Kueche", 26, 11, 40, 19, 0), ("Vorratskammer", 34, 19, 40, 30, 0),
        ("Kinderzimmer", 0, 0, 14, 9, 3.4f), ("Schlafzimmer", 14, 0, 26, 9, 3.4f), ("Atelier", 26, 0, 40, 12, 3.4f), ("Bad", 0, 9, 8, 16, 3.4f), ("Ankleide", 8, 9, 14, 16, 3.4f), ("Galerie", 14, 15, 26, 19, 3.4f), ("Gaestezimmer", 0, 16, 14, 30, 3.4f), ("Hinterflur OG", 14, 19, 26, 22, 3.4f), ("Puppenzimmer", 14, 22, 26, 30, 3.4f), ("Kapelle", 26, 12, 40, 22, 3.4f), ("Serverraum", 26, 22, 40, 30, 3.4f),
    };

    private static void ItemsEinrichten(Transform haus, Scene szene)
    {
        ItemAnlegen("energy_01", "Energy Drink", "Sweet, sticky and long past its best-before date. Makes you run faster for a short time.", ItemType.EnergyDrink, "energy_drink", "Energy drink_Icon", 2);
        ItemAnlegen("bandage_01", "Bandage", "A clean roll of bandage. Recovers a small amount of health.", ItemType.Healing, "bandage", "Bandage_Icon", 4);
        ItemAnlegen("snack_01", "Snack Bar", "A peanut crunch bar. Not much, but better than nothing. Recovers a tiny amount of health.", ItemType.Snack, "snack_bar", "Snack bar_Icon", 3);
        AssetDatabase.SaveAssets();
        var liste = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>("Assets/DefaultNetworkPrefabs.asset");
        foreach (string n in new[] { "Energy Drink", "Bandage", "Snack Bar" })
        {
            GameObject p = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/{n}.prefab");
            if (!liste.Contains(p)) liste.Add(new NetworkPrefab { Prefab = p });
        }
        EditorUtility.SetDirty(liste);

        int weg = 0;
        foreach (GameObject go in szene.GetRootGameObjects())
            if (go.GetComponentInChildren<WorldItem>(true) != null) { UnityEngine.Object.DestroyImmediate(go); weg++; }
        if (weg > 0) Schreibe($"Fest platzierte Items entfernt: {weg} (werden jetzt pro Match verteilt)");

        MatchManager mm = UnityEngine.Object.FindFirstObjectByType<MatchManager>();
        ItemSpawner sp = mm.GetComponent<ItemSpawner>();
        if (sp == null) sp = mm.gameObject.AddComponent<ItemSpawner>();
        sp.items = new List<ItemSpawner.Entry>
        {
            Eintrag("Flashlight", 1, false), Eintrag("Door key", 1, false), Eintrag("Battery", 2, false), Eintrag("Energy Drink", 1, true),
            Eintrag("Bandage", 2, true), Eintrag("first aid kit", 1, false), Eintrag("Snack Bar", 1, true),
        };
        ItemPunkte(haus, sp);
        EditorUtility.SetDirty(sp);
    }

    private static void ItemPunkte(Transform haus, ItemSpawner sp)
    {
        Physics.SyncTransforms();
        Vector3 W(float x, float y, float z) => haus.TransformPoint(Um(x, y, z));
        var aus = haus.GetComponentsInChildren<UnityEngine.Collider>().Where(c => Tuerblatt.IsMatch(c.name) && c.enabled).ToList();
        foreach (UnityEngine.Collider c in aus) c.enabled = false;

        // Kleinkram ohne Collider (Buecher, Teller ...), damit Items nicht hineinragen
        var klein = haus.GetComponentsInChildren<Renderer>().Where(r => r.GetComponent<UnityEngine.Collider>() == null).Select(r => r.bounds).Where(b => b.size.y > 0.02f && Mathf.Max(b.size.x, b.size.z) < 1.2f).ToList();
        foreach (int i in Enumerable.Range(0, klein.Count)) { Bounds b = klein[i]; b.Expand(new Vector3(0.12f, 0.02f, 0.12f)); klein[i] = b; }

        const float raster = 0.25f;
        const int nx = 160, ny = 120;
        var frei = new Dictionary<float, bool[,]>();
        foreach ((float h, float sx, float sy) in new[] { (-3.4f, 33f, 14.6f), (0f, 20f, 2f), (3.4f, 17f, 16.8f) })
        {
            var steht = new bool[nx, ny];
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < ny; j++)
                {
                    Vector3 p = W((i + 0.5f) * raster, (j + 0.5f) * raster, h);
                    steht[i, j] = !Physics.CheckCapsule(p + Vector3.up * 0.36f, p + Vector3.up * 1.7f, 0.29f, ~0, QueryTriggerInteraction.Ignore)
                        && Physics.Raycast(p + Vector3.up * 0.5f, Vector3.down, 0.65f, ~0, QueryTriggerInteraction.Ignore);
                }
            var erreicht = new bool[nx, ny];
            var offen = new Queue<(int, int)>();
            offen.Enqueue(((int)(sx / raster), (int)(sy / raster)));
            while (offen.Count > 0)
            {
                (int i, int j) = offen.Dequeue();
                if (i < 0 || j < 0 || i >= nx || j >= ny || erreicht[i, j] || !steht[i, j]) continue;
                erreicht[i, j] = true;
                offen.Enqueue((i + 1, j)); offen.Enqueue((i - 1, j)); offen.Enqueue((i, j + 1)); offen.Enqueue((i, j - 1));
            }
            frei[h] = erreicht;
        }

        var namen = new List<string>(); var punkte = new List<Vector3>(); var raum = new List<int>(); var moebel = new List<bool>();
        var zufall = new System.Random(7);
        string bericht = "";
        var boden = new Dictionary<string, int>();
        foreach ((string name, float x0, float y0, float x1, float y1, float h) in ItemRaeume)
        {
            var kandidaten = new List<(Vector3, bool)>();
            bool[,] e = frei[h];
            bool Erreichbar(float x, float y, float weit)
            {
                int r = Mathf.CeilToInt(weit / raster);
                int ci = (int)(x / raster), cj = (int)(y / raster);
                for (int i = ci - r; i <= ci + r; i++)
                    for (int j = cj - r; j <= cj + r; j++)
                    {
                        if (i < 0 || j < 0 || i >= nx || j >= ny || !e[i, j]) continue;
                        float px = (i + 0.5f) * raster, py = (j + 0.5f) * raster;
                        if (px < x0 || px > x1 || py < y0 || py > y1) continue;
                        if ((px - x) * (px - x) + (py - y) * (py - y) <= weit * weit) return true;
                    }
                return false;
            }
            for (float x = x0 + 0.3f; x < x1 - 0.25f; x += 0.2f)
                for (float y = y0 + 0.3f; y < y1 - 0.25f; y += 0.2f)
                {
                    if (!Physics.Raycast(W(x, y, h + 2.5f), Vector3.down, out RaycastHit t, 3f, ~0, QueryTriggerInteraction.Ignore) || t.normal.y < 0.97f) continue;
                    float hoch = t.point.y - W(x, y, h).y;
                    if (hoch < -0.03f || hoch > 1.3f || (hoch > 0.03f && hoch < 0.25f)) continue;
                    if (Regex.IsMatch(t.collider.name, "Stairs|Railing|Doll_Doll|chair|Chair|bust|Frames|schlaege|Fountain|Trees?|Plant|Garden", RegexOptions.None)) continue;
                    bool aufMoebel = hoch > 0.2f;
                    // Nicht in Tueroeffnungen und nicht im Schwenkbereich
                    if (!aufMoebel && aus.Any(c => { Vector3 d = c.GetComponent<Renderer>().bounds.center - t.point; return Mathf.Abs(d.y) < 2f && d.x * d.x + d.z * d.z < 1.2f; })) continue;
                    if (!aufMoebel) { string k = $"{t.collider.name} {hoch * 100f:F0}cm"; boden[k] = boden.TryGetValue(k, out int z) ? z + 1 : 1; }
                    bool eben = true;
                    foreach ((float ox, float oy) in new[] { (0.12f, 0f), (-0.12f, 0f), (0f, 0.12f), (0f, -0.12f), (0.09f, 0.09f), (-0.09f, -0.09f) })
                        if (!Physics.Raycast(W(x + ox, y + oy, h + 2.5f), Vector3.down, out RaycastHit n, 3f, ~0, QueryTriggerInteraction.Ignore) || Mathf.Abs(n.point.y - t.point.y) > 0.012f) { eben = false; break; }
                    if (!eben) continue;
                    if (!Erreichbar(x, y, aufMoebel ? 0.9f : 0.45f)) continue;
                    // Am Boden eher am Rand als mitten im Weg
                    if (!aufMoebel && !Physics.CheckSphere(t.point + Vector3.up * 0.75f, 0.6f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    var platz = new Bounds(t.point + Vector3.up * 0.1f, new Vector3(0.16f, 0.16f, 0.16f));
                    if (klein.Any(b => b.Intersects(platz))) continue;
                    kandidaten.Add((t.point, aufMoebel));
                }
            int m0 = 0, b0 = 0;
            foreach ((Vector3 p, bool auf) in kandidaten.OrderBy(_ => zufall.Next()))
            {
                if (auf ? m0 >= 16 : b0 >= 14) continue;
                bool nah = false;
                for (int i = 0; i < punkte.Count; i++) if (raum[i] == namen.Count && (punkte[i] - p).sqrMagnitude < 0.36f) { nah = true; break; }
                if (nah) continue;
                punkte.Add(p); raum.Add(namen.Count); moebel.Add(auf);
                if (auf) m0++; else b0++;
            }
            namen.Add(name);
            bericht += $" {name} {m0}+{b0}";
        }
        Schreibe("Boden-Collider: " + string.Join(", ", boden.OrderByDescending(k => k.Value).Take(40).Select(k => $"{k.Key} x{k.Value}")));
        foreach (UnityEngine.Collider c in aus) c.enabled = true;
        sp.roomNames = namen.ToArray(); sp.points = punkte.ToArray(); sp.pointRooms = raum.ToArray(); sp.pointOnFurniture = moebel.ToArray();
        Schreibe($"Item-Plaetze: {punkte.Count} (Moebel+Boden):{bericht}");
    }

    // ---------------------------------------------------------------- Musik

    // Raum (wie in ItemRaeume) -> Dateiname in Assets/Music/Rooms
    private static readonly Dictionary<string, string> LiedNamen = new Dictionary<string, string> { { "Hinterflur OG", "HinterflurOben" } };

    private static void Musik(Transform haus, Scene szene)
    {
        const string ordner = "Assets/Music/Rooms";
        AssetDatabase.Refresh();
        foreach (string id in AssetDatabase.FindAssets("t:AudioClip", new[] { ordner }))
        {
            var imp = (AudioImporter)AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(id));
            AudioImporterSampleSettings a = imp.defaultSampleSettings;
            if (a.loadType == AudioClipLoadType.Streaming) continue;
            a.loadType = AudioClipLoadType.Streaming; a.compressionFormat = AudioCompressionFormat.Vorbis; a.quality = 0.6f;
            imp.defaultSampleSettings = a;
            imp.SaveAndReimport();
        }

        RoomMusic musik = UnityEngine.Object.FindFirstObjectByType<RoomMusic>();
        if (musik == null) musik = new GameObject("RoomMusic").AddComponent<RoomMusic>();
        musik.name = "RoomMusic";
        musik.GetComponent<AudioSource>().playOnAwake = false;
        // Das Lied aus der alten Lobby spielt jetzt in der neuen
        AudioClip lobbyLied = UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Select(q => q.clip != null ? q.clip : q.resource as AudioClip).FirstOrDefault(c => c != null);

        // Selbst eingestellte Lieder und Lautstaerken bleiben erhalten
        var alt = musik.rooms.GroupBy(r => r.name).ToDictionary(g => g.Key, g => g.First());
        var neu = new List<RoomMusic.Room>();
        Bounds Kasten(float x0, float y0, float x1, float y1, float z0, float z1)
        {
            var b = new Bounds(haus.TransformPoint(Um(x0, y0, z0)), Vector3.zero);
            b.Encapsulate(haus.TransformPoint(Um(x1, y1, z1)));
            return b;
        }
        void Raum(string name, AudioClip lied, float laut, params Bounds[] kaesten)
        {
            if (lied == null)
            {
                string datei = LiedNamen.TryGetValue(name, out string n) ? n : name;
                lied = AssetDatabase.LoadAssetAtPath<AudioClip>($"{ordner}/{datei}.ogg");
            }
            var r = new RoomMusic.Room { name = name, song = lied, volume = laut, areas = kaesten };
            if (alt.TryGetValue(name, out RoomMusic.Room v)) { r.volume = v.volume; if (v.song != null) r.song = v.song; }
            neu.Add(r);
        }
        Raum("Fluchthalle", lobbyLied, 0.4f, Kasten(11.5f, -20f, 28.5f, -0.2f, -5.3f, -0.5f));
        Raum("Startkammer", null, 1f, Kasten(21.7f, -20f, 28.5f, -3.5f, -0.3f, 3.1f), Kasten(11.5f, -20f, 18.3f, -3.5f, -0.3f, 3.1f));
        Raum("Startflur", null, 1f, Kasten(18.3f, -20f, 21.7f, 0f, -0.3f, 3.1f));
        foreach ((string name, float x0, float y0, float x1, float y1, float h) in ItemRaeume)
            Raum(name, null, 1f, Kasten(x0, y0, x1, y1, h - 0.3f, h + 3.1f));
        Raum("Garten", null, 1f);
        musik.rooms = neu;
        EditorUtility.SetDirty(musik);

        DoorManager tueren = UnityEngine.Object.FindFirstObjectByType<DoorManager>();
        if (tueren.doorSounds.All(c => c == null)) 
            tueren.doorSounds = AssetDatabase.FindAssets("t:AudioClip", new[] { "Assets/Music/doors" })
                .Select(id => AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(id))).ToArray();
        EditorUtility.SetDirty(tueren);
        string fehlt = string.Join(", ", neu.Where(r => r.song == null).Select(r => r.name));
        Schreibe($"Musik: {neu.Count} Raeume, {neu.Select(r => r.song).Distinct().Count()} verschiedene Lieder, ohne Lied: {(fehlt == "" ? "keiner" : fehlt)}, Lobby: {neu[0].song?.name}, Tuersounds: {string.Join(", ", tueren.doorSounds.Where(c => c != null).Select(c => c.name))}");
    }

    [MenuItem("Tools/Game/Testbilder von Tueren und Items")]
    private static void TestTuerenItems()
    {
        log = new StringBuilder();
        Schreibe("Tueren und Items " + DateTime.Now);
        var temp = new List<GameObject>();
        var tueren = new List<(Transform, Quaternion)>();
        try
        {
            ItemSpawner sp = UnityEngine.Object.FindFirstObjectByType<ItemSpawner>();
            DoorManager dm = UnityEngine.Object.FindFirstObjectByType<DoorManager>();
            HausLichter licht = UnityEngine.Object.FindFirstObjectByType<HausLichter>();
            List<ItemSpawner.Placement> plan = sp.Plan(8);
            Schreibe($"Plan fuer 8 Spieler: {plan.Count} Items in {plan.Select(p => p.room).Distinct().Count()} Raeumen; " + string.Join(", ", plan.GroupBy(p => p.entry.prefab.name).Select(g => g.Key + " " + g.Count())));
            foreach (ItemSpawner.Placement p in plan)
            {
                GameObject go = UnityEngine.Object.Instantiate(p.entry.prefab, p.position, p.rotation);
                go.hideFlags = HideFlags.DontSave;
                foreach (UnityEngine.Collider c in go.GetComponentsInChildren<UnityEngine.Collider>()) c.enabled = false;
                temp.Add(go);
            }
            Physics.SyncTransforms();
            var kam = new GameObject("_TestKamera") { hideFlags = HideFlags.HideAndDontSave };
            temp.Add(kam);
            Camera cam = kam.AddComponent<Camera>();
            cam.renderingPath = RenderingPath.DeferredShading; cam.nearClipPlane = 0.02f; cam.fieldOfView = 50f;
            Light lampe = kam.AddComponent<Light>(); lampe.type = LightType.Point; lampe.range = 5f; lampe.intensity = 0.9f;
            var rt = new RenderTexture(480, 320, 24);
            cam.targetTexture = rt;
            Directory.CreateDirectory("Logs/Testbilder");
            foreach (string alt in Directory.GetFiles("Logs/Testbilder", "T_*.jpg")) File.Delete(alt);
            void Bild(string name)
            {
                licht.Zeige(kam.transform.position);
                cam.Render(); RenderTexture.active = rt;
                var b = new Texture2D(480, 320, TextureFormat.RGB24, false);
                b.ReadPixels(new Rect(0, 0, 480, 320), 0, 0); b.Apply();
                File.WriteAllBytes($"Logs/Testbilder/T_{name}.jpg", b.EncodeToJPG(88));
                RenderTexture.active = null; UnityEngine.Object.DestroyImmediate(b);
            }
            int nr = 0;
            foreach (var g in plan.GroupBy(p => p.entry.prefab.name))
                foreach (ItemSpawner.Placement p in g.Take(3))
                {
                    Vector3 ziel = p.position;
                    Vector3 beste = ziel + new Vector3(0.6f, 0.7f, 0.6f);
                    for (int w = 0; w < 360; w += 30)
                    {
                        Vector3 v = ziel + Quaternion.Euler(0f, w, 0f) * new Vector3(0.75f, 0.65f, 0f);
                        if (!Physics.Linecast(ziel + Vector3.up * 0.12f, v) && !Physics.CheckSphere(v, 0.1f)) { beste = v; break; }
                    }
                    kam.transform.position = beste; kam.transform.LookAt(ziel + Vector3.up * 0.05f);
                    Bild($"{++nr:00}_{g.Key}_{sp.roomNames[p.room]}");
                    kam.transform.position = Vector3.Lerp(ziel, new Vector3(beste.x, ziel.y, beste.z), 0.9f) + Vector3.up * 0.1f; kam.transform.LookAt(ziel + Vector3.up * 0.05f);
                    Bild($"{nr:00}b_flach_{g.Key}");
                }
            // Tueren: zu und offen
            foreach (string n in new[] { "G_Door_Foyer_Dining", "G_Door_Foyer_Hall_L", "U_Door_UBack_Doll", "Kammer_02_Tuer" })
            {
                Door d = dm.doors.First(t => t.name == n);
                Vector3 griff = d.GetIndicatorWorldPosition();
                Vector3 vor = d.insideDirection * (d.openFromInsideOnly ? 1f : -1f);
                Vector3 seite = Vector3.Cross(Vector3.up, vor) * 0.5f;
                cam.fieldOfView = 70f; lampe.range = 8f;
                kam.transform.position = griff + vor * 2.1f + seite + Vector3.up * 0.5f; kam.transform.LookAt(griff);
                Bild($"zz_{n}_zu");
                for (int i = 0; i < d.leaves.Length; i++)
                {
                    tueren.Add((d.leaves[i], d.leaves[i].rotation));
                    d.leaves[i].rotation = Quaternion.AngleAxis(d.openAngles[i], Vector3.up) * d.leaves[i].rotation;
                }
                Bild($"zz_{n}_offen");
            }
            cam.targetTexture = null; rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
        finally
        {
            foreach ((Transform t, Quaternion q) in tueren) t.rotation = q;
            foreach (GameObject go in temp) if (go != null) UnityEngine.Object.DestroyImmediate(go);
        }
    }

    /// <summary>Laeuft wie ein Spieler von ueberall in alle Richtungen und prueft, ob man danach wieder wegkommt. Rechnet in kleinen Scheiben, Unity bleibt bedienbar.</summary>
    [MenuItem("Tools/Game/Haus begehen (Haengenbleiben)")]
    private static void HaengenTest()
    {
        log = new StringBuilder(); Schreibe("Haengen-Test " + DateTime.Now);
        EditorSceneManager.SaveOpenScenes(); EditorSceneManager.OpenScene(Szene, OpenSceneMode.Single);
        Schreibe("Szene offen " + DateTime.Now);
        var aus = new List<UnityEngine.Collider>(); var figur = new GameObject("_TestFigur") { hideFlags = HideFlags.HideAndDontSave };
        System.Collections.IEnumerator lauf = Haengen(figur, aus); double ende = EditorApplication.timeSinceStartup + 900;
        void Runde()
        {
            var uhr = System.Diagnostics.Stopwatch.StartNew(); bool weiter = true;
            try { while (weiter && uhr.ElapsedMilliseconds < 60) weiter = lauf.MoveNext(); }
            catch (Exception e) { Schreibe("FEHLER: " + e); weiter = false; }
            if (weiter && EditorApplication.timeSinceStartup < ende && !EditorApplication.isPlayingOrWillChangePlaymode) return;
            EditorApplication.update -= Runde;
            foreach (UnityEngine.Collider c in aus) if (c != null) c.enabled = true;
            if (figur != null) UnityEngine.Object.DestroyImmediate(figur);
            Schreibe("ENDE");
        }
        EditorApplication.update += Runde;
    }

    private static System.Collections.IEnumerator Haengen(GameObject figur, List<UnityEngine.Collider> aus)
    {
        Transform haus = GameObject.Find("Game_area1").transform;
        foreach (UnityEngine.Collider c in haus.GetComponentsInChildren<UnityEngine.Collider>()) if (Tuerblatt.IsMatch(c.name) && c.enabled) { c.enabled = false; aus.Add(c); }
        CharacterController cc = figur.AddComponent<CharacterController>();
        cc.height = 2f; cc.radius = 0.3f; cc.skinWidth = 0.03f; cc.stepOffset = 0.3f; cc.slopeLimit = 45f; cc.minMoveDistance = 0.001f;
        Physics.SyncTransforms();
        int zuege = 0; var uhr = System.Diagnostics.Stopwatch.StartNew();
        void Setze(Vector3 o) { cc.enabled = false; figur.transform.position = o; cc.enabled = true; }
        void Schritt(Vector3 r, float weit) { cc.Move(r * weit); cc.Move(Vector3.down * 0.05f); zuege += 2; }
        Vector3 R(int k, int n) => new Vector3(Mathf.Cos(k * 2 * Mathf.PI / n), 0, Mathf.Sin(k * 2 * Mathf.PI / n));
        var fest = new Dictionary<string, (int n, Vector3 wo)>(); int start = 0, gesamt = 0;
        var raeume = ItemRaeume.OrderBy(r => r.Item1 == "Ankleide" ? 0 : r.Item1 == "Atelier" ? 1 : 2).ToList(); raeume.Add(("Startflur", 18.4f, -20, 21.6f, 0, 0)); raeume.Add(("Kammern rechts", 21.8f, -20, 26.2f, -3.6f, 0)); raeume.Add(("Kammern links", 13.8f, -20, 18.2f, -3.6f, 0)); raeume.Add(("Fluchthalle", 13.6f, -20, 26.4f, -0.2f, -5));
        foreach ((string name, float x0, float y0, float x1, float y1, float h) in raeume)
        {
            int imRaum = 0;
            for (float x = x0 + 0.4f; x < x1 - 0.3f; x += 0.3f)
                for (float y = y0 + 0.4f; y < y1 - 0.3f; y += 0.3f)
                {
                    Vector3 o = haus.TransformPoint(Um(x, y, h)) + Vector3.up * 1.06f;
                    if (Physics.CheckCapsule(o + Vector3.up * 0.7f, o - Vector3.up * 0.68f, 0.31f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    start++;
                    for (int k = 0; k < 12; k++)
                    {
                        Setze(o); Vector3 r = R(k, 12), letzte = o; int still = 0;
                        for (int s = 0; s < 22 && still < 3; s++) { Schritt(r, 0.083f); if ((figur.transform.position - letzte).magnitude < 0.015f) still++; else still = 0; letzte = figur.transform.position; }
                        yield return null;
                        if (still < 3) continue;
                        Vector3 da = figur.transform.position; float weg = 0f;
                        for (int f = 0; f < 16 && weg < 0.45f; f++)
                        {
                            Setze(da); Vector3 q = R(f * 7 + 6 + k * 16 / 12, 16); // erst zurueck, dann der Rest
                            for (int s = 0; s < 12 && weg < 0.45f; s++) { Schritt(q, 0.083f); Vector3 d = figur.transform.position - da; d.y = 0; weg = Mathf.Max(weg, d.magnitude); }
                        }
                        if (weg >= 0.45f) continue;
                        imRaum++; gesamt++;
                        string an = string.Join(" + ", Physics.OverlapCapsule(da + Vector3.up * 0.7f, da - Vector3.up * 0.72f, 0.36f, ~0, QueryTriggerInteraction.Ignore).Where(c => c != cc && !c.name.EndsWith("_Floor")).Select(c => $"{c.name}({(c is MeshCollider ? "Mesh" : "Box")})").Distinct().OrderBy(s => s));
                        string key = name + ": " + an; Vector3 l = haus.InverseTransformPoint(da);
                        fest[key] = (fest.TryGetValue(key, out var alt) ? alt.n + 1 : 1, new Vector3(-l.x, -l.z, weg));
                    }
                }
            Schreibe($"{name}: {imRaum} mal fest ({zuege} Schritte, {uhr.Elapsed.TotalSeconds:F0}s)");
        }
        Schreibe($"{start} Startpunkte, {gesamt} mal fest");
        foreach (var e in fest.OrderByDescending(e => e.Value.n)) Schreibe($"{e.Value.n,4}x {e.Key}  bei x={e.Value.wo.x:F2} y={e.Value.wo.y:F2}, kommt {e.Value.wo.z:F2} m weit");
        Schreibe("FERTIG");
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

    // Liest Logs/fenster.txt: Name|Lampe|seitlich|Abstand|Hoehe|BlickSeitlich|BlickHoehe|Bias|NormalBias|Aufloesung|Modus(alle/mond/sonne)|Schatten(beide/eins)
    [MenuItem("Tools/Game/Testbilder der Fenster")]
    private static void TestFenster()
    {
        log = new StringBuilder();
        Schreibe("Fenster " + DateTime.Now);
        var k = System.Globalization.CultureInfo.InvariantCulture;
        HausLichter licht = UnityEngine.Object.FindFirstObjectByType<HausLichter>();
        Light sonne = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None).First(l => l.type == LightType.Directional);
        var alt = licht.lampen.Append(sonne).Select(l => (l, l.shadowBias, l.shadowNormalBias, l.shadowCustomResolution, l.enabled)).ToList();
        var formen = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None).Select(r => (r, r.shadowCastingMode)).ToList();
        var go = new GameObject("_TestKamera") { hideFlags = HideFlags.HideAndDontSave };
        var rt = new RenderTexture(1280, 840, 24);
        try
        {
            Camera c = go.AddComponent<Camera>();
            c.renderingPath = RenderingPath.DeferredShading; c.fieldOfView = 60f; c.nearClipPlane = 0.05f; c.targetTexture = rt;
            foreach (string f in Directory.GetFiles("Logs/Testbilder", "F_*.jpg")) File.Delete(f);
            foreach (string zeile in File.ReadAllLines("Logs/fenster.txt"))
            {
                string[] t = zeile.Split('|');
                if (t.Length < 12) continue;
                float Z(int i) => float.Parse(t[i], k);
                Light m = licht.lampen.First(l => l.name == t[1]);
                Vector3 rein = m.transform.forward; rein.y = 0f;
                rein = Mathf.Abs(rein.x) > Mathf.Abs(rein.z) ? new Vector3(Mathf.Sign(rein.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(rein.z));
                Vector3 seite = Vector3.Cross(Vector3.up, rein);
                Vector3 wand = m.transform.position + rein * 1.6f; wand.y = (t[1][0] == 'U' ? 3.4f : 0f) + HausPosition.y;
                go.transform.position = wand + rein * Z(3) + seite * Z(2) + Vector3.up * Z(4);
                go.transform.LookAt(wand + seite * Z(5) + Vector3.up * Z(6));
                foreach (var a in alt)
                {
                    bool eigene = Z(7) >= 0f;
                    a.l.shadowBias = eigene ? Z(7) : a.shadowBias; a.l.shadowNormalBias = eigene ? Z(8) : a.shadowNormalBias; a.l.shadowCustomResolution = eigene ? (int)Z(9) : a.shadowCustomResolution;
                }
                foreach (var f in formen) f.r.shadowCastingMode = t[11] == "eins" && f.shadowCastingMode == ShadowCastingMode.TwoSided ? ShadowCastingMode.On : f.shadowCastingMode;
                licht.Zeige(go.transform.position);
                sonne.enabled = t[10] != "mond";
                foreach (Light l in licht.lampen) if (t[10] == "sonne" || (t[10] == "mond" && !l.name.Contains("_Moon"))) l.enabled = false;
                c.Render(); RenderTexture.active = rt;
                var b = new Texture2D(1280, 840, TextureFormat.RGB24, false);
                b.ReadPixels(new Rect(0, 0, 1280, 840), 0, 0); b.Apply();
                File.WriteAllBytes($"Logs/Testbilder/F_{t[0]}.jpg", b.EncodeToJPG(94));
                RenderTexture.active = null; UnityEngine.Object.DestroyImmediate(b);
            }
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
        finally
        {
            foreach (var a in alt) { a.l.shadowBias = a.shadowBias; a.l.shadowNormalBias = a.shadowNormalBias; a.l.shadowCustomResolution = a.shadowCustomResolution; a.l.enabled = a.enabled; }
            foreach (var f in formen) f.r.shadowCastingMode = f.shadowCastingMode;
            UnityEngine.Object.DestroyImmediate(go); rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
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
                ("12_Speisesaal", new Vector3(30.2f, 7.4f, 1.75f), new Vector3(33.5f, 5.3f, 0.75f)),
                ("13_Speisesaal2", new Vector3(36.5f, 4.2f, 1.6f), new Vector3(34.6f, 5.6f, 0.8f)),
                ("14_SalonTisch", new Vector3(4.7f, 6.6f, 1.35f), new Vector3(3.6f, 5.5f, 0.55f)),
                ("15_Bibliothek", new Vector3(5.6f, 18f, 1.7f), new Vector3(6.6f, 16.4f, 0.85f)),
                ("16_Schreibtisch", new Vector3(1.6f, 18.2f, 1.5f), new Vector3(0.4f, 19.2f, 0.85f)),
                ("17_Schrank", new Vector3(11.8f, 18.75f, 1.7f), new Vector3(13.6f, 18.75f, 1.6f)),
                ("18_Fass", new Vector3(38f, 1.6f, -1.7f), new Vector3(39.3f, 2.4f, -2.5f)),
                ("19_Kapelle", new Vector3(27.9f, 12.6f, 4.9f), new Vector3(26.5f, 13f, 4.1f)),
                ("20_Kontrollraum", new Vector3(17f, 23.2f, -1.8f), new Vector3(20f, 25f, -3f)),
                ("21_Kuechentheke", new Vector3(35.6f, 13f, 1.6f), new Vector3(34.8f, 11.4f, 0.95f)),
                ("22_Schminktisch", new Vector3(24.3f, 7.3f, 4.95f), new Vector3(25.6f, 7.3f, 4.4f)),
                ("23_Konsole", new Vector3(10.6f, 8.9f, 1.5f), new Vector3(10.7f, 10.6f, 1.05f)),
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
