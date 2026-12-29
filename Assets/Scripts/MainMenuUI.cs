using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Main menu: name, then either online (create a room or join with a code) or LAN (rooms in the same network, or host one).</summary>
public class MainMenuUI : MonoBehaviour
{
    /// <summary>One room in the LAN list.</summary>
    [Serializable]
    public class RoomRow
    {
        public Button button;
        public Text hostName;
        public Text players;
    }

    [Tooltip("Everything except the background, hidden while the [esc] menu is open.")]
    [SerializeField] private CanvasGroup content;
    [SerializeField] private InputField nameField;
    [SerializeField] private Button settingsButton;
    [SerializeField] private Text messageText;

    [Header("Tabs")]
    [SerializeField] private Button onlineTab;
    [SerializeField] private Button lanTab;
    [SerializeField] private Image onlineLine;
    [SerializeField] private Image lanLine;
    [SerializeField] private GameObject onlinePage;
    [SerializeField] private GameObject lanPage;

    [Header("Online")]
    [SerializeField] private Button createButton;
    [SerializeField] private InputField codeField;
    [SerializeField] private Button joinButton;

    [Header("LAN")]
    [SerializeField] private Button hostLanButton;
    [SerializeField] private RectTransform roomList;
    [Tooltip("Copied for every room.")]
    [SerializeField] private RoomRow roomRow;
    [SerializeField] private Text searchingText;
    [SerializeField] private GameObject emptyHint;

    private static readonly Color TabOn = Color.white, TabOff = new Color(1f, 1f, 1f, 0.4f);
    private readonly List<RoomRow> rows = new List<RoomRow>();
    private bool lan;
    private float nextList;

    void Start()
    {
        nameField.text = GameFlow.PlayerName;
        codeField.onValidateInput += (text, index, c) => char.ToUpperInvariant(c);
        codeField.onSubmit.AddListener(_ => Join());
        createButton.onClick.AddListener(() => Create(false));
        hostLanButton.onClick.AddListener(() => Create(true));
        joinButton.onClick.AddListener(Join);
        settingsButton.onClick.AddListener(PauseMenuUI.OpenSettings);
        onlineTab.onClick.AddListener(() => ShowTab(false));
        lanTab.onClick.AddListener(() => ShowTab(true));
        roomRow.button.gameObject.SetActive(false);
        ShowTab(PlayerPrefs.GetInt("MainMenu_LanMode", 0) == 1);

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void OnDestroy() => LanDiscovery.StopListeningIfExists();

    void Update()
    {
        content.alpha = Mathf.MoveTowards(content.alpha, PauseMenuUI.IsOpen ? 0f : 1f, Time.unscaledDeltaTime * 8f);
        content.blocksRaycasts = !PauseMenuUI.IsOpen;

        if (lan && Time.unscaledTime >= nextList)
        {
            nextList = Time.unscaledTime + 0.4f;
            ShowRooms();
        }

        if (GameFlow.Instance == null || string.IsNullOrEmpty(GameFlow.Instance.MenuMessage)) return;
        messageText.text = GameFlow.Instance.MenuMessage;
        GameFlow.Instance.MenuMessage = string.Empty;
    }

    private void ShowTab(bool useLan)
    {
        lan = useLan;
        PlayerPrefs.SetInt("MainMenu_LanMode", lan ? 1 : 0);
        messageText.text = string.Empty;
        onlinePage.SetActive(!lan);
        lanPage.SetActive(lan);
        onlineLine.enabled = !lan;
        lanLine.enabled = lan;
        onlineTab.GetComponentInChildren<Text>().color = lan ? TabOff : TabOn;
        lanTab.GetComponentInChildren<Text>().color = lan ? TabOn : TabOff;
        nextList = 0f;
        if (lan) LanDiscovery.Instance?.StartListening();
        else LanDiscovery.StopListeningIfExists();
    }

    private void Create(bool useLan)
    {
        if (SaveName()) GameFlow.Instance.CreateRoom(useLan);
    }

    private void Join()
    {
        if (!SaveName()) return;
        string target = codeField.text.Trim();
        if (target.Length > 0) GameFlow.Instance.JoinRoom(target);
        else messageText.text = "enter the room code";
    }

    private bool SaveName()
    {
        messageText.text = string.Empty;
        string playerName = nameField.text.Trim();
        if (playerName.Length == 0)
        {
            messageText.text = "enter your name first";
            nameField.ActivateInputField();
            return false;
        }
        GameFlow.PlayerName = playerName;
        return true;
    }

    // --- Rooms in the same network ---

    private void ShowRooms()
    {
        IReadOnlyList<LanDiscovery.RoomInfo> rooms = LanDiscovery.Instance != null ? LanDiscovery.Instance.Rooms : null;
        int count = rooms != null ? rooms.Count : 0;
        while (rows.Count < count)
        {
            GameObject copy = Instantiate(roomRow.button.gameObject, roomList);
            Text[] texts = copy.GetComponentsInChildren<Text>(true);
            var row = new RoomRow { button = copy.GetComponent<Button>(), hostName = texts[0], players = texts[1] };
            int index = rows.Count;
            row.button.onClick.AddListener(() =>
            {
                IReadOnlyList<LanDiscovery.RoomInfo> now = LanDiscovery.Instance.Rooms;
                if (index < now.Count && SaveName()) GameFlow.Instance.JoinRoom(now[index].ip);
            });
            rows.Add(row);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].button.gameObject.SetActive(i < count);
            if (i >= count) continue;
            rows[i].hostName.text = rooms[i].hostName;
            rows[i].players.text = $"{rooms[i].players}/{rooms[i].maxPlayers}";
            rows[i].button.interactable = rooms[i].players < rooms[i].maxPlayers;
        }
        emptyHint.SetActive(count == 0);
        searchingText.text = "searching" + new string('.', 1 + (int)(Time.unscaledTime / 0.4f) % 3);
    }
}
