using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The visible body of a player: shows the model picked in the lobby and plays the matching animation.
/// Every client works that out for itself from movement, health and flashlight, so hardly anything goes over the network.
/// For the own player it also places the camera: behind the body in the lobby, at its eyes during a match.
/// Bots use the same body, and holograms are the same characters made of blue light, visible only for moments.
/// </summary>
[DefaultExecutionOrder(-50)]
public class PlayerCharacter : NetworkBehaviour
{
    public static PlayerCharacter Local { get; private set; }

    [SerializeField] private Renderer placeholder;
    [SerializeField] private Camera view;
    [Tooltip("Only for bots, players have a FlashlightController.")]
    [SerializeField] private Transform botLampModel;
    [SerializeField] private Light botLampLight;

    [Header("Animation")]
    [Tooltip("Metres per second at which the steps of the animation fit the floor.")]
    [SerializeField] private float walkPace = 1.6f;
    [SerializeField] private float runPace = 4f;
    [SerializeField] private float injuredPace = 1.2f;
    [SerializeField] private float sneakPace = 1.2f;
    [Tooltip("Faster than this counts as running.")]
    [SerializeField] private float runFrom = 4.5f;
    [SerializeField] private float blendSeconds = 0.2f;
    [Tooltip("A dance lasts at least this long.")]
    [SerializeField] private float danceSeconds = 10f;

    [Header("Hologram And Sounds")]
    [SerializeField] private Shader hologramShader;
    [Tooltip("Sounds of the wheel are only heard nearby, like steps. The whistle is made for calling and goes further.")]
    [SerializeField] private float voiceRange = 14f;
    [SerializeField] private float whistleRange = 32f;
    [Tooltip("Shown over the head of whoever makes a sound.")]
    [SerializeField] private Sprite speakerIcon;
    [SerializeField] private AudioClip footstep;
    [SerializeField] private AudioClip footstepFemale;
    [SerializeField] private float footstepDistance = 13f;
    [SerializeField] [Range(0f, 1f)] private float ownStepVolume = 0.3f;
    [SerializeField] [Range(0f, 1f)] private float otherStepVolume = 0.55f;

    [Tooltip("Size of the flashlight in the hand.")]
    [SerializeField] private float flashlightInHandScale = 0.65f;

    [Header("Camera")]
    [Tooltip("Middle of the eyes, from the head bone.")]
    [SerializeField] private Vector3 eyes = new Vector3(0f, 0.09f, 0.1f);
    [SerializeField] private float thirdPersonDistance = 2.4f;
    [SerializeField] private float thirdPersonShoulder = 0.35f;

    private readonly NetworkVariable<bool> crouching =
        new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    /// <summary>How far the player looks up or down, for the flashlight.</summary>
    private readonly NetworkVariable<float> pitch =
        new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private readonly NetworkVariable<bool> jumping =
        new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private static readonly int Speed = Animator.StringToHash("Speed");
    private const int FlashlightLayer = 1;

    private FPSController controller;
    private PlayerStats stats;
    private FlashlightController flashlight;
    private Bot bot;
    private AudioSource voice, feet;
    private float walked;
    private SpriteRenderer speaker;
    private float speaksUntil;
    private bool wasJumping;
    private float nextVoice;

    private bool hologram;
    private Light glow;
    private float showing; // of a hologram, 0 to 1
    private bool bodyHidden;
    private GameObject sittingBody;
    private bool seated; // sits in the own chamber instead of standing here
    private int sittingIn = -1;
    private bool sittingDead;
    private float nextGhostDoors;
    private readonly Dictionary<Renderer, Material[]> normalLook = new Dictionary<Renderer, Material[]>();
    private Transform flashlightModel, flashlightLight;

    private int shown = -1;
    private Animator animator;
    private Transform hand, head;
    private readonly Transform[] fingers = new Transform[12]; // index to little finger, three joints each
    private readonly List<Renderer> renderers = new List<Renderer>();
    private readonly Transform[] soles = new Transform[4]; // left foot, left toes, right foot, right toes
    private readonly float[] soleHeight = new float[4]; // of a body that stands
    private readonly bool[] footUp = new bool[2];
    private readonly float[] lastTap = new float[2];
    private float ground; // moves the dancing body down to the floor

    private Vector3 lastPosition, velocity;
    private string state;
    private float bodyYaw;
    private int dance = -1;
    private float danceEnds;
    private Vector3 danceStart;

    private bool isThirdPersonView;
    private bool cameraMoved;
    private float eyeHeight;
    private Pose viewPose;
    private Bounds lamp; // of the flashlight model, in its own space
    private Vector3 lampScale;
    private float lampPitch;

        [SerializeField] private float fpsBlendStartPitch = 30f;
    [SerializeField] private float fpsBlendEndPitch = 50f;
    private Transform fpsFlashlightModel;
    private Vector3 fpsLampLocalPos, fpsLampLocalScale;
    private Quaternion fpsLampLocalRot;
    private bool hasFpsLampPose;


    public override void OnNetworkSpawn()
    {
        bot = GetComponent<Bot>();
        if (IsMine)
        {
            Local = this;
            view.nearClipPlane = 0.05f; // the own body is close to the eyes
        }
        controller = GetComponent<FPSController>();
        stats = GetComponent<PlayerStats>();
        flashlight = GetComponent<FlashlightController>();
        flashlightModel = flashlight != null ? flashlight.Model : botLampModel;
        flashlightLight = flashlight != null ? flashlight.LightTransform : botLampLight.transform;
        voice = AddSource(voiceRange);
        feet = AddSource(footstepDistance);
        lampScale = flashlightModel.localScale * flashlightInHandScale;
        lamp = MeasureLamp();
                fpsFlashlightModel = flashlight != null ? flashlight.FpsModel : null;
        if (fpsFlashlightModel != null)
        {
            fpsLampLocalPos = fpsFlashlightModel.localPosition;
            fpsLampLocalRot = fpsFlashlightModel.localRotation;
            fpsLampLocalScale = fpsFlashlightModel.localScale;
            hasFpsLampPose = true;
        }

        lastPosition = transform.position;
    }

    private AudioSource AddSource(float distance)
    {
        AudioSource source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1.5f;
        source.maxDistance = distance;
        source.dopplerLevel = 0f;
        return source;
    }

    public override void OnNetworkDespawn()
    {
        if (sittingBody != null) Destroy(sittingBody);
        if (Local == this) Local = null;
    }

    // --- Who is this? ---

    /// <summary>The body of the person at this computer. Bots belong to the host, but nobody sits in them.</summary>
    private bool IsMine => IsOwner && bot == null;
    /// <summary>The player shown by this body. For the AI that is the player it pretends to be.</summary>
    public ulong Identity => bot != null ? bot.Identity : OwnerClientId;
    public bool IsCrouching => bot != null ? bot.IsCrouching : crouching.Value;
    public bool IsJumping => jumping.Value;
    /// <summary>For bots.</summary>
    public void SetJumping(bool on)
    {
        if (jumping.Value != on) jumping.Value = on;
    }

    /// <summary>A player the AI has caught, or a dead one. The AI in the stolen body is free to do everything.</summary>
    private bool IsLocked => bot == null && GameRules.Instance != null && GameRules.Instance.IsLocked(Identity);
    public bool CanDance => !IsDead && !Floating && !IsLocked;
    public bool CanSpeak => !IsDead && (Floating || !IsLocked);
    private bool HasLamp => !Floating && !seated && (bot != null ? bot.HasLamp : !IsLocked && flashlight.HasFlashlightNetwork.Value);
    private bool LampOn => bot != null ? bot.LampOn : flashlight.IsOn;
    private bool IsDead => stats != null && stats.IsDead;
    /// <summary>Crouching without light: monsters lose sight of somebody like that.</summary>
    public bool IsHiding => IsCrouching && !LampOn;

    // --- Dancing and sounds ---

    /// <summary>Clockwise from the top of the wheel.</summary>
    public void Dance(int index)
    {
        if (!IsMine || !CanDance) return;
        RulesUI.Learned(4);
        DanceServerRpc(index);
    }

    [ServerRpc]
    private void DanceServerRpc(int index)
    {
        if (GameRules.Instance != null) GameRules.Instance.HabitsOf(Identity).dances.Add(index);
        DanceClientRpc(index);
    }

    /// <summary>Server only, for bots.</summary>
    public void PlayDance(int index) => DanceClientRpc(index);

    [ClientRpc]
    private void DanceClientRpc(int index)
    {
        if (animator == null || index < 0 || index > 5) return;
        dance = index;
        danceStart = transform.position;
        danceEnds = float.MaxValue; // set as soon as the length is known
    }

    public void Voice(int index)
    {
        if (!IsMine || !CanSpeak || Time.time < nextVoice) return;
        nextVoice = Time.time + 1f;
        RulesUI.Learned(0);
        VoiceServerRpc(index);
    }

    [ServerRpc]
    private void VoiceServerRpc(int index)
    {
        GameRules rules = GameRules.Instance;
        if (rules != null)
        {
            if (!rules.IsLocked(Identity)) rules.HabitsOf(Identity).voices.Add(index);
            rules.ShowHologram(Identity, false); // does nothing for everybody else
        }
        VoiceClientRpc(index);
    }

    /// <summary>Server only, for bots.</summary>
    public void PlayVoice(int index) => VoiceClientRpc(index);

    [ClientRpc]
    private void VoiceClientRpc(int index)
    {
        if (shown < 0) return;
        AudioClip[] sounds = LobbyManager.Instance.characters[shown].voices;
        if (index < 0 || index >= sounds.Length || sounds[index] == null) return;
        voice.pitch = Floating ? 0.75f : 1f;
        voice.maxDistance = index == Whistle ? whistleRange : Floating ? voiceRange * 1.4f : voiceRange;
        voice.PlayOneShot(sounds[index], OtherFloor ? 0.4f : 1f);
        speaksUntil = Time.time + Mathf.Clamp(sounds[index].length, 1.4f, 3f);
    }

    private const int Whistle = 3;
    private bool OtherFloor => !IsMine && Camera.main != null && Mathf.Abs(Camera.main.transform.position.y - transform.position.y) > 2.2f;

    /// <summary>So a group can see who that was.</summary>
    private void UpdateSpeaker()
    {
        bool show = Time.time < speaksUntil && !bodyHidden && (!IsMine || isThirdPersonView) && speakerIcon != null;
        if (speaker == null)
        {
            if (!show) return;
            speaker = new GameObject("Speaker").AddComponent<SpriteRenderer>();
            speaker.transform.SetParent(transform, false);
            speaker.sprite = speakerIcon;
        }
        speaker.enabled = show;
        if (!show || Camera.main == null) return;
        float left = speaksUntil - Time.time, size = 0.3f * (1f + 0.08f * Mathf.Sin(Time.time * 14f));
        speaker.transform.position = head.position + Vector3.up * 0.42f;
        speaker.transform.rotation = Camera.main.transform.rotation;
        speaker.transform.localScale = Vector3.one * size / speakerIcon.bounds.size.y;
        speaker.color = new Color(1f, 1f, 1f, Mathf.Clamp01(left * 3f));
    }

    // --- Hologram ---

    /// <summary>Holograms do not walk, they hover.</summary>
    private bool Floating { get; set; }
    private Vector3 Hover => Floating ? Vector3.up * (0.22f + Mathf.Sin(Time.time * 1.7f + OwnerClientId) * 0.07f) : Vector3.zero;

    private void UpdateHologram()
    {
        GameRules rules = GameRules.Instance;
        GameRules.Seat seat = default;
        bool now = rules != null && rules.TryGet(Identity, out seat) && seat.role == GameRules.Role.Hologram && seat.alive;
        if (now != Floating)
        {
            Floating = now;
            if (!now) animator.transform.localPosition = Vector3.down;
            flashlightModel.gameObject.SetActive(HasLamp);
            if (IsMine)
            {
                controller.flying = now;
                PassThroughDoors(now);
            }
        }
        if (IsMine && Floating && Time.time > nextGhostDoors)
        {
            nextGhostDoors = Time.time + 0.5f; // moving doors forget it
            PassThroughDoors(true);
        }
        showing = Mathf.MoveTowards(showing, now && rules.Now < seat.visibleUntil ? 1f : 0f, Time.deltaTime * 3f);
        if (now != hologram)
        {
            hologram = now;
            foreach (Renderer r in renderers)
            {
                if (r == null) continue;
                if (!now)
                {
                    if (normalLook.TryGetValue(r, out Material[] before)) r.sharedMaterials = before;
                    continue;
                }
                normalLook[r] = r.sharedMaterials;
                var blue = new Material[r.sharedMaterials.Length];
                for (int i = 0; i < blue.Length; i++) blue[i] = new Material(hologramShader) { mainTexture = r.sharedMaterials[i].mainTexture };
                r.sharedMaterials = blue;
            }
            if (!now) normalLook.Clear();

            if (glow == null)
            {
                glow = new GameObject("Glow").AddComponent<Light>();
                glow.transform.SetParent(transform, false);
                glow.transform.localPosition = Vector3.up * 0.3f;
                glow.color = new Color(0.3f, 0.6f, 1f);
            }
            glow.enabled = now;
        }
        if (!hologram) return;

        if (Floating) flashlightModel.gameObject.SetActive(false);
        if (Floating) flashlightLight.GetComponent<Light>().enabled = false;
        float flicker = Mathf.PerlinNoise(Time.time * 9f, OwnerClientId);
        glow.range = 5f;
        glow.intensity = showing * 1.6f * Mathf.Lerp(0.5f, 1.2f, flicker);
        foreach (Renderer r in renderers)
            foreach (Material m in r.sharedMaterials)
            {
                m.SetFloat("_Strength", IsMine ? 0.35f + showing * 0.6f : showing * 1.5f);
                m.SetFloat("_Glitch", IsMine ? 0.1f + showing * 0.3f : 0.8f);
            }
    }

    private void PassThroughDoors(bool on)
    {
        Collider own = GetComponent<CharacterController>();
        foreach (Door door in DoorManager.Instance.doors)
            if (door != null) foreach (Transform leaf in door.leaves)
                if (leaf.TryGetComponent(out Collider wood) && wood.enabled) Physics.IgnoreCollision(own, wood, on);
    }

    /// <summary>Holograms are invisible until they scare somebody, the dead always. They still walk around in their chamber.</summary>
    private void UpdateVisible()
    {
        GameRules rules = GameRules.Instance;
        bool spirit = bot == null && !IsDead && rules != null && rules.CurrentPhase != GameRules.Phase.None && rules.TryGet(Identity, out GameRules.Seat seat) && !seat.alive;
        bool hide = seated || spirit || (Floating && !IsMine && showing <= 0f);
        if (hide == bodyHidden) return;
        bodyHidden = hide;
        foreach (Renderer r in renderers) if (r != null) r.enabled = !hide;
    }

    /// <summary>The real body of everyone the AI has caught sits on the chair in front of the screens, also when the gas was too much.</summary>
    private void UpdateSittingBody()
    {
        GameRules rules = GameRules.Instance;
        GameRules.Seat seat = default;
        bool caught = rules != null && rules.CurrentPhase == GameRules.Phase.Hunt && rules.TryGet(Identity, out seat) && seat.IsPrisoner;
        // The AI in the body of a real player is not the one on the chair
        if (bot != null && Identity < GameRules.FirstBotId) caught = false;
        // The hacked player can walk around in the chamber. Nobody else sees that, for them it is somebody on a chair
        bool hacked = caught && seat.role == GameRules.Role.Hacked;
        if (hacked && IsMine && seat.alive) caught = false;

        bool now = hacked && caught && bot == null && seat.alive;
        if (now != seated)
        {
            seated = now;
            flashlightModel.gameObject.SetActive(HasLamp);
        }
        int chamber = caught ? seat.chamber : -1;
        bool dead = caught && !seat.alive;
        if (chamber == sittingIn && dead == sittingDead) return;
        (sittingIn, sittingDead) = (chamber, dead);
        ShowSittingBody(caught, chamber);
    }

    private void ShowSittingBody(bool show, int chamber)
    {
        if (sittingBody != null) Destroy(sittingBody);
        if (!show || shown < 0) return;
        Pose chair = House.Instance.Chair(chamber);
        sittingBody = Instantiate(LobbyManager.Instance.characters[shown].model, chair.position, chair.rotation);
        Animator body = sittingBody.GetComponent<Animator>();
        body.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        body.Play("Sit", 0, 1f);
        if (!sittingDead) return;
        // Slumped down, nothing moves any more
        body.Update(0f);
        body.enabled = false;
        body.GetBoneTransform(HumanBodyBones.Spine).Rotate(sittingBody.transform.right, 24f, Space.World);
        body.GetBoneTransform(HumanBodyBones.Neck).Rotate(sittingBody.transform.right, 48f, Space.World);
        body.GetBoneTransform(HumanBodyBones.Head).Rotate(sittingBody.transform.forward, 22f, Space.World);
        foreach (HumanBodyBones arm in new[] { HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm })
        {
            Transform bone = body.GetBoneTransform(arm);
            bone.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(bone.GetChild(0).position - bone.position, Vector3.down), 0.9f) * bone.rotation;
        }
    }

    /// <summary>The own head is invisible for the own eyes, but not for the cameras in the house.</summary>
    public void ShowHead(bool on)
    {
        if (head != null) head.localScale = on ? Vector3.one : Vector3.one * 0.001f;
    }

    // --- Footsteps ---

    private void UpdateFootsteps()
    {
        bool inAir = IsMine ? controller.IsJumping : jumping.Value;
        if (wasJumping && !inAir) Step(1.3f); // landing
        wasJumping = inAir;
        float speed = velocity.magnitude;
        if (Floating || seated || IsDead || inAir || speed < 0.5f || !(state == "Walk" || state == "Run" || state == "Sneak" || state == "Injured"))
        {
            walked = 0.6f; // the first step comes soon after starting
            return;
        }
        walked += speed * Time.deltaTime;
        float length = state == "Run" ? 1.35f : state == "Walk" ? 1.05f : 0.85f;
        if (walked < length) return;
        walked -= length;
        Step(state == "Run" ? 1f : state == "Walk" ? 0.7f : state == "Injured" ? 0.6f : 0.15f);
    }

    /// <summary>Dances come from people of another size and float a little. The lower foot belongs on the floor, and it is heard when it gets there.</summary>
    private void UpdateDancingFeet()
    {
        float wanted = 0f;
        if (dance >= 0 && soles[0] != null)
        {
            float left = SoleHeight(0), right = SoleHeight(2), lowest = Mathf.Min(left, right);
            wanted = Mathf.Clamp(-lowest, -0.45f, 0.3f);
            for (int f = 0; f < 2; f++)
            {
                float height = (f == 0 ? left : right) + ground;
                if (height > 0.055f) footUp[f] = true;
                if (!footUp[f] || height > 0.022f || Time.time < lastTap[f] + 0.14f) continue;
                footUp[f] = false;
                lastTap[f] = Time.time;
                Step(0.55f);
            }
        }
        // Feet never sink in, but a small hop stays a hop
        ground = Mathf.Lerp(ground, wanted, Time.deltaTime * (wanted > ground ? 25f : 18f));
    }

    /// <summary>Of the foot or its toes, whatever is lower.</summary>
    private float SoleHeight(int foot)
    {
        float floor = animator.transform.position.y, height = soles[foot].position.y - floor - soleHeight[foot];
        return soles[foot + 1] == null ? height : Mathf.Min(height, soles[foot + 1].position.y - floor - soleHeight[foot + 1]);
    }

    private void Step(float loudness)
    {
        bool female = shown >= 0 && LobbyManager.Instance.characters[shown].female;
        AudioClip clip = female && footstepFemale != null ? footstepFemale : footstep;
        if (clip == null || Camera.main == null) return;
        if (OtherFloor) loudness *= 0.35f; // hard to hear
        feet.pitch = Random.Range(0.9f, 1.1f);
        feet.spatialBlend = IsMine ? 0f : 1f; // the own steps always at full volume
        feet.PlayOneShot(clip, loudness * (IsMine ? ownStepVolume : otherStepVolume) * Random.Range(0.8f, 1f));
    }

    // --- Every frame ---

    void Update()
    {
        // The other scripts always work with the plain camera of the prefab
        if (cameraMoved)
        {
            cameraMoved = false;
            view.transform.SetLocalPositionAndRotation(viewPose.position, viewPose.rotation);
        }
    }

    void LateUpdate()
    {
        if (!IsSpawned) return;
        if (IsMine && crouching.Value != controller.IsCrouching) crouching.Value = controller.IsCrouching;
        if (IsMine && jumping.Value != controller.IsJumping) jumping.Value = controller.IsJumping;
        if (IsMine && Mathf.Abs(pitch.Value - controller.Pitch) > 1.5f) pitch.Value = controller.Pitch;

        ShowPickedModel();
        if (animator == null) return;

        if (bot != null)
        {
            if (flashlightModel.gameObject.activeSelf != HasLamp) flashlightModel.gameObject.SetActive(HasLamp);
            botLampLight.enabled = HasLamp && LampOn;
        }
        else if (!IsMine) flashlight.SetViewState(false, !HasLamp);
        UpdateSittingBody();
        UpdateHologram();
        UpdateVisible();
        MeasureVelocity();
        UpdateDance();
        Animate();
        UpdateFootsteps();
        UpdateDancingFeet();

        if (IsMine) PlaceCamera();
        else animator.transform.localPosition = Vector3.down * (1f - ground) + Hover;
        UpdateSpeaker();
        HoldFlashlight();
    }

    /// <summary>From the moment everyone is in a chamber, the screen is black when that changes.</summary>
    private static bool InMatch => GameRules.Instance != null && GameRules.Instance.CurrentPhase != GameRules.Phase.None;

    private void ShowPickedModel()
    {
        LobbyManager lobby = LobbyManager.Instance;
        if (lobby == null || !lobby.TryGet(Identity, out LobbyManager.Player player)) return;
        if (player.character == shown || player.character < 0 || player.character >= lobby.characters.Length) return;
        GameObject prefab = lobby.characters[player.character].model;
        if (prefab == null) return;

        shown = player.character;
        if (animator != null) Destroy(animator.gameObject);
        GameObject body = Instantiate(prefab, transform);
        body.transform.localPosition = Vector3.down; // the player's origin is one metre above the floor
        animator = body.GetComponent<Animator>();
        hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        head = animator.GetBoneTransform(HumanBodyBones.Head);
        for (int i = 0; i < soles.Length; i++)
        {
            soles[i] = animator.GetBoneTransform(new[] { HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightFoot, HumanBodyBones.RightToes }[i]);
            if (soles[i] != null) soleHeight[i] = soles[i].position.y - body.transform.position.y;
        }
        for (int i = 0; i < fingers.Length; i++) fingers[i] = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal + i);
        eyeHeight = transform.InverseTransformPoint(EyePoint).y;
        // The camera follows the head, so the body has to move even when it is out of sight
        if (IsMine) animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        body.GetComponentsInChildren(true, renderers);
        state = null;
        dance = -1;
        hologram = Floating = seated = bodyHidden = sittingDead = false;
        sittingIn = -1;
        ground = 0f;
        normalLook.Clear();
        if (placeholder != null) placeholder.enabled = false;
    }

    private void MeasureVelocity()
    {
        if (Time.deltaTime <= 0f) return;
        Vector3 moved = transform.InverseTransformDirection(transform.position - lastPosition) / Time.deltaTime;
        lastPosition = transform.position;
        moved.y = 0f;
        if (moved.magnitude > 15f) moved = Vector3.zero; // teleported
        velocity = Vector3.Lerp(velocity, moved, Time.deltaTime * 12f);
    }

    private void UpdateDance()
    {
        if (dance < 0) return;
        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
        // Short moves are repeated until it is a proper dance
        if (danceEnds == float.MaxValue && info.IsName("Dance" + dance)) danceEnds = Time.time + info.length * Mathf.Ceil(danceSeconds / info.length);
        // Walking away, crouching or the end of the song stops the dance
        if ((transform.position - danceStart).sqrMagnitude > 0.1f || IsCrouching || IsDead || Time.time > danceEnds) dance = -1;
    }

    private void Animate()
    {
        float speed = velocity.magnitude;
        bool moving = speed > 0.4f && !Floating;
        bool hasFlashlight = HasLamp;

        string next;
        float pace = 0f;
        if (IsDead) next = "Die";
        else if (Floating) next = "Idle";
        else if (jumping.Value) next = "Jump";
        else if (dance >= 0) next = "Dance" + dance;
        else if (IsCrouching) (next, pace) = moving ? ("Sneak", sneakPace) : ("SneakIdle", 0f);
        else if (!moving) next = "Idle";
        else if (stats != null && stats.IsInDanger) (next, pace) = ("Injured", injuredPace);
        else if (speed > runFrom) (next, pace) = ("Run", runPace);
        else (next, pace) = ("Walk", walkPace);

        // One walking animation for all directions: the body turns into the direction, backwards it plays in reverse
        float yaw = 0f, direction = 1f;
        if (pace > 0f)
        {
            yaw = Mathf.Atan2(velocity.x, velocity.z) * Mathf.Rad2Deg;
            if (Mathf.Abs(yaw) > 100f)
            {
                yaw -= 180f * Mathf.Sign(yaw);
                direction = -1f;
            }
            yaw = Mathf.Clamp(yaw, -70f, 70f);
        }
        bodyYaw = Mathf.LerpAngle(bodyYaw, yaw, Time.deltaTime * 8f);
        animator.transform.localRotation = Quaternion.Euler(0f, bodyYaw, 0f);
        animator.SetFloat(Speed, pace > 0f ? direction * Mathf.Clamp(speed / pace, 0.5f, 2.6f) : 1f);

        if (next != state)
        {
            if (state == null) animator.Play(next, 0);
            else animator.CrossFadeInFixedTime(next, next == "Jump" ? 0.06f : blendSeconds, 0);
            state = next;
        }

        // The right arm holds the flashlight (taken from "Texting And Walking"), whatever the legs do
                       bool useFpsLamp = IsMine && !isThirdPersonView && flashlight != null && flashlight.HasFpsViewModel;
        float downBlend = useFpsLamp ? Mathf.InverseLerp(fpsBlendStartPitch, fpsBlendEndPitch, controller.Pitch) : 1f;
        float holding = hasFlashlight && dance < 0 && !IsDead ? downBlend : 0f;
        animator.SetLayerWeight(FlashlightLayer, Mathf.MoveTowards(animator.GetLayerWeight(FlashlightLayer), holding, Time.deltaTime * 5f));
    }

    // --- Camera of the own player ---

    private Vector3 EyePoint => head.position + (head.right * eyes.x + head.up * eyes.y + head.forward * eyes.z) * animator.transform.localScale.x;

    private void PlaceCamera()
    {
        cameraMoved = true;
        viewPose = new Pose(view.transform.localPosition, view.transform.localRotation);
        bool behind = !InMatch;
        isThirdPersonView = behind;
        if (flashlight != null)
            flashlight.SetViewState(!behind, Floating || seated || IsDead || IsLocked);

        // At the eyes the own head would be in the way
        head.localScale = behind ? Vector3.one : Vector3.one * 0.001f;
        foreach (Renderer r in renderers) r.shadowCastingMode = behind ? ShadowCastingMode.On : ShadowCastingMode.Off;
        if (behind) LookFromBehind();
        else LookFromEyes();
    }

    private void LookFromEyes()
    {
        // The height follows the animation softly, forwards and sideways the camera stays inside the capsule
        Transform body = animator.transform;
        body.localPosition = Vector3.down * (1f - ground);
        Vector3 eye = transform.InverseTransformPoint(EyePoint);
        eyeHeight = Mathf.Lerp(eyeHeight, Mathf.Clamp(eye.y, IsCrouching || stats.IsDead ? -0.75f : 0.4f, controller.CapsuleTop - 0.1f), Time.deltaTime * 6f);
        float down = Mathf.Max(0f, -(viewPose.rotation * Vector3.forward).y);
        Vector3 position = new Vector3(0f, eyeHeight, 0.08f + 0.12f * down);
        // Instead the body moves so that its eyes are where the camera is
        body.localPosition += new Vector3(-eye.x, stats.IsDead ? 0f : Mathf.Min(0f, position.y - eye.y), 0.08f - eye.z);
        // Lying on the floor the neck would be right in front of the camera, so move the body away towards its feet
        if (stats.IsDead) body.localPosition += transform.InverseTransformDirection(body.forward) * (0.35f * Mathf.InverseLerp(0.4f, -0.7f, eyeHeight));
        view.transform.localPosition = position + (Floating ? Hover : controller.CameraBob);
        // Dead: the head falls to the side
        if (stats.IsDead) view.transform.localRotation = viewPose.rotation * Quaternion.Euler(0f, 0f, 70f * Mathf.InverseLerp(0.4f, -0.7f, eyeHeight));
    }

    private void LookFromBehind()
    {
        animator.transform.localPosition = Vector3.down * (1f - ground);
        eyeHeight = Mathf.Lerp(eyeHeight, transform.InverseTransformPoint(EyePoint).y, Time.deltaTime * 6f);
        Quaternion look = view.transform.rotation;
        Vector3 middle = transform.TransformPoint(new Vector3(0f, eyeHeight + 0.05f, 0f));
        middle += look * Vector3.right * FreeDistance(middle, look * Vector3.right, thirdPersonShoulder);
        Vector3 back = look * Vector3.back;
        view.transform.position = middle + back * FreeDistance(middle, back, thirdPersonDistance);
    }

    private static float FreeDistance(Vector3 from, Vector3 direction, float wanted) =>
        Physics.SphereCast(from, 0.15f, direction, out RaycastHit hit, wanted, ~0, QueryTriggerInteraction.Ignore) ? hit.distance : wanted;

    // --- Flashlight ---

    private Bounds MeasureLamp()
    {
        var bounds = new Bounds();
        bool first = true;
        foreach (MeshFilter part in flashlightModel.GetComponentsInChildren<MeshFilter>(true))
        {
            Matrix4x4 toLamp = flashlightModel.worldToLocalMatrix * part.transform.localToWorldMatrix;
            Bounds mesh = part.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = mesh.center + Vector3.Scale(mesh.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                corner = toLamp.MultiplyPoint3x4(corner);
                if (first) bounds = new Bounds(corner, Vector3.zero);
                else bounds.Encapsulate(corner);
                first = false;
            }
        }
        return bounds;
    }

    /// <summary>The flashlight lies across the palm of the right hand, the fingers close around it.
    /// The light comes out of its front and shines where the player looks.</summary>
        private void HoldFlashlight()
    {
        if (!flashlightModel.gameObject.activeSelf) return;

        bool useFpsLamp = IsMine && !isThirdPersonView && flashlight != null && flashlight.HasFpsViewModel && hasFpsLampPose;
        float grip = animator.GetLayerWeight(FlashlightLayer);

        if (useFpsLamp && grip <= 0.001f)
        {
            fpsFlashlightModel.SetLocalPositionAndRotation(fpsLampLocalPos, fpsLampLocalRot);
            fpsFlashlightModel.localScale = fpsLampLocalScale;
            return;
        }

        // From the little finger to the index finger, that is where the flashlight points
        Vector3 across = (fingers[0].position - fingers[9].position).normalized;
        // The hand goes along as far as a wrist can, the light all the way
        lampPitch = IsMine ? controller.Pitch : Mathf.Lerp(lampPitch, pitch.Value, Time.deltaTime * 12f);
        Vector3 ahead = transform.rotation * Quaternion.Euler(Mathf.Clamp(lampPitch, -40f, 40f), 0f, 0f) * Vector3.forward;
        hand.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(across, ahead), grip) * hand.rotation;

        across = (fingers[0].position - fingers[9].position).normalized;
        Vector3 along = Vector3.ProjectOnPlane(fingers[3].position - hand.position, across);
        float knuckles = along.magnitude;
        along.Normalize();
        Vector3 palm = Vector3.Cross(along, across);
        for (int i = 0; i < fingers.Length; i++)
        {
            if (fingers[i] == null) continue;
            Transform next = i % 3 < 2 ? fingers[i + 1] : fingers[i].childCount > 0 ? fingers[i].GetChild(0) : null;
            if (next == null) continue;
            // Every joint points further around the handle
            float angle = (i % 3 == 0 ? 35f : i % 3 == 1 ? 115f : 185f) * Mathf.Deg2Rad;
            Vector3 wanted = along * Mathf.Cos(angle) + palm * Mathf.Sin(angle);
            Quaternion turn = Quaternion.FromToRotation(Vector3.ProjectOnPlane(next.position - fingers[i].position, across), wanted);
            fingers[i].rotation = Quaternion.Slerp(Quaternion.identity, turn, grip) * fingers[i].rotation;
        }

        // The front of the model is its -Y side
        Quaternion rotation = Quaternion.LookRotation(across, palm) * Quaternion.Euler(-90f, 0f, 0f);
        float radius = Mathf.Min(lamp.extents.x, lamp.extents.z) * lampScale.x;
        float half = lamp.extents.y * lampScale.y;
        Vector3 middle = hand.position + along * (knuckles * 0.92f) + palm * (radius * 0.8f + 0.012f) + across * (half * 0.3f);
        Vector3 handLampPos = middle - rotation * Vector3.Scale(lamp.center, lampScale);

        flashlightModel.localScale = lampScale;
        flashlightModel.SetPositionAndRotation(handLampPos, rotation);

        if (useFpsLamp && fpsFlashlightModel != null && fpsFlashlightModel.gameObject.activeSelf)
        {
            float t = Mathf.SmoothStep(0f, 1f, grip);
            Vector3 camLampPos = view.transform.TransformPoint(fpsLampLocalPos);
            Quaternion camLampRot = view.transform.rotation * fpsLampLocalRot;
            fpsFlashlightModel.SetPositionAndRotation(
                Vector3.Lerp(camLampPos, handLampPos, t),
                Quaternion.Slerp(camLampRot, rotation, t)
            );
            fpsFlashlightModel.localScale = Vector3.Lerp(fpsLampLocalScale, lampScale, t);
            return;
        }

        // Aim at what is in the middle of the view, a few metres away
        Vector3 front = middle + across * (half + 0.02f);
        Vector3 target = transform.TransformPoint(new Vector3(0f, eyeHeight, 0f)) + transform.rotation * Quaternion.Euler(lampPitch, 0f, 0f) * Vector3.forward * 6f;
        flashlightLight.SetPositionAndRotation(front, Quaternion.LookRotation(target - front));
    }

}
