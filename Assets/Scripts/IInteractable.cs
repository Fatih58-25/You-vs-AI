using UnityEngine;

public interface IInteractable
{
    /// <summary>World position where the ˇ / E indicator should appear.</summary>
    Vector3 GetIndicatorWorldPosition();

    /// <summary>Whether the given player is currently allowed to interact with this object.</summary>
    bool CanInteract(GameObject interactor);

    /// <summary>Called locally when the player presses E within interact range.</summary>
    void Interact(GameObject interactor);
}
