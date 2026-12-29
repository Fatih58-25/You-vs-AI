using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// A character without a person behind it. Either the AI that pretends to be a hacked player and copies how that player
/// walked, wrote and sounded, or a test player while developing. The server moves it, the look comes from PlayerCharacter.
/// </summary>
public class Bot : NetworkBehaviour
{
    [SerializeField] private float walkSpeed = 3.3f;
    [SerializeField] private float runSpeed = 5f;
    [SerializeField] private float sneakSpeed = 1.7f;

    private readonly NetworkVariable<ulong> identity = new NetworkVariable<ulong>();
    private readonly NetworkVariable<bool> crouching = new NetworkVariable<bool>();
    private readonly NetworkVariable<bool> hasLamp = new NetworkVariable<bool>();
    private readonly NetworkVariable<bool> lampOn = new NetworkVariable<bool>();

    private ulong startId;
    public ulong Identity => IsSpawned ? identity.Value : startId;
    public bool IsCrouching => crouching.Value;
    public bool HasLamp => hasLamp.Value;
    public bool LampOn => lampOn.Value;

    private bool impostor;
    private bool hologram;
    private int stampAt = -1;
    private Coroutine brain;
    private PlayerCharacter look;
    private NavMeshPath path;
    private float nextTalk;
    private WorldItem missed;

    private static GameRules Rules => GameRules.Instance;

    /// <summary>Before spawning.</summary>
    public void Prepare(ulong id, bool isImpostor)
    {
        startId = id;
        impostor = isImpostor;
    }

    /// <summary>The AI starts exactly as the player stood there.</summary>
    public void CopyFrom(Transform player)
    {
        FlashlightController lamp = player.GetComponent<FlashlightController>();
        hasLamp.Value = lamp.HasFlashlightNetwork.Value;
        lampOn.Value = lamp.IsOnNetwork.Value;
        crouching.Value = player.GetComponent<PlayerCharacter>().IsCrouching;
    }

    public void BecomeImpostor() => impostor = true;

    public override void OnNetworkSpawn()
    {
        look = GetComponent<PlayerCharacter>();
        if (!IsServer) return;
        identity.Value = startId;
        path = new NavMeshPath();
        nextTalk = Time.time + Random.Range(30f, 70f);
        LobbyManager.Instance.ChatReceived += OnChat;
        brain = StartCoroutine(Think());
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && LobbyManager.Instance != null) LobbyManager.Instance.ChatReceived -= OnChat;
    }

    /// <summary>Test player that was a prisoner: back in its chamber for the escape.</summary>
    public void WakeUp(Vector3 chamber)
    {
        StopAllCoroutines();
        impostor = hologram = false;
        GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(chamber, transform.rotation, transform.localScale);
        brain = StartCoroutine(Think());
    }

    /// <summary>For testing: an ordinary player again, somewhere in the house.</summary>
    public void StartOver()
    {
        StopAllCoroutines();
        impostor = hologram = crouching.Value = false;
        stampAt = -1;
        hasLamp.Value = true;
        if (ItemSpawner.Instance.RoomAt(transform.position + Vector3.down) < 0)
            GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(ItemSpawner.Instance.RandomFloorPoint(Random.Range(0, ItemSpawner.Instance.roomNames.Length)) + Vector3.up, transform.rotation, transform.localScale);
        brain = StartCoroutine(Think());
    }

    public void GoAndStamp(int chamber) => stampAt = chamber;

    // --- What to do next (server) ---

    private IEnumerator Think()
    {
        yield return new WaitForSeconds(impostor ? Random.Range(1f, 3f) : Random.Range(3f, 7f));
        while (true)
        {
            if (Rules.CurrentPhase == GameRules.Phase.Escape) yield return Escape();
            else if (stampAt >= 0) yield return Stamp();
            else if (Rules.CurrentPhase == GameRules.Phase.Keys) yield return SearchThings();
            else yield return LiveOn();
            yield return null;
        }
    }

    private bool Interrupted => stampAt >= 0 || (Rules.CurrentPhase == GameRules.Phase.Escape);

    /// <summary>Test players look for a flashlight and their key.</summary>
    private IEnumerator SearchThings()
    {
        WorldItem thing = null;
        if (!hasLamp.Value) thing = FindItem(ItemType.Flashlight);
        if (thing == null && !MatchManager.Instance.HasFound(Identity, ItemType.Key)) thing = FindItem(ItemType.Key);
        if (thing == null && !MatchManager.Instance.HasFound(Identity, ItemType.Battery)) thing = FindItem(ItemType.Battery);
        if (thing == null)
        {
            yield return Wander();
            yield break;
        }

        yield return MoveTo(FloorAt(thing.transform.position), walkSpeed);
        yield return Wait(Random.Range(0.5f, 1.5f));
        if (thing == null || !thing.IsSpawned) yield break;
        // Test players must not get stuck on something they cannot reach, the second time they simply get it
        if (Vector3.Distance(thing.transform.position, transform.position) > 3f && missed != thing)
        {
            missed = thing;
            yield return Wander();
            yield break;
        }
        ItemType type = thing.ItemData.itemType;
        if (!thing.ConsumeOnServer()) yield break;
        if (type == ItemType.Flashlight) hasLamp.Value = true;
        MatchManager.Instance.ReportFound(Identity, type);
    }

    /// <summary>The nearest one, but leave enough for the others.</summary>
    private WorldItem FindItem(ItemType type)
    {
        WorldItem best = null;
        float bestDistance = float.MaxValue;
        foreach (WorldItem item in FindObjectsByType<WorldItem>(FindObjectsSortMode.None))
        {
            if (item.ItemData.itemType != type || !item.IsSpawned) continue;
            float distance = Vector3.Distance(item.transform.position, transform.position) + Mathf.Repeat(Identity * 7.3f + item.NetworkObjectId * 0.37f, 1f) * 30f; // not all to the same
            if (distance < bestDistance) (best, bestDistance) = (item, distance);
        }
        return best;
    }

    /// <summary>During the hunt: stay near the others, copy recorded ways, look into rooms, dance and make sounds like before.</summary>
    private IEnumerator LiveOn()
    {
        if (hasLamp.Value && MatchManager.Instance.PowerOut != lampOn.Value) lampOn.Value = MatchManager.Instance.PowerOut;
        GameRules.Habits habits = Rules.HabitsOf(Identity);

        float dice = Random.value;
        if (dice < 0.35f && habits.steps.Count > 150) yield return CopyWay(habits);
        else if (dice < 0.75f) yield return Follow();
        else yield return Wander();
        if (Interrupted) yield break;

        // Sounds and dances only if the player did that too, test players just do it sometimes
        if (habits.voices.Count > 0 && Random.value < Mathf.Min(0.6f, habits.voices.Count * 0.08f)) look.PlayVoice(habits.voices[Random.Range(0, habits.voices.Count)]);
        else if (!impostor && Random.value < 0.15f) look.PlayVoice(Random.Range(0, 6));
        if (habits.dances.Count > 0 && Random.value < 0.12f)
        {
            look.PlayDance(habits.dances[Random.Range(0, habits.dances.Count)]);
            yield return Wait(Random.Range(4f, 9f));
        }
        if (Time.time > nextTalk)
        {
            nextTalk = Time.time + Random.Range(45f, 110f);
            // Now and then the AI lays a false trail on its own
            string text = impostor && Random.value < 0.35f ? Lie(habits, Random.Range(0, ItemSpawner.Instance.roomNames.Length)) : Remember(habits);
            if (text != null) SayAs(Identity, text);
        }
        yield return Wait(Random.Range(0.8f, 5f));
    }

    private IEnumerator Wander()
    {
        ItemSpawner spots = ItemSpawner.Instance;
        yield return MoveTo(spots.RandomFloorPoint(Random.Range(0, spots.roomNames.Length)), Random.value < RunShare() ? runSpeed : walkSpeed);
        yield return Wait(Random.Range(1f, 4f));
    }

    /// <summary>How often the copied player was running, from the recorded steps.</summary>
    private float RunShare()
    {
        List<GameRules.Habits.Step> steps = Rules.HabitsOf(Identity).steps;
        int moving = 0, running = 0;
        for (int i = Mathf.Max(1, steps.Count - 1500); i < steps.Count; i++)
        {
            float speed = Vector3.Distance(steps[i].position, steps[i - 1].position) / 0.2f;
            if (speed < 0.5f || speed > 15f) continue;
            moving++;
            if (speed > 4.2f) running++;
        }
        return moving == 0 ? 0.25f : (float)running / moving;
    }

    /// <summary>Walks a piece of the way that the player really walked, with the same pauses and turns.</summary>
    private IEnumerator CopyWay(GameRules.Habits habits)
    {
        List<GameRules.Habits.Step> steps = habits.steps;
        int length = Random.Range(40, 120); // 8 to 24 seconds
        int start = Random.Range(0, Mathf.Max(1, steps.Count - length));
        // Not the first steps in the chamber, nobody gets in there any more
        for (int tries = 0; tries < 10 && ItemSpawner.Instance.RoomAt(steps[start].position + Vector3.down) < 0; tries++) start = Random.Range(0, Mathf.Max(1, steps.Count - length));
        if (ItemSpawner.Instance.RoomAt(steps[start].position + Vector3.down) < 0) yield break;
        yield return MoveTo(steps[start].position + Vector3.down, walkSpeed);
        if (Vector3.Distance(transform.position, steps[start].position) > 1.5f) yield break;

        for (int i = start + 1; i < Mathf.Min(start + length, steps.Count) && !Interrupted; i++)
        {
            Vector3 from = transform.position, to = steps[i].position;
            if ((to - from).magnitude > 3f) break; // was teleported there
            Quaternion fromLook = transform.rotation, toLook = Quaternion.Euler(0f, steps[i].yaw, 0f);
            crouching.Value = steps[i].crouched;
            OpenDoorAhead(to - from);
            for (float t = 0f; t < 1f; t += Time.deltaTime / 0.2f)
            {
                transform.SetPositionAndRotation(Vector3.Lerp(from, to, t), Quaternion.Slerp(fromLook, toLook, t));
                yield return null;
            }
        }
        crouching.Value = false;
    }

    private IEnumerator Follow()
    {
        Transform other = null;
        for (int tries = 0; tries < 8 && other == null; tries++)
        {
            GameRules.Seat seat = Rules.Get(Random.Range(0, Rules.Count));
            if (seat.id != Identity && seat.LooksActive) other = Rules.BodyOf(seat.id);
        }
        if (other == null) yield break;

        float until = Time.time + Random.Range(8f, 22f);
        float distance = Random.Range(1.8f, 3.5f);
        while (Time.time < until && other != null && !Interrupted)
        {
            Vector3 way = other.position - transform.position;
            if (way.magnitude > distance + 0.8f) yield return MoveTo(other.position + Vector3.down - way.normalized * distance, way.magnitude > 8f ? runSpeed : walkSpeed, 1.5f);
            else
            {
                LookTowards(way);
                yield return null;
            }
        }
    }

    // --- Voting and escape ---

    private IEnumerator Stamp()
    {
        int chamber = stampAt;
        yield return MoveTo(House.Instance.PortraitFront(chamber), walkSpeed, 40f);
        if (Vector3.Distance(transform.position + Vector3.down, House.Instance.PortraitFront(chamber)) < 2f)
        {
            yield return Wait(Random.Range(0.6f, 2f), false);
            Rules.SetStamp(Identity, chamber);
        }
        stampAt = -1;
    }

    private IEnumerator Escape()
    {
        crouching.Value = false;
        if (!Rules.TryGet(Identity, out GameRules.Seat seat) || !seat.alive) { yield return new WaitForSeconds(1f); yield break; }
        if (!House.IsInHall(transform.position) && Rules.Elevator(seat.chamber) < 3)
        {
            Vector3 home = Rules.ChamberSpawn(seat.chamber) + Vector3.down;
            if (Vector3.Distance(transform.position + Vector3.down, home) > 1.5f)
            {
                yield return MoveTo(House.Instance.DoorFront(seat.chamber), runSpeed, 60f);
                DoorManager.Instance.SetChamber(seat.chamber, true);
                yield return new WaitForSeconds(0.8f);
                yield return MoveTo(home, walkSpeed, 10f);
                yield return new WaitForSeconds(1.5f);
                DoorManager.Instance.SetChamber(seat.chamber, false);
            }
            yield return new WaitForSeconds(Random.Range(2f, 6f));
            if (Rules.Elevator(seat.chamber) == 0) Rules.SetElevator(seat.chamber, 1);
            yield return new WaitForSeconds(2f);
            transform.position = House.Instance.CabinFloor(seat.chamber, false) + Vector3.up;
            yield return Rules.Ride(seat.chamber);
            GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(House.Instance.CabinFloor(seat.chamber, true) + Vector3.up, transform.rotation, transform.localScale);
            yield return new WaitForSeconds(1.5f);
        }
        if (!Rules.ExitOpen)
        {
            yield return MoveTo(House.Instance.HallMiddle + Quaternion.Euler(0f, Identity * 80f, 0f) * Vector3.forward * 1.6f, walkSpeed, 20f);
            yield return Wait(1f, false);
            yield break;
        }
        yield return MoveTo(House.Goal, runSpeed, 40f);
        yield return new WaitForSeconds(1f);
    }

    // --- Moving ---

    private IEnumerator Wait(float seconds, bool canStop = true)
    {
        float until = Time.time + seconds;
        float turn = transform.eulerAngles.y + (Random.value < 0.5f ? Random.Range(-90f, 90f) : 0f);
        while (Time.time < until && !(canStop && Interrupted))
        {
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.Euler(0f, turn, 0f), Time.deltaTime * 140f);
            yield return null;
        }
    }

    /// <summary>Along the navigation mesh to a point on the floor. Opens doors on the way.</summary>
    private IEnumerator MoveTo(Vector3 floor, float speed, float maxSeconds = 45f)
    {
        bool forStamp = stampAt >= 0;
        GameRules.Phase startPhase = Rules.CurrentPhase;
        if (!NavMesh.SamplePosition(floor, out NavMeshHit goal, 2.5f, NavMesh.AllAreas) ||
            !NavMesh.SamplePosition(transform.position + Vector3.down, out NavMeshHit here, 2.5f, NavMesh.AllAreas) ||
            !NavMesh.CalculatePath(here.position, goal.position, NavMesh.AllAreas, path)) { yield return new WaitForSeconds(0.3f); yield break; }
        if (path.status != NavMeshPathStatus.PathComplete) StepDown();

        Vector3[] corners = path.corners;
        float until = Time.time + maxSeconds;
        for (int i = 1; i < corners.Length; i++)
        {
            while (Time.time < until && !(Interrupted && !forStamp && Rules.CurrentPhase != startPhase) && !(stampAt >= 0 && !forStamp))
            {
                Vector3 position = transform.position + Vector3.down;
                Vector3 way = corners[i] - position;
                Vector3 flat = new Vector3(way.x, 0f, way.z);
                if (flat.magnitude < 0.12f) break;
                if (OpenDoorAhead(flat))
                {
                    yield return new WaitForSeconds(0.7f);
                    continue;
                }
                float step = Mathf.Min((crouching.Value ? sneakSpeed : speed) * Time.deltaTime, flat.magnitude);
                Vector3 next = position + way * (step / flat.magnitude);
                if (NavMesh.SamplePosition(next, out NavMeshHit ground, 0.6f, NavMesh.AllAreas)) next.y = ground.position.y;
                transform.position = next + Vector3.up;
                LookTowards(flat);
                yield return null;
            }
        }
    }

    /// <summary>Where to stand to reach something: on the same storey, not above it.</summary>
    private static Vector3 FloorAt(Vector3 thing)
    {
        ItemSpawner spots = ItemSpawner.Instance;
        int room = spots.RoomAt(thing);
        Vector3 best = thing;
        float nearest = float.MaxValue;
        for (int i = 0; i < spots.points.Length; i++)
        {
            float up = thing.y - spots.points[i].y;
            if (spots.pointOnFurniture[i] || up < -0.2f || up > 2.5f) continue;
            Vector3 way = thing - spots.points[i];
            way.y = 0f;
            float distance = way.magnitude + (spots.pointRooms[i] == room ? 0f : 20f); // not behind the wall
            if (distance >= nearest) continue;
            (best, nearest) = (spots.points[i], distance);
        }
        return best;
    }

    /// <summary>Standing on a table or behind something, where the player was: back to the nearest free floor.</summary>
    private void StepDown()
    {
        ItemSpawner spots = ItemSpawner.Instance;
        Vector3 feet = transform.position + Vector3.down, best = feet;
        float nearest = 5f;
        for (int i = 0; i < spots.points.Length; i++)
        {
            float distance = Vector3.Distance(spots.points[i], feet);
            if (spots.pointOnFurniture[i] || distance >= nearest) continue;
            (best, nearest) = (spots.points[i], distance);
        }
        if (nearest < 5f) transform.position = best + Vector3.up;
    }

    /// <summary>Nobody stands inside somebody else.</summary>
    void LateUpdate()
    {
        if (!IsSpawned || !IsServer || Rules == null) return;
        for (int i = 0; i < Rules.Count; i++)
        {
            Transform other = Rules.Get(i).id == Identity ? null : Rules.BodyOf(Rules.Get(i).id);
            if (other == null) continue;
            Vector3 away = transform.position - other.position;
            if (Mathf.Abs(away.y) > 1f) continue;
            away.y = 0f;
            if (away.magnitude > 0.6f) continue;
            if (away.magnitude < 0.01f) away = Quaternion.Euler(0f, Identity * 77f, 0f) * Vector3.forward * 0.01f;
            Vector3 aside = transform.position + Vector3.down + away.normalized * (1.2f * Time.deltaTime);
            if (NavMesh.SamplePosition(aside, out NavMeshHit free, 0.3f, NavMesh.AllAreas)) transform.position = free.position + Vector3.up;
        }
    }

    private void LookTowards(Vector3 way)
    {
        way.y = 0f;
        if (way.sqrMagnitude > 0.001f) transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(way), Time.deltaTime * 400f);
    }

    /// <summary>True if a closed door had to be opened.</summary>
    private bool OpenDoorAhead(Vector3 way)
    {
        foreach (Door door in DoorManager.Instance.doors)
        {
            if (door == null || door.IsOpen || door.locked) continue;
            // The chambers stay shut, only at the start everyone leaves the own one
            if (door.Chamber >= 0 && !(Rules.CurrentPhase == GameRules.Phase.Keys && Rules.TryGet(Identity, out GameRules.Seat me) && me.chamber == door.Chamber)) continue;
            Vector3 toDoor = door.Middle - transform.position;
            if (Mathf.Abs(toDoor.y) > 1.5f) continue;
            toDoor.y = 0f;
            if (toDoor.magnitude > 1.2f || Vector3.Dot(toDoor, way) < 0f) continue;
            DoorManager.Instance.SetOpen(door.index, true);
            return true;
        }
        return false;
    }

    // --- Writing like the player (server) ---

    public static void SayAs(ulong id, string text)
    {
        if (!string.IsNullOrEmpty(text)) LobbyManager.Instance.ChatAs(id, text);
    }

    private static readonly string[] GermanWords = { "ich", "du", "wo", "ist", "bist", "hier", "nicht", "und", "der", "die", "das", "schlüssel", "was", "wer", "seid", "hab", "bin", "ja", "nein" };

    private static bool IsGerman(GameRules.Habits habits)
    {
        int count = 0;
        foreach (string message in habits.messages)
            foreach (string word in message.ToLowerInvariant().Split(' ', '?', '!', '.', ','))
                if (System.Array.IndexOf(GermanWords, word) >= 0) count++;
        return count >= 1;
    }

    /// <summary>Somebody wrote something: sometimes answer, after the time it takes to type.</summary>
    private void OnChat(ulong from, string message)
    {
        if (from == Identity || Rules.CurrentPhase != GameRules.Phase.Hunt || from >= GameRules.FirstBotId && Random.value < 0.8f) return;
        if (!Rules.TryGet(Identity, out GameRules.Seat seat) || !seat.LooksActive) return;
        bool toMe = message.ToLowerInvariant().Contains(GameRules.NameOf(Identity).ToLowerInvariant());
        if (Random.value > (toMe ? 0.95f : impostor ? 0.45f : 0.2f)) return;
        StartCoroutine(Answer(message.ToLowerInvariant()));
    }

    private IEnumerator Answer(string message)
    {
        GameRules.Habits habits = Rules.HabitsOf(Identity);
        // Test players have written nothing yet, they take over the language of the question
        bool german = habits.messages.Count > 0 ? IsGerman(habits) : IsGerman(new GameRules.Habits { messages = { message } });
        int room = ItemSpawner.Instance.RoomAt(transform.position + Vector3.down);
        string place = room >= 0 ? House.RoomName(room) : german ? "flur" : "hallway";

        string text;
        if (Has(message, "wo ", "where")) text = Pick(german ? new[] { $"bin bei {place}", $"{place}", $"gerade {place}, und du?" } : new[] { $"im at the {place}", $"{place}", $"{place}, u?" });
        else if (Has(message, "wer", "who", "hack", "ki", "ai ", "sus")) text = Pick(german ? new[] { "ich bin es nicht", "keine ahnung ehrlich", "wer war denn vorhin alleine?", "bin mir nicht sicher" } : new[] { "its not me", "no idea tbh", "who was alone just now?", "not sure" });
        else if (Has(message, "schlüssel", "key")) text = Pick(german ? new[] { "hab meinen", "ich hab ihn noch" } : new[] { "got mine", "i still have it" });
        else if (Has(message, "komm", "come", "hilf", "help")) text = Pick(german ? new[] { "komme", "warte kurz", "ok bin unterwegs" } : new[] { "coming", "wait a sec", "ok omw" });
        else if (Has(message, "strom", "generator", "power", "light", "licht")) text = Pick(german ? new[] { "ist jemand am generator?", "ich geh mal runter" } : new[] { "anyone at the generator?", "ill go down" });
        else if (message.Contains("?")) text = Pick(german ? new[] { "ja", "nee", "glaub schon", "weiß nicht" } : new[] { "yes", "no", "i think so", "idk" });
        else text = Remember(habits) ?? Pick(german ? new[] { "ok", "ja", "haha", "hm" } : new[] { "ok", "yeah", "haha", "hm" });

        text = InStyle(text, habits);
        yield return new WaitForSeconds(Random.Range(1.5f, 3.5f) + text.Length * 0.12f);
        SayAs(Identity, text);
    }

    private static bool Has(string message, params string[] words) => System.Array.Exists(words, message.Contains);
    private static string Pick(string[] options) => options[Random.Range(0, options.Length)];

    /// <summary>One of the player's own short messages again.</summary>
    private static string Remember(GameRules.Habits habits)
    {
        List<string> usable = habits.messages.FindAll(m => m.Length <= 32);
        return usable.Count == 0 ? null : usable[Random.Range(0, usable.Count)];
    }

    /// <summary>Capitals, full stops and emoticons the way the player uses them.</summary>
    private static string InStyle(string text, GameRules.Habits habits)
    {
        if (habits.messages.Count == 0 || habits.messages.Contains(text)) return text;
        int capital = 0, stop = 0, shout = 0;
        string smile = null;
        foreach (string message in habits.messages)
        {
            if (char.IsUpper(message[0])) capital++;
            if (message.EndsWith(".")) stop++;
            if (message.EndsWith("!!") || (message.Length > 3 && message == message.ToUpperInvariant())) shout++;
            foreach (string s in new[] { ":)", ";)", ":D", "xD", "^^", "haha", "lol" }) if (message.Contains(s)) smile = s;
        }
        int half = habits.messages.Count / 2;
        if (capital > half) text = char.ToUpper(text[0]) + text.Substring(1);
        if (stop > half && !text.EndsWith("?")) text += ".";
        if (shout > half) text = text.ToUpperInvariant();
        if (smile != null && Random.value < 0.3f) text += " " + smile;
        return text;
    }

    /// <summary>A false trail into a room, in the words of the player.</summary>
    public static string Lie(GameRules.Habits habits, int room)
    {
        string place = House.RoomName(room);
        string text = Pick(IsGerman(habits) ? new[] { $"kommt mal zu {place}", $"hab was gehört, {place}", $"da ist jemand: {place}" } : new[] { $"come to the {place}", $"heard something, {place}", $"someone is at the {place}" });
        return InStyle(text, habits);
    }
}
