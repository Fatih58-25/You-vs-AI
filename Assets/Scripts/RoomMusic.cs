using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Plays one song per room and crossfades when the local player walks into another room.
/// Purely local, nothing is synced. Swap songs in the inspector: drag another clip into the room.
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class RoomMusic : MonoBehaviour
{
    [Serializable]
    public class Room
    {
        public string name;
        public AudioClip song;
        [Range(0f, 1f)] public float volume = 1f;
        [Tooltip("World space boxes that belong to this room.")]
        public Bounds[] areas = new Bounds[0];
    }

    [Range(0f, 1f)] public float volume = 0.7f;
    [Tooltip("Seconds to blend from one song to the next.")]
    public float fadeSeconds = 2.5f;
    [Tooltip("Further away than this from every room = outside.")]
    public float outsideDistance = 1.5f;
    [Tooltip("The first room also plays in the menu, the last one is 'outside'.")]
    public List<Room> rooms = new List<Room>();

    /// <summary>Name of the room the own player is in.</summary>
    public static string CurrentRoom { get; private set; } = "";

    private readonly AudioSource[] sources = new AudioSource[2];
    private readonly float[] levels = new float[2];
    private readonly Room[] playing = new Room[2];
    private readonly Dictionary<AudioClip, float> positions = new Dictionary<AudioClip, float>();
    private int active;
    private Room candidate;
    private float candidateSince;

    void Awake()
    {
        sources[0] = GetComponent<AudioSource>();
        sources[1] = gameObject.AddComponent<AudioSource>();
        foreach (AudioSource s in sources)
        {
            s.Stop();
            s.playOnAwake = false;
            s.loop = true;
            s.spatialBlend = 0f;
            s.volume = 0f;
        }
    }

    void Update()
    {
        if (rooms.Count == 0) return;

        Room room = FindRoom();
        CurrentRoom = room.name;
        if (room != candidate)
        {
            candidate = room;
            candidateSince = Time.unscaledTime;
        }
        // Short delay, so standing in a doorway does not flip back and forth
        if (playing[active] == null || (candidate != playing[active] && Time.unscaledTime - candidateSince > 0.4f))
            SwitchTo(candidate);

        float step = Time.unscaledDeltaTime / Mathf.Max(0.05f, fadeSeconds);
        for (int i = 0; i < 2; i++)
        {
            levels[i] = Mathf.MoveTowards(levels[i], i == active ? 1f : 0f, step);
            // Equal power curve: no volume dip in the middle of the crossfade
            sources[i].volume = Mathf.Sin(levels[i] * Mathf.PI * 0.5f) * volume * (playing[i] != null ? playing[i].volume : 0f);
            if (i != active && levels[i] <= 0f && sources[i].isPlaying) StopSource(i);
        }
    }

    private Room FindRoom()
    {
        if (FPSController.LocalInstance == null) return rooms[0];

        Vector3 position = FPSController.LocalInstance.transform.position;
        Room best = rooms[rooms.Count - 1];
        float bestDistance = outsideDistance * outsideDistance;
        foreach (Room room in rooms)
        {
            foreach (Bounds area in room.areas)
            {
                float distance = area.SqrDistance(position);
                if (distance <= 0f) return room;
                if (distance < bestDistance) { bestDistance = distance; best = room; }
            }
        }
        return best;
    }

    private void SwitchTo(Room room)
    {
        int other = 1 - active;
        if (playing[other] == room)
        {
            // Walked straight back: the old song is still fading out, just bring it back
            active = other;
            return;
        }
        if (playing[active] != null)
        {
            // Replace the quieter of the two
            if (levels[other] > levels[active]) other = active;
            active = other;
        }

        StopSource(active);
        playing[active] = room;
        levels[active] = 0f;
        if (room.song == null) return;
        sources[active].clip = room.song;
        sources[active].Play();
        if (positions.TryGetValue(room.song, out float time) && time < room.song.length) sources[active].time = time;
    }

    private void StopSource(int i)
    {
        // Remember where the song was, so it goes on from there next time
        if (sources[i].clip != null && sources[i].isPlaying) positions[sources[i].clip] = sources[i].time;
        sources[i].Stop();
        playing[i] = null;
    }
}
