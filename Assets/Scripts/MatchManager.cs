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

    [Header("Spawn Points")]
    [Tooltip("Place empty GameObjects in your lobby area.")]
    [SerializeField] private Transform[] lobbySpawnPoints;

    [Tooltip("Place one empty GameObject inside each room of the mansion.")]
    [SerializeField] private Transform[] mansionSpawnPoints;

    [Header("GUI Styling")]
    [SerializeField] private int buttonWidth = 180;
    [SerializeField] private int buttonHeight = 40;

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

    public MatchState CurrentState => currentState.Value;
    public float CountdownTimer => countdownTimer.Value;
    public MatchSettings Settings => settings;

    private float fadeAlpha = 0f;
    private Texture2D blackTexture;
    private GUIStyle countdownStyle;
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

    // --- Public API (Can be called from UI Button or Physical Lobby Terminal) ---

    public void StartMatchCountdown()
    {
        if (!IsServer) return;
        if (currentState.Value != MatchState.Lobby) return;

        int connectedCount = NetworkManager.Singleton.ConnectedClientsIds.Count;
        if (connectedCount < settings.minPlayersToStart)
        {
            Debug.LogWarning($"[MatchManager] Not enough players to start. Need {settings.minPlayersToStart}, have {connectedCount}.");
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

    // --- Server Transition Sequences ---

    private IEnumerator StartMatchSequence()
    {
        currentState.Value = MatchState.Playing;

        // 1. Fade all players to black
        TriggerFadeClientRpc(true, settings.fadeDuration);
        yield return new WaitForSeconds(settings.fadeDuration);

        // 2. Shuffle mansion spawn points so every player gets a unique room
        List<Transform> availableSpawns = new List<Transform>();
        if (mansionSpawnPoints != null && mansionSpawnPoints.Length > 0)
        {
            availableSpawns.AddRange(mansionSpawnPoints);
            ShuffleList(availableSpawns);
        }

        IReadOnlyList<ulong> clientIds = NetworkManager.Singleton.ConnectedClientsIds;
        for (int i = 0; i < clientIds.Count; i++)
        {
            if (availableSpawns.Count == 0) break;

            Transform targetSpawn = availableSpawns[i % availableSpawns.Count];
            SendTeleportToClient(clientIds[i], targetSpawn.position, targetSpawn.rotation);
        }

        // Fresh match: all doors closed, items spread randomly through the house
        if (DoorManager.Instance != null) DoorManager.Instance.CloseAll();
        if (ItemSpawner.Instance != null) ItemSpawner.Instance.SpawnForMatch(clientIds.Count);

        // Hook for future mechanics: pick the AI-controlled player & distribute tasks here.

        // 3. Hold black screen briefly so teleportation is completely hidden
        yield return new WaitForSeconds(settings.blackHoldDuration);

        // 4. Fade all players back in
        TriggerFadeClientRpc(false, settings.fadeDuration);
    }

    private IEnumerator ReturnToLobbySequence()
    {
        TriggerFadeClientRpc(true, settings.fadeDuration);
        yield return new WaitForSeconds(settings.fadeDuration);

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

    private void ShuffleList<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // --- Temporary In-Game UI (Host Buttons, Countdown, Fade Overlay) ---

    void OnGUI()
    {
        if (NetworkManager.Singleton == null || !IsSpawned)
    return;


        // 1. Host Controls (Bottom-Center)
        if (IsHost)
        {
            float areaY = Screen.height - buttonHeight - 24;
            Rect areaRect = new Rect((Screen.width - buttonWidth) * 0.5f, areaY, buttonWidth, buttonHeight);

            if (currentState.Value == MatchState.Lobby)
            {
                if (GUI.Button(areaRect, "Start Game"))
                    StartMatchCountdown();
            }
            else if (currentState.Value == MatchState.Countdown)
            {
                if (GUI.Button(areaRect, "Cancel Countdown"))
                    CancelCountdown();
            }
            else if (currentState.Value == MatchState.Playing)
            {
                if (GUI.Button(areaRect, "Return to Lobby"))
                    ReturnAllToLobby();
            }
        }

        // 2. Countdown Display (Top-Center, visible to all players)
        if (currentState.Value == MatchState.Countdown)
        {
            if (countdownStyle == null)
            {
                countdownStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 48,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                countdownStyle.normal.textColor = new Color(0.95f, 0.9f, 0.85f);
            }

            int secondsLeft = Mathf.CeilToInt(countdownTimer.Value);
            Rect labelRect = new Rect(0, 40, Screen.width, 70);
            GUI.Label(labelRect, $"Starting in {secondsLeft}...", countdownStyle);
        }

        // 3. Fullscreen Fade Overlay (drawn last so it covers everything during teleport)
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
