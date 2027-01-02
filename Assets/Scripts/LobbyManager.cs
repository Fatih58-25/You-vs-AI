using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Who is in the lobby, which character everyone picked and who is ready. Also the chat and room commands.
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
    public event Action<string> SystemMessageReceived;

    private NetworkList<Player> players;

    // Server only
    private readonly HashSet<ulong> admins = new HashSet<ulong>();
    private readonly HashSet<ulong> autoBotIds = new HashSet<ulong>();
    private ulong nextBotId = GameRules.FirstBotId;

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
        string unique = UniqueName(playerName);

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
        message = message.Trim();
        if (message.Length == 0 || message.Length > 120) return;
        ulong id = rpc.Receive.SenderClientId;

        if (message.StartsWith("/"))
        {
            HandleCommand(id, message);
            return;
        }

        GameRules rules = GameRules.Instance;
        if (rules != null && rules.CurrentPhase >= GameRules.Phase.Hunt && rules.TryGet(id, out _))
        {
            // Prisoners and the dead cannot reach the others any more
            if (rules.IsLocked(id) || rules.CurrentPhase >= GameRules.Phase.Escaped) return;
        }
        ChatClientRpc(id, message);
        if (rules != null) rules.Wrote(id, message, Mathf.Max(0f, typingSeconds));
        MatchManager.Instance.ReportChatMessage();
    }

    [ClientRpc]
    private void ChatClientRpc(ulong clientId, string message) => ChatReceived?.Invoke(clientId, message);

    [ClientRpc]
    private void SystemChatClientRpc(string message, ClientRpcParams rpc = default) => SystemMessageReceived?.Invoke(message);

    [ClientRpc]
    private void KickedClientRpc(string reason, ClientRpcParams rpc = default)
    {
        if (GameFlow.Instance != null) GameFlow.Instance.LeaveToMenu(reason);
    }

    /// <summary>Server only: the AI writes in the name of a player.</summary>
    public void ChatAs(ulong id, string message)
    {
        if (!IsServer) return;
        ChatClientRpc(id, message);
        GameRules.Instance.Wrote(id, message);
    }

    // --- Chat commands (server) ---

    private void BroadcastSystem(string message) => SystemChatClientRpc(message);

    private void TellSystem(ulong targetId, string message)
    {
        SystemChatClientRpc(message, new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { targetId } }
        });
    }

    private void HandleCommand(ulong senderId, string raw)
    {
        bool isHost = senderId == NetworkManager.ServerClientId;
        bool isAdmin = isHost || admins.Contains(senderId);

        string[] split = raw.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
        string cmd = split[0].ToLowerInvariant();
        string arg = split.Length > 1 ? split[1].Trim() : string.Empty;

        switch (cmd)
        {
            case "/help":
                if (isHost)
                    TellSystem(senderId, "Commands: /add bot [n], /clearbots, /kick <name>, /admin <name>, /unadmin <name>, /admins, /list, /start, /cancel, /lobby");
                else if (isAdmin)
                    TellSystem(senderId, "Commands: /add bot [n], /clearbots, /kick <name>, /admins, /list, /start, /cancel, /lobby");
                else
                    TellSystem(senderId, "Commands: /help, /list, /admins");
                return;

            case "/list":
            case "/players":
                var entries = new List<string>();
                for (int i = 0; i < players.Count; i++)
                {
                    Player p = players[i];
                    string tag = p.clientId == NetworkManager.ServerClientId ? " [HOST]"
                        : admins.Contains(p.clientId) ? " [ADMIN]"
                        : p.clientId >= GameRules.FirstBotId ? " [BOT]"
                        : string.Empty;
                    entries.Add($"{p.name}{tag}");
                }
                TellSystem(senderId, $"Players ({players.Count}/{MaxRoomPlayers()}): {string.Join(", ", entries)}");
                return;

            case "/admins":
                var adminNames = new List<string>();
                for (int i = 0; i < players.Count; i++)
                {
                    Player p = players[i];
                    if (p.clientId == NetworkManager.ServerClientId) adminNames.Add($"{p.name} [HOST]");
                    else if (admins.Contains(p.clientId)) adminNames.Add(p.name.ToString());
                }
                TellSystem(senderId, adminNames.Count > 0 ? $"Admins: {string.Join(", ", adminNames)}" : "No admins.");
                return;

            case "/add":
            case "/addbot":
                if (!isAdmin) { TellSystem(senderId, "No permission."); return; }
                if (!InLobby) { TellSystem(senderId, "Bots can only be added in the lobby."); return; }
                HandleAddBot(senderId, cmd == "/addbot" ? $"bot {arg}" : arg);
                return;

            case "/clearbots":
                if (!isAdmin) { TellSystem(senderId, "No permission."); return; }
                if (!InLobby) { TellSystem(senderId, "Bots can only be cleared in the lobby."); return; }
                int removed = RemoveAllBotsInternal();
                if (removed == 0) TellSystem(senderId, "No bots in the lobby.");
                else
                {
                    BroadcastSystem($"Removed {removed} bot(s).");
                    CheckStart();
                }
                return;

            case "/kick":
                if (!isAdmin) { TellSystem(senderId, "No permission."); return; }
                HandleKick(senderId, isHost, arg);
                return;

            case "/admin":
                if (!isHost) { TellSystem(senderId, "Only the host can grant admin."); return; }
                HandleSetAdmin(senderId, arg, true);
                return;

            case "/unadmin":
                if (!isHost) { TellSystem(senderId, "Only the host can remove admin."); return; }
                HandleSetAdmin(senderId, arg, false);
                return;

            case "/start":
                if (!isAdmin) { TellSystem(senderId, "No permission."); return; }
                if (MatchManager.Instance == null || MatchManager.Instance.CurrentState != MatchManager.MatchState.Lobby)
                {
                    TellSystem(senderId, "Can only start from the lobby.");
                    return;
                }
                for (int i = 0; i < players.Count; i++)
                {
                    if (players[i].character < 0)
                    {
                        TellSystem(senderId, "Everyone must choose a character first.");
                        return;
                    }
                }
                int needed = MatchManager.Instance.MinPlayersRequired;
                if (players.Count < needed)
                {
                    TellSystem(senderId, $"Need at least {needed} players (use /add bot).");
                    return;
                }
                MatchManager.Instance.StartMatchCountdown();
                BroadcastSystem("Countdown started.");
                return;

            case "/cancel":
                if (!isAdmin) { TellSystem(senderId, "No permission."); return; }
                if (MatchManager.Instance == null || MatchManager.Instance.CurrentState != MatchManager.MatchState.Countdown)
                {
                    TellSystem(senderId, "No countdown running.");
                    return;
                }
                MatchManager.Instance.CancelCountdown();
                BroadcastSystem("Countdown cancelled.");
                return;

            case "/lobby":
                if (!isAdmin) { TellSystem(senderId, "No permission."); return; }
                if (MatchManager.Instance == null || MatchManager.Instance.CurrentState != MatchManager.MatchState.Playing)
                {
                    TellSystem(senderId, "Already in the lobby.");
                    return;
                }
                BroadcastSystem("Returning everyone to the lobby...");
                MatchManager.Instance.ReturnAllToLobby();
                return;

            default:
                TellSystem(senderId, $"Unknown command '{cmd}'. Type /help.");
                return;
        }
    }

    private void HandleAddBot(ulong senderId, string arg)
    {
        string[] parts = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("bot", StringComparison.OrdinalIgnoreCase))
        {
            TellSystem(senderId, "Usage: /add bot [count]");
            return;
        }

        int count = 1;
        if (parts.Length >= 2 && (!int.TryParse(parts[1], out count) || count < 1))
        {
            TellSystem(senderId, "Usage: /add bot [number >= 1]");
            return;
        }

        var addedNames = new List<string>();
        for (int i = 0; i < count; i++)
        {
            if (!TryAddBot(false, out _, out string botName)) break;
            addedNames.Add(botName);
        }

        if (addedNames.Count == 0)
        {
            TellSystem(senderId, $"Cannot add more bots (room full: {players.Count}/{MaxRoomPlayers()}).");
            return;
        }

        string suffix = addedNames.Count < count ? $" (room full: {players.Count}/{MaxRoomPlayers()})" : string.Empty;
        BroadcastSystem($"Added {addedNames.Count} bot(s): {string.Join(", ", addedNames)}{suffix}.");
        CheckStart();
    }

    private void HandleKick(ulong senderId, bool isHost, string targetName)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            TellSystem(senderId, "Usage: /kick <name>");
            return;
        }
        if (!TryFindPlayer(targetName, out Player target, out string error))
        {
            TellSystem(senderId, error);
            return;
        }
        if (target.clientId == NetworkManager.ServerClientId)
        {
            TellSystem(senderId, "The host cannot be kicked.");
            return;
        }
        if (target.clientId == senderId)
        {
            TellSystem(senderId, "You cannot kick yourself.");
            return;
        }
        if (!isHost && admins.Contains(target.clientId))
        {
            TellSystem(senderId, "Only the host can kick an admin.");
            return;
        }

        if (target.clientId >= GameRules.FirstBotId)
        {
            if (!InLobby && GameRules.Instance != null)
                GameRules.Instance.HandleBotKicked(target.clientId);

            int idx = IndexOf(target.clientId);
            if (idx >= 0) players.RemoveAt(idx);
            autoBotIds.Remove(target.clientId);
            BroadcastSystem($"{target.name} (bot) was kicked.");
            CheckStart();
        }
        else
        {
            admins.Remove(target.clientId);
            BroadcastSystem($"{target.name} was kicked.");
            StartCoroutine(KickClientDelayed(target.clientId, "You were kicked from the room."));
        }
    }

    private void HandleSetAdmin(ulong senderId, string targetName, bool grant)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            TellSystem(senderId, grant ? "Usage: /admin <name>" : "Usage: /unadmin <name>");
            return;
        }
        if (!TryFindPlayer(targetName, out Player target, out string error))
        {
            TellSystem(senderId, error);
            return;
        }
        if (target.clientId >= GameRules.FirstBotId)
        {
            TellSystem(senderId, "Bots cannot be admins.");
            return;
        }
        if (target.clientId == NetworkManager.ServerClientId)
        {
            TellSystem(senderId, "The host already has all permissions.");
            return;
        }

        if (grant)
        {
            if (!admins.Add(target.clientId)) TellSystem(senderId, $"{target.name} is already an admin.");
            else BroadcastSystem($"{target.name} is now an admin.");
        }
        else
        {
            if (!admins.Remove(target.clientId)) TellSystem(senderId, $"{target.name} is not an admin.");
            else BroadcastSystem($"{target.name} is no longer an admin.");
        }
    }

    private bool TryFindPlayer(string query, out Player found, out string error)
    {
        found = default;
        error = string.Empty;

        // Exact case-insensitive match first
        for (int i = 0; i < players.Count; i++)
        {
            if (string.Equals(players[i].name.ToString(), query, StringComparison.OrdinalIgnoreCase))
            {
                found = players[i];
                return true;
            }
        }

        // Prefix match only when unambiguous
        int matchIndex = -1;
        for (int i = 0; i < players.Count; i++)
        {
            if (!players[i].name.ToString().StartsWith(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (matchIndex >= 0)
            {
                error = $"Multiple players match '{query}'. Type the full name.";
                return false;
            }
            matchIndex = i;
        }

        if (matchIndex >= 0)
        {
            found = players[matchIndex];
            return true;
        }

        error = $"Player '{query}' not found.";
        return false;
    }

    private IEnumerator KickClientDelayed(ulong clientId, string reason)
    {
        KickedClientRpc(reason, new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
        });
        yield return new WaitForSecondsRealtime(0.15f);
        if (NetworkManager != null && NetworkManager.IsServer && NetworkManager.ConnectedClients.ContainsKey(clientId))
            NetworkManager.DisconnectClient(clientId, reason);
    }

    // --- Bots (server) ---

    private static readonly string[] BotNames = { "Jan", "Viktoria", "Fatih", "Mila", "Tom", "Nora", "Ben", "Ida" };

    public bool TryAddBot(bool isAutoFill, out ulong botId, out string botName)
    {
        botId = 0;
        botName = string.Empty;
        if (!IsServer || players.Count >= MaxRoomPlayers()) return false;

        int character = FirstFreeCharacter();
        if (character < 0) return false;

        while (IndexOf(nextBotId) >= 0) nextBotId++;
        botId = nextBotId++;

        string baseName = BotNames[(int)(botId % (ulong)BotNames.Length)];
        botName = UniqueName(baseName);

        if (isAutoFill) autoBotIds.Add(botId);
        players.Add(new Player { clientId = botId, name = botName, character = character, ready = true });
        return true;
    }

    public void AddBot(ulong id)
    {
        if (!IsServer || players.Count >= MaxRoomPlayers()) return;
        int character = FirstFreeCharacter();
        if (character < 0) return;

        string baseName = BotNames[(int)(id % (ulong)BotNames.Length)];
        autoBotIds.Add(id);
        players.Add(new Player { clientId = id, name = UniqueName(baseName), character = character, ready = true });
    }

    public void RemoveBots() => RemoveAllBotsInternal();

    public void RemoveAutoBots()
    {
        if (!IsServer) return;
        for (int i = players.Count - 1; i >= 0; i--)
        {
            ulong id = players[i].clientId;
            if (id >= GameRules.FirstBotId && autoBotIds.Contains(id)) players.RemoveAt(i);
        }
        autoBotIds.Clear();
    }

    private int RemoveAllBotsInternal()
    {
        if (!IsServer) return 0;
        int count = 0;
        for (int i = players.Count - 1; i >= 0; i--)
        {
            if (players[i].clientId < GameRules.FirstBotId) continue;
            players.RemoveAt(i);
            count++;
        }
        autoBotIds.Clear();
        return count;
    }

    private int FirstFreeCharacter()
    {
        for (int c = 0; c < characters.Length; c++)
            if (!TryGetOwner(c, out _)) return c;
        return -1;
    }

    private int MaxRoomPlayers()
    {
        int cap = maxPlayers;
        if (characters != null && characters.Length > 0) cap = Mathf.Min(cap, characters.Length);
        if (MatchManager.Instance != null && MatchManager.Instance.ChamberSpawns != null && MatchManager.Instance.ChamberSpawns.Length > 0)
            cap = Mathf.Min(cap, MatchManager.Instance.ChamberSpawns.Length);
        return cap;
    }

    // --- Server ---

    private static bool InLobby =>
        MatchManager.Instance != null &&
        (MatchManager.Instance.CurrentState == MatchManager.MatchState.Lobby ||
         MatchManager.Instance.CurrentState == MatchManager.MatchState.Countdown);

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

    private string UniqueName(string baseName)
    {
        string unique = baseName;
        for (int n = 2; NameTaken(unique); n++) unique = $"{baseName} {n}";
        return unique;
    }

    private void OnClientLeft(ulong clientId)
    {
        admins.Remove(clientId);
        int i = IndexOf(clientId);
        if (i >= 0) players.RemoveAt(i);
        CheckStart();
    }

    /// <summary>Everyone ready and enough players starts the countdown, otherwise stops it.</summary>
    private void CheckStart()
    {
        if (!IsServer || !InLobby) return;

        bool allReady = players.Count > 0;
        for (int i = 0; i < players.Count; i++) allReady &= players[i].ready;

        int needed = MatchManager.Instance != null ? MatchManager.Instance.MinPlayersRequired : 1;
        if (allReady && players.Count >= needed) MatchManager.Instance.StartMatchCountdown();
        else MatchManager.Instance.CancelCountdown();
    }

    /// <summary>Server only: after a match real players have to press ready again; manual lobby bots stay ready.</summary>
    public void ClearReady()
    {
        if (!IsServer) return;
        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            if (player.clientId >= GameRules.FirstBotId) continue;
            player.ready = false;
            players[i] = player;
        }
    }

    private void OnPlayersChanged(NetworkListEvent<Player> change) => Changed?.Invoke();
}
