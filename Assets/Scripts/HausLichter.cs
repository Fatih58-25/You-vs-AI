using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Schaltet nur die Lampen in der Naehe der Kamera ein. Alle Lampen werfen Schatten,
/// damit kein Licht durch Waende faellt. Viele gleichzeitig waeren aber zu teuer.
/// </summary>
[ExecuteAlways]
public class HausLichter : MonoBehaviour
{
    public static HausLichter Instance { get; private set; }

    [Tooltip("So viele Lampen duerfen gleichzeitig an sein.")]
    [Range(1, 40)] public int maxLampen = 14;

    [Tooltip("Lampen, die weiter weg sind, bleiben aus (Meter).")]
    public float maxEntfernung = 24f;

    [Tooltip("Sekunden zum weichen Ein- und Ausblenden.")]
    public float blendzeit = 0.4f;

    [Tooltip("Gesamthelligkeit aller Lampen im Haus.")]
    [Range(0f, 3f)] public float helligkeit = 1f;

    [Header("Stromausfall")]
    [Tooltip("Lampen mit einem dieser Woerter im Namen brauchen keinen Strom: Mond, Kerzen, Feuer.")]
    public string[] ohneStrom = { "Moon", "SkyFill", "Candle", "Fire", "Furnace", "Coal", "Oil", "Lantern", "Laterne", "TeaLight", "GlassGlow", "B_Wine_Table" };
    [Tooltip("Leuchtende Materialien, die ohne Strom weiter leuchten.")]
    public string[] gluehtOhneStrom = { "Ember", "Flame", "flame", "StainedGlass", "RedString" };
    [Tooltip("So viel vom Grundlicht bleibt, wenn der Strom weg ist.")]
    [Range(0f, 1f)] public float restlicht = 0.12f;
    public AudioClip flackerTon;
    public AudioClip stromausfallTon;

    public List<Light> lampen = new List<Light>();
    public List<float> staerken = new List<float>();

    private readonly List<int> reihenfolge = new List<int>();
    private float[] wertung = new float[0];
    private bool[] aktiv = new bool[0];
    private float naechsterCheck;
    private bool[] brennt;
    private bool stromWeg;
    private bool dunkel;
    private bool gluehen = true;
    private Color grundlicht;
    private float spiegelung;
    private AudioSource ton;
    private readonly List<(Renderer r, int nr)> leuchtend = new List<(Renderer, int)>();
    private static readonly int Leuchten = Shader.PropertyToID("emissiveFactor");

    private void OnEnable()
    {
        Instance = this;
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

        bool weg = MatchManager.Instance != null && MatchManager.Instance.PowerOut;
        bool jetztDunkel = weg && MatchManager.Instance.IsDark;
        if (weg != stromWeg)
        {
            stromWeg = weg;
            naechsterCheck = 0f;
            Spiele(weg ? flackerTon : null);
        }
        if (jetztDunkel != dunkel)
        {
            dunkel = jetztDunkel;
            naechsterCheck = 0f;
            if (dunkel) Spiele(stromausfallTon);
            if (grundlicht == default) (grundlicht, spiegelung) = (RenderSettings.ambientLight, RenderSettings.reflectionIntensity);
            RenderSettings.ambientLight = dunkel ? grundlicht * restlicht : grundlicht;
            RenderSettings.reflectionIntensity = dunkel ? spiegelung * restlicht : spiegelung;
        }
        bool flackert = stromWeg && !dunkel;
        Gluehen(!stromWeg || (flackert && Mathf.PerlinNoise(Time.time * 18f, 0f) > 0.5f));

        if (Time.unscaledTime >= naechsterCheck)
        {
            naechsterCheck = Time.unscaledTime + 0.2f;
            Camera kamera = Camera.main;
            if (kamera == null && Camera.allCamerasCount > 0) kamera = Camera.allCameras[0];
            if (kamera != null) Auswaehlen(blick ?? kamera.transform.position);
        }

        float schritt = blendzeit > 0f ? Time.deltaTime / blendzeit : 1f;
        for (int i = 0; i < lampen.Count && i < aktiv.Length; i++)
        {
            Light l = lampen[i];
            if (l == null) continue;
            float voll = staerken[i] * helligkeit;
            if (Time.time < stoertBis && (l.transform.position - stoerOrt).sqrMagnitude < stoerRadius * stoerRadius && aktiv[i] && !dunkel)
            {
                l.intensity = Mathf.PerlinNoise(Time.time * 15f, i * 3.1f) > 0.55f ? voll : 0f;
                l.enabled = l.intensity > 0.001f;
                continue;
            }
            if (stromWeg && !Brennt(i))
            {
                // Erst unruhig flackern, dann aus
                l.intensity = flackert && aktiv[i] ? voll * (Mathf.PerlinNoise(Time.time * 18f, i * 7.3f) > 0.5f ? 0.8f : 0.05f) : 0f;
                l.enabled = l.intensity > 0.001f;
                continue;
            }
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

    private void Spiele(AudioClip clip)
    {
        if (ton == null) ton = gameObject.AddComponent<AudioSource>();
        ton.Stop();
        if (clip != null) ton.PlayOneShot(clip);
    }

    /// <summary>Am Ueberwachungsbildschirm zaehlt der gezeigte Raum statt der eigenen Kamera.</summary>
    [System.NonSerialized] public Vector3? blick;
    private Vector3 stoerOrt;
    private float stoerRadius, stoertBis;

    /// <summary>Ein Gefangener laesst die Lampen in einem Raum flackern. Ohne Strom gehen sie dabei kurz an.</summary>
    public System.Collections.IEnumerator Stoere(Vector3 ort, float radius, float sekunden)
    {
        if (!dunkel)
        {
            (stoerOrt, stoerRadius, stoertBis) = (ort, radius, Time.time + sekunden);
            yield break;
        }
        Light l = new GameObject("Stoerung").AddComponent<Light>();
        l.transform.position = ort + Vector3.up * 2.1f;
        l.range = radius * 1.4f;
        l.color = new Color(1f, 0.75f, 0.5f);
        for (float t = 0f; t < sekunden; t += Time.deltaTime)
        {
            l.intensity = Mathf.PerlinNoise(Time.time * 15f, 0f) > 0.55f ? 1.6f : 0f;
            yield return null;
        }
        Destroy(l.gameObject);
    }

    /// <summary>Gluehbirnen, Roehren und Bildschirme im Haus an oder aus.</summary>
    private void Gluehen(bool an)
    {
        if (an == gluehen) return;
        gluehen = an;
        if (leuchtend.Count == 0)
        {
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                // Die Kammern haengen am eigenen Strom der KI
                if (r.name.StartsWith("Kammer_") || r.name.StartsWith("Aufzug_") || r.name == "Fluchthalle") continue;
                Material[] stoffe = r.sharedMaterials;
                for (int i = 0; i < stoffe.Length; i++)
                    if (stoffe[i] != null && stoffe[i].HasProperty(Leuchten) && stoffe[i].GetColor(Leuchten).maxColorComponent > 0.01f &&
                        !System.Array.Exists(gluehtOhneStrom, wort => stoffe[i].name.Contains(wort))) leuchtend.Add((r, i));
            }
        }
        var aus = new MaterialPropertyBlock();
        aus.SetColor(Leuchten, Color.black);
        foreach ((Renderer r, int nr) in leuchtend)
            if (r != null) r.SetPropertyBlock(an ? null : aus, nr);
    }

    /// <summary>Leuchtet diese Lampe auch ohne Strom?</summary>
    private bool Brennt(int i)
    {
        if (brennt == null || brennt.Length != lampen.Count)
        {
            brennt = new bool[lampen.Count];
            for (int k = 0; k < brennt.Length; k++)
                brennt[k] = lampen[k] != null && System.Array.Exists(ohneStrom, wort => lampen[k].name.Contains(wort));
        }
        return brennt[i];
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
            if (dunkel && !Brennt(i)) continue; // macht Platz fuer Kerzen und Mondlicht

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
