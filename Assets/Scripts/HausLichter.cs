using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Schaltet nur die Lampen in der Naehe der Kamera ein. Alle Lampen werfen Schatten,
/// damit kein Licht durch Waende faellt. Viele gleichzeitig waeren aber zu teuer.
/// </summary>
[ExecuteAlways]
public class HausLichter : MonoBehaviour
{
    [Tooltip("So viele Lampen duerfen gleichzeitig an sein.")]
    [Range(1, 40)] public int maxLampen = 14;

    [Tooltip("Lampen, die weiter weg sind, bleiben aus (Meter).")]
    public float maxEntfernung = 24f;

    [Tooltip("Sekunden zum weichen Ein- und Ausblenden.")]
    public float blendzeit = 0.4f;

    [Tooltip("Gesamthelligkeit aller Lampen im Haus.")]
    [Range(0f, 3f)] public float helligkeit = 1f;

    public List<Light> lampen = new List<Light>();
    public List<float> staerken = new List<float>();

    private readonly List<int> reihenfolge = new List<int>();
    private float[] wertung = new float[0];
    private bool[] aktiv = new bool[0];
    private float naechsterCheck;

    private void OnEnable()
    {
        naechsterCheck = 0f;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.update -= EditorSchritt;
        UnityEditor.EditorApplication.update += EditorSchritt;
#endif
    }

    private void OnDisable()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.update -= EditorSchritt;
#endif
    }

#if UNITY_EDITOR
    private void EditorSchritt()
    {
        if (this == null || Application.isPlaying) return;
        if (Time.realtimeSinceStartup < naechsterCheck) return;
        naechsterCheck = Time.realtimeSinceStartup + 0.5f;
        UnityEditor.SceneView sicht = UnityEditor.SceneView.lastActiveSceneView;
        if (sicht != null && sicht.camera != null) Zeige(sicht.camera.transform.position);
    }
#endif

    private void Update()
    {
        if (!Application.isPlaying) return;

        if (Time.unscaledTime >= naechsterCheck)
        {
            naechsterCheck = Time.unscaledTime + 0.2f;
            Camera kamera = Camera.main;
            if (kamera == null && Camera.allCamerasCount > 0) kamera = Camera.allCameras[0];
            if (kamera != null) Auswaehlen(kamera.transform.position);
        }

        float schritt = blendzeit > 0f ? Time.deltaTime / blendzeit : 1f;
        for (int i = 0; i < lampen.Count && i < aktiv.Length; i++)
        {
            Light l = lampen[i];
            if (l == null) continue;
            float voll = staerken[i] * helligkeit;
            l.intensity = Mathf.MoveTowards(l.intensity, aktiv[i] ? voll : 0f, voll * schritt);
            l.enabled = l.intensity > 0.001f;
        }
    }

    /// <summary>Sofort auf eine Position einstellen, ohne Ueberblenden.</summary>
    public void Zeige(Vector3 position)
    {
        Auswaehlen(position);
        for (int i = 0; i < lampen.Count; i++)
        {
            if (lampen[i] == null) continue;
            lampen[i].intensity = staerken[i] * helligkeit;
            lampen[i].enabled = aktiv[i];
        }
    }

    private void Auswaehlen(Vector3 position)
    {
        int n = lampen.Count;
        if (wertung.Length != n)
        {
            wertung = new float[n];
            aktiv = new bool[n];
        }

        reihenfolge.Clear();
        for (int i = 0; i < n; i++)
        {
            bool vorher = aktiv[i];
            aktiv[i] = false;
            if (lampen[i] == null) continue;

            Vector3 d = lampen[i].transform.position - position;
            d.y *= 3f; // andere Etagen zaehlen als weiter weg
            float entfernung = d.magnitude - lampen[i].range * 0.25f;
            if (vorher) entfernung -= 1.5f; // nicht staendig hin- und herschalten
            if (entfernung > maxEntfernung) continue;
            wertung[i] = entfernung;
            reihenfolge.Add(i);
        }

        reihenfolge.Sort((a, b) => wertung[a].CompareTo(wertung[b]));
        for (int k = 0; k < reihenfolge.Count && k < maxLampen; k++) aktiv[reihenfolge[k]] = true;
    }
}
