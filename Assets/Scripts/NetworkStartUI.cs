using Unity.Netcode;
using UnityEngine;

public class NetworkStartUI : MonoBehaviour
{
    private enum ConnectionMode { OnlineRelay, LAN }

    [Header("GUI Settings")]
    [SerializeField] private int panelWidth = 260;
    [SerializeField] private int buttonHeight = 36;
    [SerializeField] private int padding = 12;

    private ConnectionMode selectedMode = ConnectionMode.OnlineRelay;
    private string joinCodeInput = "";
    private string lanIpInput = "127.0.0.1";

    void OnGUI()
    {
        if (NetworkManager.Singleton == null || RelayManager.Instance == null) return;

        // Connected view: show mode + room code (if Relay)
        if (NetworkManager.Singleton.IsClient || NetworkManager.Singleton.IsServer)
        {
            GUILayout.BeginArea(new Rect(padding, padding, panelWidth, 120), GUI.skin.box);

            string role = NetworkManager.Singleton.IsHost ? "Host" :
                          NetworkManager.Singleton.IsServer ? "Server" : "Client";
            GUILayout.Label($"Role: {role}");

            if (!string.IsNullOrEmpty(RelayManager.Instance.CurrentJoinCode))
            {
                GUILayout.Label($"Room Code: {RelayManager.Instance.CurrentJoinCode}");
                if (GUILayout.Button("Copy Code", GUILayout.Height(26)))
                {
                    GUIUtility.systemCopyBuffer = RelayManager.Instance.CurrentJoinCode;
                }
            }

            GUILayout.EndArea();
            return;
        }

        // Disconnected menu
        GUILayout.BeginArea(new Rect(padding, padding, panelWidth, 290), GUI.skin.box);
        GUILayout.Label("Connection Mode");

        GUILayout.BeginHorizontal();
        if (GUILayout.Toggle(selectedMode == ConnectionMode.OnlineRelay, "Online (Relay)", "Button", GUILayout.Height(30)))
            selectedMode = ConnectionMode.OnlineRelay;
        if (GUILayout.Toggle(selectedMode == ConnectionMode.LAN, "LAN", "Button", GUILayout.Height(30)))
            selectedMode = ConnectionMode.LAN;
        GUILayout.EndHorizontal();

        GUILayout.Space(8);

        GUI.enabled = !RelayManager.Instance.IsBusy;

        if (selectedMode == ConnectionMode.OnlineRelay)
        {
            if (GUILayout.Button("Create Room (Host)", GUILayout.Height(buttonHeight)))
            {
                _ = RelayManager.Instance.CreateRelayAsync();
            }

            GUILayout.Space(8);
            GUILayout.Label("Enter Room Code:");
            joinCodeInput = GUILayout.TextField(joinCodeInput, 12);

            if (GUILayout.Button("Join Room (Client)", GUILayout.Height(buttonHeight)))
            {
                _ = RelayManager.Instance.JoinRelayAsync(joinCodeInput);
            }
        }
        else
        {
            if (GUILayout.Button("Host LAN Game", GUILayout.Height(buttonHeight)))
            {
                RelayManager.Instance.StartLanHost();
            }

            GUILayout.Space(8);
            GUILayout.Label("Host IP Address:");
            lanIpInput = GUILayout.TextField(lanIpInput, 32);

            if (GUILayout.Button("Join LAN Game", GUILayout.Height(buttonHeight)))
            {
                RelayManager.Instance.StartLanClient(lanIpInput);
            }
        }

        GUI.enabled = true;

        GUILayout.Space(8);
        GUILayout.Label($"Status: {RelayManager.Instance.StatusMessage}");

        GUILayout.EndArea();
    }
}
