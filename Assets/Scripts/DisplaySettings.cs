using System;
using UnityEngine;

public class DisplaySettings : MonoBehaviour
{
    public static DisplaySettings Instance { get; private set; }

    public enum FpsPreset
    {
        FPS_30 = 30,
        FPS_60 = 60,
        FPS_90 = 90,
        FPS_120 = 120,
        FPS_144 = 144,
        FPS_165 = 165,
        FPS_200 = 200,
        FPS_240 = 240,
        Custom = 0
    }

    public enum WindowMode
    {
        Fullscreen = 0,
        Borderless = 1,
        Windowed = 2
    }

    public enum CounterCorner
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    public enum InventoryStyle
    {
        Legacy = 0,
        Modern = 1
    }

    public static readonly int[] FpsOptions = { 30, 60, 90, 120, 144, 165, 200, 240 };

    public static readonly Vector2Int[] SupportedResolutions =
    {
        new Vector2Int(640, 480),
        new Vector2Int(800, 600),
        new Vector2Int(1024, 768),
        new Vector2Int(1280, 720),
        new Vector2Int(1280, 800),
        new Vector2Int(1366, 768),
        new Vector2Int(1600, 900),
        new Vector2Int(1920, 1080),
        new Vector2Int(1920, 1200)
    };

    private const string KeyResolution = "Set_ResolutionIndex";
    private const string KeyWindowMode = "Set_WindowMode";
    private const string KeyFpsLimit = "Set_FpsLimitInt";

    [Header("Display & Resolution")]
    [SerializeField] private int resolutionIndex = 7; // 1920x1080
    [SerializeField] private WindowMode windowMode = WindowMode.Borderless;

    [Header("Frame Rate & VSync")]
    [SerializeField] private bool enableVSync = false;
    [SerializeField] private FpsPreset fpsPreset = FpsPreset.FPS_60;
    [SerializeField] [Range(30, 240)] private int customFpsLimit = 120;

    [Header("FPS Counter")]
    [SerializeField] private bool showFpsCounter = true;
    [SerializeField] private CounterCorner counterPosition = CounterCorner.TopRight;
    [SerializeField] [Range(10, 32)] private int fontSize = 18;
    [SerializeField] private Color textColor = Color.green;
    [SerializeField] private float refreshInterval = 0.25f;

    [Header("Inventory UI")]
    [SerializeField] private InventoryStyle inventoryStyle = InventoryStyle.Modern;

    [Header("Runtime Test")]
    [Tooltip("Applies changes immediately when tweaked in the Inspector during Play Mode.")]
    [SerializeField] private bool applyOnValidate = true;

    private float timeAccumulator = 0f;
    private int frameCount = 0;
    private float currentFps = 0f;
    private GUIStyle fpsStyle;

    // --- Getters for Pause Menu ---
    public int CurrentResolutionIndex => Mathf.Clamp(resolutionIndex, 0, SupportedResolutions.Length - 1);
    public WindowMode CurrentWindowMode => windowMode;
    public bool EnableVSync => enableVSync;
    public FpsPreset CurrentFpsPreset => fpsPreset;
    public int CustomFpsLimit => Mathf.Clamp(customFpsLimit, 30, 240);
    public int CurrentTargetFps => (fpsPreset == FpsPreset.Custom) ? CustomFpsLimit : Mathf.Clamp((int)fpsPreset, 30, 240);
    public bool ShowFpsCounter => showFpsCounter;
    public InventoryStyle CurrentInventoryStyle => inventoryStyle;

    void Awake()
    {
        // Coming back to the main menu: the settings from the start stay in charge
        if (Instance != null && Instance != this) return;
        Instance = this;

        inventoryStyle = (InventoryStyle)PlayerPrefs.GetInt("InventoryStyle", (int)inventoryStyle);

        int defaultRes = GetDefaultResolutionIndex();
        resolutionIndex = Mathf.Clamp(PlayerPrefs.GetInt(KeyResolution, defaultRes), 0, SupportedResolutions.Length - 1);
        windowMode = (WindowMode)Mathf.Clamp(PlayerPrefs.GetInt(KeyWindowMode, (int)windowMode), 0, 2);

        int savedFps = Mathf.Clamp(PlayerPrefs.GetInt(KeyFpsLimit, CurrentTargetFps), 30, 240);
        if (Enum.IsDefined(typeof(FpsPreset), savedFps) && savedFps != 0)
        {
            fpsPreset = (FpsPreset)savedFps;
        }
        else
        {
            customFpsLimit = savedFps;
            fpsPreset = FpsPreset.Custom;
        }

        ApplyDisplaySettings();
        if (!Application.isEditor)
            ApplyResolutionSettings();
    }

    void OnValidate()
    {
        if (applyOnValidate && Application.isPlaying)
            ApplyDisplaySettings();
    }

    void Update()
    {
        if (!showFpsCounter) return;

        timeAccumulator += Time.unscaledDeltaTime;
        frameCount++;

        if (timeAccumulator >= refreshInterval)
        {
            currentFps = frameCount / timeAccumulator;
            timeAccumulator = 0f;
            frameCount = 0;
        }
    }

    void OnGUI()
    {
        if (!showFpsCounter) return;

        if (fpsStyle == null)
        {
            fpsStyle = new GUIStyle(GUI.skin.label);
        }

        fpsStyle.fontSize = fontSize;
        fpsStyle.normal.textColor = textColor;
        fpsStyle.fontStyle = FontStyle.Bold;

        string text = $"FPS: {Mathf.RoundToInt(currentFps)}";
        Vector2 size = fpsStyle.CalcSize(new GUIContent(text));
        float pad = 12f;

        Rect rect = counterPosition switch
        {
            CounterCorner.TopLeft => new Rect(pad, pad, size.x + 8f, size.y + 4f),
            CounterCorner.TopRight => new Rect(Screen.width - size.x - pad - WindowBar.Covered, WindowBar.Covered > 0f ? 4f : pad, size.x + 8f, size.y + 4f),
            CounterCorner.BottomLeft => new Rect(pad, Screen.height - size.y - pad, size.x + 8f, size.y + 4f),
            _ => new Rect(Screen.width - size.x - pad, Screen.height - size.y - pad, size.x + 8f, size.y + 4f),
        };

        // Subtle shadow for readability
        GUIStyle shadowStyle = new GUIStyle(fpsStyle);
        shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
        GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, shadowStyle);
        GUI.Label(rect, text, fpsStyle);

        // For testing: own position on the floor, the same numbers as for the items in the console
        if (!(Application.isEditor || Debug.isDebugBuild) || FPSController.LocalInstance == null || LobbyUI.IsVisible || RulesUI.Watching) return;
        Vector3 feet = FPSController.LocalInstance.transform.position + Vector3.down;
        string place = $"{RoomMusic.CurrentRoom} {feet.ToString("F1")}";
        Vector2 placeSize = fpsStyle.CalcSize(new GUIContent(place));
        bool left = counterPosition == CounterCorner.TopLeft || counterPosition == CounterCorner.BottomLeft;
        bool top = counterPosition == CounterCorner.TopLeft || counterPosition == CounterCorner.TopRight;
        Rect placeRect = new Rect(left ? pad : Screen.width - placeSize.x - pad, top ? rect.yMax : rect.y - placeSize.y - 4f, placeSize.x + 8f, placeSize.y + 4f);
        GUI.Label(new Rect(placeRect.x + 1f, placeRect.y + 1f, placeRect.width, placeRect.height), place, shadowStyle);
        GUI.Label(placeRect, place, fpsStyle);
    }

    public void ApplyDisplaySettings()
    {
        QualitySettings.vSyncCount = enableVSync ? 1 : 0;

        if (!enableVSync)
        {
            Application.targetFrameRate = CurrentTargetFps;
        }
    }

    public void ApplyResolutionSettings()
    {
        Vector2Int res = SupportedResolutions[CurrentResolutionIndex];
        FullScreenMode mode = windowMode switch
        {
            WindowMode.Fullscreen => FullScreenMode.ExclusiveFullScreen,
            WindowMode.Borderless => FullScreenMode.FullScreenWindow,
            _ => FullScreenMode.Windowed
        };

        if (mode == FullScreenMode.Windowed)
        {
            // A window has to fit on the screen together with its title bar
            DisplayInfo screen = Screen.mainWindowDisplayInfo;
            for (int i = CurrentResolutionIndex; i > 0 && (res.x > screen.workArea.width * 0.95f || res.y > screen.workArea.height * 0.92f); i--) res = SupportedResolutions[i - 1];
        }

        Screen.SetResolution(res.x, res.y, mode);
    }

    /// <summary>From fullscreen to a window and back to the kind of fullscreen that was used before.</summary>
    public void ToggleFullscreen()
    {
        if (Screen.fullScreen)
        {
            PlayerPrefs.SetInt("Set_LastFullscreen", (int)(windowMode == WindowMode.Windowed ? WindowMode.Borderless : windowMode));
            SetWindowMode(WindowMode.Windowed);
        }
        else SetWindowMode((WindowMode)PlayerPrefs.GetInt("Set_LastFullscreen", (int)WindowMode.Borderless));
    }

    private static int GetDefaultResolutionIndex()
    {
        for (int i = 0; i < SupportedResolutions.Length; i++)
        {
            if (SupportedResolutions[i].x == Screen.width && SupportedResolutions[i].y == Screen.height)
                return i;
        }
        return 7; // 1920x1080
    }

    // --- Public API for In-Game Settings UI ---

    public void SetResolutionIndex(int index)
    {
        resolutionIndex = Mathf.Clamp(index, 0, SupportedResolutions.Length - 1);
        PlayerPrefs.SetInt(KeyResolution, resolutionIndex);
        PlayerPrefs.Save();
        ApplyResolutionSettings();
    }

    public void SetWindowMode(WindowMode mode)
    {
        windowMode = mode;
        PlayerPrefs.SetInt(KeyWindowMode, (int)windowMode);
        PlayerPrefs.Save();
        ApplyResolutionSettings();
    }

    public void SetVSync(bool enabled)
    {
        enableVSync = enabled;
        ApplyDisplaySettings();
    }

    public void SetFpsPreset(FpsPreset preset)
    {
        fpsPreset = preset;
        PlayerPrefs.SetInt(KeyFpsLimit, CurrentTargetFps);
        ApplyDisplaySettings();
    }

    public void SetFpsValue(int fps)
    {
        int clamped = Mathf.Clamp(fps, 30, 240);
        if (Enum.IsDefined(typeof(FpsPreset), clamped) && clamped != 0)
            fpsPreset = (FpsPreset)clamped;
        else
        {
            customFpsLimit = clamped;
            fpsPreset = FpsPreset.Custom;
        }

        PlayerPrefs.SetInt(KeyFpsLimit, clamped);
        ApplyDisplaySettings();
    }

    public void SetCustomFpsLimit(int fps)
    {
        SetFpsValue(fps);
    }

    public void SetShowFpsCounter(bool enabled)
    {
        showFpsCounter = enabled;
        timeAccumulator = 0f;
        frameCount = 0;
    }

    public void SetInventoryStyle(InventoryStyle style)
    {
        inventoryStyle = style;
        PlayerPrefs.SetInt("InventoryStyle", (int)style);
        PlayerPrefs.Save();
    }
}
