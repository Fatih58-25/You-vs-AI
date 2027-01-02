using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// What the players do together before the lights go out. Nobody can solve any of it alone or without talking, so everybody shows how he writes,
/// whether he comes when called and whether he stays with the others. That is what the AI learns from.
/// Question: everyone answers the house in the chat. Code: everyone knows one digit. Levers: several have to be pulled at the same time in different rooms.
/// Meeting: agree on a room and all go there. The server decides, lives on the MatchManager object.
/// </summary>
public class TeamTasks : NetworkBehaviour
{
    public static TeamTasks Instance { get; private set; }

    public enum Kind : byte { None, Question, Code, Levers, Meeting, Finished }

    /// <summary>A lever on a wall or the safe. Built and placed by the build tool.</summary>
    [Serializable]
    public class Station
    {
        public Transform place;
        public Renderer lamp;
        [Tooltip("Turns when it is pulled. The door of the safe.")]
        public Transform handle;
        public int room;
    }

    /// <summary>All keys are in the safe and not somewhere in the house.</summary>
    public static bool KeysInSafe => Instance != null && Instance.safe != null && Instance.safe.place != null;
    public bool SafeIsOpen => safeOpen.Value;
    public int SafeRoom => safe.room;

    [SerializeField] private Station[] levers = new Station[0];
    [SerializeField] private Station safe;
    [SerializeField] private Light safeLight;
    [SerializeField] private AudioClip leverSound, doneSound, wrongSound;
    [SerializeField] private Font font;

    [Header("Rules")]
    [Tooltip("The AI needs something to learn from. Until there are this many messages the house asks another question.")]
    [SerializeField] private int messagesNeeded = 10;
    [SerializeField] private int messagesEach = 2;
    [SerializeField] private int moreQuestions = 3;
    [Tooltip("How long a pulled lever stays down.")]
    [SerializeField] private float leverSeconds = 10f;
    [SerializeField] private float pause = 14f;
    [Tooltip("After this time a task is skipped, nobody has to get stuck. Question, code, levers, meeting.")]
    [SerializeField] private float[] patience = { 55f, 240f, 240f, 180f };

    private static readonly string[] Questions =
    {
        "who of you would die first in a horror movie?", "which room of this house would you never enter alone?", "what would you do if one of you was not human?",
        "who of you is the best liar?", "hide or run, what would you do?", "what was the scariest thing you have seen here so far?", "who would you trust with your life, and who not?"
    };

    private readonly NetworkVariable<Kind> kind = new NetworkVariable<Kind>(Kind.None);
    private readonly NetworkVariable<int> round = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> detail = new NetworkVariable<int>(0); // question number, or the room most are in
    private readonly NetworkVariable<int> progress = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> needed = new NetworkVariable<int>(0);
    private readonly NetworkVariable<uint> chosen = new NetworkVariable<uint>(0);
    private readonly NetworkVariable<bool> safeOpen = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<uint> pulled = new NetworkVariable<uint>(0);

    // Server only
    private readonly Dictionary<ulong, int> written = new Dictionary<ulong, int>();
    private readonly Dictionary<ulong, List<(int place, int digit)>> digits = new Dictionary<ulong, List<(int, int)>>();
    private readonly HashSet<ulong> took = new HashSet<ulong>(), told = new HashSet<ulong>();
    private readonly Dictionary<int, float> pulledUntil = new Dictionary<int, float>();
    private string code = "";
    private int keysAdded;
    private bool solved;
    private float startedAt;
    private int meetRoom = -1;

    // This computer only
    private string note = "";
    private bool entering;
    private string entered = "";
    private static int escapeFrame = -1;
    private GUIStyle style;
    private static readonly int Emission = Shader.PropertyToID("_EmissionColor");

    /// <summary>Typing the code, the other keys do nothing then.</summary>
    public static bool UsesKeys => Instance != null && Instance.entering;
    public static bool UsesEscape => UsesKeys || escapeFrame == Time.frameCount;
    public Kind Current => kind.Value;
    public bool Done => kind.Value == Kind.Finished;
    public int Round => round.Value;
    public int Needed => needed.Value;
    public float Age => Time.time - startedAt;
    public int MeetRoom => meetRoom;
    public bool AllTold => told.Count >= digits.Count;
    public Vector3 SafeFloor => Front(safe, 1f);
    public Vector3 LeverFloor(int index) => Front(levers[index]);
    public int LeverRoom(int index) => levers[index].room;
    public IEnumerable<int> ChosenLevers => Enumerable.Range(0, levers.Length).Where(i => (chosen.Value & (1u << i)) != 0);
    public bool IsPulled(int index) => (pulled.Value & (1u << index)) != 0;
    private static Vector3 Front(Station s, float away = 0.75f) => new Vector3(s.place.position.x, ItemSpawner.Instance.RoomCenter(s.room).y, s.place.position.z) + Vector3.ProjectOnPlane(s.place.forward, Vector3.up).normalized * away;

    void Awake()
    {
        Instance = this;
        for (int i = 0; i < levers.Length; i++) Prepare(levers[i], i);
        if (!KeysInSafe) return;
        Prepare(safe, -1);
        // So nobody walks into it
        BoxCollider body = safe.place.gameObject.AddComponent<BoxCollider>();
        body.center = new Vector3(0f, 0f, 0.17f);
        body.size = new Vector3(0.76f, 0.62f, 0.34f);
    }

    private static void Prepare(Station s, int index)
    {
        BoxCollider area = s.place.gameObject.AddComponent<BoxCollider>();
        area.isTrigger = true;
        area.size = new Vector3(0.6f, 0.9f, 0.6f);
        s.place.gameObject.AddComponent<Use>().index = index;
    }

    /// <summary>The part that reacts to the interact key.</summary>
    public class Use : MonoBehaviour, IInteractable
    {
        public int index;
        public Vector3 GetIndicatorWorldPosition() => transform.position;
        public bool CanInteract(GameObject interactor)
        {
            TeamTasks t = Instance;
            if (t == null || !t.IsSpawned || !GameRules.LocalIsFree || t.entering) return false;
            return index < 0 ? t.Current == Kind.Code : t.Current == Kind.Levers && (t.chosen.Value & (1u << index)) != 0 && !t.IsPulled(index);
        }
        public void Interact(GameObject interactor)
        {
            if (!CanInteract(interactor)) return;
            if (index >= 0) Instance.PullServerRpc(index);
            else Instance.Enter(true);
        }
    }

    // --- Server: one after the other ---

    public void Begin()
    {
        if (!IsServer) return;
        Skip();
        written.Clear();
        round.Value = 0;
        safeOpen.Value = false;
        keysAdded = 0;
        StartCoroutine(Run());
    }

    /// <summary>Server only: back in the lobby, or a test that starts right in the dark.</summary>
    public void Skip()
    {
        if (!IsServer) return;
        StopAllCoroutines();
        kind.Value = Kind.None;
        safeOpen.Value = false;
        pulled.Value = chosen.Value = 0;
        pulledUntil.Clear();
        NoteClientRpc("");
    }

    /// <summary>Server only: a key for everybody who still needs one.</summary>
    private void OpenSafe()
    {
        if (!KeysInSafe || safeOpen.Value) return;
        safeOpen.Value = true;
        foreach (ulong id in Living) if (!MatchManager.Instance.HasFound(id, ItemType.Key)) AddKey();
    }

    /// <summary>Server only: puts one more key on the upper shelf.</summary>
    public void AddKey()
    {
        int i = keysAdded++ % 8;
        ItemSpawner.Instance.SpawnAt(ItemType.Key, safe.place.TransformPoint(new Vector3(-0.24f + i % 4 * 0.16f, 0.02f, i < 4 ? 0.24f : 0.11f)));
    }

    /// <summary>For testing: as if everything had been solved.</summary>
    public void Finish()
    {
        Skip();
        kind.Value = Kind.Finished;
        OpenSafe();
        MatchManager.Instance.CheckPowerCut();
    }

    private IEnumerator Run()
    {
        yield return new WaitForSeconds(pause * 0.7f);
        int question = Random.Range(0, Questions.Length);
        foreach (Kind next in new[] { Kind.Question, Kind.Code, Kind.Levers, Kind.Meeting })
        {
            yield return Play(next, question);
            yield return new WaitForSeconds(pause);
        }
        for (int i = 1; i <= moreQuestions && !EnoughWritten; i++)
        {
            yield return Play(Kind.Question, (question + i * 2) % Questions.Length);
            yield return new WaitForSeconds(pause * 0.5f);
        }
        kind.Value = Kind.Finished;
        Debug.Log($"[Tasks] all done, {written.Values.Sum()} messages");
        foreach (ulong id in Living) if (id < GameRules.FirstBotId) Debug.Log($"[Tasks] what the ai knows about {GameRules.NameOf(id)}: {GameRules.Instance.HabitsOf(id)}");
        MatchManager.Instance.CheckPowerCut();
    }

    private static IEnumerable<ulong> Living
    {
        get
        {
            GameRules rules = GameRules.Instance;
            for (int i = 0; i < rules.Count; i++) if (rules.Get(i).alive) yield return rules.Get(i).id;
        }
    }

    private bool EnoughWritten => written.Values.Sum() >= messagesNeeded && Living.Where(id => id < GameRules.FirstBotId).All(id => written.TryGetValue(id, out int count) && count >= messagesEach);

    private IEnumerator Play(Kind next, int question)
    {
        List<ulong> living = Living.ToList();
        took.Clear();
        solved = false;
        startedAt = Time.time;
        progress.Value = 0;
        needed.Value = living.Count;
        pulled.Value = 0;
        pulledUntil.Clear();
        meetRoom = -1;
        detail.Value = next == Kind.Question ? question : -1;
        if (next == Kind.Code) ShareCode(living);
        if (next == Kind.Levers)
        {
            needed.Value = Mathf.Clamp(living.Count, 1, Mathf.Min(3, levers.Length));
            uint pick = 0;
            foreach (int i in Enumerable.Range(0, levers.Length).OrderBy(_ => Random.value).Take(needed.Value)) pick |= 1u << i;
            chosen.Value = pick;
        }
        kind.Value = next;
        round.Value++;
        AnnounceClientRpc(next, question, needed.Value);
        Debug.Log($"[Tasks] {next}");

        float limit = Time.time + patience[(int)next - 1], held = 0f;
        while (!solved && Time.time < limit)
        {
            yield return new WaitForSeconds(0.25f);
            switch (next)
            {
                case Kind.Question:
                    progress.Value = living.Count(took.Contains);
                    solved = Living.All(took.Contains);
                    break;
                case Kind.Levers:
                    uint down = 0;
                    foreach (KeyValuePair<int, float> lever in pulledUntil) if (Time.time < lever.Value) down |= 1u << lever.Key;
                    pulled.Value = down;
                    progress.Value = Enumerable.Range(0, levers.Length).Count(i => (down & chosen.Value & (1u << i)) != 0);
                    solved = (down & chosen.Value) == chosen.Value;
                    break;
                case Kind.Meeting:
                    Crowd crowd = GameRules.Instance.Crowd;
                    var most = crowd.people.Values.Where(p => p.room >= 0).GroupBy(p => p.room).OrderByDescending(g => g.Count()).FirstOrDefault();
                    progress.Value = most?.Count() ?? 0;
                    detail.Value = most?.Key ?? -1;
                    held = progress.Value >= Living.Count() ? held + 0.25f : 0f;
                    if (most != null && most.Count() > 1) foreach (Crowd.Person p in most) took.Add(p.id);
                    solved = held >= 3f;
                    break;
            }
        }
        foreach (ulong id in living) GameRules.Instance.HabitsOf(id).helps.Add(took.Contains(id));
        kind.Value = Kind.None;
        pulled.Value = chosen.Value = 0;
        NoteClientRpc("");
        EndClientRpc(next, solved);
        Debug.Log($"[Tasks] {next} {(solved ? "solved" : "skipped")} after {Time.time - startedAt:F0}s");
        if (next != Kind.Code) yield break;
        // Without the keys nobody gets on, so it opens in any case. The rest is only for those who have solved it
        OpenSafe();
        if (!solved) yield break;
        ItemSpawner.Instance.SpawnAt(ItemType.Healing, safe.place.TransformPoint(new Vector3(-0.17f, -0.27f, 0.17f)));
        ItemSpawner.Instance.SpawnAt(ItemType.Battery, safe.place.TransformPoint(new Vector3(0.17f, -0.27f, 0.17f)));
    }

    private void ShareCode(List<ulong> living)
    {
        digits.Clear();
        told.Clear();
        int length = Mathf.Max(4, living.Count);
        code = string.Concat(Enumerable.Range(0, length).Select(_ => Random.Range(0, 10)));
        List<ulong> order = living.OrderBy(_ => Random.value).ToList();
        for (int i = 0; i < length; i++)
        {
            ulong id = order[i % order.Count];
            if (!digits.TryGetValue(id, out var own)) digits[id] = own = new List<(int, int)>();
            own.Add((i + 1, code[i] - '0'));
        }
        needed.Value = length;
        foreach (KeyValuePair<ulong, List<(int place, int digit)>> d in digits)
            if (d.Key < GameRules.FirstBotId)
                NoteClientRpc("only you know: " + string.Join(", ", d.Value.Select(x => $"digit {x.place} is {x.digit}")), new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { d.Key } } });
    }

    /// <summary>Server only, for bots.</summary>
    public List<(int place, int digit)> DigitsOf(ulong id) => digits.TryGetValue(id, out var own) ? own : new List<(int, int)>();
    public void EnterFor(ulong id)
    {
        took.Add(id);
        solved |= kind.Value == Kind.Code;
    }

    /// <summary>Server only: somebody has written something.</summary>
    public void Wrote(ChatLine line)
    {
        written[line.from] = (written.TryGetValue(line.from, out int count) ? count : 0) + 1;
        if (kind.Value == Kind.Question && line.text.Trim().Length > 1) took.Add(line.from);
        if (kind.Value == Kind.Code && DigitsOf(line.from).Any(d => line.text.Contains(d.digit.ToString())))
        {
            told.Add(line.from);
            took.Add(line.from);
            progress.Value = told.Sum(id => DigitsOf(id).Count);
        }
        if (kind.Value == Kind.Meeting && line.place >= 0 && !line.negative) meetRoom = line.place;
    }

    [ServerRpc(RequireOwnership = false)]
    private void PullServerRpc(int index, ServerRpcParams rpc = default) => Pull(index, rpc.Receive.SenderClientId);

    public void Pull(int index, ulong id)
    {
        if (!IsServer || kind.Value != Kind.Levers || index < 0 || index >= levers.Length) return;
        pulledUntil[index] = Time.time + leverSeconds;
        pulled.Value |= 1u << index;
        took.Add(id);
        LeverClientRpc(index);
    }

    [ServerRpc(RequireOwnership = false)]
    private void CodeServerRpc(string tried, ServerRpcParams rpc = default)
    {
        if (kind.Value != Kind.Code) return;
        took.Add(rpc.Receive.SenderClientId);
        if (tried == code) solved = true;
        else WrongClientRpc();
    }

    // --- Everywhere ---

    [ClientRpc]
    private void NoteClientRpc(string text, ClientRpcParams rpc = default)
    {
        note = text;
        if (text == "") Enter(false);
    }

    [ClientRpc]
    private void AnnounceClientRpc(Kind next, int question, int count) => RulesUI.Show(next switch
    {
        Kind.Question => "the house asks: " + Questions[question], Kind.Code => "your keys are in the safe. each of you knows a part of the code, put it together",
        Kind.Levers => $"{count} levers have to be down at the same time. split up and agree on a moment", _ => "agree on a room... all of you have to be in it"
    }, 8f);

    [ClientRpc]
    private void EndClientRpc(Kind which, bool good)
    {
        RulesUI.Show(good ? which switch { Kind.Question => "the house has listened...", Kind.Code => "the safe is open. everybody takes one key", Kind.Levers => "something has started to move...", _ => "now it knows that you belong together..." } : which == Kind.Code ? "the house loses its patience... the safe opens by itself" : "the house loses its patience...", 5f);
        if (good || which == Kind.Code) House.PlayEverywhere(doneSound, 0.5f);
    }

    [ClientRpc]
    private void LeverClientRpc(int index) => House.PlayAt(leverSound, levers[index].place.position, 1f, 22f);

    [ClientRpc]
    private void WrongClientRpc()
    {
        House.PlayAt(wrongSound, safe.place.position, 1f, 14f);
        if (entering) entered = "";
        if ((FPSController.LocalInstance.transform.position - safe.place.position).magnitude < 6f) RulesUI.Show("wrong code", 2.5f);
    }

    private void Enter(bool on)
    {
        if (entering == on) return;
        entering = on;
        entered = "";
        if (FPSController.LocalInstance != null && !PauseMenuUI.IsOpen) FPSController.LocalInstance.SetMenuOpen(on);
    }

    void Update()
    {
        for (int i = 0; i < levers.Length; i++)
        {
            bool active = IsSpawned && kind.Value == Kind.Levers && (chosen.Value & (1u << i)) != 0, down = active && IsPulled(i);
            Light(levers[i], active, down);
            if (levers[i].handle != null) levers[i].handle.localRotation = Quaternion.RotateTowards(levers[i].handle.localRotation, Quaternion.Euler(down ? 130f : 30f, 0f, 0f), Time.deltaTime * 420f);
        }
        if (safe != null && safe.lamp != null) Light(safe, IsSpawned && (kind.Value == Kind.Code || safeOpen.Value), IsSpawned && safeOpen.Value);
        if (KeysInSafe && safe.handle != null)
        {
            bool open = IsSpawned && safeOpen.Value;
            safe.handle.localRotation = Quaternion.RotateTowards(safe.handle.localRotation, Quaternion.Euler(0f, open ? -118f : 0f, 0f), Time.deltaTime * (open ? 90f : 1000f));
            if (safeLight != null) safeLight.enabled = open;
        }

        if (!entering) return;
        foreach (char c in Input.inputString)
        {
            if (char.IsDigit(c) && entered.Length < needed.Value) entered += c;
            else if (c == '\b' && entered.Length > 0) entered = entered.Substring(0, entered.Length - 1);
        }
        bool close = Input.GetKeyDown(KeyCode.Escape) || !GameRules.LocalIsFree || kind.Value != Kind.Code;
        if (Input.GetKeyDown(KeyCode.Escape)) escapeFrame = Time.frameCount;
        if (entered.Length == needed.Value && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
        {
            CodeServerRpc(entered);
            close = true;
        }
        if (close) Enter(false);
    }

    private static void Light(Station s, bool active, bool down)
    {
        Color color = !active ? Color.black : down ? new Color(0.1f, 1.6f, 0.3f) : new Color(1.7f, 0.75f, 0.08f) * (0.55f + 0.45f * Mathf.Sin(Time.time * 5f));
        s.lamp.material.SetColor(Emission, color);
    }

    /// <summary>For the goal in the corner: what to do, and the details under it.</summary>
    public bool Describe(out string title, out string text)
    {
        title = text = "";
        switch (kind.Value)
        {
            case Kind.Question:
                title = "answer the house in the chat";
                text = $"{Questions[Mathf.Clamp(detail.Value, 0, Questions.Length - 1)]}\n{progress.Value}/{needed.Value} have answered";
                return true;
            case Kind.Code:
                title = $"open the safe in the {House.RoomName(safe.room)}, your keys are in it";
                text = $"{note}\ntell the others, {progress.Value}/{needed.Value} digits are known";
                return true;
            case Kind.Levers:
                title = "pull all levers at the same moment";
                text = string.Join("\n", ChosenLevers.Select(i => $"{(IsPulled(i) ? "[down]" : "[  ]")}  {House.RoomName(levers[i].room)}"));
                return true;
            case Kind.Meeting:
                title = "agree on a room and meet there";
                text = progress.Value > 1 && detail.Value >= 0 ? $"{progress.Value}/{needed.Value} are in the {House.RoomName(detail.Value)}" : "everybody is somewhere else";
                return true;
        }
        return false;
    }

    void OnGUI()
    {
        if (!entering) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { font = font, alignment = TextAnchor.MiddleCenter };
        float scale = Screen.height / 1024f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float middle = Screen.width / scale * 0.5f;
        Fill(new Rect(middle - 260f, 380f, 520f, 230f), new Color(0.02f, 0.02f, 0.03f, 0.9f));
        Text(new Rect(middle - 250f, 395f, 500f, 40f), "enter the code", 26, Color.white);
        float width = Mathf.Min(58f, 480f / needed.Value), left = middle - width * needed.Value * 0.5f;
        for (int i = 0; i < needed.Value; i++)
        {
            Fill(new Rect(left + i * width + 3f, 450f, width - 6f, 66f), new Color(1f, 1f, 1f, i == entered.Length ? 0.2f : 0.08f));
            if (i < entered.Length) Text(new Rect(left + i * width, 450f, width, 66f), entered[i].ToString(), 40, Color.white);
        }
        Text(new Rect(middle - 250f, 528f, 500f, 30f), note, 19, new Color(0.93f, 0.6f, 0.16f));
        Text(new Rect(middle - 250f, 564f, 500f, 30f), "[enter] open   [esc] back", 18, new Color(1f, 1f, 1f, 0.6f));
    }

    private void Text(Rect rect, string text, int size, Color color)
    {
        style.fontSize = size;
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
