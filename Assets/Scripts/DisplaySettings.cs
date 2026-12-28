using UnityEngine;

public class DisplaySettings : MonoBehaviour
{
    public static DisplaySettings Instance { get; private set; }

    public enum FpsPreset
    {
        FPS_30 = 30,
        FPS_60 = 60,
        FPS_90 = 90,
        FPS_144 = 144,
        FPS_165 = 165,
        Custom = 0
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


    [Header("Frame Rate & VSync")]
    [SerializeField] private bool enableVSync = false;
    [SerializeField] private FpsPreset fpsPreset = FpsPreset.FPS_60;
    [SerializeField] [Range(24, 240)] private int customFpsLimit = 120;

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
    public bool EnableVSync => enableVSync;
    public FpsPreset CurrentFpsPreset => fpsPreset;
    public int CustomFpsLimit => customFpsLimit;
    public bool ShowFpsCounter => showFpsCounter;
    public InventoryStyle CurrentInventoryStyle => inventoryStyle;


    void Awake()
    {
        // Coming back to the main menu: the settings from the start stay in charge
        if (Instance != null && Instance != this) return;
        Instance = this;
        inventoryStyle = (InventoryStyle)PlayerPrefs.GetInt("InventoryStyle", (int)inventoryStyle);

        ApplyDisplaySettings();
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
            CounterCorner.TopRight => new Rect(Screen.width - size.x - pad, pad, size.x + 8f, size.y + 4f),
            CounterCorner.BottomLeft => new Rect(pad, Screen.height - size.y - pad, size.x + 8f, size.y + 4f),
            _ => new Rect(Screen.width - size.x - pad, Screen.height - size.y - pad, size.x + 8f, size.y + 4f),
        };

        // Subtle shadow for readability
        GUIStyle shadowStyle = new GUIStyle(fpsStyle);
        shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
        GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, shadowStyle);
        GUI.Label(rect, text, fpsStyle);

        // For testing: own position on the floor, the same numbers as for the items in the console
        if (!(Application.isEditor || Debug.isDebugBuild) || FPSController.LocalInstance == null || LobbyUI.IsVisible) return;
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
            int targetFps = (fpsPreset == FpsPreset.Custom)
                ? Mathf.Clamp(customFpsLimit, 24, 240)
                : (int)fpsPreset;

            Application.targetFrameRate = targetFps;
        }
    }

    // --- Public API for In-Game Settings UI ---

    public void SetVSync(bool enabled)
    {
        enableVSync = enabled;
        ApplyDisplaySettings();
    }

    public void SetFpsPreset(FpsPreset preset)
    {
        fpsPreset = preset;
        ApplyDisplaySettings();
    }

    public void SetCustomFpsLimit(int fps)
    {
        customFpsLimit = Mathf.Clamp(fps, 24, 240);
        fpsPreset = FpsPreset.Custom;
        ApplyDisplaySettings();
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
