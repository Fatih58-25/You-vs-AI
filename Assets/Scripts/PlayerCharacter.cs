using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The visible body of a player: shows the model picked in the lobby and plays the matching animation.
/// Every client works that out for itself from movement, health and flashlight, so hardly anything goes over the network.
/// For the own player it also places the camera: at the eyes of the body.
/// Only in the lobby it can also be behind it (key View, or while dancing).
/// </summary>
[DefaultExecutionOrder(-50)]
public class PlayerCharacter : NetworkBehaviour
{
    public static PlayerCharacter Local { get; private set; }

    [SerializeField] private Renderer placeholder;
    [SerializeField] private Camera view;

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

    private static readonly int Speed = Animator.StringToHash("Speed");
    private const int FlashlightLayer = 1;

    private FPSController controller;
    private PlayerStats stats;
    private FlashlightController flashlight;
    private Transform flashlightModel, flashlightLight;

    private int shown = -1;
    private Animator animator;
    private Transform hand, head;
    private readonly Transform[] fingers = new Transform[12]; // index to little finger, three joints each
    private readonly List<Renderer> renderers = new List<Renderer>();

    private Vector3 lastPosition, velocity;
    private string state;
    private float bodyYaw;
    private int dance = -1;
    private float danceEnds;
    private Vector3 danceStart;

    private bool thirdPerson;
    private bool danceFromBehind; // the view while dancing, starts behind the body every time
    private bool cameraMoved;
    private float eyeHeight;
    private Pose viewPose;
    private Bounds lamp; // of the flashlight model, in its own space
    private Vector3 lampScale;
    private float lampPitch;

    public override void OnNetworkSpawn()
    {
        if (IsOwner)
        {
            Local = this;
            view.nearClipPlane = 0.05f; // the own body is close to the eyes
        }
        controller = GetComponent<FPSController>();
        stats = GetComponent<PlayerStats>();
        flashlight = GetComponent<FlashlightController>();
        flashlightModel = flashlight.Model;
        flashlightLight = flashlight.LightTransform;
        lampScale = flashlightModel.localScale * flashlightInHandScale;
        lamp = MeasureLamp();
        lastPosition = transform.position;
    }

    public override void OnNetworkDespawn()
    {
        if (Local == this) Local = null;
    }

    // --- Dancing ---

    /// <summary>0 = top of the wheel, 1 = right, 2 = bottom, 3 = left.</summary>
    public void Dance(int index)
    {
        if (IsOwner && !stats.IsDead) DanceServerRpc(index);
    }

    [ServerRpc]
    private void DanceServerRpc(int index) => DanceClientRpc(index);

    [ClientRpc]
    private void DanceClientRpc(int index)
    {
        if (animator == null || index < 0 || index > 3) return;
        dance = index;
        danceStart = transform.position;
        danceEnds = float.MaxValue; // set as soon as the length is known
        danceFromBehind = true;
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

        bool bagOpen = InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen;
        if (!IsOwner || InMatch || GameFlow.MenuOpen || bagOpen || !Keys.Down(GameKey.View)) return;
        if (dance >= 0) danceFromBehind = !danceFromBehind;
        else thirdPerson = !thirdPerson;
    }

    void LateUpdate()
    {
        if (!IsSpawned) return;
        if (IsOwner && crouching.Value != controller.IsCrouching) crouching.Value = controller.IsCrouching;
        if (IsOwner && Mathf.Abs(pitch.Value - controller.Pitch) > 1.5f) pitch.Value = controller.Pitch;

        ShowPickedModel();
        if (animator == null) return;

        MeasureVelocity();
        UpdateDance();
        Animate();

        if (IsOwner) PlaceCamera();
        HoldFlashlight();
    }

    private static bool InMatch => MatchManager.Instance != null && MatchManager.Instance.CurrentState == MatchManager.MatchState.Playing;

    private void ShowPickedModel()
    {
        LobbyManager lobby = LobbyManager.Instance;
        if (lobby == null || !lobby.TryGet(OwnerClientId, out LobbyManager.Player player)) return;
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
        for (int i = 0; i < fingers.Length; i++) fingers[i] = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal + i);
        eyeHeight = transform.InverseTransformPoint(EyePoint).y;
        // The camera follows the head, so the body has to move even when it is out of sight
        if (IsOwner) animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        body.GetComponentsInChildren(true, renderers);
        state = null;
        dance = -1;
        placeholder.enabled = false;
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
        if ((transform.position - danceStart).sqrMagnitude > 0.1f || crouching.Value || stats.IsDead || Time.time > danceEnds) dance = -1;
    }

    private void Animate()
    {
        float speed = velocity.magnitude;
        bool moving = speed > 0.4f;
        bool hasFlashlight = flashlight.HasFlashlightNetwork.Value;

        string next;
        float pace = 0f;
        if (stats.IsDead) next = "Die";
        else if (dance >= 0) next = "Dance" + dance;
        else if (crouching.Value) (next, pace) = moving ? ("Sneak", sneakPace) : ("SneakIdle", 0f);
        else if (!moving) next = "Idle";
        else if (stats.IsInDanger) (next, pace) = ("Injured", injuredPace);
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
        animator.SetFloat(Speed, pace > 0f ? direction * Mathf.Clamp(speed / pace, 0.5f, 2f) : 1f);

        if (next != state)
        {
            if (state == null) animator.Play(next, 0);
            else animator.CrossFadeInFixedTime(next, blendSeconds, 0);
            state = next;
        }

        // The right arm holds the flashlight (taken from "Texting And Walking"), whatever the legs do
        float holding = hasFlashlight && dance < 0 && !stats.IsDead ? 1f : 0f;
        animator.SetLayerWeight(FlashlightLayer, Mathf.MoveTowards(animator.GetLayerWeight(FlashlightLayer), holding, Time.deltaTime * 5f));
    }

    // --- Camera of the own player ---

    private Vector3 EyePoint => head.position + (head.right * eyes.x + head.up * eyes.y + head.forward * eyes.z) * animator.transform.localScale.x;

    private void PlaceCamera()
    {
        cameraMoved = true;
        viewPose = new Pose(view.transform.localPosition, view.transform.localRotation);
        bool behind = !InMatch && (dance >= 0 ? danceFromBehind : thirdPerson);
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
        body.localPosition = Vector3.down;
        Vector3 eye = transform.InverseTransformPoint(EyePoint);
        eyeHeight = Mathf.Lerp(eyeHeight, Mathf.Clamp(eye.y, -0.75f, controller.CapsuleTop - 0.1f), Time.deltaTime * 6f);
        float down = Mathf.Max(0f, -(viewPose.rotation * Vector3.forward).y);
        Vector3 position = new Vector3(0f, eyeHeight, 0.08f + 0.12f * down);
        // Instead the body moves so that its eyes are where the camera is
        body.localPosition += new Vector3(-eye.x, stats.IsDead ? 0f : Mathf.Min(0f, position.y - eye.y), 0.08f - eye.z);
        // Lying on the floor the neck would be right in front of the camera, so move the body away towards its feet
        if (stats.IsDead) body.localPosition += transform.InverseTransformDirection(body.forward) * (0.35f * Mathf.InverseLerp(0.4f, -0.7f, eyeHeight));
        view.transform.localPosition = position + controller.CameraBob;
        // Dead: the head falls to the side
        if (stats.IsDead) view.transform.localRotation = viewPose.rotation * Quaternion.Euler(0f, 0f, 70f * Mathf.InverseLerp(0.4f, -0.7f, eyeHeight));
    }

    private void LookFromBehind()
    {
        animator.transform.localPosition = Vector3.down;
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
        float grip = animator.GetLayerWeight(FlashlightLayer);

        // From the little finger to the index finger, that is where the flashlight points
        Vector3 across = (fingers[0].position - fingers[9].position).normalized;
        // The hand goes along as far as a wrist can, the light all the way
        lampPitch = IsOwner ? controller.Pitch : Mathf.Lerp(lampPitch, pitch.Value, Time.deltaTime * 12f);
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
        flashlightModel.localScale = lampScale;
        flashlightModel.SetPositionAndRotation(middle - rotation * Vector3.Scale(lamp.center, lampScale), rotation);
        // Aim at what is in the middle of the view, a few metres away
        Vector3 front = middle + across * (half + 0.02f);
        Vector3 target = transform.TransformPoint(new Vector3(0f, eyeHeight, 0f)) + transform.rotation * Quaternion.Euler(lampPitch, 0f, 0f) * Vector3.forward * 6f;
        flashlightLight.SetPositionAndRotation(front, Quaternion.LookRotation(target - front));
    }
}
