using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(CharacterController))]
public class FPSController : NetworkBehaviour
{
    public static FPSController LocalInstance { get; private set; }

    public enum SprintMode { Hold, Toggle }

    [Header("References")]
    [SerializeField] private Camera playerCamera;
    [SerializeField] private AudioListener audioListener;

    [Header("Movement Settings")]
    [SerializeField] private float walkSpeed = 3.3f;
    [SerializeField] private float sprintSpeed = 6.2f;
    [SerializeField] private float crouchSpeed = 2.0f;
    [SerializeField] private float gravity = -15.0f;
    [Tooltip("Speed upwards, 4.4 is about 65 cm high.")]
    [SerializeField] private float jumpSpeed = 4.4f;
    [SerializeField] private SprintMode sprintMode = SprintMode.Hold;

    [Header("Crouch Settings")]
    [SerializeField] private bool enableCrouch = true;
    [SerializeField] private float standingHeight = 2.0f;
    [SerializeField] private float crouchingHeight = 1.15f;
    [SerializeField] private float crouchTransitionSpeed = 8.0f;

    [Header("Look Settings")]
    [SerializeField] [Range(0.2f, 10.0f)] private float mouseSensitivity = 2.0f;
    [SerializeField] private bool invertY = false;
    [SerializeField] [Range(45f, 89f)] private float maxLookAngle = 85.0f;
    [SerializeField] [Range(55f, 110f)] private float fieldOfView = 75.0f;

    [Header("View Bobbing")]
    [SerializeField] private bool enableViewBobbing = true;
    [SerializeField] [Range(0f, 1.5f)] private float bobIntensity = 1.0f;
    [SerializeField] private float walkBobFrequency = 8.0f;
    [SerializeField] private float sprintBobFrequency = 12.0f;
    [SerializeField] private float bobVerticalAmount = 0.045f;
    [SerializeField] private float bobHorizontalAmount = 0.025f;

    [Header("Strafe Tilt")]
    [SerializeField] private bool enableStrafeTilt = true;
    [SerializeField] [Range(0f, 5f)] private float maxTiltAngle = 1.5f;
    [SerializeField] private float tiltSpeed = 6.0f;

        [Header("Danger / Limp Effect")]
    [SerializeField] private float dangerSpeedMultiplier = 0.6f;
    [SerializeField] private float limpCycleDuration = 1.4f;   
    [SerializeField] private float limpLiftAmount = 0.035f;     
    [SerializeField] private float limpDropAmount = 0.095f;     
    [SerializeField] private float limpTiltAngle = 2.2f;        
    [SerializeField] private float limpSwayNoiseAmount = 0.55f; 

    private float limpPhase = 0f;
    private float limpBlend = 0f;
    private float limpNoiseTime = 0f;
    private float currentStepDuration = 0.85f;
    private float currentStepDipScale = 1f;
    private float currentStepTiltScale = 1f;
    private float currentStepTiltSign = 1f;
    private float currentLimpY = 0f;
    private float currentLimpTilt = 0f;


    private CharacterController controller;
    private Vector3 velocity;
    private float xRotation = 0f;
    private float currentTilt = 0f;
    private float bobTimer = 0f;
    private float limpTimer = 0f;

    private float defaultCamLocalY;
    private float defaultCamLocalX;
    private float targetHeight;
    private float currentCamBaseY;
    private float capsuleBottomY;

    private bool isSprinting = false;
    private bool isCrouching = false;
    private bool isMenuOpen = false;

    public bool IsCrouching => isCrouching;
    /// <summary>In the air after a jump, not just walking down stairs.</summary>
    public bool IsJumping { get; private set; }
    /// <summary>Holograms fly and need no ground.</summary>
    [System.NonSerialized] public bool flying;
    /// <summary>Looking down is positive, in degrees.</summary>
    public float Pitch => xRotation;
    /// <summary>What walking and limping add to the camera position.</summary>
    public Vector3 CameraBob => playerCamera.transform.localPosition - new Vector3(defaultCamLocalX, currentCamBaseY, 0f);
    /// <summary>Top of the capsule, from the player's origin.</summary>
    public float CapsuleTop => controller.center.y + controller.height * 0.5f;
    private static bool IsDead => PlayerStats.LocalInstance != null && PlayerStats.LocalInstance.IsDead;

    // --- Getters for Pause Menu ---
    public float MouseSensitivity => mouseSensitivity;
    public bool InvertY => invertY;
    public float FieldOfView => fieldOfView;
    public bool EnableViewBobbing => enableViewBobbing;
    public float BobIntensity => bobIntensity;
    public bool EnableStrafeTilt => enableStrafeTilt;
    public SprintMode CurrentSprintMode => sprintMode;

    public override void OnNetworkSpawn()
    {
        controller = GetComponent<CharacterController>();

        if (playerCamera == null)
            playerCamera = GetComponentInChildren<Camera>(true);

        if (audioListener == null && playerCamera != null)
            audioListener = playerCamera.GetComponent<AudioListener>();

        if (!IsOwner)
        {
            if (playerCamera != null) playerCamera.enabled = false;
            if (audioListener != null) audioListener.enabled = false;
            return;
        }

        LocalInstance = this;

        // Remember bottom of the capsule so crouch/stand keeps feet pinned to the ground
        capsuleBottomY = controller.center.y - (controller.height * 0.5f);
        standingHeight = controller.height;

        if (playerCamera != null)
        {
            playerCamera.enabled = true;
            playerCamera.fieldOfView = fieldOfView;
            defaultCamLocalY = playerCamera.transform.localPosition.y;
            defaultCamLocalX = playerCamera.transform.localPosition.x;
            currentCamBaseY = defaultCamLocalY;
        }

        if (audioListener != null)
            audioListener.enabled = true;

        targetHeight = standingHeight;
        SetCursorLocked(true);
    }

    void Update()
    {
        if (!IsOwner) return;

        HandleCrouch();

        if (!isMenuOpen)
        {
            HandleLook();
            HandleMove();
            HandleViewBobAndTilt();
        }
    }

    void HandleLook()
    {
        if (Cursor.lockState != CursorLockMode.Locked) return;

        float mouseX = Input.GetAxis("Mouse X") * mouseSensitivity;
        float mouseY = Input.GetAxis("Mouse Y") * mouseSensitivity * (invertY ? -1f : 1f);

        xRotation -= mouseY;
        xRotation = Mathf.Clamp(xRotation, -maxLookAngle, maxLookAngle);

        transform.Rotate(Vector3.up * mouseX);
    }

    void HandleCrouch()
    {
        if (!enableCrouch) return;

        if (!isMenuOpen && !IsDead && (Keys.Down(GameKey.Crouch) || (Input.GetKeyDown(KeyCode.LeftControl) && !Keys.IsUsed(KeyCode.LeftControl))))
        {
            isCrouching = !isCrouching;
            if (isCrouching) isSprinting = false;
        }

        targetHeight = isCrouching ? crouchingHeight : standingHeight;
        float newHeight = Mathf.Lerp(controller.height, targetHeight, Time.deltaTime * crouchTransitionSpeed);

        // Snap cleanly once very close to avoid endless micro-adjustments
        if (Mathf.Abs(newHeight - targetHeight) < 0.005f)
            newHeight = targetHeight;

        controller.height = newHeight;

        // Shift center Y so the bottom stays locked to the floor when standing back up
        Vector3 center = controller.center;
        center.y = capsuleBottomY + (newHeight * 0.5f);
        controller.center = center;

        float heightDelta = standingHeight - newHeight;
        currentCamBaseY = defaultCamLocalY - (heightDelta * 0.9f);
    }

    /// <summary>Where the keys want to go right now, zero while standing. Also set while something is in the way.</summary>
    public Vector3 WantedWay { get; private set; }

#if UNITY_EDITOR
    /// <summary>For tests: walks without a keyboard.</summary>
    public static Vector2? testInput;
    public static bool testSprint;
#endif

    void HandleMove()
    {
        if (controller.isGrounded && velocity.y < 0f)
        {
            velocity.y = -2f;
            IsJumping = false;
            if (Keys.Down(GameKey.Jump) && !isCrouching && !IsDead && !flying)
            {
                velocity.y = jumpSpeed;
                IsJumping = true;
            }
        }
        // Head against the ceiling
        if (velocity.y > 0f && (controller.collisionFlags & CollisionFlags.Above) != 0) velocity.y = 0f;

        float inputX = Keys.Axis(GameKey.Left, GameKey.Right);
        float inputZ = Keys.Axis(GameKey.Back, GameKey.Forward);
#if UNITY_EDITOR
        if (testInput.HasValue) (inputX, inputZ) = (testInput.Value.x, testInput.Value.y);
#endif
        if (IsDead) inputX = inputZ = 0f;
        bool isMoving = inputX != 0f || inputZ != 0f;

        bool inDanger = PlayerStats.LocalInstance != null && PlayerStats.LocalInstance.IsInDanger;

        // Disable sprinting completely while in Danger state
        if (inDanger)
        {
            isSprinting = false;
        }
        else if (sprintMode == SprintMode.Hold)
        {
            isSprinting = Keys.Held(GameKey.Sprint) && isMoving && !isCrouching;
        }
        else
        {
            if (Keys.Down(GameKey.Sprint) && !isCrouching)
                isSprinting = !isSprinting;
            if (!isMoving)
                isSprinting = false;
        }

#if UNITY_EDITOR
        if (testInput.HasValue) isSprinting = testSprint;
#endif
        float baseSpeed = isCrouching ? crouchSpeed : (isSprinting ? sprintSpeed : walkSpeed);
        float currentSpeed = inDanger ? baseSpeed * dangerSpeedMultiplier : baseSpeed;
        if (PlayerStats.LocalInstance != null) currentSpeed *= PlayerStats.LocalInstance.SpeedMultiplier;

        Vector3 moveDir = (transform.right * inputX + transform.forward * inputZ).normalized;
        WantedWay = moveDir;
        controller.Move(moveDir * currentSpeed * Time.deltaTime);

        velocity.y += gravity * Time.deltaTime;
        controller.Move(velocity * Time.deltaTime);
    }

        void HandleViewBobAndTilt()
    {
        if (playerCamera == null) return;

        float inputX = Keys.Axis(GameKey.Left, GameKey.Right);
        float inputZ = Keys.Axis(GameKey.Back, GameKey.Forward);
        bool isMoving = controller.isGrounded && (Mathf.Abs(inputX) > 0.1f || Mathf.Abs(inputZ) > 0.1f);
        bool inDanger = PlayerStats.LocalInstance != null && PlayerStats.LocalInstance.IsInDanger;

        Vector3 targetCamPos = new Vector3(defaultCamLocalX, currentCamBaseY, playerCamera.transform.localPosition.z);
        float targetTilt = enableStrafeTilt ? (-inputX * maxTiltAngle) : 0f;

        // Smooth blend in/out so limp never snaps abruptly
        float desiredBlend = (inDanger && isMoving) ? 1f : 0f;
        limpBlend = Mathf.MoveTowards(limpBlend, desiredBlend, Time.deltaTime * 3.5f);

        if (limpBlend > 0.001f)
        {
            bobTimer = 0f;
            float speedFactor = isCrouching ? 0.78f : 1f;
            limpNoiseTime += Time.deltaTime * 0.9f;
            limpPhase += (Time.deltaTime * speedFactor) / Mathf.Max(0.3f, currentStepDuration);

            if (limpPhase >= 1f)
            {
                limpPhase -= 1f;
                // Slight organic variation for every single step
                currentStepDuration = limpCycleDuration * Random.Range(0.9f, 1.12f);
                currentStepDipScale = Random.Range(0.8f, 1.2f);
                currentStepTiltScale = Random.Range(0.55f, 1.15f);
                // Mostly leans toward the injured side (right), occasionally slight opposite shift
                currentStepTiltSign = Random.value < 0.78f ? -1f : 0.45f;
            }

            // Asymmetric vertical curve:
            // 0.00 - 0.58: slow heavy rise (putting weight on good leg)
            // 0.58 - 0.74: sudden sharp drop (like stepping down a stair)
            // 0.74 - 1.00: heavy settle back toward baseline
            float rawY = 0f;
            float dropImpact = 0f;

            if (limpPhase < 0.58f)
            {
                float t = limpPhase / 0.58f;
                rawY = Mathf.SmoothStep(0f, limpLiftAmount, t);
            }
            else if (limpPhase < 0.74f)
            {
                float t = (limpPhase - 0.58f) / 0.16f;
                float sharpDrop = t * t * t; // Accelerates sharply downward
                rawY = Mathf.Lerp(limpLiftAmount, -limpDropAmount * currentStepDipScale, sharpDrop);
                dropImpact = sharpDrop;
            }
            else
            {
                float t = (limpPhase - 0.74f) / 0.26f;
                rawY = Mathf.Lerp(-limpDropAmount * currentStepDipScale, 0f, Mathf.SmoothStep(0f, 1f, t));
                dropImpact = 1f - t;
            }

            // Subtle non-repeating horizontal drift via Perlin noise
            float noiseDrift = (Mathf.PerlinNoise(limpNoiseTime, 3.7f) - 0.5f) * 2f * limpSwayNoiseAmount;
            float rawTilt = (dropImpact * limpTiltAngle * currentStepTiltScale * currentStepTiltSign) + noiseDrift;

            currentLimpY = Mathf.Lerp(currentLimpY, rawY, Time.deltaTime * 18f);
            currentLimpTilt = Mathf.Lerp(currentLimpTilt, rawTilt, Time.deltaTime * 18f);

            targetCamPos.y += currentLimpY * limpBlend;
            targetTilt += currentLimpTilt * limpBlend;
        }
        else
        {
            limpPhase = 0f;
            currentLimpY = Mathf.Lerp(currentLimpY, 0f, Time.deltaTime * 10f);
            currentLimpTilt = Mathf.Lerp(currentLimpTilt, 0f, Time.deltaTime * 10f);

            if (enableViewBobbing && isMoving && bobIntensity > 0f)
            {
                float freq = isSprinting ? sprintBobFrequency : walkBobFrequency;
                if (isCrouching) freq *= 0.65f;

                bobTimer += Time.deltaTime * freq;
                float offsetY = Mathf.Sin(bobTimer) * bobVerticalAmount * bobIntensity;
                float offsetX = Mathf.Cos(bobTimer * 0.5f) * bobHorizontalAmount * bobIntensity;

                targetCamPos.y += offsetY;
                targetCamPos.x += offsetX;
            }
            else
            {
                bobTimer = 0f;
            }
        }

        playerCamera.transform.localPosition = Vector3.Lerp(playerCamera.transform.localPosition, targetCamPos, Time.deltaTime * 14f);

        currentTilt = Mathf.Lerp(currentTilt, targetTilt, Time.deltaTime * tiltSpeed);
        playerCamera.transform.localRotation = Quaternion.Euler(xRotation, 0f, currentTilt);
    }


    // --- Public API for In-Game Settings UI ---

    public void SetMouseSensitivity(float value) => mouseSensitivity = Mathf.Clamp(value, 0.2f, 10.0f);
    public void SetInvertY(bool enabled) => invertY = enabled;
    public void SetFieldOfView(float fov)
    {
        fieldOfView = Mathf.Clamp(fov, 55f, 110f);
        if (playerCamera != null) playerCamera.fieldOfView = fieldOfView;
    }
    public void SetViewBobbing(bool enabled) => enableViewBobbing = enabled;
    public void SetBobIntensity(float intensity) => bobIntensity = Mathf.Clamp(intensity, 0f, 1.5f);
    public void SetStrafeTilt(bool enabled) => enableStrafeTilt = enabled;
    public void SetSprintMode(int modeIndex) => sprintMode = (SprintMode)Mathf.Clamp(modeIndex, 0, 1);

    public void SetMenuOpen(bool open)
    {
        isMenuOpen = open;
        SetCursorLocked(!open);
    }

    public void SetCursorLocked(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }

    public void Teleport(Vector3 targetPosition, Quaternion targetRotation)
    {
        if (controller == null)
            controller = GetComponent<CharacterController>();

        bool wasEnabled = controller.enabled;
        controller.enabled = false;

        transform.position = targetPosition;
        transform.rotation = Quaternion.Euler(0f, targetRotation.eulerAngles.y, 0f);
        // Otherwise the others see the player glide through the house
        if (IsSpawned && IsOwner && TryGetComponent(out Unity.Netcode.Components.NetworkTransform net))
            net.Teleport(transform.position, transform.rotation, transform.localScale);

        velocity = Vector3.zero;
        IsJumping = false;
        xRotation = 0f;
        currentTilt = 0f;
        bobTimer = 0f;
                limpPhase = 0f;
        limpBlend = 0f;
        currentLimpY = 0f;
        currentLimpTilt = 0f;


        if (playerCamera != null)
            playerCamera.transform.localRotation = Quaternion.identity;

        controller.enabled = wasEnabled;
    }
}
