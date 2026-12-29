#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static partial class CharaktereEinbauen
{
    private const string Vorlagen = "Assets/Prefabs/Characters/", Monster = "Assets/Prefabs/Monsters/", Karten = "Assets/UI/Portraits/";

    // Datei, Name, Groesse. Reihenfolge = Karten in der Lobby (links, rechts, links, ...)
    private static readonly (string datei, string name, float gross)[] Spielbar =
    {
        ("Ch02_nonPBR", "Student", 1f), ("Ch08_nonPBR", "Rapper", 1f),
        ("Ch07_nonPBR", "Manager", 1f), ("Ch12_nonPBR", "Teacher", 1f),
        ("Ch48_nonPBR", "Astronaut", 1f), ("Ch17_nonPBR", "Worker", 1f),
        ("Eve By J.Gonzales", "Pirate", 1.24f), ("Ch15_nonPBR", "Soldier", 1f),
        ("Kachujin G Rosales", "Samurai", 0.88f), ("Ch24_nonPBR", "Ninja", 1f),
        ("Ch28_nonPBR", "Athlete", 1f), ("Ch18_nonPBR", "Guard", 1f)
    };
    private static readonly (string datei, string name, float gross)[] Gruselig = { ("Whiteclown N Hallin", "Clown", 0.95f), ("Zombiegirl W Kurniawan", "Zombie", 0.92f) };

    [MenuItem("Tools/Game/Charaktere 2 einbauen")]
    private static void Einbauen()
    {
        log = new StringBuilder(); Schreibe("Start " + DateTime.Now);
        try
        {
            foreach (string o in new[] { Vorlagen, Monster, Karten }) Directory.CreateDirectory(o);
            AssetDatabase.Refresh();
            Animationen(); Rennen();
            AnimatorController steuerung = Steuerung();
            foreach (var f in Spielbar) Vorlage(f, Vorlagen, steuerung);
            foreach (var f in Gruselig) Vorlage(f, Monster, steuerung);
            MonsterStoffe();
            Portraits();
            SpielerEinrichten();

            EditorSceneManager.SaveOpenScenes();
            Scene s = EditorSceneManager.OpenScene("Assets/Scenes/Level1.unity");
            LobbyManager lobby = s.GetRootGameObjects().Select(g => g.GetComponent<LobbyManager>()).First(l => l != null);
            MonsterSpawner geister = lobby.GetComponent<MonsterSpawner>();
            if (geister == null) geister = lobby.gameObject.AddComponent<MonsterSpawner>();
            MonsterEintragen(geister);
            foreach (GameObject g in s.GetRootGameObjects())
                if (g.TryGetComponent(out HausLichter licht)) { licht.stromausfallTon = Ton("PowerOut"); licht.flackerTon = Ton("PowerFlicker"); licht.ohneStrom = new[] { "Moon", "SkyFill", "Candle", "Fire", "Furnace", "Coal", "Oil", "Lantern", "Laterne", "TeaLight", "GlassGlow", "B_Wine_Table", "Kammer", "Aufzug", "Halle_Licht" }; EditorUtility.SetDirty(licht); }
            GeneratorBauen(s);
            lobby.characters = Spielbar.Select(f => new LobbyManager.Character { name = f.name, female = Frauen.Contains(f.name), model = Lade<GameObject>(Vorlagen + f.name + ".prefab"), portrait = Lade<Sprite>(Karten + f.name + ".png") }).ToArray();
            RegelnEinbauen(s, lobby);
            EditorUtility.SetDirty(lobby); EditorSceneManager.MarkSceneDirty(s); EditorSceneManager.SaveScene(s);
            Schreibe($"Lobby: {lobby.characters.Count(c => c.model != null && c.portrait != null)} Figuren mit Bild");
            AssetDatabase.SaveAssets();
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
    }

    private static AnimatorController Steuerung()
    {
        const string pfad = Ordner + "Character.controller";
        AnimatorController c = Lade<AnimatorController>(pfad);
        if (c == null) c = AnimatorController.CreateAnimatorControllerAtPath(pfad);
        foreach (var p in c.parameters) c.RemoveParameter(p);
        c.AddParameter(new AnimatorControllerParameter { name = "Speed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
        AnimatorStateMachine m = c.layers[0].stateMachine;
        foreach (var z in m.states) m.RemoveState(z.state);
        while (c.layers.Length > 1) c.RemoveLayer(1);

        foreach ((string name, string clip) in new[] { ("Idle", "Idle"), ("Walk", "Catwalk"), ("Run", "Jog"), ("MonsterRun", "Fast Run"), ("Jump", "Jumping"), ("Sit", "Sitting Down"), ("Injured", "Injured Walking"),
            ("SneakIdle", "Ninja Idle"), ("Sneak", "Sneak Walk"), ("Dance0", "Belly Dance"), ("Dance1", "Locking Hip Hop Dance"), ("Dance2", "Locking Hip Hop Dance|2"), ("Dance3", "Snake Hip Hop Dance"), ("Dance4", "Dancing"), ("Dance5", "Thriller Part 2"), ("Die", "Dying Backwards") })
        {
            AnimatorState z = m.AddState(name);
            z.motion = Clip(clip); z.iKOnFeet = clip != "Jog"; z.speedParameter = "Speed"; z.speedParameterActive = true;
            if (name == "Idle") m.defaultState = z;
        }

        const string maske = Ordner + "RightArm.mask";
        AvatarMask arm = Lade<AvatarMask>(maske);
        if (arm == null) { arm = new AvatarMask(); AssetDatabase.CreateAsset(arm, maske); }
        for (var t = AvatarMaskBodyPart.Root; t < AvatarMaskBodyPart.LastBodyPart; t++) arm.SetHumanoidBodyPartActive(t, t == AvatarMaskBodyPart.RightArm || t == AvatarMaskBodyPart.RightFingers);
        EditorUtility.SetDirty(arm);
        c.AddLayer("Flashlight");
        AnimatorControllerLayer[] ebenen = c.layers;
        ebenen[1].avatarMask = arm; ebenen[1].defaultWeight = 0f; ebenen[1].blendingMode = AnimatorLayerBlendingMode.Override;
        ebenen[1].stateMachine.AddState("Hold").motion = Clip("Texting And Walking");
        c.layers = ebenen;
        EditorUtility.SetDirty(c); AssetDatabase.SaveAssets();
        return c;
    }

    private static void Vorlage((string datei, string name, float gross) f, string wohin, AnimatorController steuerung)
    {
        var g = (GameObject)PrefabUtility.InstantiatePrefab(Lade<GameObject>(Ordner + f.datei + ".fbx"));
        g.name = f.name; g.transform.localScale = Vector3.one * f.gross;
        Animator a = g.GetComponent<Animator>();
        a.runtimeAnimatorController = steuerung; a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
        PrefabUtility.SaveAsPrefabAsset(g, wohin + f.name + ".prefab");
        UnityEngine.Object.DestroyImmediate(g);
    }

    private static AudioClip Ton(string name) => Lade<AudioClip>($"Assets/Music/Monsters/{name}.wav");

    // Fenster: Mitte in Blender-Metern. Die Aussenwaende liegen bei x = 0 / 40 und y = 0 / 30
    private static readonly float[] FensterS = { 15.75f, 32.75f, 6.75f, 37.75f, 23.75f, 11.75f, 2.25f, 28.25f }, FensterN = { 31.75f, 15.75f, 11.75f, 6.75f, 19.75f, 2.25f, 27.75f },
        FensterW = { 2.75f, 12.75f, 26.75f, 16.75f, 20.75f, 8.25f }, FensterO = { 16.75f, 12.75f, 2.75f, 8.25f },
        ObenS = { 23.75f, 6.75f, 19.75f, 28.25f, 11.75f, 15.75f, 2.25f, 37.75f, 32.75f }, ObenN = { 11.75f, 6.75f, 19.75f, 15.75f, 23.75f, 2.25f },
        ObenW = { 18.25f, 6.75f, 12.75f, 2.25f, 22.75f, 27.75f }, ObenO = { 9.75f, 5.75f, 14.75f, 1.75f, 19.75f };

    private static void MonsterEintragen(MonsterSpawner m)
    {
        Vector3 Ort(float x, float y, float z) => new Vector3(21.99f - x, 0.07f + z, 4.7f - y);
        var ort = new List<Vector3>(); var innen = new List<Vector3>();
        void Wand(float[] werte, bool entlangX, float fest, float etage, Vector3 hinein) { foreach (float w in werte) { ort.Add(entlangX ? Ort(w, fest, etage) : Ort(fest, w, etage)); innen.Add(hinein); } }
        foreach ((float etage, float[] su, float[] no, float[] we, float[] os) in new[] { (0f, FensterS, FensterN, FensterW, FensterO), (3.4f, ObenS, ObenN, ObenW, ObenO) })
        {
            Wand(su, true, 0f, etage, Vector3.back); Wand(no, true, 30f, etage, Vector3.forward);
            Wand(we, false, 0f, etage, Vector3.left); Wand(os, false, 40f, etage, Vector3.right);
        }
        var so = new SerializedObject(m);
        void Liste<T>(SerializedProperty p, IList<T> w, Action<SerializedProperty, T> setze) { p.arraySize = w.Count; for (int i = 0; i < w.Count; i++) setze(p.GetArrayElementAtIndex(i), w[i]); }
        void Orte(string n, IList<Vector3> w) => Liste(so.FindProperty(n), w, (p, v) => p.vector3Value = v);
        void Toene(SerializedProperty p, params string[] n) => Liste(p, n, (e, v) => e.objectReferenceValue = Ton(v));
        so.FindProperty("runPace").floatValue = 3.42f; so.FindProperty("minPause").floatValue = 12f; so.FindProperty("maxPause").floatValue = 28f; so.FindProperty("runChance").floatValue = 0.3f;
        Orte("windows", ort); Orte("windowInward", innen);
        Orte("cages", new[] { Ort(28.9f, 18.95f, -3.4f), Ort(27.85f, 27.4f, -3.4f) }); // neben dem Kram, der in den Kaefigen liegt
        Liste(so.FindProperty("monsters"), Gruselig, (p, g) =>
        {
            p.FindPropertyRelative("prefab").objectReferenceValue = Lade<GameObject>(Monster + g.name + ".prefab");
            Toene(p.FindPropertyRelative("idleSounds"), g.name + "Idle1", g.name + "Idle2", g.name + "Idle3");
            Toene(p.FindPropertyRelative("runSounds"), g.name + "Run");
        });
        so.FindProperty("appearSound").objectReferenceValue = Ton("Appear"); so.FindProperty("vanishSound").objectReferenceValue = Ton("Vanish");
        Toene(so.FindProperty("windowSounds"), "GlassTap1", "GlassTap2"); Toene(so.FindProperty("cageSounds"), "CageRattle1", "CageRattle2");
        so.ApplyModifiedPropertiesWithoutUndo();
        Schreibe($"Monster: {Gruselig.Length} Kaefige, {ort.Count} Fenster");
    }

    /// <summary>Liegt unsichtbar ueber beiden Generatoren im Generatorraum, damit ein neuer Haus-Export nichts kaputt macht.</summary>
    private static void GeneratorBauen(Scene s)
    {
        foreach (GameObject alt in s.GetRootGameObjects()) if (alt.name == "Generator") UnityEngine.Object.DestroyImmediate(alt);
        var go = new GameObject("Generator"); SceneManager.MoveGameObjectToScene(go, s);
        var kaesten = new List<BoxCollider>();
        foreach (Transform v in s.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>()).Where(t => t.name == "B_Generator_Generator_01" || t.name == "B_Generator_Generator2_01"))
        {
            Bounds b = v.GetComponentsInChildren<Renderer>().Select(r => r.bounds).Aggregate((x, y) => { x.Encapsulate(y); return x; });
            var m = new GameObject("Machine " + (kaesten.Count + 1)); m.transform.SetParent(go.transform); m.transform.position = b.center;
            BoxCollider k = m.AddComponent<BoxCollider>(); k.isTrigger = true; k.size = b.size; kaesten.Add(k);
            Schreibe($"Generator: Mitte {b.center:F1}, Groesse {b.size:F1}");
        }
        AudioSource t0 = new GameObject("Sound").AddComponent<AudioSource>(); t0.transform.SetParent(go.transform);
        t0.playOnAwake = false; t0.spatialBlend = 1f; t0.rolloffMode = AudioRolloffMode.Linear; t0.minDistance = 1.5f; t0.maxDistance = 15f; t0.dopplerLevel = 0f; t0.volume = 0.7f;
        var so = new SerializedObject(go.AddComponent<Generator>());
        so.FindProperty("source").objectReferenceValue = t0;
        SerializedProperty ms = so.FindProperty("machines"); ms.arraySize = kaesten.Count; for (int i = 0; i < kaesten.Count; i++) ms.GetArrayElementAtIndex(i).objectReferenceValue = kaesten[i];
        foreach ((string feld, string ton) in new[] { ("runningLoop", "GeneratorRun"), ("startSound", "GeneratorStart"), ("brokenSound", "GeneratorSputter") }) so.FindProperty(feld).objectReferenceValue = Ton(ton);
        SerializedProperty l = so.FindProperty("repairSounds"); l.arraySize = 3; for (int i = 0; i < 3; i++) l.GetArrayElementAtIndex(i).objectReferenceValue = Ton("Repair" + (i + 1));
        so.FindProperty("font").objectReferenceValue = Lade<Font>("Assets/UI/BarlowCondensed-SemiBold.ttf");
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>Clown und Zombie bekommen den Shader, mit dem sie sich aufloesen koennen.</summary>
    private static void MonsterStoffe()
    {
        Shader neu = Lade<Shader>(Ordner + "MonsterDissolve.shader");
        foreach ((string name, float rand) in new[] { ("WhiteClown_material", 0f), ("ZombieGirl_body_Material", 0f), ("ZombieGirl_Material", 0.35f) })
        {
            Material m = Lade<Material>(Stoffe + name + ".mat");
            m.shader = neu; m.SetFloat("_Cutoff", rand); EditorUtility.SetDirty(m);
        }
    }

    private static void Portraits()
    {
        foreach (var f in Spielbar)
        {
            string pfad = Karten + f.name + ".png";
            using (var b = new Buehne(1.02f))
            {
                GameObject g = b.Figur(Lade<GameObject>(Vorlagen + f.name + ".prefab"), Clip("Idle"), 0.5f);
                g.transform.eulerAngles = new Vector3(0, -14, 0);
                Transform kopf = g.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                b.kamera.backgroundColor = new Color(0.17f, 0.17f, 0.19f, 1f);
                b.kamera.transform.position = kopf.position + new Vector3(0f, 0.02f, 1.02f); b.kamera.transform.eulerAngles = new Vector3(0, 180, 0);
                File.WriteAllBytes(pfad, b.Foto(512, 512).EncodeToPNG());
            }
            AssetDatabase.ImportAsset(pfad);
            var imp = (TextureImporter)AssetImporter.GetAtPath(pfad);
            imp.textureType = TextureImporterType.Sprite; imp.spriteImportMode = SpriteImportMode.Single; imp.mipmapEnabled = true; imp.maxTextureSize = 512; imp.wrapMode = TextureWrapMode.Clamp;
            imp.SaveAndReimport();
        }
    }

    [MenuItem("Tools/Game/Test/Taenze messen")]
    private static void Messen()
    {
        log = new StringBuilder();
        foreach (string clip in new[] { "Belly Dance", "Locking Hip Hop Dance", "Snake Hip Hop Dance", "Thriller Part 2", "Dancing" })
            using (var b = new Buehne())
            {
                AnimationClip c = Clip(clip); Schreibe($"# {clip} {c.length:F2}s");
                for (float t = 0f; t < c.length; t += 0.5f)
                {
                    GameObject g = b.Figur(Lade<GameObject>(Ordner + "Ch12_nonPBR.fbx"), c, t);
                    Vector3 h = g.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips).position; Schreibe($"{t:F1};{h.x:F2};{h.y:F2};{h.z:F2};{g.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips).forward}"); g.SetActive(false);
                }
            }
    }

    /// <summary>Wie schnell der Fuss am Boden nach hinten laeuft = passende Laufgeschwindigkeit.</summary>
    private static float Schritttempo(string clip)
    {
        using (var b = new Buehne())
        {
            AnimationClip c = Clip(clip); const int n = 90; var z = new Vector3[n + 1];
            for (int i = 0; i <= n; i++)
            {
                GameObject g = b.Figur(Lade<GameObject>(Ordner + "Ch12_nonPBR.fbx"), c, c.length * i / n * 0.999f);
                z[i] = g.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftToes).position;
                g.SetActive(false);
            }
            float unten = z.Min(p => p.y);
            var tempo = Enumerable.Range(0, n).Where(i => z[i].y < unten + 0.03f && z[i + 1].z < z[i].z).Select(i => (z[i].z - z[i + 1].z) / (c.length / n)).OrderBy(v => v).ToArray();
            float t = tempo.Length == 0 ? 0f : tempo[tempo.Length / 2];
            Schreibe($"Schritttempo {clip}: {t:F2} m/s"); return t;
        }
    }

    private static void SpielerEinrichten()
    {
        const string pfad = "Assets/Prefabs/Player.prefab";
        GameObject g = PrefabUtility.LoadPrefabContents(pfad);
        PlayerCharacter p = g.GetComponent<PlayerCharacter>();
        if (p == null) p = g.AddComponent<PlayerCharacter>();
        var s = new SerializedObject(p);
        s.FindProperty("placeholder").objectReferenceValue = g.transform.Find("Capsule").GetComponent<Renderer>();
        s.FindProperty("view").objectReferenceValue = g.GetComponentInChildren<Camera>(true);
        foreach ((string feld, string clip) in new[] { ("walkPace", "Catwalk"), ("runPace", "Jog"), ("injuredPace", "Injured Walking"), ("sneakPace", "Sneak Walk") })
        {
            float t = Schritttempo(clip); if (t > 0.3f) s.FindProperty(feld).floatValue = t;
        }
        var fps = new SerializedObject(g.GetComponent<FPSController>()); fps.FindProperty("walkSpeed").floatValue = 3.3f; fps.FindProperty("sprintSpeed").floatValue = 5.8f; fps.ApplyModifiedPropertiesWithoutUndo();
        s.ApplyModifiedPropertiesWithoutUndo();
        PrefabUtility.SaveAsPrefabAsset(g, pfad); PrefabUtility.UnloadPrefabContents(g);
    }
}
#endif
