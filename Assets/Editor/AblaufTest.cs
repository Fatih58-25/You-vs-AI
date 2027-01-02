#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>Spielt den Ablauf Hauptmenue - Lobby - Match - Lobby - Hauptmenue automatisch durch und protokolliert ihn.</summary>
[InitializeOnLoad]
public static partial class AblaufTest
{
    private const string Protokoll = "Logs/AblaufTest.txt", Ordner = "Logs/Testbilder/";
    private static StringBuilder log;
    private static IEnumerator lauf;
    private static readonly System.Collections.Generic.Stack<IEnumerator> aussen = new System.Collections.Generic.Stack<IEnumerator>(); // Teile, die auf einen anderen warten
    private static double warteBis;

    static AblaufTest()
    {
        EditorApplication.playModeStateChanged += z =>
        {
            if (z != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool("AblaufTest", false)) return;
            SessionState.SetBool("AblaufTest", false);
            log = new StringBuilder();
            Application.logMessageReceived += Mitschreiben;
            lauf = SessionState.GetString("AblaufArt", "") switch { "Regeln" => RegelLauf(), "Rollen" => RollenLauf(), "KI" => KiLauf(), "Klein" => KleinLauf(), "Tueren" => TuerLauf(), _ => Lauf() };
            EditorApplication.update += Schritt;
        };
    }

    [MenuItem("Tools/Game/Ablauf testen (Play Mode)")]
    private static void Starten() => Beginne("");
    [MenuItem("Tools/Game/Regeln testen (Play Mode)")]
    private static void StartenRegeln() => Beginne("Regeln");
    [MenuItem("Tools/Game/Rollen testen (Play Mode)")]
    private static void StartenRollen() => Beginne("Rollen");

    private static void Beginne(string art)
    {
        SessionState.SetString("AblaufArt", art);
        File.WriteAllText(Protokoll, "startet\n");
        EditorSceneManager.SaveOpenScenes();
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
        SessionState.SetBool("AblaufTest", true);
        PlayModeWindow.SetCustomRenderingResolution(1920, 1080, "Full HD Test");
        EditorApplication.EnterPlaymode();
    }

    private static void Schreibe(string s) { log.AppendLine($"{Time.realtimeSinceStartup:F1}s [{Time.frameCount}] {s}"); File.WriteAllText(Protokoll, log.ToString()); }
    private static void Mitschreiben(string text, string spur, LogType art)
    {
        if (art == LogType.Log) { if (text.StartsWith("[Items]") || text.StartsWith("[Power]") || text.StartsWith("[Rules]") || text.StartsWith("[Monster]") || text.StartsWith("[Tasks]") || text.StartsWith("[Mind]")) Schreibe(text); return; }
        Schreibe($"[{art}] {text}" + (art == LogType.Warning ? "" : "\n" + string.Join("\n", spur.Split('\n').Take(6))));
    }

    private static void Schritt()
    {
        if (!EditorApplication.isPlaying) { Ende(); return; }
        // Auch weiterspielen, wenn das Fenster verdeckt oder der Bildschirm aus ist
        EditorApplication.QueuePlayerLoopUpdate(); UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        if (EditorApplication.timeSinceStartup < warteBis) return;
        try
        {
            if (!lauf.MoveNext())
            {
                if (aussen.Count > 0) { lauf = aussen.Pop(); return; }
                Schreibe("FERTIG"); Ende(); EditorApplication.ExitPlaymode(); return;
            }
            if (lauf.Current is IEnumerator innen) { aussen.Push(lauf); lauf = innen; return; }
            if (lauf.Current is float f) warteBis = EditorApplication.timeSinceStartup + f;
        }
        catch (Exception e) { Schreibe("TESTFEHLER " + e); Ende(); EditorApplication.ExitPlaymode(); }
    }

    private static void Ende() { EditorApplication.update -= Schritt; Application.logMessageReceived -= Mitschreiben; }

    private static void Bild(string name) => ScreenCapture.CaptureScreenshot($"{Ordner}M_{name}.png");
    private static T Feld<T>(object o, string n) => (T)o.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(o);
    private static object Ruf(object o, string n, params object[] a) => o.GetType().GetMethod(n, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).Invoke(o, a);
    private static bool InLobby => LobbyUI.IsVisible && !GameFlow.Instance.IsBusy;

    private static readonly bool Ausfuehrlich = false; // true: auch Kamera, Taenze und Monster durchgehen (dauert 1,5 Minuten laenger)
    private const BindingFlags Alles = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>Kamera, Taschenlampe und Taenze fotografieren.</summary>
    private static IEnumerator Figur(LobbyManager lobby, int runde)
    {
        PlayerCharacter pc = PlayerCharacter.Local; FPSController fps = FPSController.LocalInstance;
        var lauf = fps.GetComponent<CharacterController>(); FieldInfo hocke = typeof(FPSController).GetField("isCrouching", Alles), kipp = typeof(FPSController).GetField("xRotation", Alles);
        Vector3 start = fps.transform.position; Quaternion dreh = fps.transform.rotation * Quaternion.Euler(0, 90, 0);
        ItemData lampe = UnityEngine.Resources.FindObjectsOfTypeAll<ItemData>().FirstOrDefault(x => x.itemName != null && x.itemName.ToLower().Contains("flashlight"));
        InventorySlot platz = InventoryManager.LocalInstance.Slots[0]; platz.item = lampe; platz.amount = 1;
        Camera k = new GameObject("Testkamera").AddComponent<Camera>(); k.depth = 50; k.nearClipPlane = 0.05f; k.enabled = false;
        foreach ((string name, Vector3 v, bool duck, float blick, int art) in new[] {
            ("AugenVorn", Vector3.zero, false, 0f, 0), ("AugenRunter", Vector3.zero, false, 50f, 0), ("Hinten", new Vector3(0, 0, 3.3f), false, 5f, 1),
            ("NahStehen", Vector3.zero, false, 0f, 2), ("NahGehen", new Vector3(0, 0, 3.3f), false, 0f, 2), ("NahRennen", new Vector3(0, 0, 5f), false, 0f, 2), ("NahSchleichen", new Vector3(0, 0, 1.7f), true, 0f, 2) })
        {
            fps.Teleport(start - dreh * v * 0.6f, dreh); hocke.SetValue(fps, duck); k.enabled = art == 2;
            if (name == "Hinten") Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", true);
            yield return 0.4f;
            float ende = Time.realtimeSinceStartup + 1f; bool foto = false; int bild = -1;
            while (Time.realtimeSinceStartup < ende)
            {
                if (bild != Time.frameCount) { bild = Time.frameCount; lauf.Move(dreh * v * Time.deltaTime); }
                kipp.SetValue(fps, blick);
                Vector3 h = Feld<Transform>(pc, "hand") ? Feld<Transform>(pc, "hand").position : fps.transform.position;
                k.transform.position = h + dreh * new Vector3(0.75f, 0.35f, 0.75f); k.transform.LookAt(h);
                if (!foto && Time.realtimeSinceStartup > ende - 0.2f) { foto = true; Bild("30_" + name); Transform l = FlashlightController.LocalInstance.LightTransform; Schreibe($"{name}: {Feld<string>(pc, "state")}, Lampe zeigt {Vector3.Angle(l.forward, fps.transform.forward):F0} Grad neben geradeaus, Hoehe {l.position.y - fps.transform.position.y + 1f:F2}"); }
                yield return 0f;
            }
        }
        Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", false);
        k.enabled = false; platz.Clear(); hocke.SetValue(fps, false); kipp.SetValue(fps, 0f); fps.Teleport(start, dreh); yield return 0.4f;
        for (int d = 0; d < 4; d++)
        {
            pc.Dance(d); yield return 0.4f; float t0 = Time.realtimeSinceStartup, weit = 0f; bool foto = false; Transform hueft = Feld<Animator>(pc, "animator").GetBoneTransform(HumanBodyBones.Hips);
            while (Feld<int>(pc, "dance") >= 0 && Time.realtimeSinceStartup < t0 + 25f)
            {
                Vector3 w = hueft.position - fps.transform.position; w.y = 0; weit = Mathf.Max(weit, w.magnitude);
                if (!foto && Time.realtimeSinceStartup > t0 + 3f) { foto = true; Bild($"31_Tanz{d}"); }
                yield return 0f;
            }
            Schreibe($"Tanz {d}: {Time.realtimeSinceStartup - t0:F1}s, hoechstens {weit:F2} m vom Platz"); yield return 0.3f;
        }
        fps.Teleport(start, dreh * Quaternion.Euler(0, -90, 0)); UnityEngine.Object.Destroy(k.gameObject);
    }

    private static Transform[] Monster() => UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsSortMode.None).Where(a => a.name.StartsWith("Clown") || a.name.StartsWith("Zombie")).Select(a => a.transform).ToArray();

    /// <summary>Kaefige, Stromausfall, danach Zimmer und Fenster.</summary>
    private static IEnumerator Geister()
    {
        MonsterSpawner m = MonsterSpawner.Instance; FPSController fps = FPSController.LocalInstance; ItemSpawner orte = ItemSpawner.Instance; Vector3 vorher = fps.transform.position;
        PlayerCharacter.Local.Dance(0); yield return 0.5f;
        Schreibe($"Im Match: Kamera {Vector3.Distance(Camera.main.transform.position, fps.transform.position + Vector3.up * 0.64f):F2} m von den Augen (auch beim Tanzen)");
        Vector3[] kaefig = Feld<Vector3[]>(m, "cages"), fenster = Feld<Vector3[]>(m, "windows"), innen = Feld<Vector3[]>(m, "windowInward");
        foreach (Vector3 k in kaefig)
        {
            Schreibe($"Kaefig {k:F1}: Boden {(Physics.Raycast(k + Vector3.up * 0.8f, Vector3.down, out RaycastHit b, 3f) ? b.point.y.ToString("F2") + " " + b.collider.name : "FEHLT")}, darin: {string.Join(", ", Physics.OverlapCapsule(k + Vector3.up * 0.5f, k + Vector3.up * 1.7f, 0.25f).Select(c => c.name))}");
            fps.Teleport(k + new Vector3(-3.6f, 1.05f, -0.3f), Quaternion.LookRotation(Vector3.right)); yield return 2f; Bild("32_Kaefig" + Array.IndexOf(kaefig, k)); yield return 0.5f;
            int f0 = Time.frameCount; float z0 = Time.realtimeSinceStartup; yield return 1f; float mit = (Time.frameCount - f0) / (Time.realtimeSinceStartup - z0);
            foreach (Transform w in Monster()) w.gameObject.SetActive(false); yield return 0.3f; f0 = Time.frameCount; z0 = Time.realtimeSinceStartup; yield return 1f; Schreibe($"  FPS mit Monstern {mit:F0}, ohne {(Time.frameCount - f0) / (Time.realtimeSinceStartup - z0):F0}");
            foreach (Animator a in UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None)) if (a.name.StartsWith("Clown") || a.name.StartsWith("Zombie")) a.gameObject.SetActive(true);
        }
        Schreibe($"Monster in den Kaefigen: {string.Join(", ", Monster().Select(x => x.name + " " + x.position.ToString("F1")))}");
        MatchManager.Instance.SetPowerOut(true); yield return 0.6f; Bild("33_Ausfall_a"); yield return 1.2f; Bild("33_Ausfall_b"); yield return 1f;
        Schreibe($"Strom weg: {MatchManager.Instance.PowerOut}, Monster in den Kaefigen: {Monster().Length}");
        typeof(MonsterSpawner).GetField("nextTime", Alles).SetValue(m, float.MaxValue);

        int gut = 0, ges = 0;
        for (int i = 0; i < fenster.Length; i++)
        {
            fps.Teleport(fenster[i] + innen[i] * 2.6f + Vector3.up * 1.05f, Quaternion.LookRotation(-innen[i])); yield return 0.03f; ges++;
            Vector3 p = fenster[i] - innen[i] * 0.6f; if (Physics.CheckCapsule(p + Vector3.up * 0.9f, p + Vector3.up * 1.7f, 0.2f)) Schreibe($"  Fenster {i}: aussen im Weg {string.Join(",", Physics.OverlapCapsule(p + Vector3.up * 0.9f, p + Vector3.up * 1.7f, 0.2f).Select(c => c.name).Take(3))}");
            if ((bool)Ruf(m, "TryWindow", fps.GetComponent<NetworkObject>())) gut++; else Schreibe($"  Fenster {i} {fenster[i]:F1}: nichts frei");
            yield return 0.03f; if (i % 11 == 0) { yield return 1.4f; Bild("34_Fenster" + i); yield return 0.4f; }
            m.StopAllCoroutines(); foreach (Transform w in Monster()) UnityEngine.Object.Destroy(w.gameObject);
        }
        Schreibe($"Fenster: {gut} von {ges} moeglich");
        int r = 0, n = 0; FieldInfo chance = typeof(MonsterSpawner).GetField("runChance", Alles);
        for (int i = 0; i < orte.points.Length; i += 23) if (!orte.pointOnFurniture[i])
        {
            fps.Teleport(orte.points[i] + Vector3.up * 1.05f, Quaternion.identity); yield return 0.03f; n++; if ((bool)Ruf(m, "TryRoom", fps.GetComponent<NetworkObject>())) r++; yield return 0.03f;
            m.StopAllCoroutines(); foreach (Transform w in Monster()) UnityEngine.Object.Destroy(w.gameObject);
        }
        Schreibe($"Zimmer: {r} von {n} moeglich"); chance.SetValue(m, 1f); yield return 0.2f;
        for (int i = 0; i < orte.points.Length; i++) if (!orte.pointOnFurniture[i])
        {
            fps.Teleport(orte.points[i] + Vector3.up * 1.05f, Quaternion.identity); yield return 0.03f; if (!(bool)Ruf(m, "TryRoom", fps.GetComponent<NetworkObject>())) continue;
            yield return 0.1f; Transform w = Monster()[0]; float t0 = Time.realtimeSinceStartup; bool ton = false, foto = false; Vector3 hin = w.position - fps.transform.position; hin.y = 0; fps.Teleport(fps.transform.position, Quaternion.LookRotation(hin));
            while (w != null && Time.realtimeSinceStartup < t0 + 12f) { ton |= w.GetComponent<AudioSource>().isPlaying; if (!foto && Vector3.Distance(w.position, fps.transform.position) < 3.5f) { foto = true; Bild("35_Rennt"); } yield return 0f; }
            Schreibe($"Rennt: weg {w == null} nach {Time.realtimeSinceStartup - t0:F1}s, Ton {ton}"); break;
        }
        PlayerStats.LocalInstance.TakeDamage(200f); yield return 3.5f; Bild("36_Tot"); yield return 0.4f; PlayerStats.LocalInstance.ResetHealth();
        MatchManager.Instance.SetPowerOut(false); yield return 0.3f; fps.Teleport(vorher, Quaternion.identity); yield return 0.2f;
    }

    private static IEnumerator Lauf()
    {
        float ende;
        yield return 0.7f; Bild("01_Laden");
        yield return 3f;
        Schreibe($"Hauptmenue: Szene {SceneManager.GetActiveScene().name}, blockiert {GameFlow.InputBlocked}, Aufloesung {Screen.width}x{Screen.height}");
        Bild("02_Hauptmenue"); yield return 0.5f; { MainMenuUI hm = UnityEngine.Object.FindFirstObjectByType<MainMenuUI>(); Ruf(hm, "ShowTab", true); yield return 1f; Bild("02_LAN"); yield return 0.4f; Ruf(hm, "ShowTab", false); }
        PauseMenuUI pause = GameFlow.Instance.GetComponent<PauseMenuUI>();
        Ruf(pause, "SetOpen", true, false); yield return 0.4f; Bild("03_Menue"); yield return 0.4f; Ruf(pause, "ShowPage", true); yield return 0.4f; Bild("04_Einstellungen"); yield return 0.4f;
        Ruf(pause, "ShowTab", 1); yield return 0.4f; Bild("05_Steuerung"); yield return 0.4f;
        KeyCode[] sicher = ((GameKey[])Enum.GetValues(typeof(GameKey))).Select(Keys.Get).ToArray();
        Keys.Set(GameKey.Chat, KeyCode.F); Schreibe($"Taste tauschen: Chat {Keys.Get(GameKey.Chat)}, Lampe {Keys.Get(GameKey.Flashlight)}");
        for (int i = 0; i < sicher.Length; i++) if (Keys.Get((GameKey)i) != sicher[i]) Keys.Set((GameKey)i, sicher[i]);
        Ruf(pause, "ShowTab", 2); Ruf(pause, "WaitForKey", 11); yield return 0.4f; Bild("05b_Tasten"); yield return 0.4f; Ruf(pause, "SetOpen", false, false); yield return 0.5f;
        MenuGlitch g = UnityEngine.Object.FindFirstObjectByType<MenuGlitch>();
        g.StopAllCoroutines();
        for (int i = 0; i < 3; i++) { Ruf(g, "Show", 0.5f + i * 0.25f); yield return 0.05f; Bild($"02_Glitch{i}"); yield return 0.3f; }
        Ruf(g, "Show", 0f);

        string vorher = GameFlow.PlayerName;
        GameFlow.PlayerName = "Lena";
        for (int runde = 1; runde <= 2; runde++)
        {
            GameFlow.Instance.CreateRoom(true);
            yield return 0.8f; if (runde == 1) Bild("06_Beitreten");
            ende = Time.realtimeSinceStartup + 90f;
            while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f;
            Schreibe($"Runde {runde}: Lobby erreicht {InLobby}, NetworkManager {UnityEngine.Object.FindObjectsByType<NetworkManager>(FindObjectsSortMode.None).Length}, Spieler {LobbyManager.Instance.Count}, Position {FPSController.LocalInstance?.transform.position}");
            if (!InLobby) yield break;
            yield return 1f;
            if (runde == 2) break;

            LobbyManager lobby = LobbyManager.Instance;
            LobbyUI ui = UnityEngine.Object.FindFirstObjectByType<LobbyUI>();
            lobby.SetReady(true); yield return 0.3f;
            lobby.TryGetLocal(out LobbyManager.Player ich); Schreibe($"Ready ohne Charakter abgelehnt: {!ich.ready}");
            var liste = Feld<NetworkList<LobbyManager.Player>>(lobby, "players");
            liste.Add(new LobbyManager.Player { clientId = 901, name = "Jan", character = 4, ready = true });
            liste.Add(new LobbyManager.Player { clientId = 902, name = "Viktoria", character = 3, ready = false });
            lobby.SelectCharacter(4); yield return 0.3f;
            lobby.TryGetLocal(out ich); Schreibe($"Vergebener Charakter abgelehnt: {ich.character == -1}");
            lobby.SelectCharacter(0); yield return 0.5f;
            lobby.TryGetLocal(out ich); Schreibe($"Charakter gewaehlt: {ich.character == 0}");
            Bild("07_Lobby_Auswahl"); yield return 0.5f;
            if (Ausfuehrlich) { IEnumerator figur = Figur(lobby, runde); while (figur.MoveNext()) yield return figur.Current; }
            lobby.SetReady(true); yield return 0.5f;
            lobby.TryGetLocal(out ich); Schreibe($"Ready: {ich.ready}, kein Start solange Viktoria fehlt: {MatchManager.Instance.CurrentState}");
            lobby.SelectCharacter(2); yield return 0.3f; lobby.TryGetLocal(out ich); Schreibe($"Wechsel bei Ready gesperrt: {ich.character == 0}");

            ui.StartCoroutine((IEnumerator)Ruf(ui, "OpenChat")); yield return 0.3f;
            foreach ((ulong wer, string was) in new[] { (901UL, "Lena damn search a player now"), (901UL, "And Viktoria too please girls..."), (902UL, "I'm ready now sorry"), (902UL, "Are u ready to get spooked by me^^"), (901UL, "Viktoria u can't spook me don't worry ;)") }) Ruf(ui, "AddChatLine", wer, was);
            lobby.SendChat("hello from the server"); yield return 1f;
            Bild("08_Chat"); yield return 0.5f; Ruf(ui, "CloseChat"); yield return 1f; Ruf(ui, "AddChatLine", 901UL, "one short message"); yield return 0.8f; Bild("08_Chat_eine"); yield return 0.3f; Ruf(ui, "AddChatLine", 902UL, "and a second one"); yield return 0.5f; Schreibe($"Chatfenster: {Feld<RectTransform>(ui, "chatBox").sizeDelta.y:F0} hoch bei 2 Nachrichten"); yield return 7f;
            GameObject rad = Feld<GameObject>(ui, "wheel"); for (int i = 0; i < 6; i++) { Feld<Image[]>(ui, "wheelIcons")[i].sprite = Feld<Sprite[]>(ui, "danceIcons")[i]; Feld<Text[]>(ui, "wheelNames")[i].text = "dance " + i; } rad.SetActive(true); yield return 0.4f; Bild("09_Tanzrad"); yield return 0.4f; rad.SetActive(false);

            var v = liste[2]; v.ready = true; liste[2] = v; Ruf(lobby, "CheckStart"); yield return 1.2f;
            Schreibe($"Alle bereit: {MatchManager.Instance.CurrentState}, noch {MatchManager.Instance.CountdownTimer:F1}s"); Bild("10_Countdown"); yield return 0.5f;
            lobby.SetReady(false); yield return 0.4f; Schreibe($"Ready zurueck: {MatchManager.Instance.CurrentState}");
            liste.RemoveAt(2); liste.RemoveAt(1); lobby.SetReady(true);
            ende = Time.realtimeSinceStartup + 25f;
            while (MatchManager.Instance.CurrentState != MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.2f;
            yield return 2.5f;
            Schreibe($"Match: {MatchManager.Instance.CurrentState}, Position {FPSController.LocalInstance.transform.position}, Items {UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Length}, Lobby sichtbar {LobbyUI.IsVisible}, Tasten blockiert {GameFlow.InputBlocked}, Maus {Cursor.lockState}");
            Bild("11_Match"); yield return 0.5f;
            if (Ausfuehrlich) { IEnumerator geister = Geister(); while (geister.MoveNext()) yield return geister.Current; }
            TeamTasks.Instance.Finish();
            // Stromausfall wie im Spiel: die drei Sachen aufheben, flackern, dunkel, Generator reparieren
            FPSController ich2 = FPSController.LocalInstance; Generator gen = UnityEngine.Object.FindFirstObjectByType<Generator>(); Bounds gb = gen.GetComponentsInChildren<BoxCollider>()[0].bounds, gb2 = gen.GetComponentsInChildren<BoxCollider>()[1].bounds;
            Vector3 vorGen = new Vector3(gb.center.x, gb.min.y + 1.05f, gb.min.z - 0.9f); Vector3 zurueck = ich2.transform.position;
            foreach (ItemType art in new[] { ItemType.Flashlight, ItemType.Key, ItemType.Battery })
            {
                WorldItem ding = UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).First(x => x.ItemData.itemType == art);
                ich2.Teleport(ding.transform.position + Vector3.up, Quaternion.identity); yield return 0.4f;
                ding.Interact(ich2.gameObject); yield return 0.2f; Ruf(InventoryManager.LocalInstance, "ConfirmPlaceItem", Array.FindIndex(InventoryManager.LocalInstance.Slots, x => x.IsEmpty)); yield return 0.3f; InventoryManager.LocalInstance.SetInventoryOpen(false);
                Schreibe($"{art} aufgehoben: Strom weg {MatchManager.Instance.PowerOut}");
            }
            R.TestHack(false); for (int i = 0; i < R.Count; i++) if (R.Get(i).id >= GameRules.FirstBotId) foreach (ItemType art in new[] { ItemType.Key, ItemType.Flashlight, ItemType.Battery }) MatchManager.Instance.ReportFound(R.Get(i).id, art);
            Schreibe($"Alle Schluessel gemeldet: Strom weg {MatchManager.Instance.PowerOut}"); float weg = Time.realtimeSinceStartup;
            ich2.Teleport(new Vector3(-6f + 3.6f - 5.5f, -2.25f, -18.5f), Quaternion.Euler(0, 90, 0)); ich2.Teleport(Feld<Vector3[]>(MonsterSpawner.Instance, "cages")[0] + new Vector3(-3.6f, 1.05f, -0.3f), Quaternion.LookRotation(Vector3.right));
            for (int i = 0; i < 6; i++) { yield return 0.35f; Bild("50_Flackern" + i); }
            Schreibe($"Flackern: dunkel {MatchManager.Instance.IsDark}, Monster im Kaefig {Monster().Length}, FPS {1f / Time.smoothDeltaTime:F0}");
            while (!MatchManager.Instance.IsDark && Time.realtimeSinceStartup < weg + 20f) yield return 0f;
            Schreibe($"Dunkel nach {Time.realtimeSinceStartup - weg:F1}s"); yield return 1.8f; Schreibe($"Monster im Kaefig {Monster().Length}, naechstes in {Feld<float>(MonsterSpawner.Instance, "nextTime") - Time.time:F0}s");
            ich2.Teleport(vorGen, Quaternion.LookRotation(Vector3.forward)); yield return 0.7f; Bild("51_Generator_ohne_Licht");
            Schreibe($"Vor dem Generator {ich2.transform.position:F1}, Hoehe {ich2.transform.position.y - 1f:F2}: in Reichweite {gen.GetType().GetProperty("InReach", Alles).GetValue(gen)}, ohne Licht reparierbar {gen.GetType().GetProperty("CanRepair", Alles).GetValue(gen)}"); yield return 0.3f;
            Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", true); yield return 0.5f; Schreibe($"Mit Licht reparierbar {gen.GetType().GetProperty("CanRepair", Alles).GetValue(gen)}");
            Ruf(gen, "Work", 6f); yield return 0.3f; Bild("52_Generator_mit_Licht"); yield return 0.3f; Schreibe($"Nach 6 s Arbeit: Strom weg {MatchManager.Instance.PowerOut}");
            ich2.Teleport(new Vector3(gb2.center.x, gb2.min.y + 1.05f, gb2.max.z + 0.9f), Quaternion.LookRotation(Vector3.back)); yield return 0.5f; Bild("54_Generator2");
            Schreibe($"Am zweiten Generator {ich2.transform.position - Vector3.up:F1}: reparierbar {gen.GetType().GetProperty("CanRepair", Alles).GetValue(gen)}, Ton dort {Vector3.Distance(gen.GetComponentInChildren<AudioSource>().transform.position, gb2.center) < 0.1f}"); yield return 0.3f;
            FieldInfo nick = typeof(FPSController).GetField("xRotation", Alles);
            foreach (float grad in new[] { -45f, 0f, 60f })
            {
                ich2.Teleport(vorGen + Vector3.back * 3f, Quaternion.LookRotation(Vector3.left)); nick.SetValue(ich2, grad); yield return 0.6f; nick.SetValue(ich2, grad); yield return 0.2f;
                Transform li = FlashlightController.LocalInstance.LightTransform; Transform ka = Camera.main.transform;
                Physics.Raycast(ka.position + ka.forward * 0.4f, ka.forward, out RaycastHit ziel, 30f, ~0, QueryTriggerInteraction.Ignore);
                Schreibe($"Blick {grad:F0} Grad: Lichtmitte {Vector3.Angle(li.forward, ziel.point - li.position):F1} Grad neben der Bildmitte"); Bild($"54_Licht{grad:F0}"); yield return 0.4f;
            }
            nick.SetValue(ich2, 0f); ich2.Teleport(vorGen, Quaternion.LookRotation(Vector3.forward));
            float bis = Time.realtimeSinceStartup + 14f; while (Monster().Length == 0 && Time.realtimeSinceStartup < bis) yield return 0f;
            Schreibe($"Monster von selbst erschienen: {string.Join(", ", Monster().Select(x => $"{x.name} {x.position:F1}"))}");
            Ruf(gen, "Work", 4.1f); yield return 0.5f; Schreibe($"Fertig: Strom weg {MatchManager.Instance.PowerOut}"); yield return 1f; Bild("53_Strom_da"); yield return 1f;
            Schreibe($"Monster wieder im Kaefig: {string.Join(", ", Monster().Select(x => $"{x.name} {x.position:F1}"))}, Generator laeuft {gen.GetComponentInChildren<AudioSource>().isPlaying}");
            Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", false); ich2.Teleport(zurueck, Quaternion.identity); yield return 0.3f;
            // Tasche: muss bei jeder Aufloesung gleich gross wirken und Klicks muessen den richtigen Platz treffen
            InventoryManager tasche = InventoryManager.LocalInstance;
            ItemData[] sachen = UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Select(x => x.ItemData).Where(x => x != null).Distinct().Take(4).ToArray();
            for (int i = 0; i < sachen.Length; i++) { tasche.Slots[i].item = sachen[i]; tasche.Slots[i].amount = 1; }
            DisplaySettings.InventoryStyle stil = DisplaySettings.Instance.CurrentInventoryStyle;
            FieldInfo stilFeld = typeof(DisplaySettings).GetField("inventoryStyle", BindingFlags.NonPublic | BindingFlags.Instance);
            tasche.SetInventoryOpen(true);
            foreach ((int b, int h) in new[] { (1280, 720), (1920, 1080), (3840, 2160), (1280, 1024) })
            {
                PlayModeWindow.SetCustomRenderingResolution((uint)b, (uint)h, "Test " + b); yield return 0.6f;
                foreach (DisplaySettings.InventoryStyle s in Enum.GetValues(typeof(DisplaySettings.InventoryStyle)))
                {
                    stilFeld.SetValue(DisplaySettings.Instance, s); yield return 0.4f;
                    Bild($"15_Tasche_{h}_{b}_{s}"); yield return 0.6f;
                }
                stilFeld.SetValue(DisplaySettings.Instance, DisplaySettings.InventoryStyle.Modern); yield return 0.2f;
                // Mitte von Platz 7 (dritte Spalte, zweite Reihe)
                float breite = 1024f * b / h, x0 = breite - 360f - Mathf.Max(60f, breite * 0.14f);
                Vector2 punkt = new Vector2(x0 + 2 * 92f + 42f, 1024f * 0.21f + 92f + 42f) * (h / 1024f);
                EditorGUIUtility.QueueGameViewInputEvent(new Event { type = EventType.MouseDown, button = 0, mousePosition = punkt }); yield return 0.2f;
                EditorGUIUtility.QueueGameViewInputEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = punkt }); yield return 0.2f;
                Schreibe($"Tasche {Screen.width}x{Screen.height}: Klick auf Platz 7 waehlt Platz {tasche.SelectedSlotIndex + 1}");
                Ruf(tasche, "set_SelectedSlotIndex", 0);
            }
            stilFeld.SetValue(DisplaySettings.Instance, stil);
            tasche.SetInventoryOpen(false);
            foreach (InventorySlot platz in tasche.Slots) platz.Clear();
            PlayModeWindow.SetCustomRenderingResolution(1920, 1080, "Full HD Test"); yield return 0.6f;
            ui.StartCoroutine((IEnumerator)Ruf(ui, "OpenChat")); yield return 0.4f;
            Schreibe($"Chat im Match: offen {Feld<bool>(ui, "chatOpen")}, tippt {Feld<bool>(ui, "typing")}, Maus {Cursor.lockState}, Tasten blockiert {GameFlow.InputBlocked}");
            Ruf(ui, "StopTyping"); yield return 0.2f;
            Schreibe($"Ins Bild geklickt: offen {Feld<bool>(ui, "chatOpen")}, tippt {Feld<bool>(ui, "typing")}, Maus {Cursor.lockState}, Tasten blockiert {GameFlow.InputBlocked}, Esc gehoert Chat {LobbyUI.UsesEscape}");
            Bild("11b_Chat_Match"); yield return 0.4f; Ruf(ui, "CloseChat"); yield return 0.2f; Schreibe($"Chat zu: offen {Feld<bool>(ui, "chatOpen")}, Maus {Cursor.lockState}");
            Ruf(pause, "SetOpen", true, false); yield return 0.4f; Bild("12_Menue_Match"); yield return 0.4f; Ruf(pause, "SetOpen", false, false);
            MatchManager.Instance.ReturnAllToLobby(); yield return 2.5f;
            lobby.TryGetLocal(out ich);
            Schreibe($"Zurueck: {MatchManager.Instance.CurrentState}, Charakter {ich.character}, Ready {ich.ready}, Items {UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Length}, Lobby sichtbar {LobbyUI.IsVisible}, in der Tasche {InventoryManager.LocalInstance.Slots.Count(x => !x.IsEmpty)}");
            GameFlow.Instance.LeaveToMenu("");
            ende = Time.realtimeSinceStartup + 30f;
            while ((GameFlow.Instance.IsBusy || SceneManager.GetActiveScene().name != "MainMenu") && Time.realtimeSinceStartup < ende) yield return 0.2f;
            yield return 1f;
            Schreibe($"Verlassen: Szene {SceneManager.GetActiveScene().name}, NetworkManager {UnityEngine.Object.FindObjectsByType<NetworkManager>(FindObjectsSortMode.None).Length}, GameFlow {UnityEngine.Object.FindObjectsByType<GameFlow>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length}");
        }
        GameFlow.Instance.LeaveToMenu("The room was closed."); yield return 1f;
        ende = Time.realtimeSinceStartup + 30f;
        while (GameFlow.Instance.IsBusy && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1f; Bild("13_Meldung"); yield return 0.4f;

        GameFlow.Instance.JoinRoom("ZZZZZZ"); ende = Time.realtimeSinceStartup + 25f;
        while (GameFlow.Instance.IsBusy && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 0.8f;
        Schreibe($"Falscher Code: Szene {SceneManager.GetActiveScene().name}, Meldung '{GameObject.Find("Message")?.GetComponent<Text>().text}'");
        GameFlow.Instance.CreateRoom(false); ende = Time.realtimeSinceStartup + 90f;
        while (GameFlow.Instance.IsBusy && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1f;
        Schreibe($"Online-Raum: Lobby {LobbyUI.IsVisible}, Code '{RelayManager.Instance.CurrentJoinCode}', Meldung '{RelayManager.Instance.StatusMessage}'"); Bild("14_Online"); yield return 0.5f;
        GameFlow.PlayerName = vorher;
    }
}
#endif
