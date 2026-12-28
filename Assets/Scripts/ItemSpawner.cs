using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Spreads the collectable items randomly through the house at the start of each match.
/// Runs on the server only. Lives on the MatchManager object.
/// </summary>
public class ItemSpawner : NetworkBehaviour
{
    [Serializable]
    public class Entry
    {
        public GameObject prefab;
        [Min(0)] public int perPlayer = 1;
        [Tooltip("Resting pose and height above the surface, measured by the house import tool.")]
        public Quaternion restRotation = Quaternion.identity;
        public float heightOffset;
    }

    public static ItemSpawner Instance { get; private set; }

    [Header("What to spawn (amount per player)")]
    public List<Entry> items = new List<Entry>();

    [Header("Where to spawn")]
    [Tooltip("Minimum distance between two items in meters.")]
    public float minDistance = 1.2f;
    [Tooltip("Chance to use a spot on furniture instead of the floor.")]
    [Range(0f, 1f)] public float furnitureChance = 0.65f;
    public string[] roomNames = new string[0];
    public Vector3[] points = new Vector3[0];
    public int[] pointRooms = new int[0];
    public bool[] pointOnFurniture = new bool[0];

    void Awake()
    {
        Instance = this;
    }

    public void SpawnForMatch(int playerCount)
    {
        if (!IsServer) return;
        ClearAll();

        foreach (Placement p in Plan(playerCount))
        {
            GameObject go = Instantiate(p.entry.prefab, p.position, p.rotation);
            go.GetComponent<NetworkObject>().Spawn(true);
            // For testing: click the line in the console and the item lights up in the hierarchy
            Debug.Log($"[Items] {p.entry.prefab.name}: {roomNames[p.room]} {p.position:F1}", go);
        }
    }

    /// <summary>Removes every item that is still lying around, including dropped ones.</summary>
    public void ClearAll()
    {
        if (!IsServer) return;
        foreach (NetworkObject netObj in new List<NetworkObject>(NetworkManager.Singleton.SpawnManager.SpawnedObjectsList))
        {
            if (netObj != null && netObj.GetComponent<WorldItem>() != null) netObj.Despawn(true);
        }
    }

    // --- Rooms ---

    /// <summary>Room at this place on the floor, -1 in the start hallway, on stairs and outside.</summary>
    public int RoomAt(Vector3 feet)
    {
        int best = -1;
        float bestDistance = 3.5f * 3.5f;
        for (int i = 0; i < points.Length; i++)
        {
            if (pointOnFurniture[i] || Mathf.Abs(points[i].y - feet.y) > 1.2f) continue;
            float distance = (points[i] - feet).sqrMagnitude;
            if (distance < bestDistance) (best, bestDistance) = (pointRooms[i], distance);
        }
        return best;
    }

    public Vector3 RoomCenter(int room)
    {
        Vector3 sum = Vector3.zero;
        int count = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (pointRooms[i] != room || pointOnFurniture[i]) continue;
            sum += points[i];
            count++;
        }
        return count == 0 ? Vector3.zero : sum / count;
    }

    public Vector3 RandomFloorPoint(int room)
    {
        var options = new List<Vector3>();
        for (int i = 0; i < points.Length; i++) if (pointRooms[i] == room && !pointOnFurniture[i]) options.Add(points[i]);
        return options.Count == 0 ? RoomCenter(room) : options[Random.Range(0, options.Count)];
    }

    /// <summary>Server only: one more item of this type somewhere in the house.</summary>
    public void SpawnOne(ItemType type)
    {
        Entry entry = items.Find(e => e.prefab.GetComponent<WorldItem>().ItemData.itemType == type);
        if (IsServer && entry != null) Place(entry, Random.Range(0, roomNames.Length));
    }

    /// <summary>Server only: takes an item out of this room and hides it in another one.</summary>
    public void MoveOneFrom(int room)
    {
        if (!IsServer) return;
        foreach (WorldItem item in FindObjectsByType<WorldItem>(FindObjectsSortMode.None))
        {
            if (!item.IsSpawned || RoomAt(item.transform.position) != room) continue;
            Entry entry = items.Find(e => e.prefab.GetComponent<WorldItem>().ItemData == item.ItemData);
            if (entry == null) continue;
            item.NetworkObject.Despawn(true);
            Place(entry, (room + Random.Range(1, roomNames.Length)) % roomNames.Length);
            return;
        }
    }

    private void Place(Entry entry, int room)
    {
        Vector3 position = RandomFloorPoint(room) + Vector3.up * entry.heightOffset;
        GameObject go = Instantiate(entry.prefab, position, Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up) * entry.restRotation);
        go.GetComponent<NetworkObject>().Spawn(true);
        Debug.Log($"[Items] {entry.prefab.name}: {roomNames[room]} {position:F1}", go);
    }

    public struct Placement
    {
        public Entry entry;
        public Vector3 position;
        public Quaternion rotation;
        public int room;
    }

    /// <summary>Picks a random spot for every item, spread evenly over the rooms.</summary>
    public List<Placement> Plan(int playerCount)
    {
        var result = new List<Placement>();
        var queue = new List<Entry>();
        foreach (Entry e in items)
            for (int i = 0; i < e.perPlayer * playerCount; i++) queue.Add(e);
        Shuffle(queue);

        int rooms = roomNames.Length;
        var byRoom = new List<int>[rooms];
        for (int r = 0; r < rooms; r++) byRoom[r] = new List<int>();
        for (int i = 0; i < points.Length; i++) byRoom[pointRooms[i]].Add(i);
        foreach (List<int> list in byRoom) Shuffle(list);

        var used = new List<Vector3>();
        var count = new int[rooms];
        foreach (Entry e in queue)
        {
            var order = new List<int>();
            for (int r = 0; r < rooms; r++) order.Add(r);
            Shuffle(order);
            order.Sort((a, b) => count[a].CompareTo(count[b]));

            bool wantFurniture = Random.value < furnitureChance;
            foreach (int r in order)
            {
                int index = Take(byRoom[r], wantFurniture, used);
                if (index < 0) continue;

                count[r]++;
                used.Add(points[index]);
                result.Add(new Placement
                {
                    entry = e,
                    room = r,
                    position = points[index] + Vector3.up * e.heightOffset,
                    rotation = Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up) * e.restRotation
                });
                break;
            }
        }
        return result;
    }

    private int Take(List<int> candidates, bool wantFurniture, List<Vector3> used)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            for (int k = 0; k < candidates.Count; k++)
            {
                int i = candidates[k];
                if (pass == 0 && pointOnFurniture[i] != wantFurniture) continue;

                bool free = true;
                foreach (Vector3 u in used)
                    if ((u - points[i]).sqrMagnitude < minDistance * minDistance) { free = false; break; }
                if (!free) continue;

                candidates.RemoveAt(k);
                return i;
            }
        }
        return -1;
    }

    private static void Shuffle<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
