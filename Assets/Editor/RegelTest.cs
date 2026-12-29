#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using Phase = GameRules.Phase;
using Role = GameRules.Role;
using Trick = GameRules.Trick;

/// <summary>Spielt die Regeln durch. Runde 1: ich werde faelschlich gewaehlt (Hologramm), dann Flucht. Runde 2: ich bin gehackt, die KI gewinnt.</summary>
public static partial class AblaufTest
{
    private static GameRules R => GameRules.Instance;
    private static FPSController Ich => FPSController.LocalInstance;
    private static void Setze<T>(string feld, T wert) where T : unmanaged => ((NetworkVariable<T>)typeof(GameRules).GetField(feld, Alles).GetValue(R)).Value = wert;
    private static string Sitze() => string.Join(", ", Enumerable.Range(0, R.Count).Select(i => R.Get(i)).Select(s => $"{GameRules.NameOf(s.id)} K{s.chamber + 1} {s.role}{(s.alive ? "" : " tot")} Gas {s.gas:F0}"));
    private static Transform Leib(ulong id) => R.BodyOf(id);

    private static IEnumerator RegelLauf()
    {
        yield return 3f;
        string vorher = GameFlow.PlayerName; GameFlow.PlayerName = "Lena";
        GameFlow.Instance.CreateRoom(true);
        float ende = Time.realtimeSinceStartup + 90f; while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1f;
        LobbyManager lobby = LobbyManager.Instance; lobby.ChatReceived += (wer, was) => Schreibe($"[Chat] {GameRules.NameOf(wer)}: {was}"); LobbyUI ui = UnityEngine.Object.FindFirstObjectByType<LobbyUI>();
        lobby.SelectCharacter(1); yield return 0.4f;
        foreach (bool ton in new[] { false, true })
        {
            Sprite[] symbole = Feld<Sprite[]>(ui, ton ? "voiceIcons" : "danceIcons"); string[] namen = (string[])typeof(LobbyUI).GetField(ton ? "VoiceNames" : "DanceNames", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            for (int i = 0; i < 6; i++) { Feld<UnityEngine.UI.Image[]>(ui, "wheelIcons")[i].sprite = symbole[i]; Feld<UnityEngine.UI.Text[]>(ui, "wheelNames")[i].text = namen[i]; }
            Feld<GameObject>(ui, "wheel").SetActive(true); yield return 0.4f; Bild("60_Rad_" + (ton ? "Sounds" : "Tanz")); yield return 0.4f; Feld<GameObject>(ui, "wheel").SetActive(false);
        }
        for (int d = 0; d < 6; d++) { PlayerCharacter.Local.Dance(d); yield return 1.6f; Bild("61_Tanz" + d); yield return 0.5f; }
        for (int i = 0; i < 6; i++) { PlayerCharacter.Local.Voice(i); yield return 0.3f; }
        // Gehen, Rennen, Springen von der Seite
        Camera sk = new GameObject("Testkamera").AddComponent<Camera>(); sk.depth = 60; sk.nearClipPlane = 0.05f; sk.fieldOfView = 50f; CharacterController lc = Ich.GetComponent<CharacterController>(); FieldInfo hopp = typeof(FPSController).GetField("velocity", Alles);
        AudioSource fuss = Feld<AudioSource>(PlayerCharacter.Local, "feet"); Vector3 anfang = Ich.transform.position;
        foreach ((string was, float tempo) in new[] { ("Gehen", 3.3f), ("Rennen", 6.2f), ("Sprung", 0f) })
        {
            Ich.Teleport(anfang, Quaternion.Euler(0, 90, 0)); yield return 0.5f; float t = Time.realtimeSinceStartup, hoch = 0f; int bild = 0, frame = -1, schritte = 0; float gegangen = 0f;
            if (tempo == 0f) { hopp.SetValue(Ich, new Vector3(0, 4.4f, 0)); typeof(FPSController).GetProperty("IsJumping").SetValue(Ich, true); }
            while (Time.realtimeSinceStartup < t + 1.1f)
            {
                if (frame != Time.frameCount) { frame = Time.frameCount; if (tempo > 0f) lc.Move(Vector3.right * tempo * Time.deltaTime); float g = Feld<float>(PlayerCharacter.Local, "walked"); if (g < gegangen) schritte++; gegangen = g; }
                hoch = Mathf.Max(hoch, Ich.transform.position.y - anfang.y); sk.transform.position = Ich.transform.position + new Vector3(0.6f, 0.1f, -3f); sk.transform.LookAt(Ich.transform.position + Vector3.down * 0.1f);
                if (bild < 3 && Time.realtimeSinceStartup > t + (tempo > 0f ? 0.55f + bild * 0.18f : 0.12f + bild * 0.2f)) Bild($"61_{was}{bild++}");
                yield return 0f;
            }
            Schreibe($"{was}: {Feld<string>(PlayerCharacter.Local, "state")}, {schritte} Schritte in 1,1 s, hoch {hoch:F2} m, Ton {fuss != null}");
        }
        UnityEngine.Object.Destroy(sk.gameObject); Ich.Teleport(anfang, Quaternion.identity);

        for (int runde = 1; runde <= 2; runde++)
        {
            Schreibe($"===== Runde {runde}");
            lobby.SetReady(true);
            ende = Time.realtimeSinceStartup + 25f; while (MatchManager.Instance.CurrentState != MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.2f;
            yield return 2.5f;
            Schreibe($"Match {MatchManager.Instance.CurrentState}, Phase {R.CurrentPhase}: {Sitze()}"); if (R.CurrentPhase != Phase.Keys) yield break;
            R.TryGetLocal(out GameRules.Seat ich); Vector3 kammer = R.ChamberSpawn(ich.chamber);
            R.TestHack(runde == 2);
            Bild($"62_Kammer_R{runde}"); yield return 0.5f;
            { Pose stuhl = House.Instance.Chair(ich.chamber); Ich.Teleport(stuhl.position - stuhl.rotation * Vector3.forward * 1.1f + Vector3.up * 1.05f, stuhl.rotation); yield return 2f; Bild($"62_Bildschirme_R{runde}"); yield return 0.4f; }
            if (runde == 2) foreach (string s in new[] { "hallo wo seid ihr", "ich bin im lager :)", "hab meinen schluessel digga", "wer ist noch unten" }) { lobby.SendChat(s, s.Length / 5f); yield return 0.4f; }
            Vector3 vor = House.Instance.DoorFront(ich.chamber);
            Ich.Teleport(vor + Vector3.up * 1.05f + (vor - House.Instance.PortraitFront(ich.chamber)) * 0.2f, Quaternion.LookRotation(new Vector3(Mathf.Sign(kammer.x - vor.x), 0, 0))); yield return 1f; Bild($"63_Portrait_R{runde}"); yield return 0.4f;
            Schreibe($"Aus der Kammer: Tuer laesst sich noch oeffnen {UnityEngine.Object.FindObjectsByType<Door>(FindObjectsSortMode.None).First(x => x.name == $"Kammer_{ich.chamber + 1:00}_Tuer").CanInteract(Ich.gameObject)}");

            if (runde == 1) foreach ((string was, Vector3 von, Vector3 nach) in new[] { ("Leichen", new Vector3(17.5f, -2.25f, -19.2f), new Vector3(12f, -3f, -16.6f)), ("Trage", new Vector3(5.6f, -2.25f, -7.8f), new Vector3(8f, -2.8f, -9.3f)), ("Kontrollraum", new Vector3(2f, -2.25f, -20f), new Vector3(2f, -2.25f, -25f)) })
            { Ich.Teleport(von, Quaternion.LookRotation(new Vector3(nach.x - von.x, 0, nach.z - von.z))); yield return 2.5f; Bild("63_" + was); yield return 0.4f; }

            // Ich hole meinen Schluessel, die Testspieler suchen selbst
            foreach (ItemType art in new[] { ItemType.Key, ItemType.Flashlight, ItemType.Battery })
            {
                WorldItem ding = UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).First(x => x.ItemData.itemType == art);
                Ich.Teleport(ding.transform.position + Vector3.up, Quaternion.identity); yield return 0.4f; ding.Interact(Ich.gameObject); yield return 0.3f;
                Ruf(InventoryManager.LocalInstance, "ConfirmPlaceItem", Array.FindIndex(InventoryManager.LocalInstance.Slots, x => x.IsEmpty)); yield return 0.3f; InventoryManager.LocalInstance.SetInventoryOpen(false);
                Schreibe($"{art} aufgehoben: bereit {MatchManager.Instance.PlayersReady}, Strom weg {MatchManager.Instance.PowerOut}"); if (art == ItemType.Flashlight) { yield return 0.3f; Bild("64_Ziele"); yield return 0.3f; }
            }
            float t0 = Time.realtimeSinceStartup; ende = t0 + 260f; int gefunden = -1; float melden = 0f; int k = 0;
            while (!MatchManager.Instance.PowerOut && Time.realtimeSinceStartup < ende)
            {
                if (MatchManager.Instance.KeysFound != gefunden) { gefunden = MatchManager.Instance.KeysFound; Schreibe($"Schluessel {gefunden}/{R.Count}"); }
                if (Time.realtimeSinceStartup > melden)
                {
                    melden = Time.realtimeSinceStartup + 20f;
                    Schreibe("  Testspieler: " + string.Join(", ", UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).Select(b => $"{b.transform.position:F1} {(ItemSpawner.Instance.RoomAt(b.transform.position + Vector3.down) is int r && r >= 0 ? House.RoomName(r) : "-")}")));
                    if (runde == 1 && k < 4) { Bot b = UnityEngine.Object.FindFirstObjectByType<Bot>(); Ich.Teleport(b.transform.position - b.transform.forward * 1.6f, b.transform.rotation); yield return 0.3f; Bild("64_Testspieler" + k++); }
                }
                yield return 0.2f;
            }
            Schreibe($"Strom weg {MatchManager.Instance.PowerOut} nach {Time.realtimeSinceStartup - t0:F0}s");
            if (!MatchManager.Instance.PowerOut) { foreach (WorldItem w in UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Where(x => x.ItemData.itemType == ItemType.Key)) Schreibe($"  Schluessel liegt noch bei {w.transform.position:F1}"); MatchManager.Instance.SetPowerOut(true); }
            ende = Time.realtimeSinceStartup + 25f; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < ende) yield return 0.2f;
            yield return 1.5f; Schreibe($"Jagd: {Sitze()}, gehackt {GameRules.NameOf(R.HackedId)}"); Bild($"65_Jagd_R{runde}"); yield return 0.4f;
            typeof(MonsterSpawner).GetField("nextTime", Alles).SetValue(MonsterSpawner.Instance, float.MaxValue);

            IEnumerator teil = runde == 1 ? Hologramm() : Gehackt(); while (teil.MoveNext()) yield return teil.Current;
            { IEnumerator kl = Klick(new Vector2(512f * Screen.width / Screen.height, 883f)); while (kl.MoveNext()) yield return kl.Current; } yield return 0.3f; Schreibe($"Weiter gedrueckt: {R.Continued}");
            ende = Time.realtimeSinceStartup + 20f; while (MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.3f;
            yield return 2f; Schreibe($"Danach: {MatchManager.Instance.CurrentState}, Lobby {LobbyUI.IsVisible}, Spieler {lobby.Count}, Bots {UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).Length}, Phase {R.CurrentPhase}, Kamera an {Ich.GetComponentInChildren<Camera>(true).enabled}, blockiert {GameFlow.InputBlocked}");
            Bild($"79_Lobby_R{runde}"); yield return 0.5f;
        }
        GameFlow.PlayerName = vorher;
    }

    private static void Sitz(ulong id, Func<GameRules.Seat, GameRules.Seat> neu)
    {
        var liste = Feld<NetworkList<GameRules.Seat>>(R, "seats");
        for (int i = 0; i < liste.Count; i++) if (liste[i].id == id) liste[i] = neu(liste[i]);
    }
    private static GameRules.Seat Mein { get { R.TryGetLocal(out GameRules.Seat s); return s; } }
    private static IEnumerator Fps(string wo) { int f0 = Time.frameCount; float z0 = Time.realtimeSinceStartup; yield return 2f; Schreibe($"FPS {wo}: {(Time.frameCount - f0) / (Time.realtimeSinceStartup - z0):F0}"); }

    /// <summary>Alle Rollen mit den Testtasten: Lobby, Taenze, Abstimmung, Tod, Hologramm, gehackt, Gas, Endbildschirm.</summary>
    private static IEnumerator RollenLauf()
    {
        yield return 3f; IEnumerator u = Fps("Hauptmenue"); while (u.MoveNext()) yield return u.Current;
        string vorher = GameFlow.PlayerName; GameFlow.PlayerName = "Lena"; GameFlow.Instance.CreateRoom(true);
        float ende = Time.realtimeSinceStartup + 90f; while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 1f;
        LobbyManager lobby = LobbyManager.Instance; lobby.ChatReceived += (wer, was) => Schreibe($"[Chat] {GameRules.NameOf(wer)}: {was}"); lobby.SelectCharacter(1); yield return 1f; Bild("A0_Lobby"); yield return 0.4f;
        u = Fps("Lobby, " + SystemInfo.graphicsDeviceName + " Akku " + SystemInfo.batteryStatus); while (u.MoveNext()) yield return u.Current;
        // Taenze: Fuesse am Boden? Schritte?
        PlayerCharacter pc = PlayerCharacter.Local; Animator an = Feld<Animator>(pc, "animator"); Camera sk = new GameObject("Testkamera").AddComponent<Camera>(); sk.depth = 60; sk.nearClipPlane = 0.05f; sk.fieldOfView = 42f;
        for (int d = 0; d < 6; d++)
        {
            pc.Dance(d); yield return 0.7f; float bis = Time.realtimeSinceStartup + 6f, hoch = 0f, tief = 0f, roh = 0f; int taps = 0, n = 0, fr = -1; float letzter = 0f; bool foto = false;
            while (Time.realtimeSinceStartup < bis)
            {
                if (fr != Time.frameCount)
                {
                    fr = Time.frameCount; n++; float m = Mathf.Min((float)Ruf(pc, "SoleHeight", 0), (float)Ruf(pc, "SoleHeight", 2)); float g = Feld<float>(pc, "ground"); roh = Mathf.Max(roh, m); hoch = Mathf.Max(hoch, m + g); tief = Mathf.Min(tief, m + g);
                    float l = Feld<float[]>(pc, "lastTap").Max(); if (l > letzter) { if (letzter > 0f) taps++; letzter = l; }
                }
                sk.transform.position = Ich.transform.position + new Vector3(1.6f, -0.35f, 2.2f); sk.transform.LookAt(Ich.transform.position + Vector3.down * 0.3f); if (!foto && Time.realtimeSinceStartup > bis - 3f) { foto = true; Bild("A1_Tanz" + d); } yield return 0f;
            }
            Schreibe($"Tanz {d}: schwebte bis {roh * 100:F0} cm, jetzt {tief * 100:F0} bis {hoch * 100:F0} cm, {taps} Schritte in 6 s, {n} Bilder, laeuft {Feld<int>(pc, "dance") >= 0}");
        }
        UnityEngine.Object.Destroy(sk.gameObject); pc.Voice(3); yield return 0.3f; Bild("A2_Lautsprecher"); yield return 0.5f;
        var tonDaten = new float[1024];

        lobby.SetReady(true); yield return 0.6f; Bild("A3_Bereit"); ende = Time.realtimeSinceStartup + 25f; while (MatchManager.Instance.CurrentState != MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 2.5f;
        Bild("A4_Kammer"); yield return 0.4f; Vector3 kab = House.Instance.CabinFloor(Mein.chamber, false), platz = R.ChamberSpawn(Mein.chamber); Ich.Teleport(new Vector3(Mathf.Lerp(platz.x, kab.x, 0.35f), platz.y, kab.z), Quaternion.LookRotation(new Vector3(kab.x - platz.x, 0, 0))); yield return 0.6f; Bild("A5_Aufzug_zu"); yield return 0.4f;
        foreach (string s in new[] { "ey wo seid ihr", "bin im salon digga", "hab meinen schluessel xD", "kp wer das ist", "wer hat noch keine batterie", "ich glaub das ist viktoria haha", "is jemand oben" }) { lobby.SendChat(s, s.Length / 6f); yield return 0.25f; }

        // ---- normaler Spieler
        MatchManager.Instance.StartTest(Role.Active); ende = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < ende) yield return 0.1f; yield return 1f;
        Schreibe($"== Active: ich {Mein.role}, gehackt {GameRules.NameOf(R.HackedId)}, dunkel {MatchManager.Instance.IsDark}"); Ich.Teleport(House.Instance.PortraitFront(0) + Vector3.up * 1.05f, Quaternion.Euler(0, 90, 0)); Setze("voteOpensAt", 0f); yield return 1.2f;
        GameRules.Seat erster = Enumerable.Range(0, R.Count).Select(i => R.Get(i)).First(x => x.id != Mein.id && x.LooksActive); R.SetStamp(erster.id, Mein.chamber); PlayerStats.LocalInstance.ServerDamage(45f); yield return 1f; Bild("B1_Abstimmung"); yield return 0.4f; Schreibe($"Abstimmung noch {R.VoteClosesIn:F0}s, Leben {PlayerStats.LocalInstance.CurrentHealth.Value}");
        Setze("voteClosesAt", R.Now + 0.5f); yield return 1.5f; Schreibe($"Zeit um, eine Stimme gegen mich: gewaehlt {R.ChosenChamber} (meine {Mein.chamber})"); Ruf(R, "StopAllCoroutines"); typeof(GameRules).GetField("deciding", Alles).SetValue(R, false); Setze("chosenChamber", -1); for (int c = 0; c < 8; c++) DoorManager.Instance.SetChamber(c, false); Ruf(R, "ClearStamps"); Setze("voteOpensAt", R.Now + 9999f);
        // Alle Tueren
        Door nah = DoorManager.Instance.doors.Where(d => d != null && !d.locked && d.Chamber < 0).OrderBy(d => Mathf.Abs(d.Middle.y - 1.1f)).First(); Vector3 vor = nah.Middle + Vector3.ProjectOnPlane(ItemSpawner.Instance.RoomCenter(ItemSpawner.Instance.RoomAt(nah.Middle + Vector3.down)) - nah.Middle, Vector3.up).normalized * 2.4f; Ich.Teleport(new Vector3(vor.x, nah.Middle.y, vor.z), Quaternion.LookRotation(Vector3.ProjectOnPlane(nah.Middle - vor, Vector3.up))); FlashlightController.LocalInstance.GetType().GetMethod("SetFlashlightServerRpc", Alles).Invoke(FlashlightController.LocalInstance, new object[] { true, default(ServerRpcParams) }.Take(FlashlightController.LocalInstance.GetType().GetMethod("SetFlashlightServerRpc", Alles).GetParameters().Length).ToArray()); yield return 0.8f;
        DoorManager.Instance.SetOpen(nah.index, true); yield return 1f; DoorManager.Instance.SlamAll(); float weit = 0f, laut = 0f, von = Time.realtimeSinceStartup; int offen = 0; bool fo = false;
        while (Time.realtimeSinceStartup < von + 1.2f) { offen = Mathf.Max(offen, DoorManager.Instance.doors.Count(d => d != null && Mathf.Abs(Feld<float>(d, "currentProgress")) > 0.4f)); weit = Mathf.Max(weit, Mathf.Abs(Feld<float>(nah, "currentProgress"))); AudioListener.GetOutputData(tonDaten, 0); laut = Mathf.Max(laut, Mathf.Sqrt(tonDaten.Average(x => x * x))); if (!fo && Time.realtimeSinceStartup > von + 0.18f) { fo = true; Bild("B2_Tueren"); } yield return 0f; }
        Schreibe($"Alle Tueren: {offen} von {DoorManager.Instance.doors.Length} gleichzeitig offen, danach offen {DoorManager.Instance.doors.Count(d => d != null && (d.IsOpen || Mathf.Abs(Feld<float>(d, "currentProgress")) > 0.01f))}, laut {laut:F2}");
        // Lampen trotz Stromausfall
        House.Instance.PlayEffect(Trick.Lights, 0, Vector3.zero); int an1 = 0; laut = 0f; von = Time.realtimeSinceStartup; int fb = 0; while (Time.realtimeSinceStartup < von + 4f) { an1 = Mathf.Max(an1, HausLichter.Instance.lampen.Count(l => l != null && l.enabled)); AudioListener.GetOutputData(tonDaten, 0); laut = Mathf.Max(laut, Mathf.Sqrt(tonDaten.Average(x => x * x))); if (fb < 3 && Time.realtimeSinceStartup > von + 0.6f + fb * 0.4f) Bild("B3_Flackern" + fb++); yield return 0f; } yield return 3.2f; Schreibe($"Flackern im Dunkeln: bis zu {an1} Lampen, laut {laut:F2}, danach {HausLichter.Instance.lampen.Count(l => l != null && l.enabled)} an");
        House.Instance.PlayEffect(Trick.Noise, 1, Vector3.zero); laut = 0f; von = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup < von + 3f) { AudioListener.GetOutputData(tonDaten, 0); laut = Mathf.Max(laut, Mathf.Sqrt(tonDaten.Average(x => x * x))); yield return 0f; } Schreibe($"Geraeusch im ganzen Haus: laut {laut:F2}");
        // Lautsprecher ueber dem Kopf
        Bot bo = UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).First(); Ich.Teleport(bo.transform.position + bo.transform.forward * 2f, Quaternion.LookRotation(-bo.transform.forward)); bo.GetComponent<PlayerCharacter>().PlayVoice(0); yield return 0.35f; Ich.Teleport(bo.transform.position + bo.transform.forward * 2f, Quaternion.LookRotation(-bo.transform.forward)); yield return 0.25f; Bild("B4_Lautsprecher"); yield return 0.4f;
        // Nachschub
        foreach (WorldItem x in UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Where(x => x.ItemData.itemType == ItemType.Healing || x.ItemData.itemType == ItemType.Battery)) x.NetworkObject.Despawn(true); yield return 7f; Schreibe($"Nachschub: {UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Count(x => x.ItemData.itemType == ItemType.Healing)} Heilung, {UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Count(x => x.ItemData.itemType == ItemType.Battery)} Batterien");
        foreach (Vector3 ort in new[] { new Vector3(4f, -2.25f, -10f), new Vector3(2f, 1.15f, -12f) })
        {
            Ich.Teleport(ort, Quaternion.identity); yield return 1.5f; u = Fps($"im Haus dunkel, Hoehe {ort.y:F0}, Wald an {HausLichter.Instance.wald.activeSelf}"); while (u.MoveNext()) yield return u.Current;
        }
        { GameObject wd = HausLichter.Instance.wald; HausLichter.Instance.wald = null; wd.SetActive(false); u = Fps("Erdgeschoss ohne Wald"); while (u.MoveNext()) yield return u.Current; wd.SetActive(true); HausLichter.Instance.wald = wd; }
        // Draussen
        Ich.Teleport(new Vector3(20f, 1.15f, 7.5f), Quaternion.LookRotation(new Vector3(-0.1f, 0, 1f))); yield return 1.5f; Bild("B5_Wald"); u = Fps("Wald"); while (u.MoveNext()) yield return u.Current; Ich.Teleport(new Vector3(18.7f, 1.15f, 19f), Quaternion.LookRotation(Vector3.forward)); yield return 1f; Bild("B5_Weg"); yield return 0.4f;
        // Sterben
        Ich.Teleport(ItemSpawner.Instance.RandomFloorPoint(9) + Vector3.up * 1.05f, Quaternion.identity); yield return 0.6f; PlayerStats.LocalInstance.ServerDamage(1000f); yield return 2f; Bild("B6_Tot"); yield return 5f;
        Schreibe($"Gestorben: lebt {Mein.alive}, {Vector3.Distance(Ich.transform.position, R.ChamberSpawn(Mein.chamber)):F1} m vom Kammerplatz, Leichen {Feld<System.Collections.Generic.List<GameObject>>(House.Instance, "corpses").Count}, kann laufen {!PlayerStats.LocalInstance.IsDead}, Phase {R.CurrentPhase}"); Bild("B7_Geist_in_Kammer"); yield return 0.4f;
        if (R.CurrentPhase == Phase.Hunt) { RulesUI.Watch(true); yield return 2f; Bild("B8_Tot_schaut"); Schreibe($"Tot am Bildschirm {RulesUI.Watching}"); yield return 0.4f; RulesUI.Watch(false); Ich.Teleport(House.Instance.DoorFront(Mein.chamber) + Vector3.up * 1.05f, Quaternion.identity); yield return 1.6f; Schreibe($"Tot vor der Tuer: wieder {Vector3.Distance(Ich.transform.position, R.ChamberSpawn(Mein.chamber)):F1} m vom Kammerplatz"); }

        // ---- Hologramm
        MatchManager.Instance.StartTest(Role.Hologram); ende = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < ende) yield return 0.1f; yield return 2.5f;
        Schreibe($"== Hologramm: {Mein.role}, {Vector3.Distance(Ich.transform.position, R.ChamberSpawn(Mein.chamber)):F1} m vom Kammerplatz, tanzen {pc.CanDance}, Sounds {pc.CanSpeak}, Lampe {FlashlightController.LocalInstance.IsOn}"); Bild("C1_Hologramm_Kammer"); yield return 0.4f;
        Bot opf = UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).First(b => b.Identity != R.HackedId && R.TryGet(b.Identity, out GameRules.Seat x) && x.LooksActive);
        Sitz(Mein.id, x => { x.task = Trick.Noise; x.taskTarget = opf.Identity; x.taskUntil = R.Now + 90f; x.gas = 40f; return x; }); Ich.Teleport(opf.transform.position + new Vector3(0, 0.05f, 0) - opf.transform.forward * 14f, opf.transform.rotation); yield return 0.8f; Bild("C2_Zeiger"); yield return 0.4f;
        Ich.Teleport(opf.transform.position - opf.transform.forward * 2.5f, opf.transform.rotation); yield return 0.8f; Bild("C3_Im_Dunkeln"); Schreibe($"Vor dem Erschrecken sichtbar {Mein.visibleUntil > R.Now}, Staerke {Feld<float>(pc, "showing"):F1}"); yield return 0.4f; { Camera ak = new GameObject("Testkamera").AddComponent<Camera>(); ak.depth = 60; ak.nearClipPlane = 0.05f; ak.transform.position = Ich.transform.position + Ich.transform.forward * 2.2f + Vector3.up * 0.4f; ak.transform.LookAt(Ich.transform.position + Vector3.up * 0.1f); Bild("C4_Aussen_vorher"); yield return 0.3f; pc.Voice(2); yield return 0.8f; Bild("C4_Aussen_Schrei"); yield return 0.2f; UnityEngine.Object.Destroy(ak.gameObject); } Schreibe($"Sound gemacht: sichtbar {Mein.visibleUntil > R.Now}, Staerke {Feld<float>(pc, "showing"):F1}, Aufgabe erledigt {Mein.task == Trick.None}, Gas {Mein.gas:F0}"); yield return 5f; Schreibe($"5 s spaeter: Staerke {Feld<float>(pc, "showing"):F1}");
        Sitz(Mein.id, x => { x.task = Trick.Monster; x.taskTarget = opf.Identity; x.taskUntil = R.Now + 90f; return x; }); R.TrickServerRpc(Trick.Monster, -1); yield return 0.3f; Schreibe($"Monster von weit weg oder nah ({Vector3.Distance(opf.transform.position, Ich.transform.position):F0} m): erledigt {Mein.task == Trick.None}, '{Feld<string>(UnityEngine.Object.FindFirstObjectByType<RulesUI>(), "message")}'");
        Ich.Teleport(opf.transform.position - opf.transform.forward * 3f, opf.transform.rotation); yield return 5f; Ich.Teleport(opf.transform.position - opf.transform.forward * 3f, opf.transform.rotation); yield return 0.2f; R.TrickServerRpc(Trick.Monster, -1); yield return 1.2f; Schreibe($"Monster ganz nah: erledigt {Mein.task == Trick.None}, Monster da {Monster().Length}"); Bild("C5_Monster"); yield return 0.4f;

        // ---- gehackt
        MatchManager.Instance.StartTest(Role.Hacked); ende = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < ende) yield return 0.1f; yield return 2f;
        Schreibe($"== Gehackt: {Mein.role}, tanzen {pc.CanDance}, Sounds {pc.CanSpeak}, frei {GameRules.LocalIsFree}, Lampe zu sehen {FlashlightController.LocalInstance.Model.gameObject.activeSelf}"); foreach (float g in new[] { 25f, 85f }) { Sitz(Mein.id, x => { x.gas = g; return x; }); yield return 7f; Bild("D1_Gas" + (int)g); yield return 0.4f; }
        RulesUI rui = UnityEngine.Object.FindFirstObjectByType<RulesUI>(); RulesUI.Watch(true); GameRules.Seat ziel = Enumerable.Range(0, R.Count).Select(i => R.Get(i)).First(x => x.role == Role.Active && x.alive); Sitz(Mein.id, x => { x.gas = 45f; x.task = Trick.Monster; x.taskTarget = ziel.id; x.taskUntil = R.Now + 90f; return x; }); int zr = -1; ende = Time.realtimeSinceStartup + 20f; while (zr < 0 && Time.realtimeSinceStartup < ende) { zr = ItemSpawner.Instance.RoomAt(Leib(ziel.id).position + Vector3.down); yield return 0.2f; }
        int leerR = Enumerable.Range(0, 28).First(r => Enumerable.Range(0, R.Count).All(i => Leib(R.Get(i).id) == null || Vector3.Distance(Leib(R.Get(i).id).position, ItemSpawner.Instance.RoomCenter(r)) > 12f)); R.TrickServerRpc(Trick.Monster, leerR); yield return 0.3f; Schreibe($"Monster in leeres Zimmer: erledigt {Mein.task == Trick.None}, '{Feld<string>(rui, "message")}'"); Ruf(rui, "Select", zr); yield return 2.5f; Bild("D2_Pult"); zr = Mathf.Max(0, ItemSpawner.Instance.RoomAt(Leib(ziel.id).position + Vector3.down)); R.TrickServerRpc(Trick.Monster, zr); yield return 0.4f; Schreibe($"Monster zu {GameRules.NameOf(ziel.id)}: erledigt {Mein.task == Trick.None}, Gas {Mein.gas:F0}"); yield return 5f;
        foreach (Trick t in new[] { Trick.Lights, Trick.Noise, Trick.Door }) { Sitz(Mein.id, x => { x.task = t; x.taskTarget = GameRules.Nobody; x.taskUntil = R.Now + 60f; return x; }); R.TrickServerRpc(t, 0); yield return 0.3f; Schreibe($"{t}: erledigt {Mein.task == Trick.None}"); yield return 5.3f; }
        Bot ki = UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).First(b => b.Identity == R.HackedId); foreach (string f in new[] { "lena wo bist du?", "wer ist es??", "lena bist du die ki?", "hat jemand noch eine batterie?", "kommt mal alle her" }) { ki.StopAllCoroutines(); foreach (string fl in new[] { "writing", "typing" }) typeof(Bot).GetField(fl, Alles).SetValue(ki, false); Ruf(ki, "OnChat", 0UL + 5UL, f); Schreibe($"[Frage] {f}"); yield return 9f; } ki.StopAllCoroutines(); typeof(Bot).GetField("typing", Alles).SetValue(ki, false); typeof(Bot).GetField("writing", Alles).SetValue(ki, false); typeof(Bot).GetField("brain", Alles).SetValue(ki, ki.StartCoroutine((IEnumerator)Ruf(ki, "Think")));
        { var weg = new System.Collections.Generic.List<float>(); Vector3 lp = ki.transform.position; for (int i = 0; i < 100; i++) { yield return 0.2f; if (ki == null) break; weg.Add(Vector3.ProjectOnPlane(ki.transform.position - lp, Vector3.up).magnitude / 0.2f); lp = ki.transform.position; } Schreibe($"KI bewegt sich 20 s: steht {weg.Count(x => x < 0.4f) * 100 / weg.Count}%, geht {weg.Count(x => x >= 0.4f && x < 4.4f) * 100 / weg.Count}%, rennt {weg.Count(x => x >= 4.4f && x < 15f) * 100 / weg.Count}%"); }
        Sitz(Mein.id, x => { x.gas = 99.99f; return x; }); yield return 2f; RulesUI.Watch(false); yield return 5.5f; Schreibe($"Vergast: lebt {Mein.alive}, steht {!RulesUI.Watching}, laeuft {!PlayerStats.LocalInstance.IsDead}, Phase {R.CurrentPhase}"); Pose st = House.Instance.Chair(Mein.chamber); Vector3 seh = R.ChamberSpawn(Mein.chamber); Ich.Teleport(st.position + st.rotation * new Vector3(1.3f, 1.05f, -1.1f), Quaternion.LookRotation(st.rotation * new Vector3(-1.3f, 0f, 1.1f))); yield return 0.8f; Bild("D3_Eigene_Leiche"); yield return 0.4f;

        // ---- Ende
        if (R.CurrentPhase == Phase.Hunt) Ruf(R, "End", Phase.AiWon); yield return 1f; Bild("E1_Ende"); Schreibe($"Ende: {R.CurrentPhase}, Tasten gesperrt {GameFlow.InputBlocked}, Maus {Cursor.lockState}, Hinweise {Feld<UnityEngine.UI.Text>(UnityEngine.Object.FindFirstObjectByType<LobbyUI>(), "hintText").enabled}"); yield return 0.4f;
        { IEnumerator kl = Klick(new Vector2(512f * Screen.width / Screen.height, 883f)); while (kl.MoveNext()) yield return kl.Current; } yield return 3.5f; Schreibe($"Nach dem Knopf: {MatchManager.Instance.CurrentState}, Lobby {LobbyUI.IsVisible}, gesperrt {RulesUI.MatchOver}, Leichen {Feld<System.Collections.Generic.List<GameObject>>(House.Instance, "corpses").Count}"); Bild("E2_Lobby"); yield return 0.4f;
        GameFlow.PlayerName = vorher;
    }

    /// <summary>Was die KI schreiben wuerde, fuer drei erfundene Spieler.</summary>
    [MenuItem("Tools/Game/Test/KI Texte zeigen")]
    private static void Texte()
    {
        var b = new System.Text.StringBuilder();
        foreach ((string wer, string[] sagt) in new[] {
            ("Deutsch, locker", new[] { "ey wo seid ihr", "bin in der küche digga", "kp wer das ist xD", "hab mein key", "wer is noch unten", "ich glaub das is jan haha", "warte kurz", "jo komme", "is jemand am generator" }),
            ("Deutsch, ordentlich", new[] { "Hallo, wo seid ihr?", "Ich bin gerade in der Bibliothek.", "Ich habe meinen Schlüssel.", "Wer war vorhin alleine?", "Ich glaube, es ist Viktoria.", "Ich komme zu dir." }),
            ("English", new[] { "where r u guys", "im in the kitchen", "idk who it is lol", "got my key", "i think its jan", "omw", "can u come to the generator" }),
            ("noch nie geschrieben", new string[0]) })
        {
            b.AppendLine("== " + wer);
            foreach ((string lage, Mimic.Situation s) in new[] {
                ("Suche", new Mimic.Situation { room = -1, near = "Mila", other = "Tom", suspect = "Tom", phase = Phase.Keys }), ("dunkel", new Mimic.Situation { room = -1, other = "Tom", suspect = "Mila", phase = Phase.Hunt, dark = true }), ("Wahl", new Mimic.Situation { room = -1, near = "Tom", other = "Mila", suspect = "Mila", phase = Phase.Hunt, voteOpen = true }) })
            {
                var m = new Mimic(); foreach (string x in sagt) m.Read(x, x.Length / 5f);
                b.AppendLine($"  {lage}: " + string.Join(" | ", Enumerable.Range(0, 8).Select(_ => m.Chat(s) ?? "-")));
                if (lage == "Wahl") foreach (string f in new[] { "wo bist du?", "Lena bist du die ki?", "who is it?", "hast du deinen schlüssel?", "komm mal her", "warum bist du so leise?", "haha" }) b.AppendLine($"    {f} -> " + string.Join(" | ", Enumerable.Range(0, 3).Select(_ => m.Answer(f, f.StartsWith("Lena") || f.Contains("du"), s) ?? "(nichts)")));
            }
        }
        System.IO.File.WriteAllText("Logs/KI_Texte.txt", b.ToString());
    }

    private static IEnumerator Waehle(int kammer, string bild)
    {
        Setze("voteOpensAt", 0f); yield return 0.2f;
        Vector3 v = House.Instance.PortraitFront(kammer); Schreibe($"Waehle {kammer + 1}, noetig {R.StampsNeeded} von {R.Voters}");
        foreach (GameRules.Seat s in Enumerable.Range(0, R.Count).Select(i => R.Get(i)).Where(s => s.LooksActive && s.chamber != kammer).ToArray())
        {
            if (R.Stamps(kammer) >= R.StampsNeeded - 1 && bild != "") { yield return 0.8f; Bild(bild); yield return 0.4f; }
            if (R.ChosenChamber < 0) R.SetStamp(s.id, kammer); yield return 0.1f;
        }
    }

    private static IEnumerator Hologramm()
    {
        R.TryGetLocal(out GameRules.Seat ich);
        // Monster klaut den Schluessel, Falle, Spukzimmer
        PlayerStats leben = PlayerStats.LocalInstance; Schreibe($"Gesundheit {leben.CurrentHealth.Value:F0}");
        typeof(GameRules).GetField("monsterStealsKey", Alles).SetValue(R, 1f); R.MonsterHit(Ich.transform); yield return 0.8f;
        WorldItem[] neu = UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Where(x => x.ItemData.itemType == ItemType.Key).ToArray(); Bild("65_Schluessel_weg");
        Schreibe($"Monster getroffen: Gesundheit {leben.CurrentHealth.Value:F0}, Schluessel dabei {InventoryManager.LocalInstance.HasItemOfType(ItemType.Key)}, im Haus {neu.Length}"); yield return 0.4f;
        if (neu.Length > 0)
        {
            Ich.Teleport(neu[0].transform.position + Vector3.up, Quaternion.identity); yield return 0.4f; neu[0].Interact(Ich.gameObject); yield return 0.3f;
            Ruf(InventoryManager.LocalInstance, "ConfirmPlaceItem", Array.FindIndex(InventoryManager.LocalInstance.Slots, x => x.IsEmpty)); yield return 0.3f; InventoryManager.LocalInstance.SetInventoryOpen(false);
            Schreibe($"Wieder aufgehoben: {InventoryManager.LocalInstance.HasItemOfType(ItemType.Key)}");
        }
        int spuk = Feld<System.Collections.Generic.List<int>>(R, "haunted")[0]; Ich.Teleport(ItemSpawner.Instance.RandomFloorPoint(spuk) + Vector3.up * 1.05f, Quaternion.identity); float h0 = leben.CurrentHealth.Value; yield return 4f; Schreibe($"4 s im Spukzimmer {House.RoomName(spuk)}: Gesundheit {h0:F1} -> {leben.CurrentHealth.Value:F1}"); Bild("65_Spuk"); yield return 0.4f;

        // Ein Fehler: die anderen stempeln mich
        Vector3 v = House.Instance.PortraitFront(ich.chamber), zu = v - House.Instance.DoorFront(ich.chamber);
        Ich.Teleport(v + Vector3.up * 1.05f, Quaternion.LookRotation(new Vector3(-Mathf.Sign(v.x - R.ChamberSpawn(ich.chamber).x), 0, 0))); Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", true);
        IEnumerator w = Waehle(ich.chamber, "66_Stempel"); while (w.MoveNext()) yield return w.Current;
        yield return 3.6f; Ich.Teleport(v + Vector3.up * 1.05f - zu * 0.6f, Ich.transform.rotation); yield return 0.6f; Bild("67_Gruen_offen"); yield return 3f;
        Schreibe($"Nach der falschen Wahl: {Sitze()}, Fehler {R.Mistakes}, frei {GameRules.LocalIsFree}"); Bild("68_Ich_Hologramm"); yield return 0.4f;

        Camera kk = new GameObject("Testkamera").AddComponent<Camera>(); kk.depth = 60; kk.nearClipPlane = 0.05f; Vector3 bett = R.ChamberSpawn(ich.chamber);
        Pose stuhl = House.Instance.Chair(ich.chamber); kk.transform.position = stuhl.position + stuhl.rotation * new Vector3(1.3f, 1.5f, -0.9f); kk.transform.LookAt(stuhl.position + Vector3.up * 0.75f); yield return 0.5f; Bild("68_Mein_Koerper"); yield return 0.4f; UnityEngine.Object.Destroy(kk.gameObject);

        // An den Bildschirmen und von dort in ein Zimmer
        RulesUI rui = UnityEngine.Object.FindFirstObjectByType<RulesUI>();  RulesUI.Watch(true); yield return 3f; Schreibe($"Zuhause: {Vector3.Distance(Ich.transform.position, R.ChamberSpawn(ich.chamber)):F1} m vom Kammerplatz, schaut {RulesUI.Watching}"); Bild("71_Geist_Bildschirme"); yield return 0.4f;
        Ruf(rui, "Select", 9); yield return 0.3f; { IEnumerator kl = Klick(new Vector2(1024f * Screen.width / Screen.height - 230f, 293f)); while (kl.MoveNext()) yield return kl.Current; } yield return 2f; int wo = ItemSpawner.Instance.RoomAt(Ich.transform.position + Vector3.down);
        Schreibe($"Erschienen in {(wo < 0 ? "-" : House.RoomName(wo))} (gewaehlt study), schaut {RulesUI.Watching}"); Bild("71_Geist_im_Zimmer"); yield return 0.4f;

        // Jetzt der Richtige
        R.TryGet(R.HackedId, out GameRules.Seat ki); w = Waehle(ki.chamber, ""); while (w.MoveNext()) yield return w.Current;
        ende2 = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase == Phase.Hunt && Time.realtimeSinceStartup < ende2) yield return 0.2f; yield return 1f;
        R.TryGetLocal(out ich); Schreibe($"Phase {R.CurrentPhase}: {Sitze()}, ich {Vector3.Distance(Ich.transform.position, R.ChamberSpawn(ich.chamber)):F1} m vom Kammerplatz, Schluessel dabei {InventoryManager.LocalInstance.HasItemOfType(ItemType.Key)}"); Bild("72_Flucht"); yield return 0.4f;
        if (R.CurrentPhase != Phase.Escape) yield break;
        House.Fixture schalter = UnityEngine.Object.FindObjectsByType<House.Fixture>(FindObjectsSortMode.None).First(x => x.kind == House.Fixture.Kind.ElevatorSwitch && x.chamber == ich.chamber);
        Vector3 kabine = House.Instance.CabinFloor(ich.chamber, false), davor = R.ChamberSpawn(ich.chamber);
        Ich.Teleport(new Vector3(davor.x, davor.y, kabine.z), Quaternion.LookRotation(new Vector3(kabine.x - davor.x, 0, 0))); yield return 0.3f;
        schalter.Interact(Ich.gameObject); yield return 2f; Schreibe($"Aufzug {R.Elevator(ich.chamber)}"); Bild("73_Aufzug_offen"); yield return 0.3f;
        // wirklich hineingehen
        CharacterController cc = Ich.GetComponent<CharacterController>(); ende2 = Time.realtimeSinceStartup + 6f; int f = -1;
        while (R.Elevator(ich.chamber) == 1 && Time.realtimeSinceStartup < ende2) { if (f != Time.frameCount) { f = Time.frameCount; Vector3 d = kabine - Ich.transform.position; d.y = 0; if (d.magnitude > 0.15f) cc.Move(d.normalized * 2f * Time.deltaTime); } yield return 0f; }
        Schreibe($"In der Kabine {Ich.transform.position:F1}, Aufzug {R.Elevator(ich.chamber)}"); yield return 3f; Bild("74_Kabine"); yield return 5f;
        Schreibe($"Unten {Ich.transform.position:F1}, Aufzug {R.Elevator(ich.chamber)}, in der Halle {House.IsInHall(Ich.transform.position)}"); Bild("75_Unten"); yield return 0.4f;
        t1 = Time.realtimeSinceStartup; ende2 = t1 + 130f; while (!R.ExitOpen && R.CurrentPhase == Phase.Escape && Time.realtimeSinceStartup < ende2) yield return 0.3f;
        Schreibe($"Ausgang offen {R.ExitOpen} nach {Time.realtimeSinceStartup - t1:F0}s, Testspieler {string.Join(", ", UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).Select(b => b.transform.position.ToString("F1")))}");
        Ich.Teleport(House.Instance.HallMiddle + Vector3.up * 1.05f, Quaternion.identity); yield return 0.1f; Transform tuer = GameObject.Find("Ausgangstuer_L").transform; Vector3 hin = tuer.GetComponent<Renderer>().bounds.center - Ich.transform.position; hin.y = 0; Ich.Teleport(Ich.transform.position, Quaternion.LookRotation(hin)); yield return 2.6f; Bild("76_Ausgang"); yield return 0.4f;
        ende2 = Time.realtimeSinceStartup + 25f; while (Time.realtimeSinceStartup < ende2 && R.CurrentPhase == Phase.Escape && !Enumerable.Range(0, R.Count).Any(i => R.Get(i).role == Role.Escaped)) yield return 0.3f;
        Schreibe("Vor meinem Ziel: " + Sitze()); Ich.Teleport(House.Goal + Vector3.up * 1.05f, Quaternion.identity); yield return 1.5f; Bild("77_Draussen");
        ende2 = Time.realtimeSinceStartup + 70f; while (R.CurrentPhase == Phase.Escape && Time.realtimeSinceStartup < ende2) yield return 0.3f;
        yield return 1f; Schreibe($"Ende {R.CurrentPhase}: {Sitze()}"); Bild("78_Ende_gut"); yield return 0.4f;
    }
    private static float ende2, t1;

    /// <summary>Echter Mausklick, Masse wie im Spiel (Hoehe 1024).</summary>
    private static IEnumerator Klick(Vector2 p)
    {
        p *= Screen.height / 1024f;
        foreach (EventType art in new[] { EventType.MouseMove, EventType.MouseDown, EventType.MouseUp }) { EditorGUIUtility.QueueGameViewInputEvent(new Event { type = art, button = 0, mousePosition = p }); yield return 0.12f; }
    }

    private static IEnumerator Gehackt()
    {
        yield return 1f; R.TryGetLocal(out GameRules.Seat ich);
        Bot ki = UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).First(b => Vector3.Distance(b.transform.position, Leib(R.HackedId).position) < 0.1f);
        Schreibe($"Ich {Ich.transform.position:F1} ({Vector3.Distance(Ich.transform.position, R.ChamberSpawn(ich.chamber)):F1} m vom Kammerplatz), die KI als ich bei {ki.transform.position:F1}, frei {GameRules.LocalIsFree}"); Bild("80_Gehackt"); yield return 0.4f;
        House.Fixture schirm = UnityEngine.Object.FindObjectsByType<House.Fixture>(FindObjectsSortMode.None).First(x => x.kind == House.Fixture.Kind.Screens && x.chamber == ich.chamber);
        Schreibe($"Bildschirm benutzbar {schirm.CanInteract(Ich.gameObject)}"); schirm.Interact(Ich.gameObject); yield return 0.6f; Schreibe($"Schaut {RulesUI.Watching}"); Bild("81_Kamera0"); yield return 0.3f;
        RulesUI rui = UnityEngine.Object.FindFirstObjectByType<RulesUI>();
        RulesUI.Watch(false); yield return 0.2f; RulesUI.Watch(true); RulesUI.Watch(false); Schreibe($"E im selben Moment nochmal: schaut noch {RulesUI.Watching}"); yield return 0.2f;
        foreach (int r in new[] { 3, 9, 21 }) { Ruf(rui, "Select", r); yield return 3f; Bild("81_Wand" + r); Schreibe($"Kamerawand {r}: FPS {1f / Time.smoothDeltaTime:F0}, Maus {Cursor.lockState}"); yield return 0.4f; }
        // Mit der Maus: Kamera waehlen (dritte in der oberen Reihe), nochmal = gross, dann Knopf 2
        float b = 1024f * Screen.width / Screen.height, zelle = (b - 500f - 3 * 14f) / 4f;
        foreach (Vector2 p in new[] { new Vector2(40f + 2.5f * zelle + 28f, 160f), new Vector2(40f + 2.5f * zelle + 28f, 160f) }) { IEnumerator kl = Klick(p); while (kl.MoveNext()) yield return kl.Current; Schreibe($"Klick auf Kamera: Raum {House.RoomName(Feld<int>(rui, "room"))}, gross {Feld<bool>(rui, "enlarged")}"); }
        yield return 1f; Bild("81_Gross"); yield return 0.4f; { IEnumerator kl = Klick(new Vector2(400f, 400f)); while (kl.MoveNext()) yield return kl.Current; }
        { IEnumerator kl = Klick(new Vector2(b - 230f, 236f + 68f + 29f)); while (kl.MoveNext()) yield return kl.Current; } Schreibe($"Klick auf Knopf 2: naechster Trick in {Feld<float>(rui, "trickReady") - Time.time:F1}s, Meldung '{Feld<string>(rui, "message")}'"); Bild("81_Knopf"); yield return 5.5f;
        ende2 = Time.realtimeSinceStartup + 40f; while (R.TryGetLocal(out ich) && ich.task == Trick.None && Time.realtimeSinceStartup < ende2) yield return 0.2f;
        if (ich.task == Trick.Monster) { int wo = ItemSpawner.Instance.RoomAt(Leib(ich.taskTarget).position + Vector3.down); if (wo >= 0) Ruf(rui, "Select", wo); }
        Schreibe($"Verlangt {ich.task} {(ich.taskTarget == GameRules.Nobody ? "" : GameRules.NameOf(ich.taskTarget))}"); yield return 1f; Bild("81_Aufgabe"); yield return 0.3f;
        { IEnumerator kl = Klick(new Vector2(b - 230f, 236f + 68f * Array.IndexOf(GameRules.Tricks(Role.Hacked), ich.task) + 29f)); while (kl.MoveNext()) yield return kl.Current; } yield return 0.4f; R.TryGetLocal(out ich); Schreibe($"Markierten Knopf geklickt: Aufgabe erledigt {ich.task == Trick.None}"); yield return 5.5f;
        foreach (string s in new[] { "Lena wo bist du?", "wer ist die ki??", "hast du deinen schlüssel?", "kommt mal her" }) { Ruf(ki, "OnChat", GameRules.FirstBotId, s); yield return 4f; }
        // Der KI zusehen
        ItemSpawner orte = ItemSpawner.Instance;
        for (int i = 0; i < 3; i++) { yield return 5f; int r = orte.RoomAt(ki.transform.position + Vector3.down); Schreibe($"KI bei {ki.transform.position:F1} {(r < 0 ? "-" : House.RoomName(r))}"); if (r >= 0) { Ruf(rui, "Select", r); yield return 0.3f; Bild("82_KI" + i); yield return 0.3f; } }
        Schreibe($"Offene Kammertueren: {UnityEngine.Object.FindObjectsByType<Door>(FindObjectsSortMode.None).Count(d => d.Chamber >= 0 && d.IsOpen)}");
        foreach (Trick t in GameRules.Tricks(Role.Hacked)) { R.TrickServerRpc(t, 9); Ruf(rui, "Select", 9); yield return 1f; if (t == Trick.Monster) Bild("83_Monster"); yield return 5.2f; Schreibe($"Trick {t} gemacht"); }
        // Eine Aufgabe verpassen
        ende2 = Time.realtimeSinceStartup + 40f; while (R.TryGetLocal(out ich) && ich.task == Trick.None && Time.realtimeSinceStartup < ende2) yield return 0.2f;
        var liste = Feld<NetworkList<GameRules.Seat>>(R, "seats"); for (int i = 0; i < liste.Count; i++) if (liste[i].id == ich.id) { GameRules.Seat s = liste[i]; s.taskUntil = R.Now + 1f; liste[i] = s; }
        float luft = ich.gas; yield return 2f; R.TryGetLocal(out ich); Schreibe($"Aufgabe verpasst: Gas {luft:F0} -> {ich.gas:F0}");
        RulesUI.Watch(false); yield return 0.4f; Schreibe($"Aufgestanden: schaut {RulesUI.Watching}, Kamera {Ich.GetComponentInChildren<Camera>(true).enabled}");

        // Falsche Wahl: ein Testspieler wird Hologramm
        GameRules.Seat opfer = Enumerable.Range(0, R.Count).Select(i => R.Get(i)).First(s => s.role == Role.Active);
        IEnumerator w = Waehle(opfer.chamber, ""); while (w.MoveNext()) yield return w.Current;
        ende2 = Time.realtimeSinceStartup + 12f; while (R.Mistakes == 0 && Time.realtimeSinceStartup < ende2) yield return 0.2f; yield return 1f; Schreibe(Sitze());
        Transform h = Leib(opfer.id); Camera k = new GameObject("Testkamera").AddComponent<Camera>(); k.depth = 60; k.nearClipPlane = 0.05f;
        for (int i = 0; i < 3; i++)
        {
            float bis = Time.realtimeSinceStartup + 0.9f; while (Time.realtimeSinceStartup < bis) { k.transform.position = h.position + h.forward * 2.2f + Vector3.up * 0.5f; k.transform.LookAt(h.position + Vector3.up * 0.1f); yield return 0f; }
            Bild("85_Bot_Hologramm" + i); yield return 0.1f;
        }
        Vector3 bett = R.ChamberSpawn(opfer.chamber); k.transform.position = bett + new Vector3(-Mathf.Sign(bett.x - 1.99f) * 1.6f, 0.9f, 0.6f); k.transform.LookAt(bett + Vector3.down * 0.9f); yield return 0.4f; Bild("86_Koerper_in_Kammer"); yield return 0.3f; UnityEngine.Object.Destroy(k.gameObject);

        // Unentschieden
        yield return 3f; Setze("voteOpensAt", 0f); GameRules.Seat[] rest = Enumerable.Range(0, R.Count).Select(i => R.Get(i)).Where(s => s.LooksActive).ToArray();
        for (int i = 0; i < rest.Length; i++) R.SetStamp(rest[i].id, rest[(i + 1) % rest.Length].chamber); yield return 0.5f; Schreibe($"Unentschieden bei {rest.Length}: naechste Wahl in {R.VoteOpensIn:F0}s");
        // Noch ein Fehler: die KI gewinnt
        opfer = Enumerable.Range(0, R.Count).Select(i => R.Get(i)).First(s => s.role == Role.Active); w = Waehle(opfer.chamber, ""); while (w.MoveNext()) yield return w.Current;
        ende2 = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase == Phase.Hunt && Time.realtimeSinceStartup < ende2) yield return 0.2f; yield return 1f;
        Schreibe($"Ende {R.CurrentPhase}: {Sitze()}"); Bild("87_Ende_KI"); yield return 0.4f;
    }
}
#endif
