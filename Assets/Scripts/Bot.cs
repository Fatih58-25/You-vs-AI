using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// A character without a person behind it. Either the AI that pretends to be a hacked player, or a test player while developing.
/// This file is the body: walking, standing, jumping, doors, voting and the escape. What it wants is decided in BotMind.
/// The server moves it, the look comes from PlayerCharacter.
/// </summary>
public partial class Bot : NetworkBehaviour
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
    private float hop, jumpedAt = -10f;
    private WorldItem missed;

    private static GameRules Rules => GameRules.Instance;
    private PlayerProfile Player => Rules.HabitsOf(Identity);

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
        lastPlayed = Time.time;
        WakeMind();
        brain = StartCoroutine(Think());
    }

    /// <summary>Test player that was a prisoner: back in its chamber for the escape.</summary>
    public void WakeUp(Vector3 chamber)
    {
        StopAllCoroutines();
        impostor = hologram = false;
        WakeMind();
        GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(chamber, transform.rotation, transform.localScale);
        brain = StartCoroutine(Think());
    }

    /// <summary>For testing: an ordinary player again, somewhere in the house.</summary>
    public void StartOver()
    {
        StopAllCoroutines();
        impostor = hologram = crouching.Value = false;
        WakeMind();
        stampAt = -1;
        hasLamp.Value = true;
        if (ItemSpawner.Instance.RoomAt(transform.position + Vector3.down) < 0)
            GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(ItemSpawner.Instance.RandomFloorPoint(Random.Range(0, ItemSpawner.Instance.roomNames.Length)) + Vector3.up, transform.rotation, transform.localScale);
        brain = StartCoroutine(Think());
    }

    public void GoAndStamp(int chamber) => stampAt = chamber;

    // --- What to do next (server) ---

    /// <summary>Before the lights go out test players help with the tasks and look for their things.</summary>
    private IEnumerator Prepare()
    {
        running = 50;
        TeamTasks tasks = TeamTasks.Instance;
        int number = (int)(Identity % 100);
        switch (tasks != null ? tasks.Current : TeamTasks.Kind.None)
        {
            case TeamTasks.Kind.Question when saidInRound != tasks.Round:
                saidInRound = tasks.Round;
                SayTopic(Topic.Answer, TestAnswers[Random.Range(0, TestAnswers.Length)], Random.Range(3f, 20f));
                break;
            case TeamTasks.Kind.Code when saidInRound != tasks.Round:
                saidInRound = tasks.Round;
                foreach ((int place, int digit) in tasks.DigitsOf(Identity)) SayTopic(Topic.CodeDigit, $"{digit}, stelle {place}|{digit}, place {place}", Random.Range(4f, 25f));
                break;
            case TeamTasks.Kind.Code when tasks.Age > 110f && number == 0:
                yield return MoveTo(tasks.SafeFloor, walkSpeed, 60f);
                yield return Idle(3f);
                if (Vector3.Distance(Feet, tasks.SafeFloor) < 2f && tasks.Current == TeamTasks.Kind.Code) tasks.EnterFor(Identity);
                yield break;
            case TeamTasks.Kind.Levers:
                // One lever stays free for a real player, unless nobody comes
                List<int> levers = new List<int>(tasks.ChosenLevers);
                if (number >= (tasks.Age > 120f ? levers.Count : levers.Count - 1)) break;
                int lever = levers[number];
                yield return MoveTo(tasks.LeverFloor(lever), walkSpeed, 60f);
                if (saidInRound != tasks.Round)
                {
                    saidInRound = tasks.Round;
                    SayTopic(Topic.AtLever);
                }
                while (tasks.Current == TeamTasks.Kind.Levers && Vector3.Distance(Feet, tasks.LeverFloor(lever)) < 2f)
                {
                    if (!tasks.IsPulled(lever)) tasks.Pull(lever, Identity);
                    yield return Idle(2f);
                }
                yield break;
            case TeamTasks.Kind.Meeting:
                if (tasks.MeetRoom < 0 && number == 0 && tasks.Age > 22f && saidInRound != tasks.Round && ItemSpawner.Instance.RoomAt(Feet) >= 0)
                {
                    saidInRound = tasks.Round;
                    SayTopic(Topic.WhichRoom);
                }
                if (tasks.MeetRoom < 0) break;
                if (ItemSpawner.Instance.RoomAt(Feet) != tasks.MeetRoom) yield return MoveTo(ItemSpawner.Instance.RandomFloorPoint(tasks.MeetRoom), walkSpeed, 60f);
                else yield return Idle(2f);
                yield break;
        }
        yield return SearchThings();
    }

    private int saidInRound = -1;
    private static readonly string[] TestAnswers = { "me probably", "the basement no way", "run", "i would hide", "jan for sure", "the dolls upstairs", "nobody haha", "ich glaube ich", "der keller", "weglaufen" };

    /// <summary>Test players look for a flashlight and their key.</summary>
    private IEnumerator SearchThings()
    {
        WorldItem thing = null;
        if (!hasLamp.Value) thing = FindItem(ItemType.Flashlight);
        if (thing == null && !MatchManager.Instance.HasFound(Identity, ItemType.Key)) thing = FindItem(ItemType.Key);
        if (thing == null && !MatchManager.Instance.HasFound(Identity, ItemType.Battery)) thing = FindItem(ItemType.Battery);
        if (thing == null)
        {
            yield return Explore();
            yield break;
        }

        yield return MoveTo(FloorAt(thing.transform.position));
        yield return Idle(Random.Range(0.5f, 1.5f));
        if (thing == null || !thing.IsSpawned) yield break;
        // Test players must not get stuck on something they cannot reach, the second time they simply get it
        if (Vector3.Distance(thing.transform.position, transform.position) > 3f && missed != thing)
        {
            missed = thing;
            yield return Explore();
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

    // --- Voting and escape ---

    private IEnumerator Stamp()
    {
        int chamber = stampAt;
        yield return MoveTo(House.Instance.PortraitFront(chamber), 0f, 60f);
        if (Vector3.Distance(transform.position + Vector3.down, House.Instance.PortraitFront(chamber)) < 2f)
        {
            yield return Idle(Random.Range(0.6f, 2f), false);
            if (Rules.VoteClosesIn > 0f && (!Rules.TryGet(Identity, out GameRules.Seat me) || me.stamp != chamber)) Rules.SetStamp(Identity, chamber);
        }
        stampAt = -1;
        // Nobody votes and runs away
        afterVoteUntil = Time.time + Rules.VoteClosesIn + Random.Range(5f, 30f);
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
        bool natural = speed <= 0f;
        float checkAt = Time.time + 2.5f;
        Vector3 checkPlace = Feet;
        if (!NavMesh.SamplePosition(floor, out NavMeshHit goal, 2.5f, NavMesh.AllAreas) ||
            !NavMesh.SamplePosition(Feet, out NavMeshHit here, 2.5f, NavMesh.AllAreas) ||
            !NavMesh.CalculatePath(here.position, goal.position, NavMesh.AllAreas, path)) { yield return new WaitForSeconds(0.3f); yield break; }
        if (path.status != NavMeshPathStatus.PathComplete) StepDown();

        Vector3[] corners = path.corners;
        float until = Time.time + maxSeconds, nextStop = Time.time + Player.Way(), sway = Mathf.Clamp(Player.LookSpeed * 0.4f, 6f, 38f);
        if (natural) speed = PickSpeed();
        for (int i = 1; i < corners.Length; i++)
        {
            while (Time.time < until && !Interrupted)
            {
                if (typing)
                {
                    until += Time.deltaTime;
                    checkAt = Time.time + 2.5f;
                    yield return null;
                    continue;
                }
                // Does not get on: something is in the way, give up before it looks stupid
                if (Time.time > checkAt)
                {
                    if (Vector3.Distance(Feet, checkPlace) < 0.25f)
                    {
                        StepDown();
                        yield break;
                    }
                    (checkAt, checkPlace) = (Time.time + 2.5f, Feet);
                }
                if (natural && Time.time > nextStop)
                {
                    float rest = Mathf.Min(5f, Player.Pause());
                    until += rest;
                    yield return Idle(rest);
                    checkAt = Time.time + 2.5f;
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
}
