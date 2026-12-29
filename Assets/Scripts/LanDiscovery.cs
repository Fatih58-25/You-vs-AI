using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// UDP broadcast LAN discovery: hosts announce their room on the local network,
/// clients listen and build a live clickable room list without typing IP addresses.
/// Automatically attaches itself to GameFlow (DontDestroyOnLoad).
/// </summary>
public class LanDiscovery : MonoBehaviour
{
    public class RoomInfo
    {
        public string hostId;
        public string hostName;
        public string ip;
        public int port;
        public int players;
        public int maxPlayers;
        public float lastSeen;
    }

    private const string PacketPrefix = "YOUVSAI_LAN";
    private const string ByePrefix = "YOUVSAI_LAN_BYE";
    private const string ProtocolVersion = "1";

    [Header("LAN Discovery Settings")]
    [SerializeField] private int discoveryPort = 47777;
    [SerializeField] private ushort defaultGamePort = 7777;
    [SerializeField] private int defaultMaxPlayers = 8;
    [SerializeField] private float broadcastInterval = 1.0f;
    [SerializeField] private float roomTimeoutSeconds = 4.0f;

    private static LanDiscovery instance;
    private static bool isQuitting;

    public static LanDiscovery Instance
    {
        get
        {
            if (isQuitting) return null;
            if (instance == null)
            {
                GameObject host = GameFlow.Instance != null
                    ? GameFlow.Instance.gameObject
                    : new GameObject("LanDiscovery");
                instance = host.GetComponent<LanDiscovery>();
                if (instance == null) instance = host.AddComponent<LanDiscovery>();
                if (GameFlow.Instance == null) DontDestroyOnLoad(host);
            }
            return instance;
        }
    }

    public IReadOnlyList<RoomInfo> Rooms => sortedRooms;
    public bool IsListening => isListening;
    public bool IsBroadcasting => isBroadcasting;

    private UdpClient sender;
    private UdpClient receiver;
    private readonly List<IPEndPoint> broadcastTargets = new List<IPEndPoint>();
    private readonly Dictionary<string, RoomInfo> rooms = new Dictionary<string, RoomInfo>();
    private readonly List<RoomInfo> sortedRooms = new List<RoomInfo>();
    private readonly List<string> expiredKeys = new List<string>();

    private bool isListening;
    private bool isBroadcasting;
    private bool sentMatchBye;
    private bool roomsDirty;

    private string hostId;
    private string hostDisplayName = "Host";
    private float nextBroadcastAt;
    private float nextTargetRefreshAt;
    private float broadcastGraceUntil;

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this);
            return;
        }
        instance = this;
    }

    // --- Public API ---

    public void StartBroadcasting(string playerName)
    {
        StopListening();
        StopBroadcasting();

        hostDisplayName = SanitizeName(playerName);
        hostId = Guid.NewGuid().ToString("N").Substring(0, 8);

        try
        {
            sender = new UdpClient(AddressFamily.InterNetwork);
            sender.EnableBroadcast = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[LanDiscovery] Broadcast socket açılamadı: {ex.Message}");
            return;
        }

        RefreshBroadcastTargets();
        isBroadcasting = true;
        sentMatchBye = false;
        broadcastGraceUntil = Time.realtimeSinceStartup + 2.5f;
        nextBroadcastAt = 0f;
    }

    public void StopBroadcasting()
    {
        if (isBroadcasting && sender != null && !string.IsNullOrEmpty(hostId))
        {
            SendPacket($"{ByePrefix}|{ProtocolVersion}|{hostId}");
        }

        isBroadcasting = false;
        sentMatchBye = false;

        if (sender != null)
        {
            try { sender.Close(); } catch { }
            sender = null;
        }
    }

    public void StartListening()
    {
        if (isListening) return;

        rooms.Clear();
        sortedRooms.Clear();
        roomsDirty = false;

        try
        {
            receiver = new UdpClient();
            try { receiver.ExclusiveAddressUse = false; } catch { }
            receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            receiver.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            receiver.Client.Blocking = false;
            isListening = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[LanDiscovery] Dinleme soketi açılamadı (port {discoveryPort}): {ex.Message}");
            if (receiver != null)
            {
                try { receiver.Close(); } catch { }
                receiver = null;
            }
        }
    }

    public void StopListening()
    {
        isListening = false;
        if (receiver != null)
        {
            try { receiver.Close(); } catch { }
            receiver = null;
        }
        rooms.Clear();
        sortedRooms.Clear();
    }

    public static void StopListeningIfExists()
    {
        if (instance != null) instance.StopListening();
    }

    public static void StopAllIfExists()
    {
        if (instance == null) return;
        instance.StopBroadcasting();
        instance.StopListening();
    }

    // --- Frame Loop ---

    void Update()
    {
        if (isBroadcasting)
            TickBroadcast();

        if (isListening)
            TickListen();

        if (roomsDirty)
            RebuildSortedList();
    }

    private void TickBroadcast()
    {
        NetworkManager network = NetworkManager.Singleton;
        if (Time.realtimeSinceStartup > broadcastGraceUntil && (network == null || !network.IsServer))
        {
            StopBroadcasting();
            return;
        }

        // Maç başladıysa odayı listeden düşür
        bool inMatch = MatchManager.Instance != null &&
                       MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing;
        if (inMatch)
        {
            if (!sentMatchBye)
            {
                SendPacket($"{ByePrefix}|{ProtocolVersion}|{hostId}");
                sentMatchBye = true;
            }
            return;
        }
        sentMatchBye = false;

        if (Time.realtimeSinceStartup >= nextTargetRefreshAt)
            RefreshBroadcastTargets();

        if (Time.realtimeSinceStartup < nextBroadcastAt) return;
        nextBroadcastAt = Time.realtimeSinceStartup + Mathf.Max(0.5f, broadcastInterval);

        ushort port = ResolveGamePort();
        int players = 1;
        if (network != null && network.IsServer && network.ConnectedClientsList != null)
            players = Mathf.Max(1, network.ConnectedClientsList.Count);

        string packet = $"{PacketPrefix}|{ProtocolVersion}|{hostId}|{port}|{players}|{defaultMaxPlayers}|{hostDisplayName}";
        SendPacket(packet);
    }

    private void TickListen()
    {
        if (receiver == null) return;

        for (int guard = 0; guard < 32; guard++)
        {
            int available;
            try { available = receiver.Available; }
            catch { break; }

            if (available <= 0) break;

            try
            {
                IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                byte[] data = receiver.Receive(ref remote);
                HandlePacket(data, remote);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.WouldBlock)
            {
                break;
            }
            catch
            {
                break;
            }
        }

        float now = Time.realtimeSinceStartup;
        expiredKeys.Clear();
        foreach (KeyValuePair<string, RoomInfo> pair in rooms)
        {
            if (now - pair.Value.lastSeen > roomTimeoutSeconds)
                expiredKeys.Add(pair.Key);
        }

        if (expiredKeys.Count > 0)
        {
            for (int i = 0; i < expiredKeys.Count; i++)
                rooms.Remove(expiredKeys[i]);
            roomsDirty = true;
        }
    }

    private void HandlePacket(byte[] data, IPEndPoint remote)
    {
        string msg = Encoding.UTF8.GetString(data);
        string[] parts = msg.Split('|');
        if (parts.Length < 3 || parts[1] != ProtocolVersion) return;

        if (parts[0] == ByePrefix)
        {
            if (rooms.Remove(parts[2]))
                roomsDirty = true;
            return;
        }

        if (parts[0] != PacketPrefix || parts.Length < 7) return;

        string id = parts[2];
        if (!int.TryParse(parts[3], out int port)) return;
        if (!int.TryParse(parts[4], out int players)) players = 1;
        if (!int.TryParse(parts[5], out int maxPlayers)) maxPlayers = defaultMaxPlayers;

        string hostName = string.Join("|", parts, 6, parts.Length - 6).Trim();
        if (hostName.Length == 0) hostName = "Host";

        IPAddress addr = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address;
        string ip = addr.ToString();

        if (rooms.TryGetValue(id, out RoomInfo existing))
        {
            // Aynı bilgisayarda test ederken loopback (127.0.0.1) geldiyse onu tercih et
            bool preferNewIp = ip == "127.0.0.1" || existing.ip != "127.0.0.1";
            if (existing.hostName != hostName || existing.players != players ||
                existing.maxPlayers != maxPlayers || existing.port != port ||
                (preferNewIp && existing.ip != ip))
            {
                existing.hostName = hostName;
                existing.players = players;
                existing.maxPlayers = maxPlayers;
                existing.port = port;
                if (preferNewIp) existing.ip = ip;
                roomsDirty = true;
            }
            existing.lastSeen = Time.realtimeSinceStartup;
        }
        else
        {
            rooms[id] = new RoomInfo
            {
                hostId = id,
                hostName = hostName,
                ip = ip,
                port = port,
                players = players,
                maxPlayers = maxPlayers,
                lastSeen = Time.realtimeSinceStartup
            };
            roomsDirty = true;
        }
    }

    private void RebuildSortedList()
    {
        roomsDirty = false;
        sortedRooms.Clear();
        foreach (RoomInfo r in rooms.Values)
            sortedRooms.Add(r);
        sortedRooms.Sort((a, b) =>
        {
            int byName = string.Compare(a.hostName, b.hostName, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.Compare(a.ip, b.ip, StringComparison.Ordinal);
        });
    }

    private void RefreshBroadcastTargets()
    {
        nextTargetRefreshAt = Time.realtimeSinceStartup + 10f;
        broadcastTargets.Clear();
        var seen = new HashSet<string>();

        void AddTarget(IPAddress address)
        {
            string key = address.ToString();
            if (seen.Add(key))
                broadcastTargets.Add(new IPEndPoint(address, discoveryPort));
        }

        AddTarget(IPAddress.Loopback);
        AddTarget(IPAddress.Broadcast);

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                IPInterfaceProperties props = nic.GetIPProperties();
                foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    try
                    {
                        IPAddress mask = uni.IPv4Mask;
                        if (mask == null) continue;
                        byte[] ipBytes = uni.Address.GetAddressBytes();
                        byte[] maskBytes = mask.GetAddressBytes();
                        if (ipBytes.Length != 4 || maskBytes.Length != 4) continue;

                        byte[] bcast = new byte[4];
                        for (int i = 0; i < 4; i++)
                            bcast[i] = (byte)(ipBytes[i] | (maskBytes[i] ^ 255));
                        AddTarget(new IPAddress(bcast));
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    private void SendPacket(string payload)
    {
        if (sender == null) return;
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        for (int i = 0; i < broadcastTargets.Count; i++)
        {
            try
            {
                sender.Send(bytes, bytes.Length, broadcastTargets[i]);
            }
            catch { }
        }
    }

    private ushort ResolveGamePort()
    {
        NetworkManager network = NetworkManager.Singleton;
        if (network != null && network.TryGetComponent(out UnityTransport transport))
        {
            if (transport.ConnectionData.Port > 0)
                return transport.ConnectionData.Port;
        }
        return defaultGamePort;
    }

    private static string SanitizeName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Host";
        string clean = raw.Replace("|", " ").Replace("\r", " ").Replace("\n", " ").Trim();
        if (clean.Length > 28) clean = clean.Substring(0, 28);
        return clean.Length == 0 ? "Host" : clean;
    }

    void OnApplicationQuit()
    {
        isQuitting = true;
        StopBroadcasting();
        StopListening();
    }

    void OnDestroy()
    {
        if (instance == this)
        {
            StopBroadcasting();
            StopListening();
            instance = null;
        }
    }
}
