#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using Phase = GameRules.Phase;
using Role = GameRules.Role;

/// <summary>
/// Prueft die Nachahmung: erst die Vorbereitung mit den gemeinsamen Aufgaben, dann spielt die KI den Host in gestellten Situationen.
/// Die anderen sind Puppen, die nur tun und schreiben, was hier steht. Jede Lage wird mehrmals gespielt, weil die KI nicht immer gleich handelt.
/// </summary>
public static partial class AblaufTest
{
    [MenuItem("Tools/Game/KI testen (Play Mode)")]
    private static void StartenKi() => Beginne("KI");
    [MenuItem("Tools/Game/KI testen ohne Vorbereitung (Play Mode)")]
    private static void StartenKi2() { SessionState.SetBool("KiKurz", true); Beginne("KI"); }

    [MenuItem("Tools/Game/Tresor und Kameras testen (Play Mode)")]
    private static void StartenKlein() => Beginne("Klein");

    /// <summary>Lobby ohne Figur, Ready-Knopf, Fensterleiste, Tresor mit Schluesseln, Kamera im Startflur.</summary>
    private static IEnumerator KleinLauf()
    {
        yield return 3f; WindowBar.showInEditor = true; yield return 0.3f; Bild("L_Menue"); yield return 0.4f;
        string vorher = GameFlow.PlayerName; GameFlow.PlayerName = "Lena"; GameFlow.Instance.CreateRoom(true);
        float ende = Time.realtimeSinceStartup + 90f; while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1.5f; Bild("L_Ohne"); yield return 0.5f;
        LobbyManager lobby = LobbyManager.Instance; lobby.TryAddBot(true, out _, out _); lobby.SelectCharacter(1); yield return 1f; Bild("L_Ready"); yield return 0.5f;
        lobby.SetReady(true); yield return 1.5f; Bild("L_Unready"); yield return 0.4f;
        ende = Time.realtimeSinceStartup + 30f; while (R.CurrentPhase != Phase.Keys && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 2.5f; Bild("L_Match"); yield return 0.4f;
        TeamTasks T = TeamTasks.Instance; Transform safe = Feld<TeamTasks.Station>(T, "safe").place;
        int Schluessel() => UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Count(x => x.ItemData.itemType == ItemType.Key);
        Schreibe($"Schluessel im Haus vor dem Tresor: {Schluessel()}, offen {T.SafeIsOpen}");
        Vector3 v = T.SafeFloor; Ich.Teleport(v + Vector3.up * 1.05f, Quaternion.LookRotation(-safe.forward)); typeof(FPSController).GetField("xRotation", Alles).SetValue(Ich, 12f); yield return 1f; Bild("L_Tresor_zu"); yield return 6f; Schreibe($"Nach dem Nachschub: {Schluessel()}");
        T.Finish(); yield return 3f; typeof(FPSController).GetField("xRotation", Alles).SetValue(Ich, 12f); yield return 0.3f; Bild("L_Tresor_offen"); Schreibe($"Offen {T.SafeIsOpen}, Schluessel {Schluessel()} fuer {R.Count} Spieler"); yield return 0.5f;
        WorldItem key = UnityEngine.Object.FindObjectsByType<WorldItem>(FindObjectsSortMode.None).Where(x => x.ItemData.itemType == ItemType.Key).OrderBy(x => Vector3.Distance(x.transform.position, Ich.transform.position)).FirstOrDefault(); if (key != null) { key.Interact(Ich.gameObject); yield return 0.5f; Schreibe($"Mein Schluessel: {InventoryManager.LocalInstance.HasItemOfType(ItemType.Key)} oder Platzwahl offen {InventoryManager.LocalInstance.IsOpen}"); }
        ende = Time.realtimeSinceStartup + 90f; while (Enumerable.Range(0, R.Count).Count(i => R.Get(i).id != 0 && MatchManager.Instance.HasFound(R.Get(i).id, ItemType.Key)) < R.Count - 1 && Time.realtimeSinceStartup < ende) yield return 0.5f;
        Schreibe($"Testspieler mit Schluessel: {Enumerable.Range(0, R.Count).Count(i => R.Get(i).id != 0 && MatchManager.Instance.HasFound(R.Get(i).id, ItemType.Key))} von {R.Count - 1}"); if (InventoryManager.LocalInstance.IsOpen) InventoryManager.LocalInstance.SetInventoryOpen(false);
        // Startflur
        MatchManager.Instance.StartTest(Role.Hacked); ende = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 2f;
        Bot opfer = Enumerable.Range(0, R.Count).Select(i => R.Get(i).id).Where(i => i != 0).Select(i => R.BodyOf(i).GetComponent<Bot>()).First(); opfer.puppet = true; opfer.StopAllCoroutines(); Setzen(opfer, new Vector3(2f, 0.07f, 13f)); yield return 1f;
        RulesUI ui = UnityEngine.Object.FindFirstObjectByType<RulesUI>(); RulesUI.Watch(true); Ruf(ui, "Select", House.Hallway); yield return 3f; Bild("L_Flur_klein"); typeof(RulesUI).GetField("enlarged", Alles).SetValue(ui, true); yield return 1.5f; Bild("L_Flur"); yield return 0.3f;
        int vor = Monster().Length; R.TrickServerRpc(GameRules.Trick.Monster, House.Hallway); yield return 0.7f; Bild("L_Flur_Monster0"); yield return 0.7f; Bild("L_Flur_Monster1"); Schreibe($"Monster im Flur: {vor} -> {Monster().Length}, {string.Join(" ", Monster().Select(x => x.position.ToString("F1")))}"); yield return 1f;
        GameFlow.PlayerName = vorher; WindowBar.showInEditor = false;
    }

    private static Bot Ki => R.BodyOf(0).GetComponent<Bot>();
    private static readonly List<Bot> puppen = new List<Bot>();
    private static readonly List<(float zeit, string text)> gesagt = new List<(float, string)>();
    private static float beginn;
    private static int bestanden, geprueft;
    private static string Name(int i) => GameRules.NameOf(puppen[i].Identity);
    private static Vector3 Fuss(Component c) => c.transform.position + Vector3.down;
    private static int Raum(string name) => Array.IndexOf(ItemSpawner.Instance.roomNames, name);

    private static PlayerProfile Profil(string[] sagt, float gesellig = 0.9f, float kommt = 0.95f, float antwortet = 0.95f, float beginnt = 0.5f, float minuten = 6f)
    {
        var p = new PlayerProfile();
        var namen = new List<(ulong, string)>();
        for (int i = 0; i < R.Count; i++) namen.Add((R.Get(i).id, GameRules.NameOf(R.Get(i).id)));
        foreach (string s in sagt) { p.Read(ChatReader.Read(0, s, 0f, namen, new List<ChatLine>()), s.Length / 5f); p.Answered(4f); }
        for (int i = 0; i < 20; i++) { p.comesWhenCalled.Add(i < kommt * 20); p.answersToName.Add(i < antwortet * 20); p.answersGroup.Add(i < antwortet * 16); p.starts.Add(i < beginnt * 20); }
        for (int i = 0; i < minuten * 300; i++) p.Watch(new Vector3(i % 40 < 25 ? i * 0.6f : (i - i % 40 + 25) * 0.6f, 0, 0), i % 50, false, false, i % 100 < gesellig * 100 ? 2f : 30f, true, -1);
        return p;
    }

    private static readonly string[] Deutsch = { "wo seid ihr", "bin in der küche", "hab mein schlüssel", "ja komme", "kp wer das ist", "wer ist noch unten?", "haha", "ok", "ich glaub das ist er" },
        Englisch = { "where are you guys", "im in the kitchen", "got my key", "omw", "idk who it is", "who is downstairs?", "lol", "ok", "i think its him" };

    /// <summary>Neue Lage: Puppen und KI an ihren Platz, nichts von vorher im Kopf.</summary>
    private static IEnumerator Aufstellen(PlayerProfile profil, string kiRaum, params string[] raeume)
    {
        Feld<Dictionary<ulong, PlayerProfile>>(R, "habits")[0] = profil;
        R.Crowd.Clear();
        for (int i = 0; i < R.Count; i++) { int k = i; var s = (NetworkList<GameRules.Seat>)typeof(GameRules).GetField("seats", Alles).GetValue(R); GameRules.Seat x = s[k]; x.gas = 0f; x.stamp = -1; s[k] = x; }
        for (int i = 0; i < puppen.Count; i++)
        {
            puppen[i].StopAllCoroutines(); puppen[i].puppet = true;
            Vector3 m = ItemSpawner.Instance.RandomFloorPoint(Raum(raeume[i % raeume.Length]));
            Setzen(puppen[i], m);
        }
        for (int i = 0; i < puppen.Count; i++) if (raeume.Length == 1) Setzen(puppen[i], Fuss(puppen[0]) + Quaternion.Euler(0, i * 70, 0) * Vector3.forward * (i == 0 ? 0f : 1.4f));
        Setzen(Ki, kiRaum == null ? Fuss(puppen[0]) + new Vector3(-1.6f, 0, 0.3f) : ItemSpawner.Instance.RandomFloorPoint(Raum(kiRaum)));
        Ki.StopAllCoroutines(); Ki.puppet = false; Ruf(Ki, "WakeMind"); typeof(Bot).GetField("stampAt", Alles).SetValue(Ki, -1); Feld<HashSet<string>>(Ki, "said").Clear();
        R.Crowd.Update((IEnumerable<(ulong, Transform)>)Ruf(R, "Walking"));
        typeof(Bot).GetField("brain", Alles).SetValue(Ki, Ki.StartCoroutine((IEnumerator)Ruf(Ki, "Think")));
        gesagt.Clear(); beginn = Time.time; yield return 0.1f;
    }

    private static void Setzen(Bot b, Vector3 boden)
    {
        if (UnityEngine.AI.NavMesh.SamplePosition(boden, out UnityEngine.AI.NavMeshHit h, 2f, UnityEngine.AI.NavMesh.AllAreas)) boden = h.position;
        b.GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(boden + Vector3.up, b.transform.rotation, b.transform.localScale);
    }

    private static void Geh(int puppe, Vector3 boden, float tempo = 3.3f) { puppen[puppe].StopAllCoroutines(); puppen[puppe].StartCoroutine((IEnumerator)Ruf(puppen[puppe], "MoveTo", boden, tempo, 60f)); }
    private static void Sagt(int puppe, string text) => LobbyManager.Instance.ChatAs(puppen[puppe].Identity, text);
    private static float Weg(Vector3 ort) => Vector3.Distance(Fuss(Ki), ort);
    private static Vector3 Mitte(params int[] wer) => (wer.Length == 0 ? puppen.ToArray() : wer.Select(i => puppen[i]).ToArray()).Aggregate(Vector3.zero, (a, b) => a + Fuss(b)) / (wer.Length == 0 ? puppen.Count : wer.Length);
    private static IEnumerator Warte(float sekunden, Func<bool> bis = null) { float ende = Time.time + sekunden; while (Time.time < ende && (bis == null || !bis())) yield return 0f; }
    private static string Gesagt => gesagt.Count == 0 ? "(nichts)" : string.Join(" | ", gesagt.Select(g => $"{g.zeit - beginn:F0}s {g.text}"));

    private static void Ergebnis(string lage, int gut, int von, float noetig, string mehr)
    {
        geprueft++; bool ok = gut >= von * noetig; if (ok) bestanden++;
        Schreibe($"{(ok ? "OK  " : "NEIN")} {lage}: {gut}/{von}   {mehr}");
    }

    private static IEnumerator KiLauf()
    {
        yield return 3f;
        string vorher = GameFlow.PlayerName; GameFlow.PlayerName = "Lena"; GameFlow.Instance.CreateRoom(true);
        float ende = Time.realtimeSinceStartup + 90f; while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1f;
        LobbyManager lobby = LobbyManager.Instance; lobby.SelectCharacter(1); yield return 0.4f;
        foreach (string s in new[] { "hi", "seid ihr bereit?" }) { lobby.SendChat(s, s.Length / 5f); yield return 0.5f; }
        Schreibe($"Aus der Lobby gelernt: {R.HabitsOf(0).messages.Count} Nachrichten");
        for (int i = 0; i < 4; i++) lobby.TryAddBot(true, out _, out _);
        lobby.ChatReceived += (wer, was) => { Schreibe($"   [Chat] {GameRules.NameOf(wer)}: {was}"); if (wer == 0) gesagt.Add((Time.time, was)); };
        lobby.SetReady(true);
        ende = Time.realtimeSinceStartup + 30f; while (R.CurrentPhase != Phase.Keys && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 2f; Schreibe($"Match: {Sitze()}");

        // ===== Vorbereitung
        TeamTasks T = TeamTasks.Instance; var hebel = Feld<TeamTasks.Station[]>(T, "levers"); var tresor = Feld<TeamTasks.Station>(T, "safe");
        void Zu(Vector3 boden, Vector3 blick) { Vector3 v = blick - boden; v.y = 0; Ich.Teleport(boden + Vector3.up * 1.05f, Quaternion.LookRotation(v)); }
        bool kurz = SessionState.GetBool("KiKurz", false); SessionState.SetBool("KiKurz", false); int runde = 0; Time.timeScale = 2f; float seit = Time.time;
        while (!kurz && !T.Done && Time.time < seit + 900f)
        {
            if (T.Current == TeamTasks.Kind.None || T.Round == runde) { yield return 0.3f; continue; }
            runde = T.Round; TeamTasks.Kind art = T.Current; yield return 1f; Bild("K_" + runde + art); yield return 1f;
            switch (art)
            {
                case TeamTasks.Kind.Question: yield return 2f; lobby.SendChat("ich glaub der keller", 3f); break;
                case TeamTasks.Kind.Code:
                    Zu(T.SafeFloor, tresor.place.position); yield return 2f; Bild("K_Tresor");
                    Schreibe($"Tresor benutzbar {tresor.place.GetComponent<TeamTasks.Use>().CanInteract(Ich.gameObject)}, Hinweis: {Feld<string>(T, "note")}");
                    foreach ((int stelle, int ziffer) in T.DigitsOf(0)) lobby.SendChat($"meine zahl ist {ziffer} an stelle {stelle}", 4f);
                    float w = Time.time; while (!T.AllTold && Time.time < w + 60f) yield return 0.2f;
                    Schreibe($"Alle Ziffern gesagt {T.AllTold} nach {Time.time - w:F0}s"); tresor.place.GetComponent<TeamTasks.Use>().Interact(Ich.gameObject); yield return 0.5f;
                    typeof(TeamTasks).GetField("entered", Alles).SetValue(T, Feld<string>(T, "code").Substring(0, 2)); yield return 0.5f; Bild("K_Eingabe"); yield return 0.5f; Schreibe($"Tasten gesperrt {GameFlow.InputBlocked}");
                    Ruf(T, "CodeServerRpc", Feld<string>(T, "code"), default(ServerRpcParams)); break;
                case TeamTasks.Kind.Levers:
                    lobby.SendChat("ich nehm den letzten hebel", 4f); var los = Time.time;
                    while (T.Current == art && Time.time < los + 200f)
                    {
                        int frei = T.ChosenLevers.Where(i => !T.IsPulled(i)).DefaultIfEmpty(-1).First();
                        if (T.ChosenLevers.Count(i => T.IsPulled(i)) >= T.Needed - 1 && frei >= 0) { Zu(T.LeverFloor(frei), hebel[frei].place.position); yield return 1.2f; Bild("K_Hebel"); yield return 0.5f; hebel[frei].place.GetComponent<TeamTasks.Use>().Interact(Ich.gameObject); }
                        yield return 0.3f;
                    }
                    break;
                case TeamTasks.Kind.Meeting: lobby.SendChat("kommt alle in den salon", 4f); Zu(ItemSpawner.Instance.RandomFloorPoint(Raum("Salon")), ItemSpawner.Instance.RoomCenter(Raum("Salon")) + Vector3.right * 0.1f); break;
            }
            float h = Time.time; while (T.Current == art && T.Round == runde && Time.time < h + 260f) yield return 0.3f;
        }
        if (!kurz) Schreibe($"Vorbereitung fertig {T.Done} nach {Time.time - seit:F0}s, Nachrichten {Feld<Dictionary<ulong, int>>(T, "written").Values.Sum()}, Runden {runde}");
        // Lernt sie, ob ich antworte und komme?
        { PlayerProfile p = R.HabitsOf(0); ulong wer = R.Get(Enumerable.Range(0, R.Count).First(i => R.Get(i).id != 0)).id; int a0 = p.answersToName.Seen, c0 = p.comesWhenCalled.Seen; Zu(ItemSpawner.Instance.RoomCenter(Raum("Kapelle")), Vector3.zero); yield return 1f;
          lobby.ChatAs(wer, "lena komm in die küche"); yield return 1f; lobby.SendChat("ja komme", 1f); Zu(ItemSpawner.Instance.RandomFloorPoint(Raum("Kueche")), Vector3.zero); yield return 1.5f; float c1 = p.comesWhenCalled.Value; lobby.ChatAs(wer, "lena wo bist du?"); yield return 18f;
          Schreibe($"Gelernt: Antworten auf Namen {p.answersToName.Seen - a0}, gekommen {p.comesWhenCalled.Seen - c0} ({c1:P0}), nach Schweigen antwortet {p.answersToName.Value:P0}"); }
        Schreibe("Profil von Lena: " + R.HabitsOf(0));
        for (int i = 0; i < hebel.Length && !kurz; i++) { Vector3 v = hebel[i].place.position + hebel[i].place.forward * 1.3f; Zu(new Vector3(v.x, T.LeverFloor(i).y, v.z), hebel[i].place.position); yield return 0.8f; Bild("K_Platz" + i); yield return 0.3f; }

        // ===== Die KI spielt Lena
        MonsterSpawner.Instance.enabled = false;
        MatchManager.Instance.StartTest(Role.Hacked); ende = Time.realtimeSinceStartup + 15f; while (R.CurrentPhase != Phase.Hunt && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1f; MatchManager.Instance.SetPowerOut(false); Setze("voteOpensAt", R.Now + 99999f);
        puppen.Clear(); for (int i = 0; i < R.Count; i++) if (R.Get(i).id != 0) puppen.Add(R.BodyOf(R.Get(i).id).GetComponent<Bot>());
        Schreibe($"KI ist Lena: {R.HackedId == 0}, Puppen {string.Join(", ", Enumerable.Range(0, puppen.Count).Select(Name))}"); Time.timeScale = 3f;
        Bot.showThoughts = true; int n; string m; var D = Profil(Deutsch);

        // 1 Gruppe sammelt sich
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, "Bibliothek", "Salon"); yield return Warte(60f, () => Weg(Mitte()) < 5f); if (Weg(Mitte()) < 5f) n++; m += $"{Time.time - beginn:F0}s "; } Ergebnis("1 Gruppe sammelt sich, KI geht hin", n, 4, 0.75f, m);
        // 2 Gruppe geht weiter
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, null, "Salon"); yield return Warte(4f); Vector3 z = ItemSpawner.Instance.RoomCenter(Raum("Speisesaal")); for (int i = 0; i < puppen.Count; i++) Geh(i, z + Quaternion.Euler(0, i * 80, 0) * Vector3.forward * 1.2f); for (int k = 0; k < 7; k++) { yield return Warte(4f); m += $"[{Weg(Mitte()):F0}m {(R.Crowd.GroupFor(0)?.Moving == true ? "geht" : "steht")} {Ki.State}] "; } float a = puppen.Count(p => Weg(Fuss(p)) < 7f); if (a >= 2) n++; m += $"{a} da "; } Ergebnis("2 Gruppe geht, KI geht mit", n, 4, 0.75f, m);
        // 3, 4 angesprochen und gefragt
        foreach ((string was, string text, float noetig) in new[] { ("3 direkt gefragt", "Lena wo bist du?", 0.75f), ("3 beschuldigend gefragt", "lena bist du die ki?", 0.75f), ("4 Frage an alle", "hat jeder seinen schlüssel?", 0.5f), ("4 Frage an anderen", "@1 wo bist du?", 1f), ("4 warum so leise", "lena warum bist du so leise?", 0.6f) })
        {
            n = 0; m = ""; bool fuerAndere = text.StartsWith("@");
            for (int v = 0; v < 4; v++) { yield return Aufstellen(D, fuerAndere ? null : "Bibliothek", "Salon"); yield return Warte(1f); Sagt(0, text.Replace("@1", Name(1))); yield return Warte(18f, () => gesagt.Count > 0); if (gesagt.Count > 0 != fuerAndere) n++; m += "\n        -> " + Gesagt; }
            Ergebnis(was + $" \"{text}\"", n, 4, noetig, m);
        }
        // 17, 18 selten und oft
        int[] anzahl = new int[2]; foreach (int k in new[] { 0, 1 }) { yield return Aufstellen(k == 0 ? Profil(new[] { "ok" }, 0.9f, 0.9f, 0.4f, 0.05f, 9f) : Profil(Deutsch.Concat(Deutsch).Concat(Englisch.Take(0)).ToArray(), 0.9f, 0.9f, 1f, 0.9f, 4f), null, "Salon"); string[] reden = { "wo ist denn der generator", "hat jemand was gesehen?", "ich glaube es ist jemand von uns", "was machen wir jetzt?", $"{Name(3)} was meinst du", "es ist so dunkel", "wer war das gerade?", "sollen wir hoch gehen?" }; for (int i = 0; i < 8; i++) { Sagt(i % 3, reden[i]); R.Crowd.Happened(i % 2 == 0 ? Happening.Noise : Happening.Flicker, Vector3.zero); yield return Warte(13f); } anzahl[k] = gesagt.Count; Schreibe("   " + Gesagt); } Ergebnis("17/18 selten gegen oft", anzahl[0] < anzahl[1] && anzahl[0] <= 3 ? 1 : 0, 1, 1f, $"selten {anzahl[0]}, oft {anzahl[1]} Nachrichten in 104 s");
        // 5 alle sollen kommen
        foreach ((string text, string ziel) in new[] { ("kommt alle in die küche", "Kueche"), ("guys meet in the library", "Bibliothek") })
        {
            n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, null, "Salon"); yield return Warte(1f); Sagt(1, text); Vector3 z = ItemSpawner.Instance.RoomCenter(Raum(ziel)); for (int i = 0; i < puppen.Count; i++) Geh(i, z); yield return Warte(45f, () => ItemSpawner.Instance.RoomAt(Fuss(Ki)) == Raum(ziel)); if (ItemSpawner.Instance.RoomAt(Fuss(Ki)) == Raum(ziel)) n++; m += $"{Time.time - beginn:F0}s {Gesagt} ;"; }
            Ergebnis($"5 \"{text}\"", n, 4, 0.75f, m);
        }
        // 5b die anderen stehen woanders: allein aufgrund der Nachricht
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, null, "Salon"); yield return Warte(1f); Sagt(1, "lena geh mal in die bibliothek"); yield return Warte(45f, () => ItemSpawner.Instance.RoomAt(Fuss(Ki)) == Raum("Bibliothek")); if (ItemSpawner.Instance.RoomAt(Fuss(Ki)) == Raum("Bibliothek")) n++; m += $"{Time.time - beginn:F0}s {Gesagt} ;"; } Ergebnis("5 nur Lena geschickt", n, 4, 0.75f, m);
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(Profil(Deutsch, 0.3f), null, "Salon"); Sagt(1, "lasst uns zusammen bleiben"); yield return Warte(40f); float a = Weg(Mitte()); if (a < 7f) n++; m += $"{a:F1}m {Gesagt} ;"; } Ergebnis("5 zusammen bleiben (sonst Einzelgaenger)", n, 4, 0.5f, m);
        // 6, 7 Verdacht
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, null, "Salon"); yield return Warte(1f); Sagt(0, $"ich glaube {Name(2)} ist gehackt"); yield return Warte(18f, () => gesagt.Count > 0); if (gesagt.Count > 0) n++; m += "\n        -> " + Gesagt; } Ergebnis("6 anderer verdaechtigt", n, 4, 0.5f, m);
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, null, "Salon"); yield return Warte(14f); gesagt.Clear(); Sagt(0, "ich glaube lena ist die ki"); yield return Warte(16f, () => gesagt.Count > 0); if (gesagt.Count > 0) n++; m += "\n        -> " + Gesagt; } Ergebnis("7 selbst beschuldigt", n, 4, 0.75f, m);
        // 11 zwei Gruppen
        n = 0; m = ""; for (int v = 0; v < 3; v++) { yield return Aufstellen(D, "Foyer", "Salon", "Speisesaal"); yield return Warte(30f); int wechsel = 0, letzte = -1; float t = Time.time; while (Time.time < t + 40f) { int nah = Weg(Mitte(0, 2)) < 7f ? 0 : Weg(Mitte(1, 3)) < 7f ? 1 : -1; if (nah >= 0 && letzte >= 0 && nah != letzte) wechsel++; if (nah >= 0) letzte = nah; yield return 0.1f; } if (letzte >= 0 && wechsel <= 1) n++; m += $"Gruppe {letzte}, {wechsel} Wechsel; "; } Ergebnis("11 zwei kleine Gruppen", n, 3, 0.6f, m);
        // 12 Erkunder gegen Gruppenmensch
        float[] anteil = new float[2]; foreach (int k in new[] { 0, 1 }) { yield return Aufstellen(Profil(Deutsch, k == 0 ? 0.05f : 0.95f), null, "Salon"); int da = 0, alle = 0; float t = Time.time; while (Time.time < t + 150f) { alle++; if (Weg(Mitte()) < 7f) da++; yield return 0.1f; } anteil[k] = (float)da / alle; } Ergebnis("12 Erkunder ist seltener bei der Gruppe", anteil[0] < anteil[1] - 0.3f ? 1 : 0, 1, 1f, $"Erkunder {anteil[0]:P0}, Gruppenmensch {anteil[1]:P0}");
        // 13-16 Sprache und Laenge
        foreach ((string was, string[] stil, string[] fragen, Func<string, bool> gut) in new (string, string[], string[], Func<string, bool>)[] {
            ("13 nur Deutsch, englisch gefragt", Deutsch, new[] { "lena where are you?", "lena did you find your key?" }, x => ChatReader.LanguageScore(x) >= 0), ("14 nur Englisch, deutsch gefragt", Englisch, new[] { "lena wo bist du?", "lena hast du deinen schlüssel?" }, x => ChatReader.LanguageScore(x) <= 0),
            ("15 wechselt die Sprache", new[] { "where are you", "bin im keller", "ok komme", "i have the key", "wer ist oben?", "idk" }, new[] { "lena where are you?", "lena wo bist du?" }, x => true), ("16 sehr kurz", new[] { "ja", "k", "wo", "nö", "küche" }, new[] { "lena wo bist du?", "lena hast du deinen schlüssel?" }, x => x.Split(' ').Length <= 3) })
        {
            n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(Profil(stil), "Bibliothek", "Salon"); Sagt(0, fragen[v % 2]); yield return Warte(18f, () => gesagt.Count > 0); if (gesagt.Count > 0 && gut(gesagt[0].text)) n++; m += Gesagt + "; "; } Ergebnis(was, n, 4, 0.75f, m);
        }
        // 19 viele Nachrichten auf einmal
        n = 0; m = ""; for (int v = 0; v < 3; v++) { yield return Aufstellen(D, null, "Salon"); Sagt(0, "lena wo bist du?"); Sagt(1, "ich glaube lena ist die ki"); Sagt(2, "hat jemand den schlüssel?"); Sagt(3, "hallo"); yield return Warte(25f); if (gesagt.Count is >= 1 and <= 3) n++; m += "\n        -> " + Gesagt; } Ergebnis("19 vier Nachrichten auf einmal", n, 3, 0.6f, m);
        // 20 mehrere Anweisungen: die persoenliche geht vor
        n = 0; m = ""; for (int v = 0; v < 4; v++) { yield return Aufstellen(D, null, "Salon"); Sagt(1, "lena komm in die küche"); yield return Warte(0.5f); Sagt(2, "alle in die bibliothek"); R.Crowd.Happened(Happening.Noise, Vector3.zero); yield return Warte(45f, () => ItemSpawner.Instance.RoomAt(Fuss(Ki)) == Raum("Kueche")); if (ItemSpawner.Instance.RoomAt(Fuss(Ki)) == Raum("Kueche")) n++; m += $"{Time.time - beginn:F0}s {Gesagt}; "; } Ergebnis("20 zwei Anweisungen", n, 4, 0.75f, m);
        // Test mit Wort und Bewegung
        n = 0; m = ""; foreach (string t in new[] { "lena schreib mal Banane", "lena was ist 7 plus 5", "lena write pumpkin if you are real", "lena was ist 3*4?" }) { yield return Aufstellen(D, null, "Salon"); Sagt(0, t); yield return Warte(16f, () => gesagt.Count > 0); if (gesagt.Count > 0 && new[] { "Banane", "12", "pumpkin" }.Any(x => gesagt[0].text.Contains(x))) n++; m += $"{t} -> {Gesagt}; "; } Ergebnis("Extra: kleine Pruefungen", n, 4, 0.75f, m);
        n = 0; for (int v = 0; v < 3; v++) { yield return Aufstellen(D, null, "Salon"); Sagt(0, "lena spring mal"); bool sprang = false; yield return Warte(8f, () => sprang |= Ki.GetComponent<PlayerCharacter>().IsJumping); if (sprang) n++; } Ergebnis("Extra: springen auf Zuruf", n, 3, 0.6f, "");

        // 8-10 Wahl in echter Geschwindigkeit
        Time.timeScale = 1f;
        foreach (int fall in new[] { 0, 1 })
        {
            yield return Aufstellen(D, null, "Salon"); yield return 1f;
            Setze("voteOpensAt", 0f); yield return 1f; beginn = Time.time; gesagt.Clear(); Schreibe($"Wahl {fall + 1} offen: {R.VoteClosesIn:F0}s");
            R.TryGet(puppen[2].Identity, out GameRules.Seat opfer); R.TryGetLocal(out GameRules.Seat lena);
            for (int i = 0; i < puppen.Count; i++) Geh(i, House.Instance.PortraitFront(opfer.chamber) + new Vector3(0, 0, (i * 0.9f - 1f) * (opfer.chamber % 4 == 3 ? -1f : 1f))); Sagt(0, "kommt zu den portraits"); yield return 22f;
            bool dort = Mathf.Abs(Fuss(Ki).x - 2f) < 4f && Fuss(Ki).z > 3f; Ergebnis("8 Wahl beginnt, KI kommt zu den Portraits", dort ? 1 : 0, 1, 1f, $"{Fuss(Ki):F1} {Ki.State}"); Bild("K_Wahl" + fall);
            if (fall == 0) { Sagt(0, $"ich glaube es ist {Name(2)}"); yield return 3f; Sagt(1, $"ja {Name(2)} war alleine"); yield return 3f; R.SetStamp(puppen[0].Identity, opfer.chamber); } else { Sagt(0, "ich glaube lena ist es"); yield return 2f; R.SetStamp(puppen[0].Identity, lena.chamber); }
            float t = Time.time; int gewaehlt = -1; while (Time.time < t + 60f && gewaehlt < 0) { for (int i = 0; i < R.Count; i++) if (R.Get(i).id == 0) gewaehlt = R.Get(i).stamp; yield return 0.2f; }
            if (fall == 0) Ergebnis("8 waehlt mit den anderen", gewaehlt == opfer.chamber ? 1 : 0, 1, 1f, $"Kammer {gewaehlt + 1}, erwartet {opfer.chamber + 1}, nach {Time.time - t:F0}s, {Gesagt}"); else Ergebnis("7 verteidigt sich in der Wahl", gesagt.Count > 0 && gewaehlt != lena.chamber ? 1 : 0, 1, 1f, $"{Gesagt}, waehlt {gewaehlt + 1}");
            yield return 12f; Ergebnis("9/10 in der Wahl bei den anderen geblieben", puppen.Any(p => Weg(Fuss(p)) < 6f) ? 1 : 0, 1, 1f, $"{Weg(Mitte()):F1}m {Ki.State}");
            if (fall == 0) { R.SetStamp(puppen[1].Identity, opfer.chamber); R.SetStamp(puppen[3].Identity, opfer.chamber); yield return 22f; puppen.RemoveAt(2); Vector3 salon = ItemSpawner.Instance.RoomCenter(Raum("Foyer")); for (int i = 0; i < puppen.Count; i++) Geh(i, salon + Quaternion.Euler(0, i * 110, 0) * Vector3.forward * 1.2f); yield return 30f; Ergebnis("9/10 nach falscher Wahl mit den anderen weiter", Weg(Mitte()) < 8f ? 1 : 0, 1, 1f, $"{Weg(Mitte()):F1}m {Ki.State} {Gesagt}"); Bild("K_Nachher"); Setze("voteOpensAt", R.Now + 9999f); }
        }
        Schreibe($"===== {bestanden} von {geprueft} Lagen bestanden"); bestanden = geprueft = 0;
        GameFlow.PlayerName = vorher;
    }
}
#endif
