using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// The head of a bot. It knows one goal at a time and the most important one wins: run from a monster, vote, come when called, go to the vote,
/// stay with the group, search alone. Besides that it listens to the chat, and answers after the time the player would need.
/// How likely everything is comes from PlayerProfile, what is going on from Crowd, what somebody means from ChatReader, and the words from ChatWriter.
/// </summary>
public partial class Bot
{
    private enum Goal { Explore, Group, Power, VotePlace, Call, Flee }

    /// <summary>Somebody wants this one to go somewhere.</summary>
    private class Call
    {
        public Act act;
        public int place = ChatReader.NoPlace, priority;
        public ulong person = GameRules.Nobody;
        public float until;
    }

    /// <summary>Something to write, as soon as it has been read and thought about.</summary>
    private class Thought
    {
        public ChatLine line; // null: on its own account
        public Topic topic;
        public ulong name = GameRules.Nobody, suspect = GameRules.Nobody;
        public string extra;
        public float due, expires;
        public int priority;
    }

    private static Crowd Crowd => Rules.Crowd;
    private Goal goal;
    private int running; // priority of what it does right now, 100 cannot be interrupted
    private Call call;
    private float fleeUntil, stickUntil, waitUntil, afterVoteUntil, voteOpenedAt = -1f, goVoteAt, stampFrom, budget, lastSense, nextLonely;
    private Vector3 danger;
    private bool switched;
    private int seenEvents, stampsOnMe;
    private readonly List<Thought> thoughts = new List<Thought>();
    private readonly HashSet<string> said = new HashSet<string>();
    private bool writing, typing; // nobody can walk while typing
    private float lastWritten = -100f;
    /// <summary>For tests: stands still and says nothing on its own.</summary>
    [System.NonSerialized] public bool puppet;

    public string State => $"{goal} {running}{(call != null ? $" call {call.act} {ChatReader.PlaceName(call.place)}" : "")}{(typing ? " typing" : "")}{(stampAt >= 0 ? " to stamp " + (stampAt + 1) : "")}";

    private static bool VoteOpen => Rules.VoteClosesIn > 0f;
    private bool HasStamped => Rules.TryGet(Identity, out GameRules.Seat me) && me.stamp >= 0;

    private int Urgent
    {
        get
        {
            if (Time.time < fleeUntil) return 90;
            int value = call != null && Time.time < call.until ? call.priority : 0;
            if (VoteOpen && !HasStamped && Time.time > goVoteAt && voteOpenedAt > 0f) value = Mathf.Max(value, 60);
            return value;
        }
    }

    private bool Interrupted => running < 100 && (stampAt >= 0 || Rules.CurrentPhase == GameRules.Phase.Escape || Urgent > running);

    private void WakeMind()
    {
        thoughts.Clear();
        topics.Clear();
        opinions.Clear();
        (writing, typing, call, running) = (false, false, null, 0);
        (fleeUntil, stickUntil, waitUntil, afterVoteUntil, voteOpenedAt) = (0f, 0f, 0f, 0f, -1f);
        seenEvents = Crowd.events.Count;
        lastSense = Time.time;
        budget = 1f;
        StartCoroutine(Sense());
        StartCoroutine(Speak());
    }

    // --- Choosing a goal ---

    private IEnumerator Think()
    {
        yield return new WaitForSeconds(impostor ? Random.Range(0.5f, 2f) : Random.Range(3f, 7f));
        while (true)
        {
            running = 0;
            if (puppet) { }
            else if (Rules.CurrentPhase == GameRules.Phase.Escape)
            {
                running = 100;
                yield return Escape();
            }
            else if (stampAt >= 0)
            {
                running = 100;
                yield return Stamp();
            }
            else if (Rules.CurrentPhase == GameRules.Phase.Keys) yield return Prepare();
            else yield return Live();
            yield return null;
        }
    }

    private IEnumerator Live()
    {
        bool dark = MatchManager.Instance.PowerOut;
        if (hasLamp.Value && dark != lampOn.Value) lampOn.Value = dark;
        if (call != null && Time.time > call.until) call = null;

        int urgent = Urgent;
        if (urgent == 90) yield return Run(Goal.Flee, 90, Flee());
        else if (call != null && call.priority == urgent) yield return Run(Goal.Call, urgent, Obey(call));
        else if (urgent == 60) yield return Run(Goal.VotePlace, 60, AtVote());
        else if (Time.time < waitUntil) yield return Run(Goal.Group, 20, Idle(waitUntil - Time.time));
        else if (Time.time < afterVoteUntil && Crowd.Nearest(Identity, 12f) != null) yield return Run(Goal.Group, 40, StayWithGroup(afterVoteUntil - Time.time));
        else
        {
            Crowd.Group group = Crowd.GroupFor(Identity);
            float social = Time.time < stickUntil ? 0.96f : Mathf.Clamp(1f - Mathf.Pow(1f - Player.Sociable, 1.6f), 0.06f, 0.97f); // whoever mostly stays with the others rarely leaves for no reason
            bool somebodyThere = Crowd.people.Values.Any(p => p.id != Identity && IsGenerator(p.room));
            if (dark && MatchManager.Instance.IsDark && Random.value < Player.helps.Value * (somebodyThere ? 0.12f : 0.35f) * (group != null && social > 0.7f ? 0.4f : 1f)) yield return Run(Goal.Power, 35, RepairPower());
            else if (group != null && Random.value < social) yield return Run(Goal.Group, 30, StayWithGroup(Mathf.Lerp(15f, 100f, social) * Random.Range(0.7f, 1.3f)));
            else yield return Run(Goal.Explore, 10, Explore());
        }
    }

    /// <summary>For looking into the head of the AI: shows every decision in the console.</summary>
    public static bool showThoughts;

    private IEnumerator Run(Goal what, int priority, IEnumerator action)
    {
        if (showThoughts) Debug.Log($"[Mind] {GameRules.NameOf(Identity)}: {what} {priority}, social {Player.Sociable:F2}, group {Crowd.GroupFor(Identity)?.members.Count ?? 0}");
        (goal, running) = (what, priority);
        yield return action;
    }

    // --- What it can do ---

    /// <summary>Looks through a room that is not too far away, one of those the player liked before others.</summary>
    private IEnumerator Explore()
    {
        ItemSpawner spots = ItemSpawner.Instance;
        int room = -1;
        float best = float.MinValue;
        for (int i = 0; i < 6; i++)
        {
            int option = Random.Range(0, spots.roomNames.Length);
            float value = Random.Range(0f, 10f) + Mathf.Min(6f, Player.TimesIn(option) * 0.02f) - Vector3.Distance(spots.RoomCenter(option), Feet) * 0.35f;
            if (value > best) (room, best) = (option, value);
        }
        // Somebody who likes company does not look around for long
        float until = Time.time + Mathf.Min(Player.StayInRoom, 90f * (1f - Player.Sociable) + 4f) + 4f;
        do
        {
            yield return MoveTo(spots.RandomFloorPoint(room));
            yield return Idle(Player.Pause());
            PlayAround();
        }
        while (Time.time < until && !Interrupted && !(Time.time < stickUntil && Crowd.GroupFor(Identity) != null));
    }

    /// <summary>Stands with the others, turns to whoever speaks, moves a little, and walks along when they go. Joins them first if they are somewhere else.</summary>
    private IEnumerator StayWithGroup(float seconds, ulong person = GameRules.Nobody)
    {
        float until = Time.time + seconds, space = Player.Spacing, nextMove = Time.time + Mathf.Clamp(Player.Way() * 2f, 3f, 15f);
        while (Time.time < until && !Interrupted)
        {
            Crowd.Person one = person == GameRules.Nobody ? null : Crowd.Of(person);
            Crowd.Group group = Crowd.GroupFor(Identity);
            if (one == null && group == null)
            {
                // They have split up: with the one it was together with the longest
                one = Crowd.Nearest(Identity, 14f);
                if (one == null) yield break;
            }
            bool moving = one != null ? one.Moving : group.Moving;
            Vector3 middle = one != null ? one.floor : moving ? group.Leader.floor : group.center, way = middle - Feet;
            float distance = way.magnitude, far = space + (moving ? 1.2f : 2.4f) + (one == null ? group.members.Count * 0.25f : 0f);
            if (Mathf.Abs(way.y) > 1.5f || distance > far)
            {
                // Nobody starts in the same moment as the others
                if (moving && distance < far + 2f) yield return Idle(Random.Range(0.2f, 0.9f), true, one != null ? one.body : group.Leader.body);
                bool hurry = distance > 10f || (one != null ? one.velocity : group.velocity).magnitude > 4.3f;
                yield return MoveTo(Beside(middle, space), hurry && Random.value < 0.75f ? sprintSpeed : 0f, moving || distance < 12f ? 1.4f : 5f);
                continue;
            }
            if (Time.time > nextMove)
            {
                nextMove = Time.time + Mathf.Clamp(Player.Way() * 2f, 4f, 18f);
                yield return MoveTo(Beside(middle, space), walkSpeed, 2f);
            }
            PlayAround();
            yield return Idle(Random.Range(0.6f, 2f), true, LookAt(group));
        }
    }

    /// <summary>A free place around the others, on the own side.</summary>
    private Vector3 Beside(Vector3 middle, float space)
    {
        Vector3 side = Feet - middle;
        side.y = 0f;
        if (side.magnitude < 0.3f || side.magnitude > 20f) side = Random.onUnitSphere;
        side.y = 0f;
        for (int i = 0; i < 7; i++)
        {
            Vector3 place = middle + Quaternion.Euler(0f, (i + 1) / 2 * (i % 2 == 0 ? 35f : -35f) + Random.Range(-15f, 15f), 0f) * side.normalized * space;
            if (!UnityEngine.AI.NavMesh.SamplePosition(place, out UnityEngine.AI.NavMeshHit hit, 0.8f, UnityEngine.AI.NavMesh.AllAreas)) continue;
            if (UnityEngine.AI.NavMesh.Raycast(middle, hit.position, out _, UnityEngine.AI.NavMesh.AllAreas)) continue; // behind a wall
            if (GameRules.InChamber(hit.position + Vector3.up)) continue;
            if (Crowd.people.Values.All(p => p.id == Identity || Vector3.Distance(p.floor, hit.position) > 0.9f)) return hit.position;
        }
        return middle + side.normalized * space;
    }

    /// <summary>The one who has just written something, otherwise somebody from the group.</summary>
    private Transform LookAt(Crowd.Group group)
    {
        ChatLine last = Crowd.chat.LastOrDefault(l => l.from != Identity);
        Crowd.Person speaker = last != null && Time.time - last.time < 5f ? Crowd.Of(last.from) : null;
        if (speaker != null && Vector3.Distance(speaker.floor, Feet) < 9f) return speaker.body;
        if (Random.value < 0.35f) return null;
        return group != null ? group.members[Random.Range(0, group.members.Count)].body : Crowd.Nearest(Identity)?.body;
    }

    private float lastPlayed;

    /// <summary>Sounds and dances as often as the player did it, and rather when others do it too.</summary>
    private void PlayAround()
    {
        float minutes = (Time.time - lastPlayed) / 60f;
        lastPlayed = Time.time;
        if (minutes > 1f || typing) return;
        List<int> voices = Player.voices, dances = Player.dances;
        bool party = Crowd.people.Values.Any(p => p.id != Identity && Vector3.Distance(p.floor, Feet) < 8f && p.body.GetComponent<PlayerCharacter>().IsDancing);
        if (voices.Count > 0 && Random.value < 1f - Mathf.Exp(-Player.VoicesPerMinute * minutes)) look.PlayVoice(voices[Random.Range(0, voices.Count)]);
        if (dances.Count > 0 && Random.value < (party ? 0.35f : 1f - Mathf.Exp(-Player.DancesPerMinute * minutes))) StartCoroutine(DanceFor(dances[Random.Range(0, dances.Count)]));
    }

    private IEnumerator DanceFor(int dance)
    {
        typing = true; // stands still for it
        look.PlayDance(dance);
        yield return new WaitForSeconds(Random.Range(4f, 9f));
        typing = false;
    }

    private static bool IsGenerator(int room) => room >= 0 && ItemSpawner.Instance.roomNames[room] == "Generator";

    /// <summary>Goes to the generator. The AI only really repairs it while somebody is watching.</summary>
    private IEnumerator RepairPower()
    {
        Generator generator = Generator.Instance;
        if (generator == null) yield break;
        Vector3 place = generator.StandNear(Feet);
        yield return MoveTo(place, 0f, 60f);
        if (Vector3.Distance(Feet, place) > 2f) yield break;
        for (float work = 0f; MatchManager.Instance.IsDark && work < 11f && !Interrupted; work += 1f)
        {
            yield return Idle(1f, true, generator.transform);
            if (work < 10f || (impostor && !Crowd.AreWaitingAt(Feet, Identity, 9f))) continue;
            MatchManager.Instance.SetPowerOut(false);
        }
    }

    private IEnumerator Flee()
    {
        Crowd.Group group = Crowd.GroupFor(Identity);
        Vector3 to = group != null && Vector3.Distance(group.center, danger) > 9f ? group.center : Feet;
        for (int i = 0; i < 12 && Vector3.Distance(to, danger) < 9f; i++) to = ItemSpawner.Instance.RandomFloorPoint(Random.Range(0, ItemSpawner.Instance.roomNames.Length));
        yield return MoveTo(to, sprintSpeed, Mathf.Max(0.5f, fleeUntil - Time.time));
        fleeUntil = 0f;
    }

    private static Vector3 PlaceOf(int place, Vector3 from)
    {
        if (place >= 0) return ItemSpawner.Instance.RandomFloorPoint(place);
        if (place == ChatReader.Portraits)
        {
            Vector3 front = House.Instance.PortraitFront(Random.Range(0, House.Chambers));
            return new Vector3(Mathf.Lerp(front.x, 2f, 0.6f), front.y, front.z);
        }
        float low = place == ChatReader.Basement ? -10f : place == ChatReader.GroundFloor ? -1f : 2f, high = place == ChatReader.Basement ? -1f : place == ChatReader.GroundFloor ? 2f : 10f;
        ItemSpawner spots = ItemSpawner.Instance;
        List<Vector3> fitting = Enumerable.Range(0, spots.roomNames.Length).Select(spots.RoomCenter).Where(c => c.y > low && c.y < high).OrderBy(c => Vector3.Distance(c, from)).ToList();
        return fitting.Count > 0 ? fitting[0] : from;
    }

    private static bool AtPortraits(Vector3 floor) => Mathf.Abs(floor.y) < 1.2f && Mathf.Abs(floor.x - 2f) < 3f && floor.z > 3f;

    private bool IsAt(int place) => place switch
    {
        ChatReader.Portraits => AtPortraits(Feet),
        ChatReader.Basement => Feet.y < -2f,
        ChatReader.Upstairs => Feet.y > 2f,
        ChatReader.GroundFloor => Mathf.Abs(Feet.y) < 1.2f,
        _ => place >= 0 && Crowd.Of(Identity)?.room == place
    };

    /// <summary>Goes where somebody wants it, and stays there with the others for a while.</summary>
    private IEnumerator Obey(Call order)
    {
        if (order.act == Act.Repair)
        {
            yield return RepairPower();
            if (call == order) call = null;
            yield break;
        }
        bool moved = false;
        Vector3 target = order.place != ChatReader.NoPlace ? PlaceOf(order.place, Feet) : Feet;
        while (Time.time < order.until && !Interrupted && call == order)
        {
            Crowd.Person person = order.person != GameRules.Nobody ? Crowd.Of(order.person) : null;
            if (order.place == ChatReader.NoPlace && person == null) break;
            if (order.place != ChatReader.NoPlace ? IsAt(order.place) && Vector3.Distance(Feet, target) < 3f : Vector3.Distance(person.floor, Feet) < Player.Spacing + 1.2f) break;
            moved = true;
            bool hurry = Random.value < Mathf.Max(0.3f, Player.RunShare);
            yield return MoveTo(order.place != ChatReader.NoPlace ? target : Beside(person.floor, Player.Spacing), hurry ? sprintSpeed : 0f, order.place != ChatReader.NoPlace ? 25f : 3f);
        }
        if (Interrupted || call != order) yield break;
        call = null;
        if (moved && Crowd.Nearest(Identity, 9f) == null && Random.value < Player.starts.Value) Mention(Topic.Arrived, 1);
        running = 45; // now it waits to see what the others want
        float stay = Random.Range(18f, 40f);
        if (order.act == Act.Follow) yield return StayWithGroup(60f, order.person);
        else if (Crowd.Nearest(Identity, 10f) != null) yield return StayWithGroup(stay);
        else yield return Idle(stay * 0.6f);
    }

    /// <summary>In front of the portraits, with the others, until it has voted.</summary>
    private IEnumerator AtVote()
    {
        if (!IsAt(ChatReader.Portraits)) yield return MoveTo(AmongVoters(), 0f, 60f);
        while (VoteOpen && !HasStamped && !Interrupted)
        {
            // Stays where the others discuss, the hallway is long
            Vector3 place = AmongVoters();
            if (Vector3.Distance(place, Feet) > 5f || Random.value < 0.1f) yield return MoveTo(place, walkSpeed, 6f);
            yield return Idle(Random.Range(1f, 3f), true, LookAt(Crowd.Nearest(Identity, 9f)?.group));
        }
    }

    private Vector3 AmongVoters()
    {
        List<Crowd.Person> others = Crowd.people.Values.Where(p => p.id != Identity && AtPortraits(p.floor)).ToList();
        if (others.Count == 0) return IsAt(ChatReader.Portraits) ? Feet : PlaceOf(ChatReader.Portraits, Feet);
        Crowd.Person most = others.OrderByDescending(p => p.group.members.Count).ThenBy(p => Vector3.Distance(p.floor, Feet)).First();
        return Beside(most.floor, Player.Spacing);
    }

    // --- Noticing things, twice per second ---

    private IEnumerator Sense()
    {
        while (true)
        {
            yield return new WaitForSeconds(Random.Range(0.4f, 0.6f));
            if (puppet || !CanTalk || Crowd.Of(Identity) == null) continue;
            float step = Time.time - lastSense;
            lastSense = Time.time;
            // Talks as much as the player did, in exciting times a bit more
            budget = Mathf.Min(2.2f, budget + step / 60f * (impostor ? Player.MessagesPerMinute * 1.2f : 0.7f));
            while (seenEvents < Crowd.events.Count) Notice(Crowd.events[seenEvents++]);
            seenEvents = Mathf.Min(seenEvents, Crowd.events.Count);
            if (Rules.CurrentPhase != GameRules.Phase.Hunt) continue;
            Vote();
            // Somebody who often starts to talk breaks the silence, with something that fits
            if (budget > 1.3f && Crowd.Of(Identity).group.members.Count > 1 && (Crowd.chat.Count == 0 || Time.time - Crowd.chat[Crowd.chat.Count - 1].time > 14f) && Random.value < 0.06f * Player.starts.Value)
            {
                Crowd.Person missing = Crowd.people.Values.FirstOrDefault(p => p.group != Crowd.Of(Identity).group && Time.time - p.aloneSince > 20f);
                if (missing != null && Random.value < 0.5f) Mention(Topic.AskMissing, 1, name: missing.id);
                else Mention(Random.value < 0.4f ? Topic.AskPlan : Random.value < 0.6f ? Topic.AskSuspect : Random.value < Player.Sociable ? Topic.BetterTogether : Topic.AskPlan, 1);
            }
            if (Time.time > nextLonely && Time.time - Crowd.Of(Identity).aloneSince > 25f && Crowd.people.Count > 2 && call == null)
            {
                nextLonely = Time.time + Random.Range(60f, 120f);
                if (Random.value < Player.Sociable) Mention(Random.value < 0.8f ? Topic.AskWhere : Topic.AskMeet, 1);
            }
        }
    }

    private void Notice(Crowd.Event e)
    {
        if (Time.time - e.time > 4f) return;
        bool close = e.floor != Vector3.zero && Mathf.Abs(e.floor.y - Feet.y) < 1.5f && Vector3.Distance(e.floor, Feet) < 11f;
        switch (e.what)
        {
            case Happening.Monster when close:
                if (Random.value < 0.75f) (danger, fleeUntil) = (e.floor, Time.time + Random.Range(2.5f, 5f));
                if (Player.voices.Contains(2) && Random.value < 0.4f) look.PlayVoice(2);
                Mention(Random.value < 0.6f ? Topic.MonsterHere : Topic.MonsterWarn, 2, 3f);
                break;
            case Happening.Noise or Happening.Doors or Happening.Flicker:
                if (!Crowd.chat.Exists(l => Time.time - l.time < 6f && l.act == Act.AskEvent) && Random.value < 0.45f) Mention(Topic.Heard, 1);
                break;
            case Happening.LightsOut:
                if (Random.value < 0.5f) Mention(Random.value < Player.asks.Value + 0.2f ? Topic.AskPower : Random.value < 0.5f ? Topic.LightsGone : Topic.CantSee, 1, 2f);
                break;
            case Happening.LightsBack:
                if (Random.value < 0.35f) Mention(Topic.LightsBack, 1);
                break;
            case Happening.Death when e.id != Identity:
                if (Random.value < 0.6f) Mention(Topic.SomebodyDied, 2, 1f, e.id);
                break;
            case Happening.VoteOpen:
                voteOpenedAt = Time.time;
                switched = false;
                stampsOnMe = 0;
                goVoteAt = Time.time + Random.Range(3f, 25f);
                stampFrom = Random.Range(0.3f, 0.7f);
                if (Random.value < 0.6f) Mention(Random.value < Player.asks.Value + 0.25f ? Topic.WhoVotes : Topic.GoVote, 1, Random.Range(3f, 14f));
                break;
            case Happening.VoteWrong:
                voteOpenedAt = -1f;
                afterVoteUntil = Time.time + Random.Range(25f, 60f);
                if (Random.value < 0.7f) Mention(Topic.WrongVote, 2, 1f, e.id);
                break;
            case Happening.VoteDraw:
                voteOpenedAt = -1f;
                afterVoteUntil = Time.time + Random.Range(25f, 60f);
                if (Random.value < 0.6f) Mention(Topic.Draw, 1);
                break;
        }
    }

    // --- Voting ---

    /// <summary>Looks at what the others say and where the stamps are. Only follows something, never guesses in the first moment.</summary>
    private void Vote()
    {
        if (!VoteOpen || stampAt >= 0 || voteOpenedAt < 0f || !Rules.TryGet(Identity, out GameRules.Seat me)) return;
        int onMe = Rules.Stamps(me.chamber);
        if (onMe > stampsOnMe) Mention(Random.value < 0.5f ? Topic.WasYou : Topic.Deny, 3, 1.5f, free: Random.value < 0.6f);
        stampsOnMe = onMe;

        // If the others go there, this one goes too
        if (Time.time < goVoteAt && Crowd.people.Values.Count(p => p.id != Identity && AtPortraits(p.floor)) >= 2) goVoteAt = Mathf.Min(goVoteAt, Time.time + Random.Range(0.5f, 3f));
        if (!IsAt(ChatReader.Portraits)) return;

        float passed = Time.time - voteOpenedAt, left = Rules.VoteClosesIn;
        ulong suspect = Crowd.MostSuspicious(Identity, out float value);
        if (suspect == GameRules.Nobody || !Rules.TryGet(suspect, out GameRules.Seat seat)) return;
        int stamps = Rules.Stamps(seat.chamber), voices = Crowd.Accusers(suspect, 150f);
        bool agreed = stamps + voices >= Mathf.Max(2, Rules.Voters / 3), started = stamps > 0;
        if (me.stamp < 0)
        {
            bool late = left < (passed + left) * stampFrom * 0.5f || left < 20f;
            bool ready = passed > 7f && (agreed || started && passed > 15f) && Random.value < 0.14f;
            if (!ready && !(late && value > 0.8f && Random.value < 0.2f) && !(left < 9f && value > 0.3f)) return;
            stampAt = seat.chamber;
            if (Random.value < 0.35f) Mention(agreed ? Topic.VoteFollow : Topic.VotesFor, 1, suspect: suspect);
            Debug.Log($"[Mind] {GameRules.NameOf(Identity)} votes {GameRules.NameOf(suspect)}: {value:F1}, stamps {stamps}, said by {voices}, {left:F0}s left");
        }
        // The others have agreed on somebody else
        else if (!switched && seat.chamber != me.stamp && stamps >= Rules.StampsNeeded - 1 && Random.value < 0.06f * (1f + Player.agrees.Value))
        {
            switched = true;
            stampAt = seat.chamber;
        }
    }

    // --- Listening ---

    private bool CanTalk => Rules.CurrentPhase > GameRules.Phase.None && Rules.CurrentPhase < GameRules.Phase.Escaped && Rules.TryGet(Identity, out GameRules.Seat seat) && seat.LooksActive;

    /// <summary>Somebody wrote something, already read and understood.</summary>
    public void Hear(ChatLine line)
    {
        if (line.from == Identity || puppet || !CanTalk || Crowd.Of(Identity) == null) return;
        bool mine = line.IsFor(Identity), aboutMe = line.about == Identity;
        if (line.IsForSomebodyElse(Identity) && !aboutMe) return;
        if (!mine && !aboutMe && line.answers != null && line.answers.from != Identity && line.act != Act.Accuse) return; // others are talking
        if (!impostor && line.from >= GameRules.FirstBotId && !mine && !aboutMe && Random.value < 0.6f) return;

        float chance = mine ? Player.answersToName.Value : line.everyone || line.question || line.act is Act.Accuse or Act.Vote ? Player.answersGroup.Value : Player.answersGroup.Value * 0.35f;
        if (Player.messages.Count == 0 && impostor && !mine && !aboutMe) chance *= 0.3f;

        if (line.IsCall && !line.negative && !line.question || line.IsCall && line.question && line.act != Act.Wait)
        {
            Called(line, mine, chance);
            return;
        }
        if (line.act == Act.Show)
        {
            if (mine ? Random.value < 0.85f : line.everyone && Random.value < 0.6f) StartCoroutine(ShowMove(line.wanted));
            return;
        }
        Topic? topic = Reply(line, mine, aboutMe, ref chance, out ulong name, out ulong suspect, out string extra);
        if (topic == null || Random.value > chance) return;
        Plan(new Thought { line = line, topic = topic.Value, name = name, suspect = suspect, extra = extra, priority = aboutMe ? 5 : mine ? 4 : line.question ? 2 : 1 }, Player.AnswerDelay);
    }

    /// <summary>What fits to this message, from what is really going on. Null: nothing to say.</summary>
    private Topic? Reply(ChatLine line, bool mine, bool aboutMe, ref float chance, out ulong name, out ulong suspect, out string extra)
    {
        name = line.about != GameRules.Nobody && !aboutMe ? line.about : line.from;
        suspect = Crowd.MostSuspicious(Identity, out float doubt);
        extra = null;
        Crowd.Person me = Crowd.Of(Identity), writer = Crowd.Of(line.from), near = Crowd.Nearest(Identity), witness = Crowd.Witness(Identity);
        bool beside = writer != null && Crowd.Together(me, writer);
        switch (line.act)
        {
            case Act.Greet: return Topic.Greet;
            case Act.Laugh: chance *= 0.5f; return Topic.Laugh;
            case Act.AskWhere when line.about != GameRules.Nobody && !aboutMe:
                Crowd.Person wanted = Crowd.Of(line.about);
                if (wanted != null && Crowd.Together(me, wanted)) { chance += 0.35f; return Topic.SeesHim; }
                if (!mine) chance *= 0.3f;
                return Topic.DontSee;
            case Act.AskWhere:
                if (beside && !mine || line.place != ChatReader.NoPlace) return null; // can be seen, or the question is where a room is
                return Topic.MyPlace;
            case Act.AskHuman: return Topic.Human;
            case Act.AskWho: return doubt > 0.9f ? SuspectTopic(suspect) : Topic.NoSuspect;
            case Act.AskOpinion:
                if (line.about == GameRules.Nobody || aboutMe) return doubt > 0.9f ? SuspectTopic(suspect) : Topic.NoSuspect;
                return Opinion(line.about);
            case Act.AskItem:
                if (Rules.CurrentPhase != GameRules.Phase.Keys) return Random.value < 0.6f ? Topic.HasKey : Topic.HasAll;
                return MatchManager.Instance.HasFound(Identity, ItemType.Key) ? Topic.HasKey : Topic.NoItems;
            case Act.AskVote:
                if (!VoteOpen) return Topic.NotVoted;
                if (!HasStamped) return Topic.NotVoted;
                Rules.TryGet(Identity, out GameRules.Seat seat);
                if (Rules.TryGetChamber(seat.stamp, out GameRules.Seat chosen)) suspect = chosen.id;
                return Random.value < 0.5f ? Topic.VotesFor : Topic.Voted;
            case Act.AskDoing:
                return goal switch { Goal.Power => IsGenerator(me.room) ? Topic.AtGenerator : Topic.GoingToPower, Goal.Explore => Topic.Searching, _ => near != null ? Topic.WithYou : Topic.LookingAround };
            case Act.AskCompany: return near != null ? Topic.WithWho : Topic.Alone;
            case Act.AskWhy: return mine ? Crowd.Accusers(Identity, 60f) > 0 ? Topic.NeverMe : Topic.Excuse : null;
            case Act.AskEvent:
                if (Crowd.SomethingLoud(25f)) return Topic.Heard;
                if (!mine) chance *= 0.6f;
                return Topic.NotHeard;
            case Act.AskPlan:
                // What makes sense right now
                if (VoteOpen && !HasStamped) return IsAt(ChatReader.Portraits) ? Topic.AskSuspect : Topic.GoVote;
                if (MatchManager.Instance.PowerOut) return Random.value < Player.helps.Value ? Topic.AskPower : Topic.BetterTogether;
                return Random.value < Player.Sociable ? Topic.BetterTogether : Topic.Unsure;
            case Act.AskYesNo:
                if (!mine) { chance *= 0.65f; if (line.text.Split(' ').Length > 7) return null; }
                if (line.text.Split(' ').Length > 9 || Random.value < 0.15f) return Random.value < 0.5f ? Topic.Confused : Topic.Unsure;
                return Random.value < 0.2f ? Topic.Unsure : Random.value < Player.agrees.Value ? Topic.Yes : Topic.No;
            case Act.Accuse or Act.Vote when aboutMe:
                chance = 0.5f + 0.5f * Player.answersToName.Value;
                suspect = line.from;
                int before = Crowd.chat.Count(l => l.about == Identity && l.act is Act.Accuse && Time.time - l.time < 120f);
                if (witness != null && Random.value < 0.5f) { name = witness.id; return Topic.DenyAlibi; }
                if (before > 1 && Random.value < 0.3f + Player.blames.Value) return Topic.BlameBack;
                return Random.value < 0.35f ? Topic.NeverMe : Topic.Deny;
            case Act.Accuse:
                chance *= 0.8f;
                if (!mine && opinions.TryGetValue(line.about, out var told) && Time.time - told.time < 60f) return null; // has already said what it thinks
                return Opinion(line.about);
            case Act.Vote:
                if (line.about == GameRules.Nobody) { chance *= 0.5f; return VoteOpen && !HasStamped ? Topic.GoVote : null; }
                suspect = line.about;
                chance *= 0.6f;
                return Crowd.Suspicion(Identity, line.about) > 0.5f ? Topic.VoteFollow : Topic.DoubtBlame;
            case Act.Defend when aboutMe: chance *= 0.25f; return Topic.Thanks;
            case Act.Report:
                chance *= 0.35f;
                return beside ? null : Random.value < 0.5f ? Topic.AskWhere : Topic.Unsure;
            case Act.Say:
                if (!mine && !line.everyone) chance = 0.25f;
                else if (mine) chance = Mathf.Max(chance, 0.85f);
                extra = Original(line);
                return extra.Length > 0 ? Topic.Answer : Topic.Done;
            case Act.Count:
                chance = mine ? 0.9f : 0.5f;
                extra = line.wanted;
                return Topic.Answer;
            case Act.Talk when mine: chance *= 0.55f; return Random.value < 0.4f ? Topic.Laugh : Random.value < 0.5f ? Topic.Confused : Topic.Yes;
            case Act.Sorry when mine: chance *= 0.4f; return Topic.Sure;
        }
        return null;
    }

    private Topic SuspectTopic(ulong id)
    {
        if (Crowd.Accusers(id, 150f) > 0 || (Rules.TryGet(id, out GameRules.Seat seat) && Rules.Stamps(seat.chamber) > 0)) return Topic.SuspectBlamed;
        Crowd.Person p = Crowd.Of(id);
        if (p != null && Time.time - p.aloneSince > 35f) return Topic.SuspectAlone;
        return p != null && p.messages == 0 && Crowd.chat.Count > 6 ? Topic.SuspectQuiet : Topic.SuspectFeeling;
    }

    private readonly Dictionary<ulong, (Topic topic, float time)> opinions = new Dictionary<ulong, (Topic, float)>();

    /// <summary>Stays with the same opinion about somebody for a while.</summary>
    private Topic Opinion(ulong about)
    {
        if (!opinions.TryGetValue(about, out var old) || Time.time - old.time > 90f) opinions[about] = old = (FirstOpinion(about), Time.time);
        return old.topic;
    }

    private Topic FirstOpinion(ulong about)
    {
        if (Crowd.SecondsTogether(Identity, about) > 25f) return Random.value < 0.6f ? Topic.Clear : Topic.DoubtBlame;
        return Crowd.Suspicion(Identity, about) > 1.4f && Random.value < 0.35f + Player.agrees.Value * 0.6f ? Topic.AgreeBlame : Random.value < 0.4f ? Topic.Unsure : Topic.DoubtBlame;
    }

    /// <summary>"schreib mal Kürbis": the word as it was written, not as it was read.</summary>
    private static string Original(ChatLine line)
    {
        var words = (line.wanted ?? "").Split(' ').ToList();
        return string.Join(" ", line.text.Split(' ').Where(w => w.Length > 0 && words.Contains(ChatReader.Fold(w.Trim('"', '\'', '.', '!', '?', ',', ':'))) ).Select(w => w.Trim('"', '\'', '.', '!', '?', ',', ':')));
    }

    private void Called(ChatLine line, bool mine, float chance)
    {
        float yes = Player.comesWhenCalled.Value + (mine ? 0.15f : -0.05f);
        if (line.act == Act.Stay) yes = (yes + Player.Sociable) * 0.5f + 0.1f;
        bool accepts = Random.value < yes;
        Crowd.Person writer = Crowd.Of(line.from);
        bool beside = writer != null && Crowd.Together(Crowd.Of(Identity), writer);
        Topic topic = Topic.Sure;
        int place = line.place == ChatReader.Here ? ChatReader.NoPlace : line.place;
        switch (line.act)
        {
            case Act.Meet or Act.Come or Act.Follow:
                // The place that was named, otherwise to the one who called
                bool there = place != ChatReader.NoPlace ? IsAt(place) : beside;
                topic = there ? Topic.Arrived : line.act == Act.Follow ? Topic.Following : Topic.Coming;
                if (there && !mine) chance *= 0.4f;
                // Is already on the way to somebody who asked only for this one
                if (!mine && call != null && Time.time < call.until && call.priority > 65) return;
                if (accepts && (!there || line.act == Act.Follow))
                    TakeCall(new Call { act = line.act, place = place, person = line.from, priority = mine ? 80 : 65, until = Time.time + 75f });
                break;
            case Act.Stay:
                topic = Topic.StayTogether;
                if (accepts) stickUntil = Time.time + Random.Range(90f, 180f);
                break;
            case Act.Wait:
                chance *= 0.5f;
                if (accepts && (mine || beside)) waitUntil = Time.time + Random.Range(5f, 11f);
                break;
            case Act.Repair:
                topic = Topic.GoingToPower;
                // One is enough, whoever likes to help or was asked
                bool other = Crowd.chat.Exists(l => l.from != line.from && l.from != Identity && Time.time - l.time < 15f && l.act is Act.Place or Act.Coming or Act.Repair);
                if (!MatchManager.Instance.PowerOut || !mine && other) return;
                accepts = Random.value < (mine ? Player.helps.Value : Player.helps.Value * 0.55f);
                if (accepts) TakeCall(new Call { act = Act.Repair, priority = mine ? 78 : 50, until = Time.time + 80f });
                else if (!mine) return;
                break;
        }
        if (!accepts)
        {
            if (!mine) return;
            topic = Topic.NotNow;
        }
        if (Random.value < chance) Plan(new Thought { line = line, topic = topic, name = line.from, priority = mine ? 4 : 2 }, Player.AnswerDelay * 0.8f);
    }

    /// <summary>The newer call wins, unless the older one was meant for this player alone.</summary>
    private void TakeCall(Call order)
    {
        if (call == null || Time.time > call.until || order.priority >= call.priority) call = order;
    }

    private IEnumerator ShowMove(string move)
    {
        yield return new WaitForSeconds(Random.Range(1.2f, 3f));
        switch (move)
        {
            case "jump":
                for (int i = Random.Range(1, 4); i > 0; i--)
                {
                    jumpedAt = Time.time;
                    yield return new WaitForSeconds(Random.Range(0.7f, 1f));
                }
                break;
            case "dance": yield return DanceFor(Player.dances.Count > 0 ? Player.dances[Random.Range(0, Player.dances.Count)] : Random.Range(0, 6)); break;
            case "crouch":
                crouching.Value = true;
                yield return new WaitForSeconds(Random.Range(0.8f, 1.8f));
                crouching.Value = false;
                break;
            case "turn":
                typing = true;
                for (float t = 0f, speed = Random.Range(300f, 520f); t < 360f / speed; t += Time.deltaTime)
                {
                    transform.Rotate(0f, speed * Time.deltaTime, 0f);
                    yield return null;
                }
                typing = false;
                break;
            case "laugh": look.PlayVoice(1); break;
            case "scream": look.PlayVoice(2); break;
            case "whistle": look.PlayVoice(3); break;
            case "cough": look.PlayVoice(4); break;
        }
        if (Random.value < 0.2f) Mention(Topic.Done, 1, free: true);
    }

    // --- Writing ---

    /// <summary>A message of its own. Only as many as the player used to write, a quiet one stays quiet.</summary>
    private void Mention(Topic topic, int priority, float delay = 1.5f, ulong name = GameRules.Nobody, ulong suspect = GameRules.Nobody, bool free = false)
    {
        if (!free)
        {
            if (budget < 1f || Player.messages.Count == 0 && impostor || Random.value > 0.1f + Player.starts.Value || Time.time - Said(topic) < 70f) return;
            budget -= 1f;
        }
        Plan(new Thought { topic = topic, priority = priority, name = name, suspect = suspect }, delay + Random.Range(0f, 2f));
    }

    private readonly Dictionary<Topic, float> topics = new Dictionary<Topic, float>();
    private float Said(Topic topic) => topics.TryGetValue(topic, out float at) ? at : -1000f;

    private void Plan(Thought thought, float delay)
    {
        thought.due = Time.time + Mathf.Max(0.6f, delay - 2f); // typing comes on top
        thought.expires = thought.due + 14f;
        // One answer per person is enough, the newest counts
        if (thought.line != null) thoughts.RemoveAll(t => t.line != null && t.line.from == thought.line.from && t.priority <= thought.priority);
        thoughts.Add(thought);
    }

    private IEnumerator Speak()
    {
        while (true)
        {
            yield return new WaitForSeconds(0.2f);
            thoughts.RemoveAll(t => Time.time > t.expires);
            if (thoughts.Count == 0 || typing || puppet || Time.time < fleeUntil || Time.time < lastWritten + 1.2f) continue;
            Thought next = thoughts.Where(t => Time.time >= t.due).OrderByDescending(t => t.priority).FirstOrDefault();
            if (next == null) continue;
            thoughts.Remove(next);
            if (next.topic != Topic.Answer && next.priority < 4 && Time.time - Said(next.topic) < 20f) continue; // has just said that
            if (!CanTalk || Enough(next)) continue;

            bool german = Player.SpeaksGerman(next.line != null && !IsNeutral(next.line) ? next.line.german : Crowd.chat.Count > 0 ? Crowd.chat[Crowd.chat.Count - 1].german : (bool?)null);
            Crowd.Person me = Crowd.Of(Identity), near = Crowd.Nearest(Identity);
            if (me == null) continue;
            ulong suspect = next.suspect != GameRules.Nobody ? next.suspect : Crowd.MostSuspicious(Identity, out _);
            ulong witness = next.topic == Topic.DenyAlibi ? next.name : near != null ? near.id : GameRules.Nobody;
            var facts = new ChatWriter.Facts
            {
                room = me.room < 0 && IsAt(ChatReader.Portraits) ? ChatReader.Portraits : me.room, place = ChatReader.NoPlace,
                near = Name(witness), name = Name(next.name), suspect = Name(suspect),
                extra = next.extra != null && next.extra.Contains("|") ? next.extra.Split('|')[german ? 0 : 1] : next.extra
            };
            string text = next.topic == Topic.Answer ? next.extra : ChatWriter.Write(next.topic, facts, Player, german, said);
            if (string.IsNullOrEmpty(text)) continue;
            if (next.priority < 4 && Repeats(text)) continue;
            writing = typing = true;
            yield return new WaitForSeconds(Mathf.Min(9f, Player.TypingTime(text)));
            writing = typing = false;
            lastWritten = topics[next.topic] = Time.time;
            if (CanTalk && (next.priority >= 4 || !Repeats(text))) LobbyManager.Instance.ChatAs(Identity, text);
        }
    }

    /// <summary>Word for word what somebody else has just written would look strange.</summary>
    private bool Repeats(string text) => text.Length > 4 && Crowd.chat.Exists(l => l.from != Identity && Time.time - l.time < 20f && string.Equals(l.text, text, System.StringComparison.OrdinalIgnoreCase));

    private static bool IsNeutral(ChatLine line) => ChatReader.LanguageScore(line.text) == 0;
    private static string Name(ulong id) => id == GameRules.Nobody ? null : GameRules.NameOf(id);

    /// <summary>Others were faster, or this one has already said a lot.</summary>
    private bool Enough(Thought thought)
    {
        // Two who keep answering each other have to stop at some point
        if (Crowd.chat.Count(l => l.from == Identity && Time.time - l.time < 25f) >= (thought.priority >= 4 ? 5 : 3)) return true;
        if (thought.priority >= 4) return false;
        int own = 0;
        for (int i = Crowd.chat.Count - 1; i >= 0 && Crowd.chat[i].from == Identity; i--) own++;
        if (own >= 2) return true;
        if (thought.line == null || thought.line.act is Act.AskWhere or Act.AskWho) return false;
        return Crowd.chat.Count(l => l.answers == thought.line && l.from != Identity) >= 2 && Random.value < 0.6f;
    }

    /// <summary>Server only, for tasks.</summary>
    public void SayTopic(Topic topic, string extra = null, float delay = 1f) => Plan(new Thought { topic = topic, extra = extra, priority = 3 }, delay + 2f);
}
