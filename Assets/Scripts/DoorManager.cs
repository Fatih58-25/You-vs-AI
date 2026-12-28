using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Keeps all doors in sync for every player. Lives on the MatchManager object.
/// One bit per door, so at most 64 doors.
/// </summary>
public class DoorManager : NetworkBehaviour
{
    public static DoorManager Instance { get; private set; }

    public Door[] doors = new Door[0];

    [Header("Sound")]
    [Tooltip("Used by all doors. Add as many as you like, one is picked at random each time. Every door plays it with a slightly different pitch.")]
    public AudioClip[] doorSounds = new AudioClip[0];
    [Range(0f, 1f)] public float doorVolume = 0.8f;

    private readonly NetworkVariable<ulong> openDoors = new NetworkVariable<ulong>(
        0UL,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    void Awake()
    {
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        openDoors.OnValueChanged += OnDoorsChanged;
        Apply(openDoors.Value, true);
    }

    public override void OnNetworkDespawn()
    {
        openDoors.OnValueChanged -= OnDoorsChanged;
    }

    private void OnDoorsChanged(ulong previous, ulong current)
    {
        Apply(current, false);
    }

    private void Apply(ulong state, bool instant)
    {
        for (int i = 0; i < doors.Length; i++)
        {
            if (doors[i] == null) continue;
            bool open = (state & (1UL << i)) != 0;
            if (instant || doors[i].IsOpen != open) doors[i].SetOpen(open, instant);
        }
    }

    /// <summary>Random door sound, never the same one twice in a row. Null if none is set.</summary>
    public AudioClip GetDoorSound(AudioClip previous)
    {
        AudioClip pick = null;
        int count = 0;
        foreach (AudioClip clip in doorSounds)
        {
            if (clip == null || clip == previous) continue;
            count++;
            if (Random.Range(0, count) == 0) pick = clip;
        }
        // Only one sound in the list: use it again
        return pick != null || System.Array.IndexOf(doorSounds, previous) < 0 ? pick : previous;
    }

    public void RequestToggle(int index)
    {
        ToggleServerRpc(index);
    }

    [ServerRpc(RequireOwnership = false)]
    private void ToggleServerRpc(int index)
    {
        if (index < 0 || index >= doors.Length || doors[index] == null || doors[index].locked) return;

        bool open = (openDoors.Value & (1UL << index)) == 0;
        SetDoor(index, open);
        if (open && doors[index].autoCloseSeconds > 0f) StartCoroutine(AutoClose(index));
    }

    /// <summary>Server only.</summary>
    public void SetOpen(int index, bool open)
    {
        if (!IsServer) return;
        SetDoor(index, open);
        if (open && doors[index].autoCloseSeconds > 0f) StartCoroutine(AutoClose(index));
    }

    /// <summary>Server only: the door of a start chamber.</summary>
    public void SetChamber(int chamber, bool open)
    {
        foreach (Door door in doors)
            if (IsServer && door != null && door.Chamber == chamber) SetDoor(door.index, open);
    }

    /// <summary>Server only: slams or opens the normal door closest to this place.</summary>
    public void ToggleNearest(Vector3 place)
    {
        Door best = null;
        foreach (Door door in doors)
        {
            if (door == null || door.locked || door.Chamber >= 0 || Mathf.Abs(door.Middle.y - 1f - place.y) > 1.5f) continue;
            if (best == null || (door.Middle - place).sqrMagnitude < (best.Middle - place).sqrMagnitude) best = door;
        }
        if (IsServer && best != null) SetDoor(best.index, !best.IsOpen);
    }

    private void SetDoor(int index, bool open)
    {
        ulong bit = 1UL << index;
        openDoors.Value = open ? openDoors.Value | bit : openDoors.Value & ~bit;
    }

    private IEnumerator AutoClose(int index)
    {
        yield return new WaitForSeconds(doors[index].autoCloseSeconds);
        // Wait until nobody stands in the doorway
        while (IsPlayerNear(doors[index].Center, 1.1f)) yield return new WaitForSeconds(0.25f);
        SetDoor(index, false);
    }

    private bool IsPlayerNear(Vector3 position, float radius)
    {
        foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject != null && Vector3.Distance(client.PlayerObject.transform.position, position) < radius)
                return true;
        }
        return false;
    }

    /// <summary>Server only: closes every door, e.g. at the start of a match.</summary>
    public void CloseAll()
    {
        if (!IsServer) return;
        StopAllCoroutines();
        openDoors.Value = 0UL;
    }
}
