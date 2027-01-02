using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>What the AI wants to say. Every topic has several sentences in both languages.</summary>
public enum Topic
{
    Greet, Laugh, Thanks, Yes, No, Sure, Unsure, Confused, Wait, NotNow,
    MyPlace, SeesHim, DontSee, AskWhere, AskMeet, Coming, Arrived, Following, StayTogether, Alone, WithWho,
    HasKey, HasAll, NoItems, Searching, WithYou, GoingToPower, AtGenerator, AskPower, CantSee, LookingAround,
    Deny, DenyAlibi, BlameBack, NeverMe, SuspectAlone, SuspectQuiet, SuspectBlamed, SuspectFeeling, NoSuspect, AgreeBlame, DoubtBlame, Clear,
    Voted, NotVoted, WhoVotes, GoVote, VotesFor, VoteFollow, WrongVote, Draw, WasYou,
    Heard, NotHeard, MonsterHere, MonsterWarn, SomebodyDied, LightsBack, LightsGone, Excuse, Human, Done, Hologram,
    CodeDigit, AtLever, PullNow, WhichRoom, Answer,
    AskPlan, AskSuspect, AskMissing, BetterTogether
}

/// <summary>
/// Puts the thoughts of the AI into words. Only says things that are true at this moment or a lie with a purpose, never something random.
/// The sentence is picked by length and style of the player and then rewritten by PlayerProfile.Style.
/// </summary>
public static class ChatWriter
{
    /// <summary>What can be put into a sentence: {in} = own place, {to} = another place, {name} = the other one, {near} = who is here, {sus} = who gets the blame, {x} = anything else.</summary>
    public struct Facts
    {
        public int room, place;
        public string near, name, suspect, extra;
    }

    private static readonly Dictionary<Topic, (string[] de, string[] en)> Lines = new Dictionary<Topic, (string[], string[])>
    {
        [Topic.Greet] = (new[] { "hi", "hey", "hallo", "na" }, new[] { "hi", "hey", "hello", "yo" }),
        [Topic.Laugh] = (new[] { "haha", "haha ja", "haha was" }, new[] { "haha", "haha yes", "haha what" }),
        [Topic.Thanks] = (new[] { "danke", "danke dir" }, new[] { "thanks", "thank you" }),
        [Topic.Yes] = (new[] { "ja", "ja klar", "ja stimmt" }, new[] { "yes", "yes sure", "yes true" }),
        [Topic.No] = (new[] { "nein", "ne glaube nicht", "nein noch nicht" }, new[] { "no", "no don't think so", "no not yet" }),
        [Topic.Sure] = (new[] { "ok", "okay", "ok machen wir", "ja gute idee", "passt" }, new[] { "ok", "okay", "ok let's do that", "yes good idea", "fine" }),
        [Topic.Unsure] = (new[] { "keine ahnung", "bin mir nicht sicher", "schwer zu sagen", "ich weiß es nicht" }, new[] { "i don't know", "not sure", "hard to say", "no idea honestly" }),
        [Topic.Confused] = (new[] { "hä?", "was meinst du?", "wie meinst du das?", "was?" }, new[] { "huh?", "what do you mean?", "what?", "wdym?" }),
        [Topic.Wait] = (new[] { "warte kurz", "gleich", "moment", "sekunde" }, new[] { "wait a sec", "one sec", "in a moment", "hold on" }),
        [Topic.NotNow] = (new[] { "gleich, bin gerade {in}", "gerade nicht", "ich schaue hier noch kurz", "komme später" }, new[] { "in a bit, i'm {in}", "not right now", "just checking this first", "later" }),

        [Topic.MyPlace] = (new[] { "{in}", "bin {in}", "ich bin gerade {in}", "{in} mit {near}", "ich bin mit {near} {in}" }, new[] { "{in}", "i'm {in}", "i'm {in} right now", "{in} with {near}", "i'm with {near} {in}" }),
        [Topic.SeesHim] = (new[] { "{name} ist bei mir", "{name} ist hier {in}", "bei mir, {in}", "{in}" }, new[] { "{name} is with me", "{name} is here {in}", "with me, {in}", "{in}" }),
        [Topic.DontSee] = (new[] { "keine ahnung, nicht bei mir", "{name} ist nicht bei mir", "hab {name} nicht gesehen" }, new[] { "no idea, not with me", "{name} isn't with me", "haven't seen {name}" }),
        [Topic.AskWhere] = (new[] { "wo seid ihr?", "wo seid ihr alle?", "wo sind alle hin?", "wo bist du {name}?" }, new[] { "where are you?", "where are you all?", "where did everyone go?", "where are you {name}?" }),
        [Topic.AskMeet] = (new[] { "wollen wir uns treffen?", "treffen wir uns {in}?", "kommt mal her, bin {in}" }, new[] { "should we meet up?", "meet {in}?", "come here, i'm {in}" }),
        [Topic.Coming] = (new[] { "komme", "bin unterwegs", "ok komme", "ja komme" }, new[] { "coming", "on my way", "ok coming", "yes coming" }),
        [Topic.Arrived] = (new[] { "bin da", "so bin da", "hier", "und jetzt?" }, new[] { "i'm here", "ok i'm here", "here", "and now?" }),
        [Topic.Following] = (new[] { "ok ich folge dir", "gehe mit", "bin hinter dir" }, new[] { "ok i'll follow you", "coming with you", "right behind you" }),
        [Topic.StayTogether] = (new[] { "ja bleiben wir zusammen", "ja besser zusammen", "ok zusammen" }, new[] { "yes let's stay together", "yes better together", "ok together" }),
        [Topic.Alone] = (new[] { "alleine", "bin gerade alleine {in}", "gerade bei keinem" }, new[] { "alone", "i'm alone {in} right now", "nobody right now" }),
        [Topic.WithWho] = (new[] { "{near}", "mit {near}", "bin bei {near}", "{near} ist bei mir" }, new[] { "{near}", "with {near}", "i'm with {near}", "{near} is with me" }),

        [Topic.HasKey] = (new[] { "ja hab meinen", "hab meinen schlüssel", "ja hab ich" }, new[] { "yes got mine", "i have my key", "yes i have it" }),
        [Topic.HasAll] = (new[] { "hab alles", "ja hab alles", "hab schlüssel und lampe" }, new[] { "i have everything", "yes i have everything", "got key and flashlight" }),
        [Topic.NoItems] = (new[] { "noch nicht", "nein suche noch", "ne noch nichts gefunden" }, new[] { "not yet", "no still searching", "no nothing yet" }),
        [Topic.Searching] = (new[] { "suche {in}", "schaue mich {in} um", "suche gerade" }, new[] { "searching {in}", "looking around {in}", "just searching" }),
        [Topic.WithYou] = (new[] { "nichts, stehe bei {near}", "warte mit {near}", "nichts, bin bei euch", "schaue was ihr macht" }, new[] { "nothing, standing with {near}", "waiting with {near}", "nothing, i'm with you", "watching what you do" }),
        [Topic.GoingToPower] = (new[] { "ich gehe zum generator", "gehe runter zum generator", "mache den strom" }, new[] { "i'm going to the generator", "going down to the generator", "i'll do the power" }),
        [Topic.AtGenerator] = (new[] { "bin am generator", "am generator", "mache gerade den strom" }, new[] { "i'm at the generator", "at the generator", "fixing the power" }),
        [Topic.AskPower] = (new[] { "wer geht zum generator?", "ist jemand am generator?", "kommt jemand mit zum generator?" }, new[] { "who goes to the generator?", "anyone at the generator?", "anyone coming to the generator?" }),
        [Topic.CantSee] = (new[] { "ich sehe nichts", "so dunkel hier", "sehe gar nichts mehr" }, new[] { "i can't see anything", "so dark here", "can't see a thing" }),
        [Topic.LookingAround] = (new[] { "nichts besonderes", "schaue mich um", "laufe zu den anderen" }, new[] { "nothing special", "looking around", "going to the others" }),

        [Topic.Deny] = (new[] { "ich bin es nicht", "nein bin ich nicht", "ich bins nicht", "was? nein" }, new[] { "it's not me", "no i'm not", "i'm not it", "what? no" }),
        [Topic.DenyAlibi] = (new[] { "ich war die ganze zeit bei {near}", "frag {near}, ich war bei {near}", "{near} war doch bei mir", "nein ich war bei {near}" }, new[] { "i was with {near} the whole time", "ask {near}, i was with {near}", "{near} was with me", "no i was with {near}" }),
        [Topic.BlameBack] = (new[] { "warum ich? {sus} ist viel komischer", "bist du es oder was?", "und was ist mit {sus}?" }, new[] { "why me? {sus} is way weirder", "is it you or what?", "and what about {sus}?" }),
        [Topic.NeverMe] = (new[] { "warum ich?", "was hab ich gemacht?", "wieso das denn?" }, new[] { "why me?", "what did i do?", "why would you think that?" }),
        [Topic.SuspectAlone] = (new[] { "{sus}, war lange alleine", "{sus} ist immer alleine unterwegs", "{sus} war nie bei uns", "ich glaube {sus}" }, new[] { "{sus}, was alone for long", "{sus} is always alone", "{sus} was never with us", "i think {sus}" }),
        [Topic.SuspectQuiet] = (new[] { "{sus} schreibt fast nichts", "{sus} ist so leise", "{sus}, sagt nichts", "ich glaube {sus}" }, new[] { "{sus} barely writes", "{sus} is so quiet", "{sus}, says nothing", "i think {sus}" }),
        [Topic.SuspectBlamed] = (new[] { "glaube auch {sus}", "{sus} wahrscheinlich", "ja {sus} ist komisch" }, new[] { "i think {sus} too", "{sus} probably", "yes {sus} is weird" }),
        [Topic.SuspectFeeling] = (new[] { "vielleicht {sus}", "{sus}?", "{sus} aber bin nicht sicher" }, new[] { "maybe {sus}", "{sus}?", "{sus} but not sure" }),
        [Topic.NoSuspect] = (new[] { "keine ahnung", "noch keine idee", "mir ist nichts aufgefallen" }, new[] { "i don't know", "no idea yet", "didn't notice anything" }),
        [Topic.AgreeBlame] = (new[] { "glaube ich auch", "ja kann sein", "ja {name} ist komisch", "stimmt" }, new[] { "i think so too", "yes could be", "yes {name} is weird", "true" }),
        [Topic.DoubtBlame] = (new[] { "glaube nicht", "{name}? glaube nicht", "warum {name}?", "sicher?" }, new[] { "don't think so", "{name}? don't think so", "why {name}?", "you sure?" }),
        [Topic.Clear] = (new[] { "ne {name} war bei mir", "{name} war die ganze zeit bei mir", "{name} ist es nicht" }, new[] { "no {name} was with me", "{name} was with me the whole time", "it's not {name}" }),

        [Topic.Voted] = (new[] { "ja hab schon", "hab schon gestimmt", "ja" }, new[] { "yes already did", "already voted", "yes" }),
        [Topic.NotVoted] = (new[] { "noch nicht", "nein noch nicht", "gleich" }, new[] { "not yet", "no not yet", "in a sec" }),
        [Topic.WhoVotes] = (new[] { "wen wählt ihr?", "wer glaubt ihr ist es?", "und wen nehmen wir?" }, new[] { "who are you voting for?", "who do you think it is?", "so who do we pick?" }),
        [Topic.GoVote] = (new[] { "ok gehe hoch", "komme zu den portraits", "ok komme" }, new[] { "ok going there", "coming to the portraits", "ok coming" }),
        [Topic.VotesFor] = (new[] { "{sus}", "ich nehme {sus}", "stimme für {sus}" }, new[] { "{sus}", "i'll take {sus}", "voting {sus}" }),
        [Topic.VoteFollow] = (new[] { "ok dann {sus}", "ok {sus}", "gut ich nehme auch {sus}" }, new[] { "ok then {sus}", "ok {sus}", "fine i'll take {sus} too" }),
        [Topic.WrongVote] = (new[] { "oh nein", "scheiße falsch", "mist", "ok es war nicht {name}", "sorry {name}" }, new[] { "oh no", "damn wrong", "shit", "ok it wasn't {name}", "sorry {name}" }),
        [Topic.Draw] = (new[] { "und jetzt?", "wir müssen uns einigen", "na toll" }, new[] { "and now?", "we have to agree on someone", "great" }),
        [Topic.WasYou] = (new[] { "wer war das mit dem stempel bei mir?", "warum stimmt ihr für mich?", "hä warum ich?" }, new[] { "who put a stamp on me?", "why are you voting for me?", "wait why me?" }),

        [Topic.Heard] = (new[] { "ja was war das?", "ja hab ich auch gehört", "was war das?" }, new[] { "yes what was that?", "yes i heard it too", "what was that?" }),
        [Topic.NotHeard] = (new[] { "nein was denn?", "ne was war?", "hab nichts gehört" }, new[] { "no what?", "no what happened?", "didn't hear anything" }),
        [Topic.MonsterHere] = (new[] { "hier war ein monster", "monster {in}", "{in} ist was", "lauft" }, new[] { "there was a monster here", "monster {in}", "something is {in}", "run" }),
        [Topic.MonsterWarn] = (new[] { "nicht {in} gehen, da ist ein monster", "ich bin da weg, monster", "das vieh hat mich fast" }, new[] { "don't go {in}, monster there", "i left, there's a monster", "it almost got me" }),
        [Topic.SomebodyDied] = (new[] { "{name} ist tot", "was ist mit {name} passiert?", "oh nein {name}" }, new[] { "{name} is dead", "what happened to {name}?", "oh no {name}" }),
        [Topic.LightsBack] = (new[] { "endlich licht", "nice", "danke" }, new[] { "finally light", "nice", "thanks" }),
        [Topic.LightsGone] = (new[] { "schon wieder", "na toll licht weg", "nicht schon wieder" }, new[] { "again", "great lights out", "not again" }),
        [Topic.Excuse] = (new[] { "war am suchen", "hab nicht in den chat geschaut", "sorry war gerade beschäftigt", "was denn?" }, new[] { "was searching", "didn't look at the chat", "sorry was busy", "what is it?" }),
        [Topic.Human] = (new[] { "nein", "nein du?", "ne ich bin normal", "nein bin ich nicht" }, new[] { "no", "no are you?", "no i'm normal", "no i'm not" }),
        [Topic.Done] = (new[] { "so", "zufrieden?", "und?" }, new[] { "there", "happy?", "and?" }),
        [Topic.Hologram] = (new[] { "da war gerade ein hologramm", "das war {name} glaube ich" }, new[] { "i just saw a hologram", "that was {name} i think" }),

        [Topic.CodeDigit] = (new[] { "meine zahl ist {x}", "bei mir steht {x}", "ich hab {x}" }, new[] { "my number is {x}", "mine says {x}", "i have {x}" }),
        [Topic.AtLever] = (new[] { "bin am hebel {in}", "hebel {in} hab ich", "stehe am hebel" }, new[] { "at the lever {in}", "i take the lever {in}", "standing at a lever" }),
        [Topic.PullNow] = (new[] { "jetzt ziehen", "zieht jetzt", "bereit?" }, new[] { "pull now", "now", "ready?" }),
        [Topic.WhichRoom] = (new[] { "{in}?", "kommt alle {in}", "nehmen wir den raum hier, {in}" }, new[] { "{in}?", "everyone {in}", "let's take this one, {in}" }),
        [Topic.AskPlan] = (new[] { "was machen wir jetzt?", "und jetzt?", "wohin jetzt?" }, new[] { "what now?", "what do we do now?", "where to now?" }),
        [Topic.AskSuspect] = (new[] { "wer glaubt ihr ist es?", "ist euch was aufgefallen?", "wen verdächtigt ihr?" }, new[] { "who do you think it is?", "did you notice anything?", "who do you suspect?" }),
        [Topic.AskMissing] = (new[] { "wo ist {name}?", "wo ist {name} hin?", "hat jemand {name} gesehen?" }, new[] { "where is {name}?", "where did {name} go?", "has anyone seen {name}?" }),
        [Topic.BetterTogether] = (new[] { "bleiben wir zusammen", "wir sollten zusammen bleiben", "nicht trennen" }, new[] { "let's stay together", "we should stay together", "don't split up" }),
        [Topic.Answer] = (new[] { "{x}" }, new[] { "{x}" })
    };

    /// <summary>For finding typing mistakes: words that everybody knows.</summary>
    public static IEnumerable<string> AllWords()
    {
        foreach ((string[] de, string[] en) in Lines.Values)
            foreach (string line in de.Concat(en))
                foreach (string word in PlayerProfile.Split(line)) yield return word;
    }

    /// <summary>Same order as the German room names in House.</summary>
    private static readonly string[] InGerman = { "im heizraum", "beim generator", "im weinkeller", "im kellerflur", "in der leichenhalle", "im kontrollraum", "im lager", "im salon", "in der bibliothek", "im arbeitszimmer", "im foyer", "in der halle", "im hinterflur", "im wintergarten", "im speisesaal", "in der küche", "in der vorratskammer", "im kinderzimmer", "im schlafzimmer", "im atelier", "im bad", "in der ankleide", "in der galerie", "im gästezimmer", "oben im flur", "im puppenzimmer", "in der kapelle", "im serverraum" };

    public static string In(int room, bool german)
    {
        if (room == ChatReader.Portraits) return german ? "bei den portraits" : "at the portraits";
        if (room < 0) return german ? "im flur" : "in the hallway";
        int i = House.RoomNumber(room);
        if (german) return i >= 0 ? InGerman[i] : "im flur";
        string name = House.RoomName(room);
        return name == "generator room" ? "at the generator" : name == "upper back hall" ? "upstairs in the hall" : "in the " + name;
    }

    private static readonly Dictionary<Topic, Act> Reactions = new Dictionary<Topic, Act>
    {
        [Topic.Greet] = Act.Greet, [Topic.Laugh] = Act.Laugh, [Topic.Thanks] = Act.Thanks, [Topic.Yes] = Act.Yes, [Topic.Sure] = Act.Yes, [Topic.No] = Act.No, [Topic.Unsure] = Act.Unsure, [Topic.Coming] = Act.Coming, [Topic.NoSuspect] = Act.Unsure
    };

    /// <summary>said: everything the AI has already written in this round, so it does not repeat itself. Null if nothing fits.</summary>
    public static string Write(Topic topic, Facts facts, PlayerProfile player, bool german, HashSet<string> said)
    {
        if (Reactions.TryGetValue(topic, out Act act) && Random.value < 0.65f)
        {
            string own = player.OwnReaction(act, german);
            if (own != null) return own;
        }
        (string[] de, string[] en) = Lines[topic];
        var options = new List<(string text, bool repeated)>();
        foreach (string line in german ? de : en)
        {
            string text = Fill(line, facts, german);
            if (text != null) options.Add((text, said.Contains(text)));
        }
        if (options.Count == 0) return null;
        float length = Mathf.Clamp(player.WordsPerMessage, 1f, 9f);
        string best = options.OrderBy(o => Mathf.Abs(o.text.Split(' ').Length - length) * (length < 2.5f ? 1.8f : 1f) + Random.Range(0f, 2f) + (o.repeated ? 4f : 0f)).First().text;
        said.Add(best);
        return player.Style(best, german);
    }

    private static string Fill(string line, Facts f, bool german)
    {
        if (line.Contains("{near}") && f.near == null || line.Contains("{name}") && f.name == null || line.Contains("{sus}") && f.suspect == null || line.Contains("{x}") && f.extra == null) return null;
        if (line.Contains("{sus}") && f.suspect == f.name && line.StartsWith("warum ich")) return null;
        return line.Replace("{in}", In(f.room, german)).Replace("{to}", In(f.place, german)).Replace("{near}", f.near).Replace("{name}", f.name).Replace("{sus}", f.suspect).Replace("{x}", f.extra);
    }
}
