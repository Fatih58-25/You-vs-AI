using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Lobby overlay with character cards, ready button and room code. Chat, dance wheel and key hints also work during a match.</summary>
public class LobbyUI : MonoBehaviour
{
    [Serializable]
    public class Card
    {
        public Button button;
        public Image frame;
        public Image portrait;
        [Tooltip("Dark strip under the picture with the name.")]
        public Image strip;
        public Image check;
        public Text playerName;
    }

    /// <summary>One line in the list of players.</summary>
    [Serializable]
    public class Row
    {
        public GameObject row;
        public Image dot;
        public Text playerName;
        public Text state;
    }

    /// <summary>True while the player is in the lobby, false during a match.</summary>
    public static bool IsVisible { get; private set; }
    /// <summary>Typing or picking a dance, the other keys must do nothing then.</summary>
    public static bool UsesKeys => current != null && (current.typing || current.wheel.activeSelf);
    /// <summary>Escape closes the chat or the dance wheel first, not the pause menu behind it.</summary>
    public static bool UsesEscape => escapeFrame == Time.frameCount || (current != null && (current.chatOpen || current.wheel.activeSelf));

    [Header("Main")]
    [SerializeField] private GameObject root;
    [Tooltip("Cards, ready button and room code, hidden during a match.")]
    [SerializeField] private GameObject lobbyOnly;
    [SerializeField] private Text hintText;
    [SerializeField] private Card[] cards = new Card[0];
    [SerializeField] private Row[] rows = new Row[0];
    [SerializeField] private Text playersText;
    [SerializeField] private Button readyButton;
    [SerializeField] private Image readyBox;
    [SerializeField] private Text readyText;
    [SerializeField] private Text infoText;
    [SerializeField] private Text countdownText;
    [SerializeField] private Button codeButton;
    [SerializeField] private Text codeText;

    [Header("Chat")]
    [SerializeField] private CanvasGroup chat;
    [SerializeField] private RectTransform chatArea;
    [Tooltip("Grows with the messages while the chat is only shown for a moment.")]
    [SerializeField] private RectTransform chatBox;
    [SerializeField] private GameObject chatInputRow;
    [SerializeField] private Text chatOwnName;
    [SerializeField] private InputField chatInput;
    [SerializeField] private Button chatSend;
    [SerializeField] private ScrollRect chatScroll;
    [SerializeField] private RectTransform chatLine;
    [SerializeField] private Color[] nameColors = new Color[0];

    [Header("Dance Wheel")]
    [SerializeField] private GameObject wheel;
    [SerializeField] private RectTransform wheelCenter;
    [SerializeField] private Image wheelClose;
    [SerializeField] private Image[] wheelSegments = new Image[0];
    [SerializeField] private Image[] wheelIcons = new Image[0];
    [SerializeField] private Text[] wheelNames = new Text[0];
    [SerializeField] private Sprite[] danceIcons = new Sprite[0];
    [SerializeField] private Sprite[] voiceIcons = new Sprite[0];

    [Header("Colors")]
    [SerializeField] private Color freeColor = new Color(1f, 1f, 1f, 0.16f);
    [SerializeField] private Color choosingColor = new Color(0.93f, 0.6f, 0.16f);
    [SerializeField] private Color readyColor = new Color(0.36f, 0.72f, 0.3f);
    [SerializeField] private Color takenColor = new Color(0.3f, 0.3f, 0.32f);
    [SerializeField] private Color buttonColor = new Color(0.72f, 0.1f, 0.09f);
    [SerializeField] private Color buttonOffColor = new Color(0.16f, 0.16f, 0.18f);

    private const float ChatStaysSeconds = 6f;
    private const int MaxChatLines = 50;

    private static LobbyUI current;
    private static int escapeFrame = -1;

    private readonly Queue<GameObject> chatLines = new Queue<GameObject>();
    private LobbyManager lobby;
    private bool chatOpen;
    private bool typing; // the text field has the keyboard
    private float chatVisibleUntil;
    private float copiedUntil;
    private float typingSince;
    private float chatFullHeight;
    private float wheelOpenedAt;
    private bool voiceWheel;
    private static readonly string[] DanceNames = { "belly dance", "locking", "drop", "snake", "groove", "thriller" };
    private static readonly string[] VoiceNames = { "hey!", "laugh", "scream", "whistle", "cough", "help" };

    void Awake()
    {
        current = this;
        root.SetActive(false);
        lobbyOnly.SetActive(false);
        wheel.SetActive(false);
        chatInputRow.SetActive(false);
        chatLine.gameObject.SetActive(false);
        chat.alpha = 0f;
        chatFullHeight = chatBox.sizeDelta.y;

        for (int i = 0; i < cards.Length; i++)
        {
            int character = i;
            cards[i].button.onClick.AddListener(() => lobby.SelectCharacter(character));
        }
        readyButton.onClick.AddListener(() => lobby.SetReady(!(lobby.TryGetLocal(out LobbyManager.Player me) && me.ready)));
        codeButton.onClick.AddListener(CopyCode);
        chatSend.onClick.AddListener(SendChat);
    }

    void OnDestroy()
    {
        if (current == this) current = null;
        IsVisible = false;
        if (lobby == null) return;
        lobby.Changed -= Refresh;
        lobby.ChatReceived -= AddChatLine;
        lobby.SystemMessageReceived -= AddSystemLine;
    }

    void Update()
    {
        if (lobby == null)
        {
            if (LobbyManager.Instance == null) return;
            lobby = LobbyManager.Instance;
            lobby.Changed += Refresh;
            lobby.ChatReceived += AddChatLine;
            lobby.SystemMessageReceived += AddSystemLine;
        }

        bool show = lobby.IsSpawned && FPSController.LocalInstance != null && MatchManager.Instance != null;
        if (root.activeSelf != show) root.SetActive(show);
        if (!show) return;

        bool inLobby = MatchManager.Instance.CurrentState == MatchManager.MatchState.Lobby ||
                       MatchManager.Instance.CurrentState == MatchManager.MatchState.Countdown;
        if (inLobby != IsVisible) SetLobbyVisible(inLobby);

        // A button that was clicked must not be pressed again by the jump key
        UnityEngine.EventSystems.EventSystem events = UnityEngine.EventSystems.EventSystem.current;
        if (!typing && events != null && events.currentSelectedGameObject != null) events.SetSelectedGameObject(null);

        if (IsVisible) UpdateTexts();
        UpdateHints();
        UpdateChat();
        UpdateWheel();
        UpdateCursor();
    }

    private void SetLobbyVisible(bool show)
    {
        IsVisible = show;
        lobbyOnly.SetActive(show);
        CloseChat();
        CloseWheel();
        if (show)
        {
            if (InventoryManager.LocalInstance != null) InventoryManager.LocalInstance.SetInventoryOpen(false);
            Refresh();
        }
        else if (!PauseMenuUI.IsOpen)
        {
            FPSController.LocalInstance.SetCursorLocked(true);
        }
    }

    /// <summary>In the lobby the mouse belongs to the menu, holding the right button looks around. Walking always works.</summary>
    private void UpdateCursor()
    {
        if (!IsVisible || PauseMenuUI.IsOpen) return;
        bool look = Input.GetMouseButton(1) && !typing && !wheel.activeSelf; // turns around the own character
        FPSController.LocalInstance.SetCursorLocked(look);
    }

    private static bool BagOpen => InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;

    private void UpdateHints()
    {
        // The bag has its own hints in the same corner
        hintText.enabled = !BagOpen && !PauseMenuUI.IsOpen && !RulesUI.Watching && !RulesUI.MatchOver;
        string sounds = $"[{Keys.Label(GameKey.Voice)}] sounds   ", dances = $"[{Keys.Label(GameKey.Dance)}] dance moves   ", chatKey = $"[{Keys.Label(GameKey.Chat)}] chat   ";
        PlayerCharacter me = PlayerCharacter.Local;
        // Only what still works for prisoners and the dead
        hintText.text = IsVisible ? $"[right mouse] look   {chatKey}{sounds}{dances}[esc] menu"
            : GameRules.LocalIsFree ? $"[{Keys.Label(GameKey.Bag)}] bag   [{Keys.Label(GameKey.Flashlight)}] flashlight   {chatKey}{sounds}{dances}[esc] menu"
            : $"{(me != null && me.CanSpeak ? sounds : "")}[esc] menu";
    }

    // --- Cards and ready ---

    private void Refresh()
    {
        if (!IsVisible) return;
        bool known = lobby.TryGetLocal(out LobbyManager.Player me);

        for (int i = 0; i < cards.Length; i++)
        {
            Card card = cards[i];
            bool exists = i < lobby.characters.Length;
            card.button.gameObject.SetActive(exists);
            if (!exists) continue;

            bool taken = lobby.TryGetOwner(i, out LobbyManager.Player owner);
            bool mine = taken && owner.clientId == me.clientId && known;
            Color state = owner.ready ? readyColor : choosingColor;
            Sprite portrait = lobby.characters[i].portrait;

            card.button.interactable = !taken && known && !me.ready;
            card.frame.color = mine ? state : freeColor;
            card.portrait.sprite = portrait;
            card.portrait.color = taken && !mine ? takenColor : Color.white;
            card.check.gameObject.SetActive(taken && owner.ready);
            card.playerName.text = taken ? owner.name.ToString() : lobby.characters[i].name.ToLowerInvariant();
            card.playerName.color = mine ? Color.white : taken ? new Color(1f, 1f, 1f, 0.85f) : new Color(1f, 1f, 1f, 0.45f);
            card.strip.color = mine ? new Color(state.r * 0.45f, state.g * 0.45f, state.b * 0.45f, 0.95f) : new Color(0f, 0f, 0f, 0.72f);
        }

        // Everyone in the room
        playersText.text = $"players   {lobby.Count}/{lobby.maxPlayers}";
        for (int i = 0; i < rows.Length; i++)
        {
            bool used = i < lobby.Count;
            rows[i].row.SetActive(used);
            if (!used) continue;
            LobbyManager.Player player = lobby.Get(i);
            Color state = player.ready ? readyColor : choosingColor;
            rows[i].dot.color = state;
            rows[i].playerName.text = player.name.ToString();
            rows[i].state.text = player.ready ? "ready" : player.character < 0 ? "choosing" : "not ready";
            rows[i].state.color = state;
        }

        bool ready = known && me.ready, chosen = known && me.character >= 0;
        readyButton.interactable = chosen;
        // The button says what a click does
        readyBox.color = ready ? buttonColor : chosen ? new Color(readyColor.r * 0.75f, readyColor.g * 0.75f, readyColor.b * 0.75f) : buttonOffColor;
        readyText.text = ready ? "unready" : chosen ? "ready" : "choose a character";
        readyText.color = new Color(1f, 1f, 1f, chosen ? 1f : 0.45f);
        int needed = GameRules.Developing || GameRules.Instance == null ? 1 : GameRules.Instance.minPlayers;
        infoText.text = lobby.Count < needed ? $"waiting for {needed - lobby.Count} more" : ready ? "click again to change your character" : chosen ? "the game starts when everyone is ready" : "";
    }

    private void UpdateTexts()
    {
        bool counting = MatchManager.Instance.CurrentState == MatchManager.MatchState.Countdown;
        countdownText.gameObject.SetActive(counting);
        if (counting) countdownText.text = $"the game starts in {Mathf.CeilToInt(MatchManager.Instance.CountdownTimer)}";

        string code = RelayManager.Instance != null ? RelayManager.Instance.CurrentJoinCode : "";
        codeText.text = Time.unscaledTime < copiedUntil ? "copied" : string.IsNullOrEmpty(code) ? "LAN room" : code;
    }

    private void CopyCode()
    {
        if (RelayManager.Instance == null || string.IsNullOrEmpty(RelayManager.Instance.CurrentJoinCode)) return;
        GUIUtility.systemCopyBuffer = RelayManager.Instance.CurrentJoinCode;
        copiedUntil = Time.unscaledTime + 1.2f;
    }

    // --- Chat ---

    private void UpdateChat()
    {
        // Clicking into the text field gives it the keyboard again
        if (chatOpen && !typing && chatInput.isFocused) StartTyping();

        bool escape = Input.GetKeyDown(KeyCode.Escape);
        if (typing)
        {
            bool enter = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
            bool clickedOutside = Input.GetMouseButtonDown(0) && !RectTransformUtility.RectangleContainsScreenPoint(chatArea, Input.mousePosition, null);
            if (escape)
            {
                escapeFrame = Time.frameCount;
                CloseChat();
            }
            else if (enter && string.IsNullOrWhiteSpace(chatInput.text)) CloseChat(); // enter without text closes the chat
            else if (enter) SendChat();
            else if (clickedOutside) StopTyping(); // back to the game, the chat stays open
        }
        else if (chatOpen)
        {
            if (escape)
            {
                escapeFrame = Time.frameCount;
                CloseChat();
            }
            else if (Keys.Down(GameKey.Chat)) CloseChat();
            else if (Input.GetKeyDown(KeyCode.Return)) StartCoroutine(FocusChat());
        }
        else if (Keys.Down(GameKey.Chat) && !PauseMenuUI.IsOpen && !wheel.activeSelf && !BagOpen && !RulesUI.MatchOver && !RulesUI.Watching && (IsVisible || GameRules.LocalIsFree))
        {
            StartCoroutine(OpenChat());
        }

        bool visible = chatOpen || Time.unscaledTime < chatVisibleUntil;
        chat.alpha = Mathf.MoveTowards(chat.alpha, visible ? 1f : 0f, Time.unscaledDeltaTime * 4f);
        chat.blocksRaycasts = chatOpen;

        // Nobody looks at it any more: the next message starts with an empty popup
        if (!visible && chat.alpha <= 0f) ShowLines(false);
        float height = chatOpen ? chatFullHeight : Mathf.Clamp(chatScroll.content.rect.height, 0f, chatFullHeight);
        if (!Mathf.Approximately(chatBox.sizeDelta.y, height)) chatBox.sizeDelta = new Vector2(chatBox.sizeDelta.x, height);
    }

    private void ShowLines(bool on)
    {
        foreach (GameObject line in chatLines) if (line.activeSelf != on) line.SetActive(on);
    }

    private IEnumerator OpenChat()
    {
        chatOpen = true;
        ShowLines(true);
        StartCoroutine(ScrollToEnd());
        chatInputRow.SetActive(true);
        chatOwnName.text = lobby.TryGetLocal(out LobbyManager.Player me) ? $"{me.name}:" : "";
        return FocusChat();
    }

    private IEnumerator FocusChat()
    {
        StartTyping();
        yield return null; // otherwise the T lands in the text field
        if (typing) chatInput.ActivateInputField();
    }

    private void StartTyping()
    {
        typing = true;
        typingSince = Time.unscaledTime;
        FPSController.LocalInstance.SetMenuOpen(true);
    }

    private void StopTyping()
    {
        if (!typing) return;
        typing = false;
        chatInput.DeactivateInputField();
        if (FPSController.LocalInstance != null && !PauseMenuUI.IsOpen) FPSController.LocalInstance.SetMenuOpen(false);
    }

    private void CloseChat()
    {
        if (!chatOpen) return;
        StopTyping();
        chatOpen = false;
        chatInput.text = "";
        chatInputRow.SetActive(false);
        chatVisibleUntil = 0f;
    }

    private void SendChat()
{
    string text = chatInput.text;
    if (!string.IsNullOrWhiteSpace(text) && !text.TrimStart().StartsWith("/"))
        RulesUI.Learned(1);
    lobby.SendChat(text, Time.unscaledTime - typingSince);
    typingSince = Time.unscaledTime;
    chatInput.text = "";
    chatInput.ActivateInputField();
}


    private void AddChatLine(ulong clientId, string message)
    {
        if (!lobby.TryGet(clientId, out LobbyManager.Player player)) return;

        RectTransform line = Instantiate(chatLine, chatLine.parent);
        Text[] texts = line.GetComponentsInChildren<Text>(true);
        texts[0].text = $"{player.name}:";
        texts[0].color = NameColor(clientId);
        texts[1].text = message;
        line.gameObject.SetActive(true);

        chatLines.Enqueue(line.gameObject);
        if (chatLines.Count > MaxChatLines) Destroy(chatLines.Dequeue());

        chatVisibleUntil = Time.unscaledTime + ChatStaysSeconds;
        StartCoroutine(ScrollToEnd());
    }

    private void AddSystemLine(string message)
{
    RectTransform line = Instantiate(chatLine, chatLine.parent);
    Text[] texts = line.GetComponentsInChildren<Text>(true);

    // İsim kutusunu kapat, mesajı sol hizadan başlat ve etiketi Rich Text ile içine yaz
    string hex = ColorUtility.ToHtmlStringRGB(choosingColor);
    texts[0].gameObject.SetActive(false);
    texts[1].supportRichText = true;
    texts[1].text = $"<color=#{hex}>[system]</color> {message}";

    RectTransform msgRect = texts[1].rectTransform;
    RectTransform nameRect = texts[0].rectTransform;
    msgRect.offsetMin = new Vector2(nameRect.offsetMin.x, msgRect.offsetMin.y);

    line.gameObject.SetActive(true);

    chatLines.Enqueue(line.gameObject);
    if (chatLines.Count > MaxChatLines) Destroy(chatLines.Dequeue());

    chatVisibleUntil = Time.unscaledTime + ChatStaysSeconds;
    StartCoroutine(ScrollToEnd());
}


    private Color NameColor(ulong clientId)
    {
        if (lobby.TryGetLocal(out LobbyManager.Player me) && me.clientId == clientId) return readyColor;
        for (int i = 0; i < lobby.Count; i++)
            if (lobby.Get(i).clientId == clientId && nameColors.Length > 0) return nameColors[i % nameColors.Length];
        return Color.white;
    }

    private IEnumerator ScrollToEnd()
    {
        yield return new WaitForEndOfFrame();
        chatScroll.verticalNormalizedPosition = 0f;
    }

    // --- Wheel for dances and sounds ---

    private GameKey WheelKey => voiceWheel ? GameKey.Voice : GameKey.Dance;

    /// <summary>Tap the key: wheel stays open, click a segment. Hold it: release over a segment.</summary>
    private void UpdateWheel()
    {
        if (!wheel.activeSelf)
        {
            if (!Keys.Down(GameKey.Dance) && !Keys.Down(GameKey.Voice)) return;
            if (typing || PauseMenuUI.IsOpen || BagOpen || RulesUI.Watching) return;
            voiceWheel = Keys.Down(GameKey.Voice);
            PlayerCharacter me = PlayerCharacter.Local;
            if (RulesUI.MatchOver || me == null || !(voiceWheel ? me.CanSpeak : me.CanDance)) return;
            for (int i = 0; i < wheelIcons.Length; i++)
            {
                wheelIcons[i].sprite = (voiceWheel ? voiceIcons : danceIcons)[i];
                wheelNames[i].text = (voiceWheel ? VoiceNames : DanceNames)[i];
            }
            wheel.SetActive(true);
            FPSController.LocalInstance.SetCursorLocked(false);
            wheelOpenedAt = Time.unscaledTime;
            return;
        }

        if (RulesUI.MatchOver)
        {
            CloseWheel();
            return;
        }
        int hovered = HoveredSegment(out bool center);
        wheelClose.color = new Color(wheelClose.color.r, wheelClose.color.g, wheelClose.color.b, center ? 0.65f : 0.3f);
        for (int i = 0; i < wheelSegments.Length; i++)
        {
            Color color = wheelSegments[i].color;
            color.a = i == hovered ? 0.65f : 0.3f;
            wheelSegments[i].color = color;
        }

        bool heldAndReleased = Keys.Up(WheelKey) && Time.unscaledTime - wheelOpenedAt > 0.3f;
        bool clicked = Input.GetMouseButtonDown(0);
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            escapeFrame = Time.frameCount;
            CloseWheel();
        }
        else if (hovered >= 0 && (clicked || heldAndReleased))
        {
            if (PlayerCharacter.Local != null)
            {
                if (voiceWheel) PlayerCharacter.Local.Voice(hovered);
                else PlayerCharacter.Local.Dance(hovered);
            }
            CloseWheel();
        }
        else if ((clicked && center) || heldAndReleased || Keys.Down(WheelKey))
        {
            CloseWheel();
        }
    }

    private void CloseWheel()
    {
        if (!wheel.activeSelf) return;
        wheel.SetActive(false);
        // During a match the mouse looks around again
        if (!IsVisible && FPSController.LocalInstance != null && !PauseMenuUI.IsOpen) FPSController.LocalInstance.SetCursorLocked(true);
    }

    /// <summary>Clockwise from the top, -1 = none.</summary>
    private int HoveredSegment(out bool center)
    {
        RectTransformUtility.ScreenPointToLocalPointInRectangle(wheelCenter, Input.mousePosition, null, out Vector2 point);
        float radius = point.magnitude;
        center = radius < 88f;
        if (radius < 100f || radius > 300f) return -1;
        float each = 360f / wheelSegments.Length;
        float angle = Mathf.Repeat(Mathf.Atan2(point.x, point.y) * Mathf.Rad2Deg + each * 0.5f, 360f);
        return Mathf.Min(wheelSegments.Length - 1, (int)(angle / each));
    }
}
