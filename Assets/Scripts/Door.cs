using UnityEngine;

/// <summary>
/// A door the player can open and close with E. The open/closed state is synced by DoorManager,
/// this component only plays the animation.
/// </summary>
public class Door : MonoBehaviour, IInteractable
{
    [Header("Set up by the house import tool")]
    public int index;
    public Transform[] leaves = new Transform[0];
    public float[] openAngles = new float[0];
    [Tooltip("Where the E indicator appears, in local space of the first leaf.")]
    public Vector3 handleLocal;

    [Header("Rules")]
    [Tooltip("Locked doors cannot be used at all.")]
    public bool locked;
    [Tooltip("Can only be opened from the inside (start chambers).")]
    public bool openFromInsideOnly;
    public Vector3 insideDirection = Vector3.forward;
    [Tooltip("Closes by itself after this many seconds. 0 = stays open.")]
    public float autoCloseSeconds;

    [Header("Animation")]
    public float openDuration = 0.65f;

    public bool IsOpen { get; private set; }
    public bool IsMoving => !Mathf.Approximately(progress, IsOpen ? 1f : 0f);

    private Quaternion[] closedRotations;
    private Collider[] leafColliders;
    private Vector3 center;
    private float progress;
    private AudioSource audioSource;

    void Awake()
    {
        closedRotations = new Quaternion[leaves.Length];
        for (int i = 0; i < leaves.Length; i++) closedRotations[i] = leaves[i].rotation;

        leafColliders = new Collider[leaves.Length];
        for (int i = 0; i < leaves.Length; i++) leafColliders[i] = leaves[i].GetComponent<Collider>();

        if (leaves.Length > 0)
        {
            Bounds all = leaves[0].GetComponent<Renderer>().bounds;
            foreach (Transform leaf in leaves) all.Encapsulate(leaf.GetComponent<Renderer>().bounds);
            Middle = all.center;
            if (leaves[0].name.StartsWith("Kammer_")) Chamber = int.Parse(leaves[0].name.Substring(7, 2)) - 1;
        }

        center = leaves.Length > 0 ? leaves[0].TransformPoint(handleLocal) : transform.position;
    }

    public Vector3 Center => center;
    /// <summary>Middle of the closed door.</summary>
    public Vector3 Middle { get; private set; }
    /// <summary>Number of the start chamber behind this door, -1 for all other doors.</summary>
    public int Chamber { get; private set; } = -1;

    public Vector3 GetIndicatorWorldPosition()
    {
        return leaves.Length > 0 ? leaves[0].TransformPoint(handleLocal) : transform.position;
    }

    public bool CanInteract(GameObject interactor)
    {
        if (locked || IsMoving) return false;
        if (DoorManager.Instance == null || !DoorManager.Instance.IsSpawned) return false;

        GameRules rules = GameRules.Instance;
        if (Chamber >= 0 && rules != null && rules.TryGetLocal(out GameRules.Seat me))
        {
            // Prisoners stay inside. For the escape everyone can get back into the own chamber
            if (me.role == GameRules.Role.Hacked || me.role == GameRules.Role.Hologram || rules.CurrentPhase == GameRules.Phase.Escape) return me.chamber == Chamber && rules.CurrentPhase == GameRules.Phase.Escape && !IsOpen;
        }

        if (openFromInsideOnly)
        {
            if (IsOpen) return false;
            return Vector3.Dot(interactor.transform.position - center, insideDirection) > 0f;
        }
        return true;
    }

    public void Interact(GameObject interactor)
    {
        if (!CanInteract(interactor)) return;
        RulesUI.Learned(3);
        DoorManager.Instance.RequestToggle(index);
    }

    public void SetOpen(bool open, bool instant)
    {
        IsOpen = open;
        if (instant)
        {
            progress = open ? 1f : 0f;
            ApplyPose();
            SetColliders(true);
        }
        else if (IsMoving)
        {
            // No collision while swinging, so nobody gets stuck in the door
            SetColliders(false);
            PlaySound();
        }
    }

    /// <summary>All doors share the sounds of the DoorManager, but each door gets its own pitch and loudness.</summary>
    private void PlaySound()
    {
        if (DoorManager.Instance == null) return;
        AudioClip clip = DoorManager.Instance.GetDoorSound(audioSource != null ? audioSource.clip : null);
        if (clip == null) return;

        if (audioSource == null)
        {
            audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 1f;
            audioSource.dopplerLevel = 0f;
            audioSource.rolloffMode = AudioRolloffMode.Linear;
            audioSource.minDistance = 1.5f;
            audioSource.maxDistance = 16f;
        }

        // Derived from the door number, so a door sounds the same every time and for every player
        float variation = Mathf.Repeat(index * 0.618034f, 1f);
        float pitch = Mathf.Lerp(0.84f, 1.16f, variation);
        if (leaves.Length > 1) pitch *= 0.88f; // double doors are heavier
        if (!IsOpen) pitch *= 1.05f;
        audioSource.pitch = pitch;
        audioSource.volume = Mathf.Lerp(0.75f, 1f, Mathf.Repeat(index * 0.381966f, 1f)) * DoorManager.Instance.doorVolume;
        audioSource.clip = clip;
        audioSource.Play();
    }

    void Update()
    {
        if (!IsMoving) return;

        progress = Mathf.MoveTowards(progress, IsOpen ? 1f : 0f, Time.deltaTime / Mathf.Max(0.05f, openDuration));
        ApplyPose();
        if (!IsMoving) SetColliders(true);
    }

    private void ApplyPose()
    {
        float eased = Mathf.SmoothStep(0f, 1f, progress);
        for (int i = 0; i < leaves.Length; i++)
            leaves[i].rotation = Quaternion.AngleAxis(openAngles[i] * eased, Vector3.up) * closedRotations[i];
    }

    private void SetColliders(bool on)
    {
        foreach (Collider c in leafColliders)
            if (c != null) c.enabled = on;
    }
}
