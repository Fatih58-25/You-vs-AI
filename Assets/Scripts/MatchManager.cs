using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class MatchManager : NetworkBehaviour
{
    public static MatchManager Instance { get; private set; }

    public enum MatchState
    {
        Lobby,
        Countdown,
        Playing,
        Ended
    }

    [System.Serializable]
    public class MatchSettings
    {
        [Tooltip("Countdown duration in seconds before players are teleported into the mansion.")]
        public float countdownDuration = 10f;

        [Tooltip("Minimum number of players required to start the match.")]
        [Min(1)] public int minPlayersToStart = 1;

        [Tooltip("Fade out / fade in duration in seconds.")]
        [Range(0.1f, 2f)] public float fadeDuration = 0.45f;

        [Tooltip("How long the screen stays completely black during teleportation.")]
        [Range(0.1f, 2f)] public float blackHoldDuration = 0.35f;
    }

    [Header("Match Configuration")]
    [SerializeField] private MatchSettings settings = new MatchSettings();

    [Header("Power Cut")]
    [Tooltip("Everyone has to find each of these once before the power goes out.")]
    [SerializeField] private ItemType[] itemsForPowerCut = { ItemType.Key, ItemType.Flashlight, ItemType.Battery };
    [Tooltip("Chat messages during the match, from all players together.")]
    [SerializeField] [Min(0)] private int messagesForPowerCut = 0;
    [Tooltip("The lamps flicker this long before it is dark and the monsters break out.")]
    [SerializeField] private float flickerSeconds = 10f;
    private float powerOutSince;

    // Server only, starts again with every match
    private readonly Dictionary<ulong, HashSet<ItemType>> found = new Dictionary<ulong, HashSet<ItemType>>();
    private int chatMessages;
    private bool powerCutDone;

    [Header("Spawn Points")]
    [Tooltip("Place empty GameObjects in your lobby area.")]
    [SerializeField] private Transform[] lobbySpawnPoints;

    [Tooltip("Place one empty GameObject inside each room of the mansion.")]
    [SerializeField] private Transform[] mansionSpawnPoints;

    private readonly NetworkVariable<MatchState> currentState = new NetworkVariable<MatchState>(
        MatchState.Lobby,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<float> countdownTimer = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<bool> powerOut = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<int> keysFound = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> playersReady = new NetworkVariable<int>(0);

    public MatchState CurrentState => currentState.Value;
    /// <summary>The power has failed: first the lamps flicker, then it is dark.</summary>
    public bool PowerOut => powerOut.Value;
    /// <summary>The flickering is over: lamps off, monsters out of their cages, generator broken.</summary>
    public bool IsDark => powerOut.Value && Time.time - powerOutSince >= flickerSeconds;
    public float CountdownTimer => countdownTimer.Value;
    /// <summary>Start chambers in the order of their numbers.</summary>
    public Transform[] ChamberSpawns => mansionSpawnPoints;
    /// <summary>Players who have found their key.</summary>
    public int KeysFound => keysFound.Value;
    /// <summary>How many have found everything that is needed before the power cut.</summary>
    public int PlayersReady => playersReady.Value;
    public MatchSettings Settings => settings;

    private float fadeAlpha = 0f;
    private Texture2D blackTexture;
    private int lobbySpawnIndex = 0;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        blackTexture = new Texture2D(1, 1);
        blackTexture.SetPixel(0, 0, Color.black);
        blackTexture.Apply();
    }

    public override void OnNetworkSpawn()
    {
        powerOut.OnValueChanged += OnPowerChanged;
        if (IsServer)
        {
            NetworkManager.Singleton.ConnectionApprovalCallback += ApprovalCheck;
            NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;

            // Place the host into the lobby immediately on spawn
            StartCoroutine(DelayedLobbyTeleport(NetworkManager.Singleton.LocalClientId));
        }
    }

    public override void OnNetworkDespawn()
    {
        powerOut.OnValueChanged -= OnPowerChanged;
        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.ConnectionApprovalCallback -= ApprovalCheck;
            NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
        }
    }

    private void OnClientConnected(ulong clientId)
    {
                if (clientId == NetworkManager.Singleton.LocalClientId) return;

        if (!IsServer) return;

        // If a player joins during Lobby or Countdown, place them in the lobby
        if (currentState.Value == MatchState.Lobby || currentState.Value == MatchState.Countdown)
        {
            StartCoroutine(DelayedLobbyTeleport(clientId));
        }
    }

    private void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
    {
        // Host kendi kendine bağlanırken her zaman onay ver
        if (request.ClientNetworkId == NetworkManager.Singleton.LocalClientId)
        {
            response.Approved = true;
            response.CreatePlayerObject = true;
            return;
        }

        // Geri sayım başladıysa veya oyun oynanıyorsa reddet
        if (currentState.Value == MatchState.Countdown || currentState.Value == MatchState.Playing)
        {
            response.Approved = false;
            response.CreatePlayerObject = false;
            response.Reason = "Game already started!";
            return;
        }

        if (LobbyManager.Instance != null && NetworkManager.Singleton.ConnectedClientsIds.Count >= LobbyManager.Instance.maxPlayers)
        {
            response.Approved = false;
            response.CreatePlayerObject = false;
            response.Reason = "Room is full!";
            return;
        }

        response.Approved = true;
        response.CreatePlayerObject = true;

        // Spawn directly at the meeting point (basement hall) instead of the prefab position
        if (lobbySpawnPoints != null && lobbySpawnPoints.Length > 0)
        {
            Transform spawn = lobbySpawnPoints[lobbySpawnIndex % lobbySpawnPoints.Length];
            response.Position = spawn.position;
            response.Rotation = spawn.rotation;
        }
    }

    private IEnumerator DelayedLobbyTeleport(ulong clientId)
    {
        // Wait briefly so the client's PlayerObject and NetworkBehaviour are fully spawned
        yield return new WaitForSeconds(0.25f);

        if (lobbySpawnPoints == null || lobbySpawnPoints.Length == 0) yield break;

        Transform spawn = lobbySpawnPoints[lobbySpawnIndex % lobbySpawnPoints.Length];
        lobbySpawnIndex++;

        SendTeleportToClient(clientId, spawn.position, spawn.rotation);
    }

    void Update()
    {
        if (!IsServer) return;

        // For testing (host, only while developing): play a certain role right after the power cut. As typed letters,
        // because the key codes of umlauts depend on the keyboard
        string typed = GameRules.Developing && currentState.Value == MatchState.Playing && !PauseMenuUI.IsOpen && !LobbyUI.UsesKeys && !TeamTasks.UsesKeys ? Input.inputString.ToLowerInvariant() : "";
        if (typed.Contains("\u00e4")) StartTest(GameRules.Role.Active);
        else if (typed.Contains("\u00f6")) StartTest(GameRules.Role.Hacked);
        else if (typed.Contains("\u00fc")) StartTest(GameRules.Role.Hologram);

        if (currentState.Value == MatchState.Playing && Time.time >= nextSupply)
        {
            nextSupply = Time.time + 5f;
            CheckSupply();
        }

        if (currentState.Value == MatchState.Countdown)
        {
            countdownTimer.Value -= Time.deltaTime;
            if (countdownTimer.Value <= 0f)
            {
                countdownTimer.Value = 0f;
                StartCoroutine(StartMatchSequence());
            }
        }
    }

    /// <summary>Works again and again during a match, so all roles can be tried one after the other.</summary>
    public void StartTest(GameRules.Role role)
    {
        if (!GameRules.Instance.PrepareTest(role)) return;
        powerCutDone = true;
        if (!PowerOut)
        {
            SetPowerOut(true);
            powerOutSince = Time.time - flickerSeconds + 1.5f; // only a short flicker
        }
        // Whoever skips the search still gets what is needed for the dark
        if (InventoryManager.LocalInstance == null) return;
        foreach (ItemSpawner.Entry entry in ItemSpawner.Instance.items)
        {
            ItemData item = entry.prefab.GetComponent<WorldItem>().ItemData;
            if (System.Array.IndexOf(itemsForPowerCut, item.itemType) >= 0) InventoryManager.LocalInstance.Give(item);
        }
    }

    // --- Public API (Can be called from UI Button or Physical Lobby Terminal) ---

        public int MinPlayersRequired => GameRules.Developing
        ? settings.minPlayersToStart
        : (GameRules.Instance != null ? GameRules.Instance.minPlayers : settings.minPlayersToStart);

    public void StartMatchCountdown()
    {
        if (!IsServer) return;
        if (currentState.Value != MatchState.Lobby) return;

        int playerCount = LobbyManager.Instance != null
            ? LobbyManager.Instance.Count
            : NetworkManager.Singleton.ConnectedClientsIds.Count;
        if (playerCount < MinPlayersRequired)
        {
            Debug.LogWarning($"[MatchManager] Not enough players to start. Need at least {MinPlayersRequired}, have {playerCount}.");
            return;
        }

        currentState.Value = MatchState.Countdown;
        countdownTimer.Value = settings.countdownDuration;
    }


    public void CancelCountdown()
    {
        if (!IsServer) return;
        if (currentState.Value != MatchState.Countdown) return;

        currentState.Value = MatchState.Lobby;
        countdownTimer.Value = 0f;
    }

    public void ReturnAllToLobby()
    {
        if (!IsServer) return;
        StartCoroutine(ReturnToLobbySequence());
    }

    /// <summary>Server only, and only during a match.</summary>
    public void SetPowerOut(bool off)
    {
        if (IsServer && currentState.Value == MatchState.Playing) powerOut.Value = off;
    }

    private void OnPowerChanged(bool before, bool now) => powerOutSince = Time.time;

    /// <summary>Someone has finished the generator.</summary>
    [ServerRpc(RequireOwnership = false)]
    public void RepairPowerServerRpc()
    {
        if (IsDark) SetPowerOut(false);
    }

    // --- What leads to the power cut (server) ---

    /// <summary>A player has picked something up. It still counts after it was used or dropped.</summary>
    public void ReportFound(ulong clientId, ItemType type)
    {
        if (!IsServer || currentState.Value != MatchState.Playing) return;
        if (!found.TryGetValue(clientId, out HashSet<ItemType> items)) found[clientId] = items = new HashSet<ItemType>();
        if (items.Add(type) && System.Array.IndexOf(itemsForPowerCut, type) >= 0) CheckPowerCut();
    }

    public bool HasFound(ulong clientId, ItemType type) => found.TryGetValue(clientId, out HashSet<ItemType> items) && items.Contains(type);

    public void ReportChatMessage()
    {
        if (!IsServer || currentState.Value != MatchState.Playing) return;
        chatMessages++;
        CheckPowerCut();
    }

    public void CheckPowerCut()
    {
        GameRules rules = GameRules.Instance;
        if (!IsServer || powerCutDone || rules.CurrentPhase != GameRules.Phase.Keys) return;

        bool everyone = true;
        int alive = 0, keys = 0, ready = 0;
        string progress = $"[Power] chat {chatMessages}/{messagesForPowerCut}";
        for (int i = 0; i < rules.Count; i++)
        {
            GameRules.Seat seat = rules.Get(i);
            if (HasFound(seat.id, ItemType.Key)) keys++;
            // The dead cannot search any more, so nobody waits for them
            if (!seat.alive) continue;
            alive++;
            string missing = "";
            foreach (ItemType type in itemsForPowerCut)
                if (!HasFound(seat.id, type)) missing += " " + type;
            everyone &= missing == "";
            if (missing == "") ready++;
            progress += $" | {GameRules.NameOf(seat.id)}: {(missing == "" ? "has everything" : "needs" + missing)}";
        }
        keysFound.Value = keys;
        playersReady.Value = ready;
        Debug.Log(progress);

        // The tasks for everybody come first, without them the AI would know too little
        if (!everyone || alive == 0 || chatMessages < messagesForPowerCut || (TeamTasks.Instance != null && !TeamTasks.Instance.Done)) return;
        powerCutDone = true;
        SetPowerOut(true);
    }

    private float nextSupply;

    /// <summary>Somebody may have taken more than one of something: put new ones into the house, so everyone can finish the search.</summary>
    private void CheckSupply()
    {
        GameRules rules = GameRules.Instance;
        WorldItem[] things = FindObjectsByType<WorldItem>(FindObjectsSortMode.None);
        if (rules.CurrentPhase == GameRules.Phase.Hunt || rules.CurrentPhase == GameRules.Phase.Escape) Refill(things);
        if (rules.CurrentPhase != GameRules.Phase.Keys || powerCutDone) return;
        foreach (ItemType type in itemsForPowerCut)
        {
            bool inSafe = type == ItemType.Key && TeamTasks.KeysInSafe;
            if (inSafe && !TeamTasks.Instance.SafeIsOpen) continue;
            int missing = 0;
            for (int i = 0; i < rules.Count; i++) if (rules.Get(i).alive && !HasFound(rules.Get(i).id, type)) missing++;
            foreach (WorldItem thing in things) if (thing.IsSpawned && thing.ItemData.itemType == type) missing--;
            for (; missing > 0; missing--)
                if (inSafe) TeamTasks.Instance.AddKey();
                else ItemSpawner.Instance.SpawnOne(type);
        }
    }

    private float nextRefill;

    /// <summary>A round can take long: used batteries and first aid turn up again, one after the other.</summary>
    private void Refill(WorldItem[] things)
    {
        if (Time.time < nextRefill) return;
        nextRefill = Time.time + 20f;
        int wanted = 1;
        for (int i = 0; i < GameRules.Instance.Count; i++) if (GameRules.Instance.Get(i).alive) wanted++;
        foreach (ItemType type in new[] { ItemType.Battery, ItemType.Healing })
        {
            int there = 0;
            foreach (WorldItem thing in things) if (thing.IsSpawned && thing.ItemData.itemType == type) there++;
            if (there < wanted) ItemSpawner.Instance.SpawnOne(type);
        }
    }

    /// <summary>Server only: puts a player somewhere else, the bag stays as it is.</summary>
    public void MovePlayer(ulong clientId, Vector3 position, Quaternion rotation)
    {
        MovePlayerClientRpc(position, rotation, new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } } });
    }

    [ClientRpc]
    private void MovePlayerClientRpc(Vector3 position, Quaternion rotation, ClientRpcParams rpc = default)
    {
        fadeAlpha = 1f;
        StopCoroutine(nameof(FadeCoroutine));
        StartCoroutine(FadeCoroutine(false, 1.5f));
        FPSController.LocalInstance.Teleport(position, rotation);
    }

    // --- Server Transition Sequences ---

    private IEnumerator StartMatchSequence()
    {
        powerOut.Value = false;
        powerCutDone = false;
        chatMessages = 0;
        found.Clear();
        keysFound.Value = 0;
        playersReady.Value = 0;
        currentState.Value = MatchState.Playing;

        // 1. Fade all players to black
        TriggerFadeClientRpc(true, settings.fadeDuration);
        yield return new WaitForSeconds(settings.fadeDuration);

        // 2. Everyone gets an own chamber
        List<ulong> ids = GameRules.Instance.Setup(mansionSpawnPoints);
        foreach (ulong id in ids)
            if (id < GameRules.FirstBotId && GameRules.Instance.TryGet(id, out GameRules.Seat seat))
                SendTeleportToClient(id, mansionSpawnPoints[seat.chamber].position, mansionSpawnPoints[seat.chamber].rotation);

        // Fresh match: all doors closed, items spread randomly through the house
        if (DoorManager.Instance != null) DoorManager.Instance.CloseAll();
        if (ItemSpawner.Instance != null) ItemSpawner.Instance.SpawnForMatch(ids.Count);

        // 3. Hold black screen briefly so teleportation is completely hidden
        yield return new WaitForSeconds(settings.blackHoldDuration);

        // 4. Fade all players back in
        TriggerFadeClientRpc(false, settings.fadeDuration);
    }

    private IEnumerator ReturnToLobbySequence()
    {
        TriggerFadeClientRpc(true, settings.fadeDuration);
        yield return new WaitForSeconds(settings.fadeDuration);

        GameRules.Instance.Clear();
        lobbySpawnIndex = 0;
        IReadOnlyList<ulong> clientIds = NetworkManager.Singleton.ConnectedClientsIds;
        for (int i = 0; i < clientIds.Count; i++)
        {
            if (lobbySpawnPoints == null || lobbySpawnPoints.Length == 0) break;
            Transform targetSpawn = lobbySpawnPoints[i % lobbySpawnPoints.Length];
            SendTeleportToClient(clientIds[i], targetSpawn.position, targetSpawn.rotation);
        }

        if (DoorManager.Instance != null) DoorManager.Instance.CloseAll();
        if (ItemSpawner.Instance != null) ItemSpawner.Instance.ClearAll();

        if (LobbyManager.Instance != null) LobbyManager.Instance.ClearReady();
        foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
            if (client.PlayerObject != null) client.PlayerObject.GetComponent<PlayerStats>().ResetHealth();
        powerOut.Value = false;
        currentState.Value = MatchState.Lobby;
        yield return new WaitForSeconds(settings.blackHoldDuration);

        TriggerFadeClientRpc(false, settings.fadeDuration);
    }

    private void SendTeleportToClient(ulong clientId, Vector3 position, Quaternion rotation)
    {
        ClientRpcParams rpcParams = new ClientRpcParams
        {
            Send = new ClientRpcSendParams
            {
                TargetClientIds = new ulong[] { clientId }
            }
        };
        TeleportPlayerClientRpc(position, rotation, rpcParams);
    }

    [ClientRpc]
    private void TeleportPlayerClientRpc(Vector3 targetPosition, Quaternion targetRotation, ClientRpcParams clientRpcParams = default)
    {
        if (FPSController.LocalInstance != null)
        {
            FPSController.LocalInstance.Teleport(targetPosition, targetRotation);
        }
        // Nothing is carried over from the last match
        if (InventoryManager.LocalInstance != null) InventoryManager.LocalInstance.ClearAll();
    }

    [ClientRpc]
    private void TriggerFadeClientRpc(bool fadeToBlack, float duration)
    {
        StopCoroutine(nameof(FadeCoroutine));
        StartCoroutine(FadeCoroutine(fadeToBlack, duration));
    }

    private IEnumerator FadeCoroutine(bool fadeToBlack, float duration)
    {
        float startAlpha = fadeAlpha;
        float endAlpha = fadeToBlack ? 1f : 0f;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            fadeAlpha = Mathf.Lerp(startAlpha, endAlpha, elapsed / duration);
            yield return null;
        }

        fadeAlpha = endAlpha;
    }

    // --- Fade Overlay (buttons and countdown are in LobbyUI and PauseMenuUI) ---

    void OnGUI()
    {
        if (NetworkManager.Singleton == null || !IsSpawned)
    return;


        // Fullscreen fade, covers everything during the teleport
        if (fadeAlpha > 0.001f && blackTexture != null)
        {
            Color prevColor = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, fadeAlpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), blackTexture);
            GUI.color = prevColor;
        }
    }

    void OnDestroy()
    {
        if (blackTexture != null) Destroy(blackTexture);
    }
}
