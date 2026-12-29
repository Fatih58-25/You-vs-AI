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

    void Awake()
    {
        CacheWorldRenderers();
    }

    private void CacheWorldRenderers()
    {
        if (worldRenderers == null && flashlightModel != null)
            worldRenderers = flashlightModel.GetComponentsInChildren<Renderer>(true);
    }

    public override void OnNetworkSpawn()
    {
        CacheWorldRenderers();

        flickerSeed = Random.Range(0f, 100f);
        currentBattery = maxBattery;

        IsOnNetwork.OnValueChanged += OnFlashlightStateChanged;
        HasFlashlightNetwork.OnValueChanged += OnHasFlashlightChanged;

        if (IsOwner)
        {
            LocalInstance = this;
            inventory = GetComponent<InventoryManager>();
            if (inventory != null)
                inventory.OnItemUsed += HandleItemUsed;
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
            fpsFlashlightModel.SetActive(showFps && visible);

        if (flashlightModel != null)
        {
            flashlightModel.SetActive(visible);

            // FPS modundayken kendi gövdemizin gölgesi zaten kapalı olduğu için el fenerinin renderer'larını gizle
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
