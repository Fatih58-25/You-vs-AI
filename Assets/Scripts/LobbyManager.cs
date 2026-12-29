using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Who is in the lobby, which character everyone picked and who is ready. Also the chat.
/// The server decides, lives on the MatchManager object.
/// </summary>
public class LobbyManager : NetworkBehaviour
{
    public static LobbyManager Instance { get; private set; }

    public struct Player : INetworkSerializable, IEquatable<Player>
    {
        public ulong clientId;
        public FixedString64Bytes name;
        public int character; // -1 = none yet
        public bool ready;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref clientId);
            serializer.SerializeValue(ref name);
            serializer.SerializeValue(ref character);
            serializer.SerializeValue(ref ready);
        }

        public bool Equals(Player other) =>
            clientId == other.clientId && name.Equals(other.name) && character == other.character && ready == other.ready;
    }

    [Serializable]
    public class Character
    {
        public string name;
        [Tooltip("Picture on the card. Empty = red placeholder square.")]
        public Sprite portrait;
        public GameObject model;
        public bool female;
        [Tooltip("Six sounds for the wheel: hey, laugh, scream, whistle, cough, help.")]
        public AudioClip[] voices = new AudioClip[0];
    }

    public Character[] characters = new Character[0];
    [Min(1)] public int maxPlayers = 8;

    public event Action Changed;
    public event Action<ulong, string> ChatReceived;

    private NetworkList<Player> players;

    void Awake()
    {
        Instance = this;
        players = new NetworkList<Player>();

        // Level1 was started directly in the editor: always begin in the main menu
        if (GameFlow.Instance == null)
        {
            NetworkManager network = FindFirstObjectByType<NetworkManager>();
            if (network != null) Destroy(network.gameObject);
            SceneManager.LoadScene(GameFlow.MenuScene);
        }
    }

    public override void OnNetworkSpawn()
    {
        players.OnListChanged += OnPlayersChanged;
        if (IsServer) NetworkManager.OnClientDisconnectCallback += OnClientLeft;
        if (IsClient) RegisterServerRpc(GameFlow.PlayerName);
    }

    public override void OnNetworkDespawn()
    {
        players.OnListChanged -= OnPlayersChanged;
        if (IsServer && NetworkManager != null) NetworkManager.OnClientDisconnectCallback -= OnClientLeft;
    }

    // --- Reading ---

    public int Count => IsSpawned ? players.Count : 0;
    public Player Get(int index) => players[index];

    public bool TryGet(ulong clientId, out Player player)
    {
        for (int i = 0; i < Count; i++)
        {
            if (players[i].clientId != clientId) continue;
            player = players[i];
            return true;
        }
        player = default;
        return false;
    }

    public bool TryGetLocal(out Player player) => TryGet(NetworkManager.LocalClientId, out player);

    /// <summary>Who picked this character? False if it is still free.</summary>
    public bool TryGetOwner(int character, out Player player)
    {
        for (int i = 0; i < Count; i++)
        {
            if (players[i].character != character) continue;
            player = players[i];
            return true;
        }
        player = default;
        return false;
    }

    // --- Requests from the players ---

    public void SelectCharacter(int character) => SelectServerRpc(character);
    public void SetReady(bool ready) => ReadyServerRpc(ready);

    /// <summary>The AI also learns how long somebody needs for a text.</summary>
    public void SendChat(string message, float typingSeconds = 0f)
    {
        message = message.Trim();
        if (message.Length > 0) ChatServerRpc(message.Length > 120 ? message.Substring(0, 120) : message, typingSeconds);
    }

    [ServerRpc(RequireOwnership = false)]
    private void RegisterServerRpc(string playerName, ServerRpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        if (IndexOf(id) >= 0) return;

        playerName = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName.Trim();
        if (playerName.Length > 14) playerName = playerName.Substring(0, 14);
        // Two players with the same name: Lena, Lena 2
        string unique = playerName;
        for (int n = 2; NameTaken(unique); n++) unique = $"{playerName} {n}";

        players.Add(new Player { clientId = id, name = unique, character = -1, ready = false });
        CheckStart();
    }

    [ServerRpc(RequireOwnership = false)]
    private void SelectServerRpc(int character, ServerRpcParams rpc = default)
    {
        int i = IndexOf(rpc.Receive.SenderClientId);
        if (i < 0 || !InLobby || character < 0 || character >= characters.Length) return;

        Player player = players[i];
        // Ready locks the choice. If two click the same card, the first one gets it.
        if (player.ready || TryGetOwner(character, out _)) return;
        player.character = character;
        players[i] = player;
    }

    [ServerRpc(RequireOwnership = false)]
    private void ReadyServerRpc(bool ready, ServerRpcParams rpc = default)
    {
        int i = IndexOf(rpc.Receive.SenderClientId);
        if (i < 0 || !InLobby || (ready && players[i].character < 0)) return;

        Player player = players[i];
        player.ready = ready;
        players[i] = player;
        CheckStart();
    }

    [ServerRpc(RequireOwnership = false)]
    private void ChatServerRpc(string message, float typingSeconds, ServerRpcParams rpc = default)
    {
        if (message.Length > 120) return;
        ulong id = rpc.Receive.SenderClientId;
        GameRules rules = GameRules.Instance;
        if (rules != null && rules.CurrentPhase >= GameRules.Phase.Hunt && rules.TryGet(id, out _))
        {
            // Prisoners and the dead cannot reach the others any more
            if (rules.IsLocked(id) || rules.CurrentPhase >= GameRules.Phase.Escaped) return;
        }
        if (rules != null && rules.CurrentPhase != GameRules.Phase.None) rules.HabitsOf(id).Read(message, typingSeconds);
        ChatClientRpc(id, message);
        MatchManager.Instance.ReportChatMessage();
    }

    [ClientRpc]
    private void ChatClientRpc(ulong clientId, string message) => ChatReceived?.Invoke(clientId, message);

    /// <summary>Server only: the AI writes in the name of a player.</summary>
    public void ChatAs(ulong id, string message)
    {
        if (IsServer) ChatClientRpc(id, message);
    }

    // --- Test players (server) ---

    private static readonly string[] BotNames = { "Jan", "Viktoria", "Fatih", "Mila", "Tom", "Nora", "Ben", "Ida" };

    public void AddBot(ulong id)
    {
        int character = 0;
        while (TryGetOwner(character, out _)) character++;
        string name = BotNames[(int)(id % (ulong)BotNames.Length)];
        players.Add(new Player { clientId = id, name = NameTaken(name) ? name + " 2" : name, character = character, ready = true });
    }

    public void RemoveBots()
    {
        for (int i = players.Count - 1; i >= 0; i--) if (players[i].clientId >= GameRules.FirstBotId) players.RemoveAt(i);
    }

    // --- Server ---

    private static bool InLobby =>
        MatchManager.Instance.CurrentState == MatchManager.MatchState.Lobby ||
        MatchManager.Instance.CurrentState == MatchManager.MatchState.Countdown;

    private int IndexOf(ulong clientId)
    {
        for (int i = 0; i < players.Count; i++)
            if (players[i].clientId == clientId) return i;
        return -1;
    }

    private bool NameTaken(string playerName)
    {
        for (int i = 0; i < players.Count; i++)
            if (players[i].name.ToString() == playerName) return true;
        return false;
    }

    private void OnClientLeft(ulong clientId)
    {
        int i = IndexOf(clientId);
        if (i >= 0) players.RemoveAt(i);
        CheckStart();
    }

    /// <summary>Everyone ready starts the countdown, anyone taking it back stops it.</summary>
    private void CheckStart()
    {
        if (!IsServer || !InLobby) return;

        bool allReady = players.Count > 0;
        for (int i = 0; i < players.Count; i++) allReady &= players[i].ready;

        if (allReady) MatchManager.Instance.StartMatchCountdown();
        else MatchManager.Instance.CancelCountdown();
    }

    /// <summary>Server only: after a match everyone keeps the character but has to press ready again.</summary>
    public void ClearReady()
    {
        if (!IsServer) return;
        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            player.ready = false;
            players[i] = player;
        }
    }

    private void OnPlayersChanged(NetworkListEvent<Player> change) => Changed?.Invoke();
}
