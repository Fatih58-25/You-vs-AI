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
    private static string Sitze() => string.Join(", ", Enumerable.Range(0, R.Count).Select(i => R.Get(i)).Select(s => $"{GameRules.NameOf(s.id)} K{s.chamber + 1} {s.role}{(s.alive ? "" : " tot")} Luft {s.oxygen:F0}"));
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
        Camera sk = new GameObject("Testkamera").AddComponent<Camera>(); sk.depth = 60; sk.nearClipPlane = 0.05f; sk.fieldOfView = 50f; CharacterController lc = Ich.GetComponent<CharacterController>(); FieldInfo drei = typeof(PlayerCharacter).GetField("thirdPerson", Alles), hopp = typeof(FPSController).GetField("velocity", Alles); drei.SetValue(PlayerCharacter.Local, true);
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
        drei.SetValue(PlayerCharacter.Local, false); UnityEngine.Object.Destroy(sk.gameObject); Ich.Teleport(anfang, Quaternion.identity);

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
            if (runde == 2) foreach (string s in new[] { "hallo wo seid ihr", "Ich bin im Keller :)", "hab was gefunden" }) { lobby.SendChat(s); yield return 0.4f; }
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
            ende = Time.realtimeSinceStartup + 40f; while (MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.3f;
            yield return 2f; Schreibe($"Danach: {MatchManager.Instance.CurrentState}, Lobby {LobbyUI.IsVisible}, Spieler {lobby.Count}, Bots {UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).Length}, Phase {R.CurrentPhase}, Kamera an {Ich.GetComponentInChildren<Camera>(true).enabled}, blockiert {GameFlow.InputBlocked}");
            Bild($"79_Lobby_R{runde}"); yield return 0.5f;
        }
        GameFlow.PlayerName = vorher;
    }

    /// <summary>Die Testtasten: normaler Spieler, gehackt, Hologramm, und was es dabei zu sehen gibt.</summary>
    private static IEnumerator RollenLauf()
    {
        yield return 3f; { int f0 = Time.frameCount; float z0 = Time.realtimeSinceStartup; yield return 2f; Schreibe($"Hauptmenue: {(Time.frameCount - f0) / (Time.realtimeSinceStartup - z0):F0} FPS"); } string vorher = GameFlow.PlayerName; GameFlow.PlayerName = "Lena"; GameFlow.Instance.CreateRoom(true);
        float ende = Time.realtimeSinceStartup + 90f; while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 1f;
        LobbyManager lobby = LobbyManager.Instance; lobby.SelectCharacter(1); yield return 0.6f;
        Camera sk = new GameObject("Testkamera").AddComponent<Camera>(); sk.depth = 60; sk.nearClipPlane = 0.05f; sk.fieldOfView = 50f; CharacterController lc = Ich.GetComponent<CharacterController>(); FieldInfo drei = typeof(PlayerCharacter).GetField("thirdPerson", Alles); drei.SetValue(PlayerCharacter.Local, true); Vector3 anfang = Ich.transform.position; var ton = new float[1024];
        { int f0 = Time.frameCount; float z0 = Time.realtimeSinceStartup; yield return 2f; Schreibe($"Lobby: {(Time.frameCount - f0) / (Time.realtimeSinceStartup - z0):F0} FPS, {SystemInfo.graphicsDeviceName}, Akku {SystemInfo.batteryStatus} {SystemInfo.batteryLevel}");
        }
        ShadowQuality sq = QualitySettings.shadows; QualitySettings.shadows = ShadowQuality.Disable; AudioSource[] musik = UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None).Where(x => x.isPlaying).ToArray(); foreach (AudioSource x in musik) x.mute = true;
        foreach ((string was, float tempo) in new[] { ("Stehen", 0f), ("Gehen", 3.3f), ("Rennen", 5.8f) })
        {
            Ich.Teleport(new Vector3(-3f, -3.88f, 8f), Quaternion.Euler(0, 90, 0)); yield return 0.8f; int klingt = 0; float t = Time.realtimeSinceStartup, laut = 0f; int bild = 0, frame = -1;
            while (Time.realtimeSinceStartup < t + 1.15f)
            {
                if (frame != Time.frameCount) { frame = Time.frameCount; lc.Move(Vector3.right * tempo * Time.deltaTime); AudioListener.GetOutputData(ton, 0); laut = Mathf.Max(laut, Mathf.Sqrt(ton.Average(x => x * x))); if (Feld<AudioSource>(PlayerCharacter.Local, "feet").isPlaying) klingt++; }
                sk.transform.position = Ich.transform.position + new Vector3(0.4f, 0.1f, -2.4f); sk.transform.LookAt(Ich.transform.position + Vector3.down * 0.1f);
                if (tempo > 5f && bild < 4 && Time.realtimeSinceStartup > t + 0.35f + bild * 0.13f) Bild("90_Rennen" + bild++); yield return 0f;
            }
            Schreibe($"{was}: Lautstaerke hoechstens {laut:F3}, Weg {Ich.transform.position.x + 1f:F1} m, Schritt klingt in {klingt} Bildern, {Feld<string>(PlayerCharacter.Local, "state")}, Clip {Feld<AudioClip>(PlayerCharacter.Local, "footstep")}, Lautstaerke gesamt {AudioListener.volume}, Ohr {UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None).Count(l => l.isActiveAndEnabled)}, stumm {EditorUtility.audioMasterMute}");
        }
        QualitySettings.shadows = sq; foreach (AudioSource x in musik) x.mute = false; drei.SetValue(PlayerCharacter.Local, false); sk.enabled = false; Ich.Teleport(anfang, Quaternion.identity);
        lobby.SetReady(true); ende = Time.realtimeSinceStartup + 25f; while (MatchManager.Instance.CurrentState != MatchManager.MatchState.Playing && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 2.5f;
        Ich.Teleport(new Vector3(2f, -2.25f, -22.9f), Quaternion.Euler(-8f, 180f, 0)); yield return 4f; Bild("91_Wand_an"); yield return 0.4f;
        Ich.Teleport(new Vector3(13.2f, -2.25f, -17.0f), Quaternion.LookRotation(new Vector3(1.8f, 0, -1.2f))); yield return 1.2f; Bild("94_Hell_ruhig"); yield return 0.4f; Ich.Teleport(new Vector3(13.6f, -2.25f, -17.9f), Quaternion.LookRotation(new Vector3(1.4f, 0, 0.1f))); for (int i = 0; i < 4; i++) { yield return 0.45f; Bild("94_Hell" + i); }
        foreach (Role rolle in new[] { Role.Active, Role.Hacked, Role.Hologram, Role.Active })
        {
            MatchManager.Instance.StartTest(rolle); float t = Time.realtimeSinceStartup; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < t + 15f) yield return 0.1f; yield return 1.5f; R.TryGetLocal(out GameRules.Seat ich);
            Schreibe($"== {rolle}: nach {Time.realtimeSinceStartup - t:F1}s, ich {ich.role} (richtig {ich.role == rolle}), gehackt {GameRules.NameOf(R.HackedId)}, dunkel {MatchManager.Instance.IsDark}, Schluessel {InventoryManager.LocalInstance.HasItemOfType(ItemType.Key)}, Lampe {InventoryManager.LocalInstance.HasItemOfType(ItemType.Flashlight)}, Batterie {InventoryManager.LocalInstance.HasItemOfType(ItemType.Battery)}, Bots {UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).Length}: {Sitze()}"); Bild("92_Rolle_" + rolle); yield return 0.4f;
            R.TryGet(R.HackedId, out GameRules.Seat ki);
            if (rolle == Role.Active && sk != null)
            {
                Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", true); Ich.Teleport(new Vector3(2f, -2.25f, -22.9f), Quaternion.Euler(0f, 180f, 0)); yield return 3f; Bild("91_Wand_dunkel"); yield return 0.4f;
                // Wer sitzt in den Kammern?
                sk.enabled = true; Pose st = House.Instance.Chair(ki.chamber); sk.transform.position = st.position + st.rotation * new Vector3(1.4f, 1.5f, 0.9f); sk.transform.LookAt(st.position + Vector3.up * 0.75f); yield return 0.6f; Bild("93_Gehackter_sitzt"); yield return 0.4f; sk.enabled = false; UnityEngine.Object.Destroy(sk.gameObject);
                // Leiche: langsam hingehen
                Ich.Teleport(new Vector3(13.2f, -2.25f, -17.0f), Quaternion.LookRotation(new Vector3(1.8f, 0, -1.2f))); yield return 1.2f; Bild("94_Leiche_ruhig"); yield return 0.4f;
                Vector3 zu = new Vector3(14.1f, -2.25f, -17.9f); Ich.Teleport(zu, Quaternion.LookRotation(new Vector3(14.99f - zu.x, 0, -18.1f - zu.z))); for (int i = 0; i < 5; i++) { yield return i == 0 ? 0.12f : 0.35f; Bild("94_Leiche" + i); } yield return 2.5f; Bild("94_Leiche_wieder"); yield return 0.3f;
                // Monster zaehlen (stehen in der Bibliothek)
                Ich.Teleport(ItemSpawner.Instance.RandomFloorPoint(8) + Vector3.up * 1.05f, Quaternion.identity); int gesehen = 0; bool da = false; float bis = Time.realtimeSinceStartup + 75f; while (Time.realtimeSinceStartup < bis) { bool jetzt = Monster().Any(m => m.parent == null); if (jetzt && !da) { gesehen++; Ich.Teleport(Ich.transform.position, Quaternion.LookRotation(Vector3.ProjectOnPlane(Monster().First(m => m.parent == null).position - Ich.transform.position, Vector3.up))); yield return 1.2f; Bild("95_Monster" + gesehen % 4); } da = jetzt; yield return 0.2f; } Schreibe($"Monster in 75 s: {gesehen}");
            }
            else if (rolle == Role.Active)
            {
                Vector3 vor = House.Instance.DoorFront(ki.chamber); Pose st = House.Instance.Chair(ki.chamber); Ich.Teleport(vor + Vector3.up * 1.05f, Quaternion.LookRotation(Vector3.ProjectOnPlane(st.position - vor, Vector3.up))); Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", true);
                IEnumerator w = Waehle(ki.chamber, ""); while (w.MoveNext()) yield return w.Current; yield return 4f; Bild("96_Tuer_offen"); yield return 4f; Schreibe($"Danach Phase {R.CurrentPhase}: {Sitze()}");
            }
            else { yield return 2f; if (rolle == Role.Hacked) { RulesUI.Watch(true); yield return 2f; Bild("92_Gehackt_schaut"); yield return 0.3f; } }
        }
        GameFlow.PlayerName = vorher;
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
        Feld<System.Collections.Generic.List<Vector3>>(R, "traps").Add(Ich.transform.position + Vector3.down); yield return 0.8f; Schreibe($"Falle: Gesundheit {leben.CurrentHealth.Value:F0}");
        int spuk = Feld<System.Collections.Generic.List<int>>(R, "haunted")[0]; Ich.Teleport(ItemSpawner.Instance.RandomFloorPoint(spuk) + Vector3.up * 1.05f, Quaternion.identity); float h0 = leben.CurrentHealth.Value; yield return 4f; Schreibe($"4 s im Spukzimmer {House.RoomName(spuk)}: Gesundheit {h0:F1} -> {leben.CurrentHealth.Value:F1}"); Bild("65_Spuk"); yield return 0.4f;

        // Ein Fehler: die anderen stempeln mich
        Vector3 v = House.Instance.PortraitFront(ich.chamber), zu = v - House.Instance.DoorFront(ich.chamber);
        Ich.Teleport(v + Vector3.up * 1.05f, Quaternion.LookRotation(new Vector3(-Mathf.Sign(v.x - R.ChamberSpawn(ich.chamber).x), 0, 0))); Ruf(FlashlightController.LocalInstance, "SetFlashlightServerRpc", true);
        IEnumerator w = Waehle(ich.chamber, "66_Stempel"); while (w.MoveNext()) yield return w.Current;
        yield return 3.6f; Ich.Teleport(v + Vector3.up * 1.05f - zu * 0.6f, Ich.transform.rotation); yield return 0.6f; Bild("67_Gruen_offen"); yield return 3f;
        Schreibe($"Nach der falschen Wahl: {Sitze()}, Fehler {R.Mistakes}, frei {GameRules.LocalIsFree}"); Bild("68_Ich_Hologramm"); yield return 0.4f;

        Camera kk = new GameObject("Testkamera").AddComponent<Camera>(); kk.depth = 60; kk.nearClipPlane = 0.05f; Vector3 bett = R.ChamberSpawn(ich.chamber);
        Pose stuhl = House.Instance.Chair(ich.chamber); kk.transform.position = stuhl.position + stuhl.rotation * new Vector3(1.3f, 1.5f, -0.9f); kk.transform.LookAt(stuhl.position + Vector3.up * 0.75f); yield return 0.5f; Bild("68_Mein_Koerper"); yield return 0.4f; UnityEngine.Object.Destroy(kk.gameObject);

        // Von aussen ansehen
        Camera k = new GameObject("Testkamera").AddComponent<Camera>(); k.depth = 60; k.nearClipPlane = 0.05f; k.targetDisplay = 0;
        Vector3 mitte = ItemSpawner.Instance.RoomCenter(Array.IndexOf(ItemSpawner.Instance.roomNames, "Salon"));
        Vector3 platz = ItemSpawner.Instance.points.Where((p, i) => !ItemSpawner.Instance.pointOnFurniture[i]).OrderBy(p => Vector3.Distance(p, mitte)).First();
        Ich.Teleport(platz + Vector3.up * 1.05f, Quaternion.identity); FieldInfo dritte = typeof(PlayerCharacter).GetField("thirdPerson", Alles);
        for (int i = 0; i < 4; i++)
        {
            float bis = Time.realtimeSinceStartup + 0.5f; while (Time.realtimeSinceStartup < bis) { k.transform.position = platz + new Vector3(0.5f, 1.5f, 2.1f); k.transform.LookAt(platz + Vector3.up * 1.05f); yield return 0f; }
            if (i == 2) PlayerCharacter.Local.Flare(); Bild("69_Hologramm" + i); yield return 0.1f;
        }
        dritte.SetValue(PlayerCharacter.Local, false); UnityEngine.Object.Destroy(k.gameObject); yield return 0.3f;

        // Aufgabe erfuellen, helfen, zu langsam sein
        int hier = ItemSpawner.Instance.RoomAt(Ich.transform.position + Vector3.down); Schreibe($"Hologramm steht in {(hier < 0 ? "-" : House.RoomName(hier))}");
        ende2 = Time.realtimeSinceStartup + 30f; while (R.TryGetLocal(out ich) && ich.task == Trick.None && Time.realtimeSinceStartup < ende2) yield return 0.2f;
        Schreibe($"Aufgabe: {ich.task} in {House.RoomName(ich.taskRoom)}, noch {ich.taskUntil - R.Now:F0}s"); Bild("70_Aufgabe"); yield return 0.4f;
        R.HelpServerRpc(); yield return 0.6f; R.TryGetLocal(out ich); Schreibe($"Geholfen: Luft {ich.oxygen:F0}"); Bild("71_Geholfen"); yield return 5.5f;
        Vector3 ziel = ItemSpawner.Instance.RandomFloorPoint(ich.taskRoom); Ich.Teleport(ziel + Vector3.up * 1.05f, Quaternion.identity); yield return 0.6f; Bild("70_Am_Ziel"); yield return 0.3f; R.TrickServerRpc(ich.task, ich.taskRoom); yield return 0.4f; float luft = ich.oxygen; R.TryGetLocal(out ich); Schreibe($"Aufgabe erledigt: {ich.task == Trick.None}, Luft {luft:F0} -> {ich.oxygen:F0}");

        // Zurueck an die Bildschirme und von dort in ein Zimmer
        RulesUI rui = UnityEngine.Object.FindFirstObjectByType<RulesUI>(); R.HomeServerRpc(); RulesUI.Watch(true); yield return 3f; Schreibe($"Zuhause: {Vector3.Distance(Ich.transform.position, R.ChamberSpawn(ich.chamber)):F1} m vom Kammerplatz, schaut {RulesUI.Watching}"); Bild("71_Geist_Bildschirme"); yield return 0.4f;
        Ruf(rui, "Select", 9); yield return 0.3f; { IEnumerator kl = Klick(new Vector2(1024f * Screen.width / Screen.height - 230f, 293f)); while (kl.MoveNext()) yield return kl.Current; } yield return 2f; int wo = ItemSpawner.Instance.RoomAt(Ich.transform.position + Vector3.down);
        Schreibe($"Erschienen in {(wo < 0 ? "-" : House.RoomName(wo))} (gewaehlt study), schaut {RulesUI.Watching}"); Bild("71_Geist_im_Zimmer"); yield return 0.4f;
        Bot verraten = UnityEngine.Object.FindObjectsByType<Bot>(FindObjectsSortMode.None).First(b => b.Identity == R.HackedId); Camera vk = new GameObject("Testkamera").AddComponent<Camera>(); vk.depth = 60; vk.nearClipPlane = 0.05f; R.HelpServerRpc(); float vb = Time.realtimeSinceStartup + 0.8f;
        while (Time.realtimeSinceStartup < vb) { vk.transform.position = verraten.transform.position + verraten.transform.forward * 2.2f + Vector3.up * 0.5f; vk.transform.LookAt(verraten.transform.position); yield return 0f; } Bild("71_KI_verraten"); yield return 0.3f; UnityEngine.Object.Destroy(vk.gameObject); yield return 3f; Schreibe($"KI sieht wieder normal aus: {!Feld<bool>(verraten.GetComponent<PlayerCharacter>(), "hologram")}");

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
        { IEnumerator kl = Klick(new Vector2(b - 230f, 264f + 68f + 29f)); while (kl.MoveNext()) yield return kl.Current; } Schreibe($"Klick auf Knopf 2: naechster Trick in {Feld<float>(rui, "trickReady") - Time.time:F1}s, Meldung '{Feld<string>(rui, "message")}'"); Bild("81_Knopf"); yield return 5.5f;
        ende2 = Time.realtimeSinceStartup + 40f; while (R.TryGetLocal(out ich) && ich.task == Trick.None && Time.realtimeSinceStartup < ende2) yield return 0.2f;
        { IEnumerator kl = Klick(new Vector2(b - 230f, 150f)); while (kl.MoveNext()) yield return kl.Current; } Schreibe($"Klick auf Aufgabe: Raum {House.RoomName(Feld<int>(rui, "room"))}, verlangt {ich.task} in {House.RoomName(ich.taskRoom)}"); yield return 1f; Bild("81_Aufgabe"); yield return 0.3f;
        { IEnumerator kl = Klick(new Vector2(b - 230f, 264f + 68f * Array.IndexOf(GameRules.Tricks(Role.Hacked), ich.task) + 29f)); while (kl.MoveNext()) yield return kl.Current; } yield return 0.4f; R.TryGetLocal(out ich); Schreibe($"Markierten Knopf geklickt: Aufgabe erledigt {ich.task == Trick.None}"); yield return 5.5f;
        foreach (string s in new[] { "Lena wo bist du?", "wer ist die ki??", "hast du deinen schlüssel?", "kommt mal her" }) { ki.StartCoroutine((IEnumerator)Ruf(ki, "Answer", s)); yield return 0.2f; }
        // Der KI zusehen
        ItemSpawner orte = ItemSpawner.Instance;
        for (int i = 0; i < 3; i++) { yield return 5f; int r = orte.RoomAt(ki.transform.position + Vector3.down); Schreibe($"KI bei {ki.transform.position:F1} {(r < 0 ? "-" : House.RoomName(r))}"); if (r >= 0) { Ruf(rui, "Select", r); yield return 0.3f; Bild("82_KI" + i); yield return 0.3f; } }
        Schreibe($"Offene Kammertueren: {UnityEngine.Object.FindObjectsByType<Door>(FindObjectsSortMode.None).Count(d => d.Chamber >= 0 && d.IsOpen)}");
        foreach (Trick t in GameRules.Tricks(Role.Hacked)) { R.TrickServerRpc(t, 9); Ruf(rui, "Select", 9); yield return 1f; if (t == Trick.Monster) Bild("83_Monster"); yield return 5.2f; Schreibe($"Trick {t} gemacht"); }
        R.HelpServerRpc(); yield return 0.5f; R.TryGetLocal(out ich); Schreibe($"Geholfen: Luft {ich.oxygen:F0}"); Bild("84_Aufgaben"); yield return 0.4f;
        // Eine Aufgabe verpassen
        ende2 = Time.realtimeSinceStartup + 40f; while (R.TryGetLocal(out ich) && ich.task == Trick.None && Time.realtimeSinceStartup < ende2) yield return 0.2f;
        var liste = Feld<NetworkList<GameRules.Seat>>(R, "seats"); for (int i = 0; i < liste.Count; i++) if (liste[i].id == ich.id) { GameRules.Seat s = liste[i]; s.taskUntil = R.Now + 1f; liste[i] = s; }
        float luft = ich.oxygen; yield return 2f; R.TryGetLocal(out ich); Schreibe($"Aufgabe verpasst: Luft {luft:F0} -> {ich.oxygen:F0}");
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
