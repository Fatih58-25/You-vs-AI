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
/// Baut die Oberflaeche des Hauptmenues (Szene MainMenu) und der Lobby (Level1) neu auf.
/// Einstellungen, Ladebildschirm und alles andere auf GameFlow bleiben so, wie sie in der Szene stehen, nur Schrift und Farben werden angeglichen.
/// Alle Zahlen sind Pixel bei 1024 Hoehe (x, y, Breite, Hoehe).
/// </summary>
public static class MenueEinbauen
{
    private const string Bilder = "Assets/UI/";
    private const string MenueSzene = "Assets/Scenes/MainMenu.unity";
    private const string SpielSzene = "Assets/Scenes/Level1.unity";
    private const string Protokoll = "Logs/MenueEinbauen.txt";

    private static readonly Color Dunkel = new Color(0.028f, 0.028f, 0.036f, 0.86f), Feldfarbe = new Color(1f, 1f, 1f, 0.07f), Linie = new Color(1f, 1f, 1f, 0.16f), Leise = new Color(1f, 1f, 1f, 0.5f);
    private static readonly Color Rot = Hex("#b81a17"), RotHell = Hex("#d8322d"), RotDunkel = Hex("#8a1210"), Knopfgrau = Hex("#1b1b20");

    private static Font schrift, titelSchrift;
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
            schrift = AssetDatabase.LoadAssetAtPath<Font>(Bilder + "BarlowCondensed-SemiBold.ttf");
            titelSchrift = AssetDatabase.LoadAssetAtPath<Font>(Bilder + "Cinzel-Bold.ttf");
            if (schrift == null || titelSchrift == null) { Schreibe("ABBRUCH: Schrift fehlt."); return; }

            EditorSceneManager.SaveOpenScenes();
            Scene spiel = EditorSceneManager.OpenScene(SpielSzene, OpenSceneMode.Single);
            Scene menue = EditorSceneManager.OpenScene(MenueSzene, OpenSceneMode.Additive);
            SceneManager.SetActiveScene(menue);
            EinstellungenAnpassen(menue);
            HauptmenueBauen(menue);
            EditorSceneManager.SaveScene(menue);
            LobbyBauen(spiel);
            Schreibe("Level1 gespeichert: " + EditorSceneManager.SaveScene(spiel));
            EditorSceneManager.CloseScene(menue, true);

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(MenueSzene, true), new EditorBuildSettingsScene(SpielSzene, true) };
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

    private static RectTransform Leinwand(string name, Transform eltern, Vector2 groesse, int ebene, out GameObject go)
    {
        mass = groesse;
        go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)) { layer = 5 };
        if (eltern != null) go.transform.SetParent(eltern, false);
        Canvas c = go.GetComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        c.sortingOrder = ebene;
        CanvasScaler s = go.GetComponent<CanvasScaler>();
        s.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        s.referenceResolution = groesse;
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

    /// <summary>Setzt ein Element an seine Position. Der Eltern-Kasten muss die ganze Leinwand fuellen.</summary>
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
        t.font = font != null ? font : schrift;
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

    /// <summary>Flacher Knopf: Farbe normal, unter der Maus, gedrueckt.</summary>
    private static Button Klick(Image flaeche, Color normal, Color drueber)
    {
        flaeche.color = Color.white;
        flaeche.raycastTarget = true;
        Button k = flaeche.gameObject.AddComponent<Button>();
        k.targetGraphic = flaeche;
        k.colors = Farben(normal, drueber);
        k.navigation = new Navigation { mode = Navigation.Mode.None };
        return k;
    }

    private static ColorBlock Farben(Color normal, Color drueber) => new ColorBlock
    {
        normalColor = normal, selectedColor = normal, disabledColor = new Color(normal.r, normal.g, normal.b, normal.a * 0.4f),
        highlightedColor = drueber, pressedColor = RotDunkel, colorMultiplier = 1f, fadeDuration = 0.08f
    };

    private static Button Knopf(string name, Transform eltern, string text, int groesse, bool wichtig, out RectTransform r)
    {
        Image flaeche = Flaeche(name, eltern, Color.white);
        r = flaeche.rectTransform;
        Button k = Klick(flaeche, wichtig ? Rot : new Color(1f, 1f, 1f, 0.1f), wichtig ? RotHell : new Color(1f, 1f, 1f, 0.2f));
        Fuellen(Schrift("Text", r, text, groesse, Color.white).rectTransform);
        return k;
    }

    private static InputField Feld(string name, RectTransform flaeche, string hinweis, int groesse, TextAnchor lage, int zeichen)
    {
        Image treffer = flaeche.GetComponent<Image>();
        treffer.raycastTarget = true;
        flaeche.name = name;
        Text inhalt = Schrift("Text", flaeche, "", groesse, Color.white, lage);
        Text platz = Schrift("Placeholder", flaeche, hinweis, groesse, new Color(1f, 1f, 1f, 0.35f), lage);
        foreach (Text t in new[] { inhalt, platz })
        {
            Fuellen(t.rectTransform);
            t.rectTransform.offsetMin = new Vector2(16f, 0f); t.rectTransform.offsetMax = new Vector2(-16f, 0f);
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

    // ---------------------------------------------------------------- Einstellungen und Ladebildschirm: nur Schrift und Farben

    private static void EinstellungenAnpassen(Scene menue)
    {
        PauseMenuUI ui = menue.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<PauseMenuUI>(true)).First();
        var so = new SerializedObject(ui);

        // Die Kamerataste gibt es nicht mehr, die anderen ruecken nach
        SerializedProperty tasten = so.FindProperty("keyButtons");
        int weg = Enumerable.Range(0, tasten.arraySize).Where(i => tasten.GetArrayElementAtIndex(i).objectReferenceValue is Button b && b.transform.parent.name == "Key camera").DefaultIfEmpty(-1).First();
        if (weg >= 0)
        {
            Transform rand = ((Button)tasten.GetArrayElementAtIndex(weg).objectReferenceValue).transform.parent, seite = rand.parent;
            UnityEngine.Object.DestroyImmediate(seite.Find("camera").gameObject); UnityEngine.Object.DestroyImmediate(rand.gameObject);
            var bleiben = Enumerable.Range(0, tasten.arraySize).Where(i => i != weg).Select(i => tasten.GetArrayElementAtIndex(i).objectReferenceValue).ToArray();
            tasten.arraySize = bleiben.Length;
            for (int i = 0; i < bleiben.Length; i++)
            {
                tasten.GetArrayElementAtIndex(i).objectReferenceValue = bleiben[i];
                var r = (RectTransform)((Button)bleiben[i]).transform.parent;
                float x = i < 8 ? 0 : 250, y = i % 8 * 34;
                Innen(r, x + 143, y, 88, 28);
                Innen((RectTransform)seite.Find(r.name.Substring(4)), x, y, 140, 28);
            }
        }
        so.ApplyModifiedPropertiesWithoutUndo();

        foreach (Text t in ui.GetComponentsInChildren<Text>(true)) t.font = t.name == "Title" && t.transform.parent.name == "Loading" ? titelSchrift : schrift;
        Transform kasten = ui.GetComponentsInChildren<Transform>(true).First(t => t.name == "Box" && t.parent.name == "Panel");
        kasten.GetComponent<Image>().color = new Color(0.028f, 0.028f, 0.036f, 0.96f);
        foreach (Button b in ui.GetComponentsInChildren<Button>(true))
        {
            // Bisher schwarze Knoepfe mit weissem Rand
            if (b.name != "Box") continue;
            b.colors = Farben(Knopfgrau, Rot);
            if (b.transform.parent.TryGetComponent(out Image rand)) rand.color = Linie;
        }
        // Die acht Knoepfe fuer das FPS-Limit ragten rechts aus dem Fenster
        Transform fps = ui.GetComponentsInChildren<Transform>(true).First(t => t.name == "fps limit");
        foreach (Transform t in fps) if (t.name != "Label") { ((RectTransform)t).sizeDelta = new Vector2(44f, 27f); foreach (Text zahl in t.GetComponentsInChildren<Text>(true)) zahl.fontSize = 15; }
        foreach (Toggle t in ui.GetComponentsInChildren<Toggle>(true)) if (t.TryGetComponent(out Image rand)) rand.color = new Color(1f, 1f, 1f, 0.4f);
        Schreibe($"Einstellungen: {tasten.arraySize} Tasten, {Enum.GetValues(typeof(GameKey)).Length} gebraucht");
    }

    // ---------------------------------------------------------------- MAIN MENU, 1671 x 1024

    private static void HauptmenueBauen(Scene szene)
    {
        foreach (GameObject alt in szene.GetRootGameObjects()) if (alt.name == "MainMenu") UnityEngine.Object.DestroyImmediate(alt);

        RectTransform wand = Leinwand("MainMenu", null, new Vector2(1671, 1024), 0, out GameObject go);
        Image bild = Flaeche("Background", wand, Color.white, "MainMenuBackground");
        AspectRatioFitter f = bild.gameObject.AddComponent<AspectRatioFitter>();
        f.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent; f.aspectRatio = 1672f / 941f;
        bild.material = AssetDatabase.LoadAssetAtPath<Material>(Bilder + "MenuGlitch.mat");
        RectTransform w = Fuellen(Kasten("Content", wand));
        CanvasGroup inhalt = w.gameObject.AddComponent<CanvasGroup>();

        // Titel mit den versetzten Kopien fuer die Bildstoerung
        const float X = 595.5f, B = 480f;
        Text rot = Schrift("TitleRed", w, "YOU VS AI", 104, Hex("#d3302f"), TextAnchor.MiddleCenter, titelSchrift), blau = Schrift("TitleBlue", w, "YOU VS AI", 104, Hex("#3fb4d8"), TextAnchor.MiddleCenter, titelSchrift);
        Setze(rot.rectTransform, X - 100, 122, B + 200, 120, Mitte); Setze(blau.rectTransform, X - 100, 122, B + 200, 120, Mitte);
        RectTransform titel = Setze(Schrift("Title", w, "YOU VS AI", 104, Color.white, TextAnchor.MiddleCenter, titelSchrift).rectTransform, X - 100, 122, B + 200, 120, Mitte);
        Setze(Schrift("Subtitle", w, "one of you is not human", 28, Leise).rectTransform, X, 238, B, 36, Mitte);
        AudioSource knistern = go.AddComponent<AudioSource>();
        knistern.playOnAwake = false; knistern.spatialBlend = 0f;
        Trage(go.AddComponent<MenuGlitch>(), ("background", bild), ("title", titel), ("redCopy", rot), ("blueCopy", blau), ("source", knistern),
            ("sounds", Enumerable.Range(1, 4).Select(i => AssetDatabase.LoadAssetAtPath<AudioClip>($"Assets/Music/Menu/Glitch{i}.wav")).ToArray()));

        InputField Eingabe(string name, Transform eltern, string hinweis, int groesse, int zeichen, out RectTransform r)
        {
            Image flaeche = Flaeche(name, eltern, Feldfarbe);
            r = flaeche.rectTransform;
            RectTransform strich = Flaeche("Line", r, new Color(1f, 1f, 1f, 0.35f)).rectTransform;
            strich.anchorMin = Vector2.zero; strich.anchorMax = new Vector2(1f, 0f); strich.pivot = new Vector2(0.5f, 0f); strich.sizeDelta = new Vector2(0f, 2f);
            return Feld(name, r, hinweis, groesse, TextAnchor.MiddleLeft, zeichen);
        }

        Setze(Schrift("NameLabel", w, "your name", 20, Leise, TextAnchor.LowerLeft).rectTransform, X, 330, B, 26, Mitte);
        InputField name = Eingabe("NameField", w, "enter your name", 26, 14, out RectTransform nr); Setze(nr, X, 362, B, 58, Mitte);

        // Reiter
        (Button, Image) Reiter(string text, float x)
        {
            Image flaeche = Flaeche("Tab " + text, w, Color.white);
            Setze(flaeche.rectTransform, x, 462, B / 2f, 54, Mitte);
            Button k = Klick(flaeche, Color.clear, new Color(1f, 1f, 1f, 0.06f));
            Fuellen(Schrift("Text", flaeche.transform, text, 26, Color.white).rectTransform);
            Image strich = Flaeche("Line", flaeche.transform, RotHell);
            strich.rectTransform.anchorMin = Vector2.zero; strich.rectTransform.anchorMax = new Vector2(1f, 0f); strich.rectTransform.pivot = new Vector2(0.5f, 0f); strich.rectTransform.sizeDelta = new Vector2(0f, 3f);
            return (k, strich);
        }
        Setze(Flaeche("TabLine", w, Linie).rectTransform, X, 515, B, 1, Mitte);
        (Button online, Image onlineStrich) = Reiter("online", X);
        (Button lan, Image lanStrich) = Reiter("same network", X + B / 2f);

        // Online
        RectTransform seite1 = Fuellen(Kasten("OnlinePage", w));
        Button neu = Knopf("CreateRoom", seite1, "create a room", 30, true, out RectTransform kr); Setze(kr, X, 548, B, 72, Mitte);
        Setze(Schrift("CreateHint", seite1, "you get a code for your friends", 19, Leise).rectTransform, X, 626, B, 28, Mitte);
        Setze(Flaeche("LineL", seite1, Linie).rectTransform, X, 691, 130, 1, Mitte); Setze(Flaeche("LineR", seite1, Linie).rectTransform, X + B - 130, 691, 130, 1, Mitte);
        Setze(Schrift("Or", seite1, "or join your friends", 20, Leise).rectTransform, X + 130, 678, B - 260, 26, Mitte);
        InputField code = Eingabe("CodeField", seite1, "room code", 26, 15, out RectTransform cr); Setze(cr, X, 724, B - 150, 62, Mitte);
        Button rein = Knopf("JoinRoom", seite1, "join", 26, false, out RectTransform rr); Setze(rr, X + B - 140, 724, 140, 62, Mitte);

        // Gleiches Netzwerk: Liste und eigener Raum
        RectTransform seite2 = Fuellen(Kasten("LanPage", w));
        Setze(Schrift("ListLabel", seite2, "rooms in your network", 20, Leise, TextAnchor.MiddleLeft).rectTransform, X, 534, 300, 28, Mitte);
        Text sucht = Schrift("Searching", seite2, "searching...", 18, new Color(1f, 1f, 1f, 0.35f), TextAnchor.MiddleLeft);
        Setze(sucht.rectTransform, X + B - 80, 534, 80, 28, Mitte);
        Image rahmen = Flaeche("List", seite2, Feldfarbe, null, true);
        Setze(rahmen.rectTransform, X, 568, B, 214, Mitte);
        rahmen.gameObject.AddComponent<RectMask2D>();
        RectTransform liste = Kasten("Rooms", rahmen.transform);
        liste.anchorMin = new Vector2(0f, 1f); liste.anchorMax = Vector2.one; liste.pivot = new Vector2(0.5f, 1f); liste.sizeDelta = Vector2.zero;
        VerticalLayoutGroup reihen = liste.gameObject.AddComponent<VerticalLayoutGroup>();
        reihen.padding = new RectOffset(8, 8, 8, 8); reihen.spacing = 6f; reihen.childControlWidth = reihen.childControlHeight = reihen.childForceExpandWidth = true; reihen.childForceExpandHeight = false;
        liste.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        ScrollRect rollen = rahmen.gameObject.AddComponent<ScrollRect>();
        rollen.content = liste; rollen.viewport = rahmen.rectTransform; rollen.horizontal = false; rollen.movementType = ScrollRect.MovementType.Clamped; rollen.scrollSensitivity = 25f;
        Image zeile = Flaeche("Room", liste, Color.white);
        zeile.gameObject.AddComponent<LayoutElement>().preferredHeight = 52f;
        Button zeilenKnopf = Klick(zeile, new Color(1f, 1f, 1f, 0.08f), Rot);
        Text wirt = Schrift("Host", zeile.transform, "Lena", 24, Color.white, TextAnchor.MiddleLeft), zahl = Schrift("Players", zeile.transform, "1/8", 20, Leise, TextAnchor.MiddleRight);
        Fuellen(wirt.rectTransform).offsetMin = new Vector2(16f, 0f); Fuellen(zahl.rectTransform).offsetMax = new Vector2(-16f, 0f);
        Text leer = Schrift("Empty", rahmen.transform, "no room found yet\nhost one, or wait for a friend to do it", 21, Leise);
        Fuellen(leer.rectTransform);
        Button gastgeber = Knopf("HostLan", seite2, "host a room here", 28, true, out RectTransform hr); Setze(hr, X, 798, B, 66, Mitte);

        Text meldung = Schrift("Message", w, "", 22, Hex("#ff5a52"));
        Setze(meldung.rectTransform, X - 150, 878, B + 300, 32, Mitte);

        // Oben rechts nur ein Zahnrad, ohne Kasten
        Image rad = Flaeche("Settings", w, Color.white, "Gear");
        Setze(rad.rectTransform, 1589, 40, 42, 42, Vector2.one);
        Button einstellungen = Klick(rad, new Color(1f, 1f, 1f, 0.55f), Color.white);
        Setze(Schrift("Hint", w, "[esc] menu", 20, new Color(1f, 1f, 1f, 0.4f), TextAnchor.MiddleRight).rectTransform, 1421, 965, 210, 24, RechtsUnten);

        MainMenuUI ui = go.AddComponent<MainMenuUI>();
        Trage(ui, ("content", inhalt), ("nameField", name), ("settingsButton", einstellungen), ("messageText", meldung), ("onlineTab", online), ("lanTab", lan), ("onlineLine", onlineStrich), ("lanLine", lanStrich),
            ("onlinePage", seite1.gameObject), ("lanPage", seite2.gameObject), ("createButton", neu), ("codeField", code), ("joinButton", rein), ("hostLanButton", gastgeber), ("roomList", liste),
            ("roomRow.button", zeilenKnopf), ("roomRow.hostName", wirt), ("roomRow.players", zahl), ("searchingText", sucht), ("emptyHint", leer.gameObject));
        seite2.gameObject.SetActive(false);
        Schreibe("Hauptmenue gebaut");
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
        Vector2 LinksOben = new Vector2(0f, 1f), Oben = new Vector2(0.5f, 1f);

        // Rechts: Figuren und der Knopf darunter
        Image tafel = Flaeche("Characters", w, Dunkel, null, true);
        Setze(tafel.rectTransform, 962, 36, 442, 916, Rechts);
        Transform e = tafel.transform;
        Innen(Schrift("Heading", e, "choose your character", 28, Color.white, TextAnchor.MiddleLeft).rectTransform, 24, 18, 390, 40);
        var karten = new List<LobbyUI.Card>();
        for (int i = 0; i < 12; i++)
        {
            Image rahmen = Flaeche($"Card {i + 1}", e, Linie);
            Innen(rahmen.rectTransform, 24 + i % 3 * 135, 72 + i / 3 * 174, 124, 164);
            Image flaeche = Flaeche("Picture", rahmen.transform, Color.white);
            Fuellen(flaeche.rectTransform, 3f);
            var k = new LobbyUI.Card { frame = rahmen, button = Klick(flaeche, Knopfgrau, Hex("#3a3a42")) };
            ColorBlock c = k.button.colors; c.disabledColor = Knopfgrau; k.button.colors = c;
            k.portrait = Flaeche("Portrait", flaeche.transform, Color.white);
            Innen(k.portrait.rectTransform, 0, 0, 118, 124); k.portrait.preserveAspect = true;
            k.strip = Flaeche("Strip", flaeche.transform, new Color(0f, 0f, 0f, 0.7f));
            Innen(k.strip.rectTransform, 0, 124, 118, 34);
            k.playerName = Schrift("Name", k.strip.transform, "name", 19, Color.white);
            Fuellen(k.playerName.rectTransform); k.playerName.resizeTextForBestFit = true; k.playerName.resizeTextMinSize = 12; k.playerName.resizeTextMaxSize = 19; k.playerName.horizontalOverflow = HorizontalWrapMode.Wrap; k.playerName.verticalOverflow = VerticalWrapMode.Truncate;
            k.check = Flaeche("Check", flaeche.transform, Hex("#7fe06c"), "Check");
            Innen(k.check.rectTransform, 88, 8, 22, 24);
            karten.Add(k);
        }
        Image bereitKasten = Flaeche("Ready", e, Color.white, null, true);
        Innen(bereitKasten.rectTransform, 24, 782, 394, 74);
        Image bereitGlanz = Flaeche("Hover", bereitKasten.transform, Color.white);
        Fuellen(bereitGlanz.rectTransform);
        Button bereit = Klick(bereitGlanz, Color.clear, new Color(1f, 1f, 1f, 0.12f));
        Text bereitText = Schrift("Text", bereitKasten.transform, "ready up", 34, Color.white);
        Fuellen(bereitText.rectTransform);
        Text info = Schrift("Info", e, "", 19, Leise);
        Innen(info.rectTransform, 24, 866, 394, 30);

        // Links oben: Raumcode und wer da ist
        Image raum = Flaeche("Room", w, Dunkel, null, true);
        Setze(raum.rectTransform, 36, 36, 300, 104, LinksOben);
        Innen(Schrift("Label", raum.transform, "room code", 19, Leise, TextAnchor.MiddleLeft).rectTransform, 20, 12, 200, 26);
        Image codeKasten = Flaeche("Code", raum.transform, Color.white);
        Innen(codeKasten.rectTransform, 12, 42, 276, 50);
        Button codeKnopf = Klick(codeKasten, Color.clear, new Color(1f, 1f, 1f, 0.1f));
        Text code = Schrift("Text", codeKasten.transform, "352BAH", 36, Color.white, TextAnchor.MiddleLeft);
        Innen(code.rectTransform, 8, 0, 220, 50);
        Innen(Flaeche("Copy", codeKasten.transform, new Color(1f, 1f, 1f, 0.7f), "Copy").rectTransform, 244, 14, 17, 22);
        Image leute = Flaeche("Players", w, Dunkel);
        Setze(leute.rectTransform, 36, 152, 300, 326, LinksOben);
        Text anzahl = Schrift("Heading", leute.transform, "players   1/8", 22, Color.white, TextAnchor.MiddleLeft);
        Innen(anzahl.rectTransform, 20, 12, 260, 32);
        var zeilen = new List<LobbyUI.Row>();
        for (int i = 0; i < 8; i++)
        {
            RectTransform r = Innen(Kasten($"Row {i + 1}", leute.transform), 20, 52 + i * 33, 260, 30);
            var z = new LobbyUI.Row { row = r.gameObject, dot = Flaeche("Dot", r, Color.white, "Circle"), playerName = Schrift("Name", r, "name", 21, Color.white, TextAnchor.MiddleLeft), state = Schrift("State", r, "ready", 18, Color.white, TextAnchor.MiddleRight) };
            Innen(z.dot.rectTransform, 0, 10, 10, 10); Innen(z.playerName.rectTransform, 22, 0, 160, 30); Innen(z.state.rectTransform, 160, 0, 100, 30);
            zeilen.Add(z);
        }
        Text zaehler = Schrift("Countdown", w, "the game starts in 10", 44, Color.white);
        Setze(zaehler.rectTransform, 420, 60, 500, 60, Oben);
        Shadow dunkel = zaehler.gameObject.AddComponent<Shadow>(); dunkel.effectColor = new Color(0f, 0f, 0f, 0.85f); dunkel.effectDistance = new Vector2(2f, -2f);

        RectTransform nurLobby = w;
        w = alles;
        Text hinweise = Schrift("Hints", w, "", 19, new Color(1f, 1f, 1f, 0.75f), TextAnchor.MiddleRight);
        Setze(hinweise.rectTransform, 604, 975, 800, 24, RechtsUnten);
        Shadow schatten = hinweise.gameObject.AddComponent<Shadow>();
        schatten.effectColor = new Color(0f, 0f, 0f, 0.8f); schatten.effectDistance = new Vector2(1.5f, -1.5f);

        // Chat
        RectTransform chat = Setze(Kasten("Chat", w), 49, 594, 560, 227, LinksUnten);
        CanvasGroup chatGruppe = chat.gameObject.AddComponent<CanvasGroup>();
        RectTransform chatKasten = Innen(Kasten("Box", chat), 0, 0, 560, 177); // waechst nach oben
        chatKasten.pivot = new Vector2(0.5f, 0f); chatKasten.anchoredPosition = new Vector2(280f, -177f);
        Fuellen(Flaeche("Background", chatKasten, new Color(0.02f, 0.02f, 0.028f, 0.68f), null, true).rectTransform);
        RectTransform rolle = Fuellen(Kasten("Scroll", chatKasten)); rolle.offsetMax = new Vector2(-20f, 0f);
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
        Text was = Schrift("Message", zeile, "message", 19, Color.white, TextAnchor.UpperLeft);
        was.horizontalOverflow = HorizontalWrapMode.Wrap;
        LayoutElement wasGroesse = was.gameObject.AddComponent<LayoutElement>();
        wasGroesse.flexibleWidth = 1f; wasGroesse.minHeight = 24f;
        Image leiste = Flaeche("Scrollbar", chatKasten, new Color(1f, 1f, 1f, 0.06f), null, true);
        leiste.rectTransform.anchorMin = new Vector2(1f, 0f); leiste.rectTransform.anchorMax = Vector2.one; leiste.rectTransform.offsetMin = new Vector2(-14f, 0f); leiste.rectTransform.offsetMax = Vector2.zero;
        RectTransform bahn = Fuellen(Kasten("Area", leiste.transform), 4f);
        Image schieber = Flaeche("Handle", bahn, new Color(1f, 1f, 1f, 0.5f), null, true);
        Fuellen(schieber.rectTransform);
        Scrollbar balken = leiste.gameObject.AddComponent<Scrollbar>();
        balken.handleRect = schieber.rectTransform; balken.targetGraphic = schieber; balken.direction = Scrollbar.Direction.BottomToTop;
        balken.navigation = new Navigation { mode = Navigation.Mode.None };
        scroll.content = inhalt; scroll.viewport = rolle; scroll.horizontal = false; scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 20f;
        scroll.verticalScrollbar = balken; scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

        RectTransform eingabe = Innen(Kasten("Input", chat), 0, 177, 560, 50);
        eingabe.gameObject.AddComponent<Image>().color = new Color(0.06f, 0.06f, 0.075f, 0.92f);
        RectTransform schreiben = Innen(Kasten("Row", eingabe), 19, 5, 430, 40);
        HorizontalLayoutGroup sr = schreiben.gameObject.AddComponent<HorizontalLayoutGroup>();
        sr.spacing = 4f; sr.childAlignment = TextAnchor.MiddleLeft; sr.childControlHeight = sr.childControlWidth = sr.childForceExpandHeight = true; sr.childForceExpandWidth = false;
        Text ich = Schrift("OwnName", schreiben, "Lena:", 20, Hex("#7fd06c"), TextAnchor.MiddleLeft);
        Image chatFeld = Flaeche("Field", schreiben, Color.clear);
        chatFeld.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        InputField nachricht = Feld("Field", chatFeld.rectTransform, "write something", 19, TextAnchor.MiddleLeft, 120);
        Button senden = Knopf("Send", eingabe, "send", 20, true, out RectTransform sendenR);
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
        Image zu = Flaeche("Close", rad, new Color(0.96f, 0.96f, 0.96f, 0.3f), "Circle");
        Setze2(zu, 214, 214, 172, 172);
        Setze2(Flaeche("X", rad, Color.white, "Close"), 266, 250, 68, 68);
        Innen(Schrift("CloseText", rad, "close", 22, Color.white).rectTransform, 230, 320, 140, 30);

        LobbyUI ui = go.AddComponent<LobbyUI>();
        Trage(ui, ("root", alles.gameObject), ("lobbyOnly", nurLobby.gameObject), ("hintText", hinweise), ("chatArea", chat), ("readyButton", bereit), ("readyBox", bereitKasten), ("playersText", anzahl), ("readyText", bereitText), ("infoText", info), ("countdownText", zaehler),
            ("codeButton", codeKnopf), ("codeText", code), ("chat", chatGruppe), ("chatBox", chatKasten), ("wheelClose", zu), ("chatInputRow", eingabe.gameObject), ("chatOwnName", ich), ("chatInput", nachricht), ("chatSend", senden),
            ("chatScroll", scroll), ("chatLine", zeile), ("wheel", rad.gameObject), ("wheelCenter", rad), ("wheelSegments", stuecke), ("wheelIcons", symbole), ("wheelNames", namen), ("danceIcons", Symbole("Dance")), ("voiceIcons", Symbole("Voice")),
            ("nameColors", new[] { Hex("#8f3fd6"), Hex("#c71fb0"), Hex("#3f8fd6"), Hex("#d6a83f"), Hex("#3fd6b4"), Hex("#d6663f"), Hex("#d63f6b"), Hex("#a9b0ba") }));
        var so = new SerializedObject(ui);
        void Eintragen<T>(string feldname, List<T> werte)
        {
            SerializedProperty l = so.FindProperty(feldname);
            l.arraySize = werte.Count;
            for (int i = 0; i < werte.Count; i++)
                foreach (var feld in typeof(T).GetFields()) l.GetArrayElementAtIndex(i).FindPropertyRelative(feld.Name).objectReferenceValue = (UnityEngine.Object)feld.GetValue(werte[i]);
        }
        Eintragen("cards", karten); Eintragen("rows", zeilen);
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
