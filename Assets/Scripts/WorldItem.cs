using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(NetworkObject))]
public class WorldItem : NetworkBehaviour, IInteractable
{
    [Header("Item Settings")]
    [SerializeField] private ItemData itemData;
    [Min(1)] [SerializeField] private int amount = 1;

    [Header("Indicator Offset")]
    [SerializeField] private Vector3 indicatorOffset = new Vector3(0f, 0.35f, 0f);

    public ItemData ItemData => itemData;
    public int Amount => amount;

    private bool isCollected = false;

    public void SetAmount(int newAmount)
    {
        amount = Mathf.Max(1, newAmount);
    }

    public Vector3 GetIndicatorWorldPosition()
    {
        return transform.position + indicatorOffset;
    }

    public bool CanInteract(GameObject interactor)
    {
        return !isCollected && itemData != null && IsSpawned;
    }

    public void Interact(GameObject interactor)
    {
        if (!CanInteract(interactor)) return;

        InventoryManager inv = InventoryManager.LocalInstance;
        if (inv != null)
        {
            if (inv.CanPickupItem(itemData))
            {
                inv.PromptPlaceItem(itemData, amount, NetworkObject);
            }
        }
    }

              public void ConsumeOnServer()
  {
      if (!IsServer || isCollected) return;

      isCollected = true;
      StartCoroutine(DespawnAfterHide());
      HideObjectClientRpc();
  }

    private System.Collections.IEnumerator DespawnAfterHide()
    {
        yield return null;
        if (NetworkObject != null && NetworkObject.IsSpawned)
        {
            NetworkObject.Despawn(false);
        }
    }

    [ClientRpc]
    private void HideObjectClientRpc()
    {
        isCollected = true;
        gameObject.SetActive(false);
    }


}
