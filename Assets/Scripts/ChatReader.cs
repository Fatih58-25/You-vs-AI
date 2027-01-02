using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

/// <summary>What somebody does with a message.</summary>
public enum Act
{
    Talk, Greet, Laugh, Thanks, Yes, No, Unsure,
    AskWhere, AskWho, AskHuman, AskItem, AskVote, AskDoing, AskCompany, AskWhy, AskOpinion, AskEvent, AskPlan, AskYesNo,
    Meet, Come, Follow, Stay, Wait, Repair,
    Accuse, Defend, Vote, Report, Coming, Place, Sorry,
    Say, Count, Show
}

/// <summary>A chat message after reading it: who means whom, and what for. The same for every reader.</summary>
public class ChatLine
{
    public ulong from;
    public string text = "";
    public float time;
    public Act act = Act.Talk;
    /// <summary>The players it is directed at. Empty: at everybody, or at nobody in particular.</summary>
    public readonly List<ulong> to = new List<ulong>();
    /// <summary>Clearly meant for the whole group ("guys", "ihr", "who of you").</summary>
    public bool everyone;
    /// <summary>The player it is about, for accusations, votes and questions about somebody.</summary>
    public ulong about = GameRules.Nobody;
    public int place = ChatReader.NoPlace;
    public bool question, negative, german;
    /// <summary>What the other one should write or do: a word, the result of a sum, or the kind of move.</summary>
    public string wanted;
    /// <summary>The question this is an answer to.</summary>
    public ChatLine answers;

    public bool IsFor(ulong id) => to.Contains(id);
    public bool IsForSomebodyElse(ulong id) => to.Count > 0 && !to.Contains(id);
    public bool IsCall => act == Act.Meet || act == Act.Come || act == Act.Follow || act == Act.Stay || act == Act.Wait || act == Act.Repair;
    public override string ToString() => $"{act}{(question ? "?" : "")}{(negative ? " not" : "")} to {(to.Count > 0 ? string.Join("+", to.Select(GameRules.NameOf)) : everyone ? "everyone" : "-")}{(about != GameRules.Nobody ? " about " + GameRules.NameOf(about) : "")}{(place != ChatReader.NoPlace ? " place " + ChatReader.PlaceName(place) : "")}{(wanted != null ? " wants " + wanted : "")}";
}

/// <summary>
/// Understands chat messages in German and English, without any help from outside. It does not look for single words: it forgives typing
/// mistakes, finds the names, looks at the words around them (spoken to or spoken about), at the form of the sentence and at what was
/// written before, and only then decides what kind of message it is.
/// </summary>
public static class ChatReader
{
    // Places that are not a room of the ItemSpawner
    public const int NoPlace = -1, Portraits = -2, Basement = -3, GroundFloor = -4, Upstairs = -5, Here = -6;

    public static string PlaceName(int place) => place switch
    {
        NoPlace => "-", Portraits => "portraits", Basement => "basement", GroundFloor => "ground floor", Upstairs => "upstairs", Here => "here",
        _ => ItemSpawner.Instance != null ? House.RoomName(place) : "room " + place
    };

    // --- Words. Everything is compared without umlauts, a star at the end stands for any ending ---

    private class Words
    {
        private readonly HashSet<string> whole = new HashSet<string>();
        private readonly List<string> stems = new List<string>(), phrases = new List<string>();

        public Words(string list)
        {
            foreach (string entry in list.Split(',').Select(e => Fold(e.Trim())))
            {
                if (entry.Length == 0) continue;
                if (entry.Contains(' ')) phrases.Add(" " + entry + " ");
                else if (entry.EndsWith("*")) stems.Add(entry.TrimEnd('*'));
                else whole.Add(entry);
                foreach (string word in entry.TrimEnd('*').Split(' ')) if (word.Length > 4) Known.Add(word);
            }
        }

        public bool Has(string word) => whole.Contains(word) || stems.Any(word.StartsWith);
        public bool In(Sentence s) => s.words.Any(Has) || phrases.Any(s.line.Contains);
        public int At(Sentence s) => s.words.FindIndex(Has);
    }

    private class Sentence
    {
        public List<string> words;
        public string line; // " word word word "
        public Sentence(List<string> words)
        {
            this.words = words;
            line = " " + string.Join(" ", words.Where(w => w != "mal" && w != "doch" && w != "bitte" && w != "please" && w != "just")) + " ";
        }
        public bool Starts(Words list) => words.Count > 0 && list.Has(words[0]);
    }

    private static readonly HashSet<string> Known = new HashSet<string>();

    private static readonly Words
        German = new Words("ich, du, er, wir, ihr, sie, wo, ist, bist, sind, seid, hier, nicht, und, der, die, das, den, dem, was, wer, wen, hab, habe, hast, habt, bin, ja, nein, nee, mal, komm, kommt, hallo, jemand, ein, eine, einen, noch, schon, glaub*, alter, digga, warte*, leute, im, auf, mit, kp, war, mich, mir, dir, dich, oben, unten, zum, zur, wie, warum, kann, kannst, geh, gehe, geht, bleib*, zusammen, alle, oder, auch, doch, denn, dann, nix, nichts, kein*, lass*, uns, schlussel, wohin, raus, rein, mein*, dein*, fur, von, bei"),
        English = new Words("i, you, u, where, is, are, here, not, and, the, key, what, who, have, am, im, yes, no, we, come, hello, someone, a, an, still, think, wait, guys, at, with, idk, me, my, upstairs, downstairs, it, its, to, of, in the, did, do, dont, lets, stay, together, everyone, this, that, there, can, go, going, how, why, was, were, be, for, on, your, ur, he, she, they, omw, yeah, sure, coming, please, pls"),
        Where = new Words("wo, wohin, where, wheres, wya, wru, whereabouts"),
        Who = new Words("wer, wen, wem, who, whos, whom"),
        Why = new Words("warum, wieso, weshalb, why, how come"),
        What = new Words("was, what, whats, wat, wut, welche*, which"),
        How = new Words("wie, how"),
        You = new Words("du, dich, dir, dein*, bist, hast, kannst, siehst, gehst, machst, kommst, glaubst, denkst, meinst, warst, willst, sagst, schreibst, stehst, antwortest, hattest, you, u, your, ur, youre, youve, ya, are you, do you, r u"),
        YouAll = new Words("ihr, euch, eure*, leute, alle, allen, jungs, madels, seid, habt, wollt, konnt, glaubt, denkt, seht, guys, everyone, everybody, anyone, anybody, someone, somebody, jemand, irgendwer, all, yall, team, folks, both, we all, of us, of you, von uns, von euch"),
        I = new Words("ich, mich, mir, i, im, ive, me, id, ill"),
        Not = new Words("nicht, nich, net, kein*, nie, not, dont, doesnt, didnt, isnt, arent, wasnt, aint, never, cant, no way"),
        Come = new Words("komm, kommt, kommen, komme mal, herkommen, vorbeikommen, hochkommen, runterkommen, come, c'mon, get over here, get here, her, hierher, zu mir, to me, over here"),
        Meeting = new Words("treff*, meet*, gather*, sammel*, versammel*, regroup, zusammenkommen, alle zu*, everyone to, everybody to, all to, group up"),
        Follow = new Words("folg*, follow*, kommst du mit, kommst mit, kommt ihr mit, coming with, komm mit, kommt mit, kommt wer mit, kommt jemand mit, mitkommen, come with, mitkommst, wer kommt mit, hinterher, behind me"),
        Stay = new Words("zusammen bleiben, zusammenbleiben, zusammen bleibt, bleibt zusammen, bleiben zusammen, bleib bei, bleibt bei, bleib hier, bleibt hier, stay together, stick together, stay with, stay here, stay close, dont split, nicht trennen, nicht aufteilen, zusammen gehen, go together, zusammen suchen"),
        Waiting = new Words("warte, wartet, warten, wart, wait, moment, sek, hold on, stop, stopp, halt, stehen bleiben, stehenbleiben"),
        Going = new Words("geh, geht, gehen, gehn, lauf, lauft, go, goto, run, check, schau*, guck*, such, sucht, look, los, auf, ab, hoch, runter, move, head"),
        Lets = new Words("lass, lasst, lasst uns, lets, let us, wir sollten, we should, sollen wir, should we, wollen wir, shall we, wie wars"),
        Hacked = new Words("gehackt*, hacked, hack, hacker, ki, ai, a.i, bot, roboter, robot, imposter, impostor, sus, sussy, verdachtig*, suspicious, fake, kein mensch, nicht echt, not human, not real, not one of us, cpu, npc"),
        Human = new Words("human, mensch, echt, real, normal, echter"), Seen = new Words("gesehen, seen, saw, see, sieht"),
        Strange = new Words("komisch*, weird*, strange, seltsam*, merkwurdig*, creepy, auffallig*, lugt, luge*, lying, lies, liar, lugner, random, steht nur rum, steht nur da, lauft so, schreibt nicht*, schreibt nix, sagt nicht*, sagt nix, antwortet nicht, standing around, doesnt answer, doesnt say, doesnt write, says nothing, walks weird, moves weird, never answers, war alleine, was alone, war allein, being quiet, so leise, so quiet"),
        Believe = new Words("glaub*, denk*, think, bet, wette, bestimmt, sicher, sure, its, ists, wars, tippe, definitely, 100, safe, guess, sag, sage, wahrscheinlich, probably, must be, muss, es ist, it is, its gotta"),
        Trust = new Words("unschuldig, innocent, echt, real, clean, safe, war bei mir, was with me, mit mir, with me, vertrau*, trust*, mensch, human, normal, kein bot, nicht die ki, nicht gehackt, not hacked, not the ai"),
        Voting = new Words("vote, votes, voting, voten, votet, votest, voted, gevotet, stempel*, stimm*, abstimm*, gestimmt, abgestimmt, wahl*, gewahlt, stamp*"),
        Item = new Words("schlussel*, key, keys, batterie*, battery, batteries, taschenlampe*, flashlight*, lampe, medkit, verband*, bandage*, heal*, heil*"),
        Power = new Words("strom, generator*, licht, power, light, lights, dunkel, dark, sicherung*, reparier*, repair*, fix"),
        Danger = new Words("monster*, clown*, zombie*, geist*, ghost*, hologramm*, hologram*, angst, scared, scary, gruselig, hilfe, help, renn, rennt, omg, wtf, tot, dead, gestorben, died, getotet, killed, leiche, body"),
        Heard = new Words("gehort, heard, hear, gesehen, seen, saw, see, passiert, happened, war das, was that, los"),
        ItIs = new Words("bist es, bists, its you, it is you, youre it, you are it, du bists, du warst es, it was you"),
        Doing = new Words("was machst, was macht ihr, was tust, was treib*, what are you doing, what you doing, what r u doing, wyd, what are u doing, was suchst, what are you up"),
        Plan = new Words("was machen wir, was sollen wir, was nun, und jetzt, was jetzt, wohin jetzt, wo gehen wir, wohin gehen wir, what now, what do we do, what should we do, what are we doing, where do we go, where should we go, whats the plan, now what, and now"),
        Company = new Words("bei wem, mit wem, wer ist bei, wer war bei, who are you with, who is with, whos with, with who, bist du alleine, bist du allein, are you alone, r u alone, who were you with"),
        Opinion = new Words("was denkst, was glaubst, was meinst, wen verdachtig*, was denkt, was glaubt, what do you think, what do u think, who do you think, who do you suspect, your guess, dein tipp, wen glaubst, wer glaubst, wer denkst, wen wahlst, who are you voting, wen stimmst, who you voting, what about"),
        Agree = new Words("ja, jo, joa, jap, jup, jaja, klar, genau, stimmt, ok, okay, oke, okey, oki, k, yes, yeah, yep, yup, ye, yea, sure, right, true, exactly, same, auch so, agree, fine, gut, passt, safe, deal, ofc, natürlich, alles klar, bet"),
        Disagree = new Words("nein, ne, nee, no, nope, nah, niemals, never, quatsch, falsch, wrong, glaub nicht, glaube nicht, dont think so, i doubt, auf keinen fall, no way, stimmt nicht"),
        NoIdea = new Words("kp, ka, keine ahnung, kein plan, weiss nicht, weiß nicht, idk, dunno, no idea, not sure, nicht sicher, i dont know, schwer zu sagen"),
        Laugh = new Words("haha*, hehe*, lol, lmao, rofl, xd, xdd, ahaha*, hihi*, jaja haha"),
        Hello = new Words("hi, hey, hallo, hello, yo, moin, servus, hallöchen, heya, sup, na, ey, tach, hola, selam, guten abend, good evening"),
        Thank = new Words("danke*, thx, thanks, thank you, ty, merci, dankeschön"),
        Regret = new Words("sorry, sry, tut mir leid, mein fehler, my bad, mb, oops, ups, entschuldigung"),
        OnMyWay = new Words("komme, komm gleich, bin unterwegs, unterwegs, coming, omw, on my way, ill come, i come, bin gleich da, gleich da, bin da, im here, almost there"),
        Command = new Words("schreib, schreibt, sag, sagt, write, say, type, tipp, tippe"),
        Filler = new Words("ey, hey, yo, mal, bitte, please, pls, plz, also, und, and, so, ok, okay, leute, guys, bro, digga, digger, alter, man, dude, na, bruder, jungs, just, einfach, doch, kurz, echt, really, oh, hm, hmm, äh, uh, warte, but, aber, dann, then, jetzt, now"),
        IsWords = new Words("ist, is, war, was, hat, has, had, lauft, steht, stand, schreibt, macht, kann, sagt, geht, kommt, sieht, lugt, lies, walks, runs, writes, says, does, did, looks, acts, seems, wirkt, antwortet, answers, verhalt, tanzt, rennt, bleibt, wird, moved, comes, goes, never, nie, auch, too"),
        AboutWords = new Words("ist, is, its, ists, war, was, glaub*, denk*, think, bei, mit, with, zu, to, near, von, from, of, fur, for, gegen, against, vote, votet, voten, wahl*, stempel*, stimm*, about, uber, und, and, or, oder, trust*, vertrau*, suspect, verdachtige, auf, folg*, follow, nur, only, like, wie, stamp, sus, wo, where, wheres, whos, nicht, not, dass, that, if, ob, hat, has, hab, have, habe, seen, gesehen, kill, take"),
        VerbFirst = new Words("bist, hast, kannst, siehst, gehst, kommst, warst, willst, seid, habt, kommt, konnt, wollt, geht, glaubst, denkst, findest, are, is, do, does, did, can, could, have, has, was, were, will, would, should, sollen, sind, ist, hat, r, weisst, wisst, brauchst, braucht, musst");

    private static readonly (string move, Words words)[] Moves =
    {
        ("jump", new Words("spring, springt, springen, hupf*, jump, jumps, jumping, hops*")), ("dance", new Words("tanz, tanzt, tanzen, dance, dancing")),
        ("crouch", new Words("duck, duckt, ducken, hock*, crouch*, sneak, schleich*, knie*")), ("turn", new Words("dreh, dreht, umdrehen, turn around, spin")),
        ("whistle", new Words("pfeif*, whistle*")), ("scream", new Words("schrei, schreit, schreien, scream*")), ("laugh", new Words("lach, lacht, lachen, laugh")), ("cough", new Words("hust*, cough*"))
    };

    /// <summary>What people call the rooms. Same order as the German names in House.</summary>
    private static readonly Words[] RoomWords = new[]
    {
        "heizraum, heizkeller, boiler, boiler room, heizung", "generator, generatorraum, generator room", "weinkeller, wine cellar, wine", "kellerflur, basement hall, basement hallway", "leichenhalle, morgue, leichenraum, leichen",
        "kontrollraum, control room, kamera raum, kameraraum, camera room, cameras", "lager, storage, lagerraum, storage room, cages, kafige", "salon, wohnzimmer, living room, livingroom, lounge, living", "bibliothek, library, bucherei, bib",
        "arbeitszimmer, study, buro, office", "foyer, eingangshalle, entrance, lobby", "halle, great hall, grosse halle, main hall, big hall", "hinterflur, back hall, backhall", "wintergarten, conservatory, greenhouse, gewachshaus",
        "speisesaal, dining room, esszimmer, dining", "kuche, kitchen", "vorratskammer, pantry, speisekammer", "kinderzimmer, nursery, kids room", "schlafzimmer, bedroom", "atelier, art studio, studio", "bad, badezimmer, bathroom, toilet, klo, wc",
        "ankleide, closet, kleiderschrank, wardrobe", "galerie, gallery", "gastezimmer, guest room, guestroom, gastzimmer", "upper back hall, flur oben, oberer flur, hallway upstairs", "puppenzimmer, doll room, dolls, puppen", "kapelle, chapel, kirche, church", "serverraum, server room, servers, server"
    }.Select(list => new Words(list)).ToArray();

    private static readonly (int place, Words words)[] Areas =
    {
        (Portraits, new Words("portrat*, portrait*, bilder, bildern, pictures, paintings, startflur, start hallway, start hall, flur, hallway, corridor, kammern, chambers")),
        (Basement, new Words("keller, basement, downstairs, unten, runter")), (Upstairs, new Words("oben, hoch, upstairs, upper floor, obergeschoss, og")), (GroundFloor, new Words("erdgeschoss, ground floor, eg")),
        (Here, new Words("hier, here, hierher, her, zu mir, to me"))
    };

    // --- Preparing the text ---

    /// <summary>Small letters, no umlauts in any spelling, no long-drawn letters.</summary>
    public static string Fold(string text)
    {
        text = text.ToLowerInvariant().Replace("ä", "a").Replace("ö", "o").Replace("ü", "u").Replace("ß", "ss").Replace("ae", "a").Replace("oe", "o").Replace("ue", "u").Replace("'", "").Replace("\u2019", "");
        var clean = new StringBuilder();
        foreach (char c in text)
        {
            int n = clean.Length;
            if (n >= 2 && clean[n - 1] == c && clean[n - 2] == c && char.IsLetter(c)) continue;
            clean.Append(c);
        }
        return clean.ToString();
    }

    private static List<string> Split(string folded)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (char c in folded + " ")
        {
            if (char.IsLetterOrDigit(c) || c == '*') word.Append(c);
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        return words;
    }

    /// <summary>One letter wrong, missing, too many or two swapped.</summary>
    public static bool Close(string a, string b)
    {
        if (a == b) return true;
        if (Mathf.Abs(a.Length - b.Length) > 1) return false;
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        if (a.Length == b.Length)
            return string.CompareOrdinal(a, i + 1, b, i + 1, a.Length) == 0 ||
                   (i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && string.CompareOrdinal(a, i + 2, b, i + 2, a.Length) == 0);
        return a.Length > b.Length ? a.Substring(i + 1) == b.Substring(i) : a.Substring(i) == b.Substring(i + 1);
    }

    private static string Correct(string word)
    {
        if (word.EndsWith("aa") || word.EndsWith("oo") && word.Length < 5) word = word.Substring(0, word.Length - 1); // "jaa", "joo"
        if (word.Length < 5 || Known.Contains(word) || German.Has(word) || English.Has(word)) return word;
        foreach (string known in Known) if (known[0] == word[0] && Close(known, word)) return known;
        return word;
    }

    public static bool IsGerman(string text) => LanguageScore(text) > 0;

    /// <summary>Above 0 German, below 0 English, 0 could be both.</summary>
    public static int LanguageScore(string text)
    {
        int score = text.IndexOfAny(new[] { 'ä', 'ö', 'ü', 'ß' }) >= 0 ? 2 : 0;
        foreach (string word in Split(Fold(text))) score += (German.Has(word) ? 1 : 0) - (English.Has(word) ? 1 : 0);
        return score;
    }

    /// <summary>Is this a name, or the start of one, as friends write it?</summary>
    private static bool Names(string word, string name)
    {
        string full = Fold(name).Replace(" ", "");
        string first = Fold(name.Split(' ')[0]);
        if (word == full || word == first) return true;
        if (Known.Contains(word) || Filler.Has(word) || German.Has(word) || English.Has(word)) return false;
        return word.Length >= 3 && first.Length > word.Length && first.StartsWith(word) || word.Length >= 4 && first.Length >= 4 && Close(word, first);
    }

    // --- Reading ---

    /// <summary>history: everything that was written before, the newest last. near: the only player close to the writer, or Nobody.</summary>
    public static ChatLine Read(ulong from, string text, float time, IReadOnlyList<(ulong id, string name)> players, IReadOnlyList<ChatLine> history, ulong near = GameRules.Nobody)
    {
        var line = new ChatLine { from = from, text = text, time = time };
        string folded = Fold(text);
        List<string> raw = Split(folded);
        var words = new List<string>();
        var names = new List<(int at, ulong id)>();
        foreach (string word in raw)
        {
            ulong who = GameRules.Nobody;
            foreach ((ulong id, string name) in players) if (Names(word, name)) { who = id; break; }
            if (who != GameRules.Nobody)
            {
                names.Add((words.Count, who));
                words.Add("@name");
            }
            else words.Add(Correct(word));
        }
        var s = new Sentence(words);
        int first = words.FindIndex(w => !Filler.Has(w) && w != "@name");
        var body = new Sentence(first < 0 ? new List<string>() : words.Skip(first).ToList());

        int score = LanguageScore(text);
        line.german = score != 0 ? score > 0 : history.Count > 0 && history[history.Count - 1].german;
        line.negative = Not.In(s);
        bool mark = text.Contains('?');
        bool was = words.Contains("was") && names.Count > 0 && score < 0; // English "was", not German
        bool asks = was ? body.Starts(Where) || body.Starts(Who) : body.Starts(Where) || body.Starts(Who) || body.Starts(Why) || body.Starts(What) || body.Starts(How) || Doing.In(s) || Opinion.In(s) || Company.In(s);
        bool told = first > 0 && words[first - 1] == "@name" && IsWords.Has(words[first]) && !You.Has(words[Mathf.Min(first + 1, words.Count - 1)]) && !What.Has(words[Mathf.Min(first + 1, words.Count - 1)]); // "alex ist komisch" is no question
        bool verbFirst = !told && body.Starts(VerbFirst) && body.words.Count > 1 && !(body.Starts(new[] { Come, Going }) && !mark && !s.line.Contains(" mit "));
        line.question = mark || asks || (verbFirst && (You.In(s) || YouAll.In(s) || names.Count > 0));
        bool mine = I.In(s);

        // Spoken to, or spoken about?
        bool secondPerson = You.In(s), plural = YouAll.In(s);
        foreach ((int at, ulong id) in names)
        {
            string before = at > 0 ? words[at - 1] : "", after = at + 1 < words.Count ? words[at + 1] : "";
            bool spokenTo = text.Contains("@" + GameRules.NameOf(id)) || You.Has(after) || before == "du" || before == "you" || before == "u" || after == "komm" || after == "come" ||
                            (!(IsWords.Has(after) && !(after == "was" && You.In(s)) && !(at + 2 < words.Count && You.Has(words[at + 2]))) && !(AboutWords.Has(before) && at > 0) && (at == 0 || at == words.Count - 1 || secondPerson || Filler.Has(before)));
            if (spokenTo && id != from && !(at > 0 && at < words.Count - 1 && !secondPerson && !Filler.Has(before))) { if (!line.to.Contains(id)) line.to.Add(id); }
            else if (id != from) line.about = id;
        }
        // "its jan", "jan?" or only "jan" in a discussion is about jan, "jan!" alone calls him
        if (line.to.Count == 1 && words.Count == 1 && history.Count > 0 && time - history[history.Count - 1].time < 20f && (history[history.Count - 1].act == Act.AskWho || history[history.Count - 1].act == Act.AskOpinion || history[history.Count - 1].act == Act.Vote))
        {
            line.about = line.to[0];
            line.to.Clear();
        }
        line.everyone = plural && line.to.Count == 0;

        line.place = FindPlace(s);
        FindAct(line, s, body, asks, mine, secondPerson, mark);

        // "do not go there" calls nobody
        if (line.negative && !line.question && line.IsCall && line.act != Act.Stay && line.act != Act.Wait) line.act = Act.Report;

        ChatLine last = null, toMe = null;
        for (int i = history.Count - 1; i >= 0 && time - history[i].time < 30f; i--)
        {
            if (history[i].from == from) continue;
            last ??= history[i];
            if (toMe == null && history[i].question && (history[i].IsFor(from) || history[i].everyone || history[i].to.Count == 0)) toMe = history[i];
        }
        bool reacts = !line.question && !line.IsCall && line.to.Count == 0 && !line.everyone;
        if (reacts && toMe != null && (line.act != Act.Accuse || toMe.act == Act.AskWho || toMe.act == Act.AskOpinion)) line.answers = toMe;
        // "du" without a name: the one who has just spoken to the writer, else whoever stands next to the writer
        if (line.to.Count == 0 && !line.everyone && secondPerson)
        {
            if (last != null && (last.IsFor(from) || last.answers?.from == from || line.act == Act.AskHuman || line.act == Act.AskWhy || time - last.time < 12f)) line.to.Add(last.from);
            else if (near != GameRules.Nobody) line.to.Add(near);
        }
        if (line.act == Act.Accuse && line.about == GameRules.Nobody && line.to.Count == 1) line.about = line.to[0];
        // Answering an accusation with "no" defends the writer
        if (line.act == Act.No && last != null && last.act == Act.Accuse && last.about == from) line.act = Act.Defend;
        if (line.act == Act.Defend && line.about == GameRules.Nobody) line.about = from;
        return line;
    }

    private static bool Starts(this Sentence s, Words[] any) => any.Any(s.Starts);

    private static int FindPlace(Sentence s)
    {
        int best = NoPlace, length = 0;
        for (int i = 0; i < RoomWords.Length; i++)
        {
            if (!RoomWords[i].In(s)) continue;
            // "upper back hall" is more than "back hall"
            int found = s.words.Where(RoomWords[i].Has).Select(w => w.Length).DefaultIfEmpty(20).Max();
            if (found > length) (best, length) = (RoomOf(i), found);
        }
        if (best != NoPlace) return best;
        foreach ((int place, Words words) in Areas) if (words.In(s)) return place;
        return NoPlace;
    }

    private static int RoomOf(int known)
    {
        if (ItemSpawner.Instance == null) return known;
        for (int room = 0; room < ItemSpawner.Instance.roomNames.Length; room++) if (House.RoomNumber(room) == known) return room;
        return NoPlace;
    }

    private static void FindAct(ChatLine line, Sentence s, Sentence body, bool asks, bool mine, bool secondPerson, bool mark)
    {
        bool q = line.question, named = line.about != GameRules.Nobody, hacked = Hacked.In(s), strange = Strange.In(s), ordered = !q && !mine;

        // A little test: "write banana if you are real", "what is 3+4", "jump"
        if (TrySum(line, q))
        {
            if (named && line.to.Count == 0) line.to.Add(line.about);
            line.about = GameRules.Nobody;
            return;
        }
        if (body.Starts(Command) && !mine && body.words.Count > 1)
        {
            line.act = Act.Say;
            List<string> rest = body.words.Skip(1).SkipWhile(w => w == "mal" || w == "was" || w == "etwas" || w == "something" || w == "the" || w == "word" || w == "das" || w == "wort" || w == "in" || w == "chat" || w == "please" || w == "bitte" || w == "@name" || w == "doch").ToList();
            int end = rest.FindIndex(w => w == "wenn" || w == "if" || w == "falls" || w == "to" || w == "damit" || w == "when" || w == "sonst" || w == "or" || w == "oder" || w == "so" || w == "in");
            if (end >= 0) rest = rest.Take(end).ToList();
            line.wanted = rest.Count is > 0 and <= 4 ? string.Join(" ", rest) : "";
            return;
        }
        if (!mine || q)
            foreach ((string move, Words words) in Moves)
            {
                int at = words.At(s);
                if (at < 0 && !words.In(s) || s.words.Count > 9 || Why.In(s) || named && line.to.Count == 0 || q && !(s.line.Contains(" can ") || s.line.Contains(" kannst ") || s.line.Contains(" konnt "))) continue;
                (line.act, line.wanted) = (Act.Show, move);
                return;
            }

        if (Company.In(s)) { line.act = Act.AskCompany; return; }
        if (Plan.In(s) && s.words.Count <= 8 && !named) { line.act = Act.AskPlan; line.question = true; return; }
        if (Doing.In(s)) { line.act = Act.AskDoing; return; }
        if (q && hacked && (secondPerson || line.to.Count > 0) && !Who.In(body) && !Opinion.In(s)) { line.act = Act.AskHuman; return; }
        if (q && !mine && secondPerson && !named && body.Starts(VerbFirst) && Human.In(s)) { line.act = Act.AskHuman; return; }
        if (q && named && Seen.In(s)) { line.act = Act.AskWhere; return; }
        if (Opinion.In(s) && !named) { line.act = Who.In(s) || hacked || !secondPerson ? Act.AskWho : Act.AskOpinion; return; }
        if (Opinion.In(s) || q && named && (hacked || strange || Trust.In(s))) { line.act = Act.AskOpinion; return; }

        // Somebody is blamed or cleared
        if (!q && named && line.negative && s.words.Count <= 6 && (ItIs.In(s) || s.line.Contains(" ist es ") || s.line.Contains(" wars ") || s.line.Contains(" war es ") || s.line.Contains(" its ") || s.line.Contains(" it is ") || s.line.Contains(" isnt it "))) { line.act = Act.Defend; return; }
        if (mine && line.negative && hacked && !named && !Believe.In(s)) { line.act = Act.Defend; line.about = line.from; return; }
        if (!q && (named || secondPerson || line.to.Count > 0))
        {
            bool trusts = Trust.In(s) && !(hacked && !line.negative) || hacked && line.negative;
            if (trusts && named) { line.act = Act.Defend; return; }
            if (hacked && !line.negative || strange || ItIs.In(s)) { line.act = Act.Accuse; return; }
            if (named && Voting.In(s)) { line.act = Act.Vote; return; }
            if (named && Believe.In(s) && !line.IsCall && s.words.Count <= 7 && !Danger.In(s) && !Item.In(s) && line.place == NoPlace) { line.act = line.negative ? Act.Defend : Act.Accuse; return; }
            if (named && s.words.Count == 1) { line.act = Act.Accuse; return; }
        }
        if (Who.In(body) && q)
        {
            if (Voting.In(s)) { line.act = Act.AskVote; return; }
            if (Item.In(s)) { line.act = Act.AskItem; return; }
            if (!Follow.In(s) && !Power.In(s)) { line.act = Where.In(s) ? Act.AskWhere : Danger.In(s) && !hacked ? Act.AskEvent : Act.AskWho; return; }
        }
        if (Why.In(s)) { line.act = Act.AskWhy; return; }
        if (Where.In(s) && !mine) { line.act = Item.In(s) ? Act.AskItem : Act.AskWhere; return; }

        // Calls. "ich komme" is an answer, not a call
        bool coming = OnMyWay.In(s) && !Come.In(new Sentence(s.words.Where(w => w != "komme" && w != "coming").ToList())) && !Follow.In(s);
        if (coming && !q) { line.act = Act.Coming; return; }
        if (Stay.In(s)) { line.act = Act.Stay; return; }
        if (Follow.In(s)) { line.act = Act.Follow; return; }
        bool somewhere = line.place != NoPlace;
        if (Meeting.In(s) && !mine && somewhere) { line.act = Act.Meet; line.everyone |= line.to.Count == 0; return; }
        if (Power.In(s) && !somewhere || Power.In(s) && line.place >= 0 && House.RoomNumber(line.place) == 1)
        {
            bool toGenerator = Going.In(s) || Come.In(s) || Lets.In(s) || Meeting.In(s);
            line.act = toGenerator && (ordered || Lets.In(s)) || Who.In(s) || s.line.Contains(" jemand ") || s.line.Contains(" someone ") || s.line.Contains(" anyone ") || s.line.Contains(" need ") || s.line.Contains(" brauchen ") || s.line.Contains(" repair ") || s.line.Contains(" fix ") || s.line.Contains(" reparier") ? Act.Repair : mine && s.line.Contains(" bin ") ? Act.Place : q ? Act.AskYesNo : Act.Report;
            return;
        }
        if (Meeting.In(s) && !mine) { line.act = Act.Meet; line.everyone |= line.to.Count == 0; return; }
        if (Come.In(s) && !mine && !s.line.Contains(" she ") && (!s.line.Contains(" her ") || s.line.Contains(" komm")) || Come.In(s) && s.line.Contains(" zu mir "))
        {
            line.act = somewhere && line.place != Here ? Act.Meet : Act.Come;
            if (line.to.Count == 0 && !secondPerson) line.everyone = true;
            return;
        }
        if (somewhere && line.place != Here && (Lets.In(s) || Going.In(s) && !mine && !q || ordered && (line.to.Count > 0 || line.everyone) && s.words.Count <= 5 && !s.line.Contains(" ist ") && !s.line.Contains(" is ")))
        {
            line.act = Act.Meet;
            line.everyone |= line.to.Count == 0;
            return;
        }
        if (Waiting.In(s) && (!mine || s.line.Contains(" for me ") || s.line.Contains(" auf mich ")) && s.words.Count <= 5) { line.act = Act.Wait; return; }

        if (Voting.In(s)) { line.act = q ? Act.AskVote : Act.Vote; line.everyone |= line.to.Count == 0 && !mine; return; }
        if (Item.In(s)) { line.act = q ? Act.AskItem : mine ? Act.Talk : Act.Report; return; }
        if (Danger.In(s) || Heard.In(s) && q) { line.act = q ? Act.AskEvent : Act.Report; return; }

        // Short reactions
        if (NoIdea.In(s)) { line.act = Act.Unsure; return; }
        if (Regret.In(s)) { line.act = Act.Sorry; return; }
        if (Thank.In(s)) { line.act = Act.Thanks; return; }
        if (q) { line.act = Act.AskYesNo; return; }
        if (somewhere && (mine || s.words.Count <= 4)) { line.act = Act.Place; return; }
        if (Disagree.In(s) && (s.Starts(Disagree) || s.words.Count <= 4)) { line.act = Act.No; return; }
        if (Agree.In(s) && (s.Starts(Agree) || s.words.Count <= 3)) { line.act = Act.Yes; return; }
        if (Laugh.In(s)) { line.act = Act.Laugh; return; }
        if (Hello.In(s) && s.words.Count <= 3) line.act = Act.Greet;
    }

    private static bool TrySum(ChatLine line, bool question)
    {
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(line.text.ToLowerInvariant(), @"(\d{1,3})\s*(\+|-|\*|x|plus|minus|mal|times)\s*(\d{1,3})");
        if (!m.Success || !(question || line.text.Trim().Length < 14)) return false;
        int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[3].Value);
        line.act = Act.Count;
        line.wanted = (m.Groups[2].Value switch { "+" => a + b, "plus" => a + b, "-" => a - b, "minus" => a - b, _ => a * b }).ToString();
        return true;
    }
}
