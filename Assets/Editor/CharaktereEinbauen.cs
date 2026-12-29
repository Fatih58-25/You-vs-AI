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
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;

/// <summary>Richtet die Mixamo-Figuren und Animationen ein und baut sie in Spieler, Lobby und Karten ein.</summary>
public static partial class CharaktereEinbauen
{
    private const string Ordner = "Assets/Characters/", Anim = Ordner + "Animationen/", Stoffe = Ordner + "Materials/";
    private const string Protokoll = "Logs/CharaktereEinbauen.txt";
    private static StringBuilder log;
    private static void Schreibe(string s) { log.AppendLine(s); File.WriteAllText(Protokoll, log.ToString()); }

    [Serializable] private class Stoff { public string name, diffuse, normal, spec, emissive; public bool hair; }
    [Serializable] private class Liste { public Stoff[] materials; }

    private static string[] Figuren => Directory.GetFiles(Ordner, "*.fbx").Select(p => p.Replace('\\', '/')).OrderBy(p => p).ToArray();
    private static AnimationClip Clip(string name)
    {
        // "Name|2" ist der zweite Teil derselben Datei
        if (name == "Jog") return Lade<AnimationClip>(Anim + "Jog.anim");
        string[] t = name.Split('|');
        AnimationClip[] alle = AssetDatabase.LoadAllAssetsAtPath($"{Anim}Ch07_nonPBR@{t[0]}.fbx").OfType<AnimationClip>().Where(c => !c.name.StartsWith("__")).ToArray();
        return t.Length == 1 ? alle.FirstOrDefault(c => c.name == t[0]) ?? alle[0] : alle.First(c => c.name == t[0] + " " + t[1]);
    }

    [MenuItem("Tools/Game/Charaktere 1 importieren")]
    private static void Importieren()
    {
        log = new StringBuilder(); Schreibe("Start " + DateTime.Now);
        try
        {
            AssetDatabase.Refresh();
            Texturen(); Materialien(); Animationen(); Uebersicht();
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
    }

    private static void Texturen()
    {
        foreach (string p in Directory.GetFiles(Ordner + "Textures", "*.*").Where(p => !p.EndsWith(".meta")).Select(p => p.Replace('\\', '/')))
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(p);
            bool normal = p.ToLower().Contains("normal");
            if (imp.textureType == (normal ? TextureImporterType.NormalMap : TextureImporterType.Default) && imp.userData == "ok") continue;
            imp.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            imp.maxTextureSize = 2048;
            imp.alphaIsTransparency = p.EndsWith("_alpha.png");
            imp.mipMapsPreserveCoverage = p.EndsWith("_alpha.png");
            imp.alphaTestReferenceValue = 0.35f;
            imp.userData = "ok";
            imp.SaveAndReimport();
        }
    }

    private static T Lade<T>(string p) where T : UnityEngine.Object => string.IsNullOrEmpty(p) ? null : AssetDatabase.LoadAssetAtPath<T>(p);

    private static void Materialien()
    {
        Directory.CreateDirectory(Stoffe); AssetDatabase.Refresh();
        foreach (string f in Figuren)
        {
            string json = "Logs/Mixamo_Originale/" + Path.GetFileNameWithoutExtension(f) + ".json";
            if (!File.Exists(json)) { Schreibe("Keine Liste fuer " + f); continue; }
            var imp = (ModelImporter)AssetImporter.GetAtPath(f);
            foreach (Stoff s in JsonUtility.FromJson<Liste>(File.ReadAllText(json)).materials)
            {
                string pfad = Stoffe + s.name + ".mat";
                Material m = Lade<Material>(pfad);
                if (m == null)
                {
                    m = new Material(s.hair ? Lade<Shader>(Ordner + "CharacterHair.shader") : Shader.Find("Standard (Specular setup)"));
                    AssetDatabase.CreateAsset(m, pfad);
                }
                m.mainTexture = Lade<Texture2D>(s.diffuse);
                m.SetTexture("_BumpMap", Lade<Texture2D>(s.normal));
                if (!s.hair)
                {
                    m.EnableKeyword("_NORMALMAP");
                    if (s.spec != "") { m.SetTexture("_SpecGlossMap", Lade<Texture2D>(s.spec)); m.EnableKeyword("_SPECGLOSSMAP"); m.SetFloat("_GlossMapScale", 0.65f); }
                    else { m.SetColor("_SpecColor", new Color(0.04f, 0.04f, 0.04f)); m.SetFloat("_Glossiness", 0.3f); }
                    if (s.emissive != "") { m.SetTexture("_EmissionMap", Lade<Texture2D>(s.emissive)); m.SetColor("_EmissionColor", Color.white); m.EnableKeyword("_EMISSION"); m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None; }
                }
                EditorUtility.SetDirty(m);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), s.name), m);
            }
            imp.animationType = ModelImporterAnimationType.Human;
            imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            imp.importAnimation = false; imp.importCameras = false; imp.importLights = false; imp.isReadable = false;
            imp.meshCompression = ModelImporterMeshCompression.Low;
            imp.SaveAndReimport();
            var avatar = AssetDatabase.LoadAllAssetsAtPath(f).OfType<Avatar>().FirstOrDefault();
            Schreibe($"{Path.GetFileName(f)}: Avatar {(avatar == null ? "FEHLT" : avatar.isValid && avatar.isHuman ? "ok" : "UNGUELTIG")}");
        }
        AssetDatabase.SaveAssets();
    }

    private static void Animationen()
    {
        foreach (string f in Directory.GetFiles(Anim, "*.fbx").Select(p => p.Replace('\\', '/')))
        {
            string name = Path.GetFileNameWithoutExtension(f).Split('@')[1];
            var imp = (ModelImporter)AssetImporter.GetAtPath(f);
            imp.animationType = ModelImporterAnimationType.Human;
            imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            imp.materialImportMode = ModelImporterMaterialImportMode.None;
            imp.SaveAndReimport();
            // Nur die Teile, in denen die Figur auf der Stelle tanzt (Sekunden). Zwei Teile ergeben zwei Taenze
            (float von, float bis)[] teile = name switch
            {
                "Belly Dance" => new[] { (9f, 14.5f) }, "Locking Hip Hop Dance" => new[] { (0f, 5.2f), (5.2f, 10.9f) },
                "Snake Hip Hop Dance" => new[] { (0f, 7.6f) }, "Jumping" => new[] { (0.45f, 1.7f) }, "Thriller Part 2" => new[] { (5.2f, 11.2f) }, _ => new[] { (0f, 0f) }
            };
            bool tanz = name.Contains("Danc") || name.StartsWith("Thriller");
            bool laeuft = name.Contains("Walk") || name == "Catwalk" || name == "Fast Run", springt = name == "Jumping";
            var clips = new List<ModelImporterClipAnimation>();
            for (int nr = 0; nr < teile.Length; nr++)
            {
                ModelImporterClipAnimation c = imp.defaultClipAnimations.First(x => !x.takeName.Contains("T-Pose"));
                c.name = nr == 0 ? name : name + " " + (nr + 1);
                c.loopTime = name != "Dying Backwards" && name != "Sitting Down" && !springt;
                c.lockRootRotation = true; c.keepOriginalOrientation = true;
                c.lockRootHeightY = !springt; // die Hoehe beim Springen kommt vom Spieler selbst
                c.keepOriginalPositionY = true;
                c.lockRootPositionXZ = !laeuft; c.keepOriginalPositionXZ = !tanz;
                c.loopPose = tanz;
                if (teile[nr].bis > 0f) { c.firstFrame = teile[nr].von * 30f; c.lastFrame = teile[nr].bis * 30f; }
                clips.Add(c);
            }
            imp.clipAnimations = clips.ToArray();
            imp.SaveAndReimport();
            AnimationClip clip = Clip(name);
            Schreibe($"{name}: {clip.length:F2}s, human {clip.isHumanMotion}, Tempo {clip.averageSpeed}");
        }
    }

    /// <summary>Rennen aus der normalen Gehanimation: groessere Schritte, angewinkelte Arme, etwas nach vorn gebeugt.</summary>
    private static AnimationClip Rennen()
    {
        const string pfad = Anim + "Jog.anim";
        AnimationClip quelle = Clip("Catwalk"), neu = Lade<AnimationClip>(pfad);
        if (neu == null) { neu = new AnimationClip(); AssetDatabase.CreateAsset(neu, pfad); }
        void Bauen(float tiefer)
        {
            neu.ClearCurves(); neu.frameRate = quelle.frameRate;
            foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(quelle))
            {
                string n = b.propertyName;
                if (n.Contains("FootT") || n.Contains("FootQ") || n.Contains("HandT") || n.Contains("HandQ")) continue; // passen nicht mehr
                AnimationCurve k = AnimationUtility.GetEditorCurve(quelle, b); float mitte = k.keys.Average(x => x.value), mal = 1f, dazu = 0f;
                if (n.EndsWith("Upper Leg Front-Back")) { mal = 1.6f; dazu = -0.12f; }
                else if (n.EndsWith("Lower Leg Stretch")) { mal = 1.5f; dazu = -0.12f; }
                else if (n.EndsWith("Arm Front-Back")) { mal = 2.2f; dazu = 0f; }
                else if (n.EndsWith("Forearm Stretch")) { mal = 1.2f; dazu = -0.95f; }
                else if (n == "Spine Front-Back" || n == "Chest Front-Back") dazu = -0.14f;
                else if (n.Contains("Hand.") && n.EndsWith("Stretched")) dazu = -0.7f; // lockere Faust
                else if (n == "RootT.y") { mal = 1.6f; dazu = -tiefer; }
                k.keys = k.keys.Select(x => new Keyframe(x.time, mitte + (x.value - mitte) * mal + dazu, x.inTangent * mal, x.outTangent * mal)).ToArray();
                AnimationUtility.SetEditorCurve(neu, b, k);
            }
            AnimationClipSettings s = AnimationUtility.GetAnimationClipSettings(quelle); s.loopTime = true; AnimationUtility.SetAnimationClipSettings(neu, s); EditorUtility.SetDirty(neu);
        }
        float Fuss(AnimationClip c)
        {
            using (var b = new Buehne())
                return Enumerable.Range(0, 24).Min(i => { Animator a = b.Figur(Lade<GameObject>(Ordner + "Ch12_nonPBR.fbx"), c, c.length * i / 24f).GetComponent<Animator>(); float y = Mathf.Min(a.GetBoneTransform(HumanBodyBones.LeftToes).position.y, a.GetBoneTransform(HumanBodyBones.RightToes).position.y); a.gameObject.SetActive(false); return y; });
        }
        // Die Fuesse sollen den Boden genau beruehren
        Bauen(0f); float zuHoch = Fuss(neu) - Fuss(quelle); Bauen(zuHoch); Schreibe($"Rennen: Hoehe {zuHoch:F3} korrigiert, danach {Fuss(neu) - Fuss(quelle):F3}");
        AssetDatabase.SaveAssets();
        return neu;
    }

    // ------------------------------------------------------------ Bilder

    private class Buehne : IDisposable
    {
        public readonly Scene szene = EditorSceneManager.NewPreviewScene();
        public readonly Camera kamera;
        private readonly List<PlayableGraph> graphen = new List<PlayableGraph>();
        public Buehne(float hell = 1f)
        {
            kamera = Neu("Kamera").AddComponent<Camera>();
            kamera.scene = szene; kamera.fieldOfView = 25f; kamera.nearClipPlane = 0.05f; kamera.clearFlags = CameraClearFlags.SolidColor; kamera.allowMSAA = true;
            kamera.backgroundColor = new Color(0.3f, 0.3f, 0.32f, 1f); kamera.renderingPath = RenderingPath.Forward; kamera.enabled = false;
            foreach ((Vector3 w, float s, Color f) in new[] { (new Vector3(25, 200, 0), 1.0f, new Color(1f, 0.95f, 0.88f)), (new Vector3(10, 120, 0), 0.45f, new Color(0.7f, 0.8f, 1f)), (new Vector3(30, 20, 0), 0.6f, Color.white) })
            {
                Light l = Neu("Licht").AddComponent<Light>(); l.type = LightType.Directional; l.intensity = s * hell; l.color = f; l.transform.eulerAngles = w;
            }
        }
        public GameObject Neu(string n) { var g = new GameObject(n); SceneManager.MoveGameObjectToScene(g, szene); return g; }
        public GameObject Figur(GameObject vorlage, AnimationClip clip, float zeit)
        {
            var g = (GameObject)PrefabUtility.InstantiatePrefab(vorlage, szene);
            Animator a = g.GetComponentInChildren<Animator>(); a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            AnimationPlayableUtilities.PlayClip(a, clip, out PlayableGraph pg).SetApplyFootIK(clip.name != "Jog"); // dort fehlen die Fusspunkte
            pg.SetTimeUpdateMode(DirectorUpdateMode.Manual); pg.GetRootPlayable(0).SetTime(zeit); pg.Evaluate(0f); graphen.Add(pg);
            foreach (var r in g.GetComponentsInChildren<SkinnedMeshRenderer>()) { r.updateWhenOffscreen = true; r.forceMatrixRecalculationPerRender = true; }
            return g;
        }
        public Texture2D Foto(int b, int h)
        {
            var rt = new RenderTexture(b, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 8 };
            kamera.targetTexture = rt; kamera.aspect = (float)b / h; kamera.Render();
            RenderTexture.active = rt; var t = new Texture2D(b, h, TextureFormat.RGBA32, false); t.ReadPixels(new Rect(0, 0, b, h), 0, 0); t.Apply();
            RenderTexture.active = null; kamera.targetTexture = null; rt.Release(); return t;
        }
        public void Dispose() { foreach (var g in graphen) g.Destroy(); EditorSceneManager.ClosePreviewScene(szene); }
    }

    private static void Uebersicht()
    {
        using (var b = new Buehne())
        {
            string[] f = Figuren;
            for (int i = 0; i < f.Length; i++)
            {
                GameObject g = b.Figur(Lade<GameObject>(f[i]), Clip("Idle"), 0.5f);
                Transform kopf = g.GetComponentInChildren<Animator>().GetBoneTransform(HumanBodyBones.Head);
                Schreibe($"{i} {Path.GetFileName(f[i])}: Kopfhoehe {kopf.position.y:F2}, Fuss {g.GetComponentInChildren<Animator>().GetBoneTransform(HumanBodyBones.LeftFoot).position.y:F2}, Skalierung {g.transform.localScale}");
                g.transform.position = new Vector3((i % 7 - 3) * 1.15f, i < 7 ? 2.2f : 0f, 0f); g.transform.eulerAngles = new Vector3(0, 0, 0);
            }
            b.kamera.transform.position = new Vector3(0f, 2.05f, 10.2f); b.kamera.transform.eulerAngles = new Vector3(0, 180, 0);
            File.WriteAllBytes("Logs/Testbilder/C_Figuren.png", b.Foto(1960, 1100).EncodeToPNG());
        }
        using (var b = new Buehne())
        {
            string[] n = { "Idle", "Catwalk", "Fast Run", "Injured Walking", "Ninja Idle", "Sneak Walk", "Texting And Walking", "Belly Dance", "Locking Hip Hop Dance", "Snake Hip Hop Dance", "Thriller Part 2", "Dying Backwards" };
            for (int i = 0; i < n.Length; i++)
            {
                AnimationClip c = Clip(n[i]);
                GameObject g = b.Figur(Lade<GameObject>(Ordner + "Ch02_nonPBR.fbx"), c, c.length * (n[i].StartsWith("Dying") ? 0.98f : 0.4f));
                g.transform.position = new Vector3((i % 6 - 2.5f) * 1.4f, i < 6 ? 2.2f : 0f, 0f); g.transform.eulerAngles = new Vector3(0, 30, 0);
            }
            b.kamera.transform.position = new Vector3(0f, 2.05f, 10.2f); b.kamera.transform.eulerAngles = new Vector3(0, 180, 0);
            File.WriteAllBytes("Logs/Testbilder/C_Animationen.png", b.Foto(1960, 1100).EncodeToPNG());
        }
    }
}
#endif
