using UnityEngine;

/// <summary>
/// The generators in the basement. While the power is out one of them has to be repaired, no matter which: stand next to it with the flashlight on
/// and hold the interact key. Also shows the short messages about the power.
/// </summary>
public class Generator : MonoBehaviour, IInteractable
{
    [SerializeField] private float repairSeconds = 10f;
    [SerializeField] private float reach = 2f;
    [Tooltip("One box around each generator.")]
    [SerializeField] private BoxCollider[] machines = new BoxCollider[0];

    [Header("Sound")]
    [Tooltip("Always sits at the generator closest to the player.")]
    [SerializeField] private AudioSource source;
    [SerializeField] private AudioClip runningLoop;
    [SerializeField] private AudioClip startSound;
    [Tooltip("Now and then while it is broken, so it can be found in the dark.")]
    [SerializeField] private AudioClip brokenSound;
    [SerializeField] private AudioClip[] repairSounds = new AudioClip[0];

    [Header("Text")]
    [SerializeField] private Font font;

    private float progress; // seconds of work, stays when letting go
    private bool repairing;
    private bool sent;
    private bool wasDark;
    private float nextRepairSound, nextBrokenSound;
    private string message = "";
    private float messageUntil;
    private GUIStyle style;

    public static Generator Instance { get; private set; }
    private static bool Dark => MatchManager.Instance != null && MatchManager.Instance.IsDark;

    void Awake()
    {
        Instance = this;
        source.clip = runningLoop;
        source.loop = true;
    }

    // --- Interactable ---

    /// <summary>The side the player is standing at.</summary>
    public Vector3 GetIndicatorWorldPosition()
    {
        return FPSController.LocalInstance == null ? transform.position : Nearest().bounds.ClosestPoint(FPSController.LocalInstance.transform.position + Vector3.up * 0.2f);
    }

    /// <summary>For the bots: a free place on the floor right next to one of the generators.</summary>
    public Vector3 StandNear(Vector3 from)
    {
        Vector3 best = transform.position;
        float nearest = float.MaxValue;
        foreach (BoxCollider machine in machines)
            for (int side = 0; side < 4; side++)
            {
                Bounds b = machine.bounds;
                Vector3 way = Quaternion.Euler(0f, side * 90f, 0f) * Vector3.forward;
                Vector3 place = b.center + Vector3.Scale(way, b.extents + Vector3.one * 0.6f) - Vector3.up * b.extents.y;
                if (!UnityEngine.AI.NavMesh.SamplePosition(place, out UnityEngine.AI.NavMeshHit hit, 0.8f, UnityEngine.AI.NavMesh.AllAreas) || Vector3.Distance(hit.position, from) >= nearest) continue;
                (best, nearest) = (hit.position, Vector3.Distance(hit.position, from));
            }
        return best;
    }

    private BoxCollider Nearest()
    {
        Vector3 player = FPSController.LocalInstance.transform.position;
        BoxCollider best = machines[0];
        foreach (BoxCollider machine in machines)
            if (machine.bounds.SqrDistance(player) < best.bounds.SqrDistance(player)) best = machine;
        return best;
    }

    public bool CanInteract(GameObject interactor) => Dark && !sent && GameRules.LocalIsFree;

    /// <summary>Pressing starts, Update goes on as long as the key is held.</summary>
    public void Interact(GameObject interactor) => repairing = CanRepair;

    private bool InReach => FPSController.LocalInstance != null &&
                            Vector3.Distance(FPSController.LocalInstance.transform.position, GetIndicatorWorldPosition()) <= reach;
    private static bool HasLight => FlashlightController.LocalInstance != null && FlashlightController.LocalInstance.IsOn;
    private static bool Alive => PlayerStats.LocalInstance != null && !PlayerStats.LocalInstance.IsDead;
    private bool CanRepair => Dark && !sent && GameRules.LocalIsFree && Alive && HasLight && InReach;

    void Update()
    {
        bool playing = MatchManager.Instance != null && MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing;
        bool dark = Dark;
        if (FPSController.LocalInstance != null) source.transform.position = Nearest().bounds.center;
        if (dark != wasDark)
        {
            wasDark = dark;
            if (dark)
            {
                progress = 0f;
                sent = false;
            }
            else if (playing)
            {
                source.PlayOneShot(startSound);
                Show("the power is back...", 5f);
            }
        }

        // Runs while there is power, silent in the lobby
        bool runs = playing && !MatchManager.Instance.PowerOut;
        if (runs && !source.isPlaying) source.Play();
        else if (!runs && source.isPlaying) source.Stop();

        if (!dark)
        {
            repairing = false;
            return;
        }

        if (Time.time > nextBrokenSound)
        {
            nextBrokenSound = Time.time + Random.Range(5f, 9f);
            if (!repairing) source.PlayOneShot(brokenSound);
        }

        repairing &= CanRepair && Keys.Held(GameKey.Interact) && !GameFlow.InputBlocked;
        if (repairing) Work(Time.deltaTime);
    }

    private void Work(float seconds)
    {
        progress += seconds;
        if (Time.time > nextRepairSound && repairSounds.Length > 0)
        {
            nextRepairSound = Time.time + Random.Range(0.8f, 1.1f);
            source.PlayOneShot(repairSounds[Random.Range(0, repairSounds.Length)]);
        }
        if (progress < repairSeconds || sent) return;
        sent = true;
        repairing = false;
        MatchManager.Instance.RepairPowerServerRpc();
    }

    // --- Text ---

    private void Show(string text, float seconds)
    {
        message = text;
        messageUntil = Time.time + seconds;
    }

    void OnGUI()
    {
        if (PauseMenuUI.IsOpen || LobbyUI.IsVisible) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { font = font, alignment = TextAnchor.MiddleCenter };

        // Laid out for a height of 1024 like the other menus
        float scale = Screen.height / 1024f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float middle = Screen.width / scale * 0.5f;

        if (Time.time < messageUntil) Label(middle, 170f, message, 30, Mathf.Clamp01(messageUntil - Time.time));

        bool bagOpen = InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;
        if (bagOpen || !Dark || sent || !GameRules.LocalIsFree || !Alive || !InReach) return;
        if (!HasLight)
        {
            Label(middle, 850f, "too dark... you need your flashlight", 24, 1f);
            return;
        }

        Label(middle, 850f, $"hold [{Keys.Label(GameKey.Interact)}] to repair", 24, 1f);
        var bar = new Rect(middle - 150f, 880f, 300f, 16f);
        Fill(new Rect(bar.x - 2f, bar.y - 2f, bar.width + 4f, bar.height + 4f), Color.white);
        Fill(bar, Color.black);
        Fill(new Rect(bar.x + 2f, bar.y + 2f, (bar.width - 4f) * Mathf.Clamp01(progress / repairSeconds), bar.height - 4f), new Color(0.902f, 0.525f, 0f));
    }

    private void Label(float middle, float y, string text, int size, float alpha)
    {
        style.fontSize = size;
        style.normal.textColor = new Color(0f, 0f, 0f, 0.8f * alpha);
        GUI.Label(new Rect(middle - 498f, y - 23f, 1000f, 50f), text, style);
        style.normal.textColor = new Color(1f, 1f, 1f, alpha);
        GUI.Label(new Rect(middle - 500f, y - 25f, 1000f, 50f), text, style);
    }

    private static void Fill(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }
}
