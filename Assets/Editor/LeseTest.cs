using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>Prueft ohne Play Mode, ob die KI Nachrichten richtig versteht und im Stil eines Spielers schreibt. Ergebnis in Logs/KI_Texte.txt.</summary>
public static class LeseTest
{
    private const ulong Lena = 0, Tom = 1, Mila = 2, Alex = 3, Niemand = GameRules.Nobody;
    private static readonly (ulong, string)[] Namen = { (Lena, "Lena"), (Tom, "Tom"), (Mila, "Mila"), (Alex, "Alex") };

    // wer schreibt, Text, erwartet: Act, an wen (Niemand = an keinen bestimmten), ueber wen, Ort
    private static readonly (ulong von, string text, Act act, ulong an, ulong ueber, string ort)[] Saetze =
    {
        (Tom, "Lena wo bist du?", Act.AskWhere, Lena, Niemand, null), (Tom, "where are you lena", Act.AskWhere, Lena, Niemand, null), (Tom, "wo ist Lena?", Act.AskWhere, Niemand, Lena, null),
        (Tom, "has anyone seen mila", Act.AskWhere, Niemand, Mila, null), (Tom, "wo seid ihr alle", Act.AskWhere, Niemand, Niemand, null), (Tom, "where is everyone", Act.AskWhere, Niemand, Niemand, null),
        (Tom, "guys come to the kitchen", Act.Come, Niemand, Niemand, "Kueche"), (Tom, "kommt mal alle in die bibliothek", Act.Come, Niemand, Niemand, "Bibliothek"), (Tom, "let's meet in the library", Act.Meet, Niemand, Niemand, "Bibliothek"),
        (Tom, "treffen wir uns beim generator?", Act.Meet, Niemand, Niemand, "Generator"), (Tom, "lena komm in die küche", Act.Come, Lena, Niemand, "Kueche"), (Tom, "komm mal her lena", Act.Come, Lena, Niemand, null),
        (Tom, "follow me", Act.Follow, Niemand, Niemand, null), (Tom, "folgt mir", Act.Follow, Niemand, Niemand, null), (Tom, "lena komm mit", Act.Follow, Lena, Niemand, null),
        (Tom, "let's stay together", Act.Stay, Niemand, Niemand, null), (Tom, "wir sollten zusammen bleiben", Act.Stay, Niemand, Niemand, null), (Tom, "wartet kurz", Act.Wait, Niemand, Niemand, null), (Tom, "wait for me", Act.Wait, Niemand, Niemand, null),
        (Tom, "did you find the key?", Act.AskItem, Niemand, Niemand, null), (Tom, "hast du den schlüssel lena", Act.AskItem, Lena, Niemand, null), (Tom, "wer hat noch keinen schlüssel", Act.AskItem, Niemand, Niemand, null),
        (Tom, "i think alex is hacked", Act.Accuse, Niemand, Alex, null), (Tom, "ich glaube alex ist die ki", Act.Accuse, Niemand, Alex, null), (Tom, "alex is sus", Act.Accuse, Niemand, Alex, null), (Tom, "lena ist komisch", Act.Accuse, Niemand, Lena, null),
        (Tom, "lena bist du die ki?", Act.AskHuman, Lena, Niemand, null), (Tom, "are you human lena", Act.AskHuman, Lena, Niemand, null), (Tom, "who do you think it is?", Act.AskWho, Niemand, Niemand, null), (Tom, "wer glaubt ihr ist gehackt", Act.AskWho, Niemand, Niemand, null),
        (Tom, "vote alex", Act.Vote, Niemand, Alex, null), (Tom, "wir wählen alex", Act.Vote, Niemand, Alex, null), (Tom, "lets go vote", Act.Vote, Niemand, Niemand, null), (Tom, "lena who did you vote for", Act.AskVote, Lena, Niemand, null), (Tom, "wen hast du gewählt", Act.AskVote, Niemand, Niemand, null),
        (Tom, "alex was with me the whole time", Act.Defend, Niemand, Alex, null), (Tom, "alex ist es nicht", Act.Defend, Niemand, Alex, null), (Tom, "what are you doing lena", Act.AskDoing, Lena, Niemand, null), (Tom, "was macht ihr", Act.AskDoing, Niemand, Niemand, null),
        (Tom, "lena warum bist du so leise?", Act.AskWhy, Lena, Niemand, null), (Tom, "what was that noise", Act.AskEvent, Niemand, Niemand, null), (Tom, "habt ihr das gehört?", Act.AskEvent, Niemand, Niemand, null),
        (Tom, "wer geht zum generator", Act.Repair, Niemand, Niemand, null), (Tom, "someone fix the power", Act.Repair, Niemand, Niemand, null), (Tom, "haha", Act.Laugh, Niemand, Niemand, null), (Tom, "hi", Act.Greet, Niemand, Niemand, null), (Tom, "was machen wir jetzt?", Act.AskPlan, Niemand, Niemand, null), (Tom, "what do we do now", Act.AskPlan, Niemand, Niemand, null), (Tom, "omw", Act.Coming, Niemand, Niemand, null),
        (Tom, "im in the kitchen", Act.Place, Niemand, Niemand, "Kueche"), (Tom, "bin im weinkeller", Act.Place, Niemand, Niemand, "Weinkeller"), (Tom, "jump if you are human lena", Act.Show, Lena, Niemand, null), (Tom, "spring mal lena", Act.Show, Lena, Niemand, null),
        (Tom, "lena schreib mal banane", Act.Say, Lena, Niemand, null), (Tom, "lena was ist 3 plus 4", Act.Count, Lena, Niemand, null), (Tom, "danke", Act.Thanks, Niemand, Niemand, null), (Tom, "lena who are you with", Act.AskCompany, Lena, Niemand, null), (Tom, "mit wem bist du", Act.AskCompany, Niemand, Niemand, null),
        (Tom, "lenna wo bist du", Act.AskWhere, Lena, Niemand, null), (Tom, "kommt in die kücge", Act.Come, Niemand, Niemand, "Kueche"), (Tom, "was denkst du über alex lena?", Act.AskOpinion, Lena, Alex, null), (Tom, "ich komme nicht mit", Act.Coming, Niemand, Niemand, null),
        (Tom, "don't go to the basement", Act.Report, Niemand, Niemand, null), (Tom, "ich war die ganze zeit in der küche", Act.Place, Niemand, Niemand, "Kueche"), (Tom, "lena kommst du mit?", Act.Follow, Lena, Niemand, null), (Tom, "go to the portraits", Act.Come, Niemand, Niemand, "portraits")
    };

    /// <summary>Manche Zeilen gibt es nur im fertigen Spiel: uebersetzt alles einmal dafuer, ohne zu bauen.</summary>
    [MenuItem("Tools/Game/Test/Skripte fuer den Build pruefen")]
    private static void BuildPruefen()
    {
        var b = new StringBuilder();
        foreach (BuildTarget ziel in new[] { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneLinux64 })
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, ziel)) { b.AppendLine($"{ziel}: nicht installiert"); continue; }
            var r = UnityEditor.Build.Player.PlayerBuildInterface.CompilePlayerScripts(new UnityEditor.Build.Player.ScriptCompilationSettings { target = ziel, group = BuildTargetGroup.Standalone }, "Temp/BuildPruefung" + ziel);
            b.AppendLine($"{ziel}: {(r.assemblies != null && r.assemblies.Any(a => a.Contains("Assembly-CSharp")) ? "in Ordnung" : "FEHLER")}, {r.assemblies?.Count ?? 0} Teile");
        }
        System.IO.File.WriteAllText("Logs/BuildPruefung.txt", b.ToString());
    }

    [MenuItem("Tools/Game/Test/KI Texte zeigen")]
    private static void Texte()
    {
        if (Object.FindFirstObjectByType<ItemSpawner>() == null) { UnityEditor.SceneManagement.EditorSceneManager.SaveOpenScenes(); UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Level1.unity"); }
        typeof(ItemSpawner).GetProperty("Instance").SetValue(null, Object.FindFirstObjectByType<ItemSpawner>());
        var b = new StringBuilder();
        int falsch = 0;
        foreach ((ulong von, string text, Act act, ulong an, ulong ueber, string ort) in Saetze)
        {
            ChatLine z = ChatReader.Read(von, text, 10f, Namen, new List<ChatLine>());
            string platz = z.place >= 0 ? ItemSpawner.Instance.roomNames[z.place] : z.place == ChatReader.NoPlace || z.place == ChatReader.Here ? null : ChatReader.PlaceName(z.place);
            bool gut = (z.act == act || act == Act.Come && z.act == Act.Meet) && (an == Niemand ? z.to.Count == 0 : z.to.Contains(an)) && (ueber == Niemand || z.about == ueber) && (ort == null || platz == ort);
            if (gut) continue;
            falsch++;
            b.AppendLine($"FALSCH \"{text}\": {act} an {an} ueber {ueber} {ort} -> {z.act} an {string.Join("+", z.to)} ueber {z.about} {platz}, Frage {z.question}, nicht {z.negative}");
        }
        b.Insert(0, $"Verstanden: {Saetze.Length - falsch} von {Saetze.Length}\n");

        // Gespraech: Antworten und "du" ohne Namen
        var verlauf = new List<ChatLine>();
        foreach ((ulong von, string text) in new[] { (Tom, "lena wo bist du?"), (Lena, "küche"), (Tom, "und wer ist bei dir?"), (Mila, "ich glaube alex ist es"), (Alex, "nein"), (Tom, "warum?"), (Mila, "er war alleine") })
        {
            ChatLine z = ChatReader.Read(von, text, 10f + verlauf.Count * 3f, Namen, verlauf);
            b.AppendLine($"  {Namen[(int)von].Item2}: {text}   [{z.act} an {string.Join("+", z.to)} ueber {(z.about == Niemand ? "-" : z.about.ToString())} {(z.answers != null ? "antwortet auf " + z.answers.text : "")}]");
            verlauf.Add(z);
        }

        foreach ((string wer, string[] sagt) in new[] {
            ("Deutsch, locker", new[] { "ey wo seid ihr", "bin in der küche digga", "kp wer das ist xD", "hab mein key", "wer is noch unten", "ich glaub das is jan haha", "warte kurz", "jo komme", "is jemand am generator" }),
            ("Deutsch, ordentlich", new[] { "Hallo, wo seid ihr?", "Ich bin gerade in der Bibliothek.", "Ich habe meinen Schlüssel.", "Wer war vorhin alleine?", "Ich glaube, es ist Viktoria.", "Ich komme zu dir." }),
            ("English", new[] { "where r u guys", "im in the kitchen", "idk who it is lol", "got my key", "i think its jan", "omw", "can u come to the generator" }),
            ("sehr kurz", new[] { "ja", "k", "wo", "nö", "küche" }), ("gemischt", new[] { "where are you", "bin im keller", "ok komme", "i have the key" }), ("noch nie geschrieben", new string[0]) })
        {
            var p = new PlayerProfile();
            foreach (string x in sagt) p.Read(ChatReader.Read(Lena, x, 0f, Namen, new List<ChatLine>()), x.Length / 5f);
            b.AppendLine("== " + wer + ": " + p);
            var f = new ChatWriter.Facts { room = -1, place = ChatReader.NoPlace, near = "Tom", name = "Mila", suspect = "Alex", extra = "7" };
            var schon = new HashSet<string>();
            foreach (Topic t in new[] { Topic.MyPlace, Topic.Coming, Topic.HasKey, Topic.SuspectAlone, Topic.Deny, Topic.DenyAlibi, Topic.AgreeBlame, Topic.Heard, Topic.WrongVote, Topic.AskWhere, Topic.Unsure })
                b.AppendLine($"  {t}: " + string.Join(" | ", Enumerable.Range(0, 4).Select(_ => ChatWriter.Write(t, f, p, p.SpeaksGerman(true), schon) ?? "-")));
        }
        System.IO.File.WriteAllText("Logs/KI_Texte.txt", b.ToString());
        Debug.Log("KI Texte: " + falsch + " falsch verstanden");
    }
}
