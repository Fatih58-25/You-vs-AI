using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// A character without a person behind it. Either the AI that pretends to be a hacked player, or a test player while developing.
/// What it does looks like that player because all numbers and all words come from Mimic: speed, breaks, looking around, jumping, typing.
/// The server moves it, the look comes from PlayerCharacter.
/// </summary>
public class Bot : NetworkBehaviour
{
    [SerializeField] private float walkSpeed = 3.3f;
    [SerializeField] private float sprintSpeed = 5.8f;
    [SerializeField] private float crouchSpeed = 2f;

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
    private float nextTalk, lastAct;
    private bool writing, typing; // nobody can walk while typing
    private float hop, jumpedAt = -10f;
    private ulong suspect = GameRules.Nobody, calledBy = GameRules.Nobody;
    private float suspectUntil;
    private WorldItem missed;

    private static GameRules Rules => GameRules.Instance;
    private Mimic Player => Rules.HabitsOf(Identity);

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
        nextTalk = Time.time + Random.Range(25f, 60f);
        lastAct = Time.time;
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
        impostor = hologram = writing = typing = false;
        GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(chamber, transform.rotation, transform.localScale);
        brain = StartCoroutine(Think());
    }

    /// <summary>For testing: an ordinary player again, somewhere in the house.</summary>
    public void StartOver()
    {
        StopAllCoroutines();
        impostor = hologram = writing = typing = crouching.Value = false;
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
            yield return SearchRoom();
            yield break;
        }

        yield return MoveTo(FloorAt(thing.transform.position));
        yield return Idle(Random.Range(0.5f, 1.5f));
        if (thing == null || !thing.IsSpawned) yield break;
        // Test players must not get stuck on something they cannot reach, the second time they simply get it
        if (Vector3.Distance(thing.transform.position, transform.position) > 3f && missed != thing)
        {
            missed = thing;
            yield return SearchRoom();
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

    /// <summary>During the hunt: go on like the player did, with everything that belongs to it.</summary>
    private IEnumerator LiveOn()
    {
        bool dark = MatchManager.Instance.PowerOut;
        if (hasLamp.Value && dark != lampOn.Value) lampOn.Value = dark;

        float dice = Random.value;
        if (calledBy != GameRules.Nobody) yield return Follow();
        else if (dark && MatchManager.Instance.IsDark && dice < 0.2f) yield return AtGenerator();
        else if (dice < 0.4f && Player.steps.Count > 150) yield return CopyWay();
        else if (Random.value < Player.Sociable) yield return Follow();
        else yield return SearchRoom();
        if (Interrupted) yield break;

        // As often as the player did it
        float minutes = (Time.time - lastAct) / 60f;
        lastAct = Time.time;
        List<int> voices = Player.voices, dances = Player.dances;
        if (voices.Count > 0 && Random.value < 1f - Mathf.Exp(-Player.VoicesPerMinute * minutes)) look.PlayVoice(voices[Random.Range(0, voices.Count)]);
        else if (!impostor && Random.value < 0.12f) look.PlayVoice(Random.Range(0, 6));
        if (dances.Count > 0 && Random.value < 1f - Mathf.Exp(-Player.DancesPerMinute * minutes))
        {
            look.PlayDance(dances[Random.Range(0, dances.Count)]);
            for (float until = Time.time + Random.Range(4f, 10f); Time.time < until && !Interrupted;) yield return null;
        }
        TalkNowAndThen();
        yield return Idle(Player.Pause());
    }

    /// <summary>Looks into a room like somebody who is searching: a few places, with stops.</summary>
    private IEnumerator SearchRoom()
    {
        ItemSpawner spots = ItemSpawner.Instance;
        int room = Random.Range(0, spots.roomNames.Length);
        for (int i = 0; i < 3; i++) // rather one that is not too far away
        {
            int other = Random.Range(0, spots.roomNames.Length);
            if (Vector3.Distance(spots.RoomCenter(other), Feet) < Vector3.Distance(spots.RoomCenter(room), Feet)) room = other;
        }
        for (int places = Random.Range(1, 4); places > 0 && !Interrupted && calledBy == GameRules.Nobody; places--)
        {
            yield return MoveTo(spots.RandomFloorPoint(room));
            yield return Idle(Player.Pause());
        }
    }

    /// <summary>Everybody wants the light back, so the AI pretends to.</summary>
    private IEnumerator AtGenerator()
    {
        int room = System.Array.IndexOf(ItemSpawner.Instance.roomNames, "Generator");
        if (room < 0) yield break;
        yield return MoveTo(ItemSpawner.Instance.RandomFloorPoint(room));
        yield return Idle(Random.Range(5f, 12f));
    }

    /// <summary>Walks a piece of the way that the player really walked, with the same breaks and turns.</summary>
    private IEnumerator CopyWay()
    {
        List<Mimic.Step> steps = Player.steps;
        int length = Random.Range(30, 90); // 6 to 18 seconds
        int start = Random.Range(0, Mathf.Max(1, steps.Count - length));
        // Not the first steps in the chamber, nobody gets in there any more
        for (int tries = 0; tries < 10 && ItemSpawner.Instance.RoomAt(steps[start].position + Vector3.down) < 0; tries++) start = Random.Range(0, Mathf.Max(1, steps.Count - length));
        if (ItemSpawner.Instance.RoomAt(steps[start].position + Vector3.down) < 0) yield break;
        yield return MoveTo(steps[start].position + Vector3.down);
        if (Vector3.Distance(transform.position, steps[start].position) > 1.5f) yield break;

        for (int i = start + 1; i < Mathf.Min(start + length, steps.Count) && !Interrupted; i++)
        {
            Vector3 from = transform.position, to = steps[i].position;
            if ((to - from).magnitude > 3f) break; // was teleported there
            Quaternion fromLook = transform.rotation, toLook = Quaternion.Euler(0f, steps[i].yaw, 0f);
            crouching.Value = steps[i].crouched;
            OpenDoorAhead(to - from);
            for (float t = 0f; t < 1f;)
            {
                if (!typing)
                {
                    t += Time.deltaTime / Mimic.StepSeconds;
                    transform.SetPositionAndRotation(Vector3.Lerp(from, to, t), Quaternion.Slerp(fromLook, toLook, t));
                }
                yield return null;
            }
        }
        crouching.Value = false;
    }

    /// <summary>Stays with somebody for a while. Whoever has called comes first.</summary>
    private IEnumerator Follow()
    {
        Transform other = calledBy != GameRules.Nobody ? Rules.BodyOf(calledBy) : null;
        calledBy = GameRules.Nobody;
        for (int tries = 0; tries < 8 && other == null; tries++)
        {
            GameRules.Seat seat = Rules.Get(Random.Range(0, Rules.Count));
            if (seat.id != Identity && seat.LooksActive) other = Rules.BodyOf(seat.id);
        }
        if (other == null) yield break;

        float until = Time.time + Random.Range(10f, 26f);
        float distance = Random.Range(1.8f, 3.8f);
        while (Time.time < until && other != null && !Interrupted)
        {
            Vector3 way = other.position - transform.position;
            if (way.magnitude > distance + 1.2f) yield return MoveTo(other.position + Vector3.down - way.normalized * distance, way.magnitude > 9f ? sprintSpeed : 0f, 1.5f);
            else yield return Idle(Random.Range(0.4f, 1.6f), true, other);
        }
    }

    // --- Voting and escape ---

    private IEnumerator Stamp()
    {
        int chamber = stampAt;
        yield return MoveTo(House.Instance.PortraitFront(chamber), 0f, 60f);
        if (Vector3.Distance(transform.position + Vector3.down, House.Instance.PortraitFront(chamber)) < 2f)
        {
            yield return Idle(Random.Range(0.6f, 2f), false);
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
                yield return MoveTo(House.Instance.DoorFront(seat.chamber), sprintSpeed, 60f);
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
            yield return Idle(1f, false);
            yield break;
        }
        yield return MoveTo(House.Goal, sprintSpeed, 40f);
        yield return new WaitForSeconds(1f);
    }

    // --- Moving ---

    private Vector3 Feet => transform.position - Vector3.up * (1f + hop);

    /// <summary>On the floor, or above it during a jump. The same jump as FPSController.</summary>
    private void Stand(Vector3 feet)
    {
        float t = Time.time - jumpedAt;
        hop = Mathf.Max(0f, 4.4f * t - 7.5f * t * t);
        look.SetJumping(hop > 0f);
        transform.position = feet + Vector3.up * (1f + hop);
    }

    private void JumpSometimes()
    {
        if (!crouching.Value && Time.time > jumpedAt + 1f && Random.value < Player.JumpsPerMinute / 60f * Time.deltaTime) jumpedAt = Time.time;
    }

    /// <summary>Standing around: looking here and there, as restless as the player, or at somebody.</summary>
    private IEnumerator Idle(float seconds, bool canStop = true, Transform lookAt = null)
    {
        float until = Time.time + seconds, speed = Player.LookSpeed, nextLook = 0f, turn = transform.eulerAngles.y;
        while (Time.time < until && !(canStop && Interrupted))
        {
            if (Time.time > nextLook)
            {
                float each = Random.Range(0.4f, 1.8f);
                nextLook = Time.time + each;
                turn = transform.eulerAngles.y + Random.Range(-1.6f, 1.6f) * speed * each;
                if (lookAt != null && Random.value < 0.7f)
                {
                    Vector3 way = lookAt.position - transform.position;
                    turn = Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg + Random.Range(-18f, 18f);
                }
            }
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.Euler(0f, turn, 0f), Time.deltaTime * 5f);
            if (typing) until += Time.deltaTime;
            else JumpSometimes();
            yield return null;
        }
    }

    /// <summary>Along the navigation mesh to a point on the floor. Opens doors on the way. Speed 0: walks, runs, sneaks and stops as the player does.</summary>
    private IEnumerator MoveTo(Vector3 floor, float speed = 0f, float maxSeconds = 45f)
    {
        bool forStamp = stampAt >= 0, natural = speed <= 0f;
        GameRules.Phase startPhase = Rules.CurrentPhase;
        if (!NavMesh.SamplePosition(floor, out NavMeshHit goal, 2.5f, NavMesh.AllAreas) ||
            !NavMesh.SamplePosition(Feet, out NavMeshHit here, 2.5f, NavMesh.AllAreas) ||
            !NavMesh.CalculatePath(here.position, goal.position, NavMesh.AllAreas, path)) { yield return new WaitForSeconds(0.3f); yield break; }
        if (path.status != NavMeshPathStatus.PathComplete) StepDown();

        Vector3[] corners = path.corners;
        float until = Time.time + maxSeconds, nextStop = Time.time + Player.Way(), sway = Mathf.Clamp(Player.LookSpeed * 0.4f, 6f, 38f);
        if (natural) speed = PickSpeed();
        for (int i = 1; i < corners.Length; i++)
        {
            while (Time.time < until && !(Interrupted && !forStamp && Rules.CurrentPhase != startPhase) && !(stampAt >= 0 && !forStamp))
            {
                if (typing)
                {
                    until += Time.deltaTime;
                    yield return null;
                    continue;
                }
                if (natural && Time.time > nextStop)
                {
                    float rest = Mathf.Min(5f, Player.Pause());
                    until += rest;
                    yield return Idle(rest);
                    nextStop = Time.time + Player.Way();
                    speed = PickSpeed();
                }
                Vector3 position = Feet;
                Vector3 way = corners[i] - position;
                Vector3 flat = new Vector3(way.x, 0f, way.z);
                if (flat.magnitude < 0.12f) break;
                if (OpenDoorAhead(flat))
                {
                    yield return new WaitForSeconds(0.7f);
                    continue;
                }
                float step = Mathf.Min((crouching.Value ? crouchSpeed : speed) * Time.deltaTime, flat.magnitude);
                Vector3 next = position + way * (step / flat.magnitude);
                if (NavMesh.SamplePosition(next, out NavMeshHit ground, 0.6f, NavMesh.AllAreas)) next.y = ground.position.y;
                if (natural) JumpSometimes();
                Stand(next);
                // Nobody looks exactly where the feet go
                LookTowards(Quaternion.Euler(0f, (Mathf.PerlinNoise(Time.time * 0.7f, Identity % 97) - 0.5f) * 2f * sway, 0f) * flat);
                yield return null;
            }
        }
    }

    private float PickSpeed()
    {
        crouching.Value = Random.value < Player.SneakShare;
        return Random.value < Player.RunShare ? sprintSpeed : walkSpeed;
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
        if (hop > 0f || Time.time < jumpedAt + 0.1f) Stand(Feet);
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
            if (hop <= 0f && NavMesh.SamplePosition(aside, out NavMeshHit free, 0.3f, NavMesh.AllAreas)) transform.position = free.position + Vector3.up;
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

    // --- Writing (server), the words come from Mimic ---

    public static void SayAs(ulong id, string text)
    {
        if (!string.IsNullOrEmpty(text)) LobbyManager.Instance.ChatAs(id, text);
    }

    private Mimic.Situation Now()
    {
        ulong near = GameRules.Nobody, other = GameRules.Nobody;
        float nearest = 6f;
        var living = new List<ulong>();
        for (int i = 0; i < Rules.Count; i++)
        {
            GameRules.Seat seat = Rules.Get(i);
            Transform body = seat.id != Identity && seat.LooksActive ? Rules.BodyOf(seat.id) : null;
            if (body == null) continue;
            living.Add(seat.id);
            float distance = Vector3.Distance(body.position, transform.position);
            if (distance < nearest) (near, nearest) = (seat.id, distance);
        }
        living.Remove(near);
        if (living.Count > 0) other = living[Random.Range(0, living.Count)];
        // Stays with the same suspicion for a while
        if (Time.time > suspectUntil || !living.Contains(suspect))
        {
            suspect = other;
            suspectUntil = Time.time + Random.Range(70f, 160f);
            // Rather somebody who is already under suspicion
            foreach (ulong id in living)
                if (Rules.TryGet(id, out GameRules.Seat a) && Rules.TryGet(suspect, out GameRules.Seat b) && Rules.Stamps(a.chamber) > Rules.Stamps(b.chamber)) suspect = id;
        }
        Rules.TryGet(Identity, out GameRules.Seat me);
        return new Mimic.Situation
        {
            room = ItemSpawner.Instance.RoomAt(Feet), near = Name(near), other = Name(other), suspect = Name(suspect), phase = Rules.CurrentPhase,
            dark = MatchManager.Instance.IsDark, voteOpen = Rules.VoteClosesIn > 0f, hasVoted = me.stamp >= 0
        };
    }

    private static string Name(ulong id) => id == GameRules.Nobody ? null : GameRules.NameOf(id);
    private bool CanTalk => Rules.CurrentPhase > GameRules.Phase.None && Rules.CurrentPhase < GameRules.Phase.Escaped && Rules.TryGet(Identity, out GameRules.Seat seat) && seat.LooksActive;

    /// <summary>As often as the player used to write. Somebody who never wrote anything does not start now.</summary>
    private void TalkNowAndThen()
    {
        if (Time.time < nextTalk) return;
        bool silent = impostor && Player.messages.Count == 0;
        float perMinute = impostor ? Mathf.Clamp(Player.MessagesPerMinute, 0.25f, 3f) : 0.6f;
        nextTalk = Time.time + 60f / perMinute * Random.Range(0.5f, 1.5f);
        if (!silent) StartCoroutine(Write(Player.Chat(Now()), 0.3f));
    }

    /// <summary>Something scary has just happened in the house.</summary>
    public void Startle(bool close)
    {
        if (!CanTalk || Rules.CurrentPhase != GameRules.Phase.Hunt) return;
        if (close && Player.voices.Contains(2) && Random.value < 0.35f) look.PlayVoice(2);
        float chance = impostor ? Mathf.Clamp01(Player.MessagesPerMinute * 0.35f) : 0.15f;
        if (Random.value < chance) StartCoroutine(Write(Player.Say(Mimic.Topic.Scared, Now(), Player.German()), Random.Range(0.8f, 2.5f)));
    }

    /// <summary>Somebody wrote something: read it, think, stop, type, send.</summary>
    private void OnChat(ulong from, string message)
    {
        if (from == Identity || Rules.CurrentPhase != GameRules.Phase.Hunt || !CanTalk || from >= GameRules.FirstBotId && Random.value < 0.7f) return;
        bool toMe = message.ToLowerInvariant().Contains(GameRules.NameOf(Identity).ToLowerInvariant());
        if (System.Text.RegularExpressions.Regex.IsMatch(message.ToLowerInvariant(), @"\b(komm|kommt|come|hilfe|help)\b") && Random.value < (toMe ? 0.9f : 0.35f)) calledBy = from;
        float chance = toMe ? 0.95f : !impostor ? 0.2f : Player.messages.Count == 0 ? 0.15f : Mathf.Clamp(0.25f + Player.MessagesPerMinute * 0.15f, 0.25f, 0.7f);
        if (message.Contains("?")) chance += 0.15f;
        if (Random.value < chance) StartCoroutine(Write(Player.Answer(message, toMe, Now()), Random.Range(0.8f, 2.2f) + message.Length * 0.04f));
    }

    private IEnumerator Write(string text, float thinking)
    {
        if (writing || string.IsNullOrEmpty(text)) yield break;
        writing = true;
        yield return new WaitForSeconds(thinking);
        typing = true;
        yield return new WaitForSeconds(Player.TypingTime(text));
        typing = writing = false;
        if (CanTalk) SayAs(Identity, text);
    }
}
