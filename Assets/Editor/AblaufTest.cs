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
public static class AblaufTest
{
    private const string Protokoll = "Logs/AblaufTest.txt", Ordner = "Logs/Testbilder/";
    private static StringBuilder log;
    private static IEnumerator lauf;
    private static double warteBis;

    static AblaufTest()
    {
        EditorApplication.playModeStateChanged += z =>
        {
            if (z != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool("AblaufTest", false)) return;
            SessionState.SetBool("AblaufTest", false);
            log = new StringBuilder();
            Application.logMessageReceived += Mitschreiben;
            lauf = Lauf();
            EditorApplication.update += Schritt;
        };
    }

    [MenuItem("Tools/Game/Ablauf testen (Play Mode)")]
    private static void Starten()
    {
        File.WriteAllText(Protokoll, "startet\n");
        EditorSceneManager.SaveOpenScenes();
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
        SessionState.SetBool("AblaufTest", true);
        PlayModeWindow.SetCustomRenderingResolution(1920, 1080, "Full HD Test");
        EditorApplication.EnterPlaymode();
    }

    private static void Schreibe(string s) { log.AppendLine($"{Time.realtimeSinceStartup:F1}s {s}"); File.WriteAllText(Protokoll, log.ToString()); }
    private static void Mitschreiben(string text, string spur, LogType art)
    {
        if (art == LogType.Log) return;
        Schreibe($"[{art}] {text}" + (art == LogType.Warning ? "" : "\n" + string.Join("\n", spur.Split('\n').Take(6))));
    }

    private static void Schritt()
    {
        if (!EditorApplication.isPlaying) { Ende(); return; }
        if (EditorApplication.timeSinceStartup < warteBis) return;
        try
        {
            if (!lauf.MoveNext()) { Schreibe("FERTIG"); Ende(); EditorApplication.ExitPlaymode(); return; }
            if (lauf.Current is float f) warteBis = EditorApplication.timeSinceStartup + f;
        }
        catch (Exception e) { Schreibe("TESTFEHLER " + e); Ende(); EditorApplication.ExitPlaymode(); }
    }

    private static void Ende() { EditorApplication.update -= Schritt; Application.logMessageReceived -= Mitschreiben; }

    private static void Bild(string name) => ScreenCapture.CaptureScreenshot($"{Ordner}M_{name}.png");
    private static T Feld<T>(object o, string n) => (T)o.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(o);
    private static object Ruf(object o, string n, params object[] a) => o.GetType().GetMethod(n, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).Invoke(o, a);
    private static bool InLobby => LobbyUI.IsVisible && !GameFlow.Instance.IsBusy;

    private static IEnumerator Lauf()
    {
        float ende;
        yield return 0.7f; Bild("01_Laden");
        yield return 3f;
        Schreibe($"Hauptmenue: Szene {SceneManager.GetActiveScene().name}, blockiert {GameFlow.InputBlocked}, Aufloesung {Screen.width}x{Screen.height}");
        Bild("02_Hauptmenue"); yield return 0.5f;
        PauseMenuUI pause = GameFlow.Instance.GetComponent<PauseMenuUI>();
        Ruf(pause, "SetOpen", true); yield return 0.4f; Bild("03_Menue"); yield return 0.4f; Ruf(pause, "ShowPage", true); yield return 0.4f; Bild("04_Einstellungen"); yield return 0.4f;
        Ruf(pause, "ShowTab", 1); yield return 0.4f; Bild("05_Steuerung"); yield return 0.4f;
        KeyCode[] sicher = ((GameKey[])Enum.GetValues(typeof(GameKey))).Select(Keys.Get).ToArray();
        Keys.Set(GameKey.Chat, KeyCode.F); Schreibe($"Taste tauschen: Chat {Keys.Get(GameKey.Chat)}, Lampe {Keys.Get(GameKey.Flashlight)}");
        for (int i = 0; i < sicher.Length; i++) if (Keys.Get((GameKey)i) != sicher[i]) Keys.Set((GameKey)i, sicher[i]);
        Ruf(pause, "ShowTab", 2); Ruf(pause, "WaitForKey", 11); yield return 0.4f; Bild("05b_Tasten"); yield return 0.4f; Ruf(pause, "SetOpen", false); yield return 0.5f;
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
            lobby.SelectCharacter(7); yield return 0.5f;
            lobby.TryGetLocal(out ich); Schreibe($"Charakter gewaehlt: {ich.character == 7}");
            Bild("07_Lobby_Auswahl"); yield return 0.5f;
            lobby.SetReady(true); yield return 0.5f;
            lobby.TryGetLocal(out ich); Schreibe($"Ready: {ich.ready}, kein Start solange Viktoria fehlt: {MatchManager.Instance.CurrentState}");
            lobby.SelectCharacter(2); yield return 0.3f; lobby.TryGetLocal(out ich); Schreibe($"Wechsel bei Ready gesperrt: {ich.character == 7}");

            ui.StartCoroutine((IEnumerator)Ruf(ui, "OpenChat")); yield return 0.3f;
            foreach ((ulong wer, string was) in new[] { (901UL, "Lena damn search a player now"), (901UL, "And Viktoria too please girls..."), (902UL, "I'm ready now sorry"), (902UL, "Are u ready to get spooked by me^^"), (901UL, "Viktoria u can't spook me don't worry ;)") }) Ruf(ui, "AddChatLine", wer, was);
            lobby.SendChat("hello from the server"); yield return 1f;
            Bild("08_Chat"); yield return 0.5f; Ruf(ui, "CloseChat"); yield return 1f;
            GameObject rad = Feld<GameObject>(ui, "wheel"); rad.SetActive(true); yield return 0.4f; Bild("09_Tanzrad"); yield return 0.4f; rad.SetActive(false);
            lobby.Dance(2); yield return 0.5f;

            var v = liste[2]; v.ready = true; liste[2] = v; Ruf(lobby, "CheckStart"); yield return 1.2f;
            Schreibe($"Alle bereit: {MatchManager.Instance.CurrentState}, noch {MatchManager.Instance.CountdownTimer:F1}s"); Bild("10_Countdown"); yield return 0.5f;
            lobby.SetReady(false); yield return 0.4f; Schreibe($"Ready zurueck: {MatchManager.Instance.CurrentState}");
            liste.RemoveAt(2); liste.RemoveAt(1); lobby.SetReady(true);
            ende = Time.realtimeSinceStartup + 25f;
            while (MatchManager.Instance.CurrentState != MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.2f;
            yield return 2.5f;
            Schreibe($"Match: {MatchManager.Instance.CurrentState}, Position {FPSController.LocalInstance.transform.position}, Items {UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Length}, Lobby sichtbar {LobbyUI.IsVisible}, Tasten blockiert {GameFlow.InputBlocked}, Maus {Cursor.lockState}");
            Bild("11_Match"); yield return 0.5f;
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
            Ruf(pause, "SetOpen", true); yield return 0.4f; Bild("12_Menue_Match"); yield return 0.4f; Ruf(pause, "SetOpen", false);
            MatchManager.Instance.ReturnAllToLobby(); yield return 2.5f;
            lobby.TryGetLocal(out ich);
            Schreibe($"Zurueck: {MatchManager.Instance.CurrentState}, Charakter {ich.character}, Ready {ich.ready}, Items {UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Length}, Lobby sichtbar {LobbyUI.IsVisible}");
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
