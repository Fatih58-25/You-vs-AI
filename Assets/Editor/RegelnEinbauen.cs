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
        Liste("noises", new Object[] { RegelTon("Steps"), RegelTon("Crash"), RegelTon("Creak"), RegelTon("Whisper"), Ton("ZombieIdle2"), Ton("ClownIdle1") });
        foreach ((string feld, string ton) in new[] { ("trapSound", "Trap"), ("stampSound", "Stamp"), ("lockSound", "Unlock"), ("elevatorSound", "Elevator"), ("elevatorDoorSound", "ElevatorDoor") }) so.FindProperty(feld).objectReferenceValue = RegelTon(ton);
        so.ApplyModifiedPropertiesWithoutUndo();
        so = new SerializedObject(go.AddComponent<RulesUI>());
        so.FindProperty("font").objectReferenceValue = Lade<Font>("Assets/UI/IrishGrover-Regular.ttf");
        so.ApplyModifiedPropertiesWithoutUndo();
        // Die kleine Lampe im Aufzug ist sonst bei geschlossenen Tueren kaum zu sehen
        HausLichter licht = Object.FindFirstObjectByType<HausLichter>(); int kammer = licht.lampen.FindIndex(x => x != null && x.name.StartsWith("Kammer_"));
        for (int i = 0; i < licht.lampen.Count; i++) if (licht.lampen[i] != null && licht.lampen[i].name.StartsWith("Aufzug_")) { licht.staerken[i] = licht.staerken[kammer] * 1.5f; licht.lampen[i].range = 4f; licht.lampen[i].intensity = licht.staerken[i]; EditorUtility.SetDirty(licht.lampen[i]); }
        EditorUtility.SetDirty(licht);
        Schreibe("Regeln eingebaut");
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
        (string clip, float zeit)[] t = { ("Belly Dance", 1.4f), ("Locking Hip Hop Dance", 3.0f), ("Locking Hip Hop Dance|2", 0.5f), ("Snake Hip Hop Dance", 3.6f), ("Snake Hip Hop Dance|2", 2.6f), ("Thriller Part 2", 2.4f) };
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
