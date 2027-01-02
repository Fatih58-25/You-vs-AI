using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public enum Happening { LightsOut, LightsBack, Monster, Noise, Doors, Flicker, Death, VoteOpen, VoteWrong, VoteDraw, Hologram }

/// <summary>
/// What everybody in the house could know: who stands where, who is together, where a group is going, what just happened and what was written.
/// GameRules updates it a few times per second, all bots read the same picture. Lives on the server only.
/// </summary>
public class Crowd
{
    public class Person
    {
        public ulong id;
        public Transform body;
        public Vector3 floor, velocity;
        public int room = -1;
        public Group group;
        public float aloneSince, lastMessage = -1000f;
        public int messages;
        public bool Moving => velocity.magnitude > 1.1f;
    }

    public class Group
    {
        public readonly List<Person> members = new List<Person>();
        public Vector3 center, velocity;
        public int room;
        /// <summary>Most of them walk, and in the same direction.</summary>
        public bool Moving => velocity.magnitude > 1f;

        public void Measure()
        {
            center = velocity = Vector3.zero;
            foreach (Person p in members)
            {
                center += p.floor / members.Count;
                velocity += p.velocity / members.Count;
            }
            room = members.GroupBy(p => p.room).OrderByDescending(g => g.Count()).First().Key;
        }

        public Group Without(ulong id)
        {
            if (members.TrueForAll(p => p.id != id)) return this;
            var rest = new Group();
            rest.members.AddRange(members.Where(p => p.id != id));
            if (rest.members.Count > 0) rest.Measure();
            return rest;
        }

        /// <summary>Walks in front.</summary>
        public Person Leader => members.OrderByDescending(p => Vector3.Dot(p.floor - center, velocity) + p.velocity.magnitude).First();
    }

    public struct Event
    {
        public Happening what;
        public float time;
        public Vector3 floor;
        public int room;
        public ulong id;
    }

    private const float Reach = 7f;
    public readonly Dictionary<ulong, Person> people = new Dictionary<ulong, Person>();
    public readonly List<Group> groups = new List<Group>();
    public readonly List<Event> events = new List<Event>();
    public readonly List<ChatLine> chat = new List<ChatLine>();
    /// <summary>When two players were last seen together, and for how long without a longer break.</summary>
    private readonly Dictionary<(ulong, ulong), (float last, float seconds)> pairs = new Dictionary<(ulong, ulong), (float, float)>();
    private float updated;

    public void Clear()
    {
        people.Clear();
        groups.Clear();
        events.Clear();
        pairs.Clear();
        expected.Clear();
        chat.Clear();
    }

    /// <summary>The bodies that walk around in the house right now.</summary>
    public void Update(IEnumerable<(ulong id, Transform body)> bodies)
    {
        float now = Time.time, step = Mathf.Max(0.05f, now - updated);
        updated = now;
        var here = new HashSet<ulong>();
        foreach ((ulong id, Transform body) in bodies)
        {
            here.Add(id);
            Vector3 floor = body.position + Vector3.down;
            if (!people.TryGetValue(id, out Person p)) people[id] = p = new Person { id = id, floor = floor, aloneSince = now };
            Vector3 way = (floor - p.floor) / step;
            way.y = 0f;
            p.velocity = way.magnitude > 15f ? Vector3.zero : Vector3.Lerp(p.velocity, way, 0.5f);
            (p.body, p.floor, p.room, p.group) = (body, floor, ItemSpawner.Instance.RoomAt(floor), null);
        }
        foreach (ulong gone in people.Keys.Where(id => !here.Contains(id)).ToList()) people.Remove(gone);

        groups.Clear();
        foreach (Person start in people.Values)
        {
            if (start.group != null) continue;
            var group = new Group();
            var open = new Stack<Person>();
            open.Push(start);
            start.group = group;
            while (open.Count > 0)
            {
                Person p = open.Pop();
                group.members.Add(p);
                foreach (Person other in people.Values)
                {
                    if (other.group != null || !Together(p, other)) continue;
                    other.group = group;
                    open.Push(other);
                }
            }
            group.Measure();
            groups.Add(group);
            if (group.members.Count > 1) foreach (Person p in group.members) p.aloneSince = now;
        }

        foreach (Group group in groups)
            foreach (Person a in group.members)
                foreach (Person b in group.members)
                {
                    if (a.id >= b.id) continue;
                    (float last, float seconds) = pairs.TryGetValue((a.id, b.id), out var before) ? before : (-1000f, 0f);
                    pairs[(a.id, b.id)] = (now, now - last > 8f ? 0f : seconds + step);
                }
    }

    /// <summary>Close, on the same floor and not behind a wall.</summary>
    public static bool Together(Person a, Person b)
    {
        Vector3 way = a.floor - b.floor;
        return Mathf.Abs(way.y) < 1.5f && way.magnitude < (a.room == b.room ? Reach : 4.5f);
    }

    public Person Of(ulong id) => people.TryGetValue(id, out Person p) ? p : null;

    /// <summary>The group this player would join: many people and not too far away. Null if nobody is together.</summary>
    public Group GroupFor(ulong id)
    {
        Person me = Of(id);
        if (me == null) return null;
        int others = people.Count - 1;
        Group best = null;
        float value = 0f;
        foreach (Group group in groups)
        {
            Group rest = group.Without(id);
            if (rest.members.Count == 0) continue;
            // Somebody alone is only the second choice
            float score = (rest.members.Count < 2 && others > 1 ? -40f : 0f) + rest.members.Count * 10f - Vector3.Distance(rest.center, me.floor) * 0.35f + (rest != group ? 4f : 0f); // rather stay where one is
            if (best == null || score > value) (best, value) = (rest, score);
        }
        return best;
    }

    public Person Nearest(ulong id, float distance = 7f)
    {
        Person me = Of(id);
        return me == null ? null : people.Values.Where(p => p.id != id && Mathf.Abs(p.floor.y - me.floor.y) < 1.5f && Vector3.Distance(p.floor, me.floor) < distance).OrderBy(p => Vector3.Distance(p.floor, me.floor)).FirstOrDefault();
    }

    public float SecondsTogether(ulong a, ulong b, float notLongerAgo = 40f) =>
        pairs.TryGetValue(a < b ? (a, b) : (b, a), out var pair) && Time.time - pair.last < notLongerAgo ? pair.seconds : 0f;

    /// <summary>Who can say "that one was with me"?</summary>
    public Person Witness(ulong id) => people.Values.Where(p => p.id != id && SecondsTogether(id, p.id) > 12f).OrderByDescending(p => SecondsTogether(id, p.id)).FirstOrDefault();

    public bool AreWaitingAt(Vector3 floor, ulong except, float radius = 7f) => people.Values.Any(p => p.id != except && Mathf.Abs(p.floor.y - floor.y) < 1.5f && Vector3.Distance(p.floor, floor) < radius);

    // --- What happened ---

    public void Happened(Happening what, Vector3 floor, ulong id = GameRules.Nobody)
    {
        events.Add(new Event { what = what, time = Time.time, floor = floor, room = floor == Vector3.zero ? -1 : ItemSpawner.Instance.RoomAt(floor), id = id });
        if (events.Count > 60) events.RemoveAt(0);
    }

    public bool Recent(Happening what, float seconds, out Event found)
    {
        for (int i = events.Count - 1; i >= 0 && Time.time - events[i].time < seconds; i--)
        {
            if (events[i].what != what) continue;
            found = events[i];
            return true;
        }
        found = default;
        return false;
    }

    public bool SomethingLoud(float seconds) => events.Exists(e => Time.time - e.time < seconds && (e.what is Happening.Noise or Happening.Doors or Happening.Flicker or Happening.LightsOut or Happening.Monster));

    /// <summary>Something a real player could react to now: a question, or somebody calls.</summary>
    private class Expected
    {
        public ulong who;
        public PlayerProfile profile;
        public bool byName, call, answered;
        public int place;
        public ulong person;
        public float since;
    }

    private readonly List<Expected> expected = new List<Expected>();

    /// <summary>Remembers the message, and watches whether the players it was meant for react to it.</summary>
    public void Wrote(ChatLine line, List<(ulong id, string name)> names, System.Func<ulong, PlayerProfile> profileOf, bool real)
    {
        chat.Add(line);
        if (chat.Count > 60) chat.RemoveAt(0);
        Person p = Of(line.from);
        if (p != null)
        {
            p.lastMessage = line.time;
            p.messages++;
        }

        if (real)
        {
            PlayerProfile own = profileOf(line.from);
            Expected open = expected.FindLast(e => e.who == line.from && !e.answered);
            if (open != null)
            {
                own.Answered(line.time - open.since);
                (open.byName ? own.answersToName : own.answersGroup).Add(true);
                foreach (Expected e in expected) if (e.who == line.from) e.answered = true;
            }
            own.starts.Add(open == null && line.answers == null);
        }

        bool call = line.IsCall && !line.negative && !line.question && line.act != Act.Wait && line.act != Act.Stay && line.act != Act.Repair;
        if (!line.question && !call && line.about == GameRules.Nobody) return;
        foreach ((ulong id, _) in names)
        {
            if (id >= GameRules.FirstBotId || id == line.from || GameRules.Instance.IsLocked(id)) continue;
            bool byName = line.IsFor(id) || (line.about == id && line.act == Act.Accuse);
            if (!byName && (line.to.Count > 0 || line.answers != null)) continue;
            Person who = Of(id), caller = Of(line.from);
            bool there = who != null && (line.place >= 0 ? who.room == line.place : caller != null && Together(who, caller));
            expected.Add(new Expected { who = id, profile = profileOf(id), byName = byName, call = call && who != null && !there, place = line.place, person = line.from, since = line.time, answered = !byName && !line.question });
        }
    }

    /// <summary>Did they come, did they answer?</summary>
    public void Learn()
    {
        for (int i = expected.Count - 1; i >= 0; i--)
        {
            Expected e = expected[i];
            float age = Time.time - e.since;
            if (!e.answered && age > 28f)
            {
                (e.byName ? e.profile.answersToName : e.profile.answersGroup).Add(false);
                e.answered = true;
            }
            if (e.call)
            {
                Person who = Of(e.who), caller = Of(e.person);
                bool there = who != null && (e.place >= 0 ? who.room == e.place : caller != null && Together(who, caller));
                if (there || age > 45f)
                {
                    e.profile.comesWhenCalled.Add(there);
                    e.call = false;
                }
            }
            if (e.answered && !e.call) expected.RemoveAt(i);
        }
    }

    // --- Who is suspicious? ---

    /// <summary>How much speaks against somebody from the view of another player: what the others say, stamps, being alone, writing nothing.</summary>
    public float Suspicion(ulong viewer, ulong id)
    {
        Person p = Of(id);
        GameRules rules = GameRules.Instance;
        if (p == null || rules == null || viewer == id || !rules.TryGet(id, out GameRules.Seat seat)) return 0f;
        float sum = Mathf.Abs((viewer * 31 + id * 17) % 10) * 0.05f; // a feeling that stays the same
        var blame = new HashSet<ulong>();
        foreach (ChatLine line in chat)
        {
            if (line.about != id || Time.time - line.time > 240f || line.from == id || line.from == viewer) continue;
            if ((line.act is Act.Accuse or Act.Vote) && !line.negative && blame.Add(line.from)) sum += 2f;
            if (line.act == Act.Defend) sum -= 1.2f;
        }
        foreach (ChatLine line in chat) if (line.from == id && line.about == viewer && line.act == Act.Accuse && Time.time - line.time < 180f) { sum += 1.2f; break; }
        sum += rules.Stamps(seat.chamber) * 2.5f;
        sum += Mathf.Clamp01((Time.time - p.aloneSince) / 60f) * 1.2f;
        if (people.Count > 2 && chat.Count > 6 && p.messages == 0) sum += 0.7f;
        if (SecondsTogether(viewer, id) > 25f) sum -= 1.3f;
        return sum;
    }

    public ulong MostSuspicious(ulong viewer, out float value)
    {
        ulong best = GameRules.Nobody;
        value = float.MinValue;
        foreach (ulong id in people.Keys)
        {
            if (id == viewer) continue;
            float s = Suspicion(viewer, id);
            if (s > value) (best, value) = (id, s);
        }
        return best;
    }

    /// <summary>How many different people have blamed or named this player lately.</summary>
    public int Accusers(ulong id, float seconds) => chat.Where(l => l.about == id && (l.act is Act.Accuse or Act.Vote) && !l.negative && Time.time - l.time < seconds && l.from != id).Select(l => l.from).Distinct().Count();
}
