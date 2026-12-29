using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Keeps all doors and their swing directions in sync for every player.
/// One bit per door, so at most 64 doors.
/// </summary>
public class DoorManager : NetworkBehaviour
{
    public static DoorManager Instance { get; private set; }

    public Door[] doors = new Door[0];

    [Header("Sound")]
    [Tooltip("Used by all doors. Add as many as you like, one is picked at random each time.")]
    public AudioClip[] doorSounds = new AudioClip[0];
    [Range(0f, 1f)] public float doorVolume = 0.8f;
    [Tooltip("When the AI slams all doors at once.")]
    public AudioClip slamSound;

    private readonly NetworkVariable<ulong> openDoors = new NetworkVariable<ulong>(
        0UL,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // 0 = normal (+openAngles), 1 = reversed (-openAngles)
    private readonly NetworkVariable<ulong> doorDirections = new NetworkVariable<ulong>(
        0UL,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private ulong lastAppliedDirections;


    void Awake()
    {
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        openDoors.OnValueChanged += OnDoorsChanged;
        doorDirections.OnValueChanged += OnDirectionsChanged;
        Apply(openDoors.Value, doorDirections.Value, true);
    }

    public override void OnNetworkDespawn()
    {
        openDoors.OnValueChanged -= OnDoorsChanged;
        doorDirections.OnValueChanged -= OnDirectionsChanged;
    }

    private void OnDoorsChanged(ulong previous, ulong current)
    {
        Apply(current, doorDirections.Value, false);
    }

    private void OnDirectionsChanged(ulong previous, ulong current)
    {
        Apply(openDoors.Value, current, false);
    }

    private void Apply(ulong state, ulong dirs, bool instant)
{
    for (int i = 0; i < doors.Length; i++)
    {
        if (doors[i] == null) continue;
        ulong bit = 1UL << i;
        bool open = (state & bit) != 0;
        int dirSign = (dirs & bit) != 0 ? -1 : 1;
        bool dirChanged = ((lastAppliedDirections ^ dirs) & bit) != 0;

        if (instant || doors[i].IsOpen != open || (open && dirChanged))
            doors[i].SetOpen(open, dirSign, instant);
    }
    lastAppliedDirections = dirs;
}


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
        return pick != null || System.Array.IndexOf(doorSounds, previous) < 0 ? pick : previous;
    }

    public void RequestToggle(int index)
    {
        ToggleServerRpc(index, 1);
    }

    public void RequestToggle(int index, int dirSign)
    {
        ToggleServerRpc(index, dirSign < 0 ? -1 : 1);
    }

    public void RequestOpen(int index, int dirSign)
    {
        OpenServerRpc(index, dirSign < 0 ? -1 : 1);
    }

        /// <summary>Throttled sync while a player is physically pushing a door partway open.</summary>
    public void RequestPushProgress(int index, float progress)
    {
        if (!IsSpawned || index < 0 || index >= doors.Length || doors[index] == null || doors[index].locked) return;
        PushProgressServerRpc(index, Mathf.Clamp(progress, -1.05f, 1.05f));
    }

    [ServerRpc(RequireOwnership = false)]
    private void PushProgressServerRpc(int index, float progress, ServerRpcParams rpc = default)
    {
        if (index < 0 || index >= doors.Length || doors[index] == null || doors[index].locked) return;
        PushProgressClientRpc(index, progress, rpc.Receive.SenderClientId);
    }

    [ClientRpc]
    private void PushProgressClientRpc(int index, float progress, ulong senderId)
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClientId == senderId) return;
        if (index >= 0 && index < doors.Length && doors[index] != null)
            doors[index].ApplyRemotePush(progress);
    }


    [ServerRpc(RequireOwnership = false)]
    private void ToggleServerRpc(int index, int dirSign)
    {
        if (index < 0 || index >= doors.Length || doors[index] == null || doors[index].locked) return;

        bool open = (openDoors.Value & (1UL << index)) == 0;
        SetDoor(index, open, dirSign);
        if (open && doors[index].autoCloseSeconds > 0f) StartCoroutine(AutoClose(index));
    }

    [ServerRpc(RequireOwnership = false)]
    private void OpenServerRpc(int index, int dirSign)
    {
        if (index < 0 || index >= doors.Length || doors[index] == null || doors[index].locked) return;

        bool alreadyOpen = (openDoors.Value & (1UL << index)) != 0;
        if (alreadyOpen) return;

        SetDoor(index, true, dirSign);
        if (doors[index].autoCloseSeconds > 0f) StartCoroutine(AutoClose(index));
    }

    /// <summary>Server only.</summary>
    public void SetOpen(int index, bool open, int dirSign = 1)
    {
        if (!IsServer) return;
        SetDoor(index, open, dirSign);
        if (open && doors[index].autoCloseSeconds > 0f) StartCoroutine(AutoClose(index));
    }

    /// <summary>Server only: the door of a start chamber.</summary>
    public void SetChamber(int chamber, bool open)
    {
        foreach (Door door in doors)
            if (IsServer && door != null && door.Chamber == chamber) SetDoor(door.index, open, 1);
    }

    /// <summary>Server only: every door of the house flies open and shut at once. The start chambers stay as they are.</summary>
    public void SlamAll()
    {
        if (!IsServer) return;
        SlamClientRpc();
        ulong stays = 0UL;
        for (int i = 0; i < doors.Length; i++) if (doors[i] != null && doors[i].Chamber >= 0) stays |= 1UL << i;
        openDoors.Value &= stays;
    }

    [ClientRpc]
    private void SlamClientRpc() => StartCoroutine(Slam());

    private IEnumerator Slam()
    {
        var near = new System.Collections.Generic.List<Door>();
        for (int i = 0; i < doors.Length; i++)
        {
            if (doors[i] == null || doors[i].locked || doors[i].Chamber >= 0) continue;
            doors[i].Slam(i % 4 * 0.02f);
            near.Add(doors[i]);
        }
        yield return new WaitForSeconds(Door.SlamSeconds);
        // The whole house shakes, and the closest doors can be heard one by one
        Camera ears = Camera.main;
        if (ears == null) yield break;
        House.PlayEverywhere(slamSound, 0.75f);
        near.Sort((a, b) => (a.Middle - ears.transform.position).sqrMagnitude.CompareTo((b.Middle - ears.transform.position).sqrMagnitude));
        for (int i = 0; i < Mathf.Min(4, near.Count); i++)
        {
            House.PlayAt(slamSound, near[i].Middle, 1f, 22f);
            yield return new WaitForSeconds(0.03f);
        }
    }

    private void SetDoor(int index, bool open, int dirSign)
    {
        ulong bit = 1UL << index;
        if (open)
        {
            doorDirections.Value = dirSign < 0 ? (doorDirections.Value | bit) : (doorDirections.Value & ~bit);
            openDoors.Value |= bit;
        }
        else
        {
            openDoors.Value &= ~bit;
        }
    }

    private IEnumerator AutoClose(int index)
    {
        yield return new WaitForSeconds(doors[index].autoCloseSeconds);
        while (IsPlayerNear(doors[index].Center, 1.1f)) yield return new WaitForSeconds(0.25f);
        SetDoor(index, false, 1);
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
        doorDirections.Value = 0UL;
        lastAppliedDirections = 0UL;

    }
}
