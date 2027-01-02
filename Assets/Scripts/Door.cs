using UnityEngine;

/// <summary>
/// Two-way door with always-on colliders, continuous body-push physics
/// and slow, heavy self-closing. Opens away from the player with E or
/// dynamically as the player leans/walks into it.
/// </summary>
public class Door : MonoBehaviour, IInteractable
{
    [Header("Set up by the house import tool")]
    public int index;
    public Transform[] leaves = new Transform[0];
    public float[] openAngles = new float[0];
    [Tooltip("Where the E indicator appears, in local space of the first leaf.")]
    public Vector3 handleLocal;

    [Header("Rules")]
    [Tooltip("Locked doors cannot be used at all.")]
    public bool locked;
    [Tooltip("Can only be opened from the inside (start chambers).")]
    public bool openFromInsideOnly;
    public Vector3 insideDirection = Vector3.forward;
    [Tooltip("Closes by itself after this many seconds. 0 = uses default slow close.")]
    public float autoCloseSeconds;
    [Tooltip("Show the floating E prompt on this door.")]
    public bool showIndicator = false;

    [Header("Body Push Physics")]
    public bool allowBodyPush = true;
    [Tooltip("How close the player must be to start pushing the door.")]
    public float pushStartDistance = 1.15f;
    [Tooltip("How far into the doorway the player moves to reach full open.")]
    public float pushFullRange = 0.95f;
    [Tooltip("How fast the door responds while being physically pushed.")]
    public float pushSensitivity = 0.9f;
    [Tooltip("Virtual push speed used while the player presses movement keys against the closed collider.")]
    public float bodyPushInputSpeed = 1.8f;
    [Tooltip("Wait time after stopping/stepping back before a partially pushed door slowly closes.")]
    public float pushCloseDelay = 0.55f;

    [Header("Slow Close & Spring Feel")]
    [Tooltip("Auto-close delay for doors opened with E (when autoCloseSeconds is 0).")]
    public float defaultAutoCloseSeconds = 4.0f;
    [Tooltip("Spring stiffness when opening with E or pushing.")]
    public float springStiffness = 24f;
    [Tooltip("Damping when opening with E (higher = heavier, less bounce).")]
    public float springDamping = 9.5f;
    [Tooltip("Stiffness when slowly closing on its own.")]
    public float slowCloseStiffness = 4.5f;
    [Tooltip("Damping when slowly closing on its own.")]
    public float slowCloseDamping = 4.8f;
    [Tooltip("Max angular speed while slowly closing (lower = heavier, slower).")]
    public float maxSlowCloseSpeed = 0.45f;

    public bool IsOpen { get; private set; }
    public bool IsMoving => Mathf.Abs(currentProgress - targetProgress) > 0.002f || Mathf.Abs(angularVelocity) > 0.008f;

    // Nobody gets stuck in a door: it waits for whoever stands in its way, and while it swings one can walk through the leaf
    private const float BodyRadius = 0.3f, LeafHalf = 0.05f, SoftFrom = 0.3f;
    private Vector3[] closedArms; // from the hinge to the free edge
    private Collider[] leafColliders;
    private bool passable;

    private Quaternion[] closedRotations;
    private Vector3 center;
    private Vector3 positiveSwingNormal = Vector3.forward;

    // Physics state: currentProgress in [-1, 1] (0 = closed, +1 / -1 = fully open)
    private float currentProgress;
    private float targetProgress;
    private float angularVelocity;
    private int currentDirSign = 1;

    // Continuous push & auto-close state
    private bool isBeingPushed;
    private bool isSlowClosing;
    private bool usingRemotePush;
    private bool hasLocalPushToSync;
    private float releaseTimer;
    private float openIdleTimer;
    private float lastPushSyncTime = -10f;
    private float lastSyncedProgress;
    private float lastOpenRequestTime = -10f;
    private float pushSoundCooldown = -10f;

    private float slamAt = -1f, slamFrom;
    /// <summary>Flies open and shut again in one go.</summary>
    public const float SlamSeconds = 0.42f;

    private Vector3 lastLocalPlayerPos;
    private bool hasLastPlayerPos;
    private AudioSource audioSource;

    void Awake()
    {
        closedRotations = new Quaternion[leaves.Length];
        for (int i = 0; i < leaves.Length; i++)
            closedRotations[i] = leaves[i].rotation;
        closedArms = new Vector3[leaves.Length];
        var colliders = new System.Collections.Generic.List<Collider>();
        for (int i = 0; i < leaves.Length; i++)
        {
            Vector3 arm = (leaves[i].GetComponent<Renderer>().bounds.center - leaves[i].position) * 2f;
            arm.y = 0f;
            closedArms[i] = arm;
            colliders.AddRange(leaves[i].GetComponentsInChildren<Collider>(true));
        }
        leafColliders = colliders.ToArray();

        if (leaves.Length > 0)
        {
            Bounds all = leaves[0].GetComponent<Renderer>().bounds;
            foreach (Transform leaf in leaves) all.Encapsulate(leaf.GetComponent<Renderer>().bounds);
            Middle = all.center;
            if (leaves[0].name.StartsWith("Kammer_")) Chamber = int.Parse(leaves[0].name.Substring(7, 2)) - 1;

            float sampleAngle = (openAngles.Length > 0 && Mathf.Abs(openAngles[0]) > 0.01f) ? openAngles[0] : 90f;
            Vector3 toCenter = Middle - leaves[0].position;
            toCenter.y = 0f;
            if (toCenter.sqrMagnitude > 0.0001f)
            {
                Vector3 swung = Quaternion.AngleAxis(sampleAngle, Vector3.up) * toCenter;
                Vector3 delta = swung - toCenter;
                delta.y = 0f;
                positiveSwingNormal = delta.sqrMagnitude > 0.0001f ? delta.normalized : leaves[0].forward;
            }
            else
            {
                positiveSwingNormal = leaves[0].forward;
            }
        }

        center = leaves.Length > 0 ? leaves[0].TransformPoint(handleLocal) : transform.position;
    }

    public Vector3 Center => center;
    /// <summary>Middle of the closed door.</summary>
    public Vector3 Middle { get; private set; }
    /// <summary>Number of the start chamber behind this door, -1 for all other doors.</summary>
    public int Chamber { get; private set; } = -1;

    public Vector3 GetIndicatorWorldPosition()
    {
        return leaves.Length > 0 ? leaves[0].TransformPoint(handleLocal) : transform.position;
    }

    public bool CanInteract(GameObject interactor)
    {
        if (locked) return false;
        if (DoorManager.Instance == null || !DoorManager.Instance.IsSpawned) return false;

        GameRules rules = GameRules.Instance;
        // The dead stay in their chamber
        if (Chamber >= 0 && !GameRules.LocalIsFree && rules.TryGetLocal(out GameRules.Seat dead) && !dead.alive) return false;
        if (Chamber >= 0 && rules != null && rules.TryGetLocal(out GameRules.Seat me))
        {
            if (me.role == GameRules.Role.Hacked || me.role == GameRules.Role.Hologram || rules.CurrentPhase == GameRules.Phase.Escape)
                return me.chamber == Chamber && rules.CurrentPhase == GameRules.Phase.Escape && !IsOpen;
        }

        if (openFromInsideOnly)
        {
            if (IsOpen) return false;
            return Vector3.Dot(interactor.transform.position - center, insideDirection) > 0f;
        }
        return true;
    }

    public void Interact(GameObject interactor)
    {
        if (!CanInteract(interactor)) return;
        RulesUI.Learned(3);

        isBeingPushed = false;
        isSlowClosing = false;
        usingRemotePush = false;
        hasLocalPushToSync = false;
        openIdleTimer = 0f;

        int dirSign = ComputeDirectionAwayFrom(interactor.transform.position);
        DoorManager.Instance.RequestToggle(index, dirSign);
    }

    public void SetOpen(bool open, bool instant)
    {
        SetOpen(open, currentDirSign, instant);
    }

    /// <summary>By the AI: every door of the house at the same moment.</summary>
    public void Slam(float delay)
    {
        slamAt = Time.time + delay;
        slamFrom = currentProgress;
    }

    private bool UpdateSlam()
    {
        if (slamAt < 0f) return false;
        float t = (Time.time - slamAt) / SlamSeconds;
        if (t < 0f) return true;
        float wide = 0.9f * (Mathf.Abs(slamFrom) > 0.1f ? Mathf.Sign(slamFrom) : currentDirSign);
        currentProgress = t < 0.55f ? Mathf.Lerp(slamFrom, wide, Mathf.Sin(t / 0.55f * Mathf.PI * 0.5f)) : wide * (1f - Mathf.Pow(Mathf.Clamp01((t - 0.55f) / 0.45f), 2f));
        if (t >= 1f)
        {
            slamAt = -1f;
            currentProgress = targetProgress = angularVelocity = 0f;
            IsOpen = isBeingPushed = isSlowClosing = usingRemotePush = hasLocalPushToSync = false;
        }
        ApplyPose();
        return true;
    }

    public void SetOpen(bool open, int directionSign, bool instant)
    {
        if (slamAt >= 0f && !instant)
        {
            IsOpen = open;
            return;
        }
        slamAt = -1f;
        IsOpen = open;
        isBeingPushed = false;
        usingRemotePush = false;
        hasLocalPushToSync = false;

        if (open)
        {
            currentDirSign = directionSign < 0 ? -1 : 1;
            targetProgress = currentDirSign;
            isSlowClosing = false;
            openIdleTimer = 0f;
        }
        else
        {
            targetProgress = 0f;
            isSlowClosing = !instant;
        }

        if (instant)
        {
            currentProgress = targetProgress;
            angularVelocity = 0f;
            isSlowClosing = false;
            ApplyPose();
        }
        else
        {
            PlaySound();
        }
    }

    /// <summary>Called on remote clients when another player is physically pushing the door.</summary>
    public void ApplyRemotePush(float progress)
    {
        if (IsOpen) return;
        usingRemotePush = true;
        hasLocalPushToSync = false;
        targetProgress = Mathf.Clamp(progress, -1.05f, 1.05f);
        releaseTimer = pushCloseDelay;
        isSlowClosing = Mathf.Abs(progress) < 0.001f && Mathf.Abs(currentProgress) > 0.003f;
    }

    private int ComputeDirectionAwayFrom(Vector3 playerPosition)
    {
        Vector3 toDoor = Middle - playerPosition;
        toDoor.y = 0f;
        return Vector3.Dot(toDoor, positiveSwingNormal) >= 0f ? 1 : -1;
    }

    private void PlaySound()
    {
        if (DoorManager.Instance == null) return;
        AudioClip clip = DoorManager.Instance.GetDoorSound(audioSource != null ? audioSource.clip : null);
        if (clip == null) return;

        if (audioSource == null)
        {
            audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 1f;
            audioSource.dopplerLevel = 0f;
            audioSource.rolloffMode = AudioRolloffMode.Linear;
            audioSource.minDistance = 1.5f;
            audioSource.maxDistance = 16f;
        }

        float variation = Mathf.Repeat(index * 0.618034f, 1f);
        float pitch = Mathf.Lerp(0.84f, 1.16f, variation);
        if (leaves.Length > 1) pitch *= 0.88f;
        if (!IsOpen && !isBeingPushed) pitch *= 1.05f;
        audioSource.pitch = pitch;
        audioSource.volume = Mathf.Lerp(0.75f, 1f, Mathf.Repeat(index * 0.381966f, 1f)) * DoorManager.Instance.doorVolume;
        audioSource.clip = clip;
        audioSource.Play();
    }

    // --- Who is in the way? ---

    /// <summary>Would a leaf at this angle stand inside somebody? extra: a little more room around the body.</summary>
    private bool Touches(Vector3 body, float progress, float extra)
    {
        if (Mathf.Abs(body.y - Middle.y) > 1.6f) return false;
        for (int i = 0; i < leaves.Length; i++)
        {
            Vector3 arm = Quaternion.AngleAxis((i < openAngles.Length ? openAngles[i] : 90f) * progress, Vector3.up) * closedArms[i], way = body - leaves[i].position;
            way.y = 0f;
            float along = Mathf.Clamp01(Vector3.Dot(way, arm) / Mathf.Max(0.01f, arm.sqrMagnitude));
            if ((way - arm * along).magnitude < BodyRadius + LeafHalf + extra) return true;
        }
        return false;
    }

    /// <summary>Somebody stands where the door would go through while it closes.</summary>
    private bool SomebodyInTheWay()
    {
        foreach (PlayerCharacter body in PlayerCharacter.All)
        {
            if (body == null || (body.transform.position - Middle).sqrMagnitude > 9f) continue;
            // Nobody can see a hologram, so a door must not give it away
            if (body != PlayerCharacter.Local && GameRules.Instance != null && GameRules.Instance.TryGet(body.Identity, out GameRules.Seat seat) && !seat.LooksActive) continue;
            for (int step = 0; step <= 6; step++)
                if (Touches(body.transform.position, currentProgress * step / 6f, 0.04f)) return true;
        }
        return false;
    }

    /// <summary>A leaf that is clearly open or moving never pushes the own player around. It is solid again when it rests and nobody is inside it.</summary>
    private void UpdatePassable()
    {
        FPSController player = FPSController.LocalInstance;
        if (player == null || leaves.Length == 0) return;
        Vector3 body = player.transform.position;
        if ((body - Middle).sqrMagnitude > 16f) return;
        bool resting = !IsMoving && !isBeingPushed && !usingRemotePush;
        bool now = slamAt >= 0f || (Mathf.Abs(currentProgress) > SoftFrom && !resting) || Touches(body, currentProgress, passable ? 0.02f : -0.03f);
        // Again every time: Unity forgets it when the player was teleported
        if (!now && !passable) return;
        passable = now;
        Collider own = player.GetComponent<CharacterController>();
        foreach (Collider leaf in leafColliders) if (leaf != null && leaf.enabled && leaf.gameObject.activeInHierarchy && own.enabled) Physics.IgnoreCollision(own, leaf, now);
    }

    void Update()
    {
        UpdatePassable();
        if (UpdateSlam()) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        UpdateBodyPush(dt);
        UpdateAutoClose(dt);

        // On the way shut and somebody steps in: stays where it is until the way is free
        if (isSlowClosing && Mathf.Abs(currentProgress) > 0.02f && SomebodyInTheWay())
        {
            isSlowClosing = false;
            targetProgress = currentProgress;
            angularVelocity = 0f;
            usingRemotePush = true;
            releaseTimer = 0.35f;
        }

        if (!IsMoving) return;

        float stiffness = isSlowClosing ? slowCloseStiffness : springStiffness;
        float damping = isSlowClosing ? slowCloseDamping : springDamping;

        float displacement = targetProgress - currentProgress;
        float accel = (displacement * stiffness) - (angularVelocity * damping);
        angularVelocity += accel * dt;

        if (isSlowClosing)
            angularVelocity = Mathf.Clamp(angularVelocity, -maxSlowCloseSpeed, maxSlowCloseSpeed);

        currentProgress += angularVelocity * dt;
        currentProgress = Mathf.Clamp(currentProgress, -1.06f, 1.06f);

        if (!isBeingPushed && Mathf.Abs(targetProgress) < 0.001f &&
            Mathf.Abs(currentProgress) < 0.003f && Mathf.Abs(angularVelocity) < 0.01f)
        {
            currentProgress = 0f;
            targetProgress = 0f;
            angularVelocity = 0f;
            isSlowClosing = false;
            usingRemotePush = false;
            hasLocalPushToSync = false;
        }
        else if (!isBeingPushed && Mathf.Abs(targetProgress - currentProgress) < 0.003f && Mathf.Abs(angularVelocity) < 0.01f)
        {
            currentProgress = targetProgress;
            angularVelocity = 0f;
        }

        ApplyPose();
    }

    private void UpdateBodyPush(float dt)
    {
        if (!allowBodyPush || locked || IsOpen || FPSController.LocalInstance == null || GameFlow.InputBlocked)
        {
            hasLastPlayerPos = false;
            HandlePushReleased(dt);
            return;
        }

        // Prevent spamming RequestOpen during the brief network round-trip
        if (Time.unscaledTime - lastOpenRequestTime < 0.6f)
        {
            hasLastPlayerPos = false;
            return;
        }

        Vector3 playerPos = FPSController.LocalInstance.transform.position;
        Vector3 velocity = Vector3.zero;
        if (hasLastPlayerPos && dt > 0.0001f)
            velocity = (playerPos - lastLocalPlayerPos) / dt;
        lastLocalPlayerPos = playerPos;
        hasLastPlayerPos = true;

        // Ignore players on another floor
        if (Mathf.Abs(playerPos.y - Middle.y) > 1.6f)
        {
            HandlePushReleased(dt);
            return;
        }

        Vector3 flatToDoor = Middle - playerPos;
        flatToDoor.y = 0f;
        float dist = flatToDoor.magnitude;

        if (dist > pushStartDistance)
        {
            HandlePushReleased(dt);
            return;
        }

        if (!CanInteract(FPSController.LocalInstance.gameObject))
        {
            HandlePushReleased(dt);
            return;
        }

        velocity.y = 0f;
        Vector3 dirToDoor = dist > 0.001f ? flatToDoor / dist : Vector3.forward;
        // In the doorway every way out is the right one, the door must not turn around in the middle
        bool inside = Mathf.Abs(currentProgress) > 0.15f && Touches(playerPos, 0f, 0.1f);
        if (inside) dirToDoor = FPSController.LocalInstance.WantedWay.sqrMagnitude > 0.01f ? FPSController.LocalInstance.WantedWay.normalized : velocity.normalized;
        float speedTowardDoor = Vector3.Dot(velocity, dirToDoor);

        // Also read movement input so pushing still advances the door while blocked by its collider
        Vector3 desiredDir = FPSController.LocalInstance.WantedWay;
        desiredDir.y = 0f;
        float inputTowardDoor = desiredDir.sqrMagnitude > 0.01f
            ? Vector3.Dot(desiredDir.normalized, dirToDoor)
            : 0f;

        bool pushingWithBody = speedTowardDoor > 0.08f || (dist <= pushStartDistance * 0.9f && inputTowardDoor > 0.35f);

        if (pushingWithBody)
        {
            if (!isBeingPushed)
            {
                isBeingPushed = true;
                isSlowClosing = false;
                usingRemotePush = false;
                hasLocalPushToSync = true;

                if (Mathf.Abs(currentProgress) < 0.08f)
                {
                    currentDirSign = ComputeDirectionAwayFrom(playerPos);
                }
                else
                {
                    // Resume smoothly from the current angle instead of jumping
                    targetProgress = currentProgress;
                }

                if (Time.unscaledTime - pushSoundCooldown > 1.0f)
                {
                    pushSoundCooldown = Time.unscaledTime;
                    PlaySound();
                }
            }

            releaseTimer = pushCloseDelay;

            float effectiveSpeed = Mathf.Max(speedTowardDoor, inputTowardDoor * bodyPushInputSpeed);
            float pushDelta = (effectiveSpeed / Mathf.Max(0.25f, pushFullRange)) * pushSensitivity * dt;
            // A door that is already open a good bit opens further to the same side, whoever comes
            int pushDir = Mathf.Abs(currentProgress) > 0.2f ? (currentProgress > 0f ? 1 : -1) : ComputeDirectionAwayFrom(playerPos);

            if (Mathf.Abs(targetProgress) < 0.08f)
                currentDirSign = pushDir;

            targetProgress = Mathf.Clamp(targetProgress + pushDir * pushDelta, -1f, 1f);
            SyncPushIfNeeded(targetProgress, false);

            if (Mathf.Abs(targetProgress) >= 0.92f && DoorManager.Instance != null)
            {
                currentDirSign = targetProgress >= 0f ? 1 : -1;
                isBeingPushed = false;
                hasLocalPushToSync = false;
                lastOpenRequestTime = Time.unscaledTime;
                RulesUI.Learned(3);
                DoorManager.Instance.RequestOpen(index, currentDirSign);
            }
        }
        else
        {
            HandlePushReleased(dt);
        }
    }

    private void HandlePushReleased(float dt)
    {
        if (isBeingPushed)
        {
            releaseTimer -= dt;
            if (releaseTimer <= 0f && SomebodyInTheWay()) releaseTimer = 0.35f;
            if (releaseTimer <= 0f)
            {
                isBeingPushed = false;
                targetProgress = 0f;
                isSlowClosing = true;
                if (hasLocalPushToSync)
                {
                    hasLocalPushToSync = false;
                    SyncPushIfNeeded(0f, true);
                }
            }
        }
        else if (usingRemotePush)
        {
            releaseTimer -= dt;
            if (releaseTimer <= 0f && SomebodyInTheWay()) releaseTimer = 0.35f;
            if (releaseTimer <= 0f)
            {
                usingRemotePush = false;
                targetProgress = 0f;
                isSlowClosing = true;
            }
        }
    }

    private void UpdateAutoClose(float dt)
    {
        if (!IsOpen || isBeingPushed) return;

        float delay = autoCloseSeconds > 0f ? autoCloseSeconds : defaultAutoCloseSeconds;
        if (delay <= 0f) return;

        openIdleTimer += dt;
        if (openIdleTimer >= delay && SomebodyInTheWay()) openIdleTimer = delay - 0.5f;
        if (openIdleTimer >= delay)
        {
            openIdleTimer = 0f;
            if (DoorManager.Instance != null && DoorManager.Instance.IsServer)
            {
                DoorManager.Instance.SetOpen(index, false);
            }
        }
    }

    private void SyncPushIfNeeded(float progress, bool force)
    {
        if (DoorManager.Instance == null || !DoorManager.Instance.IsSpawned) return;
        if (!force)
        {
            if (Time.unscaledTime - lastPushSyncTime < 0.08f) return;
            if (Mathf.Abs(progress - lastSyncedProgress) < 0.03f) return;
        }

        lastPushSyncTime = Time.unscaledTime;
        lastSyncedProgress = progress;
        DoorManager.Instance.RequestPushProgress(index, progress);
    }

    private void ApplyPose()
    {
        for (int i = 0; i < leaves.Length; i++)
        {
            float angle = (i < openAngles.Length ? openAngles[i] : 90f) * currentProgress;
            leaves[i].rotation = Quaternion.AngleAxis(angle, Vector3.up) * closedRotations[i];
        }
    }
}
