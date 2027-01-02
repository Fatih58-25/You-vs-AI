#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>Spielregeln: Portraits, Stimmen, Tanzsymbole, Bot, Wegenetz und die Objekte in Level1. Laeuft mit "Charaktere 2 einbauen".</summary>
public static partial class CharaktereEinbauen
{
    private const string Rad = "Assets/UI/Wheel/", Stimmen = "Assets/Music/Voices/", BotPfad = "Assets/Prefabs/Bot.prefab", NetzPfad = "Assets/Scenes/HouseNavMesh.asset";
    private static readonly string[] Frauen = { "Student", "Manager", "Astronaut", "Pirate", "Samurai" };
    private static AudioClip RegelTon(string name) => Lade<AudioClip>($"Assets/Music/Rules/{name}.wav");

    private static void RegelnEinbauen(Scene s, LobbyManager lobby)
    {
        Tanzsymbole();
        foreach (string p in Directory.GetFiles(Rad, "*.png").Select(p => p.Replace('\\', '/')))
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(p);
            if (imp.textureType == TextureImporterType.Sprite && imp.mipmapEnabled) continue;
            imp.textureType = TextureImporterType.Sprite; imp.spriteImportMode = SpriteImportMode.Single; imp.alphaIsTransparency = true; imp.mipmapEnabled = true; imp.wrapMode = TextureWrapMode.Clamp; imp.SaveAndReimport();
        }

        // Stimmen: Ordner mit dem Namen der Figur geht vor, sonst Male oder Female. Reihenfolge = Alphabet
        foreach (LobbyManager.Character c in lobby.characters)
        {
            string ordner = Directory.Exists(Stimmen + c.name) ? Stimmen + c.name : Stimmen + (Frauen.Contains(c.name) ? "Female" : "Male");
            c.voices = Directory.GetFiles(ordner).Where(p => !p.EndsWith(".meta")).OrderBy(p => p).Take(6).Select(p => Lade<AudioClip>(p.Replace('\\', '/'))).ToArray();
            Schreibe($"Stimme {c.name}: {Path.GetFileName(ordner)}, {c.voices.Count(v => v != null)} Sounds");
        }

        Bot bot = BotBauen();
        NavMeshData netz = NetzBacken();

        MatchManager mm = lobby.GetComponent<MatchManager>();
        GameRules regeln = lobby.GetComponent<GameRules>();
        if (regeln == null) regeln = lobby.gameObject.AddComponent<GameRules>();
        var so = new SerializedObject(regeln);
        so.FindProperty("botPrefab").objectReferenceValue = bot; so.FindProperty("navMesh").objectReferenceValue = netz;
        so.ApplyModifiedPropertiesWithoutUndo();
        so = new SerializedObject(mm);
        SerializedProperty l = so.FindProperty("itemsForPowerCut"); ItemType[] noetig = { ItemType.Key, ItemType.Flashlight, ItemType.Battery }; l.arraySize = 3; for (int i = 0; i < 3; i++) l.GetArrayElementAtIndex(i).intValue = (int)noetig[i];
        so.ApplyModifiedPropertiesWithoutUndo();

        foreach (GameObject alt in s.GetRootGameObjects()) if (alt.name == "Rules") Object.DestroyImmediate(alt);
        var go = new GameObject("Rules"); SceneManager.MoveGameObjectToScene(go, s);
        so = new SerializedObject(go.AddComponent<House>());
        void Liste(string feld, Object[] w) { SerializedProperty p = so.FindProperty(feld); p.arraySize = w.Length; for (int i = 0; i < w.Length; i++) p.GetArrayElementAtIndex(i).objectReferenceValue = w[i]; }
        Liste("oldPortraits", lobby.characters.Select(c => (Object)Lade<Texture2D>($"{Karten}Old/{c.name}.png")).ToArray());
        so.FindProperty("portraitMaterial").objectReferenceValue = Stoffe2("Portrait", null, false);
        so.FindProperty("stampMaterial").objectReferenceValue = Stoffe2("Stamp", Lade<Texture2D>("Assets/UI/Stamp.png"), true);
        Liste("creepySounds", new Object[] { RegelTon("Creepy1"), RegelTon("Creepy2"), RegelTon("Creepy3"), RegelTon("Creepy4") });
        Liste("ghostSounds", new Object[] { RegelTon("Ghost1"), RegelTon("Ghost2") });
        so.FindProperty("gasMaterial").objectReferenceValue = Gas();
        so.FindProperty("gasSound").objectReferenceValue = RegelTon("GasHiss");
        DoorManager tueren = Object.FindFirstObjectByType<DoorManager>(); tueren.slamSound = RegelTon("DoorSlam"); EditorUtility.SetDirty(tueren);
        Liste("corpseSounds", new Object[] { Ton("ZombieRun"), Ton("CageRattle1") });
        foreach ((string feld, string ton) in new[] { ("stampSound", "Stamp"), ("lockSound", "Unlock"), ("elevatorSound", "Elevator"), ("elevatorDoorSound", "ElevatorDoor") }) so.FindProperty(feld).objectReferenceValue = RegelTon(ton);
        so.ApplyModifiedPropertiesWithoutUndo();
        so = new SerializedObject(go.AddComponent<RulesUI>());
        so.FindProperty("font").objectReferenceValue = Lade<Font>("Assets/UI/BarlowCondensed-SemiBold.ttf");
        Renderer[] schirme = HausTeile(go.transform);
        so.FindProperty("monitorMaterial").objectReferenceValue = Lade<Material>(Stoffe + "Monitor.mat");
        Liste("monitors", schirme);
        so.ApplyModifiedPropertiesWithoutUndo();
        // Die kleine Lampe im Aufzug ist sonst bei geschlossenen Tueren kaum zu sehen
        HausLichter licht = Object.FindFirstObjectByType<HausLichter>(); int kammer = licht.lampen.FindIndex(x => x != null && x.name.StartsWith("Kammer_"));
        for (int i = 0; i < licht.lampen.Count; i++) if (licht.lampen[i] != null && licht.lampen[i].name.StartsWith("Aufzug_")) { licht.staerken[i] = licht.staerken[kammer] * 1.5f; licht.lampen[i].range = 4f; licht.lampen[i].intensity = licht.staerken[i]; EditorUtility.SetDirty(licht.lampen[i]); }
        EditorUtility.SetDirty(licht);
        AufgabenEinbauen(s, lobby);
        Schreibe("Regeln eingebaut");
    }

    /// <summary>Bildschirme bekommen fuer jede Flaeche ein eigenes Material, auf den Tischen im Keller liegen Zombies statt der Kloetze.</summary>
    private static Renderer[] HausTeile(Transform regeln)
    {
        const string datei = "Assets/Scenes/HouseMeshes.asset";
        AssetDatabase.DeleteAsset(datei);
        bool neu = true;
        void Merke(Mesh m) { if (neu) AssetDatabase.CreateAsset(m, datei); else AssetDatabase.AddObjectToAsset(m, datei); neu = false; }
        var teile = GameObject.Find("Game_area1").GetComponentsInChildren<MeshFilter>(true).GroupBy(f => f.name).ToDictionary(g => g.Key, g => g.First());
        // Immer vom Original ausgehen, damit man das mehrmals machen kann
        Mesh Original(MeshFilter f) => PrefabUtility.GetCorrespondingObjectFromOriginalSource(f) is MeshFilter o && o != null ? o.sharedMesh : f.sharedMesh;
        Material[] Farben(MeshFilter f) => PrefabUtility.GetCorrespondingObjectFromOriginalSource(f.GetComponent<Renderer>()) is Renderer o && o != null ? o.sharedMaterials : f.GetComponent<Renderer>().sharedMaterials;

        Material schirm = Lade<Material>(Stoffe + "Monitor.mat");
        if (schirm == null) { schirm = new Material(Shader.Find("Unlit/Texture")); AssetDatabase.CreateAsset(schirm, Stoffe + "Monitor.mat"); }
        var schirme = new List<Renderer>();
        foreach (MeshFilter f in teile.Where(t => t.Key.EndsWith("_Bildschirme")).OrderBy(t => t.Key).Select(t => t.Value))
        {
            Mesh alt = Original(f), m = new Mesh { name = f.name }; int[] tri = Enumerable.Range(0, alt.subMeshCount).SelectMany(i => alt.GetTriangles(i)).ToArray();
            // Jede Flaeche = zwei Dreiecke, die sich Ecken teilen
            var flaechen = new List<List<int>>();
            for (int i = 0; i < tri.Length; i += 3)
            {
                List<int> da = flaechen.FirstOrDefault(l => l.Contains(tri[i]) || l.Contains(tri[i + 1]) || l.Contains(tri[i + 2]));
                if (da == null) flaechen.Add(da = new List<int>());
                da.AddRange(new[] { tri[i], tri[i + 1], tri[i + 2] });
            }
            Vector3[] p = alt.vertices; Vector2[] uv = alt.uv;
            foreach (List<int> l in flaechen)
            {
                float u0 = l.Min(i => uv[i].x), u1 = l.Max(i => uv[i].x), v0 = l.Min(i => uv[i].y), v1 = l.Max(i => uv[i].y);
                foreach (int i in l.Distinct().ToArray()) uv[i] = new Vector2(Mathf.InverseLerp(u0, u1, uv[i].x), Mathf.InverseLerp(v0, v1, uv[i].y));
            }
            m.vertices = p; m.normals = alt.normals; m.uv = uv; m.subMeshCount = flaechen.Count;
            for (int i = 0; i < flaechen.Count; i++) m.SetTriangles(flaechen[i], i);
            m.RecalculateBounds(); Merke(m);
            f.sharedMesh = m; Renderer r = f.GetComponent<Renderer>(); r.sharedMaterials = flaechen.Select(_ => schirm).ToArray();
            GameObjectUtility.SetStaticEditorFlags(f.gameObject, 0); schirme.Add(r);
        }
        // Kontrollraum: die eingebauten Geraete der Wand selbst zeigen die Bilder, die aufgesetzten Flaechen davor kommen weg
        foreach (MeshFilter f in teile.Where(t => t.Key.StartsWith("B_Control_CRT_")).Select(t => t.Value)) f.gameObject.SetActive(false);
        {
            MeshFilter f = teile["B_Control_MonitorWall_01"]; Mesh alt = Original(f), m = new Mesh { name = f.name }; Material[] farben = Farben(f); Vector3[] p = alt.vertices; var uv = alt.uv;
            int rahmen = System.Array.FindIndex(farben, x => x.name.StartsWith("M_BaseBlack"));
            // Die Ecken eines Geraets liegen dicht beieinander, die sechs Seiten teilen sich nur die Orte
            var geraete = new List<List<int>>();
            foreach (int i in Enumerable.Range(0, alt.subMeshCount).Where(i => i != rahmen))
            {
                int[] tri = alt.GetTriangles(i);
                for (int k = 0; k < tri.Length; k += 3)
                {
                    int[] d = { tri[k], tri[k + 1], tri[k + 2] };
                    List<List<int>> da = geraete.Where(l => l.Any(a => d.Any(b => (p[a] - p[b]).sqrMagnitude < 1e-6f))).ToList();
                    var neuL = da.SelectMany(l => l).Concat(d).ToList(); foreach (List<int> l in da) geraete.Remove(l); geraete.Add(neuL);
                }
            }
            geraete = geraete.OrderByDescending(l => Mathf.Round(l.Max(i => f.transform.TransformPoint(p[i]).y) * 10f)).ThenByDescending(l => l.Max(i => f.transform.TransformPoint(p[i]).x)).ToList();
            foreach (List<int> l in geraete)
            {
                Vector3[] w = l.Select(i => f.transform.TransformPoint(p[i])).ToArray(); float x0 = w.Min(v => v.x), x1 = w.Max(v => v.x), y0 = w.Min(v => v.y), y1 = w.Max(v => v.y);
                foreach (int i in l.Distinct()) { Vector3 v = f.transform.TransformPoint(p[i]); uv[i] = new Vector2(Mathf.InverseLerp(x1, x0, v.x), Mathf.InverseLerp(y0, y1, v.y)); }
            }
            m.vertices = p; m.normals = alt.normals; m.uv = uv; m.subMeshCount = geraete.Count + 1; m.SetTriangles(alt.GetTriangles(rahmen), 0);
            for (int i = 0; i < geraete.Count; i++) m.SetTriangles(geraete[i], i + 1);
            m.RecalculateBounds(); Merke(m); f.sharedMesh = m; Renderer r = f.GetComponent<Renderer>(); r.sharedMaterials = new[] { farben[rahmen] }.Concat(geraete.Select(_ => schirm)).ToArray();
            GameObjectUtility.SetStaticEditorFlags(f.gameObject, 0); schirme.Add(r);
        }
        Schreibe($"Bildschirme: {schirme.Count} Geraete, {schirme.Sum(r => r.sharedMaterials.Length)} Bilder");

        // Kloetze weg
        foreach ((string name, string[] weg) in new[] { ("B_Morgue_MorgueTable_01", new[] { "M_BaseSheet", "M_BaseBone" }), ("B_Morgue_MorgueTable_02", new[] { "M_BaseSheet", "M_BaseBone" }), ("B_Morgue_MorgueTable_03", new[] { "M_BaseSheet", "M_BaseBone" }), ("B_Corridor_Gurney_01", new[] { "M_BaseSheet", "M_BaseBone" }), ("B_Morgue_Details", new[] { "M_BaseSheet" }) })
        {
            MeshFilter f = teile[name]; Mesh alt = Original(f); Material[] farben = Farben(f);
            int[] bleibt = Enumerable.Range(0, alt.subMeshCount).Where(i => !weg.Any(w => farben[i].name.StartsWith(w))).ToArray();
            Mesh m = Object.Instantiate(alt); m.name = name; m.subMeshCount = bleibt.Length;
            for (int i = 0; i < bleibt.Length; i++) m.SetTriangles(alt.GetTriangles(bleibt[i]), i);
            m.RecalculateBounds(); Merke(m); f.sharedMesh = m; f.GetComponent<Renderer>().sharedMaterials = bleibt.Select(i => farben[i]).ToArray();
        }
        if (teile.TryGetValue("B_Storage_CageBones_01", out MeshFilter knochen)) knochen.gameObject.SetActive(false);

        // Zwei Zombies in der Leichenhalle, auf dem Ruecken. Sie erschrecken einen, wenn man zu nah kommt (House.Corpse)
        void Tisch(string name, Vector3 kopf)
        {
            MeshFilter f = teile[name]; Bounds b = f.sharedMesh.GetSubMesh(0).bounds; b = new Bounds(f.transform.TransformPoint(b.center), f.transform.TransformVector(b.size));
            var z = (GameObject)PrefabUtility.InstantiatePrefab(Lade<GameObject>(Monster + "Zombie.prefab"), regeln); z.name = "Dead zombie";
            z.transform.SetPositionAndRotation(new Vector3(b.center.x, b.max.y + 0.11f, b.center.z) - kopf * 0.8f, Quaternion.LookRotation(Vector3.up, kopf));
        }
        Tisch("B_Morgue_MorgueTable_02", Vector3.forward); Tisch("B_Morgue_MorgueTable_03", Vector3.forward);
        // Dort sollen keine Sachen liegen
        ItemSpawner orte = Object.FindFirstObjectByType<ItemSpawner>(); int[] gut = Enumerable.Range(0, orte.points.Length).Where(i => !(orte.pointOnFurniture[i] && teile.Any(t => (t.Key.StartsWith("B_Morgue_MorgueTable") || t.Key == "B_Corridor_Gurney_01") && (t.Value.GetComponent<Renderer>().bounds.center - orte.points[i]).magnitude < 1.3f))).ToArray();
        Schreibe($"Leichen: 2, {orte.points.Length - gut.Length} Ablageplaetze weniger");
        orte.points = gut.Select(i => orte.points[i]).ToArray(); int[] raeume = orte.pointRooms; bool[] moebel = orte.pointOnFurniture; orte.pointRooms = gut.Select(i => raeume[i]).ToArray(); orte.pointOnFurniture = gut.Select(i => moebel[i]).ToArray(); EditorUtility.SetDirty(orte);
        return schirme.ToArray();
    }

    /// <summary>Darf wav, mp3 oder ogg sein.</summary>
    private static AudioClip Schritt(string name) => new[] { "wav", "mp3", "ogg" }.Select(e => Lade<AudioClip>($"Assets/Music/{name}.{e}")).FirstOrDefault(c => c != null);

    private static Material Gas()
    {
        const string pfad = Stoffe + "Gas.mat";
        Material m = Lade<Material>(pfad);
        if (m == null) { m = new Material(Shader.Find("Legacy Shaders/Particles/Alpha Blended")); AssetDatabase.CreateAsset(m, pfad); }
        m.mainTexture = Lade<Texture2D>("Assets/UI/Smoke.png"); m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f)); EditorUtility.SetDirty(m);
        return m;
    }

    private static Material Stoffe2(string name, Texture2D bild, bool durchsichtig)
    {
        string pfad = Stoffe + name + ".mat";
        Material m = Lade<Material>(pfad);
        if (m == null) { m = new Material(Shader.Find("Standard")); AssetDatabase.CreateAsset(m, pfad); }
        m.mainTexture = bild; m.SetFloat("_Glossiness", 0.12f);
        if (durchsichtig)
        {
            m.SetFloat("_Mode", 2f); m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha); m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetInt("_ZWrite", 0); m.EnableKeyword("_ALPHABLEND_ON"); m.renderQueue = 3000;
        }
        EditorUtility.SetDirty(m);
        return m;
    }

    /// <summary>Weisse Umrisse der Figuren mitten im Tanz.</summary>
    private static void Tanzsymbole()
    {
        (string clip, float zeit)[] t = { ("Belly Dance", 1.4f), ("Locking Hip Hop Dance", 3.0f), ("Locking Hip Hop Dance|2", 0.5f), ("Snake Hip Hop Dance", 3.6f), ("Dancing", 6.1f), ("Thriller Part 2", 2.4f) };
        for (int i = 0; i < t.Length; i++)
            using (var b = new Buehne())
            {
                GameObject g = b.Figur(Lade<GameObject>(Vorlagen + "Athlete.prefab"), Clip(t[i].clip), t[i].zeit);
                g.transform.eulerAngles = new Vector3(0, 20, 0);
                foreach (Renderer r in g.GetComponentsInChildren<Renderer>()) r.sharedMaterials = r.sharedMaterials.Select(_ => new Material(Shader.Find("Unlit/Color")) { color = Color.white }).ToArray();
                Transform h = g.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips);
                b.kamera.backgroundColor = Color.black; b.kamera.orthographic = true; b.kamera.orthographicSize = 1.02f;
                b.kamera.transform.position = new Vector3(h.position.x, 0.95f, 4f); b.kamera.transform.eulerAngles = new Vector3(0, 180, 0);
                Texture2D f = b.Foto(512, 512); Color[] px = f.GetPixels(); for (int k = 0; k < px.Length; k++) px[k] = new Color(1f, 1f, 1f, px[k].r); f.SetPixels(px);
                File.WriteAllBytes($"{Rad}Dance{i}.png", f.EncodeToPNG());
            }
        AssetDatabase.Refresh();
    }

    /// <summary>Kopie des Spielers ohne alles, was zu einem Menschen am Computer gehoert.</summary>
    private static Bot BotBauen()
    {
        foreach (string pfad in new[] { "Assets/Prefabs/Player.prefab", BotPfad })
        {
            if (pfad == BotPfad && Lade<GameObject>(BotPfad) == null) AssetDatabase.CopyAsset("Assets/Prefabs/Player.prefab", BotPfad);
            GameObject g = PrefabUtility.LoadPrefabContents(pfad);
            var figur = new SerializedObject(g.GetComponent<PlayerCharacter>());
            figur.FindProperty("footstep").objectReferenceValue = Schritt("Footstep");
            figur.FindProperty("footstepFemale").objectReferenceValue = Schritt("FootstepFemale");
            figur.FindProperty("speakerIcon").objectReferenceValue = Lade<Sprite>("Assets/UI/Speaker.png");
            foreach (string tempo in new[] { "walkPace", "runPace", "injuredPace", "sneakPace" }) if (pfad == BotPfad) figur.FindProperty(tempo).floatValue = new SerializedObject(Lade<GameObject>("Assets/Prefabs/Player.prefab").GetComponent<PlayerCharacter>()).FindProperty(tempo).floatValue;
            figur.FindProperty("hologramShader").objectReferenceValue = Lade<Shader>(Ordner + "Hologram.shader");
            if (pfad == BotPfad && g.GetComponent<Bot>() == null)
            {
                Transform auge = g.GetComponentInChildren<Camera>(true).transform;
                figur.FindProperty("botLampModel").objectReferenceValue = auge.Find("Flashlight");
                figur.FindProperty("botLampLight").objectReferenceValue = auge.GetComponentInChildren<Light>(true);
                figur.ApplyModifiedPropertiesWithoutUndo();
                foreach (System.Type typ in new[] { typeof(PlayerInteractor), typeof(FlashlightController), typeof(PlayerStats), typeof(InventoryManager), typeof(FPSController), typeof(CharacterController) })
                    Object.DestroyImmediate(g.GetComponent(typ));
                Object.DestroyImmediate(auge.GetComponent<AudioListener>()); Object.DestroyImmediate(auge.GetComponent<Camera>()); auge.tag = "Untagged"; auge.name = "Head";
                CapsuleCollider k = g.AddComponent<CapsuleCollider>(); k.radius = 0.3f; k.height = 2f;
                g.AddComponent<Bot>(); g.name = "Bot";
                var netz = new SerializedObject(g.GetComponent<Unity.Netcode.Components.NetworkTransform>());
                netz.FindProperty("AuthorityMode").intValue = 0; netz.ApplyModifiedPropertiesWithoutUndo(); // der Host bewegt ihn
            }
            figur.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(g, pfad); PrefabUtility.UnloadPrefabContents(g);
        }
        GameObject bot = Lade<GameObject>(BotPfad);
        var liste = Lade<NetworkPrefabsList>("Assets/DefaultNetworkPrefabs.asset");
        if (!liste.Contains(bot)) { liste.Add(new NetworkPrefab { Prefab = bot }); EditorUtility.SetDirty(liste); }
        Schreibe($"Bot: {string.Join(", ", bot.GetComponents<Component>().Select(c => c.GetType().Name))}");
        return bot.GetComponent<Bot>();
    }

    private static NavMeshData NetzBacken()
    {
        Physics.SyncTransforms();
        Transform haus = GameObject.Find("Game_area1").transform;
        var offen = new Regex(@"^([BGU]_Door_|Kammer_\d+_Tuer|Aufzug_\d+_Tuer|Ausgangstuer)");
        List<NavMeshBuildMarkup> ausnahmen = haus.GetComponentsInChildren<Transform>().Where(t => offen.IsMatch(t.name) && !t.name.Contains("OUTSIDE")).Select(t => new NavMeshBuildMarkup { root = t, ignoreFromBuild = true }).ToList();
        var quellen = new List<NavMeshBuildSource>();
        UnityEngine.AI.NavMeshBuilder.CollectSources(haus, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, ausnahmen, quellen);
        NavMeshBuildSettings e = NavMesh.GetSettingsByID(0);
        e.agentRadius = 0.3f; e.agentHeight = 1.8f; e.agentClimb = 0.35f; e.agentSlope = 46f; e.minRegionArea = 1f; e.overrideVoxelSize = true; e.voxelSize = 0.075f;
        NavMeshData d = UnityEngine.AI.NavMeshBuilder.BuildNavMeshData(e, quellen, new Bounds(new Vector3(2f, 1f, 0f), new Vector3(60f, 16f, 80f)), Vector3.zero, Quaternion.identity);
        d.name = "HouseNavMesh";
        AssetDatabase.DeleteAsset(NetzPfad); AssetDatabase.CreateAsset(d, NetzPfad);

        // Von einer Kammer muss man in jedes Zimmer kommen, und von der Halle in den Garten
        NavMeshDataInstance probe = NavMesh.AddNavMeshData(d);
        ItemSpawner orte = Object.FindFirstObjectByType<ItemSpawner>(); var weg = new NavMeshPath(); string zu = "";
        NavMesh.SamplePosition(new Vector3(1.99f, 0.07f, 10f), out NavMeshHit start, 2f, NavMesh.AllAreas);
        for (int r = 0; r < orte.roomNames.Length; r++)
        {
            int gut = 0, alle = 0;
            for (int i = 0; i < orte.points.Length; i++)
            {
                if (orte.pointRooms[i] != r || orte.pointOnFurniture[i]) continue;
                alle++;
                if (NavMesh.SamplePosition(orte.points[i], out NavMeshHit z, 1f, NavMesh.AllAreas) && NavMesh.CalculatePath(start.position, z.position, NavMesh.AllAreas, weg) && weg.status == NavMeshPathStatus.PathComplete) gut++;
            }
            if (gut < alle) zu += $" {orte.roomNames[r]} {gut}/{alle}";
        }
        bool raus = NavMesh.SamplePosition(new Vector3(3.99f, -4.93f, 13.7f), out NavMeshHit halle, 2f, NavMesh.AllAreas) && NavMesh.SamplePosition(House.Goal, out NavMeshHit ziel, 2f, NavMesh.AllAreas) && NavMesh.CalculatePath(halle.position, ziel.position, NavMesh.AllAreas, weg) && weg.status == NavMeshPathStatus.PathComplete;
        Schreibe($"Wegenetz: {quellen.Count} Quellen, nicht ueberall hin:{(zu == "" ? " nichts" : zu)}, Halle - Garten {raus}");
        probe.Remove();
        return d;
    }
}
#endif
