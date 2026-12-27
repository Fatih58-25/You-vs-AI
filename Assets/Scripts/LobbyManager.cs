using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Who is in the lobby, which character everyone picked and who is ready. Also chat and dances.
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
        [Tooltip("Tints the player capsule until the real models are in.")]
        public Color color = Color.white;
    }

    public Character[] characters = new Character[0];
    [Min(1)] public int maxPlayers = 8;

    public event Action Changed;
    public event Action<ulong, string> ChatReceived;

    private NetworkList<Player> players;
    private readonly Dictionary<ulong, Coroutine> dances = new Dictionary<ulong, Coroutine>();
    private float nextLookUpdate;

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

    void Update()
    {
        if (!IsSpawned || Time.time < nextLookUpdate) return;
        nextLookUpdate = Time.time + 0.5f;
        ApplyLooks();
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
    public void Dance(int dance) => DanceServerRpc(dance);

    public void SendChat(string message)
    {
        message = message.Trim();
        if (message.Length > 0) ChatServerRpc(message.Length > 120 ? message.Substring(0, 120) : message);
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
    private void ChatServerRpc(string message, ServerRpcParams rpc = default)
    {
        if (message.Length <= 120) ChatClientRpc(rpc.Receive.SenderClientId, message);
    }

    [ClientRpc]
    private void ChatClientRpc(ulong clientId, string message) => ChatReceived?.Invoke(clientId, message);

    [ServerRpc(RequireOwnership = false)]
    private void DanceServerRpc(int dance, ServerRpcParams rpc = default)
    {
        DanceClientRpc(rpc.Receive.SenderClientId, dance);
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

    // --- Looks, until the real character models are in ---

    private void OnPlayersChanged(NetworkListEvent<Player> change)
    {
        Changed?.Invoke();
        ApplyLooks();
    }

    private void ApplyLooks()
    {
        foreach (NetworkObject netObj in NetworkManager.SpawnManager.SpawnedObjectsList)
        {
            if (netObj == null || !netObj.IsPlayerObject || !TryGet(netObj.OwnerClientId, out Player player)) continue;
            Transform body = netObj.transform.Find("Capsule");
            if (body == null || player.character < 0 || player.character >= characters.Length) continue;
            Renderer bodyRenderer = body.GetComponent<Renderer>();
            if (bodyRenderer != null) bodyRenderer.material.color = characters[player.character].color;
        }
    }

    [ClientRpc]
    private void DanceClientRpc(ulong clientId, int dance)
    {
        foreach (NetworkObject netObj in NetworkManager.SpawnManager.SpawnedObjectsList)
        {
            if (netObj == null || !netObj.IsPlayerObject || netObj.OwnerClientId != clientId) continue;
            Transform body = netObj.transform.Find("Capsule");
            if (body == null) return;
            if (dances.ContainsKey(clientId)) return; // still dancing
            dances[clientId] = StartCoroutine(DanceRoutine(clientId, body, netObj.transform, dance));
            return;
        }
    }

    /// <summary>Placeholder moves for the capsule. Will be replaced by the Mixamo animations.</summary>
    private IEnumerator DanceRoutine(ulong clientId, Transform body, Transform player, int dance)
    {
        Vector3 position = body.localPosition;
        Quaternion rotation = body.localRotation;
        Vector3 start = player.position;

        for (float t = 0f; t < 4f; t += Time.deltaTime)
        {
            if (body == null) break;
            if ((player.position - start).sqrMagnitude > 0.1f) break; // walking away stops the dance

            float beat = t * Mathf.PI * 4f;
            float bounce = Mathf.Abs(Mathf.Sin(beat * 0.5f)) * 0.12f;
            float side = Mathf.Sin(beat * 0.5f);
            Quaternion move = dance switch
            {
                0 => Quaternion.Euler(0f, side * 35f, side * 8f),
                1 => Quaternion.Euler(Mathf.Abs(side) * 14f, side * 20f, 0f),
                2 => Quaternion.Euler(0f, t * 360f, 0f),
                _ => Quaternion.Euler(0f, side * 15f, side * 18f)
            };
            body.localPosition = position + Vector3.up * bounce;
            body.localRotation = move * rotation;
            yield return null;
        }

        if (body != null)
        {
            body.localPosition = position;
            body.localRotation = rotation;
        }
        dances.Remove(clientId);
    }
}
