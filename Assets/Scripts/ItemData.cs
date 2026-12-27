using UnityEngine;

public enum ItemType
{
    Key,
    Battery,
    Healing,
    EnergyDrink,
    Flashlight,
    Tool,
    Other,
    Snack
}

[CreateAssetMenu(fileName = "NewItemData", menuName = "Game/Inventory/Item Data")]
public class ItemData : ScriptableObject
{
    [Header("Basic Info")]
    public string itemId;
    public string itemName;

    [TextArea(2, 5)]
    [Tooltip("Description of what this item does, shown in the inventory and inspect view.")]
    public string description;

    public ItemType itemType = ItemType.Other;

    [Header("Visuals")]
    public Sprite icon;
    [Tooltip("Optional 3D prefab used when dropping the item or inspecting it.")]
    public GameObject worldPrefab;

    [Header("Inventory Rules")]
    public bool isStackable = false;
    [Min(1)] public int maxStack = 1;

    [Header("Context Menu Options")]
    public bool canUse = true;
    public bool canInspect = true;
    public bool canDrop = true;
}
