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
        public Image badge;
        public Text badgeText;
        public Image check;
        public Text playerName;
        public Outline nameOutline;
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
    [SerializeField] private Button readyButton;
    [SerializeField] private Image readyFrame;
    [SerializeField] private Text readyText;
    [SerializeField] private Text infoText;
    [SerializeField] private Text countdownText;
    [SerializeField] private Button codeButton;
    [SerializeField] private Text codeText;

    [Header("Chat")]
    [SerializeField] private CanvasGroup chat;
    [SerializeField] private RectTransform chatArea;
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
    [SerializeField] private Image[] wheelSegments = new Image[0];
    [SerializeField] private Image[] wheelIcons = new Image[0];
    [SerializeField] private Text[] wheelNames = new Text[0];
    [SerializeField] private Sprite[] danceIcons = new Sprite[0];
    [SerializeField] private Sprite[] voiceIcons = new Sprite[0];

    [Header("Colors")]
    [SerializeField] private Color freeColor = Color.white;
    [SerializeField] private Color choosingColor = new Color(0.902f, 0.525f, 0f);
    [SerializeField] private Color readyColor = new Color(0.169f, 0.635f, 0f);
    [SerializeField] private Color stopColor = new Color(0.773f, 0.047f, 0.047f);
    [SerializeField] private Color placeholderColor = new Color(0.773f, 0.047f, 0.047f);
    [SerializeField] private Color takenColor = new Color(0.467f, 0.467f, 0.467f);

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
    }

    void Update()
    {
        if (lobby == null)
        {
            if (LobbyManager.Instance == null) return;
            lobby = LobbyManager.Instance;
            lobby.Changed += Refresh;
            lobby.ChatReceived += AddChatLine;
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
        bool look = Input.GetMouseButton(1) && !typing && !wheel.activeSelf;
        FPSController.LocalInstance.SetCursorLocked(look);
    }

    private static bool BagOpen => InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;

    private void UpdateHints()
    {
        // The bag has its own hints in the same corner
        hintText.enabled = !BagOpen && !PauseMenuUI.IsOpen && !RulesUI.Watching;
        string common = $"[{Keys.Label(GameKey.Chat)}] chat   [{Keys.Label(GameKey.Voice)}] sounds   [{Keys.Label(GameKey.Dance)}] dance moves   [esc] menu";
        hintText.text = IsVisible
            ? $"[right mouse] look   [{Keys.Label(GameKey.View)}] camera   {common}"
            : $"[{Keys.Label(GameKey.Bag)}] bag   [{Keys.Label(GameKey.Flashlight)}] flashlight   {common}";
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
            Color myColor = owner.ready ? readyColor : choosingColor;
            Sprite portrait = lobby.characters[i].portrait;

            card.button.interactable = !taken && known && !me.ready;
            card.frame.color = mine ? myColor : freeColor;
            card.portrait.sprite = portrait;
            card.portrait.color = taken && !mine ? takenColor : portrait != null ? Color.white : placeholderColor;

            card.badge.gameObject.SetActive(taken);
            card.badge.color = mine ? myColor : new Color(0.357f, 0.357f, 0.357f);
            card.check.gameObject.SetActive(mine && owner.ready);
            card.badgeText.text = mine && owner.ready ? "" : owner.ready ? "x" : "...";

            card.playerName.gameObject.SetActive(taken);
            card.playerName.text = taken ? owner.name.ToString() : "";
            card.playerName.color = mine ? myColor : Color.black;
            card.nameOutline.effectColor = mine ? Color.black : new Color(0.96f, 0.96f, 0.96f);
        }

        bool ready = known && me.ready;
        readyButton.interactable = known && me.character >= 0;
        readyText.text = ready ? "UNREADY" : "READY";
        Color buttonColor = ready ? stopColor : readyColor;
        buttonColor.a = readyButton.interactable ? 1f : 0.35f;
        readyText.color = buttonColor;
        readyFrame.color = buttonColor;
        int needed = GameRules.Developing || GameRules.Instance == null ? 1 : GameRules.Instance.minPlayers;
        infoText.text = lobby.Count < needed ? $"waiting for {needed} players..." : ready ? "ready..." : "choose your character...";
    }

    private void UpdateTexts()
    {
        bool counting = MatchManager.Instance.CurrentState == MatchManager.MatchState.Countdown;
        countdownText.gameObject.SetActive(counting);
        if (counting) countdownText.text = $"start game in {Mathf.CeilToInt(MatchManager.Instance.CountdownTimer)}sec...";

        string code = RelayManager.Instance != null ? RelayManager.Instance.CurrentJoinCode : "";
        codeText.text = Time.unscaledTime < copiedUntil ? "COPIED!" : string.IsNullOrEmpty(code) ? "LOCAL ROOM" : $"ROOM CODE: {code}";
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
        else if (Keys.Down(GameKey.Chat) && !PauseMenuUI.IsOpen && !wheel.activeSelf && !BagOpen)
        {
            StartCoroutine(OpenChat());
        }

        bool visible = chatOpen || Time.unscaledTime < chatVisibleUntil;
        chat.alpha = Mathf.MoveTowards(chat.alpha, visible ? 1f : 0f, Time.unscaledDeltaTime * 4f);
        chat.blocksRaycasts = chatOpen;
    }

    private IEnumerator OpenChat()
    {
        chatOpen = true;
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
        RulesUI.Learned(1);
        lobby.SendChat(chatInput.text);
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

        int hovered = HoveredSegment(out bool center);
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
        center = radius < 100f;
        if (center || radius > 300f) return -1;
        float each = 360f / wheelSegments.Length;
        float angle = Mathf.Repeat(Mathf.Atan2(point.x, point.y) * Mathf.Rad2Deg + each * 0.5f, 360f);
        return Mathf.Min(wheelSegments.Length - 1, (int)(angle / each));
    }
}
