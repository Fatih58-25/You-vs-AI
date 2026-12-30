using Unity.Netcode;
using UnityEngine;

public class FlashlightController : NetworkBehaviour
{
    public static FlashlightController LocalInstance { get; private set; }

    [Header("References (3rd-Person / World Model)")]
    [SerializeField] private Light flashlightLight;
    [SerializeField] private GameObject flashlightModel;

    [Header("FPS Viewmodel (Only Owner Sees in 1st-Person)")]
    [SerializeField] private GameObject fpsFlashlightModel;
    [SerializeField] private Light fpsFlashlightLight;

    [Header("FPS FOV Compensation")]
    [Tooltip("Keeps the FPS flashlight at the same screen framing and apparent size regardless of camera FOV.")]
    [SerializeField] private bool lockFpsFov = true;
    [Tooltip("The FOV at which you positioned FPS_Flashlight inside Main Camera.")]
    [SerializeField] private float referenceFov = 60f;

    [Header("FPS Look Sway")]
    [SerializeField] private bool enableFpsSway = true;
    [SerializeField] private float lookSwayPosAmount = 0.00016f;
    [SerializeField] private float maxLookSwayPos = 0.045f;
    [SerializeField] private float lookSwayRotAmount = 0.022f;
    [SerializeField] private float maxLookSwayRot = 6f;
    [SerializeField] private float lookSwaySmooth = 10f;

    [Header("FPS Movement Bob")]
    [SerializeField] private bool enableFpsBob = true;
    [SerializeField] private float walkBobFreq = 8.5f;
    [SerializeField] private float sprintBobFreq = 12.5f;
    [SerializeField] private float walkBobPosX = 0.014f;
    [SerializeField] private float walkBobPosY = 0.016f;
    [SerializeField] private float walkBobRotAmount = 1.4f;
    [SerializeField] private float idleBobFreq = 1.6f;
    [SerializeField] private float idleBobAmount = 0.0035f;
    [SerializeField] private float strafeOffsetAmount = 0.018f;
    [SerializeField] private float strafeTiltAmount = 2.2f;
    [SerializeField] private float bobSmooth = 11f;

    [Header("Battery Settings")]
    [SerializeField] private float maxBattery = 100f;
    [SerializeField] private float drainDurationSeconds = 150f;
    [SerializeField] [Range(0.05f, 0.5f)] private float lowBatteryThreshold = 0.25f;

    [Header("Light & Flicker")]
    [SerializeField] private float baseIntensity = 3.2f;
    [SerializeField] private float minLowIntensityFactor = 0.35f;
    [SerializeField] private float flickerSpeed = 14f;

    public NetworkVariable<bool> IsOnNetwork = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<bool> HasFlashlightNetwork = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<bool> IsLowBatteryNetwork = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public bool IsOn => IsOnNetwork.Value;
    public Transform Model => flashlightModel != null ? flashlightModel.transform : null;
    public Transform LightTransform => flashlightLight != null ? flashlightLight.transform : null;
    public Transform FpsModel => fpsFlashlightModel != null ? fpsFlashlightModel.transform : null;

    public bool HasFpsViewModel => fpsFlashlightModel != null;
    public float BatteryPercent => Mathf.Clamp01(currentBattery / maxBattery);
    public bool IsLowBattery => IsOwner ? (BatteryPercent <= lowBatteryThreshold) : IsLowBatteryNetwork.Value;

    private bool isFirstPerson = true;
    private bool isSuppressed = false;
    private bool UseFpsView => IsOwner && isFirstPerson && fpsFlashlightModel != null;
    private Light ActiveLight => (UseFpsView && fpsFlashlightLight != null) ? fpsFlashlightLight : flashlightLight;

    private Renderer[] worldRenderers;
    private float currentBattery;
    private float flickerSeed;
    private InventoryManager inventory;
    private GUIStyle promptStyle;

    // FPS FOV + Motion state
    private Camera ownerCamera;
    private FPSController fpsController;
    private CharacterController characterController;
    private Transform fovRoot;
    private Vector3 fpsBaseLocalPos;
    private Quaternion fpsBaseLocalRot;
    private Vector3 fpsBaseLocalScale;
    private bool hasFpsBasePose;
    private float fpsMinLocalZ;

    private bool hasPrevLook;
    private float prevYaw;
    private float prevPitch;
    private Vector3 currentSwayPos;
    private Vector3 currentSwayRot;

    private float fpsBobPhase;
    private float fpsIdlePhase;
    private Vector3 currentBobPos;
    private Vector3 currentBobRot;
    private bool wasGrounded = true;
    private float lastVerticalVel;
    private float landImpulse;

    void Awake()
    {
        CacheWorldRenderers();
        CacheFpsBasePose();
    }

    private void CacheWorldRenderers()
    {
        if (worldRenderers == null && flashlightModel != null)
            worldRenderers = flashlightModel.GetComponentsInChildren<Renderer>(true);
    }

    private void CacheFpsBasePose()
    {
        if (hasFpsBasePose || fpsFlashlightModel == null) return;
        fpsBaseLocalPos = fpsFlashlightModel.transform.localPosition;
        fpsBaseLocalRot = fpsFlashlightModel.transform.localRotation;
        fpsBaseLocalScale = fpsFlashlightModel.transform.localScale;
        hasFpsBasePose = true;
    }

    public override void OnNetworkSpawn()
    {
        CacheWorldRenderers();
        CacheFpsBasePose();

        flickerSeed = Random.Range(0f, 100f);
        currentBattery = maxBattery;

        IsOnNetwork.OnValueChanged += OnFlashlightStateChanged;
        HasFlashlightNetwork.OnValueChanged += OnHasFlashlightChanged;

        if (IsOwner)
        {
            LocalInstance = this;
            inventory = GetComponent<InventoryManager>();
            fpsController = GetComponent<FPSController>();
            characterController = GetComponent<CharacterController>();
            ownerCamera = GetComponentInChildren<Camera>(true);

            if (inventory != null)
                inventory.OnItemUsed += HandleItemUsed;

            SetupFovRoot();
            ResetFpsMotion();
        }

        ApplyModelState(GetCurrentHasFlashlight());
        ApplyLightState(IsOnNetwork.Value);
    }

    public override void OnNetworkDespawn()
    {
        IsOnNetwork.OnValueChanged -= OnFlashlightStateChanged;
        HasFlashlightNetwork.OnValueChanged -= OnHasFlashlightChanged;

        if (IsOwner && inventory != null)
            inventory.OnItemUsed -= HandleItemUsed;

        if (LocalInstance == this)
            LocalInstance = null;
    }

    private void SetupFovRoot()
    {
        if (fovRoot != null || fpsFlashlightModel == null || ownerCamera == null) return;
        if (fpsFlashlightModel.transform.parent != ownerCamera.transform) return;

        fpsMinLocalZ = MeasureMinLocalZ(fpsFlashlightModel.transform, ownerCamera.transform);

        GameObject rootObj = new GameObject("FPS_Flashlight_FovRoot");
        fovRoot = rootObj.transform;
        fovRoot.SetParent(ownerCamera.transform, false);
        fovRoot.localPosition = Vector3.zero;
        fovRoot.localRotation = Quaternion.identity;
        fovRoot.localScale = Vector3.one;

        fpsFlashlightModel.transform.SetParent(fovRoot, false);
    }

    private static float MeasureMinLocalZ(Transform root, Transform cameraTransform)
    {
        float minZ = float.MaxValue;
        Matrix4x4 toCam = cameraTransform.worldToLocalMatrix;
        MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);

        for (int f = 0; f < filters.Length; f++)
        {
            MeshFilter mf = filters[f];
            if (mf == null || mf.sharedMesh == null) continue;
            Bounds b = mf.sharedMesh.bounds;
            Matrix4x4 m = toCam * mf.transform.localToWorldMatrix;

            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3(
                    (i & 1) == 0 ? -1f : 1f,
                    (i & 2) == 0 ? -1f : 1f,
                    (i & 4) == 0 ? -1f : 1f));
                float z = m.MultiplyPoint3x4(corner).z;
                if (z < minZ) minZ = z;
            }
        }

        return minZ == float.MaxValue ? 0f : minZ;
    }

    private void ResetFpsMotion()
    {
        hasPrevLook = false;
        currentSwayPos = Vector3.zero;
        currentSwayRot = Vector3.zero;
        currentBobPos = Vector3.zero;
        currentBobRot = Vector3.zero;
        landImpulse = 0f;
        lastVerticalVel = 0f;
        wasGrounded = characterController == null || characterController.isGrounded;

        if (fpsFlashlightModel != null && hasFpsBasePose)
        {
            fpsFlashlightModel.transform.SetLocalPositionAndRotation(fpsBaseLocalPos, fpsBaseLocalRot);
            fpsFlashlightModel.transform.localScale = fpsBaseLocalScale;
        }
    }

    private bool GetCurrentHasFlashlight()
    {
        return (IsOwner && inventory != null) ? inventory.HasFlashlight() : HasFlashlightNetwork.Value;
    }

    /// <summary>PlayerCharacter tarafından 1./3. şahıs ve hologram/ölüm/oturma durumlarında çağrılır.</summary>
    public void SetViewState(bool firstPerson, bool suppressed)
    {
        if (isFirstPerson == firstPerson && isSuppressed == suppressed) return;
        isFirstPerson = firstPerson;
        isSuppressed = suppressed;
        ApplyModelState(GetCurrentHasFlashlight());
        ApplyLightState(IsOnNetwork.Value);
    }

    private void OnFlashlightStateChanged(bool previousValue, bool newValue)
    {
        ApplyLightState(newValue);
    }

    private void OnHasFlashlightChanged(bool previousValue, bool newValue)
    {
        ApplyModelState(newValue);
    }

    private void ApplyModelState(bool hasFlashlight)
    {
        CacheWorldRenderers();
        bool visible = hasFlashlight && !isSuppressed;
        bool showFps = UseFpsView;

        if (fpsFlashlightModel != null)
        {
            bool shouldShowFps = showFps && visible;
            bool wasActive = fpsFlashlightModel.activeSelf;
            fpsFlashlightModel.SetActive(shouldShowFps);
            if (shouldShowFps && !wasActive)
                ResetFpsMotion();
        }

        if (flashlightModel != null)
        {
            flashlightModel.SetActive(visible);

            if (worldRenderers != null)
            {
                bool showWorldMesh = !showFps;
                for (int i = 0; i < worldRenderers.Length; i++)
                {
                    if (worldRenderers[i] != null)
                        worldRenderers[i].enabled = showWorldMesh;
                }
            }
        }
    }

    private void ApplyLightState(bool on)
    {
        bool shouldLight = on && !isSuppressed;
        Light active = ActiveLight;

        if (flashlightLight != null && flashlightLight != active)
            flashlightLight.enabled = false;

        if (fpsFlashlightLight != null && fpsFlashlightLight != active)
            fpsFlashlightLight.enabled = false;

        if (active != null)
        {
            active.enabled = shouldLight;
            if (shouldLight) active.intensity = baseIntensity;
        }
    }

    void Update()
    {
        Light active = ActiveLight;
        if (IsOnNetwork.Value && !isSuppressed && active != null)
        {
            UpdateLightIntensity(active);
        }

        if (!IsOwner) return;

        bool hasFlashlight = inventory != null && inventory.HasFlashlight();

        if (hasFlashlight != HasFlashlightNetwork.Value)
        {
            ApplyModelState(hasFlashlight);
            SetHasFlashlightServerRpc(hasFlashlight);
        }

        if (!hasFlashlight)
        {
            if (IsOnNetwork.Value)
                SetFlashlightServerRpc(false);
            return;
        }

        if (!inventory.IsOpen && !GameFlow.InputBlocked && GameRules.LocalIsFree)
        {
            if (Keys.Down(GameKey.Flashlight))
            {
                if (IsOnNetwork.Value)
                    SetFlashlightServerRpc(false);
                else if (currentBattery > 0.1f)
                    SetFlashlightServerRpc(true);
                else
                    Debug.Log("[Flashlight] Pil bitti!");
            }

            if (Keys.Down(GameKey.Reload))
            {
                TryReloadWithKey();
            }
        }

        if (IsOnNetwork.Value)
        {
            float drainPerSec = maxBattery / Mathf.Max(1f, drainDurationSeconds);
            currentBattery = Mathf.Max(0f, currentBattery - drainPerSec * Time.deltaTime);

            if (currentBattery <= 0f)
                SetFlashlightServerRpc(false);
        }

        bool isLowNow = BatteryPercent <= lowBatteryThreshold;
        if (isLowNow != IsLowBatteryNetwork.Value)
            SetLowBatteryServerRpc(isLowNow);
    }

    void LateUpdate()
    {
        if (!IsOwner || !UseFpsView || fpsFlashlightModel == null || !fpsFlashlightModel.activeInHierarchy)
            return;

        if (lockFpsFov) UpdateFpsFovCompensation();
        else if (fovRoot != null) fovRoot.localScale = Vector3.one;

        UpdateFpsMotion();
    }

    private void UpdateFpsFovCompensation()
    {
        if (fovRoot == null || ownerCamera == null) return;

        float currentFov = Mathf.Clamp(ownerCamera.fieldOfView, 30f, 140f);
        float refFov = Mathf.Clamp(referenceFov, 30f, 120f);
        float k = Mathf.Tan(currentFov * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(refFov * 0.5f * Mathf.Deg2Rad);

        float s = 1f;
        if (k > 1f)
        {
            if (fpsMinLocalZ > 0.02f)
            {
                float safeNear = ownerCamera.nearClipPlane + 0.06f;
                float projectedMinZ = fpsMinLocalZ / k;
                if (projectedMinZ < safeNear)
                    s = safeNear / projectedMinZ;
            }
            else
            {
                s = k;
            }
        }

        fovRoot.localScale = new Vector3(s, s, s / k);
    }

    private void UpdateFpsMotion()
    {
        if (!hasFpsBasePose) return;

        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        if (dt <= 0.0001f) return;

        // 1) Look sway (actual camera yaw/pitch delta)
        Vector3 targetSwayPos = Vector3.zero;
        Vector3 targetSwayRot = Vector3.zero;

        if (enableFpsSway && ownerCamera != null)
        {
            float yaw = transform.eulerAngles.y;
            float pitch = fpsController != null ? fpsController.Pitch : ownerCamera.transform.localEulerAngles.x;
            if (fpsController == null && pitch > 180f) pitch -= 360f;

            float deltaYaw = 0f;
            float deltaPitch = 0f;
            if (hasPrevLook)
            {
                deltaYaw = Mathf.DeltaAngle(prevYaw, yaw);
                deltaPitch = pitch - prevPitch;
                if (Mathf.Abs(deltaYaw) > 90f || Mathf.Abs(deltaPitch) > 60f)
                {
                    deltaYaw = 0f;
                    deltaPitch = 0f;
                }
            }
            prevYaw = yaw;
            prevPitch = pitch;
            hasPrevLook = true;

            float yawRate = deltaYaw / dt;
            float pitchRate = deltaPitch / dt;

            targetSwayPos = new Vector3(
                Mathf.Clamp(-yawRate * lookSwayPosAmount, -maxLookSwayPos, maxLookSwayPos),
                Mathf.Clamp(pitchRate * lookSwayPosAmount, -maxLookSwayPos, maxLookSwayPos),
                0f
            );
            targetSwayRot = new Vector3(
                Mathf.Clamp(-pitchRate * lookSwayRotAmount, -maxLookSwayRot, maxLookSwayRot),
                Mathf.Clamp(-yawRate * lookSwayRotAmount, -maxLookSwayRot, maxLookSwayRot),
                Mathf.Clamp(yawRate * lookSwayRotAmount * 0.55f, -maxLookSwayRot, maxLookSwayRot)
            );
        }

        float swayT = 1f - Mathf.Exp(-lookSwaySmooth * dt);
        currentSwayPos = Vector3.Lerp(currentSwayPos, targetSwayPos, swayT);
        currentSwayRot = Vector3.Lerp(currentSwayRot, targetSwayRot, swayT);

        // 2) Walk / Sprint / Crouch / Limp / Idle bob + Strafe tilt + Jump/Land dip
        Vector3 worldVel = characterController != null ? characterController.velocity : Vector3.zero;
        bool grounded = characterController == null || characterController.isGrounded;
        Vector3 flatVel = new Vector3(worldVel.x, 0f, worldVel.z);
        float speed = flatVel.magnitude;
        if (speed > 15f) speed = 0f;

        bool inDanger = PlayerStats.LocalInstance != null && PlayerStats.LocalInstance.IsInDanger;
        bool isMoving = grounded && speed > 0.25f;

        Vector3 targetBobPos = Vector3.zero;
        Vector3 targetBobRot = Vector3.zero;

        if (enableFpsBob)
        {
            if (isMoving)
            {
                float freq = Mathf.Lerp(walkBobFreq * 0.72f, sprintBobFreq, Mathf.InverseLerp(1.8f, 6.2f, speed));
                if (inDanger) freq *= 0.78f;

                fpsBobPhase += dt * freq;
                float amp = Mathf.Lerp(0.65f, 1.4f, Mathf.InverseLerp(2.0f, 6.2f, speed));
                if (inDanger) amp *= 1.35f;

                float bobX = Mathf.Cos(fpsBobPhase * 0.5f) * walkBobPosX * amp;
                float bobY = Mathf.Sin(fpsBobPhase) * walkBobPosY * amp;
                float bobZ = Mathf.Cos(fpsBobPhase) * walkBobPosY * 0.35f * amp;

                if (inDanger)
                {
                    float dip = Mathf.Pow(Mathf.Max(0f, -Mathf.Sin(fpsBobPhase)), 2f);
                    bobY -= dip * walkBobPosY * 0.7f;
                }

                targetBobPos = new Vector3(bobX, bobY, bobZ);
                targetBobRot = new Vector3(
                    Mathf.Sin(fpsBobPhase) * walkBobRotAmount * amp,
                    Mathf.Cos(fpsBobPhase * 0.5f) * walkBobRotAmount * 0.7f * amp,
                    Mathf.Cos(fpsBobPhase * 0.5f) * walkBobRotAmount * 0.9f * amp
                );
            }
            else
            {
                fpsIdlePhase += dt * idleBobFreq;
                targetBobPos = new Vector3(
                    Mathf.Sin(fpsIdlePhase * 0.5f) * idleBobAmount * 0.5f,
                    Mathf.Sin(fpsIdlePhase) * idleBobAmount,
                    0f
                );
                targetBobRot = new Vector3(Mathf.Cos(fpsIdlePhase) * 0.3f, 0f, 0f);
            }

            float strafeSpeed = Vector3.Dot(flatVel, transform.right);
            float strafeNorm = Mathf.Clamp(strafeSpeed / 4f, -1.2f, 1.2f);
            targetBobPos.x -= strafeNorm * strafeOffsetAmount;
            targetBobRot.z += strafeNorm * strafeTiltAmount;

            if (!wasGrounded && grounded && lastVerticalVel < -1.5f)
                landImpulse = Mathf.Clamp(-lastVerticalVel * 0.008f, 0.01f, 0.045f);

            wasGrounded = grounded;
            lastVerticalVel = worldVel.y;
            landImpulse = Mathf.Lerp(landImpulse, 0f, 1f - Mathf.Exp(-9f * dt));

            float airOffsetY = grounded ? 0f : Mathf.Clamp(-worldVel.y * 0.006f, -0.03f, 0.03f);
            targetBobPos.y += airOffsetY - landImpulse;
            targetBobRot.x += landImpulse * 120f;
        }

        float bobT = 1f - Mathf.Exp(-bobSmooth * dt);
        currentBobPos = Vector3.Lerp(currentBobPos, targetBobPos, bobT);
        currentBobRot = Vector3.Lerp(currentBobRot, targetBobRot, bobT);

        // Model'in kendi ekseni farklıysa (ör. -Y ileri bakıyorsa) ekran ekseninde dönmesi için soldan çarpılır
        fpsFlashlightModel.transform.SetLocalPositionAndRotation(
            fpsBaseLocalPos + currentSwayPos + currentBobPos,
            Quaternion.Euler(currentSwayRot + currentBobRot) * fpsBaseLocalRot
        );
        fpsFlashlightModel.transform.localScale = fpsBaseLocalScale;
    }

    private void UpdateLightIntensity(Light targetLight)
    {
        bool low = IsOwner ? (BatteryPercent <= lowBatteryThreshold) : IsLowBatteryNetwork.Value;
        if (!low)
        {
            targetLight.intensity = Mathf.Lerp(targetLight.intensity, baseIntensity, Time.deltaTime * 10f);
            return;
        }

        float lowFactor = IsOwner ? Mathf.InverseLerp(0f, lowBatteryThreshold, BatteryPercent) : 0.4f;
        float dimmedBase = Mathf.Lerp(baseIntensity * minLowIntensityFactor, baseIntensity * 0.85f, lowFactor);

        float noise = Mathf.PerlinNoise(Time.time * flickerSpeed, flickerSeed);
        float flickerMultiplier = noise < 0.22f ? Random.Range(0.15f, 0.5f) : Mathf.Lerp(0.8f, 1.08f, noise);

        targetLight.intensity = dimmedBase * flickerMultiplier;
    }

    private void TryReloadWithKey()
    {
        if (inventory == null) return;

        if (inventory.TryConsumeBattery())
        {
            currentBattery = maxBattery;
            if (IsLowBatteryNetwork.Value) SetLowBatteryServerRpc(false);
            Debug.Log("[Flashlight] Pil değiştirildi (%100).");
        }
        else
        {
            Debug.Log("[Flashlight] Envanterde pil yok!");
        }
    }

    private void HandleItemUsed(int slotIndex, InventorySlot slot)
    {
        if (slot == null || slot.IsEmpty || inventory == null) return;

        string lowerName = slot.item.itemName != null ? slot.item.itemName.ToLowerInvariant() : "";
        bool isBattery = lowerName.Contains("battery") || lowerName.Contains("pil");
        if (!isBattery) return;

        if (!inventory.HasFlashlight())
        {
            Debug.Log("[Flashlight] El fenerin yok!");
            return;
        }

        currentBattery = maxBattery;
        if (IsLowBatteryNetwork.Value) SetLowBatteryServerRpc(false);
        inventory.ConsumeItemAt(slotIndex, 1);
        Debug.Log("[Flashlight] Envanterden pil takıldı (%100).");
    }

    [ServerRpc]
    private void SetFlashlightServerRpc(bool on)
    {
        IsOnNetwork.Value = on;
    }

    [ServerRpc]
    private void SetHasFlashlightServerRpc(bool has)
    {
        HasFlashlightNetwork.Value = has;
    }

    [ServerRpc]
    private void SetLowBatteryServerRpc(bool low)
    {
        IsLowBatteryNetwork.Value = low;
    }

    void OnGUI()
    {
        if (!IsOwner || inventory == null || inventory.IsOpen || !GameRules.LocalIsFree || RulesUI.MatchOver) return;
        if (!inventory.HasFlashlight()) return;

        if (IsLowBattery && inventory.HasBattery())
        {
            if (promptStyle == null)
            {
                promptStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 15,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                promptStyle.normal.textColor = new Color(0.95f, 0.90f, 0.85f, 0.88f);
            }

            Rect r = new Rect(Screen.width * 0.5f - 140f, Screen.height - 62f, 280f, 28f);
            GUI.Label(r, $"[{Keys.Label(GameKey.Reload).ToUpperInvariant()}] Reload Battery", promptStyle);
        }
    }
}
