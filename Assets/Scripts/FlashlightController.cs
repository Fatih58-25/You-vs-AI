using Unity.Netcode;
using UnityEngine;

public class FlashlightController : NetworkBehaviour
{
    public static FlashlightController LocalInstance { get; private set; }

    [Header("References")]
    [SerializeField] private Light flashlightLight;
    [SerializeField] private GameObject flashlightModel; // Opsiyonel: kameranın önündeki fener 3D modeli

    [Header("Controls")]
    [SerializeField] private KeyCode toggleKey = KeyCode.F;
    [SerializeField] private KeyCode reloadKey = KeyCode.R;

    [Header("Battery Settings")]
    [SerializeField] private float maxBattery = 100f;
    [SerializeField] private float drainDurationSeconds = 150f; // 150 sn = 2.5 dakika sürekli kullanım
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

    public bool IsOn => IsOnNetwork.Value;
    public float BatteryPercent => Mathf.Clamp01(currentBattery / maxBattery);
    public bool IsLowBattery => BatteryPercent <= lowBatteryThreshold;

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
        if (!IsOwner) return;

        bool hasFlashlight = inventory != null && inventory.HasFlashlight();

        // Feneri bıraktıysa veya envanterde yoksa ışığı ve modeli kapat
        if (flashlightModel != null)
            flashlightModel.SetActive(hasFlashlight);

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

        // Pil tüketimi ve düşük pil titreme efekti
        if (IsOnNetwork.Value)
        {
            float drainPerSec = maxBattery / Mathf.Max(1f, drainDurationSeconds);
            currentBattery = Mathf.Max(0f, currentBattery - drainPerSec * Time.deltaTime);

            if (currentBattery <= 0f)
            {
                SetFlashlightServerRpc(false);
            }
            else if (flashlightLight != null)
            {
                UpdateLightIntensity();
            }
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
        if (!IsLowBattery)
        {
            flashlightLight.intensity = Mathf.Lerp(flashlightLight.intensity, baseIntensity, Time.deltaTime * 10f);
            return;
        }

        // Pil %25 altına inince kademeli kısılma + organik titreme (flicker)
        float lowFactor = Mathf.InverseLerp(0f, lowBatteryThreshold, BatteryPercent);
        float dimmedBase = Mathf.Lerp(baseIntensity * minLowIntensityFactor, baseIntensity * 0.85f, lowFactor);

        float noise = Mathf.PerlinNoise(Time.time * flickerSpeed, flickerSeed);
        float flickerMultiplier = noise < 0.22f ? Random.Range(0.15f, 0.5f) : Mathf.Lerp(0.8f, 1.08f, noise);

        flashlightLight.intensity = dimmedBase * flickerMultiplier;
    }

    private void TryReloadWithKey()
    {
        if (inventory == null) return;

        // Outlast mantığı: pil tam doluyken bile R basarsan 1 pil harcanıp boşa gider
        if (inventory.TryConsumeBattery())
        {
            currentBattery = maxBattery;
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

        // Fener varsa pili harca ve şarjı %100 yap (tam dolu olsa bile boşa gider)
        if (!inventory.HasFlashlight())
        {
            Debug.Log("[Flashlight] El fenerin yok!");
            return;
        }

        currentBattery = maxBattery;
        inventory.ConsumeItemAt(slotIndex, 1);
        Debug.Log("[Flashlight] Envanterden pil takıldı (%100).");
    }

    [ServerRpc]
    private void SetFlashlightServerRpc(bool on)
    {
        IsOnNetwork.Value = on;
    }

    void OnGUI()
    {
        if (!IsOwner || inventory == null || inventory.IsOpen) return;
        if (!inventory.HasFlashlight()) return;

        // Sadece pil azken ve envanterde pil varken sade bir uyarı göster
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
