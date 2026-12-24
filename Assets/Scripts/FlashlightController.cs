using Unity.Netcode;
using UnityEngine;

public class FlashlightController : NetworkBehaviour
{
    public static FlashlightController LocalInstance { get; private set; }

    [Header("References")]
    [SerializeField] private Light flashlightLight;
    [SerializeField] private GameObject flashlightModel;

    [Header("Controls")]
    [SerializeField] private KeyCode toggleKey = KeyCode.F;
    [SerializeField] private KeyCode reloadKey = KeyCode.R;

    [Header("Battery Settings")]
    [SerializeField] private float maxBattery = 100f;
    [SerializeField] private float drainDurationSeconds = 150f;
    [SerializeField] [Range(0.05f, 0.5f)] private float lowBatteryThreshold = 0.25f;

    [Header("Light & Flicker")]
    [SerializeField] private float baseIntensity = 3.2f;
    [SerializeField] private float minLowIntensityFactor = 0.35f;
    [SerializeField] private float flickerSpeed = 14f;

    [Header("Sway (Opsiyonel Model)")]
    [SerializeField] private bool enableSway = true;
    [SerializeField] private float swayAmount = 0.015f;
    [SerializeField] private float swaySmooth = 8f;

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
    public float BatteryPercent => Mathf.Clamp01(currentBattery / maxBattery);
    public bool IsLowBattery => IsOwner ? (BatteryPercent <= lowBatteryThreshold) : IsLowBatteryNetwork.Value;

    private float currentBattery;
    private float flickerSeed;
    private Vector3 defaultModelLocalPos;
    private InventoryManager inventory;
    private GUIStyle promptStyle;

    public override void OnNetworkSpawn()
    {
        flickerSeed = Random.Range(0f, 100f);
        currentBattery = maxBattery;

        if (flashlightModel != null)
            defaultModelLocalPos = flashlightModel.transform.localPosition;

        IsOnNetwork.OnValueChanged += OnFlashlightStateChanged;
        HasFlashlightNetwork.OnValueChanged += OnHasFlashlightChanged;

        // Tüm oyuncularda başlangıç durumunu uygula
        ApplyModelState(HasFlashlightNetwork.Value);
        ApplyLightState(IsOnNetwork.Value);

        if (!IsOwner) return;

        LocalInstance = this;
        inventory = GetComponent<InventoryManager>();
        if (inventory != null)
        {
            inventory.OnItemUsed += HandleItemUsed;
        }
    }

    public override void OnNetworkDespawn()
    {
        IsOnNetwork.OnValueChanged -= OnFlashlightStateChanged;
        HasFlashlightNetwork.OnValueChanged -= OnHasFlashlightChanged;

        if (IsOwner && inventory != null)
        {
            inventory.OnItemUsed -= HandleItemUsed;
        }

        if (LocalInstance == this)
            LocalInstance = null;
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
        if (flashlightModel != null)
            flashlightModel.SetActive(hasFlashlight);
    }

    private void ApplyLightState(bool on)
    {
        if (flashlightLight != null)
        {
            flashlightLight.enabled = on;
            if (on) flashlightLight.intensity = baseIntensity;
        }
    }

    void Update()
    {
        // Işık titremesi ve kısılması TÜM oyuncularda çalışsın
        if (IsOnNetwork.Value && flashlightLight != null)
        {
            UpdateLightIntensity();
        }

        if (!IsOwner) return;

        bool hasFlashlight = inventory != null && inventory.HasFlashlight();

        // Feneri aldığında veya bıraktığında diğer oyunculara bildir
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

        // Envanter açıkken F / R kısayollarını engelle
        if (!inventory.IsOpen)
        {
            if (Input.GetKeyDown(toggleKey))
            {
                if (IsOnNetwork.Value)
                {
                    SetFlashlightServerRpc(false);
                }
                else if (currentBattery > 0.1f)
                {
                    SetFlashlightServerRpc(true);
                }
                else
                {
                    Debug.Log("[Flashlight] Pil bitti!");
                }
            }

            if (Input.GetKeyDown(reloadKey))
            {
                TryReloadWithKey();
            }
        }

        // Pil tüketimi (sadece sahibi hesaplar)
        if (IsOnNetwork.Value)
        {
            float drainPerSec = maxBattery / Mathf.Max(1f, drainDurationSeconds);
            currentBattery = Mathf.Max(0f, currentBattery - drainPerSec * Time.deltaTime);

            if (currentBattery <= 0f)
            {
                SetFlashlightServerRpc(false);
            }
        }

        // Düşük pil durumunu ağa bildir (diğer oyuncular da titremeyi görsün)
        bool isLowNow = BatteryPercent <= lowBatteryThreshold;
        if (isLowNow != IsLowBatteryNetwork.Value)
        {
            SetLowBatteryServerRpc(isLowNow);
        }

        // Opsiyonel: elde duran fener modeli için hafif gecikmeli dönüş (sway)
        if (enableSway && flashlightModel != null && flashlightModel.activeSelf && !inventory.IsOpen)
        {
            float mx = Mathf.Clamp(Input.GetAxis("Mouse X"), -2f, 2f);
            float my = Mathf.Clamp(Input.GetAxis("Mouse Y"), -2f, 2f);
            Vector3 targetPos = defaultModelLocalPos + new Vector3(-mx * swayAmount, -my * swayAmount, 0f);
            flashlightModel.transform.localPosition = Vector3.Lerp(flashlightModel.transform.localPosition, targetPos, Time.deltaTime * swaySmooth);
        }
    }

    private void UpdateLightIntensity()
    {
        bool low = IsOwner ? (BatteryPercent <= lowBatteryThreshold) : IsLowBatteryNetwork.Value;
        if (!low)
        {
            flashlightLight.intensity = Mathf.Lerp(flashlightLight.intensity, baseIntensity, Time.deltaTime * 10f);
            return;
        }

        float lowFactor = IsOwner ? Mathf.InverseLerp(0f, lowBatteryThreshold, BatteryPercent) : 0.4f;
        float dimmedBase = Mathf.Lerp(baseIntensity * minLowIntensityFactor, baseIntensity * 0.85f, lowFactor);

        float noise = Mathf.PerlinNoise(Time.time * flickerSpeed, flickerSeed);
        float flickerMultiplier = noise < 0.22f ? Random.Range(0.15f, 0.5f) : Mathf.Lerp(0.8f, 1.08f, noise);

        flashlightLight.intensity = dimmedBase * flickerMultiplier;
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
        if (!IsOwner || inventory == null || inventory.IsOpen) return;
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
            GUI.Label(r, "[R] Reload Battery", promptStyle);
        }
    }
}
