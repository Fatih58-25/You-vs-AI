using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Until it gets dark, every monster stands in its cage in the basement. Then they break out and turn up all over the house:
/// standing somewhere, running at a player or outside a window, and then vanish into thin air. Who gets caught loses health and sometimes the key. Crouching without light hides you.
/// The server decides when and where, every client plays it. Lives on the MatchManager object.
/// </summary>
public class MonsterSpawner : NetworkBehaviour
{
    [Serializable]
    public class Monster
    {
        public GameObject prefab;
        [Tooltip("Played now and then while it just stands there.")]
        public AudioClip[] idleSounds = new AudioClip[0];
        [Tooltip("Played when it starts running.")]
        public AudioClip[] runSounds = new AudioClip[0];
    }

    private enum Kind : byte { Stand, Run, Window }

    public static MonsterSpawner Instance { get; private set; }

    [Tooltip("One per cage, in the same order.")]
    [SerializeField] private Monster[] monsters = new Monster[0];

    [Header("Places (measured by the build tool)")]
    [SerializeField] private Vector3[] cages = new Vector3[0];
    [Tooltip("Middle of every window at floor height.")]
    [SerializeField] private Vector3[] windows = new Vector3[0];
    [Tooltip("Direction from the window into the room.")]
    [SerializeField] private Vector3[] windowInward = new Vector3[0];

    [Header("After The Power Cut (seconds)")]
    [SerializeField] private float minPause = 20f;
    [SerializeField] private float maxPause = 50f;
    [Tooltip("Chance for a window, if there is one close to the player.")]
    [SerializeField] [Range(0f, 1f)] private float windowChance = 0.45f;
    [Tooltip("Otherwise: chance that it runs instead of just standing there.")]
    [SerializeField] [Range(0f, 1f)] private float runChance = 0.5f;

    [Header("Distance (metres)")]
    [SerializeField] private float minDistance = 4.5f;
    [SerializeField] private float maxDistance = 13f;

    [Header("Behaviour")]
    [SerializeField] private float standSeconds = 7f;
    [Tooltip("A standing monster vanishes as soon as the player gets this close.")]
    [SerializeField] private float vanishDistance = 3f;
    [SerializeField] private float runSpeed = 5.5f;
    [Tooltip("Speed at which the steps of the running animation fit the floor.")]
    [SerializeField] private float runPace = 4.42f;
    [SerializeField] private float dissolveSeconds = 0.7f;

    [Header("Sound")]
    [SerializeField] [Range(0f, 1f)] private float volume = 0.9f;
    [SerializeField] private float hearingDistance = 16f;
    [SerializeField] private AudioClip appearSound;
    [SerializeField] private AudioClip vanishSound;
    [SerializeField] private AudioClip[] windowSounds = new AudioClip[0];
    [SerializeField] private AudioClip[] cageSounds = new AudioClip[0];

    private static readonly int Dissolve = Shader.PropertyToID("_Dissolve");
    private float nextTime = -1f;
    private readonly List<Coroutine> caged = new List<Coroutine>();

    void Awake()
    {
        Instance = this;
    }

    private static bool Playing => MatchManager.Instance != null && MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing;
    private static bool Flickers => MatchManager.Instance != null && MatchManager.Instance.PowerOut;
    private static bool Dark => MatchManager.Instance != null && MatchManager.Instance.IsDark;

    void Update()
    {
        if (!IsSpawned) return;

        if (Playing && !Dark)
        {
            if (caged.Count == 0)
                for (int i = 0; i < Mathf.Min(monsters.Length, cages.Length); i++) caged.Add(StartCoroutine(InCage(monsters[i], cages[i])));
        }
        else
        {
            caged.Clear(); // they vanish on their own
        }

        if (IsServer) UpdateServer();
    }

    // --- Server ---

    private void UpdateServer()
    {
        if (!Playing || !Dark)
        {
            nextTime = -1f;
            return;
        }
        if (nextTime < 0f) nextTime = Time.time + Random.Range(5f, 10f); // the first one comes soon
        if (Time.time < nextTime) return;

        // No good spot near anyone: try again shortly
        // The more mistakes, the more often
        nextTime = Time.time + (TryAppear() ? Random.Range(minPause, maxPause) / (1f + 0.4f * GameRules.Instance.Mistakes) / Mathf.Max(1, NetworkManager.ConnectedClientsIds.Count) : 2f);
    }

    private bool TryAppear()
    {
        if (monsters.Length == 0) return false;
        var players = new List<NetworkObject>();
        var real = new List<NetworkObject>();
        GameRules rules = GameRules.Instance;
        for (int i = 0; i < rules.Count; i++)
        {
            GameRules.Seat seat = rules.Get(i);
            Transform body = seat.LooksActive ? rules.BodyOf(seat.id) : null;
            if (body != null && !body.GetComponent<PlayerCharacter>().IsHiding) (body.TryGetComponent(out Bot _) ? players : real).Add(body.GetComponent<NetworkObject>());
        }
        // Nobody is scared if only the AI or a test player sees it
        if (real.Count > 0 && (players.Count == 0 || Random.value < 0.85f)) players = real;
        if (players.Count == 0) return false;

        NetworkObject target = players[Random.Range(0, players.Count)];
        return (Random.value < windowChance && TryWindow(target)) || TryRoom(target);
    }

    /// <summary>Server only: a prisoner sends a monster to somebody.</summary>
    public void SendTo(NetworkObject target)
    {
        if (TryHallway(target) || TryRoom(target, 0.65f)) return;
        // No free spot around: right behind, in the same room
        Vector3 feet = target.transform.position + Vector3.down;
        int room = ItemSpawner.Instance.RoomAt(feet);
        Appear(feet - target.transform.forward * 1.6f, target, Kind.Stand, room < 0 ? "hallway" : ItemSpawner.Instance.roomNames[room]);
    }

    /// <summary>The start hallway has no spots of its own: somewhere along it, in sight of the player and of the camera.</summary>
    private bool TryHallway(NetworkObject target)
    {
        Vector3 feet = target.transform.position + Vector3.down;
        if (!House.InHallway(feet)) return false;
        float side = Vector3.Dot(target.transform.forward, Vector3.forward) >= 0f ? 1f : -1f; // first in front of the player
        foreach (float distance in new[] { 5f, 4f, 6.5f, 3f, -5f, -4f, -6.5f, -3f })
        {
            Vector3 point = new Vector3(House.CameraMiddle(House.Hallway).x, House.CameraMiddle(House.Hallway).y, feet.z + side * distance);
            if (!House.InHallway(point) || !IsFree(point, target.transform)) continue;
            Appear(point, target, Random.value < 0.65f ? Kind.Run : Kind.Stand, "start hallway");
            return true;
        }
        return false;
    }

    private bool TryRoom(NetworkObject target, float chanceToRun = -1f)
    {
        ItemSpawner spots = ItemSpawner.Instance;
        if (spots == null || spots.points.Length == 0) return false;

        Vector3 feet = target.transform.position + Vector3.down;
        int first = Random.Range(0, spots.points.Length);
        bool run = Random.value < (chanceToRun < 0f ? runChance : chanceToRun);
        // Somebody who just stands there and stares should be seen: first look for a spot in front of the player
        for (int k = run ? spots.points.Length : 0; k < spots.points.Length * 2; k++)
        {
            int i = (first + k) % spots.points.Length;
            if (k < spots.points.Length && Vector3.Dot((spots.points[i] - feet).normalized, target.transform.forward) < 0.7f) continue;
            Vector3 point = spots.points[i];
            if (spots.pointOnFurniture[i] || Mathf.Abs(point.y - feet.y) > 0.6f) continue;
            float distance = Vector3.Distance(point, feet);
            if (distance < minDistance || distance > maxDistance || !IsFree(point, target.transform)) continue;

            Appear(point, target, run ? Kind.Run : Kind.Stand, spots.roomNames[spots.pointRooms[i]]);
            return true;
        }
        return false;
    }

    /// <summary>Outside a window that the player can look through right now, on the upper floor it floats in front of it.</summary>
    private bool TryWindow(NetworkObject target)
    {
        Vector3 eyes = target.transform.position + Vector3.up * 0.6f;
        int best = -1;
        float bestView = float.MinValue;
        for (int i = 0; i < windows.Length; i++)
        {
            Vector3 fromWindow = target.transform.position + Vector3.down - windows[i];
            if (Mathf.Abs(fromWindow.y) > 0.6f || fromWindow.magnitude > 9f || Vector3.Dot(fromWindow, windowInward[i]) < 1.5f) continue;
            if (Physics.Linecast(eyes, windows[i] + Vector3.up * 1.6f + windowInward[i] * 0.3f, out RaycastHit hit, ~0, QueryTriggerInteraction.Ignore) &&
                !hit.transform.IsChildOf(target.transform)) continue;

            // The one the player is looking at the most
            float inView = Vector3.Dot(-fromWindow.normalized, target.transform.forward);
            if (inView > bestView) (best, bestView) = (i, inView);
        }
        if (best < 0) return false;

        Appear(windows[best] - windowInward[best] * 0.45f, target, Kind.Window, "window, " + NearestRoom(windows[best] + windowInward[best] * 2f));
        return true;
    }

    private void Appear(Vector3 point, NetworkObject target, Kind kind, string place)
    {
        int monster = Random.Range(0, monsters.Length);
        Debug.Log($"[Monster] {monsters[monster].prefab.name}: {kind}, {place} {point:F1}");
        AppearClientRpc(monster, point, target, kind);
        if (GameRules.Instance != null) GameRules.Instance.Crowd.Happened(Happening.Monster, point);
    }

    private static string NearestRoom(Vector3 point)
    {
        ItemSpawner spots = ItemSpawner.Instance;
        int best = 0;
        for (int i = 1; i < spots.points.Length; i++)
            if ((spots.points[i] - point).sqrMagnitude < (spots.points[best] - point).sqrMagnitude) best = i;
        return spots.roomNames[spots.pointRooms[best]];
    }

    /// <summary>Enough room to stand and a clear way to the player, so nothing runs through walls or closed doors.</summary>
    private static bool IsFree(Vector3 point, Transform player)
    {
        if (Physics.CheckCapsule(point + Vector3.up * 0.5f, point + Vector3.up * 1.6f, 0.3f, ~0, QueryTriggerInteraction.Ignore)) return false;
        return !Blocked(point, player.position - point - Vector3.up, player);
    }

    private static bool Blocked(Vector3 feet, Vector3 way, Transform player)
    {
        return Physics.CapsuleCast(feet + Vector3.up * 0.6f, feet + Vector3.up * 1.5f, 0.25f, way.normalized, out RaycastHit hit, way.magnitude, ~0, QueryTriggerInteraction.Ignore)
               && !hit.transform.IsChildOf(player);
    }

    // --- Every client ---

    [ClientRpc]
    private void AppearClientRpc(int monster, Vector3 position, NetworkObjectReference target, Kind kind)
    {
        if (target.TryGet(out NetworkObject player)) StartCoroutine(Appearance(monsters[monster], position, player.transform, kind));
    }

    /// <summary>A monster in the scene, with its sound.</summary>
    private class Body
    {
        public GameObject go;
        public Animator animator;
        public AudioSource source;
        public float fade = 1f;
        private readonly List<Material> materials = new List<Material>();

        public void Collect()
        {
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>()) materials.AddRange(r.materials); // own copies
            Fade(1f, 0f);
        }

        public void Fade(float goal, float step)
        {
            fade = Mathf.MoveTowards(fade, goal, step);
            foreach (Material m in materials) m.SetFloat(Dissolve, fade);
        }

        public void LookAt(Vector3 point, float speed)
        {
            Vector3 way = point - go.transform.position;
            way.y = 0f;
            if (way.sqrMagnitude > 0.01f) go.transform.rotation = Quaternion.Slerp(go.transform.rotation, Quaternion.LookRotation(way), speed);
        }

        public void Remove()
        {
            foreach (Material m in materials) Destroy(m);
            Destroy(go);
        }
    }

    private Body Create(Monster monster, Vector3 position)
    {
        var body = new Body { go = Instantiate(monster.prefab, position, Quaternion.identity) };
        body.animator = body.go.GetComponent<Animator>();
        body.animator.Play("Idle", 0, Random.value);
        body.animator.SetFloat("Speed", 1f);
        body.source = body.go.AddComponent<AudioSource>();
        body.source.spatialBlend = 1f;
        body.source.rolloffMode = AudioRolloffMode.Linear;
        body.source.minDistance = 1.5f;
        body.source.maxDistance = hearingDistance;
        body.source.dopplerLevel = 0f;
        body.Collect();
        return body;
    }

    private void Play(Body body, AudioClip clip, float loudness = 1f)
    {
        if (clip != null) body.source.PlayOneShot(clip, volume * loudness);
    }

    private void Play(Body body, AudioClip[] clips, float loudness = 1f)
    {
        if (clips.Length > 0) Play(body, clips[Random.Range(0, clips.Length)], loudness);
    }

    /// <summary>The sound outlives the monster, so it does not go with it.</summary>
    private void PlayVanish(Body body)
    {
        body.source.Stop();
        if (vanishSound != null) AudioSource.PlayClipAtPoint(vanishSound, body.go.transform.position + Vector3.up, volume);
    }

    /// <summary>Stands in the cage and follows the own player with its eyes, until it is dark.</summary>
    private IEnumerator InCage(Monster monster, Vector3 position)
    {
        Body body = Create(monster, position);
        float nextSound = Time.time + Random.Range(2f, 8f);
        while (Playing && !Dark)
        {
            body.Fade(0f, 1f);
            // The lamps flicker: they get restless and shake the bars
            if (Flickers && nextSound > Time.time + 1.6f) nextSound = Time.time + Random.Range(0.1f, 1.6f);
            body.animator.SetFloat("Speed", Flickers ? 2.5f : 1f);
            FPSController player = FPSController.LocalInstance;
            if (player != null) body.LookAt(player.transform.position, Time.deltaTime * 1.5f);
            if (Time.time > nextSound)
            {
                nextSound = Time.time + (Flickers ? Random.Range(0.6f, 1.6f) : Random.Range(6f, 14f));
                Play(body, Random.value < (Flickers ? 0.65f : 0.3f) ? cageSounds : monster.idleSounds, 0.8f);
            }
            yield return null;
        }

        if (Playing)
        {
            Play(body, cageSounds);
            yield return new WaitForSeconds(0.8f);
            PlayVanish(body);
            while (body.fade < 1f)
            {
                body.Fade(1f, Time.deltaTime / dissolveSeconds);
                yield return null;
            }
        }
        body.Remove();
    }

    private IEnumerator Appearance(Monster monster, Vector3 position, Transform player, Kind kind)
    {
        Body body = Create(monster, position);
        body.LookAt(player.position, 1f);
        Transform t = body.go.transform;
        PlayerCharacter look = player.GetComponent<PlayerCharacter>();
        if (kind != Kind.Run) AddFaceLight(body, kind == Kind.Window ? 2.6f : 1.3f);

        Play(body, appearSound, 0.7f);
        if (kind == Kind.Window) Play(body, windowSounds);
        else if (kind == Kind.Stand) Play(body, monster.idleSounds);

        bool summoned = !Dark; // by a prisoner, while there is light
        bool leaving = false;
        bool running = false;
        float runAt = kind == Kind.Run ? Random.Range(1f, 2f) : float.MaxValue;
        float nextSound = Random.Range(3f, 4f);

        for (float time = 0f; player != null && Playing; time += Time.deltaTime)
        {
            body.LookAt(player.position, Time.deltaTime * 8f);
            Vector3 way = player.position + Vector3.down - t.position;
            way.y = 0f;

            if (!running && !leaving && time > runAt)
            {
                running = true;
                body.animator.SetFloat("Speed", runSpeed / runPace);
                body.animator.CrossFadeInFixedTime("MonsterRun", 0.15f);
                Play(body, monster.runSounds);
            }

            bool leave = false;
            if (running)
            {
                float step = runSpeed * Time.deltaTime;
                // Right in front of the player, a door in the way or running too long: gone
                bool caught = way.magnitude < 1.15f;
                if (caught && !leaving && IsServer) GameRules.Instance.MonsterHit(player);
                leave = caught || (way.magnitude > 2.5f && look != null && look.IsHiding) || time > runAt + 6f || Blocked(t.position, way.normalized * 0.5f, player);
                if (way.magnitude > 0.7f && !Blocked(t.position, way.normalized * (step + 0.1f), player)) t.position += way.normalized * step;
            }
            else
            {
                leave = time > standSeconds || way.magnitude < (kind == Kind.Window ? 1.4f : vanishDistance);
                if (!leaving && kind != Kind.Run && time > nextSound)
                {
                    nextSound = float.MaxValue;
                    Play(body, monster.idleSounds);
                }
            }

            leave |= !Dark && !summoned; // the generator runs again
            if (leave && !leaving)
            {
                leaving = true;
                PlayVanish(body);
            }
            body.Fade(leaving ? 1f : 0f, Time.deltaTime / (running ? dissolveSeconds * 0.5f : dissolveSeconds));
            if (leaving && body.fade >= 1f) break;
            yield return null;
        }
        body.Remove();
    }

    /// <summary>Outside it is too dark to see anything, so the face gets a little cold light.</summary>
    private static void AddFaceLight(Body body, float brightness)
    {
        Light light = new GameObject("FaceLight").AddComponent<Light>();
        light.transform.SetParent(body.go.transform, false);
        light.transform.localPosition = new Vector3(0f, 1.35f, 0.4f);
        light.color = new Color(0.65f, 0.8f, 1f);
        light.range = 2f;
        light.intensity = brightness;
        light.renderMode = LightRenderMode.ForcePixel;
    }
}
