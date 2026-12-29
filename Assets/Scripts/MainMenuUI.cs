using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Main menu: name, create/join a room by code, or pick a LAN room from a live list.</summary>
public class MainMenuUI : MonoBehaviour
{
    [Tooltip("Everything except the background, hidden while the [esc] menu is open.")]
    [SerializeField] private CanvasGroup content;
    [SerializeField] private InputField nameField;
    [SerializeField] private InputField codeField;
    [SerializeField] private Button createButton;
    [SerializeField] private Button joinButton;
    [SerializeField] private Button settingsButton;
    [SerializeField] private Toggle lanToggle;
    [SerializeField] private Text messageText;

    private Text createLabel;
    private GameObject orObject;
    private GameObject panelObject;
    private Canvas parentCanvas;

    private bool IsLanMode => lanToggle != null && lanToggle.isOn;

    // OnGUI resources & state
    private const float ViewHeight = 1024f;
    private Texture2D whiteTex;
    private GUIStyle headerStyle;
    private GUIStyle statusStyle;
    private GUIStyle emptyStyle;
    private GUIStyle emptySubStyle;
    private GUIStyle roomNameStyle;
    private GUIStyle roomMetaStyle;
    private GUIStyle hostBtnStyle;
    private GUIStyle errorStyle;
    private float listScrollY;

    void Start()
    {
        nameField.text = GameFlow.PlayerName;
        codeField.onValidateInput += (text, index, c) => char.ToUpperInvariant(c);
        codeField.onSubmit.AddListener(_ => Join());
        createButton.onClick.AddListener(Create);
        joinButton.onClick.AddListener(Join);

        if (settingsButton != null)
            settingsButton.onClick.AddListener(PauseMenuUI.OpenSettings);

        createLabel = createButton.GetComponentInChildren<Text>(true);
        parentCanvas = GetComponentInParent<Canvas>();

        if (content != null)
        {
            Transform orTf = content.transform.Find("Or");
            if (orTf != null) orObject = orTf.gameObject;

            Transform panelTf = content.transform.Find("Panel");
            if (panelTf != null) panelObject = panelTf.gameObject;
        }

        if (lanToggle != null)
        {
            lanToggle.SetIsOnWithoutNotify(PlayerPrefs.GetInt("MainMenu_LanMode", 0) == 1);
            lanToggle.onValueChanged.AddListener(on =>
            {
                PlayerPrefs.SetInt("MainMenu_LanMode", on ? 1 : 0);
                PlayerPrefs.Save();
                if (messageText != null) messageText.text = string.Empty;
                listScrollY = 0f;
                RefreshModeUI();
            });
        }

        RefreshModeUI();

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void Update()
    {
        content.alpha = Mathf.MoveTowards(content.alpha, PauseMenuUI.IsOpen ? 0f : 1f, Time.unscaledDeltaTime * 8f);
        content.blocksRaycasts = !PauseMenuUI.IsOpen;

        if (GameFlow.Instance == null || string.IsNullOrEmpty(GameFlow.Instance.MenuMessage)) return;
        if (messageText != null) messageText.text = GameFlow.Instance.MenuMessage;
        GameFlow.Instance.MenuMessage = string.Empty;
    }

    private void RefreshModeUI()
    {
        bool lan = IsLanMode;

        if (createButton != null) createButton.gameObject.SetActive(!lan);
        if (joinButton != null) joinButton.gameObject.SetActive(!lan);
        if (codeField != null) codeField.gameObject.SetActive(!lan);
        if (settingsButton != null) settingsButton.gameObject.SetActive(!lan);
        if (orObject != null) orObject.SetActive(!lan);
        if (panelObject != null) panelObject.SetActive(!lan);
        if (messageText != null) messageText.gameObject.SetActive(!lan);

        if (lan) LanDiscovery.Instance?.StartListening();
        else LanDiscovery.StopListeningIfExists();
    }

    private void Create()
    {
        // lanToggle bağlı değilse Shift + tıklama ile LAN yedek olarak çalışır
        bool lan = lanToggle != null
            ? lanToggle.isOn
            : (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));

        if (SaveName()) GameFlow.Instance.CreateRoom(lan);
    }

    private void Join()
    {
        if (!SaveName()) return;

        string target = codeField.text.Trim();
        if (string.IsNullOrEmpty(target))
        {
            if (messageText != null) messageText.text = "enter the room code";
            return;
        }

        GameFlow.Instance.JoinRoom(target);
    }

    private bool SaveName()
    {
        if (messageText != null) messageText.text = string.Empty;
        string playerName = nameField.text.Trim();
        if (playerName.Length == 0)
        {
            if (messageText != null) messageText.text = "type your name first";
            nameField.ActivateInputField();
            return false;
        }
        GameFlow.PlayerName = playerName;
        return true;
    }

    // --- Minecraft-style LAN room list (no extra Canvas setup needed) ---

    void OnGUI()
    {
        if (!IsLanMode || PauseMenuUI.IsOpen) return;
        if (GameFlow.Instance != null && GameFlow.Instance.IsBusy) return;

        EnsureResources();

        float scale = Screen.height / ViewHeight;
        float viewW = Screen.width / scale;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        float panelW = 540f;
        float panelH = 385f;
        float panelX = (viewW - panelW) * 0.5f;
        float panelY = GetPanelTopY(scale, panelH);

        Rect panelRect = new Rect(panelX, panelY, panelW, panelH);
        DrawRect(panelRect, new Color(0.03f, 0.03f, 0.04f, 0.88f));
        DrawBorder(panelRect, new Color(0.9f, 0.9f, 0.92f, 0.72f), 1.5f);

        // Header
        float padX = 24f;
        GUI.Label(new Rect(panelX + padX, panelY + 14f, 220f, 34f), "LAN ROOMS", headerStyle);
        string dots = new string('.', 1 + (Mathf.FloorToInt(Time.unscaledTime * 2f) % 3));
        GUI.Label(new Rect(panelX + panelW - padX - 200f, panelY + 18f, 200f, 26f), $"scanning{dots}", statusStyle);
        DrawRect(new Rect(panelX + padX, panelY + 54f, panelW - padX * 2f, 1f), new Color(1f, 1f, 1f, 0.25f));

        // Room list area
        Rect listRect = new Rect(panelX + padX, panelY + 68f, panelW - padX * 2f, 212f);
        LanDiscovery discovery = LanDiscovery.Instance;
        IReadOnlyList<LanDiscovery.RoomInfo> rooms = discovery != null ? discovery.Rooms : null;

        if (rooms == null || rooms.Count == 0)
        {
            GUI.Label(new Rect(listRect.x, listRect.y + 62f, listRect.width, 34f), "no rooms found on your Wi-Fi", emptyStyle);
            GUI.Label(new Rect(listRect.x, listRect.y + 98f, listRect.width, 28f), "open a room with HOST LAN below", emptySubStyle);
        }
        else
        {
            float rowH = 50f;
            float rowGap = 8f;
            float contentH = rooms.Count * rowH + Mathf.Max(0, rooms.Count - 1) * rowGap;
            float maxScroll = Mathf.Max(0f, contentH - listRect.height);

            Event e = Event.current;
            if (maxScroll > 0f && e.type == EventType.ScrollWheel && listRect.Contains(e.mousePosition))
            {
                listScrollY = Mathf.Clamp(listScrollY + e.delta.y * 28f, 0f, maxScroll);
                e.Use();
            }
            listScrollY = Mathf.Clamp(listScrollY, 0f, maxScroll);

            GUI.BeginGroup(listRect);
            Vector2 localMouse = Event.current.mousePosition;

            for (int i = 0; i < rooms.Count; i++)
            {
                LanDiscovery.RoomInfo room = rooms[i];
                float y = i * (rowH + rowGap) - listScrollY;
                if (y + rowH < 0f || y > listRect.height) continue;

                Rect row = new Rect(0f, y, listRect.width, rowH);
                bool hover = row.Contains(localMouse);

                DrawRect(row, hover ? new Color(0.20f, 0.20f, 0.23f, 0.96f) : new Color(0.08f, 0.08f, 0.09f, 0.92f));
                DrawBorder(row, hover ? Color.white : new Color(0.75f, 0.75f, 0.78f, 0.65f), hover ? 2f : 1f);

                GUI.Label(new Rect(row.x + 16f, row.y, row.width - 130f, row.height), room.hostName, roomNameStyle);

                string rightText = hover ? "JOIN" : $"{room.players}/{room.maxPlayers}";
                roomMetaStyle.normal.textColor = hover ? Color.white : new Color(0.78f, 0.78f, 0.80f, 0.9f);
                GUI.Label(new Rect(row.xMax - 110f, row.y, 94f, row.height), rightText, roomMetaStyle);

                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    if (SaveName() && GameFlow.Instance != null)
                        GameFlow.Instance.JoinRoom(room.ip);
                }
            }

            GUI.EndGroup();
        }

        // Error/status message (e.g. "type your name first")
        string err = messageText != null ? messageText.text : string.Empty;
        if (!string.IsNullOrEmpty(err))
        {
            GUI.Label(new Rect(panelX + padX, panelY + panelH - 96f, panelW - padX * 2f, 26f), err, errorStyle);
        }

        // Divider + Host button
        DrawRect(new Rect(panelX + padX, panelY + panelH - 66f, panelW - padX * 2f, 1f), new Color(1f, 1f, 1f, 0.25f));

        float btnW = 220f;
        float btnH = 42f;
        Rect hostRect = new Rect(panelX + (panelW - btnW) * 0.5f, panelY + panelH - 54f, btnW, btnH);
        bool hostHover = hostRect.Contains(Event.current.mousePosition);

        DrawRect(hostRect, hostHover ? new Color(0.22f, 0.22f, 0.25f, 0.96f) : new Color(0.05f, 0.05f, 0.06f, 0.95f));
        DrawBorder(hostRect, hostHover ? Color.white : new Color(0.9f, 0.9f, 0.92f, 0.85f), hostHover ? 2f : 1.5f);
        GUI.Label(hostRect, "HOST LAN", hostBtnStyle);

        if (GUI.Button(hostRect, GUIContent.none, GUIStyle.none))
        {
            if (SaveName() && GameFlow.Instance != null)
                GameFlow.Instance.CreateRoom(true);
        }
    }

    private float GetPanelTopY(float scale, float panelH)
    {
        if (lanToggle != null && lanToggle.TryGetComponent(out RectTransform rt))
        {
            Vector3[] corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            Camera cam = (parentCanvas != null && parentCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                ? parentCanvas.worldCamera
                : null;
            Vector2 screenBottom = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
            float guiBottom = (Screen.height - screenBottom.y) / scale;
            return Mathf.Clamp(guiBottom + 24f, 180f, ViewHeight - panelH - 64f);
        }

        return ViewHeight * 0.42f;
    }

    private void EnsureResources()
    {
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }

        if (headerStyle != null) return;

        Font uiFont = null;
        if (createLabel != null && createLabel.font != null) uiFont = createLabel.font;
        else if (nameField != null && nameField.textComponent != null) uiFont = nameField.textComponent.font;

        headerStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 24, alignment = TextAnchor.MiddleLeft };
        headerStyle.normal.textColor = Color.white;

        statusStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 15, alignment = TextAnchor.MiddleRight };
        statusStyle.normal.textColor = new Color(0.75f, 0.75f, 0.78f, 0.85f);

        emptyStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 19, alignment = TextAnchor.MiddleCenter };
        emptyStyle.normal.textColor = new Color(0.88f, 0.88f, 0.90f, 0.9f);

        emptySubStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 14, alignment = TextAnchor.MiddleCenter };
        emptySubStyle.normal.textColor = new Color(0.62f, 0.62f, 0.65f, 0.85f);

        roomNameStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 20, alignment = TextAnchor.MiddleLeft };
        roomNameStyle.normal.textColor = Color.white;

        roomMetaStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 16, alignment = TextAnchor.MiddleRight };
        roomMetaStyle.normal.textColor = new Color(0.78f, 0.78f, 0.80f, 0.9f);

        hostBtnStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 20, alignment = TextAnchor.MiddleCenter };
        hostBtnStyle.normal.textColor = Color.white;

        errorStyle = new GUIStyle(GUI.skin.label) { font = uiFont, fontSize = 15, alignment = TextAnchor.MiddleCenter };
        errorStyle.normal.textColor = new Color(0.95f, 0.35f, 0.35f, 1f);
    }

    private void DrawRect(Rect r, Color col)
    {
        GUI.color = col;
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;
    }

    private void DrawBorder(Rect r, Color col, float thickness)
    {
        DrawRect(new Rect(r.x, r.y, r.width, thickness), col);
        DrawRect(new Rect(r.x, r.yMax - thickness, r.width, thickness), col);
        DrawRect(new Rect(r.x, r.y, thickness, r.height), col);
        DrawRect(new Rect(r.xMax - thickness, r.y, thickness, r.height), col);
    }

    void OnDestroy()
    {
        LanDiscovery.StopListeningIfExists();
        if (whiteTex != null) Destroy(whiteTex);
    }
}
