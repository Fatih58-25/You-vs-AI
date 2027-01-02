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
    public enum Trick : byte { None, Lights, Noise, Door, Monster }
    public const ulong Nobody = ulong.MaxValue;

    /// <summary>One player of this match. Test players without a computer behind them have ids from FirstBotId.</summary>
    public struct Seat : INetworkSerializable, IEquatable<Seat>
    {
        public ulong id;
        public int chamber;
        public Role role;
        public bool alive;
        public float gas; // in the own chamber, deadly at 100
        public int stamp; // chamber of the suspect, -1 = none
        public Trick task;
        public ulong taskTarget; // the player this is about, or Nobody
        public float taskUntil; // server time
        public float visibleUntil; // holograms only show themselves for moments

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref id);
            s.SerializeValue(ref chamber);
            s.SerializeValue(ref role);
            s.SerializeValue(ref alive);
            s.SerializeValue(ref gas);
            s.SerializeValue(ref stamp);
            s.SerializeValue(ref task);
            s.SerializeValue(ref taskTarget);
            s.SerializeValue(ref taskUntil);
            s.SerializeValue(ref visibleUntil);
        }

        public bool Equals(Seat o) => id == o.id && chamber == o.chamber && role == o.role && alive == o.alive && gas == o.gas &&
                                      stamp == o.stamp && task == o.task && taskTarget == o.taskTarget && taskUntil == o.taskUntil && visibleUntil == o.visibleUntil;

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
    [Tooltip("Then the portrait with the most stamps is chosen. No stamps or a tie: undecided.")]
    [SerializeField] private float voteTime = 150f;
    [SerializeField] private float pauseAfterMistake = 60f;
    [SerializeField] private float pauseAfterDraw = 120f;
    [Tooltip("Health everyone loses from the second tie on.")]
    [SerializeField] private float tieDamage = 20f;

    [Header("Prisoners")]
    [SerializeField] private float taskSeconds = 60f;
    [SerializeField] private float minTaskPause = 10f;
    [SerializeField] private float maxTaskPause = 22f;
    [SerializeField] private float trickCooldown = 5f;
    [Tooltip("Gas for a missed task, more every time. 100 is deadly.")]
    [SerializeField] private float missedTaskGas = 20f;
    [Tooltip("The canister always leaks a little, per second. More after every missed task.")]
    [SerializeField] private float leak = 0.04f;
    [SerializeField] private float leakPerIncident = 0.12f;
    [Tooltip("Gas that goes away when the AI got what it wanted.")]
    [SerializeField] private float obeyedGas = 15f;
    [Tooltip("How close somebody has to be to get scared or to meet the monster, in metres.")]
    [SerializeField] private float reach = 8f;

    [Header("Dangers")]
    [SerializeField] private float monsterDamage = 20f;
    [SerializeField] [Range(0f, 1f)] private float monsterStealsKey = 0.35f;
    [SerializeField] private int hauntedRooms = 3;
    [SerializeField] private float hauntedDamagePerSecond = 1.5f;

    [Header("Escape (seconds)")]
    [Tooltip("The exit opens when all survivors are in the hall, or this long after the first one.")]
    [SerializeField] private float exitWait = 90f;
    [SerializeField] private float lastChance = 60f;
    [Tooltip("After this time everyone is back in the lobby, even if somebody did not press continue.")]
    [SerializeField] private float resultSeconds = 60f;

    private readonly NetworkVariable<Phase> phase = new NetworkVariable<Phase>(Phase.None);
    private readonly NetworkVariable<float> voteOpensAt = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<float> voteClosesAt = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<int> continued = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> chosenChamber = new NetworkVariable<int>(-1);
    private readonly NetworkVariable<uint> elevators = new NetworkVariable<uint>(0); // two bits per chamber
    private readonly NetworkVariable<bool> exitOpen = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<float> exitOpensAt = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<ulong> hackedId = new NetworkVariable<ulong>(ulong.MaxValue);
    private NetworkList<Seat> seats;

    // Server only
    private readonly Dictionary<ulong, Bot> bots = new Dictionary<ulong, Bot>();
    private readonly Dictionary<ulong, PlayerProfile> habits = new Dictionary<ulong, PlayerProfile>(); // kept for the next rounds
    /// <summary>Server only: who is where and with whom, what happened, what was written.</summary>
    public readonly Crowd Crowd = new Crowd();
    private readonly HashSet<ulong> wantLobby = new HashSet<ulong>();
    private readonly Dictionary<ulong, int> incidents = new Dictionary<ulong, int>();
    private readonly Dictionary<ulong, float> nextTask = new Dictionary<ulong, float>();
    private readonly Dictionary<ulong, float> nextTrick = new Dictionary<ulong, float>();
    private readonly List<int> haunted = new List<int>();
    private int mistakes, ties;
    private bool deciding;
    private bool wasDark;
    private float nextTick, nextRecord, nextCrowd, firstEscapeAt, resultUntil;
    private NavMeshDataInstance navMeshInstance;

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
    /// <summary>Seconds left for the running vote, 0 if there is none.</summary>
    public float VoteClosesIn => voteClosesAt.Value <= 0f ? 0f : Mathf.Max(0f, voteClosesAt.Value - Now);
    /// <summary>How many already want to go back to the lobby after the match.</summary>
    public int Continued => continued.Value;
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

    /// <summary>Is this the player whose place the AI has taken, a hologram or dead? They have no hands in the house any more.</summary>
    public bool IsLocked(ulong id) => TryGet(id, out Seat seat) && CurrentPhase < Phase.Escaped && (!seat.alive || seat.IsPrisoner);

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
        // Lobide elle eklenen botları Clear öncesi sakla
        var lobbyBotIds = new List<ulong>();
        if (LobbyManager.Instance != null)
        {
            for (int i = 0; i < LobbyManager.Instance.Count; i++)
            {
                ulong id = LobbyManager.Instance.Get(i).clientId;
                if (IsBot(id)) lobbyBotIds.Add(id);
            }
        }

        ClearInternal(true);
        var ids = new List<ulong>(NetworkManager.ConnectedClientsIds);
        foreach (ulong botId in lobbyBotIds)
            if (!ids.Contains(botId) && ids.Count < chamberSpawns.Length) ids.Add(botId);

        if (Developing)
        {
            while (ids.Count < Mathf.Min(minPlayers, chamberSpawns.Length))
            {
                if (!LobbyManager.Instance.TryAddBot(true, out ulong id, out _)) break;
                ids.Add(id);
            }
        }

        var chambers = new List<int>();
        for (int i = 0; i < chamberSpawns.Length; i++) chambers.Add(i);
        foreach (ulong id in ids)
        {
            if (chambers.Count == 0) break;
            int k = Random.Range(0, chambers.Count);
            seats.Add(new Seat { id = id, chamber = chambers[k], role = Role.Active, alive = true, taskTarget = Nobody, stamp = -1 });
            if (!habits.ContainsKey(id) || IsBot(id)) habits[id] = new PlayerProfile();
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
        Crowd.Clear();
        wasDark = false;
        if (TeamTasks.Instance != null) TeamTasks.Instance.Begin();
        return ids;
    }

    /// <summary>Back to the lobby: nothing of the match is left.</summary>
    public void Clear() => ClearInternal(false);

    private void ClearInternal(bool keepLobbyBots)
    {
        StopAllCoroutines();
        foreach (Bot bot in bots.Values) if (bot != null && bot.IsSpawned) bot.NetworkObject.Despawn(true);
        bots.Clear();
        // Whoever is still here plays again, the AI goes on learning
        foreach (ulong id in new List<ulong>(habits.Keys)) if (!NetworkManager.ConnectedClients.ContainsKey(id)) habits.Remove(id);
        Crowd.Clear();
        if (TeamTasks.Instance != null) TeamTasks.Instance.Skip();
        incidents.Clear();
        nextTask.Clear();
        nextTrick.Clear();
        haunted.Clear();
        wantLobby.Clear();
        continued.Value = 0;
        voteClosesAt.Value = 0f;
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
        if (!keepLobbyBots && LobbyManager.Instance != null) LobbyManager.Instance.RemoveAutoBots();
    }

    /// <summary>Server only: despawns a bot kicked during a match.</summary>
    public void HandleBotKicked(ulong id)
    {
        if (!IsServer || !IsBot(id)) return;
        if (bots.TryGetValue(id, out Bot bot))
        {
            if (bot != null && bot.IsSpawned) bot.NetworkObject.Despawn(true);
            bots.Remove(id);
        }

        int i = IndexOf(id);
        if (i < 0) return;
        Seat seat = seats[i];
        seat.alive = false;
        seat.stamp = -1;
        seat.task = Trick.None;
        seats[i] = seat;
        if (phase.Value != Phase.None)
        {
            CheckAiWins();
            CheckStamps();
            MatchManager.Instance.CheckPowerCut();
        }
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

    public PlayerProfile HabitsOf(ulong id)
    {
        if (!habits.TryGetValue(id, out PlayerProfile h)) habits[id] = h = new PlayerProfile();
        return h;
    }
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
        SendHome(own);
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
        Crowd.Clear();
        wasDark = false;
        if (TeamTasks.Instance != null) TeamTasks.Instance.Skip();
        voteClosesAt.Value = 0f;
        mistakes = ties = 0;
        deciding = false;
        firstEscapeAt = 0f;
        ClearCorpsesClientRpc();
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
            seats[i] = new Seat { id = seat.id, chamber = seat.chamber, role = Role.Active, alive = true, taskTarget = Nobody, stamp = -1 };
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

        if (phase.Value >= Phase.Escaped)
        {
            // Everyone has read the result, or somebody fell asleep
            if (resultUntil > 0f && (Time.time > resultUntil || wantLobby.Count >= NetworkManager.ConnectedClientsIds.Count))
            {
                resultUntil = 0f;
                MatchManager.Instance.ReturnAllToLobby();
            }
            return;
        }

        if (phase.Value == Phase.Keys && MatchManager.Instance.IsDark) BeginHunt();

        if (Time.time >= nextCrowd)
        {
            nextCrowd = Time.time + 0.3f;
            Crowd.Update(Walking());
            Crowd.Learn();
            NoticeLight();
        }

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
            PlayerCharacter look = player.GetComponent<PlayerCharacter>();
            habits[seat.id].Watch(player.position, player.eulerAngles.y, look.IsCrouching, look.IsJumping, NearestDistance(seat.id, player, out bool canJoin), canJoin, ItemSpawner.Instance.RoomAt(player.position + Vector3.down));
        }
    }

    private IEnumerable<(ulong, Transform)> Walking()
    {
        for (int i = 0; i < seats.Count; i++)
        {
            Transform body = seats[i].LooksActive ? BodyOf(seats[i].id) : null;
            if (body != null) yield return (seats[i].id, body);
        }
    }

    /// <summary>Distance to the closest other player. canJoin: this one and somebody else have left their chambers, so being alone is a choice.</summary>
    private float NearestDistance(ulong id, Transform player, out bool canJoin)
    {
        float best = 1000f;
        canJoin = false;
        if (InChamber(player.position)) return best;
        foreach ((ulong other, Transform body) in Walking())
        {
            if (other == id || InChamber(body.position)) continue;
            canJoin = true;
            Vector3 way = body.position - player.position;
            if (Mathf.Abs(way.y) < 1.6f) best = Mathf.Min(best, way.magnitude);
        }
        return best;
    }

    public static bool InChamber(Vector3 position)
    {
        foreach (Transform chamber in MatchManager.Instance.ChamberSpawns)
            if (Mathf.Abs(position.y - chamber.position.y) < 1.5f && Mathf.Abs(position.x - chamber.position.x) < 1.9f && Mathf.Abs(position.z - chamber.position.z) < 1.9f) return true;
        return false;
    }

    private void NoticeLight()
    {
        bool dark = MatchManager.Instance.IsDark;
        if (dark != wasDark)
        {
            wasDark = dark;
            Crowd.Happened(dark ? Happening.LightsOut : Happening.LightsBack, Vector3.zero);
        }
    }

    /// <summary>
    /// Server only: everything that is written comes through here. The message is read once, then the group memory, the profile of the writer,
    /// the tasks and all bots get it. seconds: how long the player typed, negative if the AI wrote it.
    /// </summary>
    public void Wrote(ulong id, string text, float seconds = -1f)
    {
        if (!IsServer) return;
        var names = new List<(ulong, string)>();
        for (int i = 0; i < LobbyManager.Instance.Count; i++) names.Add((LobbyManager.Instance.Get(i).clientId, NameOf(LobbyManager.Instance.Get(i).clientId)));
        Crowd.Person near = Crowd.Nearest(id);
        ChatLine line = ChatReader.Read(id, text, Time.time, names, Crowd.chat, near != null ? near.id : Nobody);
        Crowd.Wrote(line, names, HabitsOf, seconds >= 0f);
        if (seconds >= 0f) HabitsOf(id).Read(line, seconds);
        if (phase.Value == Phase.Keys && TeamTasks.Instance != null) TeamTasks.Instance.Wrote(line);
        foreach (Bot bot in bots.Values) if (bot != null && bot.IsSpawned) bot.Hear(line);
    }

    private void Tick(float seconds)
    {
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
        if (seat.role == Role.Active) Crowd.Happened(Happening.Death, Vector3.zero, seat.id);
        if (seat.role == Role.Active)
        {
            DropKeyClientRpc(Only(seat.id));
            StartCoroutine(LeaveBody(seat));
        }
        else if (seat.role == Role.Hologram) SendHome(seat);
        MatchManager.Instance.CheckPowerCut();
        CheckAiWins();
        CheckStamps();
    }

    /// <summary>The body stays where it fell. The player gets up again in the own chamber, seen by nobody, and can watch the cameras.</summary>
    private IEnumerator LeaveBody(Seat seat)
    {
        yield return new WaitForSeconds(4f);
        Transform player = PlayerOf(seat.id);
        if (player == null || phase.Value == Phase.None) yield break;
        CorpseClientRpc(seat.id, player.position + Vector3.down, player.eulerAngles.y);
        player.GetComponent<PlayerStats>().ResetHealth();
        SendHome(seat);
    }

    private void SendHome(Seat seat) => MatchManager.Instance.MovePlayer(seat.id, ChamberSpawn(seat.chamber), ChamberRotation(seat.chamber));

    /// <summary>Somebody who walks through the house near this place on the floor. The wanted one first, then the closest.</summary>
    private Transform Nearest(Vector3 floor, float distance, ulong except = Nobody, ulong wanted = Nobody)
    {
        Transform best = null;
        for (int i = 0; i < seats.Count; i++)
        {
            if (!seats[i].LooksActive || seats[i].id == except) continue;
            Transform body = BodyOf(seats[i].id);
            if (body == null) continue;
            Vector3 way = body.position + Vector3.down - floor;
            if (Mathf.Abs(way.y) > 1.6f || way.magnitude > distance) continue;
            if (seats[i].id == wanted) return body;
            if (best == null || way.sqrMagnitude < (best.position + Vector3.down - floor).sqrMagnitude) best = body;
        }
        return best;
    }

    private void TickDangers(Seat seat, Transform player, float seconds)
    {
        if (phase.Value != Phase.Hunt) return;
        Vector3 feet = player.position + Vector3.down;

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
        float gas = seat.gas + (leak + count * leakPerIncident) * seconds;

        if (seat.task != Trick.None && Now > seat.taskUntil)
        {
            incidents[seat.id] = count + 1;
            gas += missedTaskGas * (1f + count * 0.5f);
            seat.task = Trick.None;
            nextTask[seat.id] = Now + Random.Range(minTaskPause, maxTaskPause);
            Tell(seat.id, "you did not obey... the ai opens the gas", 5f);
        }
        else if (seat.task == Trick.None)
        {
            if (!nextTask.TryGetValue(seat.id, out float at)) nextTask[seat.id] = at = Now + 8f;
            if (Now > at)
            {
                Trick[] possible = Tricks(seat.role);
                seat.task = possible[Random.Range(0, possible.Length)];
                seat.taskTarget = Nobody;
                if (NeedsSomebody(seat.role, seat.task))
                {
                    seat.taskTarget = RandomVictim();
                    if (seat.taskTarget == Nobody) seat.task = Trick.Door;
                }
                seat.taskUntil = Now + taskSeconds + (seat.role == Role.Hologram ? 30f : 0f); // holograms have to walk there
            }
        }

        seat.gas = Mathf.Min(100f, gas);
        if (!seat.Equals(seats[index])) seats[index] = seat;
        if (seat.gas >= 100f) Die(index, "was gassed by the ai");
    }

    public static Trick[] Tricks(Role role) => role == Role.Hologram
        ? new[] { Trick.Noise, Trick.Door, Trick.Monster }
        : new[] { Trick.Lights, Trick.Noise, Trick.Door, Trick.Monster };

    /// <summary>A monster is only worth something next to a player, and a hologram has to show itself to somebody.</summary>
    private static bool NeedsSomebody(Role role, Trick trick) => trick == Trick.Monster || (trick == Trick.Noise && role == Role.Hologram);

    private ulong RandomVictim()
    {
        var options = new List<ulong>();
        for (int i = 0; i < seats.Count; i++) if (seats[i].role == Role.Active && seats[i].alive && BodyOf(seats[i].id) != null) options.Add(seats[i].id);
        return options.Count == 0 ? Nobody : options[Random.Range(0, options.Count)];
    }

    /// <summary>The hacked player sends monsters into the room on the screen, a hologram to where it is itself. Everything else happens in the whole house.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void TrickServerRpc(Trick trick, int room, ServerRpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        int i = IndexOf(id);
        ItemSpawner spots = ItemSpawner.Instance;
        if (i < 0 || phase.Value != Phase.Hunt) return;
        Seat seat = seats[i];
        if (!seat.alive || !seat.IsPrisoner || Array.IndexOf(Tricks(seat.role), trick) < 0) return;
        if (nextTrick.TryGetValue(id, out float ready) && Now < ready)
        {
            Tell(id, "wait a moment...", 1.5f);
            return;
        }
        Vector3 feet = PlayerOf(id).position + Vector3.down;

        Transform victim = null;
        switch (trick)
        {
            case Trick.Lights:
                EffectClientRpc(trick, 0, Vector3.zero);
                Crowd.Happened(Happening.Flicker, Vector3.zero);
                break;
            case Trick.Noise when seat.role == Role.Hologram:
                ShowHologram(id, true);
                nextTrick[id] = Now + trickCooldown;
                return;
            case Trick.Noise:
                EffectClientRpc(trick, Random.Range(0, 1000), Vector3.zero);
                Crowd.Happened(Happening.Noise, Vector3.zero);
                break;
            case Trick.Door:
                DoorManager.Instance.SlamAll();
                Crowd.Happened(Happening.Doors, Vector3.zero);
                break;
            case Trick.Monster:
                if (seat.role == Role.Hologram) victim = Nearest(feet, reach, Nobody, seat.taskTarget);
                else if (room >= 0 && room < House.Cameras) victim = SomebodyIn(room, seat.taskTarget);
                if (victim == null)
                {
                    Tell(id, "nobody is close enough there... a monster only makes sense near somebody", 4f);
                    return;
                }
                MonsterSpawner.Instance.SendTo(victim.GetComponent<NetworkObject>());
                break;
        }
        nextTrick[id] = Now + trickCooldown;
        CheckTask(i, trick, victim);
    }

    private Transform SomebodyIn(int room, ulong wanted)
    {
        Transform found = null;
        for (int i = 0; i < seats.Count; i++)
        {
            Transform body = seats[i].LooksActive ? BodyOf(seats[i].id) : null;
            if (body == null || House.CameraAt(body.position + Vector3.down) != room) continue;
            if (found == null || seats[i].id == wanted) found = body;
        }
        // Right behind the door is close enough too
        return found != null ? found : Nearest(House.CameraMiddle(room), reach * 0.75f, Nobody, wanted);
    }

    /// <summary>Was that what the AI wanted?</summary>
    private void CheckTask(int index, Trick trick, Transform victim)
    {
        Seat seat = seats[index];
        if (seat.task != trick) return;
        if (seat.taskTarget != Nobody && (victim == null || victim != BodyOf(seat.taskTarget)))
        {
            Tell(seat.id, $"that was not close enough to {NameOf(seat.taskTarget)}", 4f);
            return;
        }
        seat.task = Trick.None;
        seat.gas = Mathf.Max(0f, seat.gas - obeyedGas);
        seats[index] = seat;
        nextTask[seat.id] = Now + Random.Range(minTaskPause, maxTaskPause);
        Tell(seat.id, "well done... the ai lets some gas out", 4f);
    }

    /// <summary>Server only: holograms are invisible, except for the moment in which they make a sound.</summary>
    public void ShowHologram(ulong id, bool scream)
    {
        int i = IndexOf(id);
        if (i < 0 || phase.Value != Phase.Hunt || seats[i].role != Role.Hologram || !seats[i].alive) return;
        Seat seat = seats[i];
        seat.visibleUntil = Now + 4f;
        seats[i] = seat;
        Transform player = PlayerOf(id);
        if (scream) EffectClientRpc(Trick.Noise, -1, player.position);
        Crowd.Happened(Happening.Hologram, player.position + Vector3.down, id);
        if (seat.task == Trick.Noise) CheckTask(i, Trick.Noise, Nearest(player.position + Vector3.down, reach, Nobody, seat.taskTarget));
    }

    /// <summary>A hologram goes back to its chamber, where it can use the screens.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void HomeServerRpc(ServerRpcParams rpc = default)
    {
        if (phase.Value == Phase.Hunt && TryGet(rpc.Receive.SenderClientId, out Seat seat) && seat.role == Role.Hologram) SendHome(seat);
    }

    /// <summary>From the screens a hologram goes to any room.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void AppearServerRpc(int room, ServerRpcParams rpc = default)
    {
        if (phase.Value != Phase.Hunt || room < 0 || room >= House.Cameras) return;
        if (!TryGet(rpc.Receive.SenderClientId, out Seat seat) || !seat.alive || seat.role != Role.Hologram) return;
        Vector3 place = room == House.Hallway ? House.Instance.PortraitFront(Random.Range(0, House.Chambers)) : ItemSpawner.Instance.RandomFloorPoint(room), look = House.CameraMiddle(room) - place;
        look.y = 0f;
        MatchManager.Instance.MovePlayer(seat.id, place + Vector3.up * 1.05f, look.sqrMagnitude < 0.1f ? Quaternion.identity : Quaternion.LookRotation(look));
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
        if (given > 0 && given == Voters) CloseVote();
    }

    private void Tie()
    {
        ties++;
        ClearStamps();
        Crowd.Happened(Happening.VoteDraw, Vector3.zero);
        voteOpensAt.Value = Now + pauseAfterDraw;
        TellAll(ties > 1 ? "undecided again... that costs you health" : "undecided... look for more clues and vote again later", 7f);
        if (ties < 2) return;
        for (int i = 0; i < seats.Count; i++)
            if (seats[i].role == Role.Active && seats[i].alive && !IsBot(seats[i].id)) PlayerOf(seats[i].id).GetComponent<PlayerStats>().ServerDamage(tieDamage);
    }

    private void ClearStamps()
    {
        voteClosesAt.Value = 0f;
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
        voteClosesAt.Value = 0f;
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
            suspect.gas = 0f;
            suspect.stamp = -1;
            seats[i] = suspect;
            int more = Random.Range(0, ItemSpawner.Instance.roomNames.Length);
            if (!haunted.Contains(more)) haunted.Add(more);
            voteOpensAt.Value = Now + pauseAfterMistake;
            Crowd.Happened(Happening.VoteWrong, Vector3.zero, suspect.id);
            TellAll($"wrong! {NameOf(suspect.id)} was human... now the ai has them too", 8f);
            if (!IsBot(suspect.id))
            {
                SendHome(suspect);
                Tell(suspect.id, "they chose you. your body is trapped, you are only a hologram now...", 9f);
            }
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
        if (voteClosesAt.Value <= 0f)
        {
            voteClosesAt.Value = Now + voteTime;
            TellActive("the vote is open... go to the portraits in the start hallway", 7f);
            Crowd.Happened(Happening.VoteOpen, Vector3.zero);
        }
        if (Now >= voteClosesAt.Value)
        {
            CloseVote();
        }
    }

    /// <summary>The time is over: the most stamps decide, even if that is only one.</summary>
    private void CloseVote()
    {
        int best = -1, most = 0;
        bool draw = false;
        for (int i = 0; i < seats.Count; i++)
        {
            int count = Stamps(seats[i].chamber);
            if (count == 0 || count < most) continue;
            draw = count == most;
            (best, most) = (seats[i].chamber, count);
        }
        if (best < 0 || draw) Tie();
        else StartCoroutine(Decide(best));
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
        resultUntil = Time.time + resultSeconds;
    }

    /// <summary>The button on the result screen.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void ContinueServerRpc(ServerRpcParams rpc = default)
    {
        if (phase.Value < Phase.Escaped || !wantLobby.Add(rpc.Receive.SenderClientId)) return;
        continued.Value = wantLobby.Count;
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
    private void CorpseClientRpc(ulong id, Vector3 floor, float yaw) => House.Instance.AddCorpse(id, floor, yaw);

    [ClientRpc]
    private void ClearCorpsesClientRpc() => House.Instance.ClearCorpses();
}
