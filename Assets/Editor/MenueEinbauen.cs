#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Baut die Menues nach dem Figma-Design: Szene MainMenu, Ladebildschirm, Pausemenue und die Lobby in Level1.
/// Alle Zahlen sind Figma-Pixel (x, y, Breite, Hoehe). Nochmal ausfuehren setzt das Layout auf diesen Stand zurueck.
/// </summary>
public static class MenueEinbauen
{
    private const string Bilder = "Assets/UI/";
    private const string MenueSzene = "Assets/Scenes/MainMenu.unity";
    private const string SpielSzene = "Assets/Scenes/Level1.unity";
    private const string Protokoll = "Logs/MenueEinbauen.txt";

    private static readonly Color Schwarz50 = new Color(0f, 0f, 0f, 0.5f);
    private static readonly Color Rot = Hex("#c50c0c"), Gruen = Hex("#2ba200"), Orange = Hex("#e68600"), Grau = Hex("#5b5b5b");

    private static Font irish, arial;
    private static Vector2 mass;
    private static StringBuilder log;

    private static Color Hex(string h) { ColorUtility.TryParseHtmlString(h, out Color c); return c; }
    private static void Schreibe(string s) { log.AppendLine(s); File.WriteAllText(Protokoll, log.ToString()); }

    [MenuItem("Tools/Game/Menues einbauen")]
    private static void Einbauen()
    {
        log = new StringBuilder();
        Schreibe("Start " + DateTime.Now);
        try
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Schreibe("ABBRUCH: Play Mode laeuft."); return; }
            AssetDatabase.Refresh();
            BilderEinstellen();
            var musik = (AudioImporter)AssetImporter.GetAtPath("Assets/Music/Menu/MainMenu.ogg");
            AudioImporterSampleSettings klang = musik.defaultSampleSettings;
            if (klang.loadType != AudioClipLoadType.Streaming) { klang.loadType = AudioClipLoadType.Streaming; klang.quality = 0.6f; musik.defaultSampleSettings = klang; musik.SaveAndReimport(); }
            irish = AssetDatabase.LoadAssetAtPath<Font>(Bilder + "IrishGrover-Regular.ttf");
            arial = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (irish == null) { Schreibe("ABBRUCH: Schrift fehlt."); return; }

            EditorSceneManager.SaveOpenScenes();
            Scene spiel = EditorSceneManager.OpenScene(SpielSzene, OpenSceneMode.Single);
            Scene menue = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            GameFlowBauen(menue, spiel);
            HauptmenueBauen(menue);
            EditorSceneManager.SaveScene(menue, MenueSzene);
            LobbyBauen(spiel);
            Schreibe("Level1 gespeichert: " + EditorSceneManager.SaveScene(spiel));
            EditorSceneManager.CloseScene(menue, true);

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(MenueSzene, true), new EditorBuildSettingsScene(SpielSzene, true) };
            if (File.Exists("Assets/Scripts/NetworkStartUI.cs")) AssetDatabase.MoveAssetToTrash("Assets/Scripts/NetworkStartUI.cs");
            AssetDatabase.SaveAssets();
            EditorSceneManager.OpenScene(MenueSzene, OpenSceneMode.Single);
            Schreibe("FERTIG");
        }
        catch (Exception e) { Schreibe("FEHLER: " + e); }
    }

    private static void BilderEinstellen()
    {
        foreach (string pfad in Directory.GetFiles(Bilder, "*.png").Concat(Directory.GetFiles(Bilder + "Wheel", "*.png")).Select(p => p.Replace('\\', '/')))
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(pfad);
            if (imp.textureType == TextureImporterType.Sprite && imp.mipmapEnabled) continue;
            imp.textureType = TextureImporterType.Sprite;
            imp.spriteImportMode = SpriteImportMode.Single;
            imp.alphaIsTransparency = true;
            imp.mipmapEnabled = true; // Grafiken liegen vierfach vor und werden verkleinert gezeigt
            imp.textureCompression = TextureImporterCompression.CompressedHQ;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.SaveAndReimport();
        }
    }

    // ---------------------------------------------------------------- Bausteine

    private static readonly Vector2 Mitte = new Vector2(0.5f, 0.5f), Rechts = new Vector2(1f, 0.5f), LinksUnten = Vector2.zero, RechtsUnten = new Vector2(1f, 0f);

    private static Sprite Bild(string name) => AssetDatabase.LoadAssetAtPath<Sprite>(Bilder + name + ".png");

    private static RectTransform Leinwand(string name, Transform eltern, Vector2 figma, int ebene, out GameObject go)
    {
        mass = figma;
        go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)) { layer = 5 };
        if (eltern != null) go.transform.SetParent(eltern, false);
        Canvas c = go.GetComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        c.sortingOrder = ebene;
        CanvasScaler s = go.GetComponent<CanvasScaler>();
        s.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        s.referenceResolution = figma;
        s.matchWidthOrHeight = 1f; // Hoehe zaehlt, in der Breite ruecken die Raender mit
        return (RectTransform)go.transform;
    }

    private static RectTransform Kasten(string name, Transform eltern)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
        go.transform.SetParent(eltern, false);
        return (RectTransform)go.transform;
    }

    private static RectTransform Fuellen(RectTransform r, float rand = 0f)
    {
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = Vector2.one * rand; r.offsetMax = Vector2.one * -rand;
        return r;
    }

    /// <summary>Setzt ein Element an seine Figma-Position. Der Eltern-Kasten muss die ganze Leinwand fuellen.</summary>
    private static RectTransform Setze(RectTransform r, float x, float y, float b, float h, Vector2 anker)
    {
        r.anchorMin = r.anchorMax = anker;
        r.pivot = Mitte;
        r.sizeDelta = new Vector2(b, h);
        r.anchoredPosition = new Vector2(x + b * 0.5f - anker.x * mass.x, (1f - anker.y) * mass.y - (y + h * 0.5f));
        return r;
    }

    /// <summary>Position innerhalb eines Kastens, von dessen linker oberer Ecke aus.</summary>
    private static RectTransform Innen(RectTransform r, float x, float y, float b, float h)
    {
        r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
        r.pivot = Mitte;
        r.sizeDelta = new Vector2(b, h);
        r.anchoredPosition = new Vector2(x + b * 0.5f, -(y + h * 0.5f));
        return r;
    }

    private static Image Flaeche(string name, Transform eltern, Color farbe, string bild = null, bool klickbar = false)
    {
        Image i = Kasten(name, eltern).gameObject.AddComponent<Image>();
        i.sprite = bild != null ? Bild(bild) : null;
        i.color = farbe;
        i.raycastTarget = klickbar;
        return i;
    }

    private static Text Schrift(string name, Transform eltern, string text, int groesse, Color farbe, TextAnchor lage = TextAnchor.MiddleCenter, Font font = null)
    {
        Text t = Kasten(name, eltern).gameObject.AddComponent<Text>();
        t.font = font != null ? font : irish;
        t.text = text;
        t.fontSize = groesse;
        t.color = farbe;
        t.alignment = lage;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        t.supportRichText = false;
        return t;
    }

    private static Button Klick(Image flaeche)
    {
        flaeche.color = Color.white;
        flaeche.raycastTarget = true;
        Button k = flaeche.gameObject.AddComponent<Button>();
        k.targetGraphic = flaeche;
        k.colors = new ColorBlock
        {
            normalColor = Color.black, selectedColor = Color.black, disabledColor = Color.black,
            highlightedColor = Hex("#3a1010"), pressedColor = Rot, colorMultiplier = 1f, fadeDuration = 0.08f
        };
        k.navigation = new Navigation { mode = Navigation.Mode.None };
        return k;
    }

    /// <summary>Schwarzer Knopf mit weissem 1-px-Rand wie CREATE ROOM.</summary>
    private static Button Knopf(string name, Transform eltern, string text, int groesse, out RectTransform aussen)
    {
        Image rand = Flaeche(name, eltern, Color.white);
        aussen = rand.rectTransform;
        Image innen = Flaeche("Box", aussen, Color.white);
        Fuellen(innen.rectTransform, 1.5f);
        Button k = Klick(innen);
        Fuellen(Schrift("Text", innen.transform, text, groesse, Color.white).rectTransform);
        return k;
    }

    private static InputField Feld(string name, RectTransform flaeche, string hinweis, int groesse, Color hinweisFarbe, TextAnchor lage, int zeichen)
    {
        Image treffer = flaeche.GetComponent<Image>();
        treffer.raycastTarget = true;
        flaeche.name = name;
        Text inhalt = Schrift("Text", flaeche, "", groesse, Color.white, lage, arial);
        Text platz = Schrift("Placeholder", flaeche, hinweis, groesse, hinweisFarbe, lage, arial);
        foreach (Text t in new[] { inhalt, platz })
        {
            Fuellen(t.rectTransform);
            t.rectTransform.offsetMin = new Vector2(8f, 0f); t.rectTransform.offsetMax = new Vector2(-8f, 0f);
            t.verticalOverflow = VerticalWrapMode.Truncate;
        }
        inhalt.horizontalOverflow = HorizontalWrapMode.Wrap;
        InputField f = flaeche.gameObject.AddComponent<InputField>();
        f.targetGraphic = treffer;
        f.transition = Selectable.Transition.None;
        f.textComponent = inhalt;
        f.placeholder = platz;
        f.characterLimit = zeichen;
        f.lineType = InputField.LineType.SingleLine;
        f.customCaretColor = true; f.caretColor = Color.white; f.caretWidth = 2;
        f.selectionColor = new Color(0.77f, 0.05f, 0.05f, 0.6f);
        f.navigation = new Navigation { mode = Navigation.Mode.None };
        return f;
    }

    private static void Trage(Component ziel, params (string, object)[] werte)
    {
        var so = new SerializedObject(ziel);
        foreach ((string feld, object wert) in werte)
        {
            SerializedProperty p = so.FindProperty(feld);
            if (p == null) { Schreibe($"FEHLT: {ziel.GetType().Name}.{feld}"); continue; }
            if (wert is UnityEngine.Object o) p.objectReferenceValue = o;
            else if (wert is Array a)
            {
                p.arraySize = a.Length;
                for (int i = 0; i < a.Length; i++)
                    if (a.GetValue(i) is Color c) p.GetArrayElementAtIndex(i).colorValue = c;
                    else p.GetArrayElementAtIndex(i).objectReferenceValue = (UnityEngine.Object)a.GetValue(i);
            }
        }
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // ---------------------------------------------------------------- GameFlow: Ladebildschirm und Menue, bleibt in allen Szenen

    private static void GameFlowBauen(Scene menue, Scene spiel)
    {
        SceneManager.SetActiveScene(menue);
        var go = new GameObject("GameFlow");
        SceneManager.MoveGameObjectToScene(go, menue);

        // Einstellungen der bisherigen Objekte in Level1 uebernehmen
        T Hole<T>() where T : Component => spiel.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<T>(true)).FirstOrDefault();
        DisplaySettings anzeige = go.AddComponent<DisplaySettings>();
        RelayManager relay = go.AddComponent<RelayManager>();
        if (Hole<DisplaySettings>() != null) EditorUtility.CopySerialized(Hole<DisplaySettings>(), anzeige);
        else UebernehmeAusMenue(anzeige);
        if (Hole<RelayManager>() != null) EditorUtility.CopySerialized(Hole<RelayManager>(), relay);

        var ereignisse = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        ereignisse.transform.SetParent(go.transform);

        // LOADING, 1671 x 1024
        RectTransform laden = Leinwand("Loading", go.transform, new Vector2(1671, 1024), 100, out GameObject ladenGo);
        CanvasGroup gruppe = ladenGo.AddComponent<CanvasGroup>();
        Image schwarz = Flaeche("Background", laden, Color.black, null, true);
        Fuellen(schwarz.rectTransform);
        Setze(Schrift("Title", laden, "YOU VS AI", 128, Color.white).rectTransform, 539, 410, 593, 155, Mitte);
        Setze(Schrift("Subtitle", laden, "who is truly authentic?", 40, Color.white).rectTransform, 630, 565, 411, 48, Mitte);
        RectTransform rad = Setze(Flaeche("Spinner", laden, Color.white, "Spinner").rectTransform, 790, 688, 90, 90, Mitte);
        Text status = Schrift("Status", laden, "", 20, new Color(1f, 1f, 1f, 0.55f));
        Setze(status.rectTransform, 635, 800, 401, 24, Mitte);

        GameFlow ablauf = go.AddComponent<GameFlow>();
        Trage(ablauf, ("loadingScreen", gruppe), ("spinner", rad), ("loadingStatus", status));
        PausemenueBauen(go);

        // Laeuft immer hinter allen anderen Kameras, sonst meldet Unity beim Laden "No cameras rendering"
        Camera reserve = new GameObject("FallbackCamera").AddComponent<Camera>();
        reserve.transform.SetParent(go.transform);
        reserve.depth = -100f; reserve.clearFlags = CameraClearFlags.SolidColor; reserve.backgroundColor = Color.black; reserve.cullingMask = 0;
        reserve.renderingPath = RenderingPath.Forward; reserve.allowHDR = reserve.allowMSAA = false;
    }

    private static void UebernehmeAusMenue(DisplaySettings ziel)
    {
        // Beim zweiten Durchlauf liegen die Einstellungen schon in der Szene MainMenu
        if (!File.Exists(MenueSzene)) return;
        Scene alt = EditorSceneManager.OpenScene(MenueSzene, OpenSceneMode.Additive);
        DisplaySettings d = alt.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<DisplaySettings>(true)).FirstOrDefault();
        if (d != null) EditorUtility.CopySerialized(d, ziel);
        EditorSceneManager.CloseScene(alt, true);
    }

    private static void PausemenueBauen(GameObject go)
    {
        RectTransform wand = Leinwand("Menu", go.transform, new Vector2(1440, 1024), 50, out _);
        RectTransform feld = Fuellen(Kasten("Panel", wand));
        Image sperre = feld.gameObject.AddComponent<Image>();
        sperre.color = new Color(0f, 0f, 0f, 0.35f);
        Image kasten = Flaeche("Box", feld, Schwarz50, null, true);
        Setze(kasten.rectTransform, 435, 198, 577, 580, Mitte);
        Transform k = kasten.transform;
        Text titel = Schrift("Title", k, "MENU", 20, Color.white);
        Innen(titel.rectTransform, 188, 23, 201, 24);

        // Startseite
        RectTransform start = Innen(Kasten("MainPage", k), 0, 70, 577, 490);
        VerticalLayoutGroup spalte = start.gameObject.AddComponent<VerticalLayoutGroup>();
        spalte.childAlignment = TextAnchor.MiddleCenter; spalte.spacing = 22f;
        spalte.childControlHeight = spalte.childControlWidth = spalte.childForceExpandHeight = spalte.childForceExpandWidth = false;
        Button MenueKnopf(string name, string text) { Button b = Knopf(name, start, text, 20, out RectTransform r); r.sizeDelta = new Vector2(240f, 52f); return b; }
        Button weiter = MenueKnopf("Resume", "RESUME"), einstellungen = MenueKnopf("Settings", "SETTINGS"), lobby = MenueKnopf("BackToLobby", "END MATCH (TEST)"),
            raus = MenueKnopf("LeaveRoom", "LEAVE ROOM"), ende = MenueKnopf("Quit", "QUIT GAME");

        // Einstellungen
        RectTransform seite = Innen(Kasten("SettingsPage", k), 0, 0, 577, 580);
        Button Reiter(string name, string text, float x)
        {
            Image i = Flaeche(name, seite, Color.white);
            Innen(i.rectTransform, x, 66, 150, 34);
            Button b = Klick(i);
            ColorBlock c = b.colors; c.normalColor = c.selectedColor = c.disabledColor = Color.clear; b.colors = c;
            Fuellen(Schrift("Text", i.transform, text, 20, Color.white).rectTransform);
            return b;
        }
        Button reiterAnzeige = Reiter("DisplayTab", "DISPLAY", 58), reiterSteuerung = Reiter("ControlsTab", "CONTROLS", 213), reiterTasten = Reiter("KeysTab", "KEYS", 368);
        RectTransform anzeige = Innen(Kasten("DisplayPage", seite), 48, 122, 481, 340), steuerung = Innen(Kasten("ControlsPage", seite), 48, 122, 481, 340);
        Button zurueck = Knopf("Back", seite, "BACK", 20, out RectTransform zr);
        Innen(zr, 194, 500, 189, 49);

        Slider lautstaerke = Regler(anzeige, 0, "volume", 0f, 1f, false);
        Toggle vsync = Schalter(anzeige, 1, "vsync");
        Slider fps = Regler(anzeige, 2, "fps limit", 30f, 240f, true);
        Toggle fpsZeigen = Schalter(anzeige, 3, "show fps");
        Toggle modern = Schalter(anzeige, 4, "modern inventory");
        Slider maus = Regler(steuerung, 0, "mouse sensitivity", 0.2f, 10f, false);
        Slider sicht = Regler(steuerung, 1, "field of view", 55f, 110f, true);
        Toggle umkehren = Schalter(steuerung, 2, "invert y-axis");
        Toggle wackeln = Schalter(steuerung, 3, "view bobbing");
        Slider staerke = Regler(steuerung, 4, "bobbing strength", 0f, 1.5f, false);
        Toggle neigen = Schalter(steuerung, 5, "strafe tilt");
        Toggle rennen = Schalter(steuerung, 6, "sprint: tap instead of hold");

        // Tasten, zwei Spalten in der Reihenfolge von GameKey
        RectTransform tasten = Innen(Kasten("KeysPage", seite), 48, 116, 481, 370);
        string[] texte = { "forward", "back", "left", "right", "sprint", "crouch", "interact", "bag", "move item", "flashlight", "change battery", "chat", "dance moves", "camera", "sounds", "jump", "hologram: home" };
        var tastenKnoepfe = new Button[texte.Length];
        for (int i = 0; i < texte.Length; i++)
        {
            float x = i < 9 ? 0 : 250, y = (i < 9 ? i : i - 9) * 32;
            Innen(Schrift(texte[i], tasten, texte[i], 18, Color.white, TextAnchor.MiddleLeft).rectTransform, x, y, 140, 28);
            tastenKnoepfe[i] = Knopf("Key " + texte[i], tasten, "", 18, out RectTransform tr);
            Innen(tr, x + 143, y, 88, 28);
        }
        Innen(Schrift("Fixed", tasten, "always: [esc] menu   [1-8] quick slots   [right mouse] look in the lobby", 14, new Color(1f, 1f, 1f, 0.5f)).rectTransform, 0, 294, 481, 20);
        Button zuruecksetzen = Knopf("ResetKeys", tasten, "RESET KEYS", 15, out RectTransform zs);
        Innen(zs, 160, 324, 161, 36);

        PauseMenuUI ui = go.AddComponent<PauseMenuUI>();
        Trage(ui, ("panel", feld.gameObject), ("title", titel), ("mainPage", start.gameObject), ("resumeButton", weiter), ("settingsButton", einstellungen), ("toLobbyButton", lobby),
            ("leaveButton", raus), ("quitButton", ende), ("settingsPage", seite.gameObject), ("displayTab", reiterAnzeige), ("controlsTab", reiterSteuerung),
            ("displayPage", anzeige.gameObject), ("controlsPage", steuerung.gameObject), ("keysTab", reiterTasten), ("keysPage", tasten.gameObject), ("keyButtons", tastenKnoepfe), ("resetKeysButton", zuruecksetzen), ("backButton", zurueck), ("volume", lautstaerke), ("vsync", vsync), ("fpsLimit", fps),
            ("showFps", fpsZeigen), ("modernInventory", modern), ("sensitivity", maus), ("fieldOfView", sicht), ("invertY", umkehren), ("viewBobbing", wackeln),
            ("bobIntensity", staerke), ("strafeTilt", neigen), ("toggleSprint", rennen));
        seite.gameObject.SetActive(false);
        feld.gameObject.SetActive(false);
    }

    private static RectTransform Zeile(RectTransform seite, int nr, string text)
    {
        RectTransform z = Innen(Kasten(text, seite), 0, nr * 48, 481, 40);
        Innen(Schrift("Label", z, text, 20, Color.white, TextAnchor.MiddleLeft).rectTransform, 0, 0, 230, 40);
        return z;
    }

    private static Slider Regler(RectTransform seite, int nr, string text, float von, float bis, bool ganz)
    {
        RectTransform z = Zeile(seite, nr, text);
        Innen(Schrift("Value", z, "", 20, Color.white, TextAnchor.MiddleRight).rectTransform, 421, 0, 60, 40);
        RectTransform s = Innen(Kasten("Slider", z), 236, 0, 170, 40);
        Image treffer = s.gameObject.AddComponent<Image>();
        treffer.color = Color.clear;
        RectTransform Linie(string name, Color f, Transform eltern)
        {
            RectTransform l = Flaeche(name, eltern, f).rectTransform;
            l.anchorMin = new Vector2(0f, 0.5f); l.anchorMax = new Vector2(1f, 0.5f); l.sizeDelta = new Vector2(0f, 4f);
            return l;
        }
        Linie("Track", new Color(1f, 1f, 1f, 0.25f), s);
        RectTransform streifen = Kasten("FillArea", s);
        streifen.anchorMin = new Vector2(0f, 0.5f); streifen.anchorMax = new Vector2(1f, 0.5f); streifen.sizeDelta = new Vector2(0f, 4f);
        RectTransform voll = Fuellen(Flaeche("Fill", streifen, Rot).rectTransform);
        RectTransform weg = Fuellen(Kasten("HandleArea", s));
        Image griff = Flaeche("Handle", weg, Color.white, null, true);
        griff.rectTransform.sizeDelta = new Vector2(10f, -18f);
        Slider r = s.gameObject.AddComponent<Slider>();
        r.fillRect = voll; r.handleRect = griff.rectTransform; r.targetGraphic = griff;
        r.minValue = von; r.maxValue = bis; r.wholeNumbers = ganz;
        r.navigation = new Navigation { mode = Navigation.Mode.None };
        return r;
    }

    private static Toggle Schalter(RectTransform seite, int nr, string text)
    {
        RectTransform z = Zeile(seite, nr, text);
        Image rand = Flaeche("Border", z, Color.white, null, true);
        Innen(rand.rectTransform, 453, 6, 28, 28);
        Image innen = Flaeche("Box", rand.transform, Color.white);
        Fuellen(innen.rectTransform, 1.5f);
        Image haken = Flaeche("Check", innen.transform, Gruen, "Check");
        haken.rectTransform.sizeDelta = new Vector2(16f, 18f);
        Toggle t = rand.gameObject.AddComponent<Toggle>();
        t.targetGraphic = innen; t.graphic = haken;
        t.colors = new ColorBlock { normalColor = Color.black, selectedColor = Color.black, disabledColor = Color.black, highlightedColor = Hex("#3a1010"), pressedColor = Rot, colorMultiplier = 1f, fadeDuration = 0.08f };
        t.navigation = new Navigation { mode = Navigation.Mode.None };
        return t;
    }

    // ---------------------------------------------------------------- MAIN MENU, 1671 x 1024

    private static void HauptmenueBauen(Scene szene)
    {
        var kamera = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener)) { tag = "MainCamera" };
        Camera c = kamera.GetComponent<Camera>();
        c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = Color.black; c.cullingMask = 0;

        AudioClip lied = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Music/Menu/MainMenu.ogg");
        AudioSource ton = new GameObject("Music").AddComponent<AudioSource>();
        ton.clip = lied; ton.loop = true; ton.playOnAwake = true; ton.spatialBlend = 0f; ton.volume = 0.7f;

        RectTransform w = Leinwand("MainMenu", null, new Vector2(1671, 1024), 0, out GameObject go);
        Image bild = Flaeche("Background", w, Color.white, "MainMenuBackground");
        AspectRatioFitter f = bild.gameObject.AddComponent<AspectRatioFitter>();
        f.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent; f.aspectRatio = 1672f / 941f;
        const string stoffPfad = Bilder + "MenuGlitch.mat";
        Material stoff = AssetDatabase.LoadAssetAtPath<Material>(stoffPfad);
        if (stoff == null)
        {
            stoff = new Material(AssetDatabase.LoadAssetAtPath<Shader>(Bilder + "MenuGlitch.shader"));
            AssetDatabase.CreateAsset(stoff, stoffPfad);
        }
        bild.material = stoff;
        w = Fuellen(Kasten("Content", w));
        CanvasGroup inhalt = w.gameObject.AddComponent<CanvasGroup>();

        Text rot = Schrift("TitleRed", w, "YOU VS AI", 64, Hex("#d3302f")), blau = Schrift("TitleBlue", w, "YOU VS AI", 64, Hex("#3fb4d8"));
        Setze(rot.rectTransform, 687, 207, 297, 77, Mitte);
        Setze(blau.rectTransform, 687, 207, 297, 77, Mitte);
        RectTransform titel = Setze(Schrift("Title", w, "YOU VS AI", 64, Color.white).rectTransform, 687, 207, 297, 77, Mitte);
        AudioSource knistern = go.AddComponent<AudioSource>();
        knistern.playOnAwake = false; knistern.spatialBlend = 0f;
        MenuGlitch stoerung = go.AddComponent<MenuGlitch>();
        Trage(stoerung, ("background", bild), ("title", titel), ("redCopy", rot), ("blueCopy", blau), ("source", knistern),
            ("sounds", Enumerable.Range(1, 4).Select(i => AssetDatabase.LoadAssetAtPath<AudioClip>($"Assets/Music/Menu/Glitch{i}.wav")).ToArray()));
        Setze(Schrift("Subtitle", w, "who is truly authentic?", 32, Color.white).rectTransform, 675, 281, 329, 39, Mitte);
        Setze(Schrift("NameLabel", w, "NAME:", 20, Color.white).rectTransform, 799, 412, 73, 17, Mitte);

        Color hauch = new Color(1f, 1f, 1f, 0.1f);
        Image nameFlaeche = Flaeche("Name", w, hauch);
        Setze(nameFlaeche.rectTransform, 683, 444, 304, 38, Mitte);
        Fuellen(Flaeche("Border", nameFlaeche.transform, Color.white, "InputFrameName").rectTransform);
        InputField name = Feld("NameField", nameFlaeche.rectTransform, "type here your name", 15, Hex("#8a8a8a"), TextAnchor.MiddleCenter, 14);

        Setze(Flaeche("Panel", w, hauch).rectTransform, 637, 557, 397, 310, Mitte);
        Button neu = Knopf("CreateRoom", w, "CREATE ROOM", 15, out RectTransform nr);
        Setze(nr, 741, 582, 189, 49, Mitte);
        Setze(Schrift("Or", w, "OR", 15, Color.white).rectTransform, 764, 668, 141, 17, Mitte);
        Image codeFlaeche = Flaeche("Code", w, Color.clear);
        Setze(codeFlaeche.rectTransform, 704, 712, 263, 38, Mitte);
        Fuellen(Flaeche("Border", codeFlaeche.transform, Color.white, "InputFrameCode").rectTransform);
        InputField code = Feld("CodeField", codeFlaeche.rectTransform, "enter the code", 15, Hex("#8a8a8a"), TextAnchor.MiddleCenter, 15);
        Button rein = Knopf("JoinRoom", w, "JOIN ROOM", 15, out RectTransform rr);
        Setze(rr, 741, 777, 189, 49, Mitte);

        Text meldung = Schrift("Message", w, "", 20, Hex("#e03a3a"));
        Setze(meldung.rectTransform, 535, 886, 601, 28, Mitte);
        Setze(Schrift("Hint", w, "[esc] menu", 20, Color.white, TextAnchor.MiddleRight).rectTransform, 1421, 975, 200, 24, RechtsUnten);

        MainMenuUI ui = go.AddComponent<MainMenuUI>();
        Trage(ui, ("content", inhalt), ("nameField", name), ("codeField", code), ("createButton", neu), ("joinButton", rein), ("messageText", meldung));
        Schreibe("Hauptmenue gebaut, Musik: " + (lied != null ? lied.name : "keine"));
    }

    // ---------------------------------------------------------------- Lobby in Level1, 1440 x 1024

    private static void LobbyBauen(Scene szene)
    {
        SceneManager.SetActiveScene(szene);
        foreach (GameObject alt in szene.GetRootGameObjects())
        {
            if (alt.name == "LobbyUI" || alt.name == "NetworkStartUI" || alt.name == "GameManager") { Schreibe("Entfernt aus Level1: " + alt.name); UnityEngine.Object.DestroyImmediate(alt); }
            else if (alt.name == "NetworkManager" && alt.GetComponent<RelayManager>() != null) { UnityEngine.Object.DestroyImmediate(alt.GetComponent<RelayManager>()); Schreibe("RelayManager liegt jetzt auf GameFlow"); }
        }

        MatchManager match = szene.GetRootGameObjects().Select(g => g.GetComponent<MatchManager>()).First(m => m != null);
        LobbyManager lobby = match.GetComponent<LobbyManager>();
        if (lobby == null) lobby = match.gameObject.AddComponent<LobbyManager>();
        if (lobby.characters.Length == 0) Schreibe("Noch keine Figuren: Tools > Game > Charaktere 2 einbauen");
        EditorUtility.SetDirty(lobby);

        RectTransform wand = Leinwand("LobbyUI", null, new Vector2(1440, 1024), 10, out GameObject go);
        RectTransform alles = Fuellen(Kasten("Root", wand));
        RectTransform w = Fuellen(Kasten("LobbyOnly", alles));

        // Karten, zwei Spalten mit je sechs
        var karten = new List<LobbyUI.Card>();
        for (int i = 0; i < 12; i++)
        {
            float x = i % 2 == 0 ? 1047 : 1216, y = 36 + i / 2 * 154;
            Image kasten = Flaeche($"Card {i + 1}", w, Color.white);
            Setze(kasten.rectTransform, x, y, 120, 120, Rechts);
            var k = new LobbyUI.Card { button = Klick(kasten) };
            Transform e = kasten.transform;
            k.portrait = Flaeche("Portrait", e, Rot);
            Innen(k.portrait.rectTransform, 9, 9, 102, 102);
            k.portrait.preserveAspect = true;
            k.frame = Flaeche("Frame", e, Color.white, "CardFrame");
            Innen(k.frame.rectTransform, -4, -4, 128.5f, 129f);
            k.badge = Flaeche("Badge", e, Grau, "Badge");
            Innen(k.badge.rectTransform, 95, 97, 40, 40);
            k.badgeText = Schrift("Mark", k.badge.transform, "...", 32, Color.black);
            Innen(k.badgeText.rectTransform, 0, -4, 40, 40);
            k.check = Flaeche("Check", k.badge.transform, Color.black, "Check");
            Innen(k.check.rectTransform, 10, 9, 20, 22);
            k.playerName = Schrift("Name", e, "Name", 24, Color.black);
            Innen(k.playerName.rectTransform, -10, 126, 140, 29);
            k.nameOutline = k.playerName.gameObject.AddComponent<Outline>();
            k.nameOutline.effectDistance = new Vector2(1.2f, 1.2f);
            karten.Add(k);
        }

        // Raumcode, Countdown, Ready
        Image codeKasten = Flaeche("RoomCode", w, Color.white);
        Setze(codeKasten.rectTransform, 592, 52, 263, 52, new Vector2(0.5f, 1f));
        Button codeKnopf = Klick(codeKasten);
        Text code = Schrift("Text", codeKasten.transform, "ROOM CODE: 352BAH", 20, Color.white);
        Innen(code.rectTransform, 31, 14, 194, 24);
        Innen(Flaeche("Copy", codeKasten.transform, Color.white, "Copy").rectTransform, 235, 17, 13, 17);
        Text zaehler = Schrift("Countdown", w, "start game in 10sec...", 20, Color.white);
        Setze(zaehler.rectTransform, 623, 126, 193, 24, new Vector2(0.5f, 1f));
        Text info = Schrift("Info", w, "choose your character...", 24, Color.white);
        Setze(info.rectTransform, 588, 819, 267, 29, new Vector2(0.5f, 0f));
        Image bereitKasten = Flaeche("Ready", w, Color.white);
        Setze(bereitKasten.rectTransform, 620, 865, 199, 65, new Vector2(0.5f, 0f));
        Button bereit = Klick(bereitKasten);
        Image strich = Flaeche("Dashes", bereitKasten.transform, Gruen, "DashedFrame");
        Fuellen(strich.rectTransform);
        Text bereitText = Schrift("Text", bereitKasten.transform, "READY", 32, Gruen);
        Fuellen(bereitText.rectTransform);
        RectTransform nurLobby = w;
        w = alles;
        Text hinweise = Schrift("Hints", w, "", 20, Color.white, TextAnchor.MiddleRight);
        Setze(hinweise.rectTransform, 590, 975, 800, 24, RechtsUnten);
        Shadow schatten = hinweise.gameObject.AddComponent<Shadow>();
        schatten.effectColor = new Color(0f, 0f, 0f, 0.8f); schatten.effectDistance = new Vector2(1.5f, -1.5f);

        // Chat
        RectTransform chat = Setze(Kasten("Chat", w), 49, 594, 560, 227, LinksUnten);
        CanvasGroup chatGruppe = chat.gameObject.AddComponent<CanvasGroup>();
        Innen(Flaeche("Background", chat, Schwarz50, null, true).rectTransform, 0, 0, 560, 177);
        RectTransform rolle = Innen(Kasten("Scroll", chat), 0, 0, 540, 177);
        rolle.gameObject.AddComponent<RectMask2D>();
        ScrollRect scroll = rolle.gameObject.AddComponent<ScrollRect>();
        RectTransform inhalt = Kasten("Content", rolle);
        inhalt.anchorMin = Vector2.zero; inhalt.anchorMax = new Vector2(1f, 0f); inhalt.pivot = new Vector2(0.5f, 0f); inhalt.sizeDelta = Vector2.zero;
        VerticalLayoutGroup liste = inhalt.gameObject.AddComponent<VerticalLayoutGroup>();
        liste.padding = new RectOffset(19, 10, 6, 10); liste.spacing = 5f;
        liste.childControlHeight = liste.childControlWidth = liste.childForceExpandWidth = true; liste.childForceExpandHeight = false;
        inhalt.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        RectTransform zeile = Kasten("Line", inhalt);
        HorizontalLayoutGroup reihe = zeile.gameObject.AddComponent<HorizontalLayoutGroup>();
        reihe.spacing = 13f; reihe.childAlignment = TextAnchor.UpperLeft;
        reihe.childControlHeight = reihe.childControlWidth = true; reihe.childForceExpandHeight = reihe.childForceExpandWidth = false;
        Text wer = Schrift("Name", zeile, "Jan:", 20, Hex("#7d1fc4"), TextAnchor.UpperLeft);
        wer.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;
        Text was = Schrift("Message", zeile, "message", 14, Color.white, TextAnchor.MiddleLeft, arial);
        was.horizontalOverflow = HorizontalWrapMode.Wrap;
        LayoutElement wasGroesse = was.gameObject.AddComponent<LayoutElement>();
        wasGroesse.flexibleWidth = 1f; wasGroesse.minHeight = 24f;
        Innen(Flaeche("Fade", chat, Color.white, "ChatFade").rectTransform, 0, 0, 540, 61);
        Image leiste = Flaeche("Scrollbar", chat, Schwarz50, null, true);
        Innen(leiste.rectTransform, 540, 0, 20, 177);
        RectTransform bahn = Fuellen(Kasten("Area", leiste.transform), 6f);
        Image schieber = Flaeche("Handle", bahn, Hex("#d9d9d9"), null, true);
        Fuellen(schieber.rectTransform);
        Scrollbar balken = leiste.gameObject.AddComponent<Scrollbar>();
        balken.handleRect = schieber.rectTransform; balken.targetGraphic = schieber; balken.direction = Scrollbar.Direction.BottomToTop;
        balken.navigation = new Navigation { mode = Navigation.Mode.None };
        scroll.content = inhalt; scroll.viewport = rolle; scroll.horizontal = false; scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 20f;
        scroll.verticalScrollbar = balken; scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

        RectTransform eingabe = Innen(Kasten("Input", chat), 0, 177, 560, 50);
        eingabe.gameObject.AddComponent<Image>().color = Schwarz50;
        Fuellen(Flaeche("Shine", eingabe, new Color(0.96f, 0.96f, 0.96f, 0.1f)).rectTransform);
        RectTransform schreiben = Innen(Kasten("Row", eingabe), 19, 5, 430, 40);
        HorizontalLayoutGroup sr = schreiben.gameObject.AddComponent<HorizontalLayoutGroup>();
        sr.spacing = 4f; sr.childAlignment = TextAnchor.MiddleLeft; sr.childControlHeight = sr.childControlWidth = sr.childForceExpandHeight = true; sr.childForceExpandWidth = false;
        Text ich = Schrift("OwnName", schreiben, "Lena:", 20, Gruen, TextAnchor.MiddleLeft);
        Image chatFeld = Flaeche("Field", schreiben, Color.clear);
        chatFeld.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        InputField nachricht = Feld("Field", chatFeld.rectTransform, "type here to chat", 14, Hex("#9a9a9a"), TextAnchor.MiddleLeft, 120);
        Button senden = Knopf("Send", eingabe, "SEND", 20, out RectTransform sendenR);
        Innen(sendenR, 456, 4, 98, 41);

        // Tanzrad
        RectTransform rad = Setze(Kasten("DanceWheel", w), 420, 185, 600, 600, Mitte);
        Image sperre = rad.gameObject.AddComponent<Image>();
        sperre.color = Color.clear;
        const string radBilder = Bilder + "Wheel/";
        var stuecke = new Image[6]; var symbole = new Image[6]; var namen = new Text[6];
        for (int i = 0; i < 6; i++)
        {
            stuecke[i] = Flaeche($"Segment {i + 1}", rad, new Color(0.96f, 0.96f, 0.96f, 0.3f), "Wheel/Segment6");
            Fuellen(stuecke[i].rectTransform);
            stuecke[i].rectTransform.localRotation = Quaternion.Euler(0f, 0f, -60f * i);
        }
        for (int i = 0; i < 6; i++)
        {
            float w6 = i * Mathf.PI / 3f, sx = 300f + Mathf.Sin(w6) * 200f, sy = 300f - Mathf.Cos(w6) * 200f;
            symbole[i] = Flaeche($"Icon {i + 1}", rad, Color.white);
            Setze2(symbole[i], sx - 65f, sy - 82f, 130f, 130f);
            namen[i] = Schrift($"Name {i + 1}", rad, "", 22, Color.white);
            Innen(namen[i].rectTransform, sx - 90f, sy + 50f, 180f, 30f);
        }
        Sprite[] Symbole(string art) => Enumerable.Range(0, 6).Select(i => AssetDatabase.LoadAssetAtPath<Sprite>($"{radBilder}{art}{i}.png")).ToArray();
        Setze2(Flaeche("Close", rad, new Color(0.96f, 0.96f, 0.96f, 0.3f), "Circle"), 275, 275, 50, 50);
        Innen(Schrift("X", rad, "x", 32, Color.black).rectTransform, 275, 271, 50, 50);

        LobbyUI ui = go.AddComponent<LobbyUI>();
        Trage(ui, ("root", alles.gameObject), ("lobbyOnly", nurLobby.gameObject), ("hintText", hinweise), ("chatArea", chat), ("readyButton", bereit), ("readyFrame", strich), ("readyText", bereitText), ("infoText", info), ("countdownText", zaehler),
            ("codeButton", codeKnopf), ("codeText", code), ("chat", chatGruppe), ("chatInputRow", eingabe.gameObject), ("chatOwnName", ich), ("chatInput", nachricht), ("chatSend", senden),
            ("chatScroll", scroll), ("chatLine", zeile), ("wheel", rad.gameObject), ("wheelCenter", rad), ("wheelSegments", stuecke), ("wheelIcons", symbole), ("wheelNames", namen), ("danceIcons", Symbole("Dance")), ("voiceIcons", Symbole("Voice")),
            ("nameColors", new[] { Hex("#8f3fd6"), Hex("#c71fb0"), Hex("#3f8fd6"), Hex("#d6a83f"), Hex("#3fd6b4"), Hex("#d6663f"), Hex("#d63f6b"), Hex("#a9b0ba") }));
        var so = new SerializedObject(ui);
        SerializedProperty liste2 = so.FindProperty("cards");
        liste2.arraySize = karten.Count;
        for (int i = 0; i < karten.Count; i++)
        {
            SerializedProperty p = liste2.GetArrayElementAtIndex(i);
            foreach (var feld in typeof(LobbyUI.Card).GetFields())
                p.FindPropertyRelative(feld.Name).objectReferenceValue = (UnityEngine.Object)feld.GetValue(karten[i]);
        }
        so.ApplyModifiedPropertiesWithoutUndo();
        Schreibe($"Lobby gebaut: {karten.Count} Karten, {lobby.characters.Length} Charaktere");
    }

    private static void Setze2(Image i, float x, float y, float b, float h)
    {
        i.preserveAspect = true;
        Innen(i.rectTransform, x, y, b, h);
    }
}
#endif
