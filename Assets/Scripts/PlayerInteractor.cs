using Unity.Netcode;
using UnityEngine;

public class PlayerInteractor : NetworkBehaviour
{
    [Header("Detection Settings")]
    [Tooltip("Distance at which the circled chevron indicator becomes visible.")]
    [SerializeField] private float hintRange = 4.5f;

    [Tooltip("Distance at which the E square + small circled chevron appear.")]
    [SerializeField] private float interactRange = 2.0f;

    [SerializeField] private LayerMask interactableMask = ~0;

    [Header("Indicator Sizes")]
    [SerializeField] private float hintCircleSize = 52f;
    [SerializeField] private float keySquareSize = 54f;
    [SerializeField] private float smallCircleSize = 28f;
    [SerializeField] private float iconGap = 5f;
    [SerializeField] private int keyFontSize = 44;

    [Header("Indicator Colors")]
    [SerializeField] private Color circleFillColor = new Color(0f, 0f, 0f, 0.78f);
    [SerializeField] private Color circleBorderColor = new Color(0.95f, 0.95f, 0.95f, 0.95f);
    [SerializeField] private Color squareFillColor = new Color(0f, 0f, 0f, 1f);
    [SerializeField] private Color squareBorderColor = new Color(0.6f, 0.6f, 0.6f, 0.9f);
    [SerializeField] private Color symbolColor = Color.white;

    private Camera playerCamera;
    private IInteractable closestInteractable;
    private float closestDistance = float.MaxValue;

    private GUIStyle keyStyle;
    private Texture2D chevronCircleTexture;
    private Texture2D squareFillTexture;
    private Texture2D squareBorderTexture;
    private Texture2D blockedIconTexture;


    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;
            return;
        }

        playerCamera = GetComponentInChildren<Camera>();
        if (playerCamera == null)
            playerCamera = Camera.main;
    }

    void Update()
    {
                if (InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen)
            return;

        if (!IsOwner) return;

        FindClosestInteractable();

        if (closestInteractable != null && closestDistance <= interactRange)
        {
            if (Keys.Down(GameKey.Interact) && !GameFlow.InputBlocked)
            {
                closestInteractable.Interact(gameObject);
            }
        }
    }

    private void FindClosestInteractable()
    {
        closestInteractable = null;
        closestDistance = float.MaxValue;

        Collider[] hits = Physics.OverlapSphere(transform.position, hintRange, interactableMask);
        foreach (Collider hit in hits)
        {
            IInteractable interactable = hit.GetComponentInParent<IInteractable>();
            if (interactable == null || !interactable.CanInteract(gameObject))
                continue;

            float dist = Vector3.Distance(transform.position, interactable.GetIndicatorWorldPosition());
            if (dist < closestDistance)
            {
                closestDistance = dist;
                closestInteractable = interactable;
            }
        }
    }

    void OnGUI()
    {
                if (InventoryManager.LocalInstance != null && InventoryManager.LocalInstance.IsOpen)
            return;

        if (!IsOwner || closestInteractable == null || RulesUI.Watching) return;
        if (playerCamera == null) return;
                if (closestInteractable is Door door && !door.showIndicator)
            return;


        Vector3 worldPos = closestInteractable.GetIndicatorWorldPosition();
        Vector3 screenPos = playerCamera.WorldToScreenPoint(worldPos);

        // Do not draw if the object is behind the camera
        if (screenPos.z <= 0f) return;

        EnsureStylesAndTextures();

        float guiX = screenPos.x;
        float guiY = Screen.height - screenPos.y;

        bool canPress = closestDistance <= interactRange;

                        bool isBlocked = false;
        if (closestInteractable is WorldItem worldItem &&
            worldItem.ItemData != null &&
            InventoryManager.LocalInstance != null)
        {
            isBlocked = !CanShowPickupPrompt(InventoryManager.LocalInstance, worldItem.ItemData);
        }


        if (canPress)
        {
            Rect squareRect = new Rect(
                guiX - keySquareSize * 0.5f,
                guiY - keySquareSize * 0.5f,
                keySquareSize,
                keySquareSize
            );
            DrawBorderedSquare(squareRect, 2f);

            if (isBlocked)
            {
                float pad = 8f;
                Rect iconRect = new Rect(
                    squareRect.x + pad,
                    squareRect.y + pad,
                    squareRect.width - pad * 2f,
                    squareRect.height - pad * 2f
                );
                GUI.DrawTexture(iconRect, blockedIconTexture);
            }
            else
            {
                string key = Keys.Label(GameKey.Interact).ToUpperInvariant();
                keyStyle.fontSize = key.Length == 1 ? keyFontSize : Mathf.Max(11, keyFontSize * 2 / (key.Length + 2));
                GUI.Label(squareRect, key, keyStyle);
            }

            Rect smallCircleRect = new Rect(
                guiX - smallCircleSize * 0.5f,
                squareRect.yMax + iconGap,
                smallCircleSize,
                smallCircleSize
            );
            GUI.DrawTexture(smallCircleRect, chevronCircleTexture);
        }

        else
        {
            // Larger circled chevron when approaching
            Rect circleRect = new Rect(
                guiX - hintCircleSize * 0.5f,
                guiY - hintCircleSize * 0.5f,
                hintCircleSize,
                hintCircleSize
            );
            GUI.DrawTexture(circleRect, chevronCircleTexture);
        }
    }

    private void DrawBorderedSquare(Rect rect, float borderThickness)
    {
        // Outer gray border
        GUI.DrawTexture(rect, squareBorderTexture);

        // Inner pure black fill
        Rect inner = new Rect(
            rect.x + borderThickness,
            rect.y + borderThickness,
            rect.width - borderThickness * 2f,
            rect.height - borderThickness * 2f
        );
        GUI.DrawTexture(inner, squareFillTexture);
    }

    private void EnsureStylesAndTextures()
    {
        if (keyStyle == null)
        {
            keyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = keyFontSize,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleCenter
            };
        }
        keyStyle.fontSize = keyFontSize;
        keyStyle.normal.textColor = symbolColor;

        if (squareFillTexture == null)
        {
            squareFillTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            squareFillTexture.SetPixel(0, 0, squareFillColor);
            squareFillTexture.Apply();
        }

        if (squareBorderTexture == null)
        {
            squareBorderTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            squareBorderTexture.SetPixel(0, 0, squareBorderColor);
            squareBorderTexture.Apply();
        }

        if (chevronCircleTexture == null)
        {
            chevronCircleTexture = CreateChevronCircleTexture(128);
        }

                if (blockedIconTexture == null)
        {
            blockedIconTexture = CreateBlockedIconTexture(128);
        }

    }

    private Texture2D CreateChevronCircleTexture(int res)
    {
        Texture2D tex = new Texture2D(res, res, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        Vector2 center = new Vector2((res - 1) * 0.5f, (res - 1) * 0.5f);
        float outerRadius = res * 0.47f;
        float borderThickness = res * 0.055f;
        float innerRadius = outerRadius - borderThickness;

        // Downward chevron segment endpoints (in texture space, Y increases upward)
        Vector2 pLeft = new Vector2(res * 0.24f, res * 0.58f);
        Vector2 pBottom = new Vector2(res * 0.50f, res * 0.31f);
        Vector2 pRight = new Vector2(res * 0.76f, res * 0.58f);
        float chevronHalfWidth = res * 0.07f;

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                Vector2 p = new Vector2(x, y);
                float distFromCenter = Vector2.Distance(p, center);

                // Base translucent black fill inside outer radius
                float outerMask = Mathf.Clamp01((outerRadius - distFromCenter) * 0.9f + 0.5f);
                Color col = circleFillColor;
                col.a *= outerMask;

                // White circular border ring
                float ringMask = Mathf.Clamp01((distFromCenter - innerRadius) * 0.9f + 0.5f) * outerMask;
                if (ringMask > 0f)
                {
                    col = Color.Lerp(col, circleBorderColor, ringMask * circleBorderColor.a);
                    col.a = Mathf.Max(col.a, ringMask * circleBorderColor.a);
                }

                // Thick white downward chevron
                float dLeft = DistanceToSegment(p, pLeft, pBottom);
                float dRight = DistanceToSegment(p, pBottom, pRight);
                float chevronDist = Mathf.Min(dLeft, dRight);
                float chevronMask = Mathf.Clamp01((chevronHalfWidth - chevronDist) * 0.9f + 0.5f);

                if (chevronMask > 0f)
                {
                    col = Color.Lerp(col, symbolColor, chevronMask);
                    col.a = Mathf.Max(col.a, chevronMask * symbolColor.a);
                }

                tex.SetPixel(x, y, col);
            }
        }

        tex.Apply();
        return tex;
    }

    private float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

        private Texture2D CreateBlockedIconTexture(int res)
    {
        Texture2D tex = new Texture2D(res, res, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        Vector2 center = new Vector2((res - 1) * 0.5f, (res - 1) * 0.5f);
        float outerRadius = res * 0.42f;
        float thickness = res * 0.11f;
        float innerRadius = outerRadius - thickness;

        // Çapraz çizgi uçları (sol üst -> sağ alt)
        Vector2 pStart = center + new Vector2(-outerRadius * 0.65f, outerRadius * 0.65f);
        Vector2 pEnd = center + new Vector2(outerRadius * 0.65f, -outerRadius * 0.65f);

        Color red = new Color(0.95f, 0.22f, 0.22f, 1f);

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                Vector2 p = new Vector2(x, y);
                float dist = Vector2.Distance(p, center);

                float outerMask = Mathf.Clamp01((outerRadius - dist) * 0.9f + 0.5f);
                float ringMask = Mathf.Clamp01((dist - innerRadius) * 0.9f + 0.5f) * outerMask;

                float slashDist = DistanceToSegment(p, pStart, pEnd);
                float slashMask = Mathf.Clamp01((thickness * 0.5f - slashDist) * 0.9f + 0.5f) * outerMask;

                float a = Mathf.Clamp01(Mathf.Max(ringMask, slashMask));
                tex.SetPixel(x, y, new Color(red.r, red.g, red.b, a));
            }
        }

        tex.Apply();
        return tex;
    }

    private bool CanShowPickupPrompt(InventoryManager inv, ItemData item)
    {
        if (item.isStackable)
        {
            for (int i = 0; i < InventoryManager.SlotCount; i++)
            {
                InventorySlot s = inv.Slots[i];
                if (!s.IsEmpty && s.item == item && s.amount < item.maxStack)
                    return true;
            }
        }

        if ((item.itemType == ItemType.Key || item.itemType == ItemType.Flashlight) && inv.HasItemOfType(item.itemType))
            return false;

        return inv.HasFreeSlot();
    }


    void OnDestroy()
    {
        if (chevronCircleTexture != null) Destroy(chevronCircleTexture);
        if (squareFillTexture != null) Destroy(squareFillTexture);
        if (squareBorderTexture != null) Destroy(squareBorderTexture);
        if (blockedIconTexture != null) Destroy(blockedIconTexture);

    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 1f, 0f, 0.25f);
        Gizmos.DrawWireSphere(transform.position, hintRange);

        Gizmos.color = new Color(0f, 1f, 0f, 0.35f);
        Gizmos.DrawWireSphere(transform.position, interactRange);
    }
}
