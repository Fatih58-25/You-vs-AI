using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using Random = UnityEngine.Random;

/// <summary>
/// The rules of a match: find all keys, power cut, the AI replaces a player, everyone looks for the replaced one, escape.
/// The server decides everything, the clients only read the seats and the phase. Lives on the MatchManager object.
/// </summary>
public class GameRules : NetworkBehaviour
{
    public static GameRules Instance { get; private set; }

    public enum Phase : byte { None, Keys, Hunt, Escape, Escaped, AiWon }

    /// <summary>Active: plays in the house. Hacked: sits in the chamber, the AI walks around as this player.
    /// Hologram: was chosen by mistake. Freed: back in the own body. Escaped: outside.</summary>
    public enum Role : byte { Active, Hacked, Hologram, Freed, Escaped }

    /// <summary>What prisoners can do for the AI.</summary>
    public enum Trick : byte { None, Lights, Noise, Door, Monster, MoveItem, Trap }

    /// <summary>One player of this match. Test players without a computer behind them have ids from FirstBotId.</summary>
    public struct Seat : INetworkSerializable, IEquatable<Seat>
    {
        public ulong id;
        public int chamber;
        public Role role;
        public bool alive;
        public float oxygen;
        public int stamp; // chamber of the suspect, -1 = none
        public Trick task;
        public int taskRoom;
        public float taskUntil; // server time

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref id);
            s.SerializeValue(ref chamber);
            s.SerializeValue(ref role);
            s.SerializeValue(ref alive);
            s.SerializeValue(ref oxygen);
            s.SerializeValue(ref stamp);
            s.SerializeValue(ref task);
            s.SerializeValue(ref taskRoom);
            s.SerializeValue(ref taskUntil);
        }

        public bool Equals(Seat o) => id == o.id && chamber == o.chamber && role == o.role && alive == o.alive && oxygen == o.oxygen &&
                                      stamp == o.stamp && task == o.task && taskRoom == o.taskRoom && taskUntil == o.taskUntil;

        /// <summary>Walks through the house like a normal player. The hacked one does too, that is the AI.</summary>
        public bool LooksActive => role == Role.Hacked || (role == Role.Active && alive);
        public bool IsPrisoner => role == Role.Hacked || role == Role.Hologram;
    }

    public const ulong FirstBotId = 1000;

    [Header("Players")]
    [Tooltip("A real match needs this many. While developing, missing ones are filled up with test players.")]
    public int minPlayers = 4;
    [SerializeField] private Bot botPrefab;
    [SerializeField] private NavMeshData navMesh;

    [Header("Voting (seconds)")]
    [SerializeField] private float firstVoteAfter = 30f;
    [SerializeField] private float pauseAfterMistake = 60f;
    [SerializeField] private float pauseAfterTie = 300f;
    [Tooltip("Health everyone loses from the second tie on.")]
    [SerializeField] private float tieDamage = 20f;

    [Header("Prisoners")]
    [SerializeField] private float taskSeconds = 60f;
    [SerializeField] private float minTaskPause = 10f;
    [SerializeField] private float maxTaskPause = 22f;
    [SerializeField] private float trickCooldown = 5f;
    [Tooltip("Oxygen lost for a missed task, more every time.")]
    [SerializeField] private float missedTaskCost = 15f;
    [Tooltip("Oxygen lost for helping the others, more every time.")]
    [SerializeField] private float helpCost = 25f;
    [Tooltip("After resisting, oxygen also drops all the time: this much per second and per incident.")]
    [SerializeField] private float leakPerIncident = 0.2f;

    [Header("Dangers")]
    [SerializeField] private float monsterDamage = 20f;
    [SerializeField] [Range(0f, 1f)] private float monsterStealsKey = 0.35f;
    [SerializeField] private float trapDamage = 15f;
    [SerializeField] private int hauntedRooms = 3;
    [SerializeField] private float hauntedDamagePerSecond = 1.5f;

    [Header("Escape (seconds)")]
    [Tooltip("The exit opens when all survivors are in the hall, or this long after the first one.")]
    [SerializeField] private float exitWait = 90f;
    [SerializeField] private float lastChance = 60f;
    [SerializeField] private float resultSeconds = 18f;

    private readonly NetworkVariable<Phase> phase = new NetworkVariable<Phase>(Phase.None);
    private readonly NetworkVariable<float> voteOpensAt = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<int> chosenChamber = new NetworkVariable<int>(-1);
    private readonly NetworkVariable<uint> elevators = new NetworkVariable<uint>(0); // two bits per chamber
    private readonly NetworkVariable<bool> exitOpen = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<float> exitOpensAt = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<ulong> hackedId = new NetworkVariable<ulong>(ulong.MaxValue);
    private NetworkList<Seat> seats;

    // Server only
    private readonly Dictionary<ulong, Bot> bots = new Dictionary<ulong, Bot>();
    private readonly Dictionary<ulong, Habits> habits = new Dictionary<ulong, Habits>();
    private readonly Dictionary<ulong, int> incidents = new Dictionary<ulong, int>();
    private readonly Dictionary<ulong, float> nextTask = new Dictionary<ulong, float>();
    private readonly Dictionary<ulong, float> nextTrick = new Dictionary<ulong, float>();
    private readonly Dictionary<ulong, float> botVotes = new Dictionary<ulong, float>();
    private readonly List<Vector3> traps = new List<Vector3>();
    private readonly List<int> haunted = new List<int>();
    private int mistakes, ties;
    private bool deciding;
    private float nextTick, nextRecord, firstEscapeAt;
    private NavMeshDataInstance navMeshInstance;

    /// <summary>What the AI knows about a player: where and how somebody walked, wrote and sounded.</summary>
    public class Habits
    {
        public struct Step { public Vector3 position; public float yaw; public bool crouched; }
        public readonly List<Step> steps = new List<Step>();
        public readonly List<string> messages = new List<string>();
        public readonly List<int> voices = new List<int>();
        public readonly List<int> dances = new List<int>();
    }

    public static bool Developing => Application.isEditor || Debug.isDebugBuild;

    void Awake()
    {
        Instance = this;
        seats = new NetworkList<Seat>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsServer) return;
        if (navMesh != null) navMeshInstance = NavMesh.AddNavMeshData(navMesh);
        NetworkManager.OnClientDisconnectCallback += OnClientLeft;
    }

    public override void OnNetworkDespawn()
    {
        navMeshInstance.Remove();
        if (NetworkManager != null) NetworkManager.OnClientDisconnectCallback -= OnClientLeft;
    }

    // --- Reading (everyone) ---

    public Phase CurrentPhase => phase.Value;
    public float Now => NetworkManager.ServerTime.TimeAsFloat;
    public float VoteOpensIn => Mathf.Max(0f, voteOpensAt.Value - Now);
    public float ExitOpensIn => exitOpensAt.Value <= 0f ? 0f : Mathf.Max(0f, exitOpensAt.Value - Now);
    public bool ExitOpen => exitOpen.Value;
    public bool ExitCounting => exitOpensAt.Value > 0f && !exitOpen.Value;
    public int ChosenChamber => chosenChamber.Value;
    public ulong HackedId => hackedId.Value;
    public int Count => IsSpawned ? seats.Count : 0;
    public Seat Get(int index) => seats[index];

    /// <summary>0 = locked, 1 = open at the top, 2 = moving, 3 = open at the bottom.</summary>
    public int Elevator(int chamber) => (int)(elevators.Value >> (chamber * 2)) & 3;

    public bool TryGet(ulong id, out Seat seat)
    {
        int i = IndexOf(id);
        seat = i >= 0 ? seats[i] : default;
        return i >= 0;
    }

    public bool TryGetChamber(int chamber, out Seat seat)
    {
        for (int i = 0; i < Count; i++)
        {
            if (seats[i].chamber != chamber) continue;
            seat = seats[i];
            return true;
        }
        seat = default;
        return false;
    }

    public bool TryGetLocal(out Seat seat)
    {
        seat = default;
        return IsSpawned && TryGet(NetworkManager.LocalClientId, out seat);
    }

    /// <summary>Can this player use things in the house? Prisoners and the dead cannot.</summary>
    public static bool LocalIsFree => Instance == null || !Instance.TryGetLocal(out Seat me) || (me.alive && !me.IsPrisoner);

    public static string NameOf(ulong id) =>
        LobbyManager.Instance != null && LobbyManager.Instance.TryGet(id, out LobbyManager.Player player) ? player.name.ToString() : "?";

    public int Stamps(int chamber)
    {
        int count = 0;
        for (int i = 0; i < Count; i++) if (seats[i].LooksActive && seats[i].stamp == chamber) count++;
        return count;
    }

    public int Voters
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Count; i++) if (seats[i].LooksActive) count++;
            return count;
        }
    }

    public int StampsNeeded => Voters / 2 + 1;

    private int IndexOf(ulong id)
    {
        for (int i = 0; i < Count; i++) if (seats[i].id == id) return i;
        return -1;
    }

    // --- Start and end (server) ---

    /// <summary>Gives everyone a chamber. Returns the ids of all players of this match.</summary>
    public List<ulong> Setup(Transform[] chamberSpawns)
    {
        Clear();
        var ids = new List<ulong>(NetworkManager.ConnectedClientsIds);
        if (Developing)
            for (ulong id = FirstBotId; ids.Count < minPlayers; id++)
            {
                LobbyManager.Instance.AddBot(id);
                ids.Add(id);
            }

        var chambers = new List<int>();
        for (int i = 0; i < chamberSpawns.Length; i++) chambers.Add(i);
        foreach (ulong id in ids)
        {
            int k = Random.Range(0, chambers.Count);
            seats.Add(new Seat { id = id, chamber = chambers[k], role = Role.Active, alive = true, oxygen = 100f, stamp = -1 });
            habits[id] = new Habits();
            if (id >= FirstBotId) SpawnBot(id, chamberSpawns[chambers[k]].position, chamberSpawns[chambers[k]].rotation, false);
            Debug.Log($"[Rules] {NameOf(id)} is in chamber {chambers[k] + 1}");
            chambers.RemoveAt(k);
        }

        ItemSpawner spots = ItemSpawner.Instance;
        while (haunted.Count < Mathf.Min(hauntedRooms, spots.roomNames.Length))
        {
            int room = Random.Range(0, spots.roomNames.Length);
            if (!haunted.Contains(room)) haunted.Add(room);
        }
        phase.Value = Phase.Keys;
        return ids;
    }

    /// <summary>Back to the lobby: nothing of the match is left.</summary>
    public void Clear()
    {
        StopAllCoroutines();
        foreach (Bot bot in bots.Values) if (bot != null && bot.IsSpawned) bot.NetworkObject.Despawn(true);
        bots.Clear();
        habits.Clear();
        incidents.Clear();
        nextTask.Clear();
        nextTrick.Clear();
        botVotes.Clear();
        traps.Clear();
        haunted.Clear();
        mistakes = ties = 0;
        deciding = false;
        firstEscapeAt = 0f;
        seats.Clear();
        phase.Value = Phase.None;
        voteOpensAt.Value = 0f;
        chosenChamber.Value = -1;
        elevators.Value = 0;
        exitOpen.Value = false;
        exitOpensAt.Value = 0f;
        hackedId.Value = ulong.MaxValue;
        LobbyManager.Instance.RemoveBots();
    }

    private Bot SpawnBot(ulong id, Vector3 position, Quaternion rotation, bool impostor)
    {
        Bot bot = Instantiate(botPrefab, position, rotation);
        bot.Prepare(id, impostor);
        bot.NetworkObject.Spawn(true);
        bots[id] = bot;
        return bot;
    }

    private void OnClientLeft(ulong id)
    {
        int i = IndexOf(id);
        if (i < 0) return;
        Seat seat = seats[i];
        seat.alive = false;
        seats[i] = seat;
        CheckAiWins();
        MatchManager.Instance.CheckPowerCut();
    }

    /// <summary>The body the others see: for the hacked one that is the AI.</summary>
    public Transform BodyOf(ulong id)
    {
        if (bots.TryGetValue(id, out Bot bot) && bot != null) return bot.transform;
        return PlayerOf(id);
    }

    private Transform PlayerOf(ulong id) =>
        NetworkManager.ConnectedClients.TryGetValue(id, out NetworkClient client) && client.PlayerObject != null ? client.PlayerObject.transform : null;

    public Habits HabitsOf(ulong id) => habits.TryGetValue(id, out Habits h) ? h : new Habits();
    public Vector3 ChamberSpawn(int chamber) => MatchManager.Instance.ChamberSpawns[chamber].position;
    private Quaternion ChamberRotation(int chamber) => MatchManager.Instance.ChamberSpawns[chamber].rotation;
    private static bool IsBot(ulong id) => id >= FirstBotId;

    // --- The hack ---

    /// <summary>It just got dark for the first time.</summary>
    public void BeginHunt()
    {
        if (!IsServer || phase.Value != Phase.Keys) return;
        var candidates = new List<int>();
        for (int i = 0; i < seats.Count; i++) if (seats[i].alive) candidates.Add(i);
        if (candidates.Count == 0) return;

        int pick = candidates[Random.Range(0, candidates.Count)];
        Role? wanted = testRole;
        testRole = null;
        if (wanted.HasValue)
        {
            // Testing alone: be the hacked one, or surely not
            foreach (int c in candidates) if (IsBot(seats[c].id) != (wanted.Value == Role.Hacked)) { pick = c; break; }
        }

        Seat seat = seats[pick];
        seat.role = Role.Hacked;
        seats[pick] = seat;
        hackedId.Value = seat.id;
        phase.Value = Phase.Hunt;
        voteOpensAt.Value = Now + firstVoteAfter;
        Debug.Log($"[Rules] the AI is now {NameOf(seat.id)}");

        if (IsBot(seat.id))
        {
            bots[seat.id].BecomeImpostor();
        }
        else
        {
            Transform player = PlayerOf(seat.id);
            Bot bot = SpawnBot(seat.id, player.position, player.rotation, true);
            bot.CopyFrom(player);
            MatchManager.Instance.MovePlayer(seat.id, ChamberSpawn(seat.chamber), ChamberRotation(seat.chamber));
            nextTask[seat.id] = Now + 15f;
            Tell(seat.id, "you have been hacked! the ai walks around as you... go to your screens", 9f);
        }
        TellActive("the lights are out... one of you is not human anymore. find out who!", 9f);

        int me = IndexOf(NetworkManager.LocalClientId);
        if (wanted != Role.Hologram || me < 0) return;
        Seat own = seats[me];
        own.role = Role.Hologram;
        seats[me] = own;
        mistakes = 1;
        Tell(own.id, "they chose you. your body is trapped, you are only a hologram now...", 9f);
    }

    private Role? testRole;
    /// <summary>For testing: choose who gets hacked next.</summary>
    public void TestHack(bool me) => testRole = me ? Role.Hacked : Role.Active;

    /// <summary>For testing: everyone is alive and free again, with the next darkness the host gets this role.</summary>
    public bool PrepareTest(Role role)
    {
        if (!IsServer || phase.Value == Phase.None || phase.Value >= Phase.Escaped) return false;
        StopAllCoroutines();
        incidents.Clear();
        nextTask.Clear();
        nextTrick.Clear();
        botVotes.Clear();
        traps.Clear();
        mistakes = ties = 0;
        deciding = false;
        firstEscapeAt = 0f;
        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            if (IsBot(seat.id))
            {
                bots[seat.id].StartOver();
            }
            else
            {
                if (bots.TryGetValue(seat.id, out Bot impostor) && impostor != null) impostor.NetworkObject.Despawn(true);
                bots.Remove(seat.id);
                PlayerOf(seat.id).GetComponent<PlayerStats>().ResetHealth();
            }
            seats[i] = new Seat { id = seat.id, chamber = seat.chamber, role = Role.Active, alive = true, oxygen = 100f, stamp = -1 };
        }
        for (int c = 0; c < House.Chambers; c++) DoorManager.Instance.SetChamber(c, false);
        chosenChamber.Value = -1;
        elevators.Value = 0;
        exitOpen.Value = false;
        exitOpensAt.Value = 0f;
        hackedId.Value = ulong.MaxValue;
        phase.Value = Phase.Keys;
        testRole = role;
        return true;
    }

    // --- Every frame (server) ---

    void Update()
    {
        if (!IsSpawned || !IsServer || phase.Value == Phase.None) return;

        if (phase.Value == Phase.Keys && MatchManager.Instance.IsDark) BeginHunt();

        if (Time.time >= nextRecord)
        {
            nextRecord = Time.time + 0.2f;
            Record();
        }
        if (Time.time >= nextTick)
        {
            nextTick = Time.time + 0.5f;
            Tick(0.5f);
        }
    }

    private void Record()
    {
        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            if (seat.role != Role.Active || !seat.alive || IsBot(seat.id)) continue;
            Transform player = PlayerOf(seat.id);
            if (player == null) continue;
            habits[seat.id].steps.Add(new Habits.Step { position = player.position, yaw = player.eulerAngles.y, crouched = player.GetComponent<PlayerCharacter>().IsCrouching });
        }
    }

    private void Tick(float seconds)
    {
        if (phase.Value >= Phase.Escaped) return;

        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            if (!seat.alive || IsBot(seat.id)) continue;
            Transform player = PlayerOf(seat.id);
            if (player == null) continue;

            if (player.GetComponent<PlayerStats>().IsDead)
            {
                Die(i, "is dead");
                continue;
            }
            if (phase.Value == Phase.Hunt && seat.IsPrisoner) TickPrisoner(i, seconds);
            else if (seat.role == Role.Active) TickDangers(seat, player, seconds);
        }
        if (phase.Value == Phase.Hunt) TickVotes();
        if (phase.Value == Phase.Escape) TickEscape();
    }

    private void Die(int index, string how)
    {
        Seat seat = seats[index];
        seat.alive = false;
        seat.stamp = -1;
        seat.task = Trick.None;
        seats[index] = seat;
        TellAll($"{NameOf(seat.id)} {how}...", 6f);
        if (seat.role == Role.Active) DropKeyClientRpc(Only(seat.id));
        MatchManager.Instance.CheckPowerCut();
        CheckAiWins();
        CheckStamps();
    }

    private void TickDangers(Seat seat, Transform player, float seconds)
    {
        if (phase.Value != Phase.Hunt) return;
        Vector3 feet = player.position + Vector3.down;

        for (int t = traps.Count - 1; t >= 0; t--)
        {
            if (Vector3.Distance(traps[t], feet) > 0.9f) continue;
            EffectClientRpc(Trick.Trap, 0, traps[t]);
            traps.RemoveAt(t);
            player.GetComponent<PlayerStats>().ServerDamage(trapDamage);
            Tell(seat.id, "a trap!", 3f);
        }

        // Ghosts live in a few rooms, more after every mistake
        int room = ItemSpawner.Instance.RoomAt(feet);
        int index = haunted.IndexOf(room);
        if (index < 0 || !MatchManager.Instance.PowerOut) return;
        player.GetComponent<PlayerStats>().ServerDamage(hauntedDamagePerSecond * seconds);
        Tell(seat.id, "this room is haunted... get out!", 1.5f);
    }

    // --- Prisoners ---

    private void TickPrisoner(int index, float seconds)
    {
        Seat seat = seats[index];
        incidents.TryGetValue(seat.id, out int count);
        float oxygen = seat.oxygen - count * leakPerIncident * seconds;

        if (seat.task != Trick.None && Now > seat.taskUntil)
        {
            incidents[seat.id] = count + 1;
            oxygen -= missedTaskCost * (1f + count * 0.5f);
            seat.task = Trick.None;
            nextTask[seat.id] = Now + Random.Range(minTaskPause, maxTaskPause);
            Tell(seat.id, "too slow... the ai takes your air", 5f);
        }
        else if (seat.task == Trick.None)
        {
            if (!nextTask.TryGetValue(seat.id, out float at)) nextTask[seat.id] = at = Now + 8f;
            if (Now > at)
            {
                Trick[] possible = Tricks(seat.role);
                seat.task = possible[Random.Range(0, possible.Length)];
                seat.taskRoom = Random.Range(0, ItemSpawner.Instance.roomNames.Length);
                seat.taskUntil = Now + taskSeconds + (seat.role == Role.Hologram ? 30f : 0f); // holograms have to walk there
            }
        }

        seat.oxygen = Mathf.Max(0f, oxygen);
        if (!seat.Equals(seats[index])) seats[index] = seat;
        if (seat.oxygen > 0f) return;
        PlayerOf(seat.id).GetComponent<PlayerStats>().ServerDamage(1000f);
        Die(index, "ran out of air");
    }

    public static Trick[] Tricks(Role role) => role == Role.Hologram
        ? new[] { Trick.Noise, Trick.Door, Trick.MoveItem, Trick.Trap }
        : new[] { Trick.Lights, Trick.Noise, Trick.Door, Trick.Monster };

    [ServerRpc(RequireOwnership = false)]
    public void TrickServerRpc(Trick trick, int room, ServerRpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        int i = IndexOf(id);
        ItemSpawner spots = ItemSpawner.Instance;
        if (i < 0 || phase.Value != Phase.Hunt || room < 0 || room >= spots.roomNames.Length) return;
        Seat seat = seats[i];
        if (!seat.alive || !seat.IsPrisoner || Array.IndexOf(Tricks(seat.role), trick) < 0) return;
        if (nextTrick.TryGetValue(id, out float ready) && Now < ready) return;
        // A hologram has to be there itself
        if (seat.role == Role.Hologram && spots.RoomAt(PlayerOf(id).position + Vector3.down) != room) return;

        nextTrick[id] = Now + trickCooldown;
        DoTrick(trick, room, seat);

        if (seat.task != trick || seat.taskRoom != room) return;
        seat.task = Trick.None;
        seat.oxygen = Mathf.Min(100f, seat.oxygen + 10f);
        seats[i] = seat;
        nextTask[id] = Now + Random.Range(minTaskPause, maxTaskPause);
        Tell(id, "well done... the ai lets you breathe", 4f);
    }

    private void DoTrick(Trick trick, int room, Seat seat)
    {
        ItemSpawner spots = ItemSpawner.Instance;
        Vector3 place = spots.RandomFloorPoint(room);
        switch (trick)
        {
            case Trick.Lights:
            case Trick.Noise:
                EffectClientRpc(trick, Random.Range(0, 1000), trick == Trick.Lights ? spots.RoomCenter(room) : place);
                break;
            case Trick.Door:
                DoorManager.Instance.ToggleNearest(spots.RoomCenter(room));
                break;
            case Trick.Monster:
                MonsterSpawner.Instance.AppearIn(room);
                break;
            case Trick.MoveItem:
                spots.MoveOneFrom(room);
                EffectClientRpc(Trick.Noise, Random.Range(0, 1000), place);
                break;
            case Trick.Trap:
                traps.Add(PlayerOf(seat.id).position + Vector3.down);
                break;
        }
    }

    /// <summary>A hologram goes back to its chamber, where it can use the screens.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void HomeServerRpc(ServerRpcParams rpc = default)
    {
        if (phase.Value == Phase.Hunt && TryGet(rpc.Receive.SenderClientId, out Seat seat) && seat.alive && seat.role == Role.Hologram)
            MatchManager.Instance.MovePlayer(seat.id, ChamberSpawn(seat.chamber), ChamberRotation(seat.chamber));
    }

    /// <summary>From the screens a hologram appears in any room.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void AppearServerRpc(int room, ServerRpcParams rpc = default)
    {
        if (phase.Value != Phase.Hunt || room < 0 || room >= ItemSpawner.Instance.roomNames.Length) return;
        if (!TryGet(rpc.Receive.SenderClientId, out Seat seat) || !seat.alive || seat.role != Role.Hologram) return;
        Vector3 place = ItemSpawner.Instance.RandomFloorPoint(room), look = ItemSpawner.Instance.RoomCenter(room) - place;
        look.y = 0f;
        MatchManager.Instance.MovePlayer(seat.id, place + Vector3.up * 1.05f, look.sqrMagnitude < 0.1f ? Quaternion.identity : Quaternion.LookRotation(look));
    }

    /// <summary>Secretly helping. The hacked one lets lamp and portrait at the own door blink, so everyone can see who it is.
    /// A hologram makes the body of the AI glitch for a moment. The AI notices every time.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void HelpServerRpc(ServerRpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        int i = IndexOf(id);
        if (i < 0 || phase.Value != Phase.Hunt) return;
        Seat seat = seats[i];
        if (!seat.alive || !seat.IsPrisoner || (nextTrick.TryGetValue(id, out float ready) && Now < ready)) return;

        nextTrick[id] = Now + trickCooldown;
        incidents.TryGetValue(id, out int count);
        incidents[id] = count + 1;
        seat.oxygen = Mathf.Max(0f, seat.oxygen - helpCost * (1f + count * 0.5f));
        seats[i] = seat;
        if (seat.role == Role.Hacked)
        {
            SignClientRpc(id, seat.chamber);
            TellActive("something is blinking at the portraits in the start hallway...", 8f);
        }
        else
        {
            SignClientRpc(hackedId.Value, -1);
            TellActive("a hologram is helping you! watch the others closely, one of them is glitching...", 8f);
        }
        Tell(id, "the ai has noticed that... it takes your air", 5f);
    }

    // --- Dangers in the house ---

    /// <summary>A monster has run into somebody.</summary>
    public void MonsterHit(Transform body)
    {
        PlayerStats stats = body.GetComponent<PlayerStats>();
        if (!IsServer || phase.Value != Phase.Hunt || stats == null) return;
        stats.ServerDamage(monsterDamage);
        if (Random.value < monsterStealsKey) DropKeyClientRpc(Only(stats.OwnerClientId));
    }

    public int Mistakes => mistakes;

    [ClientRpc]
    private void DropKeyClientRpc(ClientRpcParams rpc)
    {
        if (InventoryManager.LocalInstance == null || !InventoryManager.LocalInstance.TryConsume(ItemType.Key)) return;
        RulesUI.Show("your key is gone! it must be somewhere in the house...", 6f);
        KeyLostServerRpc();
    }

    [ServerRpc(RequireOwnership = false)]
    private void KeyLostServerRpc() => ItemSpawner.Instance.SpawnOne(ItemType.Key);

    // --- Voting ---

    [ServerRpc(RequireOwnership = false)]
    public void StampServerRpc(int chamber, ServerRpcParams rpc = default)
    {
        // The hacked player itself has no vote, only the AI in its body
        if (TryGet(rpc.Receive.SenderClientId, out Seat seat) && seat.role == Role.Active) SetStamp(seat.id, chamber);
    }

    /// <summary>One stamp each. The same portrait again takes it back.</summary>
    public void SetStamp(ulong id, int chamber)
    {
        int i = IndexOf(id);
        if (!IsServer || i < 0 || phase.Value != Phase.Hunt || deciding || VoteOpensIn > 0f) return;
        Seat seat = seats[i];
        if (!seat.LooksActive || !TryGetChamber(chamber, out Seat suspect) || !suspect.LooksActive || suspect.id == id) return;

        seat.stamp = seat.stamp == chamber ? -1 : chamber;
        seats[i] = seat;
        Debug.Log($"[Rules] {NameOf(id)} stamps {NameOf(suspect.id)}: {Stamps(chamber)}/{StampsNeeded}");
        CheckStamps();
    }

    private void CheckStamps()
    {
        if (deciding || phase.Value != Phase.Hunt) return;
        int given = 0;
        for (int i = 0; i < seats.Count; i++)
        {
            if (seats[i].LooksActive && seats[i].stamp >= 0) given++;
            if (Stamps(seats[i].chamber) >= StampsNeeded)
            {
                StartCoroutine(Decide(seats[i].chamber));
                return;
            }
        }
        if (given > 0 && given == Voters) Tie();
    }

    private void Tie()
    {
        ties++;
        ClearStamps();
        voteOpensAt.Value = Now + pauseAfterTie;
        TellAll(ties > 1 ? "undecided again... that costs you health" : "undecided... look for more clues and vote again later", 7f);
        if (ties < 2) return;
        for (int i = 0; i < seats.Count; i++)
            if (seats[i].role == Role.Active && seats[i].alive && !IsBot(seats[i].id)) PlayerOf(seats[i].id).GetComponent<PlayerStats>().ServerDamage(tieDamage);
    }

    private void ClearStamps()
    {
        botVotes.Clear();
        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            seat.stamp = -1;
            seats[i] = seat;
        }
    }

    private IEnumerator Decide(int chamber)
    {
        deciding = true;
        TryGetChamber(chamber, out Seat suspect);
        chosenChamber.Value = chamber; // the lamp turns green
        TellAll($"you have chosen {NameOf(suspect.id)}...", 4f);
        yield return new WaitForSeconds(1.5f);
        DoorManager.Instance.SetChamber(chamber, true);
        yield return new WaitForSeconds(4.5f); // time to look: somebody on the chair, or nobody

        TryGetChamber(chamber, out suspect);
        ClearStamps();
        if (suspect.role == Role.Hacked)
        {
            BeginEscape();
        }
        else if (suspect.role == Role.Active)
        {
            mistakes++;
            int i = IndexOf(suspect.id);
            suspect.role = Role.Hologram;
            suspect.oxygen = 100f;
            suspect.stamp = -1;
            seats[i] = suspect;
            int more = Random.Range(0, ItemSpawner.Instance.roomNames.Length);
            if (!haunted.Contains(more)) haunted.Add(more);
            voteOpensAt.Value = Now + pauseAfterMistake;
            TellAll($"wrong! {NameOf(suspect.id)} was human... now the ai has them too", 8f);
            if (!IsBot(suspect.id)) Tell(suspect.id, "they chose you. your body is trapped, you are only a hologram now...", 9f);
            yield return new WaitForSeconds(4f); // now this one sits there too
            DoorManager.Instance.SetChamber(chamber, false);
            chosenChamber.Value = -1;
            CheckAiWins();
        }
        deciding = false;
    }

    private void TickVotes()
    {
        if (deciding || VoteOpensIn > 0f) return;
        // Test players and the AI only follow after a real player has started
        bool started = false;
        for (int i = 0; i < seats.Count; i++) started |= seats[i].stamp >= 0 && !bots.ContainsKey(seats[i].id);
        if (!started) return;

        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            if (!seat.LooksActive || seat.stamp >= 0 || !bots.TryGetValue(seat.id, out Bot bot) || bot == null) continue;
            if (!botVotes.TryGetValue(seat.id, out float at)) botVotes[seat.id] = Now + Random.Range(6f, 16f);
            else if (Now > at)
            {
                botVotes[seat.id] = Now + 45f; // in case it cannot get there
                bot.GoAndStamp(PickSuspect(seat));
            }
        }
    }

    /// <summary>Mostly follow the crowd, like people do. The AI never helps against itself.</summary>
    private int PickSuspect(Seat voter)
    {
        var options = new List<Seat>();
        for (int i = 0; i < seats.Count; i++) if (seats[i].LooksActive && seats[i].id != voter.id) options.Add(seats[i]);
        options.Sort((a, b) => Stamps(b.chamber).CompareTo(Stamps(a.chamber)));
        return options.Count == 0 ? -1 : (Random.value < 0.65f ? options[0] : options[Random.Range(0, options.Count)]).chamber;
    }

    /// <summary>Only one human left among the active players: everyone else belongs to the AI.</summary>
    private void CheckAiWins()
    {
        if (phase.Value != Phase.Hunt && phase.Value != Phase.Escape) return;
        int humans = 0;
        for (int i = 0; i < seats.Count; i++)
            if (seats[i].alive && (seats[i].role == Role.Active || (phase.Value == Phase.Escape && seats[i].role != Role.Hologram))) humans++;
        if (humans <= (phase.Value == Phase.Hunt ? 1 : 0)) End(Phase.AiWon);
    }

    // --- Escape ---

    private void BeginEscape()
    {
        phase.Value = Phase.Escape;
        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            seat.task = Trick.None;
            if (seat.IsPrisoner)
            {
                bool real = !IsBot(seat.id);
                if (seat.alive)
                {
                    seat.role = Role.Freed;
                    if (real && seat.id != hackedId.Value) MatchManager.Instance.MovePlayer(seat.id, ChamberSpawn(seat.chamber), ChamberRotation(seat.chamber));
                }
                if (real && bots.TryGetValue(seat.id, out Bot impostor))
                {
                    if (impostor != null) impostor.NetworkObject.Despawn(true);
                    bots.Remove(seat.id);
                }
                else if (!real)
                {
                    bots[seat.id].WakeUp(ChamberSpawn(seat.chamber));
                }
            }
            seats[i] = seat;
        }
        // The door of the hacked one closes again, this one is already inside
        if (chosenChamber.Value >= 0) DoorManager.Instance.SetChamber(chosenChamber.Value, false);
        TellAll("you found the hacked one! everyone back to the own chamber, your key opens the elevator", 12f);
        CheckAiWins();
    }

    [ServerRpc(RequireOwnership = false)]
    public void OpenElevatorServerRpc(ServerRpcParams rpc = default)
    {
        if (phase.Value == Phase.Escape && TryGet(rpc.Receive.SenderClientId, out Seat seat) && Elevator(seat.chamber) == 0) SetElevator(seat.chamber, 1);
    }

    [ServerRpc(RequireOwnership = false)]
    public void RideServerRpc(ServerRpcParams rpc = default)
    {
        if (phase.Value == Phase.Escape && TryGet(rpc.Receive.SenderClientId, out Seat seat)) StartCoroutine(Ride(seat.chamber));
    }

    public IEnumerator Ride(int chamber)
    {
        if (Elevator(chamber) != 1) yield break;
        SetElevator(chamber, 2);
        yield return new WaitForSeconds(6f);
        SetElevator(chamber, 3);
    }

    public void SetElevator(int chamber, int state) =>
        elevators.Value = (elevators.Value & ~(3u << (chamber * 2))) | ((uint)state << (chamber * 2));

    private void TickEscape()
    {
        int living = 0, inHall = 0, outside = 0;
        for (int i = 0; i < seats.Count; i++)
        {
            Seat seat = seats[i];
            if (!seat.alive) continue;
            living++;
            if (seat.role == Role.Escaped) { outside++; continue; }
            Transform body = BodyOf(seat.id);
            if (body == null) continue;
            if (House.IsInHall(body.position)) inHall++;
            if (!exitOpen.Value || !House.IsAtGoal(body.position)) continue;

            seat.role = Role.Escaped;
            seats[i] = seat;
            outside++;
            if (firstEscapeAt <= 0f) firstEscapeAt = Now;
            TellAll($"{NameOf(seat.id)} has escaped!", 4f);
        }

        if (!exitOpen.Value && inHall > 0)
        {
            if (exitOpensAt.Value <= 0f) exitOpensAt.Value = Now + exitWait;
            if (inHall >= living || Now > exitOpensAt.Value)
            {
                exitOpen.Value = true;
                TellAll("the exit is open... run!", 6f);
            }
        }
        if (living == 0) End(Phase.AiWon);
        else if (outside > 0 && (outside >= living || Now > firstEscapeAt + lastChance)) End(Phase.Escaped);
    }

    private void End(Phase result)
    {
        if (phase.Value >= Phase.Escaped) return;
        phase.Value = result;
        Debug.Log($"[Rules] end: {result}");
        MatchManager.Instance.EndMatch(resultSeconds);
    }

    // --- Messages and effects ---

    private ClientRpcParams Only(ulong id) => new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { id } } };

    private void Tell(ulong id, string text, float seconds)
    {
        if (!IsBot(id)) TellClientRpc(text, seconds, Only(id));
    }

    private void TellAll(string text, float seconds)
    {
        Debug.Log("[Rules] " + text);
        TellClientRpc(text, seconds);
    }

    private void TellActive(string text, float seconds)
    {
        for (int i = 0; i < seats.Count; i++) if (seats[i].role == Role.Active) Tell(seats[i].id, text, seconds);
    }

    [ClientRpc]
    private void TellClientRpc(string text, float seconds, ClientRpcParams rpc = default) => RulesUI.Show(text, seconds);

    [ClientRpc]
    private void EffectClientRpc(Trick trick, int seed, Vector3 place)
    {
        if (House.Instance != null) House.Instance.PlayEffect(trick, seed, place);
    }

    [ClientRpc]
    private void SignClientRpc(ulong id, int chamber)
    {
        if (chamber >= 0) House.Instance.Blink(chamber);
        else foreach (PlayerCharacter body in FindObjectsByType<PlayerCharacter>(FindObjectsSortMode.None)) if (body.Identity == id) body.Flare();
    }
}
