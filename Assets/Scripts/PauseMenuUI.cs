using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>The [esc] menu with the settings. Works in the main menu, the lobby and during a match.</summary>
public class PauseMenuUI : MonoBehaviour
{
    public static bool IsOpen { get; private set; }
    private static PauseMenuUI current;

    [SerializeField] private KeyCode toggleKey = KeyCode.Escape;
    [SerializeField] private GameObject panel;
    [SerializeField] private Text title;

    [Header("Main Page")]
    [SerializeField] private GameObject mainPage;
    [SerializeField] private Button resumeButton;
    [SerializeField] private Button settingsButton;
    [SerializeField] private Button toLobbyButton;
    [SerializeField] private Button leaveButton;
    [SerializeField] private Button quitButton;

    [Header("Settings Page")]
    [SerializeField] private GameObject settingsPage;
    [SerializeField] private Button displayTab;
    [SerializeField] private Button controlsTab;
    [SerializeField] private Button keysTab;
    [SerializeField] private GameObject displayPage;
    [SerializeField] private GameObject controlsPage;
    [SerializeField] private GameObject keysPage;
    [SerializeField] private Button backButton;

    [Header("Display")]
    [SerializeField] private Slider volume;
    [SerializeField] private Dropdown resolutionDropdown;
    [SerializeField] private Dropdown windowModeDropdown;
    [SerializeField] private Toggle vsync;
    [Tooltip("8 buttons in exact order: 30, 60, 90, 120, 144, 165, 200, 240")]
    [SerializeField] private Button[] fpsButtons = new Button[0];
    [SerializeField] private Color fpsActiveBg = new Color(0.45f, 0.16f, 0.16f, 1f);
    [SerializeField] private Color fpsInactiveBg = new Color(0.14f, 0.14f, 0.15f, 0.9f);
    [SerializeField] private Toggle showFps;
    [SerializeField] private Toggle modernInventory;

    [Header("Controls")]
    [SerializeField] private Slider sensitivity;
    [SerializeField] private Slider fieldOfView;
    [SerializeField] private Toggle invertY;
    [SerializeField] private Toggle viewBobbing;
    [SerializeField] private Slider bobIntensity;
    [SerializeField] private Toggle strafeTilt;
    [SerializeField] private Toggle toggleSprint;

    [Header("Keys")]
    [Tooltip("One button per key, in the order of GameKey.")]
    [SerializeField] private Button[] keyButtons = new Button[0];
    [SerializeField] private Button resetKeysButton;

    private static readonly KeyCode[] AllKeys = (KeyCode[])Enum.GetValues(typeof(KeyCode));
    private static readonly Color Waiting = new Color(0.902f, 0.525f, 0f);
    private static readonly Color TabOn = Color.white;
    private static readonly Color TabOff = new Color(1f, 1f, 1f, 0.35f);

    private FPSController appliedTo;
    private bool inventoryWasOpen;
    private int waitingFor = -1; // key that is being changed right now

    void Start()
    {
        current = this;
        IsOpen = false;
        panel.SetActive(false);

        resumeButton.onClick.AddListener(() => SetOpen(false));
        settingsButton.onClick.AddListener(() => ShowPage(true));
        backButton.onClick.AddListener(() => ShowPage(false));
        displayTab.onClick.AddListener(() => ShowTab(0));
        controlsTab.onClick.AddListener(() => ShowTab(1));
        keysTab.onClick.AddListener(() => ShowTab(2));
        for (int i = 0; i < keyButtons.Length; i++)
        {
            int key = i;
            keyButtons[i].onClick.AddListener(() => WaitForKey(key));
        }
        resetKeysButton.onClick.AddListener(() =>
        {
            Keys.ResetAll();
            WaitForKey(-1);
        });
        toLobbyButton.onClick.AddListener(() =>
        {
            SetOpen(false);
            MatchManager.Instance.ReturnAllToLobby();
        });
        leaveButton.onClick.AddListener(() =>
        {
            SetOpen(false);
            GameFlow.Instance.LeaveToMenu(string.Empty);
        });
        quitButton.onClick.AddListener(Quit);

        DisplaySettings display = DisplaySettings.Instance;
        Bind(volume, "Volume", 1f, "0%", v => AudioListener.volume = v);
        SetupResolutionAndMode(display);

        Bind(vsync, "VSync", display.EnableVSync, on =>
        {
            display.SetVSync(on);
            RefreshFpsButtons();
        });

        SetupFpsButtons(display);

        Bind(showFps, "ShowFps", display.ShowFpsCounter, display.SetShowFpsCounter);
        Bind(modernInventory, "ModernInventory", display.CurrentInventoryStyle == DisplaySettings.InventoryStyle.Modern,
            on => display.SetInventoryStyle(on ? DisplaySettings.InventoryStyle.Modern : DisplaySettings.InventoryStyle.Legacy));

        Bind(sensitivity, "Sensitivity", 2f, "0.0", _ => ApplyControls());
        Bind(fieldOfView, "FieldOfView", 75f, "0", _ => ApplyControls());
        Bind(invertY, "InvertY", false, _ => ApplyControls());
        Bind(viewBobbing, "ViewBobbing", true, _ => ApplyControls());
        Bind(bobIntensity, "BobIntensity", 1f, "0.00", _ => ApplyControls());
        Bind(strafeTilt, "StrafeTilt", true, _ => ApplyControls());
        Bind(toggleSprint, "ToggleSprint", false, _ => ApplyControls());
    }

    void OnDestroy()
    {
        if (current == this) current = null;
    }

    public static void OpenSettings()
    {
        if (current == null || (GameFlow.Instance != null && GameFlow.Instance.IsBusy)) return;
        current.SetOpen(true, true);
    }

    private void SetupResolutionAndMode(DisplaySettings display)
    {
        if (resolutionDropdown != null)
        {
            resolutionDropdown.ClearOptions();
            var options = new System.Collections.Generic.List<string>(DisplaySettings.SupportedResolutions.Length);
            foreach (Vector2Int res in DisplaySettings.SupportedResolutions)
                options.Add($"{res.x} x {res.y}");

            resolutionDropdown.AddOptions(options);
            resolutionDropdown.SetValueWithoutNotify(display.CurrentResolutionIndex);
            resolutionDropdown.onValueChanged.AddListener(display.SetResolutionIndex);
        }

        if (windowModeDropdown != null)
        {
            windowModeDropdown.ClearOptions();
            windowModeDropdown.AddOptions(new System.Collections.Generic.List<string>
            {
                "Fullscreen",
                "Borderless",
                "Windowed"
            });
            windowModeDropdown.SetValueWithoutNotify((int)display.CurrentWindowMode);
            windowModeDropdown.onValueChanged.AddListener(i => display.SetWindowMode((DisplaySettings.WindowMode)i));
        }
    }

    private void SetupFpsButtons(DisplaySettings display)
    {
        if (fpsButtons == null) return;

        int count = Mathf.Min(fpsButtons.Length, DisplaySettings.FpsOptions.Length);
        for (int i = 0; i < count; i++)
        {
            if (fpsButtons[i] == null) continue;
            int targetFps = DisplaySettings.FpsOptions[i];

            Text label = fpsButtons[i].GetComponentInChildren<Text>();
            if (label != null) label.text = targetFps.ToString();

            fpsButtons[i].onClick.AddListener(() =>
            {
                display.SetFpsValue(targetFps);
                RefreshFpsButtons();
            });
        }

        RefreshFpsButtons();
    }

    private void RefreshFpsButtons()
    {
        DisplaySettings display = DisplaySettings.Instance;
        if (display == null || fpsButtons == null) return;

        bool vsyncOn = display.EnableVSync;
        int currentFps = display.CurrentTargetFps;
        int count = Mathf.Min(fpsButtons.Length, DisplaySettings.FpsOptions.Length);

        for (int i = 0; i < count; i++)
        {
            Button btn = fpsButtons[i];
            if (btn == null) continue;

            bool active = !vsyncOn && DisplaySettings.FpsOptions[i] == currentFps;
            btn.interactable = !vsyncOn;

            if (btn.image != null)
            {
                Color bg = active ? fpsActiveBg : fpsInactiveBg;
                bg.a = vsyncOn ? 0.35f : bg.a;
                btn.image.color = bg;
            }

            Text label = btn.GetComponentInChildren<Text>();
            if (label != null)
            {
                label.color = active ? TabOn : TabOff;
            }
        }
    }

    void Update()
    {
        // The player only exists after joining, hand over the saved settings then
        if (FPSController.LocalInstance != appliedTo) ApplyControls();

        bool loading = GameFlow.Instance != null && GameFlow.Instance.IsBusy;
        if (loading)
        {
            if (IsOpen) SetOpen(false);
            return;
        }

        if (waitingFor >= 0)
        {
            ReadNewKey();
            return;
        }

        if (!Input.GetKeyDown(toggleKey) || LobbyUI.UsesEscape || TeamTasks.UsesEscape || inventoryWasOpen) return;
        if (IsOpen && settingsPage.activeSelf) ShowPage(false);
        else SetOpen(!IsOpen);
    }

    void LateUpdate()
    {
        // Escape closes an open inventory first
        inventoryWasOpen = InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;
    }

    private void SetOpen(bool open, bool openSettings = false)
    {
        IsOpen = open;
        waitingFor = -1;
        panel.SetActive(open);
        if (open && windowModeDropdown != null && DisplaySettings.Instance != null) windowModeDropdown.SetValueWithoutNotify((int)DisplaySettings.Instance.CurrentWindowMode); // F11 or the bar
        if (open) ShowPage(openSettings);
        else PlayerPrefs.Save();

        if (FPSController.LocalInstance != null) FPSController.LocalInstance.SetMenuOpen(open);
    }

    private void ShowPage(bool settings)
    {
        mainPage.SetActive(!settings);
        settingsPage.SetActive(settings);
        title.text = settings ? "SETTINGS" : "MENU";
        if (settings)
        {
            ShowTab(0);
            RefreshFpsButtons();
            return;
        }

        bool inRoom = SceneManager.GetActiveScene().name == GameFlow.GameScene;
        bool inMatch = inRoom && MatchManager.Instance != null && MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing;
        // Nobody gets out of a running match. Only while developing, the host can end it to test the way back.
        bool canEndMatch = inMatch && (Application.isEditor || Debug.isDebugBuild) && NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost;
        // The button sits inside its white border
        toLobbyButton.transform.parent.gameObject.SetActive(canEndMatch);
        leaveButton.transform.parent.gameObject.SetActive(inRoom && !inMatch);
    }

    private void ShowTab(int tab)
    {
        WaitForKey(-1);
        displayPage.SetActive(tab == 0);
        controlsPage.SetActive(tab == 1);
        keysPage.SetActive(tab == 2);
        displayTab.GetComponentInChildren<Text>().color = tab == 0 ? TabOn : TabOff;
        controlsTab.GetComponentInChildren<Text>().color = tab == 1 ? TabOn : TabOff;
        keysTab.GetComponentInChildren<Text>().color = tab == 2 ? TabOn : TabOff;
    }

    // --- Changing keys ---

    /// <summary>Starts waiting for the next key press, -1 stops.</summary>
    private void WaitForKey(int key)
    {
        waitingFor = key;
        // Otherwise space or enter would press the button again
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        for (int i = 0; i < keyButtons.Length; i++)
        {
            Text label = keyButtons[i].GetComponentInChildren<Text>();
            label.text = i == key ? "press..." : Keys.Label((GameKey)i);
            label.color = i == key ? Waiting : Color.white;
        }
    }

    private void ReadNewKey()
    {
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            WaitForKey(-1);
            return;
        }
        if (!Input.anyKeyDown) return;
        foreach (KeyCode code in AllKeys)
        {
            if (!Input.GetKeyDown(code) || !Keys.CanUse(code)) continue;
            Keys.Set((GameKey)waitingFor, code);
            WaitForKey(-1);
            return;
        }
    }

    private void ApplyControls()
    {
        FPSController player = FPSController.LocalInstance;
        appliedTo = player;
        if (player == null) return;
        player.SetMouseSensitivity(sensitivity.value);
        player.SetFieldOfView(fieldOfView.value);
        player.SetInvertY(invertY.isOn);
        player.SetViewBobbing(viewBobbing.isOn);
        player.SetBobIntensity(bobIntensity.value);
        player.SetStrafeTilt(strafeTilt.isOn);
        player.SetSprintMode(toggleSprint.isOn ? 1 : 0);
    }

    // --- Settings are remembered on this computer ---

    private static void Bind(Slider slider, string key, float standard, string format, Action<float> apply)
    {
        Text value = slider.transform.parent.Find("Value").GetComponent<Text>();
        slider.SetValueWithoutNotify(PlayerPrefs.GetFloat("Set_" + key, standard));
        value.text = slider.value.ToString(format);
        apply(slider.value);
        slider.onValueChanged.AddListener(v =>
        {
            value.text = v.ToString(format);
            PlayerPrefs.SetFloat("Set_" + key, v);
            apply(v);
        });
    }

    private static void Bind(Toggle toggle, string key, bool standard, Action<bool> apply)
    {
        toggle.SetIsOnWithoutNotify(PlayerPrefs.GetInt("Set_" + key, standard ? 1 : 0) == 1);
        apply(toggle.isOn);
        toggle.onValueChanged.AddListener(on =>
        {
            PlayerPrefs.SetInt("Set_" + key, on ? 1 : 0);
            apply(on);
        });
    }

    private static void Quit()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }
}
