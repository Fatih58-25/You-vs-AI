using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Everything the rules write on the screen: goal, messages, introduction, oxygen and tasks of the prisoners,
/// the surveillance screens and the end of a match.
/// </summary>
public class RulesUI : MonoBehaviour
{
    private static RulesUI current;

    [SerializeField] private Font font;

    private static readonly Color Orange = new Color(0.902f, 0.525f, 0f), Red = new Color(0.773f, 0.047f, 0.047f), Blue = new Color(0.45f, 0.75f, 1f), Green = new Color(0.169f, 0.635f, 0f);
    private static readonly string[] TrickTexts = { "", "flicker the lights", "make a noise", "slam a door", "send a monster", "lie in the chat", "move an item", "set a trap" };

    private string message = "";
    private float messageUntil;
    private GUIStyle style;

    // Surveillance
    private bool watching;
    private int room;
    private Camera eye;
    private Color darkness;
    private float trickReady;

    // Introduction
    private readonly bool[] learned = new bool[5];
    private bool introSkipped;
    private Vector3 introStart;

    /// <summary>In front of the screens the keys belong to them.</summary>
    public static bool Watching => current != null && current.watching;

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
        Camera.onPreCull += NightVision;
        Camera.onPostRender += NoNightVision;
    }

    void OnDestroy()
    {
        Camera.onPreCull -= NightVision;
        Camera.onPostRender -= NoNightVision;
        if (current == this) current = null;
    }

    private static GameRules Rules => GameRules.Instance;
    private static bool Playing => Rules != null && Rules.IsSpawned && Rules.CurrentPhase != GameRules.Phase.None;

    void Update()
    {
        if (!Playing || !Rules.TryGetLocal(out GameRules.Seat me))
        {
            if (watching) SetWatching(false);
            for (int i = 0; i < learned.Length; i++) learned[i] = false;
            introSkipped = false;
            introStart = Vector3.zero;
            return;
        }

        UpdateIntro();
        bool hunt = Rules.CurrentPhase == GameRules.Phase.Hunt;
        bool dead = !me.alive && Rules.CurrentPhase < GameRules.Phase.Escaped;
        // The dead keep watching, after a moment on the floor
        if (dead && !watching && PlayerStats.LocalInstance.IsDead && Time.time > messageUntil) SetWatching(true);
        if (watching && !dead && !(hunt && me.role == GameRules.Role.Hacked)) SetWatching(false);
        if (PauseMenuUI.IsOpen || LobbyUI.UsesKeys) return;

        if (watching)
        {
            int count = ItemSpawner.Instance.roomNames.Length;
            int step = (Input.GetKeyDown(KeyCode.RightArrow) || Keys.Down(GameKey.Right) ? 1 : 0) - (Input.GetKeyDown(KeyCode.LeftArrow) || Keys.Down(GameKey.Left) ? 1 : 0);
            if (step != 0) LookInto((room + step + count) % count);
            if (Keys.Down(GameKey.Interact) && !dead) SetWatching(false);
        }
        if (hunt && me.alive && me.IsPrisoner && (watching || me.role == GameRules.Role.Hologram)) UsePower(me);
    }

    /// <summary>Number keys: tricks for the AI in the shown room, or where the hologram stands. The last one secretly helps.</summary>
    private void UsePower(GameRules.Seat me)
    {
        if (Time.time < trickReady) return;
        GameRules.Trick[] tricks = GameRules.Tricks(me.role);
        int here = me.role == GameRules.Role.Hologram ? ItemSpawner.Instance.RoomAt(FPSController.LocalInstance.transform.position + Vector3.down) : room;
        for (int i = 0; i <= tricks.Length; i++)
        {
            if (!Input.GetKeyDown(KeyCode.Alpha1 + i)) continue;
            if (i == tricks.Length) Rules.HelpServerRpc();
            else if (here >= 0) Rules.TrickServerRpc(tricks[i], here);
            else return;
            trickReady = Time.time + 5.2f;
            return;
        }
    }

    // --- Surveillance ---

    // Brighter only for this one camera
    private void NightVision(Camera camera)
    {
        if (camera != eye) return;
        darkness = RenderSettings.ambientLight;
        RenderSettings.ambientLight = new Color(0.17f, 0.3f, 0.21f);
    }

    private void NoNightVision(Camera camera)
    {
        if (camera == eye) RenderSettings.ambientLight = darkness;
    }

    private void SetWatching(bool on)
    {
        if (watching == on || FPSController.LocalInstance == null) return;
        watching = on;
        Camera own = FPSController.LocalInstance.GetComponentInChildren<Camera>(true);
        AudioListener ears = own.GetComponent<AudioListener>();
        if (on)
        {
            if (eye == null)
            {
                eye = new GameObject("Surveillance", typeof(Camera), typeof(AudioListener)) { tag = "MainCamera" }.GetComponent<Camera>();
                eye.fieldOfView = 78f;
                eye.nearClipPlane = 0.05f;
                eye.farClipPlane = 32f;
            }
            LookInto(room);
        }
        eye.gameObject.SetActive(on);
        own.enabled = !on;
        ears.enabled = !on;
        FPSController.LocalInstance.SetMenuOpen(on);
        if (on) FPSController.LocalInstance.SetCursorLocked(true); // no mouse needed
    }

    /// <summary>From a corner of the room under the ceiling to its middle.</summary>
    private void LookInto(int index)
    {
        room = index;
        ItemSpawner spots = ItemSpawner.Instance;
        Vector3 middle = spots.RoomCenter(room), corner = middle;
        float best = 0f;
        for (int i = 0; i < spots.points.Length; i++)
        {
            if (spots.pointRooms[i] != room || spots.pointOnFurniture[i]) continue;
            float distance = Vector3.Distance(spots.points[i], middle);
            if (distance <= best || Physics.Linecast(spots.points[i] + Vector3.up * 2.2f, middle + Vector3.up * 1.6f, ~0, QueryTriggerInteraction.Ignore)) continue;
            (corner, best) = (spots.points[i], distance);
        }
        eye.transform.position = corner + Vector3.up * 2.35f;
        Vector3 way = middle + Vector3.up * 0.7f - eye.transform.position;
        eye.transform.rotation = way.sqrMagnitude < 0.5f ? Quaternion.Euler(60f, 0f, 0f) : Quaternion.LookRotation(way);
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

        if (watching) DrawScreen(me, width, middle);
        if (Rules.CurrentPhase >= GameRules.Phase.Escaped)
        {
            DrawEnd(width, middle);
            return;
        }
        if (Time.time < messageUntil) Label(new Rect(middle - 460f, 225f, 920f, 90f), message, 28, Fade(Color.white, messageUntil - Time.time), TextAnchor.UpperCenter);

        bool bagOpen = InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;
        if (bagOpen) return;
        if (Rules.CurrentPhase == GameRules.Phase.Keys && !introSkipped && InOwnChamber(me)) DrawIntro();
        else DrawGoal(me);
        if (Rules.CurrentPhase == GameRules.Phase.Hunt && me.alive && me.IsPrisoner) DrawPrisoner(me, width);
        DrawPortraitHint(me, middle);
    }

    private void DrawGoal(GameRules.Seat me)
    {
        string text = "", more = "";
        switch (Rules.CurrentPhase)
        {
            case GameRules.Phase.Keys:
                text = $"find all keys   {MatchManager.Instance.KeysFound}/{Rules.Count}";
                bool have = InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.HasItemOfType(ItemType.Key);
                more = have ? "you have your key. help the others!" : "everyone needs one key";
                break;
            case GameRules.Phase.Hunt when !me.alive:
                text = "you are dead";
                more = "you can only watch...";
                break;
            case GameRules.Phase.Hunt when me.role == GameRules.Role.Active:
                text = "who is not human?";
                more = Rules.VoteOpensIn > 0f ? $"voting opens in {Clock(Rules.VoteOpensIn)}" : $"stamp a portrait in the start hallway, {Rules.StampsNeeded} stamps decide";
                if (MatchManager.Instance.PowerOut) more += "\nrepair a generator in the basement";
                break;
            case GameRules.Phase.Escape when me.alive:
                bool below = House.IsInHall(FPSController.LocalInstance.transform.position);
                int elevator = Rules.Elevator(me.chamber);
                text = me.role == GameRules.Role.Escaped ? "you are free!" : "escape!";
                more = me.role == GameRules.Role.Escaped ? "wait for the others" : below
                    ? Rules.ExitOpen ? "through the big door and up the stairs!" : Rules.ExitCounting ? $"the exit opens when everyone is here, or in {Clock(Rules.ExitOpensIn)}" : ""
                    : elevator == 0 ? InOwnChamber(me) ? "open the elevator with your key" : "go to your own chamber" : elevator == 1 ? "step into the elevator" : "";
                break;
        }
        Label(new Rect(40f, 36f, 800f, 40f), text, 28, Color.white, TextAnchor.UpperLeft);
        Label(new Rect(40f, 72f, 800f, 80f), more, 20, new Color(1f, 1f, 1f, 0.75f), TextAnchor.UpperLeft);
    }

    private void DrawIntro()
    {
        string[] lines =
        {
            $"[{Keys.Label(GameKey.Voice)}] make a sound", $"[{Keys.Label(GameKey.Chat)}] write in the chat",
            $"[{Keys.Label(GameKey.Forward)}{Keys.Label(GameKey.Left)}{Keys.Label(GameKey.Back)}{Keys.Label(GameKey.Right)}] walk   [{Keys.Label(GameKey.Crouch)}] sneak",
            $"[{Keys.Label(GameKey.Interact)}] use things, like the door", $"[{Keys.Label(GameKey.Dance)}] choose a dance"
        };
        Fill(new Rect(28f, 28f, 420f, 300f), new Color(0f, 0f, 0f, 0.55f));
        Label(new Rect(48f, 40f, 400f, 40f), "your chamber", 28, Color.white, TextAnchor.UpperLeft);
        for (int i = 0; i < lines.Length; i++)
        {
            Fill(new Rect(50f, 95f + i * 34f, 14f, 14f), learned[i] ? Green : new Color(1f, 1f, 1f, 0.25f));
            Label(new Rect(78f, 88f + i * 34f, 370f, 30f), lines[i], 20, learned[i] ? new Color(1f, 1f, 1f, 0.5f) : Color.white, TextAnchor.UpperLeft);
        }
        Label(new Rect(48f, 262f, 390f, 60f), "once you leave there is no way back in\n[backspace] skip", 17, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperLeft);
    }

    private void DrawPrisoner(GameRules.Seat me, float width)
    {
        float x = width - 400f, y = 90f;
        Fill(new Rect(x - 20f, y - 14f, 390f, 330f), new Color(0f, 0f, 0f, 0.6f));
        Label(new Rect(x, y, 200f, 30f), "oxygen", 22, Color.white, TextAnchor.UpperLeft);
        Label(new Rect(x + 150f, y, 200f, 30f), $"{Mathf.CeilToInt(me.oxygen)}%", 22, me.oxygen < 30f ? Red : Blue, TextAnchor.UpperRight);
        Fill(new Rect(x, y + 34f, 350f, 12f), new Color(1f, 1f, 1f, 0.15f));
        Fill(new Rect(x, y + 34f, 3.5f * me.oxygen, 12f), me.oxygen < 30f ? Red : Blue);

        if (me.task != GameRules.Trick.None)
        {
            Label(new Rect(x, y + 62f, 350f, 30f), "the ai wants:", 18, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperLeft);
            Label(new Rect(x, y + 84f, 360f, 30f), $"{TrickTexts[(int)me.task]} in the {House.RoomName(me.taskRoom)}", 20, Orange, TextAnchor.UpperLeft);
            Label(new Rect(x + 150f, y + 62f, 200f, 30f), Clock(Mathf.Max(0f, me.taskUntil - Rules.Now)), 18, Orange, TextAnchor.UpperRight);
        }
        else Label(new Rect(x, y + 72f, 350f, 30f), "the ai is thinking...", 20, new Color(1f, 1f, 1f, 0.6f), TextAnchor.UpperLeft);

        if (me.role == GameRules.Role.Hacked && !watching)
        {
            Label(new Rect(x, y + 130f, 350f, 60f), "use your screens to reach the house", 18, Color.white, TextAnchor.UpperLeft);
            return;
        }
        GameRules.Trick[] tricks = GameRules.Tricks(me.role);
        float alpha = Time.time < trickReady ? 0.3f : 1f;
        for (int i = 0; i <= tricks.Length; i++)
            Label(new Rect(x, y + 126f + i * 27f, 350f, 30f), $"[{i + 1}] {(i == tricks.Length ? "secretly give the others a sign" : TrickTexts[(int)tricks[i]])}", 18,
                i == tricks.Length ? Fade(Green, alpha) : new Color(1f, 1f, 1f, alpha), TextAnchor.UpperLeft);
        if (me.role == GameRules.Role.Hologram)
        {
            int here = ItemSpawner.Instance.RoomAt(FPSController.LocalInstance.transform.position + Vector3.down);
            Label(new Rect(x, y + 270f, 350f, 30f), here >= 0 ? $"you are in the {House.RoomName(here)}" : "you are in the hallway", 17, Blue, TextAnchor.UpperLeft);
        }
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

    private void DrawScreen(GameRules.Seat me, float width, float middle)
    {
        // Old monitor: lines, a rolling bar and dark edges
        for (float y = Mathf.Repeat(Time.time * 6f, 4f); y < 1024f; y += 4f) Fill(new Rect(0f, y, width, 1.3f), new Color(0f, 0f, 0f, 0.28f));
        Fill(new Rect(0f, Mathf.Repeat(Time.time * 130f, 1200f) - 150f, width, 90f), new Color(0.6f, 1f, 0.75f, 0.035f));
        Fill(new Rect(0f, 0f, width, 1024f), new Color(0.05f, 0.3f, 0.12f, 0.16f));
        Label(new Rect(middle - 400f, 40f, 800f, 40f), $"cam {room + 1:00}   {House.RoomName(room)}", 28, new Color(0.75f, 1f, 0.8f), TextAnchor.MiddleCenter);
        if (Mathf.Repeat(Time.time, 1.2f) < 0.7f) Fill(new Rect(middle - 230f, 53f, 14f, 14f), Red);
        string keys = $"[{Keys.Label(GameKey.Left)}] [{Keys.Label(GameKey.Right)}] change camera" + (me.alive ? $"   [{Keys.Label(GameKey.Interact)}] stand up" : "");
        Label(new Rect(middle - 400f, 940f, 800f, 40f), keys, 20, new Color(0.75f, 1f, 0.8f, 0.8f), TextAnchor.MiddleCenter);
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
            Label(new Rect(middle, y, 500f, 40f), fate + (seat.id == Rules.HackedId ? "   (was hacked)" : ""), 22, new Color(1f, 1f, 1f, 0.75f), TextAnchor.MiddleLeft);
        }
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
