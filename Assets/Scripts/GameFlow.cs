using System.Net;
using System.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Leads the player through the game: loading screen, main menu, joining the lobby and back.
/// Created in the MainMenu scene and kept alive in every scene.
/// </summary>
[DefaultExecutionOrder(-100)]
public class GameFlow : MonoBehaviour
{
    public const string MenuScene = "MainMenu";
    public const string GameScene = "Level1";

    public static GameFlow Instance { get; private set; }

    [Header("Loading Screen")]
    [SerializeField] private CanvasGroup loadingScreen;
    [SerializeField] private RectTransform spinner;
    [SerializeField] private Text loadingStatus;
    [Tooltip("How long the title is shown when the game starts.")]
    [SerializeField] private float introSeconds = 2f;
    [SerializeField] private float fadeSeconds = 0.5f;

    [Header("Joining")]
    [Tooltip("Give up and go back to the menu after this many seconds.")]
    [SerializeField] private float joinTimeout = 30f;

    /// <summary>Why the player is back in the main menu. Shown there once.</summary>
    public string MenuMessage { get; set; } = string.Empty;
    public bool IsBusy { get; private set; }

    private bool loadingVisible = true;
    private bool isLeaving;

    public static string PlayerName
    {
        get => PlayerPrefs.GetString("PlayerName", string.Empty);
        set
        {
            PlayerPrefs.SetString("PlayerName", value);
            PlayerPrefs.Save();
        }
    }

    /// <summary>True while gameplay keys (inventory, flashlight, interact) must do nothing.</summary>
    public static bool InputBlocked => MenuOpen || LobbyUI.IsVisible;
    /// <summary>Pause menu, typing, dance wheel or loading screen. The lobby itself does not count.</summary>
    public static bool MenuOpen =>
        PauseMenuUI.IsOpen || LobbyUI.UsesKeys || TeamTasks.UsesKeys || RulesUI.Watching || RulesUI.MatchOver || (Instance != null && Instance.loadingVisible);

    async void Awake()
    {
        if (Instance != null && Instance != this)
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;

        loadingScreen.alpha = 1f;
        loadingStatus.text = string.Empty;
        await Wait(introSeconds);
        if (!IsBusy) loadingVisible = false;
    }

    void Update()
    {
        loadingScreen.alpha = Mathf.MoveTowards(loadingScreen.alpha, loadingVisible ? 1f : 0f, Time.unscaledDeltaTime / fadeSeconds);
        loadingScreen.blocksRaycasts = loadingVisible;
        loadingScreen.gameObject.SetActive(loadingVisible || loadingScreen.alpha > 0f);
        // Ticks from spoke to spoke instead of turning smoothly
        spinner.localRotation = Quaternion.Euler(0f, 0f, -30f * Mathf.Floor(Time.unscaledTime * 12f));
    }

    // --- Called by the main menu ---

    public async void CreateRoom(bool lan)
    {
        if (!Begin("opening the house...")) return;

        RelayManager relay = RelayManager.Instance;
        if (!lan && !await relay.PrepareAsync()) { Cancel(relay.StatusMessage); return; }

                await LoadScene(GameScene);
        if (lan)
        {
            relay.StartLanHost();
            LanDiscovery.Instance?.StartBroadcasting(PlayerName);
        }
        else await relay.CreateRelayAsync();
        await FinishJoining();

    }

    public async void JoinRoom(string code)
    {
        if (!Begin("looking for the room...")) return;
                LanDiscovery.StopListeningIfExists();


        RelayManager relay = RelayManager.Instance;
        code = code.Trim();
        bool lan = code.Contains(".") && IPAddress.TryParse(code, out _);

        // Check the code first, so a typo does not cost a whole level load
        if (!lan && !await relay.CheckCodeAsync(code)) { Cancel(relay.StatusMessage); return; }

        loadingStatus.text = "entering the house...";
        await LoadScene(GameScene);
        if (lan) relay.StartLanClient(code);
        else await relay.JoinRelayAsync(code);
        await FinishJoining();
    }

    // --- Leaving ---

    /// <summary>Disconnects and goes back to the main menu. The message is shown there.</summary>
    public async void LeaveToMenu(string message)
    {
        if (isLeaving) return;
                LanDiscovery.StopAllIfExists();

        isLeaving = true;
        IsBusy = true;
        loadingVisible = true;
        loadingStatus.text = string.Empty;
        MenuMessage = message;
        await Wait(fadeSeconds);

        NetworkManager network = NetworkManager.Singleton;
        if (network != null)
        {
            RelayManager.Instance.Forget();
            network.Shutdown();
            while (network != null && network.ShutdownInProgress) await Task.Yield();
            // Level1 brings its own NetworkManager, a leftover one would be a duplicate
            if (network != null) Destroy(network.gameObject);
            await Task.Yield();
        }

        await LoadScene(MenuScene);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        isLeaving = false;
        IsBusy = false;
        loadingVisible = false;
    }

    // --- Steps ---

    private bool Begin(string status)
    {
        if (IsBusy) return false;
        IsBusy = true;
        MenuMessage = string.Empty;
        loadingVisible = true;
        loadingStatus.text = status;
        return true;
    }

    private void Cancel(string reason)
    {
        MenuMessage = reason;
        IsBusy = false;
        loadingVisible = false;
    }

    private async Task FinishJoining()
    {
        float giveUpAt = Time.realtimeSinceStartup + joinTimeout;
        while (this != null && !isLeaving)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !(network.IsClient || network.IsServer))
            {
                LeaveToMenu(RelayManager.Instance.StatusMessage);
                return;
            }
            if (FPSController.LocalInstance != null && LobbyManager.Instance != null && LobbyManager.Instance.IsSpawned) break;
            if (Time.realtimeSinceStartup > giveUpAt)
            {
                LeaveToMenu("The room did not answer.");
                return;
            }
            await Task.Yield();
        }
        if (this == null || isLeaving) return;

        // One moment for the first light and the teleport to the spawn point
        await Wait(0.6f);
        if (isLeaving) return;
        IsBusy = false;
        loadingVisible = false;
    }

    private async Task LoadScene(string scene)
    {
        AsyncOperation load = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Single);
        while (!load.isDone) await Task.Yield();
        await Task.Yield();
    }

    private static async Task Wait(float seconds)
    {
        float end = Time.realtimeSinceStartup + seconds;
        while (Application.isPlaying && Time.realtimeSinceStartup < end) await Task.Yield();
    }
}
