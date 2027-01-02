using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Everything the AI knows about one player: how somebody moves, whether this one stays with the others, comes when called, answers, asks
/// and agrees, and how the messages look. Learned by watching from the lobby on, and kept for the next rounds.
/// All decisions of the AI use these numbers. Without enough to go on they are near those of an average player. Lives on the server only.
/// </summary>
public class PlayerProfile
{
    public const float StepSeconds = 0.2f;

    // --- Movement ---

    public readonly List<int> voices = new List<int>();
    public readonly List<int> dances = new List<int>();
    private readonly List<float> pauses = new List<float>(); // how long the player stands still
    private readonly List<float> ways = new List<float>(); // how long the player walks without stopping
    private readonly List<float> stays = new List<float>(); // seconds in the same room
    private readonly List<float> spacing = new List<float>(); // distance to the nearest one while standing in a group
    private readonly Dictionary<int, int> rooms = new Dictionary<int, int>();
    private int steps, still, moving, running, sneaking, together, possible, jumps, turns;
    private float since, turned, inRoom;
    private bool wasStill = true, wasJumping;
    private Vector3 lastPosition, lastWay;
    private float lastYaw;
    private int room = -1;

    private float Minutes => steps * StepSeconds / 60f;
    public float RunShare => (running + 15f) / (moving + 60f);
    public float SneakShare => (sneaking + 1f) / (moving + 40f);
    /// <summary>Share of the time spent with others, 0 = always alone, 1 = always in a group.</summary>
    public float Sociable => (together + 210f) / (possible + 350f);
    public float JumpsPerMinute => (jumps + 0.3f) / (Minutes + 1f);
    public float DancesPerMinute => dances.Count / (Minutes + 0.5f);
    public float VoicesPerMinute => voices.Count / (Minutes + 0.5f);
    public float MessagesPerMinute => messages.Count / (Minutes + 1f);
    /// <summary>Changes of direction per minute of walking.</summary>
    public float Restless => (turns + 8f) / (moving * StepSeconds / 60f + 1f);
    /// <summary>Degrees per second while standing still.</summary>
    public float LookSpeed => Mathf.Clamp((turned + 40f) / (still * StepSeconds + 1f), 8f, 140f);
    /// <summary>How close this player stands to others.</summary>
    public float Spacing => spacing.Count < 15 ? 2.3f : Mathf.Clamp(spacing.OrderBy(d => d).ElementAt(spacing.Count / 2), 1.3f, 4f);
    public float StayInRoom => stays.Count < 3 ? Random.Range(15f, 40f) : Mathf.Clamp(stays[Random.Range(0, stays.Count)] * Random.Range(0.8f, 1.3f), 6f, 90f);
    public int TimesIn(int which) => rooms.TryGetValue(which, out int count) ? count : 0;

    public float Pause() => pauses.Count < 4 ? Random.Range(0.6f, 4f) : Mathf.Min(12f, pauses[Random.Range(0, pauses.Count)] * Random.Range(0.8f, 1.25f));
    public float Way() => ways.Count < 4 ? Random.Range(3f, 9f) : Mathf.Max(1f, ways[Random.Range(0, ways.Count)] * Random.Range(0.8f, 1.25f));

    /// <summary>Called five times per second for every living player. nearest: distance to the closest other player. canJoin: somebody is out of the start chamber at all.</summary>
    public void Watch(Vector3 position, float yaw, bool crouched, bool jumping, float nearest, bool canJoin, int nowIn)
    {
        if (steps > 0)
        {
            Vector3 way = position - lastPosition;
            way.y = 0f;
            float speed = way.magnitude / StepSeconds;
            if (speed < 15f) // not teleported
            {
                bool isStill = speed < 0.4f;
                if (isStill)
                {
                    still++;
                    turned += Mathf.Abs(Mathf.DeltaAngle(lastYaw, yaw));
                    if (nearest < 5f) spacing.Add(nearest);
                }
                else
                {
                    moving++;
                    if (speed > 4.4f) running++;
                    if (crouched) sneaking++;
                    if (lastWay != Vector3.zero && Vector3.Angle(lastWay, way) > 50f) turns++;
                    lastWay = way;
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
        if (canJoin)
        {
            possible++;
            if (nearest < 7f) together++;
        }
        if (nowIn != room)
        {
            if (room >= 0 && inRoom > 2f) stays.Add(inRoom);
            (room, inRoom) = (nowIn, 0f);
        }
        inRoom += StepSeconds;
        if (nowIn >= 0) rooms[nowIn] = TimesIn(nowIn) + 1;
        if (jumping && !wasJumping) jumps++;
        wasJumping = jumping;
        (lastPosition, lastYaw) = (position, yaw);
        steps++;
    }

    // --- Living with the others ---

    /// <summary>Counts how often something happened when it could have. Starts with a guess that is worth a few observations.</summary>
    public class Habit
    {
        private float yes, all;
        public Habit(float guess, float weight) => (yes, all) = (guess * weight, weight);
        public float Value => yes / all;
        public int Seen { get; private set; }
        public void Add(bool happened)
        {
            all++;
            Seen++;
            if (happened) yes++;
        }
    }

    public readonly Habit answersToName = new Habit(0.85f, 3f);
    public readonly Habit answersGroup = new Habit(0.4f, 4f);
    public readonly Habit comesWhenCalled = new Habit(0.75f, 3f);
    public readonly Habit starts = new Habit(0.45f, 4f); // a message without being asked
    public readonly Habit asks = new Habit(0.3f, 4f);
    public readonly Habit agrees = new Habit(0.65f, 3f);
    public readonly Habit blames = new Habit(0.15f, 6f);
    public readonly Habit helps = new Habit(0.7f, 3f); // takes part in the tasks for everybody
    private readonly List<float> delays = new List<float>();

    /// <summary>Seconds from a question to the answer, typing included.</summary>
    public float AnswerDelay => delays.Count < 2 ? Random.Range(2.5f, 6f) : Mathf.Clamp(delays[Random.Range(0, delays.Count)] * Random.Range(0.85f, 1.2f), 1.5f, 16f);
    public void Answered(float seconds) => delays.Add(seconds);

    // --- Writing: what was learned ---

    public readonly List<string> messages = new List<string>();
    private readonly List<ChatLine> lines = new List<ChatLine>();
    private readonly List<float> typing = new List<float>(); // characters per second, from opening the chat to sending
    private int germanLines, englishLines;

    /// <summary>A new message, already understood by the ChatReader.</summary>
    public void Read(ChatLine line, float seconds)
    {
        messages.Add(line.text);
        lines.Add(line);
        int language = ChatReader.LanguageScore(line.text);
        if (language > 0) germanLines++;
        else if (language < 0) englishLines++;
        if (seconds > 0.4f) typing.Add(Mathf.Clamp(line.text.Length / seconds, 0.8f, 12f));
        asks.Add(line.question);
        blames.Add(line.act == Act.Accuse);
        if (line.act == Act.Yes || line.act == Act.No) agrees.Add(line.act == Act.Yes);
    }

    /// <summary>As long as this player would need for a text of this length.</summary>
    public float TypingTime(string text)
    {
        float speed = 4.2f;
        if (typing.Count > 0) speed = typing.OrderBy(t => t).ElementAt(typing.Count / 2);
        return 0.7f + text.Length / speed * Random.Range(0.85f, 1.25f);
    }

    public float WordsPerMessage => messages.Count == 0 ? 3.5f : (float)messages.Average(m => m.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length);
    /// <summary>0 = only English, 1 = only German, in between: both.</summary>
    public float GermanShare => germanLines + englishLines == 0 ? 0.5f : (float)germanLines / (germanLines + englishLines);
    private bool KnowsLanguage => germanLines + englishLines > 0;

    /// <summary>Whoever only uses one language stays with it, whatever the others write. Whoever uses both goes along with the question.</summary>
    public bool SpeaksGerman(bool? othersGerman)
    {
        if (!KnowsLanguage) return othersGerman ?? false;
        if (GermanShare > 0.85f) return true;
        if (GermanShare < 0.15f) return false;
        if (othersGerman.HasValue && Random.value < 0.8f) return othersGerman.Value;
        return Random.value < GermanShare;
    }

    /// <summary>Own short reactions of this kind ("jo", "safe", "lol"). Everybody repeats those, so the AI may do it too.</summary>
    public string OwnReaction(Act act, bool german)
    {
        List<ChatLine> own = lines.FindAll(l => l.act == act && l.to.Count == 0 && l.about == GameRules.Nobody && l.place == ChatReader.NoPlace && l.text.Split(' ').Length <= 3 && (l.german == german || ChatReader.LanguageScore(l.text) == 0));
        return own.Count == 0 ? null : own[Random.Range(0, own.Count)].text;
    }

    public override string ToString() => $"together {Sociable:P0}, comes {comesWhenCalled.Value:P0}, answers name {answersToName.Value:P0} group {answersGroup.Value:P0} in {AnswerDelay:F0}s, starts {starts.Value:P0}, asks {asks.Value:P0}, agrees {agrees.Value:P0}, " +
        $"helps {helps.Value:P0}, runs {RunShare:P0}, spacing {Spacing:F1}, messages {messages.Count} with {WordsPerMessage:F1} words, german {GermanShare:P0}";

    // --- How this player writes ---

    /// <summary>Different ways to write the same. The one this player uses most replaces the others.</summary>
    private static readonly string[][] GermanVariants =
    {
        new[] { "keine ahnung", "kp", "ka", "kein plan", "weiß nicht", "weiss nicht" }, new[] { "vielleicht", "vllt", "vlt", "viell" }, new[] { "nicht", "nich", "net", "ned" }, new[] { "ist", "is" },
        new[] { "okay", "ok", "oke", "okey", "oki", "k" }, new[] { "ja", "jo", "joa", "jap", "jaa", "yes" }, new[] { "nein", "ne", "nee", "nö", "no" }, new[] { "gerade", "grad", "grade" }, new[] { "glaube", "glaub", "denk", "denke" },
        new[] { "habe", "hab" }, new[] { "gehe", "geh" }, new[] { "komme", "komm" }, new[] { "einen", "nen" }, new[] { "warte", "wart" }, new[] { "alleine", "allein" }, new[] { "hä", "hää", "häh", "he" }, new[] { "nichts", "nix" }, new[] { "schlüssel", "key" }, new[] { "warum", "wieso" }
    };
    private static readonly string[][] EnglishVariants =
    {
        new[] { "i don't know", "idk", "dunno", "no idea", "i dont know" }, new[] { "you", "u", "ya" }, new[] { "are", "r" }, new[] { "okay", "ok", "k", "oki", "okey" }, new[] { "yes", "yeah", "yep", "ye", "yea", "yup" }, new[] { "no", "nope", "nah" },
        new[] { "i'm", "im", "i am" }, new[] { "it's", "its" }, new[] { "don't", "dont" }, new[] { "can't", "cant" }, new[] { "what", "wut", "wat" }, new[] { "please", "pls", "plz" }, new[] { "on my way", "omw" }, new[] { "to be honest", "tbh" }, new[] { "someone", "somebody" }, new[] { "going to", "gonna" }, new[] { "wait a sec", "sec", "1 sec" }, new[] { "everyone", "everybody", "yall", "y'all" }, new[] { "hasn't", "hasnt" }, new[] { "let's", "lets" }
    };

    private static readonly string[] YesOrNo = { "yes", "no", "ja", "nein" };
    private const string Smileys = @"(:\)|;\)|:D|xD|XD|:P|:p|:o|:O|:\(|\^\^|<3|\bhaha\w*|\bhehe\w*|\blol\b|\blmao\b|\bomg\b|[\uD83C-\uD83E][\uDC00-\uDFFF])";
    private const string Friends = @"\b(digga|digger|diggah|alter|bro|brudi|bruder|mann|leute|jungs|mädels|girls|guys|dude|man|bruh|ey)\b";

    public static string[] Split(string text) => Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{N}']+").Where(w => w.Length > 0).ToArray();
    private static bool Has(string message, string pattern) => Regex.IsMatch(message, pattern, RegexOptions.IgnoreCase);
    private float Share(Func<string, bool> test) => messages.Count == 0 ? 0f : (float)messages.Count(test) / messages.Count;
    private static string Outside(string word) => $@"(?<![\p{{L}}'])({Regex.Escape(word.Trim())})(?![\p{{L}}'])";

    public string Style(string text, bool german, bool chance = true)
    {
        // Somebody who has not written yet: quickly typed and small
        if (messages.Count == 0) return text.TrimEnd('?').Replace("i'm", "im").Replace("it's", "its") + (text.EndsWith("?") ? "?" : "");

        foreach (string[] group in german ? GermanVariants : EnglishVariants)
        {
            string favourite = null;
            int most = 0;
            foreach (string variant in group)
            {
                int count = lines.Count(l => ChatReader.LanguageScore(l.text) * (german ? 1 : -1) >= 0 && Has(l.text, Outside(variant))); // not "i" in an English message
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
        List<string> questions = messages.FindAll(m => lines.Exists(l => l.text == m && l.question));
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
            known = new HashSet<string>(ChatWriter.AllWords());
        }
        int wrong = 0, all = 0;
        foreach (string message in messages)
            foreach (string word in Split(message))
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
