using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The parts of the house that belong to the rules: portraits and lamps at the chamber doors, elevators, the exit.
/// Only shows on each computer what GameRules says and passes on what the player does with it.
/// </summary>
public class House : MonoBehaviour
{
    public static House Instance { get; private set; }

    public const int Chambers = 8;

    [Tooltip("Portraits in the old style, same order as the characters in the lobby.")]
    [SerializeField] private Texture2D[] oldPortraits = new Texture2D[0];
    [SerializeField] private Material portraitMaterial;
    [SerializeField] private Material stampMaterial;

    [Header("Sound")]
    [SerializeField] private AudioClip[] noises = new AudioClip[0];
    [SerializeField] private AudioClip trapSound;
    [SerializeField] private AudioClip stampSound;
    [SerializeField] private AudioClip lockSound;
    [SerializeField] private AudioClip elevatorSound;
    [SerializeField] private AudioClip elevatorDoorSound;
    [SerializeField] private AudioClip[] corpseSounds = new AudioClip[0];

    private class Chamber
    {
        public Renderer portrait, led;
        public Material empty;
        public Transform cabin;
        public readonly List<(Transform t, Vector3 closed, Vector3 open)> upper = new List<(Transform, Vector3, Vector3)>(), lower = new List<(Transform, Vector3, Vector3)>();
        public Vector3 cabinTop, portraitFront, doorFront, toCorridor;
        public Pose chair;
        public float upperOpen, lowerOpen, blinkUntil;
        public int shownCharacter = -1, elevator, stamps;
        public readonly List<GameObject> marks = new List<GameObject>();
    }

    private readonly Chamber[] chambers = new Chamber[Chambers];
    private Transform[] exitLeaves;
    private Quaternion[] exitClosed;
    private float exitProgress, inCabinSince = -1f;
    private int greenBefore = -1;

    private static readonly Vector3 Origin = new Vector3(21.99f, 0.07f, 4.7f);
    private const float ElevatorDepth = 5f;

    /// <summary>From the metres of the Blender file.</summary>
    private static Vector3 Place(float x, float y, float z) => Origin + new Vector3(-x, z, -y);

    public static Vector3 Goal => Place(2f, -2f, 0.02f);
    public Vector3 HallMiddle => Place(18f, -9f, -5f);
    public static bool IsInHall(Vector3 player) => player.y < -3.2f;

    public static bool IsAtGoal(Vector3 player)
    {
        Vector3 way = player - Goal;
        return way.y > -0.5f && new Vector2(way.x, way.z).magnitude < 3f;
    }

    public Vector3 PortraitFront(int chamber) => chambers[chamber].portraitFront;
    /// <summary>On the floor under the chair, looking at the screens.</summary>
    public Pose Chair(int chamber) => chambers[chamber].chair;
    public Vector3 DoorFront(int chamber) => chambers[chamber].doorFront;
    public Vector3 CabinFloor(int chamber, bool below) => chambers[chamber].cabinTop + (below ? Vector3.down * ElevatorDepth : Vector3.zero);

    private static readonly string[] German = { "Heizraum", "Generator", "Weinkeller", "Kellerflur", "Leichenhalle", "Kontrollraum", "Lager", "Salon", "Bibliothek", "Arbeitszimmer", "Foyer", "Halle", "Hinterflur", "Wintergarten", "Speisesaal", "Kueche", "Vorratskammer", "Kinderzimmer", "Schlafzimmer", "Atelier", "Bad", "Ankleide", "Galerie", "Gaestezimmer", "Hinterflur OG", "Puppenzimmer", "Kapelle", "Serverraum" };
    private static readonly string[] English = { "boiler room", "generator room", "wine cellar", "basement hall", "morgue", "control room", "storage", "salon", "library", "study", "foyer", "great hall", "back hall", "conservatory", "dining room", "kitchen", "pantry", "nursery", "bedroom", "art studio", "bathroom", "closet", "gallery", "guest room", "upper back hall", "doll room", "chapel", "server room" };

    /// <summary>Name of a room of the ItemSpawner as the players read it.</summary>
    public static string RoomName(int room)
    {
        string name = ItemSpawner.Instance.roomNames[room];
        int i = System.Array.IndexOf(German, name);
        return i >= 0 ? English[i] : name.ToLowerInvariant();
    }

    // --- Set up ---

    void Awake()
    {
        Instance = this;
        var parts = new Dictionary<string, Transform>();
        foreach (Transform t in GameObject.Find("Game_area1").GetComponentsInChildren<Transform>(true)) parts[t.name] = t;

        for (int i = 0; i < Chambers; i++)
        {
            string n = $"{i + 1:00}";
            var c = chambers[i] = new Chamber();
            c.portrait = parts[$"Kammer_{n}_Portraet"].GetComponent<Renderer>();
            c.empty = c.portrait.sharedMaterial;
            c.led = parts[$"Kammer_{n}_LED"].GetComponent<Renderer>();
            c.cabin = parts[$"Aufzug_{n}"];
            c.cabinTop = parts[$"Aufzug_{n}_Halt_oben"].position;
            Vector3 middle = c.portrait.bounds.center;
            c.toCorridor = new Vector3(Mathf.Sign(Place(20f, 0f, 0f).x - middle.x), 0f, 0f);
            c.portraitFront = new Vector3(middle.x, Origin.y, middle.z) + c.toCorridor * 0.9f;
            Vector3 door = parts[$"Kammer_{n}_Tuer"].GetComponent<Renderer>().bounds.center;
            c.doorFront = new Vector3(door.x, Origin.y, door.z) + c.toCorridor * 0.9f;

            foreach ((string floor, var list) in new[] { ("oben", c.upper), ("unten", c.lower) })
            {
                Transform left = parts[$"Aufzug_{n}_Tuer_{floor}_L"], right = parts[$"Aufzug_{n}_Tuer_{floor}_R"];
                Vector3 apart = (left.GetComponent<Renderer>().bounds.center - right.GetComponent<Renderer>().bounds.center).normalized * 0.62f;
                list.Add((left, left.position, left.position + apart));
                list.Add((right, right.position, right.position - apart));
            }

            AddFixture(Fixture.Kind.Portrait, i, middle, new Vector3(0.5f, 0.8f, 0.6f));
            Vector3 key = parts[$"Aufzug_{n}_Schluesselschalter"].GetComponent<Renderer>().bounds.center;
            AddFixture(Fixture.Kind.ElevatorSwitch, i, key, Vector3.one * 0.5f);
            Vector3 screens = parts[$"Kammer_{n}_Bildschirme"].GetComponent<Renderer>().bounds.center, seat = parts[$"Kammer_{n}_Stuhl"].GetComponent<Renderer>().bounds.center;
            AddFixture(Fixture.Kind.Screens, i, screens, Vector3.one * 0.6f);
            Vector3 ahead = new Vector3(screens.x - seat.x, 0f, screens.z - seat.z);
            c.chair = new Pose(new Vector3(seat.x, Origin.y, seat.z) + ahead.normalized * 0.04f, Quaternion.LookRotation(ahead));
        }

        foreach (Animator dead in GetComponentsInChildren<Animator>()) dead.gameObject.AddComponent<Corpse>();

        exitLeaves = new[] { parts["Ausgangstuer_L"], parts["Ausgangstuer_R"] };
        exitClosed = new[] { exitLeaves[0].rotation, exitLeaves[1].rotation };
    }

    private void AddFixture(Fixture.Kind kind, int chamber, Vector3 position, Vector3 size)
    {
        var go = new GameObject($"{kind} {chamber + 1}");
        go.transform.SetParent(transform);
        go.transform.position = position;
        BoxCollider area = go.AddComponent<BoxCollider>();
        area.isTrigger = true;
        area.size = size;
        Fixture fixture = go.AddComponent<Fixture>();
        fixture.kind = kind;
        fixture.chamber = chamber;
    }

    /// <summary>Something in or at a chamber that can be used with the interact key.</summary>
    public class Fixture : MonoBehaviour, IInteractable
    {
        public enum Kind { Portrait, ElevatorSwitch, Screens }
        public Kind kind;
        public int chamber;

        public Vector3 GetIndicatorWorldPosition() => transform.position;

        public bool CanInteract(GameObject interactor)
        {
            GameRules rules = GameRules.Instance;
            if (rules == null || !rules.TryGetLocal(out GameRules.Seat me) || !me.alive) return false;
            switch (kind)
            {
                case Kind.Portrait:
                    // From the corridor only, not through the wall
                    return rules.CurrentPhase == GameRules.Phase.Hunt && me.role == GameRules.Role.Active && me.chamber != chamber && rules.VoteOpensIn <= 0f &&
                           rules.TryGetChamber(chamber, out GameRules.Seat suspect) && suspect.LooksActive &&
                           Vector3.Dot(interactor.transform.position - transform.position, Instance.chambers[chamber].toCorridor) > 0f;
                case Kind.ElevatorSwitch:
                    return rules.CurrentPhase == GameRules.Phase.Escape && me.chamber == chamber && rules.Elevator(chamber) == 0;
                default:
                    return rules.CurrentPhase == GameRules.Phase.Hunt && me.role == GameRules.Role.Hacked && me.chamber == chamber;
            }
        }

        public void Interact(GameObject interactor)
        {
            if (!CanInteract(interactor)) return;
            switch (kind)
            {
                case Kind.Portrait:
                    GameRules.Instance.StampServerRpc(chamber);
                    break;
                case Kind.ElevatorSwitch:
                    if (InventoryManager.LocalInstance.TryConsume(ItemType.Key)) GameRules.Instance.OpenElevatorServerRpc();
                    else RulesUI.Show("you need your key... it must be somewhere in the house", 4f);
                    break;
                default:
                    RulesUI.Watch(true);
                    break;
            }
        }
    }

    /// <summary>Lies on a table in the morgue. Whoever comes too close is in for a surprise, only on the own computer.</summary>
    private class Corpse : MonoBehaviour
    {
        private const float Reach = 1.7f, Up = 0.13f, Hold = 1.3f, Down = 1.9f;
        private Animator body;
        private Transform spine, chest, head;
        private readonly Transform[] arms = new Transform[4];
        private float since = float.MaxValue, ready;

        void Start()
        {
            body = GetComponent<Animator>();
            body.SetFloat("Speed", 0f); // no breathing
            body.Play("Idle", 0, 0.06f);
            spine = body.GetBoneTransform(HumanBodyBones.Spine);
            chest = body.GetBoneTransform(HumanBodyBones.Chest);
            head = body.GetBoneTransform(HumanBodyBones.Head);
            arms[0] = body.GetBoneTransform(HumanBodyBones.RightUpperArm);
            arms[1] = body.GetBoneTransform(HumanBodyBones.RightLowerArm);
            arms[2] = body.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            arms[3] = body.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            foreach (SkinnedMeshRenderer skin in GetComponentsInChildren<SkinnedMeshRenderer>()) skin.updateWhenOffscreen = true;
        }

        void LateUpdate()
        {
            FPSController player = FPSController.LocalInstance;
            if (player == null) return;
            since += Time.deltaTime;
            Vector3 way = player.transform.position - head.position;
            if (since > Up + Hold + Down && Time.time > ready && GameRules.LocalIsFree && Mathf.Abs(way.y) < 1.5f && new Vector2(way.x, way.z).magnitude < Reach)
            {
                since = 0f;
                ready = Time.time + Random.Range(50f, 120f);
                foreach (AudioClip clip in Instance.corpseSounds) PlayAt(clip, head.position);
            }
            if (since > Up + Hold + Down) return;

            float amount = since < Up ? since / Up : since < Up + Hold ? 1f : Mathf.SmoothStep(1f, 0f, (since - Up - Hold) / Down);
            float shiver = (Mathf.PerlinNoise(Time.time * 22f, 0f) - 0.5f) * 14f * amount;
            spine.rotation = Quaternion.AngleAxis(50f * amount + shiver, transform.right) * spine.rotation;
            chest.rotation = Quaternion.AngleAxis(25f * amount, transform.right) * chest.rotation;
            Vector3 eyes = player.transform.position + Vector3.up * 0.6f;
            head.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(head.forward, eyes - head.position), amount * 0.9f) * head.rotation;
            // Both arms reach for the player
            for (int i = 0; i < 4; i += 2)
            {
                Vector3 goal = eyes + Vector3.down * 0.3f;
                arms[i].rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(arms[i + 1].position - arms[i].position, goal - arms[i].position), amount * 0.85f) * arms[i].rotation;
                Transform hand = arms[i + 1].GetChild(0);
                arms[i + 1].rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(hand.position - arms[i + 1].position, goal - arms[i + 1].position), amount * 0.8f) * arms[i + 1].rotation;
            }
        }
    }

    // --- Every frame ---

    void Update()
    {
        GameRules rules = GameRules.Instance;
        if (rules == null || !rules.IsSpawned) return;

        for (int i = 0; i < Chambers; i++)
        {
            UpdateDoorSide(rules, i, chambers[i]);
            UpdateElevator(rules, i, chambers[i]);
        }
        if (rules.ChosenChamber != greenBefore)
        {
            greenBefore = rules.ChosenChamber;
            if (greenBefore >= 0) PlayAt(lockSound, chambers[greenBefore].doorFront + Vector3.up * 1.5f);
        }

        exitProgress = Mathf.MoveTowards(exitProgress, rules.ExitOpen ? 1f : 0f, Time.deltaTime / 2.5f);
        float angle = 95f * Mathf.SmoothStep(0f, 1f, exitProgress);
        exitLeaves[0].rotation = Quaternion.AngleAxis(-angle, Vector3.up) * exitClosed[0];
        exitLeaves[1].rotation = Quaternion.AngleAxis(angle, Vector3.up) * exitClosed[1];

        RideIfInside(rules);
    }

    private void UpdateDoorSide(GameRules rules, int index, Chamber c)
    {
        bool used = rules.TryGetChamber(index, out GameRules.Seat seat);
        int character = used && LobbyManager.Instance.TryGet(seat.id, out LobbyManager.Player player) ? player.character : -1;
        if (character != c.shownCharacter)
        {
            c.shownCharacter = character;
            c.portrait.sharedMaterial = character < 0 || character >= oldPortraits.Length ? c.empty : new Material(portraitMaterial) { mainTexture = oldPortraits[character] };
        }
        // The portrait tells what became of the player. The hacked one looks like everybody else
        if (character >= 0)
            c.portrait.sharedMaterial.color = Time.time < c.blinkUntil && Mathf.Repeat(Time.time, 0.3f) < 0.15f ? new Color(1f, 0.15f, 0.1f) : seat.LooksActive || rules.CurrentPhase == GameRules.Phase.Escape ? Color.white : seat.role == GameRules.Role.Hologram ? new Color(0.35f, 0.6f, 1f) : new Color(0.3f, 0.3f, 0.3f);

        bool green = rules.ChosenChamber == index || (rules.CurrentPhase == GameRules.Phase.Escape && used);
        bool lit = Time.time > c.blinkUntil || Mathf.Repeat(Time.time, 0.3f) < 0.15f;
        Color color = !lit ? Color.black : green ? new Color(0.1f, 1f, 0.25f) : new Color(1f, 0.05f, 0.03f);
        c.led.material.SetColor("emissiveFactor", color * 5f);
        c.led.material.SetColor("baseColorFactor", color);

        int stamps = rules.CurrentPhase == GameRules.Phase.Hunt ? rules.Stamps(index) : 0;
        if (stamps == c.stamps) return;
        if (stamps > c.stamps) PlayAt(stampSound, c.portrait.bounds.center);
        c.stamps = stamps;
        foreach (GameObject mark in c.marks) Destroy(mark);
        c.marks.Clear();
        for (int s = 0; s < stamps; s++)
        {
            GameObject mark = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(mark.GetComponent<Collider>());
            mark.GetComponent<Renderer>().sharedMaterial = stampMaterial;
            mark.transform.SetParent(transform);
            Vector3 side = Vector3.Cross(Vector3.up, c.toCorridor);
            mark.transform.position = c.portrait.bounds.center + c.toCorridor * (0.012f + s * 0.002f) + side * ((s % 3 - 1) * 0.13f) + Vector3.up * (0.16f - s / 3 * 0.16f);
            mark.transform.rotation = Quaternion.LookRotation(-c.toCorridor) * Quaternion.Euler(0f, 0f, Mathf.Repeat(s * 53f + index * 31f, 50f) - 25f);
            mark.transform.localScale = Vector3.one * 0.17f;
            c.marks.Add(mark);
        }
    }

    private void UpdateElevator(GameRules rules, int index, Chamber c)
    {
        int state = rules.Elevator(index);
        if (state != c.elevator)
        {
            if (state == 1 || state == 3) PlayAt(elevatorDoorSound, CabinFloor(index, state == 3) + Vector3.up * 1.5f);
            if (state == 2) PlayAt(elevatorSound, c.cabinTop + Vector3.up * 1.5f);
            // The ride itself is only sound: in the closed cabin nobody can see that it jumps down at the end
            if (state == 3 && c.elevator == 2 && IsInCabin(c, FPSController.LocalInstance, c.cabinTop))
                FPSController.LocalInstance.Teleport(FPSController.LocalInstance.transform.position + Vector3.down * ElevatorDepth, FPSController.LocalInstance.transform.rotation);
            c.elevator = state;
            c.cabin.position = CabinFloor(index, state == 3);
        }
        Slide(c.upper, ref c.upperOpen, state == 1);
        Slide(c.lower, ref c.lowerOpen, state == 3);
    }

    private static void Slide(List<(Transform t, Vector3 closed, Vector3 open)> leaves, ref float progress, bool open)
    {
        float goal = open ? 1f : 0f;
        if (Mathf.Approximately(progress, goal)) return;
        progress = Mathf.MoveTowards(progress, goal, Time.deltaTime / 1.1f);
        foreach ((Transform t, Vector3 closed, Vector3 wide) in leaves) t.position = Vector3.Lerp(closed, wide, Mathf.SmoothStep(0f, 1f, progress));
    }

    private static bool IsInCabin(Chamber c, FPSController player, Vector3 floor)
    {
        if (player == null) return false;
        Vector3 way = player.transform.position + Vector3.down - floor;
        return Mathf.Abs(way.y) < 1f && Mathf.Abs(way.x) < 0.95f && Mathf.Abs(way.z) < 0.95f;
    }

    /// <summary>Standing in the open cabin for a moment starts the ride.</summary>
    private void RideIfInside(GameRules rules)
    {
        if (!rules.TryGetLocal(out GameRules.Seat me) || rules.Elevator(me.chamber) != 1 || chambers[me.chamber].upperOpen < 1f ||
            !IsInCabin(chambers[me.chamber], FPSController.LocalInstance, chambers[me.chamber].cabinTop))
        {
            inCabinSince = -1f;
            return;
        }
        if (inCabinSince < 0f) inCabinSince = Time.time;
        if (Time.time - inCabinSince < 0.8f) return;
        inCabinSince = float.MaxValue;
        rules.RideServerRpc();
    }

    // --- Effects of the prisoners ---

    public void Blink(int chamber) => chambers[chamber].blinkUntil = Time.time + 12f;

    public void PlayEffect(GameRules.Trick trick, int seed, Vector3 place)
    {
        if (trick == GameRules.Trick.Lights) StartCoroutine(HausLichter.Instance.Stoere(place, 7f, 5f));
        else if (trick == GameRules.Trick.Trap) PlayAt(trapSound, place);
        else if (noises.Length > 0) PlayAt(noises[seed % noises.Length], place + Vector3.up);
    }

    public static void PlayAt(AudioClip clip, Vector3 position, float volume = 1f)
    {
        if (clip == null) return;
        var go = new GameObject("Sound");
        go.transform.position = position;
        AudioSource source = go.AddComponent<AudioSource>();
        source.clip = clip;
        source.volume = volume;
        source.spatialBlend = 1f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1.5f;
        source.maxDistance = 18f;
        source.dopplerLevel = 0f;
        source.Play();
        Destroy(go, clip.length + 0.2f);
    }
}
