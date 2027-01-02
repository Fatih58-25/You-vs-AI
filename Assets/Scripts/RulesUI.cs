using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Everything the rules write on the screen: goal, messages, introduction, health, the running vote, gas and tasks of the prisoners,
/// the surveillance screens and the end of a match.
/// </summary>
public class RulesUI : MonoBehaviour
{
    private static RulesUI current;

    [SerializeField] private Font font;

    private static readonly Color Orange = new Color(0.902f, 0.525f, 0f), Red = new Color(0.773f, 0.047f, 0.047f), Blue = new Color(0.45f, 0.75f, 1f), Green = new Color(0.169f, 0.635f, 0f), Gas = new Color(0.72f, 0.8f, 0.3f);
    private static readonly string[] TrickTexts = { "", "flicker all lights", "make a creepy noise", "slam all doors", "send a monster" };

    private string message = "";
    private float messageUntil;
    private GUIStyle style;

    // Surveillance
    private const float Gap = 14f;
    private static readonly string[] Floors = { "basement", "ground floor", "upper floor" };
    private static readonly string[] TrickDone = { "", "all lights flicker", "the whole house can hear it", "every door slams", "a monster is on its way" };
    private bool watching, enlarged, renderSelected;
    private int room, nextCamera, toggledFrame = -1, ownMask;
    private float nextShot, trickReady, nextMotion, outsideSince = -1f;
    private Camera eye;
    private Transform ears;
    private readonly Dictionary<int, RenderTexture> pictures = new Dictionary<int, RenderTexture>();
    private readonly Dictionary<int, (Vector3 position, Quaternion rotation, float far)> views = new Dictionary<int, (Vector3, Quaternion, float)>();
    private readonly HashSet<int> motion = new HashSet<int>();
    private PlayerCharacter[] bodies = new PlayerCharacter[0];
    /// <summary>Who can be seen where in the last picture of a room, from the lower left corner (0 to 1).</summary>
    private readonly Dictionary<int, List<(Vector2 place, string name, bool me)>> marks = new Dictionary<int, List<(Vector2, string, bool)>>();
    private Texture2D arrow;
    private float homeReady;

    [Header("Live pictures on the screens in the chambers and the control room")]
    [SerializeField] private Renderer[] monitors = new Renderer[0];
    [SerializeField] private Material monitorMaterial;
    private const int Channels = 12;
    private readonly RenderTexture[] channels = new RenderTexture[Channels];
    private int nextChannel;
    private float nextChannelShot;

    private readonly List<int> shown = new List<int>();
    private Color darkness;

    // What everyone has to find before the lights go out
    private static readonly ItemType[] Needed = { ItemType.Key, ItemType.Flashlight, ItemType.Battery };
    private readonly bool[] had = new bool[3];

    // Introduction
    private readonly bool[] learned = new bool[5];
    private bool introSkipped;
    private Vector3 introStart;

    /// <summary>In front of the screens the keys belong to them.</summary>
    public static bool Watching => current != null && current.watching;

    /// <summary>The result is on the screen: nothing works any more except the button to the lobby.</summary>
    public static bool MatchOver => current != null && current.over;
    private bool over, continues;

    public static void Show(string text, float seconds)
    {
        if (current == null) return;
        current.message = text;
        current.messageUntil = Time.time + seconds;
    }

    public static void Watch(bool on)
    {
        if (current != null) current.SetWatching(on);
    }

    /// <summary>For the introduction: 0 sounds, 1 chat, 2 moving, 3 using things, 4 dancing.</summary>
    public static void Learned(int step)
    {
        if (current != null) current.learned[step] = true;
    }

    void Awake()
    {
        current = this;
        Camera.onPreCull += HologramSight;
        Camera.onPostRender += NormalSight;
        SetUpMonitors();
    }

    void OnDestroy()
    {
        Camera.onPreCull -= HologramSight;
        Camera.onPostRender -= NormalSight;
        foreach (RenderTexture picture in pictures.Values) picture.Release();
        foreach (RenderTexture channel in channels) if (channel != null) channel.Release();
        if (current == this) current = null;
    }

    private static GameRules Rules => GameRules.Instance;
    private static bool Playing => Rules != null && Rules.IsSpawned && Rules.CurrentPhase != GameRules.Phase.None;

    void Update()
    {
        UpdateMonitors();
        UpdateEnd();
        if (!Playing || !Rules.TryGetLocal(out GameRules.Seat me))
        {
            if (watching) SetWatching(false);
            outsideSince = -1f;
            for (int i = 0; i < learned.Length; i++) learned[i] = false;
            introSkipped = false;
            for (int i = 0; i < had.Length; i++) had[i] = false;
            introStart = Vector3.zero;
            return;
        }

        UpdateIntro();
        for (int i = 0; i < had.Length; i++) had[i] |= InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.HasItemOfType(Needed[i]);
        bool hunt = Rules.CurrentPhase == GameRules.Phase.Hunt;
        bool dead = !me.alive && Rules.CurrentPhase < GameRules.Phase.Escaped;
        bool canWatch = dead || (hunt && me.IsPrisoner);
        if (watching && !canWatch) SetWatching(false);
        if (!GameRules.LocalIsFree && InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen) InventoryManager.LocalInstance.SetInventoryOpen(false);
        KeepInside(me, hunt, dead);
        if (canWatch) UpdateMotion();
        if (PauseMenuUI.IsOpen || LobbyUI.UsesKeys || TeamTasks.UsesKeys) return;

        if (watching)
        {
            // The pause menu has taken the mouse away
            if (Cursor.lockState != CursorLockMode.None) FPSController.LocalInstance.SetMenuOpen(true);
            int count = House.Cameras;
            int step = (Input.GetKeyDown(KeyCode.RightArrow) || Keys.Down(GameKey.Right) ? 1 : 0) - (Input.GetKeyDown(KeyCode.LeftArrow) || Keys.Down(GameKey.Left) ? 1 : 0);
            if (step != 0) Select((room + step + count) % count);
            UpdatePictures();
            if (Keys.Down(GameKey.Interact)) SetWatching(false);
        }
        else if (canWatch && InOwnChamber(me) && Keys.Down(GameKey.Interact)) SetWatching(true);

        // A hologram is back at its screens at any time
        if (hunt && me.alive && me.role == GameRules.Role.Hologram && Keys.Down(GameKey.Home) && Time.time > homeReady)
        {
            homeReady = Time.time + 1f;
            if (!watching && !InOwnChamber(me)) Rules.HomeServerRpc();
            SetWatching(!watching);
        }

        if (!hunt || !me.alive || !me.IsPrisoner || !(watching || me.role == GameRules.Role.Hologram)) return;
        if (watching && me.role == GameRules.Role.Hologram)
        {
            if (Input.GetKeyDown(KeyCode.Alpha1)) Appear();
            return;
        }
        for (int i = 0; i < GameRules.Tricks(me.role).Length; i++)
            if (Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i)) UsePower(me, i);
    }

    private void Appear()
    {
        if (Time.time < homeReady) return;
        homeReady = Time.time + 1.5f;
        Rules.AppearServerRpc(room);
        SetWatching(false);
    }

    private static int HologramRoom => House.CameraAt(FPSController.LocalInstance.transform.position + Vector3.down);

    private void UsePower(GameRules.Seat me, int index)
    {
        if (Time.time < trickReady) return;
        GameRules.Trick trick = GameRules.Tricks(me.role)[index];
        // Whether a monster finds somebody is decided by the server, it answers itself
        if (trick != GameRules.Trick.Monster) Show(me.role == GameRules.Role.Hologram && trick == GameRules.Trick.Noise ? "for a moment they can see you..." : TrickDone[(int)trick], 3f);
        Rules.TrickServerRpc(trick, room);
        trickReady = Time.time + (trick == GameRules.Trick.Monster ? 1.5f : 5.2f);
    }

    private static string TaskText(GameRules.Seat me)
    {
        string who = me.taskTarget == GameRules.Nobody ? "" : GameRules.NameOf(me.taskTarget);
        return me.task == GameRules.Trick.Monster ? $"send a monster to {who}" : me.task == GameRules.Trick.Noise && me.role == GameRules.Role.Hologram ? $"scare {who}" : TrickTexts[(int)me.task];
    }

    private static string TrickText(GameRules.Role role, GameRules.Trick trick) =>
        trick == GameRules.Trick.Noise && role == GameRules.Role.Hologram ? "show yourself and scream" : TrickTexts[(int)trick];

    /// <summary>The body of the player the AI is interested in, null if it is not in the house.</summary>
    private PlayerCharacter FindTarget(GameRules.Seat me)
    {
        if (me.taskTarget == GameRules.Nobody) return null;
        foreach (PlayerCharacter body in bodies) if (body != null && body.Identity == me.taskTarget) return body;
        return null;
    }

    /// <summary>The dead and the hacked player cannot leave their chamber, not even while its door is open.</summary>
    private void KeepInside(GameRules.Seat me, bool hunt, bool dead)
    {
        bool locked = (dead && !PlayerStats.LocalInstance.IsDead) || (hunt && me.role == GameRules.Role.Hacked);
        if (!locked || InOwnChamber(me)) outsideSince = -1f;
        else if (outsideSince < 0f) outsideSince = Time.time;
        else if (Time.time > outsideSince + 0.7f)
        {
            outsideSince = -1f;
            FPSController.LocalInstance.Teleport(Rules.ChamberSpawn(me.chamber), FPSController.LocalInstance.transform.rotation);
        }
    }

    // --- After the match ---

    private void UpdateEnd()
    {
        bool now = Playing && Rules.CurrentPhase >= GameRules.Phase.Escaped;
        FPSController player = FPSController.LocalInstance;
        if (now != over)
        {
            over = now;
            continues = false;
            if (now && InventoryManager.LocalInstance != null) InventoryManager.LocalInstance.SetInventoryOpen(false);
            if (player != null && !PauseMenuUI.IsOpen) player.SetMenuOpen(now);
        }
        // Closing the pause menu takes the mouse away
        else if (now && player != null && !PauseMenuUI.IsOpen && Cursor.lockState != CursorLockMode.None) player.SetMenuOpen(true);
    }

    // --- Surveillance ---

    /// <summary>A hologram sees in the dark, only on its own screen.</summary>
    private void HologramSight(Camera camera)
    {
        if (!Playing || camera != Camera.main || !Rules.TryGetLocal(out GameRules.Seat me) || me.role != GameRules.Role.Hologram || !me.alive) return;
        darkness = RenderSettings.ambientLight;
        changedSight = camera;
        RenderSettings.ambientLight = new Color(0.4f, 0.55f, 0.78f);
    }

    private Camera changedSight;

    private void NormalSight(Camera camera)
    {
        if (changedSight != camera || camera == null) return;
        changedSight = null;
        RenderSettings.ambientLight = darkness;
    }

    private void SetWatching(bool on)
    {
        // The same key sits down and stands up, but not in the same moment
        if (watching == on || toggledFrame == Time.frameCount || FPSController.LocalInstance == null) return;
        toggledFrame = Time.frameCount;
        watching = on;
        Camera own = FPSController.LocalInstance.GetComponentInChildren<Camera>(true);
        if (ears == null)
        {
            ears = new GameObject("Microphone", typeof(AudioListener)).transform;
        }
        // Behind the screens the own eyes do not have to draw anything
        if (on) (ownMask, own.cullingMask) = (own.cullingMask, 0);
        else own.cullingMask = ownMask;
        own.GetComponent<AudioListener>().enabled = !on;
        ears.gameObject.SetActive(on);
        FPSController.LocalInstance.SetMenuOpen(on);
        enlarged = false;
        if (on) Select(room);
        else if (HausLichter.Instance != null) HausLichter.Instance.blick = null;
    }

    private static int FloorOf(int index)
    {
        float y = House.CameraMiddle(index).y;
        return y < -1.5f ? 0 : y < 2f ? 1 : 2;
    }

    private void Select(int index)
    {
        room = index;
        shown.Clear();
        for (int i = 0; i < House.Cameras; i++) if (FloorOf(i) == FloorOf(room)) shown.Add(i);
        Vector3 middle = House.CameraMiddle(room) + Vector3.up * 1.6f;
        ears.position = middle;
        if (HausLichter.Instance != null) HausLichter.Instance.blick = middle;
    }

    private void UpdateMotion()
    {
        if (Time.time < nextMotion) return;
        nextMotion = Time.time + 0.5f;
        motion.Clear();
        bodies = FindObjectsByType<PlayerCharacter>(FindObjectsSortMode.None);
        foreach (PlayerCharacter body in bodies)
            if (Rules.TryGet(body.Identity, out GameRules.Seat seat) && seat.LooksActive) motion.Add(House.CameraAt(body.transform.position + Vector3.down));
    }

    /// <summary>One camera after the other, the selected one every second time. That is enough and does not slow down the game.</summary>
    private void UpdatePictures()
    {
        if (Time.time < nextShot || shown.Count == 0) return;
        nextShot = Time.time + 0.04f;
        renderSelected = !renderSelected;
        int index = enlarged || renderSelected ? room : shown[nextCamera++ % shown.Count];
        if (!pictures.TryGetValue(index, out RenderTexture picture)) pictures[index] = picture = new RenderTexture(640, 360, 24);
        Photograph(index, picture);
        if (index == House.Hallway) nextShot = Time.time + 0.08f; // so long that it takes more work than a room
        MarkBodies(index);
    }

    /// <summary>Names over the heads. The hacked player also sees which body is the own one.</summary>
    private void MarkBodies(int index)
    {
        if (!marks.TryGetValue(index, out var list)) marks[index] = list = new List<(Vector2, string, bool)>();
        list.Clear();
        if (!Rules.TryGetLocal(out GameRules.Seat me)) return;
        foreach (PlayerCharacter body in bodies)
        {
            if (body == null || !Rules.TryGet(body.Identity, out GameRules.Seat seat) || !seat.LooksActive) continue;
            // The real body of the hacked one sits in the chamber
            if (body == PlayerCharacter.Local || House.CameraAt(body.transform.position + Vector3.down) != index) continue;
            Vector3 place = eye.WorldToViewportPoint(body.transform.position + Vector3.up * 0.95f);
            if (place.z < 0.2f || place.x < 0f || place.x > 1f || place.y < 0f || place.y > 1.1f) continue;
            bool own = me.role == GameRules.Role.Hacked && seat.id == me.id;
            list.Add((place, own ? "you" : GameRules.NameOf(seat.id), own));
        }
    }

    // --- Live screens in the house ---

    private void SetUpMonitors()
    {
        if (monitorMaterial == null || monitors.Length == 0) return;
        var pictures = new Material[Channels];
        for (int i = 0; i < Channels; i++)
        {
            channels[i] = new RenderTexture(320, 180, 24);
            pictures[i] = new Material(monitorMaterial) { mainTexture = channels[i] };
        }
        for (int m = 0; m < monitors.Length; m++)
        {
            Material[] materials = monitors[m].sharedMaterials;
            for (int i = 0, n = m; i < materials.Length; i++) if (materials[i] == monitorMaterial) materials[i] = pictures[n++ % Channels];
            monitors[m].sharedMaterials = materials;
        }
    }

    /// <summary>Only while somebody stands near one of them, one small picture at a time.</summary>
    private void UpdateMonitors()
    {
        if (watching || channels[0] == null || Time.time < nextChannelShot || FPSController.LocalInstance == null || ItemSpawner.Instance == null) return;
        nextChannelShot = Time.time + 0.1f;
        Vector3 own = FPSController.LocalInstance.transform.position;
        bool near = false;
        foreach (Renderer monitor in monitors) near |= Mathf.Abs(monitor.bounds.center.y - own.y) < 2.5f && (monitor.bounds.center - own).sqrMagnitude < 81f;
        if (!near) return;
        int channel = nextChannel++ % Channels, rooms = House.Cameras;
        Photograph((channel * 11 + (int)(Time.time / 9f) * 3) % rooms, channels[channel]);
    }

    private void Photograph(int index, RenderTexture picture)
    {
        if (eye == null)
        {
            eye = new GameObject("Surveillance", typeof(Camera)).GetComponent<Camera>();
            eye.enabled = false;
            eye.fieldOfView = 78f;
            eye.nearClipPlane = 0.05f;
        }
        if (!views.TryGetValue(index, out var view)) views[index] = view = FindView(index);
        eye.transform.SetPositionAndRotation(view.position, view.rotation);
        eye.farClipPlane = view.far;
        eye.fieldOfView = index == House.Hallway ? 62f : 78f;
        eye.targetTexture = picture;
        // Night vision, only for this picture
        Color before = RenderSettings.ambientLight;
        RenderSettings.ambientLight = new Color(0.42f, 0.62f, 0.48f);
        bool headless = PlayerCharacter.Local != null && MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing;
        if (headless) PlayerCharacter.Local.ShowHead(true);
        eye.Render();
        if (headless) PlayerCharacter.Local.ShowHead(false);
        RenderSettings.ambientLight = before;
    }

    /// <summary>From a corner of the room under the ceiling to its middle.</summary>
    private static (Vector3, Quaternion, float) FindView(int index)
    {
        if (index == House.Hallway) return House.HallwayView;
        ItemSpawner spots = ItemSpawner.Instance;
        Vector3 middle = spots.RoomCenter(index), corner = middle;
        float best = 0f, far = 0f;
        for (int i = 0; i < spots.points.Length; i++)
        {
            if (spots.pointRooms[i] != index || spots.pointOnFurniture[i]) continue;
            float distance = Vector3.Distance(spots.points[i], middle);
            if (distance <= best || Physics.Linecast(spots.points[i] + Vector3.up * 2.2f, middle + Vector3.up * 1.6f, ~0, QueryTriggerInteraction.Ignore)) continue;
            (corner, best) = (spots.points[i], distance);
        }
        for (int i = 0; i < spots.points.Length; i++) if (spots.pointRooms[i] == index) far = Mathf.Max(far, Vector3.Distance(spots.points[i], corner));
        Vector3 position = corner + Vector3.up * 2.35f, way = middle + Vector3.up * 0.7f - position;
        return (position, way.sqrMagnitude < 0.5f ? Quaternion.Euler(60f, 0f, 0f) : Quaternion.LookRotation(way), far + 4f);
    }

    // --- Introduction ---

    private void UpdateIntro()
    {
        if (introStart == Vector3.zero) introStart = FPSController.LocalInstance.transform.position;
        if (Vector3.Distance(introStart, FPSController.LocalInstance.transform.position) > 1.2f && PlayerCharacter.Local != null && PlayerCharacter.Local.IsCrouching) learned[2] = true;
        if (Input.GetKeyDown(KeyCode.Backspace) && !LobbyUI.UsesKeys) introSkipped = true;
    }

    private bool InOwnChamber(GameRules.Seat me)
    {
        Vector3 way = FPSController.LocalInstance.transform.position - Rules.ChamberSpawn(me.chamber);
        return Mathf.Abs(way.y) < 1.5f && Mathf.Abs(way.x) < 2.6f && Mathf.Abs(way.z) < 2.2f;
    }

    // --- Drawing ---

    void OnGUI()
    {
        if (!Playing || PauseMenuUI.IsOpen || LobbyUI.IsVisible || !Rules.TryGetLocal(out GameRules.Seat me)) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { font = font, wordWrap = true };

        // Laid out for a height of 1024 like the other menus
        float scale = Screen.height / 1024f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float width = Screen.width / scale, middle = width * 0.5f;

        if (watching && Rules.CurrentPhase < GameRules.Phase.Escaped)
        {
            DrawDesk(me, width);
            return;
        }
        if (over)
        {
            DrawEnd(width, middle);
            return;
        }
        if (me.IsPrisoner && InOwnChamber(me)) DrawHaze(me, width, 1f);
        if (Time.time < messageUntil) Label(new Rect(middle - 460f, 225f, 920f, 90f), message, 28, Fade(Color.white, messageUntil - Time.time), TextAnchor.UpperCenter);

        bool bagOpen = InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;
        if (bagOpen) return;
        if (Rules.CurrentPhase == GameRules.Phase.Keys && !introSkipped && InOwnChamber(me)) DrawIntro();
        else DrawGoal(me);
        DrawBar(me, middle);
        DrawVote(me, width);
        DrawElevatorHint(me, middle);
        if (Rules.CurrentPhase == GameRules.Phase.Hunt && (!me.alive || me.IsPrisoner))
        {
            if (me.alive) DrawPrisoner(me, width);
            if (me.alive && me.role == GameRules.Role.Hologram) DrawTaskMarker(me, width, scale);
            if (InOwnChamber(me)) Label(new Rect(middle - 400f, 800f, 800f, 50f), $"[{Keys.Label(GameKey.Interact)}] sit down at your screens", 32, Orange, TextAnchor.MiddleCenter);
        }
        DrawPortraitHint(me, middle);
        if (GameRules.Developing && !LobbyUI.UsesKeys) Label(new Rect(40f, 975f, 900f, 30f), "test:   [\u00e4] normal player   [\u00f6] hacked   [\u00fc] hologram", 17, new Color(1f, 1f, 1f, 0.45f), TextAnchor.UpperLeft);
    }

    private void DrawGoal(GameRules.Seat me)
    {
        string text = "", more = "";
        switch (Rules.CurrentPhase)
        {
            case GameRules.Phase.Keys:
                text = $"find all keys   {MatchManager.Instance.KeysFound}/{Rules.Count}";
                DrawTask(206f);
                for (int i = 0; i < had.Length; i++)
                {
                    Fill(new Rect(42f, 82f + i * 28f, 14f, 14f), had[i] ? Green : new Color(1f, 1f, 1f, 0.25f));
                    Label(new Rect(68f, 74f + i * 28f, 400f, 30f), new[] { TeamTasks.KeysInSafe ? $"your key, from the safe in the {House.RoomName(TeamTasks.Instance.SafeRoom)}" : "your key", "a flashlight", "a battery" }[i], 20, new Color(1f, 1f, 1f, had[i] ? 0.5f : 0.9f), TextAnchor.UpperLeft);
                }
                Label(new Rect(40f, 162f, 700f, 30f), had[0] && had[1] && had[2] ? $"you are ready, help the others   {MatchManager.Instance.PlayersReady}/{Rules.Count}" : $"players ready   {MatchManager.Instance.PlayersReady}/{Rules.Count}", 18, new Color(1f, 1f, 1f, 0.65f), TextAnchor.UpperLeft);
                break;
            case GameRules.Phase.Hunt when !me.alive:
                text = "you are dead";
                more = InOwnChamber(me) ? me.IsPrisoner ? "your body is still sitting there... you can only watch the others now" : "you can only watch the others now" : "";
                break;
            case GameRules.Phase.Hunt when me.role == GameRules.Role.Active:
                text = "who is not human?";
                more = Rules.VoteOpensIn > 0f ? $"next vote in {Clock(Rules.VoteOpensIn)}" : $"stamp a portrait in the start hallway, {Rules.StampsNeeded} stamps decide at once";
                if (MatchManager.Instance.PowerOut) more += "\nrepair a generator in the basement";
                break;
            case GameRules.Phase.Escape when me.alive:
                bool below = House.IsInHall(FPSController.LocalInstance.transform.position);
                int elevator = Rules.Elevator(me.chamber);
                text = me.role == GameRules.Role.Escaped ? "you are free!" : "escape!";
                more = me.role == GameRules.Role.Escaped ? "wait for the others" : Rules.ExitOpen && (below || elevator == 3)
                    ? "through the big door, up the stairs and along the path into the forest!" : below
                    ? Rules.ExitCounting ? $"the exit opens when everyone is here, or in {Clock(Rules.ExitOpensIn)}" : ""
                    : elevator == 0 ? InOwnChamber(me) ? "open the elevator with your key" : "go to your own chamber" : elevator == 1 ? "step into the elevator" : "";
                break;
        }
        Label(new Rect(40f, 36f, 800f, 40f), text, 28, Color.white, TextAnchor.UpperLeft);
        Label(new Rect(40f, 72f, 800f, 80f), more, 20, new Color(1f, 1f, 1f, 0.75f), TextAnchor.UpperLeft);
    }

    /// <summary>What everybody has to do together right now.</summary>
    private void DrawTask(float y)
    {
        if (TeamTasks.Instance == null || !TeamTasks.Instance.Describe(out string task, out string details)) return;
        Label(new Rect(40f, y, 800f, 40f), task, 26, new Color(0.95f, 0.62f, 0.2f), TextAnchor.UpperLeft);
        Label(new Rect(40f, y + 36f, 620f, 130f), details, 20, new Color(1f, 1f, 1f, 0.85f), TextAnchor.UpperLeft);
    }

    private void DrawIntro()
    {
        DrawTask(346f);
        string[] lines =
        {
            $"[{Keys.Label(GameKey.Voice)}] make a sound", $"[{Keys.Label(GameKey.Chat)}] write in the chat",
            $"[{Keys.Label(GameKey.Forward)}{Keys.Label(GameKey.Left)}{Keys.Label(GameKey.Back)}{Keys.Label(GameKey.Right)}] walk   [{Keys.Label(GameKey.Crouch)}] sneak",
            $"walk against the door to open it   [{Keys.Label(GameKey.Interact)}] use things", $"[{Keys.Label(GameKey.Dance)}] choose a dance"
        };
        Fill(new Rect(28f, 28f, 470f, 300f), new Color(0f, 0f, 0f, 0.55f));
        Label(new Rect(48f, 40f, 400f, 40f), "your chamber", 28, Color.white, TextAnchor.UpperLeft);
        for (int i = 0; i < lines.Length; i++)
        {
            Fill(new Rect(50f, 95f + i * 34f, 14f, 14f), learned[i] ? Green : new Color(1f, 1f, 1f, 0.25f));
            Label(new Rect(78f, 88f + i * 34f, 420f, 30f), lines[i], 20, learned[i] ? new Color(1f, 1f, 1f, 0.5f) : Color.white, TextAnchor.UpperLeft);
        }
        Label(new Rect(48f, 262f, 440f, 60f), "the elevator is locked, you need your key\nonce you leave there is no way back in   [backspace] skip", 17, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperLeft);
    }

    /// <summary>Health of the living, gas in the chamber of the prisoners. Always in the middle at the bottom.</summary>
    private void DrawBar(GameRules.Seat me, float middle)
    {
        PlayerStats stats = PlayerStats.LocalInstance;
        if (!me.alive || stats == null) return;
        float amount = me.IsPrisoner ? me.gas / 100f : Mathf.Clamp01(stats.CurrentHealth.Value / stats.MaxHealth);
        Color color = me.IsPrisoner ? me.gas > 70f ? Red : Gas : stats.GetHealthStatusColor();
        Rect bar = new Rect(middle - 180f, 972f, 360f, 16f);
        Label(new Rect(bar.x, 938f, 200f, 30f), me.IsPrisoner ? "gas in your chamber" : "health", 18, new Color(1f, 1f, 1f, 0.8f), TextAnchor.MiddleLeft);
        Label(new Rect(bar.xMax - 120f, 938f, 120f, 30f), $"{Mathf.CeilToInt(amount * 100f)}", 20, color, TextAnchor.MiddleRight);
        Fill(new Rect(bar.x - 2f, bar.y - 2f, bar.width + 4f, bar.height + 4f), new Color(1f, 1f, 1f, 0.55f));
        Fill(bar, new Color(0.03f, 0.03f, 0.04f, 0.95f));
        Fill(new Rect(bar.x, bar.y, bar.width * amount, bar.height), color);
    }

    /// <summary>Time left and who has already voted. For whom can be seen at the portraits.</summary>
    private void DrawVote(GameRules.Seat me, float width)
    {
        float left = Rules.VoteClosesIn;
        if (left <= 0f || me.role != GameRules.Role.Active || !me.alive || Rules.CurrentPhase != GameRules.Phase.Hunt) return;
        int voters = Rules.Voters, line = 0, done = 0;
        for (int i = 0; i < Rules.Count; i++) if (Rules.Get(i).LooksActive && Rules.Get(i).stamp >= 0) done++;
        Rect box = new Rect(width - 330f, 90f, 290f, 92f + voters * 32f);
        Color hot = left < 30f ? Red : Orange;
        Fill(box, new Color(0.02f, 0.02f, 0.03f, 0.72f));
        Fill(new Rect(box.x, box.y, box.width, 3f), hot);
        Label(new Rect(box.x + 18f, box.y + 12f, 160f, 34f), "vote now", 24, Color.white, TextAnchor.MiddleLeft);
        Label(new Rect(box.xMax - 118f, box.y + 12f, 100f, 34f), Clock(left), 26, hot, TextAnchor.MiddleRight);
        Label(new Rect(box.x + 18f, box.y + 44f, 250f, 26f), $"{done} of {voters} have voted", 17, new Color(1f, 1f, 1f, 0.6f), TextAnchor.MiddleLeft);
        for (int i = 0; i < Rules.Count; i++)
        {
            GameRules.Seat seat = Rules.Get(i);
            if (!seat.LooksActive) continue;
            float y = box.y + 78f + line++ * 32f;
            bool voted = seat.stamp >= 0;
            Fill(new Rect(box.x + 18f, y + 8f, 14f, 14f), voted ? Green : new Color(1f, 1f, 1f, 0.22f));
            Label(new Rect(box.x + 44f, y, 150f, 30f), seat.id == me.id ? "you" : GameRules.NameOf(seat.id), 20, voted ? Color.white : new Color(1f, 1f, 1f, 0.65f), TextAnchor.MiddleLeft);
            Label(new Rect(box.xMax - 118f, y, 100f, 30f), voted ? "voted" : "...", 17, voted ? new Color(0.45f, 0.9f, 0.3f) : new Color(1f, 1f, 1f, 0.45f), TextAnchor.MiddleRight);
        }
    }

    private void DrawElevatorHint(GameRules.Seat me, float middle)
    {
        bool start = Rules.CurrentPhase == GameRules.Phase.Keys;
        if (!me.alive || !(start || Rules.CurrentPhase == GameRules.Phase.Escape) || Rules.Elevator(me.chamber) != 0 || House.Instance == null) return;
        Vector3 way = House.Instance.CabinFloor(me.chamber, false) - FPSController.LocalInstance.transform.position + Vector3.up;
        if (way.magnitude > 2.4f) return;
        bool key = !start && InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.HasItemOfType(ItemType.Key);
        Label(new Rect(middle - 400f, 800f, 800f, 50f), key ? $"[{Keys.Label(GameKey.Interact)}] unlock the elevator with your key" : "the elevator is locked. you need your key", 30, key ? Color.white : Orange, TextAnchor.MiddleCenter);
    }

    /// <summary>What the gas does to the eyes.</summary>
    private static void DrawHaze(GameRules.Seat me, float width, float strength)
    {
        float amount = Mathf.Clamp01(me.gas / 100f);
        Fill(new Rect(0f, 0f, width, 1024f), new Color(0.42f, 0.48f, 0.27f, strength * Mathf.Pow(amount, 1.4f) * (0.5f + 0.06f * Mathf.Sin(Time.time * 1.3f))));
    }

    private void DrawPrisoner(GameRules.Seat me, float width)
    {
        bool ghost = me.role == GameRules.Role.Hologram;
        float x = width - 400f, y = 90f;
        Fill(new Rect(x - 20f, y - 14f, 390f, ghost ? 252f : 120f), new Color(0.02f, 0.02f, 0.03f, 0.72f));
        if (me.task != GameRules.Trick.None)
        {
            Label(new Rect(x, y, 250f, 30f), "the ai wants you to", 18, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperLeft);
            Label(new Rect(x + 150f, y, 200f, 30f), Clock(Mathf.Max(0f, me.taskUntil - Rules.Now)), 20, Orange, TextAnchor.UpperRight);
            Label(new Rect(x, y + 24f, 360f, 34f), TaskText(me), 23, Orange, TextAnchor.UpperLeft);
        }
        else Label(new Rect(x, y + 10f, 350f, 30f), "the ai is thinking...", 20, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperLeft);

        if (!ghost)
        {
            Label(new Rect(x, y + 66f, 350f, 30f), "control the house from your screens", 18, Color.white, TextAnchor.UpperLeft);
            return;
        }
        GameRules.Trick[] tricks = GameRules.Tricks(me.role);
        float alpha = Time.time < trickReady ? 0.3f : 1f;
        for (int i = 0; i < tricks.Length; i++)
            Label(new Rect(x, y + 74f + i * 28f, 350f, 30f), $"[{i + 1}] {TrickText(me.role, tricks[i])}", 19, new Color(1f, 1f, 1f, alpha), TextAnchor.UpperLeft);
        int here = HologramRoom;
        Label(new Rect(x, y + 170f, 350f, 30f), me.visibleUntil > Rules.Now ? "they can see you!" : here >= 0 ? $"nobody sees you. {House.RoomName(here)}" : "nobody sees you. hallway", 17, me.visibleUntil > Rules.Now ? Orange : Blue, TextAnchor.UpperLeft);
        Label(new Rect(x, y + 196f, 350f, 30f), $"[{Keys.Label(GameKey.Home)}] back to your screens", 17, new Color(1f, 1f, 1f, 0.7f), TextAnchor.UpperLeft);
    }

    private void DrawPortraitHint(GameRules.Seat me, float middle)
    {
        if (Rules.CurrentPhase != GameRules.Phase.Hunt || me.role != GameRules.Role.Active || !me.alive || Rules.VoteOpensIn > 0f || House.Instance == null) return;
        Vector3 feet = FPSController.LocalInstance.transform.position + Vector3.down;
        for (int i = 0; i < House.Chambers; i++)
        {
            if (Vector3.Distance(feet, House.Instance.PortraitFront(i)) > 1.4f || !Rules.TryGetChamber(i, out GameRules.Seat suspect)) continue;
            string text = suspect.id == me.id ? "that is you" : !suspect.LooksActive ? $"{GameRules.NameOf(suspect.id)} is gone"
                : $"[{Keys.Label(GameKey.Interact)}] {(me.stamp == i ? "take back your stamp" : $"suspect {GameRules.NameOf(suspect.id)}")}   {Rules.Stamps(i)}/{Rules.StampsNeeded}";
            Label(new Rect(middle - 400f, 850f, 800f, 40f), text, 24, Color.white, TextAnchor.MiddleCenter);
            return;
        }
    }

    /// <summary>Shows a hologram where to find the player, and there which key to press.</summary>
    private void DrawTaskMarker(GameRules.Seat me, float width, float scale)
    {
        PlayerCharacter target = me.task == GameRules.Trick.None ? null : FindTarget(me);
        Vector3 own = FPSController.LocalInstance.transform.position;
        bool there = me.task != GameRules.Trick.None && (me.taskTarget == GameRules.Nobody || (target != null && Mathf.Abs(target.transform.position.y - own.y) < 1.6f && Vector3.Distance(target.transform.position, own) < 7f));
        if (there)
        {
            Rect box = new Rect(width * 0.5f - 280f, 780f, 560f, 64f);
            Fill(box, new Color(0f, 0f, 0f, 0.7f));
            Label(box, $"[{System.Array.IndexOf(GameRules.Tricks(me.role), me.task) + 1}] {TaskText(me)}", 30, Orange, TextAnchor.MiddleCenter);
            return;
        }
        if (target == null || Camera.main == null) return;
        Vector3 goal = target.transform.position + Vector3.up * 0.4f;
        Vector3 point = Camera.main.WorldToScreenPoint(goal) / scale;
        if (point.z < 0f) point = new Vector3(width - point.x, 0f, 0f);
        float x = Mathf.Clamp(point.x, 130f, width - 130f), y = Mathf.Clamp(1024f - point.y, 440f, 900f);
        float up = target.transform.position.y - own.y;
        string floor = up > 1.8f ? "  upstairs" : up < -1.8f ? "  downstairs" : "";
        Fill(new Rect(x - 7f, y - 34f, 14f, 14f), Orange);
        Label(new Rect(x - 200f, y - 16f, 400f, 30f), $"{GameRules.NameOf(me.taskTarget)}   {Vector3.Distance(goal, own):F0} m{floor}", 20, Orange, TextAnchor.MiddleCenter);
    }

    /// <summary>The desk of the hacked player: all cameras of a floor at once, and buttons for what the house should do.</summary>
    private void DrawDesk(GameRules.Seat me, float width)
    {
        Color pale = new Color(0.75f, 1f, 0.8f);
        Fill(new Rect(0f, 0f, width, 1024f), new Color(0.012f, 0.03f, 0.02f, 1f));
        for (int f = 0; f < Floors.Length; f++)
        {
            if (!Button(new Rect(40f + f * 214f, 36f, 200f, 46f), Floors[f], FloorOf(room) == f ? pale : new Color(0.75f, 1f, 0.8f, 0.45f), true) || FloorOf(room) == f) continue;
            for (int i = 0; i < House.Cameras; i++) if (FloorOf(i) == f) { Select(i); break; }
        }
        Label(new Rect(700f, 26f, width - 1130f, 66f), enlarged ? "click for all cameras" : me.role == GameRules.Role.Hacked ? "click twice to enlarge" : "click a camera to select it, again to enlarge it", 18, new Color(0.75f, 1f, 0.8f, 0.6f), TextAnchor.MiddleLeft);
        // Where the AI walks around as this player
        if (me.role == GameRules.Role.Hacked)
        {
            int mine = -1;
            foreach (PlayerCharacter body in bodies) if (body != null && body != PlayerCharacter.Local && body.Identity == me.id) mine = House.CameraAt(body.transform.position + Vector3.down);
            if (Button(new Rect(width - 800f, 36f, 330f, 46f), mine < 0 ? "your body: hallway" : $"your body: {House.RoomName(mine)}", Orange, mine >= 0)) Select(mine);
        }

        bool working = Rules.CurrentPhase == GameRules.Phase.Hunt && me.alive && me.IsPrisoner;
        Rect area = new Rect(40f, 100f, width - 500f, 780f);
        if (enlarged)
        {
            float w = Mathf.Min(area.width, area.height * 16f / 9f);
            if (DrawCamera(new Rect(area.x, area.y, w, w * 9f / 16f), room, me, working, 26)) enlarged = false;
        }
        else
        {
            int columns = shown.Count > 9 ? 4 : 3;
            float w = Mathf.Min((area.width - Gap * (columns - 1)) / columns, (area.height - Gap * 2f) / 3f * 16f / 9f), h = w * 9f / 16f;
            for (int i = 0; i < shown.Count; i++)
            {
                if (!DrawCamera(new Rect(area.x + i % columns * (w + Gap), area.y + i / columns * (h + Gap), w, h), shown[i], me, working, 17)) continue;
                if (shown[i] == room) enlarged = true;
                else Select(shown[i]);
                break; // the list may be a different one now
            }
        }
        for (float y = Mathf.Repeat(Time.time * 6f, 4f); y < 1024f; y += 4f) Fill(new Rect(0f, y, width - 440f, 1.2f), new Color(0f, 0f, 0f, 0.22f));
        if (Time.time < messageUntil) Label(new Rect(40f, 905f, width - 500f, 80f), message, 28, Fade(Color.white, messageUntil - Time.time), TextAnchor.UpperCenter);

        float x = width - 420f;
        if (Button(new Rect(x, 822f, 380f, 58f), $"[{Keys.Label(GameKey.Interact)}]  stand up", new Color(1f, 1f, 1f, 0.8f), true)) SetWatching(false);
        if (!working)
        {
            Label(new Rect(x, 100f, 380f, 80f), "you are dead\nyou can only watch...", 24, new Color(1f, 1f, 1f, 0.7f), TextAnchor.UpperLeft);
            return;
        }
        Color air = me.gas > 70f ? Red : Gas;
        Label(new Rect(x, 36f, 260f, 34f), "gas in your chamber", 22, Color.white, TextAnchor.UpperLeft);
        Label(new Rect(x + 280f, 36f, 100f, 34f), $"{Mathf.CeilToInt(me.gas)}%", 24, air, TextAnchor.UpperRight);
        Fill(new Rect(x, 74f, 380f, 12f), new Color(1f, 1f, 1f, 0.15f));
        Fill(new Rect(x, 74f, 3.8f * me.gas, 12f), air);

        bool ghost = me.role == GameRules.Role.Hologram;
        Rect task = new Rect(x, 104f, 380f, 104f);
        if (me.task != GameRules.Trick.None)
        {
            Fill(new Rect(task.x - 2f, task.y - 2f, task.width + 4f, task.height + 4f), Orange);
            Fill(task, new Color(0.03f, 0.025f, 0.01f));
            Label(new Rect(x + 14f, 110f, 260f, 28f), "the ai wants you to", 18, new Color(1f, 1f, 1f, 0.7f), TextAnchor.UpperLeft);
            Label(new Rect(x + 246f, 110f, 120f, 28f), Clock(Mathf.Max(0f, me.taskUntil - Rules.Now)), 20, Orange, TextAnchor.UpperRight);
            Label(new Rect(x + 14f, 136f, 356f, 32f), TaskText(me), 22, Orange, TextAnchor.UpperLeft);
            PlayerCharacter target = FindTarget(me);
            float high = target == null ? 0f : target.transform.position.y - 1f;
            string where = Floors[high < -1.5f ? 0 : high < 2f ? 1 : 2];
            Label(new Rect(x + 14f, 172f, 356f, 28f), me.taskTarget == GameRules.Nobody ? "press the marked button" : target == null ? "" : $"find {GameRules.NameOf(me.taskTarget)} on the cameras: {where}", 17, new Color(1f, 1f, 1f, 0.65f), TextAnchor.UpperLeft);
        }
        else Label(task, "the ai is thinking...", 22, new Color(1f, 1f, 1f, 0.6f), TextAnchor.MiddleLeft);

        bool ready = Time.time >= trickReady;
        if (ghost)
        {
            // Holograms have to be there themselves
            if (Button(new Rect(x, 264f, 380f, 58f), $"[1]  go to the {House.RoomName(room)}", me.task != GameRules.Trick.None ? Orange : Color.white, true)) Appear();
            Label(new Rect(x, 336f, 380f, 220f), $"nobody can see you there, until you show yourself and scream\n\n[{Keys.Label(GameKey.Home)}] always brings you back to these screens", 18, new Color(1f, 1f, 1f, 0.65f), TextAnchor.UpperLeft);
        }
        else
        {
            GameRules.Trick[] tricks = GameRules.Tricks(me.role);
            for (int i = 0; i < tricks.Length; i++)
            {
                string text = tricks[i] == GameRules.Trick.Monster ? $"[{i + 1}]  send a monster: {House.RoomName(room)}" : $"[{i + 1}]  {TrickTexts[(int)tricks[i]]}";
                if (Button(new Rect(x, 236f + i * 68f, 380f, 58f), text, me.task == tricks[i] ? Orange : Color.white, ready)) UsePower(me, i);
            }
            if (!ready) Label(new Rect(x, 512f, 380f, 30f), $"ready again in {Mathf.CeilToInt(trickReady - Time.time)}", 18, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperCenter);
            Label(new Rect(x, 550f, 380f, 120f), "lights, noises and doors work in the whole house. a monster needs somebody in the selected room", 17, new Color(1f, 1f, 1f, 0.55f), TextAnchor.UpperLeft);
        }
        if (me.IsPrisoner) DrawHaze(me, width, 0.55f);
    }

    /// <summary>True if it was clicked.</summary>
    private bool DrawCamera(Rect rect, int index, GameRules.Seat me, bool working, int size)
    {
        Color frame = index == room ? new Color(0.75f, 1f, 0.8f) : new Color(0.75f, 1f, 0.8f, 0.2f);
        float line = index == room ? 4f : 2f;
        Fill(new Rect(rect.x - line, rect.y - line, rect.width + line * 2f, rect.height + line * 2f), frame);
        Fill(rect, Color.black);
        if (pictures.TryGetValue(index, out RenderTexture picture)) GUI.DrawTexture(rect, picture, ScaleMode.StretchToFill, false);
        Fill(rect, new Color(0.05f, 0.3f, 0.12f, 0.12f));
        Fill(new Rect(rect.x, rect.yMax - size * 1.7f, rect.width, size * 1.7f), new Color(0f, 0f, 0f, 0.6f));
        Label(new Rect(rect.x + 8f, rect.yMax - size * 1.7f, rect.width - 16f, size * 1.7f), $"{index + 1:00}  {House.RoomName(index)}", size, new Color(0.85f, 1f, 0.88f), TextAnchor.MiddleLeft);
        if (motion.Contains(index) && Mathf.Repeat(Time.time, 1f) < 0.65f)
        {
            Fill(new Rect(rect.xMax - 20f, rect.y + 9f, 11f, 11f), Red);
            Label(new Rect(rect.xMax - 124f, rect.y + 3f, 98f, 24f), "motion", 16, Color.white, TextAnchor.MiddleRight);
        }
        if (working && motion.Contains(index) && marks.TryGetValue(index, out var list))
            foreach ((Vector2 place, string who, bool own) in list)
            {
                float big = size * (own ? 1.1f : 0.6f);
                Vector2 head = new Vector2(rect.x + place.x * rect.width, rect.y + (1f - place.y) * rect.height);
                head.y = Mathf.Clamp(head.y, rect.y + big + size * 1.5f, rect.yMax);
                GUI.color = own ? Orange : new Color(1f, 1f, 1f, 0.85f);
                GUI.DrawTexture(new Rect(head.x - big * 0.5f, head.y - big, big, big), Arrow);
                GUI.color = Color.white;
                Label(new Rect(head.x - 80f, head.y - big - size * 1.5f, 160f, size * 1.6f), who, size - 2, own ? Orange : Color.white, TextAnchor.LowerCenter);
            }
        return GUI.Button(rect, GUIContent.none, GUIStyle.none);
    }

    /// <summary>A triangle that points down.</summary>
    private Texture2D Arrow
    {
        get
        {
            if (arrow != null) return arrow;
            arrow = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++) arrow.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(y * 0.5f - Mathf.Abs(x - 15.5f) + 0.5f)));
            arrow.Apply();
            return arrow;
        }
    }

    private bool Button(Rect rect, string text, Color color, bool usable)
    {
        bool over = usable && rect.Contains(Event.current.mousePosition);
        color = Fade(color, usable ? 1f : 0.3f);
        Fill(rect, color);
        Fill(new Rect(rect.x + 2f, rect.y + 2f, rect.width - 4f, rect.height - 4f), over ? new Color(0.12f, 0.2f, 0.15f) : new Color(0.02f, 0.045f, 0.03f));
        Label(new Rect(rect.x + 16f, rect.y, rect.width - 24f, rect.height), text, 22, color, TextAnchor.MiddleLeft);
        return GUI.Button(rect, GUIContent.none, GUIStyle.none) && usable;
    }

    private void DrawEnd(float width, float middle)
    {
        bool won = Rules.CurrentPhase == GameRules.Phase.Escaped;
        Fill(new Rect(0f, 0f, width, 1024f), new Color(0f, 0f, 0f, 0.86f));
        Label(new Rect(middle - 600f, 170f, 1200f, 90f), won ? "you escaped the house" : "the ai has won", 64, won ? Color.white : Red, TextAnchor.MiddleCenter);
        Label(new Rect(middle - 600f, 255f, 1200f, 40f), won ? "but it is still in there..." : "it is all of you now", 26, new Color(1f, 1f, 1f, 0.7f), TextAnchor.MiddleCenter);
        for (int i = 0; i < Rules.Count; i++)
        {
            GameRules.Seat seat = Rules.Get(i);
            string fate = !seat.alive ? "died" : seat.role == GameRules.Role.Escaped ? "escaped" : seat.role == GameRules.Role.Hologram ? "trapped as a hologram" : won ? "left behind" : "belongs to the ai";
            float y = 360f + i * 48f;
            Label(new Rect(middle - 330f, y, 300f, 40f), GameRules.NameOf(seat.id), 28, seat.id == Rules.HackedId ? Orange : Color.white, TextAnchor.MiddleRight);
            Label(new Rect(middle, y, 500f, 40f), "    " + fate + (seat.id == Rules.HackedId ? "   (was hacked)" : ""), 22, new Color(1f, 1f, 1f, 0.75f), TextAnchor.MiddleLeft);
        }
        Rect button = new Rect(middle - 190f, 850f, 380f, 66f);
        if (!continues)
        {
            if (!Button(button, "", Color.white, true) && !Input.GetKeyDown(KeyCode.Return)) { Label(button, "continue to the lobby", 26, Color.white, TextAnchor.MiddleCenter); return; }
            continues = true;
            Rules.ContinueServerRpc();
        }
        else Label(button, $"waiting for the others   {Rules.Continued}", 22, new Color(1f, 1f, 1f, 0.65f), TextAnchor.MiddleCenter);
    }

    private static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
    private static Color Fade(Color color, float alpha) => new Color(color.r, color.g, color.b, color.a * Mathf.Clamp01(alpha));

    private void Label(Rect rect, string text, int size, Color color, TextAnchor anchor)
    {
        if (string.IsNullOrEmpty(text)) return;
        style.fontSize = size;
        style.alignment = anchor;
        style.normal.textColor = new Color(0f, 0f, 0f, 0.8f * color.a);
        GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), text, style);
        style.normal.textColor = color;
        GUI.Label(rect, text, style);
    }

    private static void Fill(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }
}
