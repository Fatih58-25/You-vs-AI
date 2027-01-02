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
    [Tooltip("The AI makes a noise: heard in the whole house.")]
    [SerializeField] private AudioClip[] creepySounds = new AudioClip[0];
    [Tooltip("A hologram shows itself and screams.")]
    [SerializeField] private AudioClip[] ghostSounds = new AudioClip[0];
    [SerializeField] private AudioClip stampSound;
    [SerializeField] private AudioClip lockSound;
    [SerializeField] private AudioClip elevatorSound;
    [SerializeField] private AudioClip elevatorDoorSound;
    [SerializeField] private AudioClip[] corpseSounds = new AudioClip[0];

    [Header("Gas in the chambers of the prisoners")]
    [SerializeField] private Material gasMaterial;
    [SerializeField] private AudioClip gasSound;

    private class Chamber
    {
        public Renderer portrait, led;
        public Material empty;
        public Transform cabin;
        public readonly List<(Transform t, Vector3 closed, Vector3 open)> upper = new List<(Transform, Vector3, Vector3)>(), lower = new List<(Transform, Vector3, Vector3)>();
        public Vector3 cabinTop, portraitFront, doorFront, toCorridor;
        public Pose chair;
        public float upperOpen, lowerOpen;
        public Vector3 canister;
        public ParticleSystem gas;
        public AudioSource hiss;
        public float nextCough;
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

    public static Vector3 Goal => Place(3.3f, -24f, 0.02f);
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

    /// <summary>Position in the list of all known rooms, -1 for a new one.</summary>
    public static int RoomNumber(int room) => System.Array.IndexOf(German, ItemSpawner.Instance.roomNames[room]);

    // --- Cameras: one in every room, and one in the start hallway, which is no room for items ---

    public static int Hallway => ItemSpawner.Instance.roomNames.Length;
    public static int Cameras => Hallway + 1;
    private static Vector2 hallwayEnds; // from the foyer to the last chamber
    private const float HallwayMiddle = 1.99f;

    public static bool InHallway(Vector3 feet) => Mathf.Abs(feet.y - Origin.y) < 1.3f && Mathf.Abs(feet.x - HallwayMiddle) < 2f && feet.z > hallwayEnds.x && feet.z < hallwayEnds.y;

    /// <summary>Whose camera sees somebody here, -1 for none.</summary>
    public static int CameraAt(Vector3 feet) => InHallway(feet) ? Hallway : ItemSpawner.Instance.RoomAt(feet);

    public static Vector3 CameraMiddle(int index) => index == Hallway ? new Vector3(HallwayMiddle, Origin.y, (hallwayEnds.x + hallwayEnds.y) * 0.5f) : ItemSpawner.Instance.RoomCenter(index);

    /// <summary>Under the ceiling at the far end, looking along the hallway to the foyer.</summary>
    public static (Vector3 position, Quaternion rotation, float far) HallwayView
    {
        get
        {
            Vector3 from = new Vector3(HallwayMiddle, Origin.y + 2.3f, hallwayEnds.y - 2f);
            if (Physics.Raycast(from, Vector3.forward, out RaycastHit wall, 6f, ~0, QueryTriggerInteraction.Ignore)) from.z = wall.point.z - 0.25f;
            return (from, Quaternion.LookRotation(new Vector3(0f, -1.9f, -9f)), hallwayEnds.y - hallwayEnds.x + 8f);
        }
    }

    /// <summary>Name of a room of the ItemSpawner as the players read it.</summary>
    public static string RoomName(int room)
    {
        if (room == Hallway) return "start hallway";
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
            c.canister = parts[$"Kammer_{n}_Gaskanister"].GetComponent<Renderer>().bounds.center;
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

        hallwayEnds = new Vector2(float.MaxValue, float.MinValue);
        foreach (Chamber c in chambers)
        {
            hallwayEnds.x = Mathf.Min(hallwayEnds.x, c.portraitFront.z - 2.2f, c.doorFront.z - 2.2f);
            hallwayEnds.y = Mathf.Max(hallwayEnds.y, c.portraitFront.z + 2.5f, c.doorFront.z + 2.5f);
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
                    return (rules.CurrentPhase == GameRules.Phase.Escape || rules.CurrentPhase == GameRules.Phase.Keys) && me.chamber == chamber && rules.Elevator(chamber) == 0;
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
                    if (GameRules.Instance.CurrentPhase == GameRules.Phase.Keys) RulesUI.Show("locked. you need your key", 4f);
                    else if (InventoryManager.LocalInstance.TryConsume(ItemType.Key)) GameRules.Instance.OpenElevatorServerRpc();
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
            UpdateGas(rules, i, chambers[i]);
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
        if (rules.CurrentPhase == GameRules.Phase.None && corpses.Count > 0) ClearCorpses();
    }

    // --- Gas ---

    /// <summary>The canister lets out more and more of it, in the end it fills the chamber up to the ceiling.</summary>
    private void UpdateGas(GameRules rules, int index, Chamber c)
    {
        bool leaks = rules.CurrentPhase == GameRules.Phase.Hunt && rules.TryGetChamber(index, out GameRules.Seat seat) && seat.IsPrisoner;
        Camera eyes = Camera.main;
        leaks &= eyes != null && (eyes.transform.position - c.canister).sqrMagnitude < 14f * 14f && gasMaterial != null;
        if (!leaks)
        {
            if (c.gas != null && c.gas.gameObject.activeSelf) c.gas.gameObject.SetActive(false);
            return;
        }
        if (c.gas == null) CreateGas(c, rules.ChamberSpawn(index));
        if (!c.gas.gameObject.activeSelf)
        {
            c.gas.gameObject.SetActive(true);
            c.gas.Simulate(6f, true, true);
            c.gas.Play();
        }
        rules.TryGetChamber(index, out seat);
        float amount = Mathf.Clamp01(seat.gas / 100f), height = Mathf.Lerp(0.5f, 2.3f, amount);
        var main = c.gas.main;
        main.startColor = new Color(0.55f, 0.62f, 0.4f, Mathf.Lerp(0.06f, 0.34f, amount));
        var emission = c.gas.emission;
        emission.rateOverTime = Mathf.Lerp(5f, 26f, amount);
        var shape = c.gas.shape;
        shape.scale = new Vector3(3.4f, height, 3f);
        shape.position = Vector3.up * (height * 0.5f);
        c.hiss.volume = seat.alive ? 0.12f + amount * 0.45f : 0.05f;

        if (!seat.alive || amount < 0.45f || Time.time < c.nextCough) return;
        if (c.nextCough > 0f && LobbyManager.Instance.TryGet(seat.id, out LobbyManager.Player player) && player.character >= 0)
        {
            AudioClip[] voices = LobbyManager.Instance.characters[player.character].voices;
            if (voices.Length > 4) PlayAt(voices[4], c.chair.position + Vector3.up, 0.35f + amount * 0.4f);
        }
        c.nextCough = Time.time + Random.Range(5f, 9f) / amount;
    }

    private void CreateGas(Chamber c, Vector3 middle)
    {
        var go = new GameObject("Gas");
        go.transform.SetParent(transform);
        go.transform.position = new Vector3(middle.x, Origin.y, middle.z);
        c.gas = go.AddComponent<ParticleSystem>();
        c.gas.Stop();
        var main = c.gas.main;
        main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 8f);
        main.startSpeed = 0.05f;
        main.startSize = new ParticleSystem.MinMaxCurve(1.3f, 2.4f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.maxParticles = 220;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var shape = c.gas.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        var turn = c.gas.rotationOverLifetime;
        turn.enabled = true;
        turn.z = new ParticleSystem.MinMaxCurve(-0.2f, 0.2f);
        var noise = c.gas.noise;
        noise.enabled = true;
        noise.strength = 0.12f;
        noise.frequency = 0.4f;
        var fade = c.gas.colorOverLifetime;
        fade.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
        fade.color = gradient;
        go.GetComponent<ParticleSystemRenderer>().sharedMaterial = gasMaterial;

        c.hiss = new GameObject("Hiss").AddComponent<AudioSource>();
        c.hiss.transform.SetParent(go.transform);
        c.hiss.transform.position = c.canister;
        c.hiss.clip = gasSound;
        c.hiss.loop = true;
        c.hiss.spatialBlend = 1f;
        c.hiss.rolloffMode = AudioRolloffMode.Linear;
        c.hiss.minDistance = 1f;
        c.hiss.maxDistance = 7f;
        c.hiss.dopplerLevel = 0f;
        c.hiss.Play();
    }

    // --- Bodies of the players who died in the house ---

    private readonly List<GameObject> corpses = new List<GameObject>();

    public void AddCorpse(ulong id, Vector3 floor, float yaw)
    {
        if (!LobbyManager.Instance.TryGet(id, out LobbyManager.Player player) || player.character < 0) return;
        GameObject body = Instantiate(LobbyManager.Instance.characters[player.character].model, floor, Quaternion.Euler(0f, yaw, 0f));
        Animator animator = body.GetComponent<Animator>();
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.Play("Die", 0, 1f);
        corpses.Add(body);
    }

    public void ClearCorpses()
    {
        foreach (GameObject body in corpses) Destroy(body);
        corpses.Clear();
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
            c.portrait.sharedMaterial.color = seat.LooksActive || rules.CurrentPhase == GameRules.Phase.Escape ? Color.white : seat.role == GameRules.Role.Hologram ? new Color(0.35f, 0.6f, 1f) : new Color(0.3f, 0.3f, 0.3f);

        bool green = rules.ChosenChamber == index || (rules.CurrentPhase == GameRules.Phase.Escape && used);
        Color color = green ? new Color(0.1f, 1f, 0.25f) : new Color(1f, 0.05f, 0.03f);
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

    public void PlayEffect(GameRules.Trick trick, int seed, Vector3 place)
    {
        if (trick == GameRules.Trick.Lights) HausLichter.Instance.Stoere(6f);
        else if (seed < 0 && ghostSounds.Length > 0) PlayAt(ghostSounds[Random.Range(0, ghostSounds.Length)], place, 1f, 24f);
        else if (seed >= 0 && creepySounds.Length > 0) PlayEverywhere(creepySounds[seed % creepySounds.Length], 1f);
    }

    /// <summary>Equally loud in the whole house.</summary>
    public static void PlayEverywhere(AudioClip clip, float volume) => Play(clip, Vector3.zero, volume, 0f);
    public static void PlayAt(AudioClip clip, Vector3 position, float volume = 1f, float distance = 18f) => Play(clip, position, volume, distance);

    private static void Play(AudioClip clip, Vector3 position, float volume, float distance)
    {
        if (clip == null) return;
        var go = new GameObject("Sound");
        go.transform.position = position;
        AudioSource source = go.AddComponent<AudioSource>();
        source.clip = clip;
        source.volume = volume;
        source.spatialBlend = distance > 0f ? 1f : 0f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1.5f;
        source.maxDistance = Mathf.Max(2f, distance);
        source.dopplerLevel = 0f;
        source.Play();
        Destroy(go, clip.length + 0.2f);
    }
}
