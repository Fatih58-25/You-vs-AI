using System;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

public class RelayManager : MonoBehaviour
{
    public static RelayManager Instance { get; private set; }

    [Header("Relay Settings")]
    [Tooltip("Maximum number of OTHER players that can join the host.")]
    [SerializeField] [Range(1, 15)] private int maxConnections = 7;

    [Header("LAN Settings")]
    [SerializeField] private string defaultLanAddress = "127.0.0.1";
    [SerializeField] private ushort defaultLanPort = 7777;

    public string CurrentJoinCode { get; private set; } = string.Empty;
    public string StatusMessage { get; private set; } = "Idle";
    public bool IsBusy { get; private set; } = false;

    private bool servicesInitialized = false;
    private bool disconnectHooked = false;


    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private async Task EnsureServicesInitializedAsync()
    {
        if (servicesInitialized) return;

        StatusMessage = "Initializing Unity Services...";
        if (UnityServices.State == ServicesInitializationState.Uninitialized)
        {
            await UnityServices.InitializeAsync();
        }

        if (!AuthenticationService.Instance.IsSignedIn)
        {
            StatusMessage = "Signing in anonymously...";
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        servicesInitialized = true;
    }

        public void EnsureDisconnectHook()
    {
        if (disconnectHooked || NetworkManager.Singleton == null) return;
        NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
        disconnectHooked = true;
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (NetworkManager.Singleton == null) return;

        // Sadece yerel oyuncunun kendisi koptuğunda ana menüye dön
        if (clientId == NetworkManager.Singleton.LocalClientId || !NetworkManager.Singleton.IsClient)
        {
            string reason = NetworkManager.Singleton.DisconnectReason;
            StatusMessage = string.IsNullOrEmpty(reason) ? "The room was closed." : reason;
            if (GameFlow.Instance != null) GameFlow.Instance.LeaveToMenu(StatusMessage);
        }
    }

    /// <summary>Called before the NetworkManager is shut down, so the next room starts clean.</summary>
    public void Forget()
    {
        if (disconnectHooked && NetworkManager.Singleton != null)
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
        disconnectHooked = false;
        CurrentJoinCode = string.Empty;
        IsBusy = false;
    }

    /// <summary>Signs in to the online service. False if there is no connection.</summary>
    public async Task<bool> PrepareAsync()
    {
        try
        {
            await EnsureServicesInitializedAsync();
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[RelayManager] Sign in error: {ex.Message}");
            StatusMessage = "No connection to the online service.";
            return false;
        }
    }

    /// <summary>Is there a room with this code? Checked before the level is loaded.</summary>
    public async Task<bool> CheckCodeAsync(string joinCode)
    {
        if (!await PrepareAsync()) return false;
        try
        {
            await RelayService.Instance.JoinAllocationAsync(joinCode.Trim().ToUpperInvariant());
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[RelayManager] Code check: {ex.Message}");
            StatusMessage = "No room with this code.";
            return false;
        }
    }

    void OnDestroy()
    {
        if (disconnectHooked && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
        }
    }


    private UnityTransport GetTransport()
    {
        if (NetworkManager.Singleton == null)
        {
            StatusMessage = "NetworkManager is missing!";
            return null;
        }
        return NetworkManager.Singleton.GetComponent<UnityTransport>();
    }

    // --- Online (Unity Relay) ---

    public async Task<string> CreateRelayAsync()
    {
        if (IsBusy) return null;
        IsBusy = true;

        try
        {
            await EnsureServicesInitializedAsync();

            StatusMessage = "Creating Relay room...";
            // Twice the seats: checking a code already uses one. The player limit is in LobbyManager.
            Allocation allocation = await RelayService.Instance.CreateAllocationAsync(maxConnections * 2);
            string joinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);

            UnityTransport transport = GetTransport();
                    EnsureDisconnectHook();

            if (transport == null) return null;

            transport.SetHostRelayData(
                allocation.RelayServer.IpV4,
                (ushort)allocation.RelayServer.Port,
                allocation.AllocationIdBytes,
                allocation.Key,
                allocation.ConnectionData
            );

            bool started = NetworkManager.Singleton.StartHost();
            if (started)
            {
                CurrentJoinCode = joinCode;
                StatusMessage = $"Room created: {joinCode}";
                return joinCode;
            }

            StatusMessage = "Failed to start Host.";
            return null;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[RelayManager] CreateRelay error: {ex.Message}");
            StatusMessage = $"Error: {ex.Message}";
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> JoinRelayAsync(string joinCode)
    {
        if (IsBusy) return false;
        joinCode = (joinCode ?? string.Empty).Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(joinCode))
        {
            StatusMessage = "Enter a valid room code.";
            return false;
        }

        IsBusy = true;

        try
        {
            await EnsureServicesInitializedAsync();

            StatusMessage = $"Joining room {joinCode}...";
            JoinAllocation joinAllocation = await RelayService.Instance.JoinAllocationAsync(joinCode);

            UnityTransport transport = GetTransport();
                    EnsureDisconnectHook();

            if (transport == null) return false;

            transport.SetClientRelayData(
                joinAllocation.RelayServer.IpV4,
                (ushort)joinAllocation.RelayServer.Port,
                joinAllocation.AllocationIdBytes,
                joinAllocation.Key,
                joinAllocation.ConnectionData,
                joinAllocation.HostConnectionData
            );

            bool started = NetworkManager.Singleton.StartClient();
            if (started)
            {
                CurrentJoinCode = joinCode;
                StatusMessage = $"Joined room: {joinCode}";
                return true;
            }

            StatusMessage = "Failed to start Client.";
            return false;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[RelayManager] JoinRelay error: {ex.Message}");
            StatusMessage = $"Join error: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // --- Local / LAN ---

    public void StartLanHost(ushort? portOverride = null)
    {
        UnityTransport transport = GetTransport();
                EnsureDisconnectHook();

        if (transport == null) return;

        ushort port = portOverride ?? defaultLanPort;
        transport.SetConnectionData("0.0.0.0", port);

        CurrentJoinCode = string.Empty;
        StatusMessage = NetworkManager.Singleton.StartHost()
            ? $"LAN Host started on port {port}"
            : "Failed to start LAN Host.";
    }

    public void StartLanClient(string address = null, ushort? portOverride = null)
    {
        UnityTransport transport = GetTransport();
                EnsureDisconnectHook();

        if (transport == null) return;

        string targetIp = string.IsNullOrWhiteSpace(address) ? defaultLanAddress : address.Trim();
        ushort port = portOverride ?? defaultLanPort;
        transport.SetConnectionData(targetIp, port);

        CurrentJoinCode = string.Empty;
        StatusMessage = NetworkManager.Singleton.StartClient()
            ? $"Connecting to LAN {targetIp}:{port}..."
            : "Failed to start LAN Client.";
    }
}
