using System;
using Unity.Netcode;
using UnityEngine;

[Serializable]
public class InventorySlot
{
    public ItemData item;
    public int amount;

    public bool IsEmpty => item == null || amount <= 0;

    public void Clear()
    {
        item = null;
        amount = 0;
    }
}
    

public class InventoryManager : NetworkBehaviour
{

    
    public static InventoryManager LocalInstance { get; private set; }

    public const int SlotCount = 8;

    [Header("Controls")]

    [Header("Slot Layout (RE2 Style)")]
    [SerializeField] private float slotSize = 84f;
    [SerializeField] private float slotSpacing = 8f;
    [SerializeField] private float quickSlotSize = 76f;
    [SerializeField] private float quickSlotGap = 10f;

    [Header("Drop Settings")]
    [SerializeField] private float dropForwardDistance = 1.2f;
    [SerializeField] private float dropHeightOffset = 0.6f;

    [Header("Pickup 3D Preview Settings")]
    [SerializeField] private int previewResolution = 512;
    [SerializeField] private Vector3 previewRotation = new Vector3(18f, 35f, 0f);
    [SerializeField] private Vector3 previewStageOffset = new Vector3(0f, -500f, 0f);

        [Header("Pickup Placement Visuals")]
    [SerializeField] private float pickupPreviewSize = 420f;
    [SerializeField] private float centerRevealSize = 540f;
    [SerializeField] private float slideAnimSpeed = 7f;
    [SerializeField] private Color hoverRedGlowColor = new Color(0.95f, 0.18f, 0.18f, 1f);

        [Header("3D Inspect Settings")]
    [SerializeField] private float inspectRotateSpeed = 0.45f;
    [SerializeField] private float inspectZoomSpeed = 0.35f;
    [SerializeField] private float inspectMinZoomFactor = 0.55f;
    [SerializeField] private float inspectMaxZoomFactor = 2.2f;

    // 3D inspect camera state
    private float inspectBaseDistance = 1f;
    private float inspectCurrentDistance = 1f;
    private bool isDraggingInspect = false;
    private float inspectRevealProgress = 0f;

        private ItemData modernPreviewItem = null;
    private bool isDraggingModernPreview = false;

        [Header("Quick-Slot HUD Popup (Legacy)")]
    [SerializeField] private float quickHudScale = 0.68f;
    [SerializeField] private float quickHudOffsetX = 95f;  
    [SerializeField] private float quickHudOffsetY = 115f;
    [SerializeField] private float quickHudHoldDuration = 1.6f;
    [SerializeField] private float quickHudFadeInSpeed = 12f;
    [SerializeField] private float quickHudFadeOutSpeed = 2.8f;

    private float quickHudAlpha = 0f;
    private float quickHudTimer = 0f;
    private Texture2D mouseWheelIconTex;


    private bool IsModernMode => DisplaySettings.Instance != null &&
        DisplaySettings.Instance.CurrentInventoryStyle == DisplaySettings.InventoryStyle.Modern;


    private Vector2 lastInspectMousePos;


    // Pickup reveal animation state
    private enum PickupAnimStage { None, CenterReveal, SlidingToLeft }
    private PickupAnimStage pickupStage = PickupAnimStage.None;
    private float revealProgress = 0f; // 0 -> 1 rising into center
    private float slideProgress = 0f;  // 0 (center) -> 1 (left side)


    [Header("Colors")]
    [SerializeField] private Color overlayColor = new Color(0.06f, 0.06f, 0.07f, 0.72f);
    [SerializeField] private Color slotBgColor = new Color(0.11f, 0.11f, 0.12f, 0.88f);
    [SerializeField] private Color slotBorderColor = new Color(0.45f, 0.45f, 0.47f, 0.85f);
    [SerializeField] private Color selectedBorderColor = new Color(0.95f, 0.94f, 0.90f, 1f);
    [SerializeField] private Color moveBorderColor = new Color(0.95f, 0.78f, 0.25f, 1f);
    [SerializeField] private Color menuBgColor = new Color(0.10f, 0.10f, 0.11f, 0.94f);
    [SerializeField] private Color menuHoverColor = new Color(0.28f, 0.28f, 0.29f, 0.95f);

    public bool IsOpen { get; private set; }
    public int SelectedSlotIndex { get; private set; } = -1;
    public InventorySlot[] Slots => slots;

    public event Action<bool> OnInventoryToggled;
    public event Action<int, InventorySlot> OnItemUsed;

    private InventorySlot[] slots = new InventorySlot[SlotCount];

    // State
    private int hoveredSlot = -1;
    private int contextMenuSlot = -1;
    private int movingFromSlot = -1;
    private bool isInspecting = false;

    // Pending pickup placement state
    private bool isPlacingPickup = false;
    private ItemData pendingItem;
    private int pendingAmount;
    private NetworkObject pendingWorldObject;

    // 3D pickup preview state
    private RenderTexture previewRT;
    private GameObject previewStageRoot;
    private Camera previewCamera;
    private GameObject previewInstance;

    // Procedural textures
    private Texture2D whiteTex;
    private Texture2D crossTex;
    private Texture2D cursorArrowTex;

    private Texture2D softGlowBorderTex;
    private Texture2D rightFadeTex;

    private Vector2 currentArrowPos;
    private bool arrowPosInitialized = false;

    // GUI styles
    private GUIStyle titleStyle;
    private GUIStyle typeStyle;
    private GUIStyle descStyle;
    private GUIStyle slotFallbackTextStyle;
    private GUIStyle countStyle;
    private GUIStyle badgeStyle;
    private GUIStyle menuItemStyle;
    private GUIStyle hintStyle;
    private GUIStyle inspectHeaderStyle;
    private GUIStyle promptStyle;
    private GUIStyle previewNameStyle;

    // Cursor backup
    private CursorLockMode prevLockMode;
    private bool prevCursorVisible;

    void Awake()
    {
        for (int i = 0; i < SlotCount; i++)
            slots[i] = new InventorySlot();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;
            return;
        }

        LocalInstance = this;
    }

    public override void OnNetworkDespawn()
    {
        if (LocalInstance == this)
            LocalInstance = null;

        CleanupPreview();
    }

    void Update()
    {
        if (!IsOwner) return;
                if (isPlacingPickup)
        {
            if (pickupStage == PickupAnimStage.CenterReveal)
            {
                revealProgress = Mathf.MoveTowards(revealProgress, 1f, Time.unscaledDeltaTime * slideAnimSpeed * 0.7f);

                if (revealProgress >= 0.9f && (Keys.Down(GameKey.Interact) || Input.GetMouseButtonDown(0)))
                {
                    pickupStage = PickupAnimStage.SlidingToLeft;
                }
            }
            else if (pickupStage == PickupAnimStage.SlidingToLeft)
            {
                slideProgress = Mathf.MoveTowards(slideProgress, 1f, Time.unscaledDeltaTime * slideAnimSpeed);
            }
        }


        // Menu, lobby or loading screen: ignore the inventory keys
        if (GameFlow.InputBlocked || !GameRules.LocalIsFree) return;

        // Toggle inventory with Tab
        if (Keys.Down(GameKey.Bag))
        {
            if (isInspecting)
            {
                isInspecting = false;
                CleanupPreview();
            }
            else if (isPlacingPickup)
            {
                CancelPendingPickup();
            }
            else
            {
                SetInventoryOpen(!IsOpen);
            }
        }


                    for (int i = 0; i < 4; i++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1 + i))
                {
                    SelectedSlotIndex = i;
                    TriggerQuickHud();
                }
            }


        // Quick-select keys 1-8 (works both when open and during gameplay)
        for (int i = 0; i < SlotCount; i++)
        {
            if (Input.GetKeyDown(KeyCode.Alpha1 + i))
            {
                if (!slots[i].IsEmpty)
                {
                    SelectedSlotIndex = i;
                    contextMenuSlot = -1;
                    if (!IsOpen)
                    {
                        Debug.Log($"[Inventory] Quick-selected slot {i + 1}: {slots[i].item.itemName}");
                    }
                }
            }
        }

                // Envanter kapalıyken Legacy modda 1-4 veya fare tekerleği ile hızlı geçiş + HUD popup
        if (!IsOpen && !IsModernMode)
        {
            for (int i = 0; i < 4; i++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1 + i) && !slots[i].IsEmpty)
                {
                    TriggerQuickHud();
                }
            }

            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f)
            {
                CycleQuickSlot(scroll > 0f ? -1 : 1);
            }
        }

        // Quick-Slot HUD fade in / hold / fade out
        if (IsOpen || IsModernMode)
        {
            quickHudAlpha = 0f;
            quickHudTimer = 0f;
        }
        else if (quickHudTimer > 0f)
        {
            quickHudTimer -= Time.unscaledDeltaTime;
            quickHudAlpha = Mathf.MoveTowards(quickHudAlpha, 1f, Time.unscaledDeltaTime * quickHudFadeInSpeed);
        }
        else if (quickHudAlpha > 0f)
        {
            quickHudAlpha = Mathf.MoveTowards(quickHudAlpha, 0f, Time.unscaledDeltaTime * quickHudFadeOutSpeed);
        }

        if (!IsOpen) return;

                if (IsModernMode && !isPlacingPickup && !isInspecting)
        {
            ItemData desiredItem = (SelectedSlotIndex >= 0 && SelectedSlotIndex < SlotCount && !slots[SelectedSlotIndex].IsEmpty)
                ? slots[SelectedSlotIndex].item
                : null;

            if (desiredItem != modernPreviewItem)
            {
                if (desiredItem != null)
                    BuildPreviewForItem(desiredItem);
                else
                    CleanupPreview();
            }

            if (Input.GetKeyDown(KeyCode.R))
                ResetInspectTransform();
        }


                if (isInspecting)
        {
            inspectRevealProgress = Mathf.MoveTowards(inspectRevealProgress, 1f, Time.unscaledDeltaTime * slideAnimSpeed * 0.75f);
            if (Input.GetKeyDown(KeyCode.R))
            {
                ResetInspectTransform();
            }
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                isInspecting = false;
                CleanupPreview();
            }
            return;
        }

        // Close context menu or move mode with Escape
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            if (contextMenuSlot != -1)
                contextMenuSlot = -1;
            else if (movingFromSlot != -1)
                movingFromSlot = -1;
            else if (isPlacingPickup)
                CancelPendingPickup();
            else
                SetInventoryOpen(false);
        }


        // Enter move mode with M on the currently selected slot
        if (Keys.Down(GameKey.MoveItem) && !isPlacingPickup && !isInspecting)
        {
            if (SelectedSlotIndex >= 0 && !slots[SelectedSlotIndex].IsEmpty)
            {
                movingFromSlot = SelectedSlotIndex;
                contextMenuSlot = -1;
            }
        }
    }

    private static string Name(GameKey key) => Keys.Label(key).ToUpperInvariant();

    public void SetInventoryOpen(bool open)
    {
        if (IsOpen == open) return;

        IsOpen = open;
        contextMenuSlot = -1;
        movingFromSlot = -1;
        isInspecting = false;

        if (open)
        {
            prevLockMode = Cursor.lockState;
            prevCursorVisible = Cursor.visible;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if (SelectedSlotIndex < 0)
            {
                for (int i = 0; i < SlotCount; i++)
                {
                    if (!slots[i].IsEmpty)
                    {
                        SelectedSlotIndex = i;
                        break;
                    }
                }
            }
        }
        else
        {
            Cursor.lockState = prevLockMode;
            Cursor.visible = prevCursorVisible;
            CleanupPreview();
        }

        OnInventoryToggled?.Invoke(open);
    }

    public bool HasItemOfType(ItemType type)
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (!slots[i].IsEmpty && slots[i].item.itemType == type)
                return true;
        }
        return false;
    }

    /// <summary>Takes one item of this type out of the bag. False if there is none.</summary>
    public bool TryConsume(ItemType type)
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i].IsEmpty || slots[i].item.itemType != type) continue;
            ConsumeItemAt(i);
            return true;
        }
        return false;
    }

    /// <summary>For testing: puts something straight into the bag if there is none yet.</summary>
    public void Give(ItemData item)
    {
        if (HasItemOfType(item.itemType)) return;
        for (int i = 0; i < SlotCount; i++)
        {
            if (!slots[i].IsEmpty) continue;
            slots[i].item = item;
            slots[i].amount = 1;
            return;
        }
    }

    public bool HasFreeSlot()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i].IsEmpty) return true;
        }
        return false;
    }

    public bool CanPickupItem(ItemData item)
    {
        if (item == null) return false;

        // Max 1 key and 1 flashlight per player, everyone needs one
        if ((item.itemType == ItemType.Key || item.itemType == ItemType.Flashlight) && HasItemOfType(item.itemType))
        {
            RulesUI.Show($"you already have a {(item.itemType == ItemType.Key ? "key" : "flashlight")}, leave this one for the others", 3f);
            return false;
        }

        if (item.isStackable)
        {
            for (int i = 0; i < SlotCount; i++)
            {
                if (!slots[i].IsEmpty && slots[i].item == item && slots[i].amount < item.maxStack)
                    return true;
            }
        }

        return HasFreeSlot();
    }

    /// <summary>Opens the inventory so the player can choose which slot to place a picked-up item into.</summary>
        public void PromptPlaceItem(ItemData item, int amount, NetworkObject worldObject)
    {
        if (!CanPickupItem(item)) return;

        pendingItem = item;
        pendingAmount = amount;
        pendingWorldObject = worldObject;
        isPlacingPickup = true;
        contextMenuSlot = -1;
        movingFromSlot = -1;
        isInspecting = false;

        // Only do the dramatic center reveal for Keys (skip straight to placement for consumables)
        if (item.itemType == ItemType.Key)
        {
            pickupStage = PickupAnimStage.CenterReveal;
            revealProgress = 0f;
            slideProgress = 0f;
        }
        else
        {
            pickupStage = PickupAnimStage.SlidingToLeft;
            revealProgress = 1f;
            slideProgress = 1f;
        }

        SetInventoryOpen(true);

        // Only build 3D fallback if no transparent PNG icon is assigned
        if (item.icon == null)
            BuildPreviewForItem(item);
        else
            CleanupPreview();
    }


    private void ConfirmPlaceItem(int slotIndex)
    {
        if (!isPlacingPickup || pendingItem == null) return;

        InventorySlot slot = slots[slotIndex];

        if (slot.IsEmpty)
        {
            slot.item = pendingItem;
            slot.amount = pendingAmount;
        }
        else if (pendingItem.isStackable && slot.item == pendingItem && slot.amount < pendingItem.maxStack)
        {
            slot.amount = Mathf.Min(pendingItem.maxStack, slot.amount + pendingAmount);
        }
        else
        {
            return; // Invalid slot
        }

        // Ask server to despawn/hide the picked-up world object
        if (pendingWorldObject != null && pendingWorldObject.IsSpawned)
        {
            RequestConsumeWorldItemServerRpc(pendingWorldObject.NetworkObjectId);
        }

        SelectedSlotIndex = slotIndex;
        pendingItem = null;
        pendingAmount = 0;
        pendingWorldObject = null;
        isPlacingPickup = false;
        CleanupPreview();
    }

    /// <summary>Empty bag, for a new match.</summary>
    public void ClearAll()
    {
        if (isPlacingPickup) CancelPendingPickup();
        foreach (InventorySlot slot in slots) slot.Clear();
        SelectedSlotIndex = -1;
    }

    private void CancelPendingPickup()
    {
        pendingItem = null;
        pendingAmount = 0;
        pendingWorldObject = null;
        isPlacingPickup = false;
        CleanupPreview();
        SetInventoryOpen(false);
    }

    #region 3D Pickup Preview (Static)
    private void BuildPreviewForItem(ItemData item)
    {
        CleanupPreview();
                modernPreviewItem = item;

        if (item == null || item.worldPrefab == null) return;

        if (previewRT == null)
        {
            previewRT = new RenderTexture(previewResolution, previewResolution, 16, RenderTextureFormat.ARGB32);
            previewRT.Create();
        }

        previewStageRoot = new GameObject("_InventoryPreviewStage");
        previewStageRoot.transform.position = previewStageOffset;

        // Instantiate prefab statically without network/physics/interaction components
        previewInstance = Instantiate(item.worldPrefab, previewStageRoot.transform);
        previewInstance.transform.localPosition = Vector3.zero;
        previewInstance.transform.localRotation = Quaternion.Euler(previewRotation);

              foreach (var netBeh in previewInstance.GetComponentsInChildren<NetworkBehaviour>(true))
          DestroyImmediate(netBeh);
      foreach (var netObj in previewInstance.GetComponentsInChildren<NetworkObject>(true))
          DestroyImmediate(netObj);

        foreach (var rb in previewInstance.GetComponentsInChildren<Rigidbody>(true))
            DestroyImmediate(rb);
        foreach (var col in previewInstance.GetComponentsInChildren<Collider>(true))
            DestroyImmediate(col);

        // Calculate combined renderer bounds to frame the item cleanly
        Renderer[] renderers = previewInstance.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds(previewInstance.transform.position, Vector3.one * 0.25f);
        if (renderers.Length > 0)
        {
            bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                bounds.Encapsulate(renderers[i].bounds);
        }

        // Center the object inside the stage root
        Vector3 offsetToCenter = previewStageRoot.transform.position - bounds.center;
        previewInstance.transform.position += offsetToCenter;

        // Dedicated preview camera
        GameObject camObj = new GameObject("_PreviewCamera");
        camObj.transform.SetParent(previewStageRoot.transform, false);
        previewCamera = camObj.AddComponent<Camera>();
        previewCamera.clearFlags = CameraClearFlags.SolidColor;
        previewCamera.backgroundColor = new Color(0f, 0f, 0f, 0f);
        previewCamera.orthographic = false;
        previewCamera.fieldOfView = 30f;
        previewCamera.nearClipPlane = 0.01f;
        previewCamera.farClipPlane = 50f;
        previewCamera.targetTexture = previewRT;

        float maxExtent = Mathf.Max(bounds.extents.x, bounds.extents.y, bounds.extents.z, 0.05f);
        float distance = maxExtent / Mathf.Tan(previewCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.65f;
                inspectBaseDistance = distance;
        inspectCurrentDistance = distance;

    

        camObj.transform.localPosition = new Vector3(0f, 0f, -distance);
        camObj.transform.LookAt(previewStageRoot.transform.position);

        // Soft studio light for the preview stage
        GameObject lightObj = new GameObject("_PreviewLight");
        lightObj.transform.SetParent(previewStageRoot.transform, false);
        lightObj.transform.localPosition = new Vector3(-distance * 0.6f, distance * 0.7f, -distance * 0.9f);
        Light previewLight = lightObj.AddComponent<Light>();
        previewLight.type = LightType.Point;
        previewLight.range = distance * 6f;
        previewLight.intensity = 2.5f * distance * distance;
        previewLight.color = new Color(1f, 0.98f, 0.94f, 1f);


        previewCamera.Render();
    }
    private void ResetInspectTransform()
    {
        if (previewInstance != null)
        {
            previewInstance.transform.localRotation = Quaternion.Euler(previewRotation);
        }

        inspectCurrentDistance = inspectBaseDistance;

        if (previewCamera != null)
        {
            previewCamera.transform.localPosition = new Vector3(0f, 0f, -inspectCurrentDistance);
            previewCamera.transform.LookAt(previewStageRoot.transform.position);
            previewCamera.Render();
        }
    }

    private void CleanupPreview()
    {
        if (previewCamera != null)
            previewCamera.targetTexture = null;

        if (previewStageRoot != null)
        {
            Destroy(previewStageRoot);
            previewStageRoot = null;
        }

        previewInstance = null;
        previewCamera = null;
        modernPreviewItem = null;
        isDraggingModernPreview = false;

    }
    #endregion

    [ServerRpc(RequireOwnership = false)]
    private void RequestConsumeWorldItemServerRpc(ulong networkObjectId)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(networkObjectId, out NetworkObject netObj))
        {
            WorldItem wi = netObj.GetComponent<WorldItem>();
            if (wi != null)
            {
                if (wi.ConsumeOnServer() && MatchManager.Instance != null)
                    MatchManager.Instance.ReportFound(OwnerClientId, wi.ItemData.itemType);
            }
        }
    }

    [ServerRpc(RequireOwnership = false)]
    private void RequestDropItemServerRpc(string itemId, int amount, Vector3 position, Quaternion rotation)
    {
        if (string.IsNullOrEmpty(itemId)) return;

        foreach (var prefab in NetworkManager.Singleton.NetworkConfig.Prefabs.Prefabs)
        {
            if (prefab.Prefab == null) continue;
            WorldItem wi = prefab.Prefab.GetComponent<WorldItem>();
            if (wi != null && wi.ItemData != null && wi.ItemData.itemId == itemId)
            {
                GameObject dropped = Instantiate(prefab.Prefab, position, rotation);
                WorldItem droppedWi = dropped.GetComponent<WorldItem>();
                droppedWi.SetAmount(amount);
                dropped.GetComponent<NetworkObject>().Spawn();
                return;
            }
        }
    }

    private void SwapSlots(int a, int b)
    {
        if (a == b || a < 0 || b < 0 || a >= SlotCount || b >= SlotCount) return;

        ItemData tempItem = slots[a].item;
        int tempAmount = slots[a].amount;

        slots[a].item = slots[b].item;
        slots[a].amount = slots[b].amount;

        slots[b].item = tempItem;
        slots[b].amount = tempAmount;

        SelectedSlotIndex = b;
    }

        public void ConsumeItemAt(int slotIndex, int amount = 1)
    {
        if (slotIndex < 0 || slotIndex >= SlotCount) return;

        InventorySlot slot = slots[slotIndex];
        if (slot.IsEmpty) return;

        slot.amount -= amount;
        if (slot.amount <= 0)
        {
            slot.Clear();
            if (SelectedSlotIndex == slotIndex)
                SelectedSlotIndex = -1;
        }
    }

        public bool HasFlashlight()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i].IsEmpty) continue;
            string n = slots[i].item.itemName != null ? slots[i].item.itemName.ToLowerInvariant() : "";
            if (n.Contains("flashlight") || n.Contains("fener"))
                return true;
        }
        return false;
    }

    public bool HasBattery()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i].IsEmpty) continue;
            string n = slots[i].item.itemName != null ? slots[i].item.itemName.ToLowerInvariant() : "";
            if (n.Contains("battery") || n.Contains("pil"))
                return true;
        }
        return false;
    }

    public bool TryConsumeBattery()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i].IsEmpty) continue;
            string n = slots[i].item.itemName != null ? slots[i].item.itemName.ToLowerInvariant() : "";
            if (n.Contains("battery") || n.Contains("pil"))
            {
                ConsumeItemAt(i, 1);
                return true;
            }
        }
        return false;
    }



    // The bag is laid out for this height and then scaled, like the canvases of the other menus.
    // That way it takes up the same part of the picture at every resolution.
    private const float ViewHeight = 1024f;
    private static float ViewWidth => ViewHeight * Screen.width / Screen.height;

    void OnGUI()
    {
        if (!IsOwner) return;

        float scale = Screen.height / ViewHeight;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        if (!IsOpen)
        {
            if (!IsModernMode && quickHudAlpha > 0.005f)
            {
                EnsureResources();
                DrawQuickHudPopup();
            }
            return;
        }


        EnsureResources();

        // 1. Translucent dark gray overlay across the screen
        DrawRect(new Rect(0, 0, ViewWidth, ViewHeight), overlayColor);
                // Sağ tarafta envanterin arkasında yumuşak koyu fade
                


                if (isInspecting && SelectedSlotIndex >= 0 && !slots[SelectedSlotIndex].IsEmpty)
        {
            DrawInspectOverlay(slots[SelectedSlotIndex].item);
            return;
        }


        // Calculate right-side 4x2 grid position
        float gridWidth = slotSize * 4f + slotSpacing * 3f;
        float gridHeight = slotSize * 2f + slotSpacing;
        float gridStartX = ViewWidth - gridWidth - Mathf.Max(60f, ViewWidth * 0.14f);
        float gridStartY = ViewHeight * 0.21f;

        float leftCenterX = gridStartX * 0.44f;
        float leftCenterY = gridStartY + gridHeight * 0.5f;

        float fadeStartX = gridStartX - 180f;
        GUI.DrawTexture(new Rect(fadeStartX, 0, ViewWidth - fadeStartX, ViewHeight), rightFadeTex);

        // 2. If picking up an item, handle the CenterReveal -> SlidingToLeft animation
        if (isPlacingPickup && pendingItem != null)
        {
            if (pickupStage == PickupAnimStage.CenterReveal)
            {
                // Smoothly rise from bottom-center to screen center
                float eased = 1f - Mathf.Pow(1f - revealProgress, 3f);
                float startY = ViewHeight * 0.85f;
                float targetY = ViewHeight * 0.48f;
                float currentY = Mathf.Lerp(startY, targetY, eased);

                DrawPickupPreviewPanel(ViewWidth * 0.5f, currentY, pendingItem, centerRevealSize);

                Rect nextHintRect = new Rect(ViewWidth - 300f, ViewHeight - 44f, 260f, 28f);
                GUI.Label(nextHintRect, $"[{Name(GameKey.Interact)} / LMB] Next    [{Name(GameKey.Bag)} / Esc] Cancel", hintStyle);
                return;
            }
            else
            {
                // Smoothly slide from screen center to left side while shrinking to pickupPreviewSize
                float eased = 1f - Mathf.Pow(1f - slideProgress, 3f);
                float currentX = Mathf.Lerp(ViewWidth * 0.5f, leftCenterX, eased);
                float currentY = Mathf.Lerp(ViewHeight * 0.48f, leftCenterY, eased);
                float currentSize = Mathf.Lerp(centerRevealSize, pickupPreviewSize, eased);

                DrawPickupPreviewPanel(currentX, currentY, pendingItem, currentSize);
            }
        }
        else
        {
                        if (IsModernMode)
                DrawModernLeftPanel(leftCenterX, leftCenterY);
            else
                DrawQuickSlotsCross(leftCenterX, leftCenterY);

        }

        // 3. Pickup placement prompt above the 8-slot grid
        if (isPlacingPickup && pendingItem != null)
        {
            Rect promptRect = new Rect(gridStartX - 20f, gridStartY - 46f, gridWidth + 40f, 34f);
            GUI.Label(promptRect, $"Select a slot for: {pendingItem.itemName}", promptStyle);
        }

        // 4. Right-side 8-slot (4x2) grid
        Rect[] slotRects = new Rect[SlotCount];
        hoveredSlot = -1;
        Event e = Event.current;

        for (int i = 0; i < SlotCount; i++)
        {
            int col = i % 4;
            int row = i / 4;

            Rect r = new Rect(
                gridStartX + col * (slotSize + slotSpacing),
                gridStartY + row * (slotSize + slotSpacing),
                slotSize,
                slotSize
            );
            slotRects[i] = r;

            bool isHover = r.Contains(e.mousePosition) && !isInspecting;
            if (isHover) hoveredSlot = i;

            bool isSelected = (i == SelectedSlotIndex);
            bool isMovingSource = (i == movingFromSlot);

            DrawSlot(r, slots[i], i, isSelected, isMovingSource, isHover);

            // Handle mouse clicks on slot
            if (isHover && contextMenuSlot == -1 && e.type == EventType.MouseDown)
            {
                if (e.button == 0) // Left click
                {
                    if (isPlacingPickup)
                    {
                        ConfirmPlaceItem(i);
                    }
                    else if (movingFromSlot != -1)
                    {
                        SwapSlots(movingFromSlot, i);
                        movingFromSlot = -1;
                    }
                                        else
                    {
                        SelectedSlotIndex = i;
                        if (!IsModernMode && !slots[i].IsEmpty)
                        {
                            contextMenuSlot = i;
                        }
                    }

                    e.Use();
                }
                else if (e.button == 1 && !isPlacingPickup) // Right click = quick move
                {
                    if (movingFromSlot == -1 && !slots[i].IsEmpty)
                    {
                        movingFromSlot = i;
                        SelectedSlotIndex = i;
                    }
                    else if (movingFromSlot != -1)
                    {
                        SwapSlots(movingFromSlot, i);
                        movingFromSlot = -1;
                    }
                    e.Use();
                }
            }
        }
                if (SelectedSlotIndex >= 0 && SelectedSlotIndex < SlotCount && !isInspecting)
        {
            Rect targetSlot = slotRects[SelectedSlotIndex];
            float arrowSize = 22f;
            Vector2 targetPos = new Vector2(targetSlot.x - 6f, targetSlot.yMax - arrowSize + 6f);

            if (!arrowPosInitialized)
            {
                currentArrowPos = targetPos;
                arrowPosInitialized = true;
            }
            else
            {
                currentArrowPos = Vector2.Lerp(currentArrowPos, targetPos, Time.unscaledDeltaTime * 22f);
            }

            GUI.DrawTexture(new Rect(currentArrowPos.x, currentArrowPos.y, arrowSize, arrowSize), cursorArrowTex);
        }


        // 5. Bottom item info panel (Name, Type, Description)
       
        DrawItemInfoPanel(gridStartX, gridStartY + gridHeight + 360f, gridWidth);


        // 6. Context Menu (Use / Examine / Drop) to the right of clicked slot
        if (!IsModernMode && contextMenuSlot >= 0 && contextMenuSlot < SlotCount && !slots[contextMenuSlot].IsEmpty && !isInspecting)
        {
            DrawContextMenu(slotRects[contextMenuSlot], contextMenuSlot, e);
        }

        

        // 8. Bottom-right PC control hints
                string hints = isPlacingPickup
            ? $"[LMB] Place    [{Name(GameKey.Bag)} / Esc] Cancel"
            : movingFromSlot != -1
                ? "[LMB] Swap Slot    [Esc] Cancel Move"
                : IsModernMode
                    ? $"[LMB Drag] Rotate    [Scroll] Zoom    [RMB / {Name(GameKey.MoveItem)}] Move    [{Name(GameKey.Bag)}] Close"
                    : $"[RMB / {Name(GameKey.MoveItem)}] Move    [LMB] Confirm    [{Name(GameKey.Bag)}] Close";

                if (PlayerStats.LocalInstance != null && !isPlacingPickup)
        {
            GUIStyle statusStyle = new GUIStyle(titleStyle) { fontSize = 18, fontStyle = FontStyle.Bold };
            statusStyle.normal.textColor = PlayerStats.LocalInstance.GetHealthStatusColor();
            GUI.Label(new Rect(42f, ViewHeight - 52f, 220f, 32f), PlayerStats.LocalInstance.GetHealthStatusText(), statusStyle);
        }
                if (FlashlightController.LocalInstance != null && HasFlashlight() && !isPlacingPickup)
        {
            DrawBatteryIcon(new Rect(150f, ViewHeight - 46f, 44f, 18f), FlashlightController.LocalInstance.BatteryPercent);
        }


        Rect hintRect = new Rect(ViewWidth - 480f, ViewHeight - 44f, 440f, 28f);
        GUI.Label(hintRect, hints, hintStyle);
    }


        private void DrawPickupPreviewPanel(float centerX, float centerY, ItemData item, float size)
    {
        Rect previewRect = new Rect(centerX - size * 0.5f, centerY - size * 0.5f - 20f, size, size);

        if (item.icon != null)
        {
            GUI.DrawTexture(previewRect, item.icon.texture, ScaleMode.ScaleToFit, true);
        }
        else if (previewRT != null)
        {
            GUI.DrawTexture(previewRect, previewRT, ScaleMode.ScaleToFit, true);
        }

        // Item name neatly underneath the preview
        Rect nameRect = new Rect(centerX - 220f, previewRect.yMax + 8f, 440f, 36f);
        GUI.Label(nameRect, item.itemName, previewNameStyle);
    }


        private void TriggerQuickHud()
    {
        quickHudTimer = quickHudHoldDuration;
    }

        private void CycleQuickSlot(int direction)
    {
        int start = (SelectedSlotIndex >= 0 && SelectedSlotIndex < 4) ? SelectedSlotIndex : -1;
        int next;

        if (start == -1)
        {
            next = (direction > 0) ? 0 : 3;
        }
        else
        {
            next = ((start + direction) % 4 + 4) % 4;
        }

        SelectedSlotIndex = next;
        TriggerQuickHud();
    }


        private void DrawQuickHudPopup()
    {
        Color prevColor = GUI.color;
        GUI.color = new Color(1f, 1f, 1f, quickHudAlpha);

        float scaledSlot = quickSlotSize * quickHudScale;
        float scaledGap = quickSlotGap * quickHudScale;
        float halfSpan = scaledSlot * 1.5f + scaledGap;

        float centerX = quickHudOffsetX + halfSpan;
        float centerY = ViewHeight - quickHudOffsetY - halfSpan;

        DrawQuickSlotsCross(centerX, centerY, quickHudScale, quickHudAlpha);

        GUI.color = prevColor;
    }


    private void DrawQuickSlotsCross(float centerX, float centerY, float scale = 1f, float alpha = 1f)
    {
        float s = quickSlotSize * scale;
        float gap = quickSlotGap * scale;

        // Top = 1 (slot 0), Left = 2 (slot 1), Right = 3 (slot 2), Bottom = 4 (slot 3)
        Vector2[] positions = new Vector2[]
        {
            new Vector2(centerX - s * 0.5f, centerY - s * 1.5f - gap),
            new Vector2(centerX - s * 1.5f - gap, centerY - s * 0.5f),
            new Vector2(centerX + s * 0.5f + gap, centerY - s * 0.5f),
            new Vector2(centerX - s * 0.5f, centerY + s * 0.5f + gap)
        };

        for (int i = 0; i < 4; i++)
        {
            Rect r = new Rect(positions[i].x, positions[i].y, s, s);
            DrawSlot(r, slots[i], i, SelectedSlotIndex == i, false, false, true);
        }

        // Ortadaki nokta yerine fare orta tekerleği simgesi
        float iconW = 24f * scale;
        float iconH = 34f * scale;
        Rect iconRect = new Rect(centerX - iconW * 0.5f, centerY - iconH * 0.5f, iconW, iconH);
        Color prev = GUI.color;
        GUI.color = new Color(0.9f, 0.9f, 0.92f, 0.85f * alpha);
        GUI.DrawTexture(iconRect, mouseWheelIconTex, ScaleMode.ScaleToFit, true);
        GUI.color = prev;
    }


        private void DrawModernLeftPanel(float centerX, float centerY)
    {
        if (SelectedSlotIndex < 0 || SelectedSlotIndex >= SlotCount || slots[SelectedSlotIndex].IsEmpty)
            return;

        ItemData item = slots[SelectedSlotIndex].item;
        float viewSize = Mathf.Min(ViewWidth * 0.34f, ViewHeight * 0.50f);
        Rect viewRect = new Rect(
            centerX - viewSize * 0.5f,
            centerY - viewSize * 0.58f,
            viewSize,
            viewSize
        );

        Event e = Event.current;

        // Soldaki büyük 3D görünümü doğrudan fareyle döndürme / yakınlaştırma
        if (previewCamera != null && previewInstance != null)
        {
            if (e.type == EventType.MouseDown && e.button == 0 && viewRect.Contains(e.mousePosition))
            {
                isDraggingModernPreview = true;
                lastInspectMousePos = e.mousePosition;
                e.Use();
            }
            else if (e.type == EventType.MouseUp && e.button == 0)
            {
                isDraggingModernPreview = false;
            }
            else if (e.type == EventType.MouseDrag && isDraggingModernPreview)
            {
                Vector2 delta = e.mousePosition - lastInspectMousePos;
                lastInspectMousePos = e.mousePosition;

                previewInstance.transform.Rotate(Vector3.up, -delta.x * inspectRotateSpeed, Space.World);
                previewInstance.transform.Rotate(previewCamera.transform.right, delta.y * inspectRotateSpeed, Space.World);
                e.Use();
            }
            else if (e.type == EventType.ScrollWheel && viewRect.Contains(e.mousePosition))
            {
                float minDist = inspectBaseDistance * inspectMinZoomFactor;
                float maxDist = inspectBaseDistance * inspectMaxZoomFactor;
                inspectCurrentDistance = Mathf.Clamp(
                    inspectCurrentDistance + e.delta.y * inspectBaseDistance * inspectZoomSpeed * 0.15f,
                    minDist,
                    maxDist
                );
                previewCamera.transform.localPosition = new Vector3(0f, 0f, -inspectCurrentDistance);
                previewCamera.transform.LookAt(previewStageRoot.transform.position);
                e.Use();
            }

            previewCamera.Render();
        }

        if (previewRT != null)
            GUI.DrawTexture(viewRect, previewRT, ScaleMode.ScaleToFit, true);
        else if (item.icon != null)
            GUI.DrawTexture(viewRect, item.icon.texture, ScaleMode.ScaleToFit, true);

        // Eşya adı
        Rect nameRect = new Rect(centerX - 180f, viewRect.yMax + 8f, 360f, 32f);
        GUI.Label(nameRect, item.itemName, previewNameStyle);

        // Altında yan yana büyük "Use" ve "Put Down" butonları (mevcut koyu RE temasına uyumlu)
        float btnW = 152f;
        float btnH = 48f;
        float btnGap = 16f;
        float btnY = nameRect.yMax + 34f;
        float startX = centerX - (btnW + btnGap * 0.5f);

        Rect useRect = new Rect(startX, btnY, btnW, btnH);
        Rect dropRect = new Rect(startX + btnW + btnGap, btnY, btnW, btnH);

        if (DrawModernActionButton(useRect, "Use", item.canUse, e))
            ExecuteContextAction(SelectedSlotIndex, 0);

        if (DrawModernActionButton(dropRect, "Drop", item.canDrop, e))
            ExecuteContextAction(SelectedSlotIndex, 2);
    }

    private bool DrawModernActionButton(Rect r, string label, bool isEnabled, Event e)
    {
        bool hover = isEnabled && r.Contains(e.mousePosition);

        Color bg = !isEnabled
            ? new Color(0.09f, 0.09f, 0.10f, 0.48f)
            : hover
                ? menuHoverColor
                : slotBgColor;

        Color border = !isEnabled
            ? new Color(0.32f, 0.32f, 0.34f, 0.45f)
            : hover
                ? selectedBorderColor
                : slotBorderColor;

        DrawRect(r, bg);
        DrawBorder(r, border, hover ? 2f : 1f);

        if (hover)
        {
            GUI.color = new Color(selectedBorderColor.r, selectedBorderColor.g, selectedBorderColor.b, 0.70f);
            GUI.DrawTexture(r, softGlowBorderTex);
            GUI.color = Color.white;
        }

        GUIStyle btnTextStyle = new GUIStyle(menuItemStyle)
        {
            fontSize = 18,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        btnTextStyle.normal.textColor = isEnabled
            ? Color.white
            : new Color(0.55f, 0.55f, 0.58f, 0.50f);

        GUI.Label(r, label, btnTextStyle);

        if (hover && e.type == EventType.MouseDown && e.button == 0)
        {
            e.Use();
            return true;
        }

        return false;
    }


    private void DrawSlot(Rect r, InventorySlot slot, int index, bool isSelected, bool isMovingSource, bool isHover, bool isQuickSlot = false)
    {
        // Background
        Color bg = isQuickSlot
    ? new Color(slotBgColor.r, slotBgColor.g, slotBgColor.b, slotBgColor.a * 0.52f)
    : slotBgColor;
DrawRect(r, bg);


        // Border
        Color borderCol = isMovingSource
            ? moveBorderColor
            : (isSelected || isHover ? selectedBorderColor : slotBorderColor);
        float borderWidth = (isSelected || isMovingSource) ? 2f : 1f;
        DrawBorder(r, borderCol, borderWidth);

        if (slot.IsEmpty)
        {
            // Thin diagonal X cross for empty slots
            float pad = r.width * 0.06f;
            Rect crossRect = new Rect(r.x + pad, r.y + pad, r.width - pad * 2f, r.height - pad * 2f);
            GUI.color = new Color(0.60f, 0.60f, 0.62f, 0.42f);
            GUI.DrawTexture(crossRect, crossTex);
            GUI.color = Color.white;

            if (isPlacingPickup && isHover && pendingItem != null)
            {
                if (pendingItem.icon != null)
                {
                    float ghostPad = r.width * 0.08f;
                    Rect ghostRect = new Rect(r.x + ghostPad, r.y + ghostPad, r.width - ghostPad * 2f, r.height - ghostPad * 2f);
                    GUI.color = new Color(1f, 1f, 1f, 0.72f);
                    GUI.DrawTexture(ghostRect, pendingItem.icon.texture, ScaleMode.ScaleToFit, true);
                    GUI.color = Color.white;
                }
                DrawSoftRedPulseBorder(r);
            }

        }
        else
        {
            // Item icon fitted cleanly inside slot
            if (slot.item.icon != null)
            {
                float pad = r.width * 0.08f;
                Rect iconRect = new Rect(r.x + pad, r.y + pad, r.width - pad * 2f, r.height - pad * 2f);
                GUI.DrawTexture(iconRect, slot.item.icon.texture, ScaleMode.ScaleToFit, true);
            }
            else
            {
                // Centered fallback name with top clearance so it never overlaps the number badge
                Rect textRect = new Rect(r.x + 6f, r.y + 18f, r.width - 12f, r.height - 24f);
                GUI.Label(textRect, slot.item.itemName, slotFallbackTextStyle);
            }

            // Stack count bottom-right
            if (slot.item.isStackable || slot.amount > 1)
            {
                Rect countRect = new Rect(r.xMax - 30f, r.yMax - 22f, 26f, 20f);
                DrawRect(countRect, new Color(0f, 0f, 0f, 0.65f));
                GUI.Label(countRect, slot.amount.ToString(), countStyle);
            }
        }

        // Key number badge top-left (1-8)
        Rect badgeRect = new Rect(r.x + 2f, r.y + 2f, 18f, 18f);
        DrawRect(badgeRect, new Color(0.85f, 0.85f, 0.85f, isQuickSlot || isSelected ? 0.85f : 0.25f));
        badgeStyle.normal.textColor = (isQuickSlot || isSelected) ? Color.black : Color.white;
        GUI.Label(badgeRect, (index + 1).ToString(), badgeStyle);

        
                if (isSelected || isHover)
        {
            GUI.color = new Color(selectedBorderColor.r, selectedBorderColor.g, selectedBorderColor.b, isSelected ? 0.95f : 0.65f);
            GUI.DrawTexture(r, softGlowBorderTex);
            GUI.color = Color.white;
        }


    }

         private void DrawSoftRedPulseBorder(Rect r)
    {
        float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f);
        float alpha = Mathf.Lerp(0.45f, 1f, pulse);

        GUI.color = new Color(hoverRedGlowColor.r, hoverRedGlowColor.g, hoverRedGlowColor.b, alpha);
        GUI.DrawTexture(r, softGlowBorderTex);
        GUI.color = Color.white;
    }


    private void DrawContextMenu(Rect slotRect, int slotIndex, Event e)
    {
        ItemData item = slots[slotIndex].item;
        float menuW = 148f;
        float itemH = 38f;
        float menuH = itemH * 3f + 8f;

        float menuX = slotRect.xMax + 8f;
        if (menuX + menuW > ViewWidth - 12f)
            menuX = slotRect.x - menuW - 8f;

        Rect menuRect = new Rect(menuX, slotRect.y, menuW, menuH);

        DrawRect(menuRect, menuBgColor);
        DrawBorder(menuRect, new Color(0.55f, 0.55f, 0.57f, 0.85f), 1f);

        string[] labels = { "Use", "Examine", "Drop" };
        bool[] enabledFlags = { item.canUse, item.canInspect, item.canDrop };

        for (int i = 0; i < 3; i++)
        {
            Rect row = new Rect(menuRect.x + 4f, menuRect.y + 4f + i * itemH, menuW - 8f, itemH - 2f);
            bool hover = row.Contains(e.mousePosition) && enabledFlags[i];

            if (hover)
            {
                DrawRect(row, menuHoverColor);
                DrawBorder(row, selectedBorderColor, 1f);
            }

            menuItemStyle.normal.textColor = enabledFlags[i]
                ? Color.white
                : new Color(0.5f, 0.5f, 0.5f, 0.55f);

            GUI.Label(new Rect(row.x + 12f, row.y, row.width - 16f, row.height), labels[i], menuItemStyle);

            if (hover && e.type == EventType.MouseDown && e.button == 0)
            {
                ExecuteContextAction(slotIndex, i);
                e.Use();
                return;
            }
        }

        // Click outside closes context menu
        if (e.type == EventType.MouseDown && e.button == 0 && !menuRect.Contains(e.mousePosition))
        {
            contextMenuSlot = -1;
            e.Use();
        }
    }

    private void ExecuteContextAction(int slotIndex, int actionIndex)
    {
        InventorySlot slot = slots[slotIndex];
        if (slot.IsEmpty)
        {
            contextMenuSlot = -1;
            return;
        }

        ItemData item = slot.item;
        contextMenuSlot = -1;

        switch (actionIndex)
        {
            case 0: // Use
                Debug.Log($"[Inventory] Used: {item.itemName}");
                OnItemUsed?.Invoke(slotIndex, slot);
                break;

                        case 1: // Examine
                SelectedSlotIndex = slotIndex;
                isInspecting = true;
                inspectRevealProgress = 0f;
                isDraggingInspect = false;
                BuildPreviewForItem(item);
                break;


                        case 2: // Drop
                Vector3 rayOrigin = transform.position + transform.forward * dropForwardDistance + Vector3.up * 1.2f;
                Vector3 dropPos = transform.position + transform.forward * dropForwardDistance;

                // Cast straight down to find the ground/table below the player's front
                if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 5f, ~0, QueryTriggerInteraction.Ignore))
                {
                    dropPos = hit.point + Vector3.up * 0.05f;
                }

                RequestDropItemServerRpc(item.itemId, slot.amount, dropPos, Quaternion.identity);
                slot.Clear();
                if (SelectedSlotIndex == slotIndex) SelectedSlotIndex = -1;
                break;

        }
    }

        private void DrawItemInfoPanel(float x, float y, float width)
    {
        if (SelectedSlotIndex < 0 || SelectedSlotIndex >= SlotCount) return;
        InventorySlot slot = slots[SelectedSlotIndex];
        if (slot.IsEmpty) return;

        Color lineCol = new Color(0.55f, 0.55f, 0.55f, 0.55f);

        // 1. Çizgi: Eşya adının üstü
        DrawRect(new Rect(x, y - 12f, width, 1f), lineCol);

        GUI.Label(new Rect(x, y, width, 34f), slot.item.itemName, titleStyle);
        GUI.Label(new Rect(x, y + 25f, width, 30f), slot.item.itemType.ToString(), typeStyle);

        // 2. Çizgi: Eşya türünün altı / açıklamanın üstü
        float midLineY = y + 54f;
        DrawRect(new Rect(x, midLineY, width, 1f), lineCol);

        // Açıklama (metin yüksekliğini dinamik hesapla ki 3. çizgi üstüne binmesin)
        float descY = midLineY + 12f;
        GUIContent descContent = new GUIContent(slot.item.description);
        float descH = Mathf.Max(46f, descStyle.CalcHeight(descContent, width));
        GUI.Label(new Rect(x, descY, width, descH), descContent, descStyle);

        // 3. Çizgi: Açıklamanın altı
        DrawRect(new Rect(x, descY + descH + 10f, width, 1f), lineCol);
    }


        private void DrawInspectOverlay(ItemData item)
    {
        // Slightly darker backdrop for clean contrast
        DrawRect(new Rect(0, 0, ViewWidth, ViewHeight), new Color(0.03f, 0.03f, 0.04f, 0.82f));

        Event e = Event.current;

        // Handle 3D drag rotation and scroll zoom
        if (previewCamera != null && previewInstance != null)
        {
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                isDraggingInspect = true;
                lastInspectMousePos = e.mousePosition;
                e.Use();
            }
            else if (e.type == EventType.MouseUp && e.button == 0)
            {
                isDraggingInspect = false;
            }
            else if (e.type == EventType.MouseDrag && isDraggingInspect)
            {
                Vector2 delta = e.mousePosition - lastInspectMousePos;
                lastInspectMousePos = e.mousePosition;

                // Rotate around world up (horizontal drag) and camera right (vertical drag)
                previewInstance.transform.Rotate(Vector3.up, -delta.x * inspectRotateSpeed, Space.World);
                previewInstance.transform.Rotate(previewCamera.transform.right, delta.y * inspectRotateSpeed, Space.World);
                e.Use();
            }
            else if (e.type == EventType.ScrollWheel)
            {
                float minDist = inspectBaseDistance * inspectMinZoomFactor;
                float maxDist = inspectBaseDistance * inspectMaxZoomFactor;
                inspectCurrentDistance = Mathf.Clamp(inspectCurrentDistance + e.delta.y * inspectBaseDistance * inspectZoomSpeed * 0.15f, minDist, maxDist);
                previewCamera.transform.localPosition = new Vector3(0f, 0f, -inspectCurrentDistance);
                previewCamera.transform.LookAt(previewStageRoot.transform.position);
                e.Use();
            }

            // Re-render only while inspecting
            previewCamera.Render();
        }

        // Draw large centered 3D render (no frame/box)
        float viewSize = Mathf.Min(ViewWidth, ViewHeight) * 0.72f;
                // Smooth ease-out rise from bottom to center
        float eased = 1f - Mathf.Pow(1f - inspectRevealProgress, 3f);
        float targetY = (ViewHeight - viewSize) * 0.5f - 28f;
        float startY = ViewHeight * 0.88f;
        float currentY = Mathf.Lerp(startY, targetY, eased);

        Rect viewRect = new Rect(
            (ViewWidth - viewSize) * 0.5f,
            currentY,
            viewSize,
            viewSize
        );


        if (previewRT != null)
        {
            GUI.DrawTexture(viewRect, previewRT, ScaleMode.ScaleToFit, true);
        }
        else if (item.icon != null)
        {
            GUI.DrawTexture(viewRect, item.icon.texture, ScaleMode.ScaleToFit, true);
        }

        // Clean borderless item info at bottom-left
        float infoX = 60f;
        float infoY = ViewHeight - 150f;
        float infoW = Mathf.Min(560f, ViewWidth * 0.5f);

        GUI.Label(new Rect(infoX, infoY, infoW, 34f), item.itemName, titleStyle);
        GUI.Label(new Rect(infoX, infoY + 26f, infoW, 30f), item.itemType.ToString(), typeStyle);
        GUI.Label(new Rect(infoX, infoY + 54f, infoW, 76f), item.description, descStyle);

        // Control hints at bottom-right
        Rect hintRect = new Rect(ViewWidth - 540f, ViewHeight - 44f, 500f, 28f);
        GUI.Label(hintRect, "[LMB Drag] Rotate    [Scroll] Zoom    [R] Reset    [Esc] Close", hintStyle);
    }


    private void DrawRect(Rect r, Color col)
    {
        GUI.color = col;
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;
    }

    private void DrawBorder(Rect r, Color col, float thickness)
    {
        DrawRect(new Rect(r.x, r.y, r.width, thickness), col);                      // Top
        DrawRect(new Rect(r.x, r.yMax - thickness, r.width, thickness), col);     // Bottom
        DrawRect(new Rect(r.x, r.y, thickness, r.height), col);                     // Left
        DrawRect(new Rect(r.xMax - thickness, r.y, thickness, r.height), col);    // Right
    }

        private void DrawBatteryIcon(Rect r, float percent)
    {
        Color col = percent <= 0.25f
            ? new Color(0.95f, 0.20f, 0.20f, 0.95f)
            : new Color(0.95f, 0.95f, 0.95f, 0.92f);

        // Dış çerçeve
        DrawBorder(r, col, 2f);

        // Sağ uçtaki pil kutbu çıkıntısı
        DrawRect(new Rect(r.xMax + 1f, r.y + 4f, 4f, r.height - 8f), col);

        // İç doluluk çubuğu (sayı yok)
        float clamped = Mathf.Clamp01(percent);
        if (clamped > 0.01f)
        {
            float pad = 4f;
            float maxFillW = r.width - pad * 2f;
            DrawRect(new Rect(r.x + pad, r.y + pad, maxFillW * clamped, r.height - pad * 2f), col);
        }
    }


        private void EnsureResources()
    {

                if (mouseWheelIconTex == null)
            mouseWheelIconTex = CreateMouseWheelTexture(64, 96);

        if (softGlowBorderTex == null)
            softGlowBorderTex = CreateSoftGlowBorderTexture(128);

        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }

                if (rightFadeTex == null)
            rightFadeTex = CreateRightFadeTexture(128);


        if (crossTex == null)
            crossTex = CreateCrossTexture(128);

        if (cursorArrowTex == null)
            cursorArrowTex = CreateArrowTexture(32);

        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 21, fontStyle = FontStyle.Bold };
            titleStyle.normal.textColor = Color.white;

            typeStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Normal };
            typeStyle.normal.textColor = new Color(0.75f, 0.75f, 0.78f, 1f);

            descStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, wordWrap = true };
            descStyle.normal.textColor = new Color(0.90f, 0.90f, 0.92f, 1f);

            slotFallbackTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true,
                alignment = TextAnchor.MiddleCenter
            };
            slotFallbackTextStyle.normal.textColor = new Color(0.92f, 0.92f, 0.94f, 1f);

            countStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            countStyle.normal.textColor = Color.white;

            badgeStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };

            menuItemStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, alignment = TextAnchor.MiddleLeft };

            hintStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleRight };
            hintStyle.normal.textColor = new Color(0.85f, 0.85f, 0.85f, 0.9f);

            inspectHeaderStyle = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            inspectHeaderStyle.normal.textColor = Color.white;

            promptStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            promptStyle.normal.textColor = new Color(1f, 0.92f, 0.65f, 1f);

            previewNameStyle = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            previewNameStyle.normal.textColor = Color.white;
        }
    }


    private Texture2D CreateSoftGlowBorderTexture(int res)
    {
        Texture2D tex = new Texture2D(res, res, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                float nx = x / (float)(res - 1);
                float ny = y / (float)(res - 1);

                // Distance to the closest edge (0 at edge, 0.5 at center)
                float edgeDist = Mathf.Min(Mathf.Min(nx, 1f - nx), Mathf.Min(ny, 1f - ny));

                // Sharp bright rim right at the edge + smooth soft inner glow fade
                float rim = Mathf.Clamp01(1f - edgeDist / 0.028f);
                float glow = Mathf.Pow(Mathf.Clamp01(1f - edgeDist / 0.28f), 2.6f) * 0.55f;

                float alpha = Mathf.Clamp01(Mathf.Max(rim, glow));
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        tex.Apply();
        return tex;
    }

            private Texture2D CreateRightFadeTexture(int width)
    {
        Texture2D tex = new Texture2D(width, 1, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        for (int x = 0; x < width; x++)
        {
            float t = x / (float)(width - 1);
            // İlk %30'luk kısımda yumuşakça kararır, kalan %70'te tam koyu kalır
            float fade = Mathf.Clamp01(t / 0.30f);
            float alpha = Mathf.SmoothStep(0f, 0.85f, fade);
            tex.SetPixel(x, 0, new Color(0.01f, 0.01f, 0.02f, alpha));
        }
        tex.Apply();
        return tex;
    }



    private Texture2D CreateCrossTexture(int res)
    {
        Texture2D tex = new Texture2D(res, res, TextureFormat.RGBA32, false);
        float halfThickness = res * 0.008f;

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                float d1 = Mathf.Abs(x - y) / Mathf.Sqrt(2f);
                float d2 = Mathf.Abs(x - (res - 1 - y)) / Mathf.Sqrt(2f);
                float d = Mathf.Min(d1, d2);
                float a = Mathf.Clamp01(halfThickness - d + 0.5f);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        tex.Apply();
        return tex;
    }

        private Texture2D CreateArrowTexture(int res)
    {
        Texture2D tex = new Texture2D(res, res, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Bilinear;

        // Classic pointer arrow pointing up-right into the bottom-left corner of the slot
        Vector2 tip = new Vector2(0.88f, 0.88f);
        Vector2 leftWing = new Vector2(0.18f, 0.62f);
        Vector2 notch = new Vector2(0.42f, 0.42f);
        Vector2 bottomWing = new Vector2(0.62f, 0.18f);

        Vector2[] poly = { tip, leftWing, notch, bottomWing };

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                Vector2 p = new Vector2(x / (float)(res - 1), y / (float)(res - 1));
                bool inside = PointInPolygon(p, poly);
                float minEdgeDist = DistanceToPolygonEdges(p, poly);

                if (inside)
                {
                    tex.SetPixel(x, y, Color.white);
                }
                else if (minEdgeDist < 0.055f)
                {
                    float a = Mathf.Clamp01((0.055f - minEdgeDist) / 0.055f * 1.4f);
                    tex.SetPixel(x, y, new Color(0f, 0f, 0f, a * 0.85f));
                }
                else
                {
                    tex.SetPixel(x, y, Color.clear);
                }
            }
        }
        tex.Apply();
        return tex;
    }

    private bool PointInPolygon(Vector2 p, Vector2[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            if (((poly[i].y > p.y) != (poly[j].y > p.y)) &&
                (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x))
            {
                inside = !inside;
            }
        }
        return inside;
    }

    private float DistanceToPolygonEdges(Vector2 p, Vector2[] poly)
    {
        float minDist = float.MaxValue;
        for (int i = 0; i < poly.Length; i++)
        {
            Vector2 a = poly[i];
            Vector2 b = poly[(i + 1) % poly.Length];
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            float d = Vector2.Distance(p, a + ab * t);
            if (d < minDist) minDist = d;
        }
        return minDist;
    }



    void OnDestroy()
    {
        CleanupPreview();
        if (previewRT != null)
        {
            previewRT.Release();
            Destroy(previewRT);
        }

        if (rightFadeTex != null) Destroy(rightFadeTex);
        if (whiteTex != null) Destroy(whiteTex);
        if (crossTex != null) Destroy(crossTex);
        if (cursorArrowTex != null) Destroy(cursorArrowTex);
        if (softGlowBorderTex != null) Destroy(softGlowBorderTex);
        if (mouseWheelIconTex != null) Destroy(mouseWheelIconTex);

    }

        private Texture2D CreateMouseWheelTexture(int w, int h)
    {
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;

        float cx = w * 0.5f;
        float cy = h * 0.5f;
        float rx = w * 0.36f;
        float ry = h * 0.42f;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                // Dış fare gövdesi (oval çerçeve)
                float nx = (x - cx) / rx;
                float ny = (y - cy) / ry;
                float dist = Mathf.Sqrt(nx * nx + ny * ny);
                float outline = (dist >= 0.84f && dist <= 1.0f) ? 1f : 0f;

                // Üst yarıdaki orta çizgi
                float midLine = (y > cy + h * 0.04f && y < cy + ry * 0.9f && Mathf.Abs(x - cx) <= 1.2f) ? 0.85f : 0f;

                // Orta tekerlek (küçük dikey hap şekli)
                float wx = Mathf.Abs(x - cx);
                float wy = Mathf.Abs(y - (cy + h * 0.14f));
                float wheel = (wx <= w * 0.09f && wy <= h * 0.13f) ? 1f : 0f;

                float a = Mathf.Clamp01(Mathf.Max(outline, Mathf.Max(midLine, wheel)));
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        tex.Apply();
        return tex;
    }

}
