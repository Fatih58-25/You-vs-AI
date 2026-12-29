using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// What the AI has learned about one player by watching: how somebody walks, stops, looks around, types and writes.
/// It never repeats a player word for word. It decides what fits the situation and then says it the way this player would.
/// Lives on the server only.
/// </summary>
public class Mimic
{
    public const float StepSeconds = 0.2f;

    // --- Movement ---

    public struct Step { public Vector3 position; public float yaw; public bool crouched; }
    public readonly List<Step> steps = new List<Step>();
    public readonly List<int> voices = new List<int>();
    public readonly List<int> dances = new List<int>();

    private readonly List<float> pauses = new List<float>(); // how long the player stands still
    private readonly List<float> ways = new List<float>(); // how long the player walks without stopping
    private int still, moving, running, sneaking, together, jumps;
    private float since, turned;
    private bool wasStill = true, wasJumping;

    private float Minutes => steps.Count * StepSeconds / 60f;
    public float RunShare => (running + 15f) / (moving + 60f);
    public float SneakShare => (sneaking + 1f) / (moving + 40f);
    /// <summary>Share of the time close to somebody else.</summary>
    public float Sociable => (together + 60f) / (steps.Count + 150f);
    public float JumpsPerMinute => (jumps + 0.3f) / (Minutes + 1f);
    public float DancesPerMinute => dances.Count / (Minutes + 0.5f);
    public float VoicesPerMinute => voices.Count / (Minutes + 0.5f);
    public float MessagesPerMinute => messages.Count / (Minutes + 0.5f);
    /// <summary>Degrees per second while standing still.</summary>
    public float LookSpeed => Mathf.Clamp((turned + 40f) / (still * StepSeconds + 1f), 8f, 140f);

    public float Pause() => pauses.Count < 4 ? Random.Range(0.6f, 4f) : Mathf.Min(12f, pauses[Random.Range(0, pauses.Count)] * Random.Range(0.8f, 1.25f));
    public float Way() => ways.Count < 4 ? Random.Range(3f, 9f) : Mathf.Max(1f, ways[Random.Range(0, ways.Count)] * Random.Range(0.8f, 1.25f));

    /// <summary>Called five times per second for every living player.</summary>
    public void Watch(Vector3 position, float yaw, bool crouched, bool jumping, bool nearOthers)
    {
        var step = new Step { position = position, yaw = yaw, crouched = crouched };
        if (steps.Count > 0)
        {
            Vector3 way = position - steps[steps.Count - 1].position;
            way.y = 0f;
            float speed = way.magnitude / StepSeconds;
            if (speed < 15f) // not teleported
            {
                bool isStill = speed < 0.4f;
                if (isStill)
                {
                    still++;
                    turned += Mathf.Abs(Mathf.DeltaAngle(steps[steps.Count - 1].yaw, yaw));
                }
                else
                {
                    moving++;
                    if (speed > 4.4f) running++;
                    if (crouched) sneaking++;
                }
                if (isStill != wasStill)
                {
                    if (since > 0.3f) (wasStill ? pauses : ways).Add(since);
                    since = 0f;
                    wasStill = isStill;
                }
                since += StepSeconds;
            }
        }
        if (jumping && !wasJumping) jumps++;
        wasJumping = jumping;
        if (nearOthers) together++;
        steps.Add(step);
    }

    // --- Writing: what was learned ---

    public readonly List<string> messages = new List<string>();
    private readonly List<float> typing = new List<float>(); // characters per second, from opening the chat to sending
    private readonly HashSet<string> said = new HashSet<string>();

    public void Read(string message, float seconds)
    {
        messages.Add(message);
        if (seconds > 0.4f) typing.Add(Mathf.Clamp(message.Length / seconds, 0.8f, 12f));
    }

    /// <summary>As long as this player would need for a text of this length.</summary>
    public float TypingTime(string text)
    {
        float speed = 4.2f;
        if (typing.Count > 0) speed = typing.OrderBy(t => t).ElementAt(typing.Count / 2);
        return 0.7f + text.Length / speed * Random.Range(0.85f, 1.25f);
    }

    public enum Topic { Greet, AskWhere, Here, AskKey, Key, AskWho, Accuse, Deny, Unsure, Coming, Wait, Power, Scared, Vote, Escape, Yes, No, Laugh, Confused, Search, Alone, Excuse }

    /// <summary>What is going on around the body right now.</summary>
    public struct Situation
    {
        public int room; // -1 = hallway
        public string near, other, suspect; // names, may be null
        public GameRules.Phase phase;
        public bool dark, voteOpen, hasVoted;
    }

    private static readonly string[] GermanWords = { "ich", "du", "wo", "ist", "bist", "hier", "nicht", "und", "der", "die", "das", "schlüssel", "schluessel", "was", "wer", "seid", "hab", "bin", "ja", "nein", "nee", "mal", "wir", "ihr", "komm", "kommt", "hallo", "jemand", "ein", "eine", "noch", "schon", "glaub", "alter", "digga", "warte", "leute", "im", "auf", "mit", "kp", "war", "mich", "mir", "oben", "unten" };
    private static readonly string[] EnglishWords = { "i", "you", "u", "where", "is", "are", "here", "not", "and", "the", "key", "what", "who", "have", "am", "im", "yes", "no", "we", "come", "hello", "hey", "someone", "a", "still", "think", "wait", "guys", "at", "with", "idk", "was", "me", "my", "upstairs", "downstairs", "it", "its", "to" };

    private static string[] Words(string text) => Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{N}']+").Where(w => w.Length > 0).ToArray();

    private static int Language(string text)
    {
        int score = 0;
        foreach (string word in Words(text)) score += (Array.IndexOf(GermanWords, word) >= 0 ? 1 : 0) - (Array.IndexOf(EnglishWords, word) >= 0 ? 1 : 0);
        return score + (Regex.IsMatch(text, "[äöüß]") ? 2 : 0);
    }

    /// <summary>The language of the player. Whoever has not written yet answers in the language of the question.</summary>
    public bool German(string question = null)
    {
        int score = messages.Skip(Mathf.Max(0, messages.Count - 12)).Sum(Language);
        return score != 0 ? score > 0 : question != null && Language(question) > 0;
    }

    // --- What is this message about? ---

    private static bool Has(string message, string pattern) => Regex.IsMatch(message, pattern, RegexOptions.IgnoreCase);

    private static readonly (Topic topic, string pattern)[] Patterns =
    {
        (Topic.Deny, @"\b(nicht ich|ich bin.*(nicht|kein)|bins nicht|not me|i'?m not|im human|bin ein mensch)\b"),
        (Topic.AskWhere, @"\b(wo (seid|bist|sind|ist|steckt)|wo\?|where|wya|wru|wo ihr|wo du)\b"),
        (Topic.AskWho, @"\b(wer (ist|war|glaubt|denkt)|wen |who|whos|verdacht)\b"),
        (Topic.AskKey, @"(schl(ü|ue|u)ssel|key).*\?|\b(wer|hat|has|have|anyone).*(schl(ü|ue|u)ssel|key)"),
        (Topic.Key, @"(schl(ü|ue|u)ssel|\bkeys?\b|batterie|battery|taschenlampe|flashlight|lampe)"),
        (Topic.Vote, @"\b(vote|voted|voting|stempel\w*|stimm\w*|abstimm\w*|w(ä|ae)hl\w*|stamp\w*|portr\w+)\b"),
        (Topic.Accuse, @"\b(ist die ki|ist es|sus|is the ai|verd(ä|ae)chtig|komisch|weird|gehackt|hacked|its (?!not)\w+$)\b"),
        (Topic.Power, @"\b(strom|generator|licht|dunkel|power|lights?|dark|repar\w*|repair\w*|fix)\b"),
        (Topic.Scared, @"\b(monster|clown|zombie|angst|scared|hilfe|help|aa+h*|omg|wtf|geh(ö|oe)rt|heard|erschr\w*|scary|gruselig)\b"),
        (Topic.Escape, @"\b(aufzug|elevator|ausgang|exit|raus|escape|lift)\b"),
        (Topic.Coming, @"\b(komm\w*|come|coming|omw|unterwegs)\b"),
        (Topic.Wait, @"\b(warte\w*|wait|sek|moment|gleich)\b"),
        (Topic.Greet, @"^(hi+|hey+|hallo+|hello+|yo+|moin|servus|na)\b"),
        (Topic.Laugh, @"(\bhaha\w*|\blol\b|xd|\blmao\b|\bhehe\w*)"),
        (Topic.Here, @"\b(bin (im|in|bei|beim|hier|oben|unten)|i'?m (in|at)|im (in|at)|hier)\b"),
        (Topic.Unsure, @"\b(kp|ka|keine ahnung|wei(ß|ss) nicht|idk|dunno|no idea)\b"),
        (Topic.Yes, @"^(ja+|jo+|jap|ok\w*|yes|yeah|yep|k|sure|klar)\b"),
        (Topic.No, @"^(ne+|nein|no+|nope|nah|nö)\b")
    };

    private static Topic? About(string message)
    {
        foreach ((Topic topic, string pattern) in Patterns) if (Has(message, pattern)) return topic;
        return null;
    }

    // --- What to say ---

    /// <summary>{in} = the own room, {to} = another room, {name} = somebody, {near} = who is here, {sus} = who gets the blame.</summary>
    private static readonly Dictionary<Topic, (string[] de, string[] en)> Lines = new Dictionary<Topic, (string[], string[])>
    {
        [Topic.Greet] = (new[] { "hi", "hey", "hallo", "na", "hey {near}" }, new[] { "hi", "hey", "hello", "hey {near}", "yo" }),
        [Topic.AskWhere] = (new[] { "wo seid ihr?", "wo bist du {name}?", "wo ist {name}?", "wo sind alle?", "ist noch jemand unten?", "ist jemand {to}?" }, new[] { "where are you?", "where are you {name}?", "where is {name}?", "where is everyone?", "anyone downstairs?", "is anyone {to}?" }),
        [Topic.Here] = (new[] { "bin {in}", "{in}", "ich bin gerade {in}", "{in} mit {near}", "bin {in} und du?", "noch {in}", "bin {in}, hier ist nichts" }, new[] { "i'm {in}", "{in}", "i'm {in} right now", "{in} with {near}", "i'm {in}, you?", "still {in}", "i'm {in}, nothing here" }),
        [Topic.AskKey] = (new[] { "hat jemand einen schlüssel gesehen?", "wer braucht noch einen schlüssel?", "habt ihr alle euren schlüssel?", "liegt bei euch eine batterie?", "hab noch keine batterie" }, new[] { "anyone seen a key?", "who still needs a key?", "do you all have your key?", "is there a battery near you?", "no battery yet" }),
        [Topic.Key] = (new[] { "hab meinen schlüssel", "ich hab ihn noch", "ich hab alles", "{in} war kein schlüssel", "{in} liegt nichts mehr" }, new[] { "got my key", "i still have it", "i have everything", "no key {in}", "nothing left {in}" }),
        [Topic.AskWho] = (new[] { "wer glaubt ihr ist es?", "wer war gerade alleine?", "wen verdächtigt ihr?", "wer war vorhin {to}?", "was denkst du {name}?" }, new[] { "who do you think it is?", "who was alone just now?", "who do you suspect?", "who was {to} before?", "what do you think {name}?" }),
        [Topic.Accuse] = (new[] { "ich glaube {sus} ist es", "{sus} ist komisch", "{sus} läuft so komisch", "{sus} war lange alleine", "{sus} schreibt fast nichts", "{sus} stand {to} nur rum", "habt ihr {sus} beobachtet?" }, new[] { "i think it's {sus}", "{sus} is weird", "{sus} walks so weird", "{sus} was alone for a long time", "{sus} barely writes", "{sus} was just standing {to}", "did you watch {sus}?" }),
        [Topic.Deny] = (new[] { "ich bin es nicht", "nein ich bin es nicht", "warum ich?", "was hab ich gemacht?", "ich war die ganze zeit {in}", "frag {near}, ich war bei {near}", "dann ist es {sus}, ich nicht" }, new[] { "it's not me", "no it's not me", "why me?", "what did i do?", "i was {in} the whole time", "ask {near}, i was with {near}", "it's {sus}, not me" }),
        [Topic.Unsure] = (new[] { "keine ahnung", "bin mir nicht sicher", "schwer zu sagen", "keine ahnung, vielleicht {sus}" }, new[] { "i don't know", "not sure", "hard to say", "i don't know, maybe {sus}" }),
        [Topic.Coming] = (new[] { "komme", "bin unterwegs", "ok komme", "komme zu dir" }, new[] { "coming", "on my way", "ok coming", "coming to you" }),
        [Topic.Wait] = (new[] { "warte kurz", "warte", "gleich", "moment" }, new[] { "wait a sec", "wait", "one sec", "in a moment" }),
        [Topic.Power] = (new[] { "wer geht zum generator?", "ich gehe zum generator", "ist jemand am generator?", "ich sehe nichts", "wir brauchen strom", "kommt jemand mit in den keller?" }, new[] { "who goes to the generator?", "i'm going to the generator", "anyone at the generator?", "i can't see anything", "we need power", "anyone coming to the basement with me?" }),
        [Topic.Scared] = (new[] { "was war das?", "habt ihr das gehört?", "hier war gerade ein monster", "{in} war ein monster", "ich hab mich so erschrocken", "ich gehe da nicht alleine hin" }, new[] { "what was that?", "did you hear that?", "there was a monster", "monster {in}", "that scared me so much", "i'm not going there alone" }),
        [Topic.Vote] = (new[] { "ich hab schon gestimmt", "wen wählt ihr?", "ich stimme für {sus}", "wer hat noch nicht gestimmt?", "kommt zu den portraits" }, new[] { "i already voted", "who are you voting for?", "i'm voting for {sus}", "who hasn't voted yet?", "come to the portraits" }),
        [Topic.Escape] = (new[] { "alle zum aufzug", "ich hab meinen schlüssel", "wo ist mein aufzug?", "schnell raus hier" }, new[] { "everyone to the elevator", "i have my key", "where is my elevator?", "let's get out of here" }),
        [Topic.Yes] = (new[] { "ja", "ok", "ja klar", "glaube schon" }, new[] { "yes", "ok", "sure", "i think so" }),
        [Topic.No] = (new[] { "nein", "ne noch nicht", "glaube nicht" }, new[] { "no", "no not yet", "don't think so" }),
        [Topic.Laugh] = (new[] { "haha", "haha ja", "haha was" }, new[] { "haha", "haha yes", "haha what" }),
        [Topic.Confused] = (new[] { "hä?", "was meinst du?", "wie?", "was?" }, new[] { "huh?", "what do you mean?", "what?" }),
        [Topic.Search] = (new[] { "ich suche {in}", "ich schaue mal {to} nach", "{to} war noch keiner oder?", "wer sucht oben?" }, new[] { "searching {in}", "going to look {to}", "nobody checked {to} yet right?", "who is searching upstairs?" }),
        [Topic.Excuse] = (new[] { "war am suchen", "hab nicht in den chat geschaut", "ich muss mich konzentrieren", "bin doch da" }, new[] { "was searching", "didn't look at the chat", "i have to focus", "i'm here" }),
        [Topic.Alone] = (new[] { "kommt jemand mit?", "bin alleine {in}", "bleiben wir zusammen?", "wer ist noch bei mir?" }, new[] { "anyone coming with me?", "i'm alone {in}", "should we stay together?", "who is still with me?" })
    };

    /// <summary>Same order as the German room names in House.</summary>
    private static readonly string[] InGerman = { "im heizraum", "beim generator", "im weinkeller", "im kellerflur", "in der leichenhalle", "im kontrollraum", "im lager", "im salon", "in der bibliothek", "im arbeitszimmer", "im foyer", "in der halle", "im hinterflur", "im wintergarten", "im speisesaal", "in der küche", "in der vorratskammer", "im kinderzimmer", "im schlafzimmer", "im atelier", "im bad", "in der ankleide", "in der galerie", "im gästezimmer", "oben im flur", "im puppenzimmer", "in der kapelle", "im serverraum" };

    public static string InRoom(int room, bool german)
    {
        if (room < 0) return german ? "im flur" : "in the hallway";
        int i = House.RoomNumber(room);
        if (german) return i >= 0 ? InGerman[i] : "im flur";
        string name = House.RoomName(room);
        return name == "generator room" ? "at the generator" : name == "upper back hall" ? "upstairs in the hall" : "in the " + name;
    }

    /// <summary>What would this player write now, without being asked? Depends on what everybody is busy with and on what this player usually writes about.</summary>
    public string Chat(Situation now)
    {
        var weights = new Dictionary<Topic, float>();
        void Add(Topic topic, float weight) => weights[topic] = weight;
        switch (now.phase)
        {
            case GameRules.Phase.Keys:
                Add(Topic.AskKey, 2f); Add(Topic.Key, 2f); Add(Topic.Search, 2f); Add(Topic.AskWhere, 1.5f); Add(Topic.Alone, 0.7f);
                break;
            case GameRules.Phase.Escape:
                Add(Topic.Escape, 4f); Add(Topic.AskWhere, 1f); Add(Topic.Wait, 0.5f);
                break;
            default:
                if (now.dark) { Add(Topic.Power, 3f); Add(Topic.Scared, 1.5f); }
                if (now.voteOpen) { Add(Topic.Vote, 2.5f); Add(Topic.Accuse, 2.5f); Add(Topic.AskWho, 2f); }
                else { Add(Topic.AskWho, 1f); Add(Topic.Accuse, 0.7f); }
                Add(Topic.AskWhere, 1.2f); Add(Topic.Here, 1f); Add(Topic.Alone, now.near == null ? 1.5f : 0.3f); Add(Topic.Search, 0.5f);
                break;
        }
        // A player who always asks where the others are does that in every situation
        foreach (string message in messages)
            if (About(message) is Topic usual && weights.ContainsKey(usual)) weights[usual] += 1.2f;

        float dice = Random.value * weights.Values.Sum();
        foreach (KeyValuePair<Topic, float> pair in weights)
        {
            dice -= pair.Value;
            if (dice <= 0f) return Say(pair.Key, now, German());
        }
        return null;
    }

    /// <summary>The answer to somebody else, null if there is nothing to say.</summary>
    public string Answer(string question, bool toMe, Situation now)
    {
        bool german = German(question);
        bool asks = question.Contains("?") || Has(question, @"^(wo|wer|was|wie|hast|habt|bist|seid|where|who|what|how|did|do|are|have)\b");
        bool blamed = toMe && Has(question, @"\b(ki|ai|sus|hacked|gehackt|bist du (die|der|das|ein|es|echt)|du bist|are you (the|an?|real|human)|it'?s|glaube?|think|komisch|weird|robot|bot|mensch|human)\b");
        if (toMe && Has(question, @"\b(warum|wieso|why)\b.*\b(leise|still|ruhig|schreib\w*|sagst|antwort\w*|quiet|silent|say|answer\w*|standing|stehst)\b")) return Say(Topic.Excuse, now, german);
        if (blamed) return Say(Topic.Deny, now, german);
        switch (About(question))
        {
            case Topic.AskWhere: return Say(Topic.Here, now, german);
            case Topic.AskKey: return Say(Topic.Key, now, german);
            case Topic.Key: return asks ? Say(Topic.Key, now, german) : toMe ? Say(Topic.Yes, now, german) : null;
            case Topic.AskWho: return Say(Random.value < 0.55f ? Topic.Accuse : Topic.Unsure, now, german);
            case Topic.Accuse: return Say(Random.value < 0.4f ? Topic.Yes : Random.value < 0.6f ? Topic.Unsure : Topic.Accuse, now, german);
            case Topic.Vote: return now.hasVoted ? german ? Style("hab schon", true) : Style("already did", false) : Say(Random.value < 0.5f ? Topic.Vote : Topic.Wait, now, german);
            case Topic.Power: return Say(now.dark ? Topic.Power : Topic.Yes, now, german);
            case Topic.Scared: return Random.value < 0.5f ? Say(Topic.AskWhere, now, german) : Say(Topic.Scared, now, german);
            case Topic.Escape: return Say(Random.value < 0.5f ? Topic.Wait : Topic.Coming, now, german);
            case Topic.Coming: return Say(Random.value < 0.7f ? Topic.Coming : Topic.Wait, now, german);
            case Topic.Greet: return Say(Topic.Greet, now, german);
            case Topic.Laugh: return Say(Topic.Laugh, now, german);
        }
        if (asks) return Say(toMe && Random.value < 0.35f ? Topic.Confused : Random.value < 0.4f ? Topic.Unsure : Random.value < 0.5f ? Topic.Yes : Topic.No, now, german);
        return toMe || Random.value < 0.3f ? Say(Topic.Yes, now, german) : null;
    }

    public string Say(Topic topic, Situation now, bool german)
    {
        string text = Rework(topic, now, german) ?? Compose(topic, now, german);
        if (text == null) return null;
        said.Add(Style(text, german, false));
        text = Style(text, german);
        said.Add(text);
        return text;
    }

    /// <summary>From the general sentences: long enough for a player who writes a lot, short for one who does not.</summary>
    private string Compose(Topic topic, Situation now, bool german)
    {
        (string[] de, string[] en) = Lines[topic];
        var options = new List<string>();
        foreach (string line in german ? de : en)
        {
            string text = FillIn(line, now, german);
            if (text != null && !said.Contains(Style(text, german, false))) options.Add(text);
        }
        if (options.Count == 0) return topic == Topic.Yes || topic == Topic.No || topic == Topic.Laugh ? german ? de[0] : en[0] : null;
        float length = messages.Count == 0 ? 3.5f : (float)messages.Average(m => Words(m).Length);
        // The best two or three by length, and then by chance
        return options.OrderBy(o => Mathf.Abs(Words(o).Length - length) + Random.Range(0f, 2.5f)).First();
    }

    private static string FillIn(string line, Situation now, bool german)
    {
        if (line.Contains("{near}") && now.near == null || line.Contains("{name}") && now.other == null || line.Contains("{sus}") && now.suspect == null) return null;
        int rooms = ItemSpawner.Instance != null ? ItemSpawner.Instance.roomNames.Length : 0;
        string elsewhere = InRoom(rooms == 0 ? -1 : Random.Range(0, rooms), german);
        return line.Replace("{in}", InRoom(now.room, german)).Replace("{to}", elsewhere).Replace("{near}", now.near).Replace("{name}", now.other).Replace("{sus}", now.suspect);
    }

    /// <summary>An own sentence of the player about the same thing, but about the room and the people of now. Without anything to change it is not used, that would be a copy.</summary>
    private string Rework(Topic topic, Situation now, bool german)
    {
        if (messages.Count == 0 || Random.value > 0.6f) return null;
        foreach (string message in messages.OrderBy(_ => Random.value))
        {
            if (About(message) != topic || message.Length > 70) continue;
            string text = message;
            for (int room = 0; ItemSpawner.Instance != null && room < ItemSpawner.Instance.roomNames.Length; room++)
            {
                string place = InRoom(room, german);
                if (text.IndexOf(place, StringComparison.OrdinalIgnoreCase) >= 0) text = Regex.Replace(text, Regex.Escape(place), InRoom(now.room, german), RegexOptions.IgnoreCase);
            }
            string who = topic == Topic.Accuse || topic == Topic.Vote ? now.suspect : now.near ?? now.other;
            if (who != null && LobbyManager.Instance != null)
                for (int i = 0; i < LobbyManager.Instance.Count; i++) text = Regex.Replace(text, $@"\b{Regex.Escape(LobbyManager.Instance.Get(i).name.ToString())}\b", who, RegexOptions.IgnoreCase);
            if (!string.Equals(text, message, StringComparison.OrdinalIgnoreCase) && !said.Contains(text)) return text;
        }
        return null;
    }

    // --- How this player writes ---

    /// <summary>Different ways to write the same. The one this player uses most replaces the others.</summary>
    private static readonly string[][] GermanVariants =
    {
        new[] { "keine ahnung", "kp", "ka", "kein plan", "weiß nicht", "weiss nicht" }, new[] { "vielleicht", "vllt", "vlt", "viell" }, new[] { "nicht", "nich", "net", "ned" }, new[] { "ist", "is" },
        new[] { "okay", "ok", "oke", "okey", "oki", "k" }, new[] { "ja", "jo", "joa", "jap", "jaa", "yes" }, new[] { "nein", "ne", "nee", "nö", "no" }, new[] { "gerade", "grad", "grade" }, new[] { "glaube", "glaub", "denk", "denke" },
        new[] { "habe", "hab" }, new[] { "gehe", "geh" }, new[] { "komme", "komm" }, new[] { "einen", "nen" }, new[] { "warte", "wart" }, new[] { "alleine", "allein" }, new[] { "hä", "hää", "häh", "he" }, new[] { "nichts", "nix" }, new[] { "ich", "i" }, new[] { "schlüssel", "key" }, new[] { "warum", "wieso" }
    };
    private static readonly string[][] EnglishVariants =
    {
        new[] { "i don't know", "idk", "dunno", "no idea", "i dont know" }, new[] { "you", "u", "ya" }, new[] { "are", "r" }, new[] { "okay", "ok", "k", "oki", "okey" }, new[] { "yes", "yeah", "yep", "ye", "yea", "yup" }, new[] { "no", "nope", "nah" },
        new[] { "i'm", "im", "i am" }, new[] { "it's", "its" }, new[] { "don't", "dont" }, new[] { "can't", "cant" }, new[] { "what", "wut", "wat" }, new[] { "please", "pls", "plz" }, new[] { "on my way", "omw" }, new[] { "to be honest", "tbh" }, new[] { "someone", "somebody" }, new[] { "going to", "gonna" }, new[] { "wait a sec", "sec", "1 sec" }, new[] { "everyone", "everybody", "yall", "y'all" }, new[] { "hasn't", "hasnt" }, new[] { "let's", "lets" }
    };

    private static readonly string[] YesOrNo = { "yes", "no", "ja", "nein" };
    private const string Smileys = @"(:\)|;\)|:D|xD|XD|:P|:p|:o|:O|:\(|\^\^|<3|\bhaha\w*|\bhehe\w*|\blol\b|\blmao\b|\bomg\b|[\uD83C-\uD83E][\uDC00-\uDFFF])";
    private const string Friends = @"\b(digga|digger|diggah|alter|bro|brudi|bruder|mann|leute|jungs|mädels|girls|guys|dude|man|bruh|ey)\b";

    private float Share(Func<string, bool> test) => messages.Count == 0 ? 0f : (float)messages.Count(test) / messages.Count;
    private static string Outside(string word) => $@"(?<![\p{{L}}'])({Regex.Escape(word.Trim())})(?![\p{{L}}'])";

    private string Style(string text, bool german, bool chance = true)
    {
        // Somebody who has not written yet: quickly typed and small
        if (messages.Count == 0) return text.TrimEnd('?').Replace("i'm", "im").Replace("it's", "its") + (text.EndsWith("?") ? "?" : "");

        foreach (string[] group in german ? GermanVariants : EnglishVariants)
        {
            string favourite = null;
            int most = 0;
            foreach (string variant in group)
            {
                int count = messages.Count(m => Has(m, Outside(variant)));
                if (count > most) (favourite, most) = (variant.Trim(), count);
            }
            if (favourite == null) continue;
            foreach (string variant in group)
                if (variant.Trim() != favourite) text = Regex.Replace(text, group[0].Length <= 4 && YesOrNo.Contains(group[0]) ? $@"^{variant}(?=$|[ ,]+(it|not|i|ich|noch|klar)\b)" : Outside(variant), favourite, RegexOptions.IgnoreCase);
        }
        if (!german && Share(m => m.Contains("'")) < 0.1f) text = text.Replace("'", "");
        if (german && messages.Any(m => Has(m, @"\b\w*(schluessel|kueche|fuer|tuer|hoer|waehl|koenn|muess|ueber)\w*")) || german && messages.Count > 5 && !messages.Any(m => Has(m, "[äöü]")) && messages.Any(m => Has(m, @"\b(fur|konnen|schlussel|kuche|uber|hort)\b")))
        {
            bool two = messages.Any(m => Has(m, @"(schluessel|kueche|fuer|tuer|hoer|waehl|koenn|muess|ueber)"));
            text = text.Replace("ä", two ? "ae" : "a").Replace("ö", two ? "oe" : "o").Replace("ü", two ? "ue" : "u").Replace("ß", "ss");
        }

        // Capitals
        bool shouts = Share(m => m.Length > 3 && m == m.ToUpperInvariant() && m != m.ToLowerInvariant()) > 0.4f;
        bool nouns = Share(m => Regex.IsMatch(m, @"\s\p{Lu}\p{Ll}+")) > 0.35f;
        if (!nouns) text = text.ToLowerInvariant();
        else if (german) text = Regex.Replace(text, @"\b(schlüssel|generator|batterie|strom|keller|küche|flur|halle|salon|bibliothek|foyer|bad|monster|aufzug|heizraum|weinkeller|lager|kapelle|galerie|atelier|serverraum|speisesaal|schlafzimmer|kinderzimmer|puppenzimmer|arbeitszimmer|gästezimmer|wintergarten|zeit|ahnung|portraits|licht)\b", m => char.ToUpper(m.Value[0]) + m.Value.Substring(1));
        if (Share(m => char.IsUpper(m[0])) > 0.5f) text = char.ToUpper(text[0]) + text.Substring(1);
        if (shouts) text = text.ToUpperInvariant();

        // The end of a sentence
        List<string> questions = messages.FindAll(m => About(m) is Topic t && (t == Topic.AskWhere || t == Topic.AskWho || t == Topic.AskKey) || m.Contains("?"));
        if (text.EndsWith("?"))
        {
            if (questions.Count > 0 && questions.Count(m => m.Contains("?")) < questions.Count * 0.5f) text = text.TrimEnd('?');
            else if (questions.Count(m => m.Contains("??")) > questions.Count * 0.4f) text += "?";
        }
        else if (Share(m => m.EndsWith("...")) > 0.35f) text += "...";
        else if (Share(m => m.EndsWith(".")) > 0.5f) text += ".";
        else if (Share(m => m.EndsWith("!")) > 0.4f) text += "!";
        if (Share(m => m.Contains(",")) < 0.08f && messages.Count > 3) text = text.Replace(",", "");
        if (!chance) return text;

        // Habits that only show now and then
        List<string> friends = Found(Friends), smileys = Found(Smileys);
        if (friends.Count > 0 && Random.value < Mathf.Min(0.6f, (float)friends.Count / messages.Count))
        {
            string friend = friends[Random.Range(0, friends.Count)];
            bool first = messages.Count(m => Has(m, "^" + friend)) * 2 > messages.Count(m => Has(m, Outside(friend)));
            text = first ? friend + " " + text : text + " " + friend;
        }
        if (Random.value < Share(m => Regex.IsMatch(m, @"(\p{L})\1{2,}")) && Regex.IsMatch(text, @"[aeiouäöü]\p{L}?[?!.]*$"))
            text = Regex.Replace(text, @"([aeiouäöü])(\p{L}?[?!.]*)$", "$1$1$1$2");
        if (Random.value < TypoRate() * 4f) text = Mistype(text);
        if (smileys.Count > 0 && Random.value < Mathf.Min(0.7f, (float)smileys.Count / messages.Count)) text += " " + smileys[Random.Range(0, smileys.Count)];
        return text;
    }

    private List<string> Found(string pattern)
    {
        var list = new List<string>();
        foreach (string message in messages) foreach (Match match in Regex.Matches(message, pattern, RegexOptions.None)) list.Add(match.Value);
        return list;
    }

    private static HashSet<string> known;

    /// <summary>Share of words that look like a slip: two neighbouring letters swapped or one missing in a word everybody knows.</summary>
    private float TypoRate()
    {
        if (known == null)
        {
            known = new HashSet<string>(GermanWords.Concat(EnglishWords));
            foreach ((string[] de, string[] en) in Lines.Values) foreach (string line in de.Concat(en)) foreach (string word in Words(line)) known.Add(word);
        }
        int wrong = 0, all = 0;
        foreach (string message in messages)
            foreach (string word in Words(message))
            {
                all++;
                if (word.Length < 4 || known.Contains(word)) continue;
                bool slip = false;
                for (int i = 0; i < word.Length - 1 && !slip; i++) slip = known.Contains(word.Substring(0, i) + word[i + 1] + word[i] + word.Substring(i + 2));
                if (!slip) slip = known.Any(k => k.Length == word.Length + 1 && k.Length > 4 && Enumerable.Range(1, k.Length - 2).Any(i => k.Remove(i, 1) == word));
                if (slip) wrong++;
            }
        return all == 0 ? 0f : (float)wrong / all;
    }

    private static string Mistype(string text)
    {
        MatchCollection words = Regex.Matches(text, @"\p{Ll}{4,}");
        if (words.Count == 0) return text;
        Match word = words[Random.Range(0, words.Count)];
        int i = word.Index + Random.Range(1, word.Length - 1);
        return text.Substring(0, i) + text[i + 1 < text.Length ? i + 1 : i] + text[i] + (i + 2 <= text.Length ? text.Substring(i + 2) : "");
    }
}
