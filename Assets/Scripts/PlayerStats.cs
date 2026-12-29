using Unity.Netcode;
using UnityEngine;

public class PlayerStats : NetworkBehaviour
{
    public static PlayerStats LocalInstance { get; private set; }

    [Header("Health Settings")]
    [SerializeField] private float maxHealth = 100f;
    [SerializeField] private float defaultHealAmount = 50f;
    [SerializeField] private float lowHealthThreshold = 30f;

    [Header("Stamina Settings")]
    [SerializeField] private float maxStamina = 100f;
    [SerializeField] private float staminaRegenRate = 14f;

    [Header("Consumables")]
    [SerializeField] private float bandageHealAmount = 25f;
    [SerializeField] private float snackHealAmount = 15f;
    [SerializeField] private float energySpeedMultiplier = 1.3f;
    [SerializeField] private float energyDuration = 15f;

    [Header("Blood Vignette (OnGUI)")]
    [SerializeField] private Color bloodColor = new Color(0.55f, 0.02f, 0.02f, 1f);
    [SerializeField] private float maxVignetteAlpha = 0.72f;
    [SerializeField] private float pulseSpeed = 4.2f;

    [Header("Debug / Test")]
    [SerializeField] private bool enableDebugDamageKey = true;
    [SerializeField] private KeyCode debugDamageKey = KeyCode.H;
    [SerializeField] private float debugDamageAmount = 25f;

    public NetworkVariable<float> CurrentHealth = new NetworkVariable<float>(
        100f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>Movement bonus while an energy drink is active, otherwise 1.</summary>
    public float SpeedMultiplier => Time.time < energyUntil ? energySpeedMultiplier : 1f;
    private float energyUntil = -1f;

    private Texture2D dangerTintTex;
    public float CurrentStamina { get; private set; }
    public float MaxHealth => maxHealth;
    public float MaxStamina => maxStamina;
    public bool IsDead => CurrentHealth.Value <= 0f;
    public bool IsInDanger => CurrentHealth.Value > 0f && CurrentHealth.Value <= lowHealthThreshold;


    private InventoryManager inventory;
    private Texture2D bloodVignetteTex;
    private float damageFlashAlpha = 0f;

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            CurrentHealth.Value = maxHealth;
        }

        if (!IsOwner) return;

        LocalInstance = this;
        CurrentStamina = maxStamina;

        inventory = GetComponent<InventoryManager>();
        if (inventory != null)
        {
            inventory.OnItemUsed += HandleItemUsed;
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsOwner && inventory != null)
        {
            inventory.OnItemUsed -= HandleItemUsed;
        }

        if (LocalInstance == this)
            LocalInstance = null;
    }

    void Update()
    {
        if (!IsOwner) return;

        // Smoothly fade the hit flash
        if (damageFlashAlpha > 0f)
        {
            damageFlashAlpha = Mathf.MoveTowards(damageFlashAlpha, 0f, Time.deltaTime * 1.8f);
        }

        // Passive stamina regeneration
        if (CurrentStamina < maxStamina)
        {
            CurrentStamina = Mathf.Min(maxStamina, CurrentStamina + staminaRegenRate * Time.deltaTime);
        }

        // Quick test key to hurt yourself and see the blood effect (turn off later)
        if (enableDebugDamageKey && GameRules.Developing && GameRules.LocalIsFree && Input.GetKeyDown(debugDamageKey) && !GameFlow.InputBlocked)
        {
            TakeDamage(debugDamageAmount);
        }
    }

    public void TakeDamage(float amount)
    {
        if (!IsOwner || amount <= 0f) return;

        damageFlashAlpha = Mathf.Clamp01(damageFlashAlpha + 0.55f);
        ModifyHealthServerRpc(-amount);
    }

    public void Heal(float amount)
    {
        if (!IsOwner || amount <= 0f) return;

        ModifyHealthServerRpc(amount);
    }

    /// <summary>Server only: monsters, traps and everything else that hurts.</summary>
    public void ServerDamage(float amount)
    {
        if (!IsServer || IsDead) return;
        CurrentHealth.Value = Mathf.Clamp(CurrentHealth.Value - amount, 0f, maxHealth);
        if (amount >= 5f) DamageFlashClientRpc();
    }

    [ClientRpc]
    private void DamageFlashClientRpc()
    {
        if (IsOwner) damageFlashAlpha = Mathf.Clamp01(damageFlashAlpha + 0.55f);
    }

    /// <summary>Server only: full health again, for a new match or back in the lobby.</summary>
    public void ResetHealth()
    {
        if (IsServer) CurrentHealth.Value = maxHealth;
    }

    public bool ConsumeStamina(float amount)
    {
        if (CurrentStamina < amount) return false;
        CurrentStamina = Mathf.Max(0f, CurrentStamina - amount);
        return true;
    }

    [ServerRpc]
    private void ModifyHealthServerRpc(float delta)
    {
        CurrentHealth.Value = Mathf.Clamp(CurrentHealth.Value + delta, 0f, maxHealth);
    }

    private void HandleItemUsed(int slotIndex, InventorySlot slot)
    {
        if (slot == null || slot.IsEmpty || inventory == null) return;

        ItemData item = slot.item;
        string lowerName = item.itemName != null ? item.itemName.ToLowerInvariant() : "";

        // Energy drink: full stamina and faster movement for a short time
        if (item.itemType == ItemType.EnergyDrink)
        {
            CurrentStamina = maxStamina;
            energyUntil = Time.time + energyDuration;
            inventory.ConsumeItemAt(slotIndex, 1);
            Debug.Log($"[PlayerStats] Used {item.itemName} (faster for {energyDuration}s).");
            return;
        }

        // Treat any item whose type is Healing/Consumable or name contains aid/med/heal/spray as healing
        bool isHealingItem =
            item.itemType == ItemType.Snack ||
            item.itemType.ToString().ToLowerInvariant().Contains("heal") ||
            lowerName.Contains("aid") ||
            lowerName.Contains("spray") ||
            lowerName.Contains("med") ||
            lowerName.Contains("heal");

        if (!isHealingItem) return;

        // Always usable even if health is full (RE style)
        float healAmount = defaultHealAmount;
        if (lowerName.Contains("kit")) healAmount = 75f;
        else if (lowerName.Contains("spray")) healAmount = 50f;
        else if (lowerName.Contains("bandage")) healAmount = bandageHealAmount;
        else if (item.itemType == ItemType.Snack) healAmount = snackHealAmount;

        Heal(healAmount);
        inventory.ConsumeItemAt(slotIndex, 1);
        Debug.Log($"[PlayerStats] Used {item.itemName} (+{healAmount} HP).");
    }

    public string GetHealthStatusText()
    {
        float hp = CurrentHealth.Value;
        if (hp <= 0f) return "DEAD";
        if (hp <= lowHealthThreshold) return "DANGER";
        if (hp <= maxHealth * 0.65f) return "CAUTION";
        return "FINE";
    }

    public Color GetHealthStatusColor()
    {
        float hp = CurrentHealth.Value;
        if (hp <= lowHealthThreshold) return new Color(0.95f, 0.22f, 0.22f, 1f);
        if (hp <= maxHealth * 0.65f) return new Color(0.95f, 0.78f, 0.22f, 1f);
        return new Color(0.35f, 0.90f, 0.45f, 1f);
    }

        void OnGUI()
    {
        if (!IsOwner) return;

        float hp = CurrentHealth.Value;
        float missingRatio = 1f - Mathf.Clamp01(hp / maxHealth);

        float borderAlpha = 0f;
        float fullScreenTintAlpha = 0f;

        if (IsInDanger)
        {
            // Danger'da kenarlar güçlü ve belirgin yanıp söner, ortaya ise çok hafif kırmızı ton düşer
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * pulseSpeed);
            borderAlpha = Mathf.Lerp(0.70f, 1.0f, pulse);
            fullScreenTintAlpha = Mathf.Lerp(0.06f, 0.16f, pulse);
        }
        else if (missingRatio > 0.05f)
        {
            // Normal hasarda SADECE çerçevede kan lekeleri olur, ekranın ortası tertemiz kalır
            borderAlpha = Mathf.Clamp01(0.35f + missingRatio * 0.65f);
        }

        borderAlpha = Mathf.Clamp01(Mathf.Max(borderAlpha, damageFlashAlpha));
        if (borderAlpha <= 0.01f && fullScreenTintAlpha <= 0.01f) return;

        EnsureBloodTexture();

        Color prev = GUI.color;

        // 1. Sadece Danger'da tüm ekrana çok hafif kırmızı ton
        if (fullScreenTintAlpha > 0.01f)
        {
            GUI.color = new Color(0.55f, 0.02f, 0.02f, fullScreenTintAlpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), dangerTintTex, ScaleMode.StretchToFill, true);
        }

        // 2. Kenarlarda çok belirgin, koyu kırmızı lekeli çerçeve
        if (borderAlpha > 0.01f)
        {
            GUI.color = new Color(1f, 1f, 1f, borderAlpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), bloodVignetteTex, ScaleMode.StretchToFill, true);
        }

        GUI.color = prev;
    }


                private float SmoothRange(float edge0, float edge1, float x)
    {
        float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

     private void EnsureBloodTexture()
    {
        if (dangerTintTex == null)
        {
            dangerTintTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            dangerTintTex.SetPixel(0, 0, Color.white);
            dangerTintTex.Apply();
        }

        if (bloodVignetteTex != null) return;

        int res = 512;
        bloodVignetteTex = new Texture2D(res, res, TextureFormat.RGBA32, false);
        bloodVignetteTex.wrapMode = TextureWrapMode.Clamp;
        bloodVignetteTex.filterMode = FilterMode.Bilinear;

        Color[] pixels = new Color[res * res];
        Vector2 center = new Vector2(0.5f, 0.5f);

        // 1. Katman: İnce, kenara yaslı ve organik RE7 tarzı koyu bordo/kırmızı çerçeve
        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                Vector2 uv = new Vector2(x / (float)(res - 1), y / (float)(res - 1));
                float dist = Vector2.Distance(uv, center) * 2f;
                float boxEdge = Mathf.Max(Mathf.Abs(uv.x - 0.5f), Mathf.Abs(uv.y - 0.5f)) * 2f;

                // Daha ince ve kenara yapışık maske (0.76 içi neredeyse tertemiz)
                float frameDist = Mathf.Max(boxEdge, dist * 0.78f);

                float n1 = Mathf.PerlinNoise(uv.x * 5f + 2.1f, uv.y * 5f + 4.3f);
                float n2 = Mathf.PerlinNoise(uv.x * 13f + 7.7f, uv.y * 13f + 1.9f);
                float organic = (n1 * 0.65f + n2 * 0.35f) - 0.5f;

                // Yumuşak ama organik kenar (sert kesme yok)
                float distortedDist = frameDist + organic * 0.24f;
                float alpha = SmoothRange(0.76f, 1.04f, distortedDist);

                // RE7 rengi: iç kısım siyaha yakın koyu bordo, en dış kenar koyu kan kırmızısı
                float outerFactor = SmoothRange(0.84f, 1.02f, distortedDist);
                Color innerDark = new Color(0.08f, 0.005f, 0.005f, 1f);
                Color outerRed = new Color(0.46f, 0.02f, 0.02f, 1f);
                Color col = Color.Lerp(innerDark, outerRed, outerFactor);
                col.a = alpha * 0.88f;

                pixels[y * res + x] = col;
            }
        }

        // 2. Katman: Kenarlardan içeri doğru dağılmış bağımsız kan damlaları / sıçramalar
        System.Random rng = new System.Random(1337); // Her çalıştırmada aynı güzel dağılım
        int dropCount = 60;

        for (int i = 0; i < dropCount; i++)
        {
            // Rastgele bir kenar yönünde konum seç (ortada çok nadir, kenarlarda yoğun)
            float angle = (float)(rng.NextDouble() * Mathf.PI * 2.0);
            float radius = Mathf.Lerp(0.32f, 0.56f, Mathf.Pow((float)rng.NextDouble(), 0.55f));
            Vector2 dropPos = new Vector2(
                0.5f + Mathf.Cos(angle) * radius * 1.15f,
                0.5f + Mathf.Sin(angle) * radius * 1.0f
            );

            // Bazı damlalar büyük leke, çoğu küçük sıçrama olsun
            bool isLarge = rng.NextDouble() < 0.22;
            float rx = isLarge ? Mathf.Lerp(0.022f, 0.055f, (float)rng.NextDouble()) : Mathf.Lerp(0.004f, 0.018f, (float)rng.NextDouble());
            float ry = rx * Mathf.Lerp(0.65f, 1.7f, (float)rng.NextDouble()); // Hafif sünmüş damla şekli
            float rot = (float)(rng.NextDouble() * Mathf.PI);
            float cosR = Mathf.Cos(rot);
            float sinR = Mathf.Sin(rot);

            float dropOpacity = isLarge
                ? Mathf.Lerp(0.28f, 0.58f, (float)rng.NextDouble())
                : Mathf.Lerp(0.22f, 0.65f, (float)rng.NextDouble());

            Color dropColor = rng.NextDouble() < 0.45
                ? new Color(0.42f, 0.015f, 0.015f, 1f)
                : new Color(0.14f, 0.008f, 0.008f, 1f);

            int minX = Mathf.Clamp(Mathf.FloorToInt((dropPos.x - Mathf.Max(rx, ry) * 1.4f) * res), 0, res - 1);
            int maxX = Mathf.Clamp(Mathf.CeilToInt((dropPos.x + Mathf.Max(rx, ry) * 1.4f) * res), 0, res - 1);
            int minY = Mathf.Clamp(Mathf.FloorToInt((dropPos.y - Mathf.Max(rx, ry) * 1.4f) * res), 0, res - 1);
            int maxY = Mathf.Clamp(Mathf.CeilToInt((dropPos.y + Mathf.Max(rx, ry) * 1.4f) * res), 0, res - 1);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = (x / (float)(res - 1)) - dropPos.x;
                    float dy = (y / (float)(res - 1)) - dropPos.y;

                    // Döndürülmüş elips koordinatı
                    float lx = (dx * cosR - dy * sinR) / rx;
                    float ly = (dx * sinR + dy * cosR) / ry;
                    float d = Mathf.Sqrt(lx * lx + ly * ly);

                    // Kenarlarda hafif pürüzlü damla sınırı
                    float edgeNoise = (Mathf.PerlinNoise(x * 0.15f + i, y * 0.15f) - 0.5f) * 0.25f;
                    float dropAlpha = SmoothRange(1.0f, 0.58f, d + edgeNoise) * dropOpacity;
                    if (dropAlpha <= 0.001f) continue;

                    int idx = y * res + x;
                    Color dst = pixels[idx];
                    float outA = dropAlpha + dst.a * (1f - dropAlpha);
                    if (outA > 0.001f)
                    {
                        Color outCol = (dropColor * dropAlpha + dst * dst.a * (1f - dropAlpha)) / outA;
                        outCol.a = Mathf.Clamp01(outA);
                        pixels[idx] = outCol;
                    }
                }
            }
        }

        bloodVignetteTex.SetPixels(pixels);
        bloodVignetteTex.Apply();
    }




    void OnDestroy()
    {
                if (dangerTintTex != null)
            Destroy(dangerTintTex);

        if (bloodVignetteTex != null)
            Destroy(bloodVignetteTex);
    }
}
