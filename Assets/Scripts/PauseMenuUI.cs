using System;
using Unity.Netcode;
using UnityEngine;

public class PauseMenuUI : MonoBehaviour
{
    private enum MenuPage { Main, Settings }

    [Header("Menu Settings")]
    [SerializeField] private KeyCode toggleKey = KeyCode.Escape;
    [SerializeField] private int mainPanelWidth = 380;
    [SerializeField] [Range(0.6f, 1.0f)] private float settingsWidthRatio = 0.88f;
    [SerializeField] [Range(0.6f, 1.0f)] private float settingsHeightRatio = 0.85f;
    [SerializeField] private int buttonHeight = 42;

    private bool isOpen = false;
    private MenuPage currentPage = MenuPage.Main;

    private bool stylesInitialized = false;
    private GUIStyle overlayStyle;
    private GUIStyle panelStyle;
    private GUIStyle columnBoxStyle;
    private GUIStyle titleStyle;
    private GUIStyle sectionStyle;
    private GUIStyle labelStyle;
    private GUIStyle valueStyle;
    private GUIStyle buttonStyle;
    private GUIStyle activeButtonStyle;
    private GUIStyle toggleStyle;

    private Texture2D darkTex;
    private Texture2D panelTex;
    private Texture2D columnTex;
    private Texture2D buttonTex;
    private Texture2D buttonHoverTex;
    private Texture2D activeButtonTex;

    void Update()
    {
        bool isConnected = NetworkManager.Singleton != null &&
                           (NetworkManager.Singleton.IsClient || NetworkManager.Singleton.IsServer);

        if (!isConnected)
        {
            if (isOpen) SetMenuState(false);
            return;
        }

        if (Input.GetKeyDown(toggleKey))
        {
            if (!isOpen)
            {
                currentPage = MenuPage.Main;
                SetMenuState(true);
            }
            else if (currentPage == MenuPage.Settings)
            {
                currentPage = MenuPage.Main;
            }
            else
            {
                SetMenuState(false);
            }
        }
    }

    private void SetMenuState(bool open)
    {
        isOpen = open;

        if (FPSController.LocalInstance != null)
        {
            FPSController.LocalInstance.SetMenuOpen(open);
        }
        else
        {
            Cursor.lockState = open ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = open;
        }
    }

    private void InitStyles()
    {
        if (stylesInitialized) return;

        darkTex = MakeTex(new Color(0.02f, 0.02f, 0.03f, 0.78f));
        panelTex = MakeTex(new Color(0.06f, 0.06f, 0.08f, 0.96f));
        columnTex = MakeTex(new Color(0.09f, 0.09f, 0.12f, 0.85f));
        buttonTex = MakeTex(new Color(0.16f, 0.14f, 0.15f, 1f));
        buttonHoverTex = MakeTex(new Color(0.32f, 0.12f, 0.12f, 1f));
        activeButtonTex = MakeTex(new Color(0.45f, 0.16f, 0.16f, 1f));

        overlayStyle = new GUIStyle();
        overlayStyle.normal.background = darkTex;

        panelStyle = new GUIStyle(GUI.skin.box);
        panelStyle.normal.background = panelTex;
        panelStyle.padding = new RectOffset(28, 28, 24, 24);

        columnBoxStyle = new GUIStyle(GUI.skin.box);
        columnBoxStyle.normal.background = columnTex;
        columnBoxStyle.padding = new RectOffset(20, 20, 18, 18);

        titleStyle = new GUIStyle(GUI.skin.label);
        titleStyle.fontSize = 26;
        titleStyle.fontStyle = FontStyle.Bold;
        titleStyle.alignment = TextAnchor.MiddleCenter;
        titleStyle.normal.textColor = new Color(0.92f, 0.88f, 0.85f);

        sectionStyle = new GUIStyle(GUI.skin.label);
        sectionStyle.fontSize = 16;
        sectionStyle.fontStyle = FontStyle.Bold;
        sectionStyle.normal.textColor = new Color(0.85f, 0.35f, 0.32f);

        labelStyle = new GUIStyle(GUI.skin.label);
        labelStyle.fontSize = 14;
        labelStyle.normal.textColor = new Color(0.88f, 0.88f, 0.90f);

        valueStyle = new GUIStyle(GUI.skin.label);
        valueStyle.fontSize = 14;
        valueStyle.fontStyle = FontStyle.Bold;
        valueStyle.alignment = TextAnchor.MiddleRight;
        valueStyle.normal.textColor = new Color(0.95f, 0.95f, 0.95f);

        buttonStyle = new GUIStyle(GUI.skin.button);
        buttonStyle.fontSize = 15;
        buttonStyle.fontStyle = FontStyle.Bold;
        buttonStyle.normal.background = buttonTex;
        buttonStyle.hover.background = buttonHoverTex;
        buttonStyle.active.background = buttonHoverTex;
        buttonStyle.normal.textColor = Color.white;
        buttonStyle.hover.textColor = Color.white;

        activeButtonStyle = new GUIStyle(buttonStyle);
        activeButtonStyle.normal.background = activeButtonTex;

        toggleStyle = new GUIStyle(GUI.skin.toggle);
        toggleStyle.fontSize = 14;
        toggleStyle.normal.textColor = new Color(0.88f, 0.88f, 0.90f);
        toggleStyle.onNormal.textColor = new Color(0.95f, 0.95f, 0.95f);

        stylesInitialized = true;
    }

    private Texture2D MakeTex(Color color)
    {
        Texture2D tex = new Texture2D(1, 1);
        tex.SetPixel(0, 0, color);
        tex.Apply();
        return tex;
    }

    void OnGUI()
    {
        if (!isOpen) return;
        InitStyles();

        GUI.Box(new Rect(0, 0, Screen.width, Screen.height), GUIContent.none, overlayStyle);

        if (currentPage == MenuPage.Main)
        {
            int panelHeight = 330;
            Rect panelRect = new Rect(
                (Screen.width - mainPanelWidth) * 0.5f,
                (Screen.height - panelHeight) * 0.5f,
                mainPanelWidth,
                panelHeight
            );

            GUILayout.BeginArea(panelRect, panelStyle);
            DrawMainMenu();
            GUILayout.EndArea();
        }
        else
        {
            float w = Screen.width * settingsWidthRatio;
            float h = Screen.height * settingsHeightRatio;
            Rect panelRect = new Rect(
                (Screen.width - w) * 0.5f,
                (Screen.height - h) * 0.5f,
                w,
                h
            );

            GUILayout.BeginArea(panelRect, panelStyle);
            DrawSettingsMenu();
            GUILayout.EndArea();
        }
    }

    private void DrawMainMenu()
    {
        GUILayout.Label("PAUSED", titleStyle);
        GUILayout.Space(20);

        if (GUILayout.Button("Resume", buttonStyle, GUILayout.Height(buttonHeight)))
            SetMenuState(false);

        GUILayout.Space(10);

        if (GUILayout.Button("Settings", buttonStyle, GUILayout.Height(buttonHeight)))
            currentPage = MenuPage.Settings;

        GUILayout.Space(10);

                if (GUILayout.Button("Leave Room", buttonStyle, GUILayout.Height(buttonHeight)))
        {
            isOpen = false;
            if (RelayManager.Instance != null)
                RelayManager.Instance.LeaveRoom();
            else if (NetworkManager.Singleton != null)
                NetworkManager.Singleton.Shutdown();

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        GUILayout.Space(10);

        if (GUILayout.Button("Quit Game", buttonStyle, GUILayout.Height(buttonHeight)))
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }

    private void DrawSettingsMenu()
    {
        GUILayout.Label("SETTINGS", titleStyle);
        GUILayout.Space(18);

        GUILayout.BeginHorizontal();

        // --- Left Column: Display Settings ---
        GUILayout.BeginVertical(columnBoxStyle, GUILayout.ExpandHeight(true), GUILayout.Width(Screen.width * settingsWidthRatio * 0.45f));
        DisplaySettings display = DisplaySettings.Instance;
        if (display != null)
        {
            GUILayout.Label("DISPLAY", sectionStyle);
            GUILayout.Space(12);

            bool vsync = GUILayout.Toggle(display.EnableVSync, "  Enable VSync", toggleStyle);
            if (vsync != display.EnableVSync) display.SetVSync(vsync);

            GUILayout.Space(12);

            if (!display.EnableVSync)
            {
                DrawLabelValueRow("FPS Limit", display.CurrentFpsPreset.ToString().Replace("FPS_", ""));
                GUILayout.Space(4);
                GUILayout.BeginHorizontal();
                DrawFpsButton(display, DisplaySettings.FpsPreset.FPS_30, "30");
                DrawFpsButton(display, DisplaySettings.FpsPreset.FPS_60, "60");
                DrawFpsButton(display, DisplaySettings.FpsPreset.FPS_90, "90");
                DrawFpsButton(display, DisplaySettings.FpsPreset.FPS_144, "144");
                DrawFpsButton(display, DisplaySettings.FpsPreset.FPS_165, "165");
                GUILayout.EndHorizontal();

                GUILayout.Space(14);
                DrawLabelValueRow("Custom FPS Limit", display.CustomFpsLimit.ToString());
                int customFps = Mathf.RoundToInt(GUILayout.HorizontalSlider(display.CustomFpsLimit, 24f, 240f));
                if (customFps != display.CustomFpsLimit)
                    display.SetCustomFpsLimit(customFps);
            }
            else
            {
                GUILayout.Label("FPS limit is locked to monitor refresh rate while VSync is enabled.", labelStyle);
            }

            GUILayout.Space(16);
            bool showFps = GUILayout.Toggle(display.ShowFpsCounter, "  Show FPS Counter", toggleStyle);
            if (showFps != display.ShowFpsCounter) display.SetShowFpsCounter(showFps);
                        GUILayout.Space(22);
            GUILayout.Label("INTERFACE", sectionStyle);
            GUILayout.Space(8);
            DrawLabelValueRow("Inventory Style", display.CurrentInventoryStyle.ToString());
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUIStyle legacyStyle = (display.CurrentInventoryStyle == DisplaySettings.InventoryStyle.Legacy) ? activeButtonStyle : buttonStyle;
            GUIStyle modernStyle = (display.CurrentInventoryStyle == DisplaySettings.InventoryStyle.Modern) ? activeButtonStyle : buttonStyle;
            if (GUILayout.Button("Legacy", legacyStyle, GUILayout.Height(32)))
                display.SetInventoryStyle(DisplaySettings.InventoryStyle.Legacy);
            if (GUILayout.Button("Modern", modernStyle, GUILayout.Height(32)))
                display.SetInventoryStyle(DisplaySettings.InventoryStyle.Modern);
            GUILayout.EndHorizontal();

        }
        else
        {
            GUILayout.Label("DisplaySettings not found in scene.", labelStyle);
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndVertical();

        GUILayout.Space(18);

        // --- Right Column: Camera & Controls ---
        GUILayout.BeginVertical(columnBoxStyle, GUILayout.ExpandHeight(true));
        FPSController fps = FPSController.LocalInstance;
        if (fps != null)
        {
            GUILayout.Label("CAMERA & CONTROLS", sectionStyle);
            GUILayout.Space(12);

            DrawLabelValueRow("Mouse Sensitivity", $"{fps.MouseSensitivity:F1}");
            float sens = GUILayout.HorizontalSlider(fps.MouseSensitivity, 0.2f, 10.0f);
            if (Math.Abs(sens - fps.MouseSensitivity) > 0.01f) fps.SetMouseSensitivity(sens);

            GUILayout.Space(12);
            bool invertY = GUILayout.Toggle(fps.InvertY, "  Invert Y-Axis", toggleStyle);
            if (invertY != fps.InvertY) fps.SetInvertY(invertY);

            GUILayout.Space(14);
            DrawLabelValueRow("Field of View (FOV)", $"{Mathf.RoundToInt(fps.FieldOfView)}");
            float fov = GUILayout.HorizontalSlider(fps.FieldOfView, 55f, 110f);
            if (Math.Abs(fov - fps.FieldOfView) > 0.5f) fps.SetFieldOfView(fov);

            GUILayout.Space(14);
            bool bob = GUILayout.Toggle(fps.EnableViewBobbing, "  View Bobbing", toggleStyle);
            if (bob != fps.EnableViewBobbing) fps.SetViewBobbing(bob);

            if (fps.EnableViewBobbing)
            {
                GUILayout.Space(8);
                DrawLabelValueRow("Bob Intensity", $"{fps.BobIntensity:F2}");
                float bobInt = GUILayout.HorizontalSlider(fps.BobIntensity, 0f, 1.5f);
                if (Math.Abs(bobInt - fps.BobIntensity) > 0.01f) fps.SetBobIntensity(bobInt);
            }

            GUILayout.Space(12);
            bool tilt = GUILayout.Toggle(fps.EnableStrafeTilt, "  Strafe Tilt", toggleStyle);
            if (tilt != fps.EnableStrafeTilt) fps.SetStrafeTilt(tilt);

            GUILayout.Space(14);
            DrawLabelValueRow("Sprint Mode", fps.CurrentSprintMode.ToString());
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUIStyle holdStyle = (fps.CurrentSprintMode == FPSController.SprintMode.Hold) ? activeButtonStyle : buttonStyle;
            GUIStyle toggleModeStyle = (fps.CurrentSprintMode == FPSController.SprintMode.Toggle) ? activeButtonStyle : buttonStyle;
            if (GUILayout.Button("Hold", holdStyle, GUILayout.Height(32)))
                fps.SetSprintMode(0);
            if (GUILayout.Button("Toggle", toggleModeStyle, GUILayout.Height(32)))
                fps.SetSprintMode(1);
            GUILayout.EndHorizontal();
        }
        else
        {
            GUILayout.Label("Spawn into the game to adjust camera & control settings.", labelStyle);
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndVertical();

        GUILayout.EndHorizontal();

        GUILayout.Space(16);

        GUILayout.BeginHorizontal();
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Back", buttonStyle, GUILayout.Width(220), GUILayout.Height(buttonHeight)))
            currentPage = MenuPage.Main;
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
    }

    private void DrawLabelValueRow(string label, string value)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, labelStyle);
        GUILayout.Label(value, valueStyle);
        GUILayout.EndHorizontal();
    }

    private void DrawFpsButton(DisplaySettings display, DisplaySettings.FpsPreset preset, string label)
    {
        GUIStyle style = (display.CurrentFpsPreset == preset) ? activeButtonStyle : buttonStyle;
        if (GUILayout.Button(label, style, GUILayout.Height(32)))
            display.SetFpsPreset(preset);
    }

    void OnDestroy()
    {
        if (darkTex != null) Destroy(darkTex);
        if (panelTex != null) Destroy(panelTex);
        if (columnTex != null) Destroy(columnTex);
        if (buttonTex != null) Destroy(buttonTex);
        if (buttonHoverTex != null) Destroy(buttonHoverTex);
        if (activeButtonTex != null) Destroy(activeButtonTex);
    }
}
