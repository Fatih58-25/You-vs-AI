using UnityEngine;
using UnityEngine.UI;

/// <summary>Main menu: name, create a room or join one with a code.</summary>
public class MainMenuUI : MonoBehaviour
{
    [Tooltip("Everything except the background, hidden while the [esc] menu is open.")]
    [SerializeField] private CanvasGroup content;
    [SerializeField] private InputField nameField;
    [SerializeField] private InputField codeField;
    [SerializeField] private Button createButton;
    [SerializeField] private Button joinButton;
    [SerializeField] private Text messageText;

    void Start()
    {
        nameField.text = GameFlow.PlayerName;
        codeField.onValidateInput += (text, index, c) => char.ToUpperInvariant(c);
        codeField.onSubmit.AddListener(_ => Join());
        createButton.onClick.AddListener(Create);
        joinButton.onClick.AddListener(Join);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void Update()
    {
        content.alpha = Mathf.MoveTowards(content.alpha, PauseMenuUI.IsOpen ? 0f : 1f, Time.unscaledDeltaTime * 8f);
        content.blocksRaycasts = !PauseMenuUI.IsOpen;

        if (GameFlow.Instance == null || string.IsNullOrEmpty(GameFlow.Instance.MenuMessage)) return;
        messageText.text = GameFlow.Instance.MenuMessage;
        GameFlow.Instance.MenuMessage = string.Empty;
    }

    private void Create()
    {
        // Shift + click: local network game without the online service, handy for testing
        bool lan = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        if (SaveName()) GameFlow.Instance.CreateRoom(lan);
    }

    private void Join()
    {
        if (!SaveName()) return;
        if (string.IsNullOrWhiteSpace(codeField.text))
        {
            messageText.text = "enter the room code";
            return;
        }
        GameFlow.Instance.JoinRoom(codeField.text);
    }

    private bool SaveName()
    {
        messageText.text = string.Empty;
        string playerName = nameField.text.Trim();
        if (playerName.Length == 0)
        {
            messageText.text = "type your name first";
            nameField.ActivateInputField();
            return false;
        }
        GameFlow.PlayerName = playerName;
        return true;
    }
}
