using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Main menu: every few seconds the picture and the title break up for a moment, with sound.</summary>
public class MenuGlitch : MonoBehaviour
{
    [Header("Picture")]
    [SerializeField] private Image background;
    [Tooltip("Slight unrest between the glitches.")]
    [SerializeField] [Range(0f, 0.5f)] private float idle = 0.12f;

    [Header("Title")]
    [SerializeField] private RectTransform title;
    [SerializeField] private Text redCopy;
    [SerializeField] private Text blueCopy;
    [SerializeField] private float titleShift = 9f;

    [Header("Timing")]
    [SerializeField] private float minPause = 3f;
    [SerializeField] private float maxPause = 8f;

    [Header("Sound")]
    [SerializeField] private AudioSource source;
    [SerializeField] private AudioClip[] sounds = new AudioClip[0];
    [SerializeField] [Range(0f, 1f)] private float volume = 0.35f;

    private static readonly int Amount = Shader.PropertyToID("_Amount");
    private static readonly int Seed = Shader.PropertyToID("_Seed");

    private Material material;
    private Vector2 titlePosition;
    private float nextIdleSeed;

    void Start()
    {
        // Own copy, so the asset does not change in the editor
        material = new Material(background.material);
        background.material = material;
        titlePosition = title.anchoredPosition;
        Show(0f);
        StartCoroutine(Loop());
    }

    void OnDestroy()
    {
        if (material != null) Destroy(material);
    }

    void Update()
    {
        if (Time.unscaledTime < nextIdleSeed) return;
        nextIdleSeed = Time.unscaledTime + Random.Range(0.12f, 0.35f);
        material.SetFloat(Seed, Random.Range(0f, 100f));
    }

    private IEnumerator Loop()
    {
        while (true)
        {
            yield return new WaitForSecondsRealtime(Random.Range(minPause, maxPause));
            if (GameFlow.Instance != null && GameFlow.Instance.IsBusy) continue;

            if (sounds.Length > 0)
            {
                source.pitch = Random.Range(0.85f, 1.15f);
                source.PlayOneShot(sounds[Random.Range(0, sounds.Length)], volume);
            }

            int pulses = Random.Range(1, 4);
            for (int i = 0; i < pulses; i++)
            {
                float strength = Random.Range(0.45f, 1f);
                float end = Time.unscaledTime + Random.Range(0.08f, 0.24f);
                while (Time.unscaledTime < end)
                {
                    Show(strength);
                    yield return new WaitForSecondsRealtime(0.05f);
                }
                Show(0f);
                yield return new WaitForSecondsRealtime(Random.Range(0.04f, 0.14f));
            }
        }
    }

    private void Show(float strength)
    {
        material.SetFloat(Amount, Mathf.Max(idle, strength));
        if (strength > 0f) material.SetFloat(Seed, Random.Range(0f, 100f));

        float shift = strength * titleShift;
        title.anchoredPosition = titlePosition + new Vector2(Random.Range(-shift, shift) * 0.5f, Random.Range(-shift, shift) * 0.15f);
        Copy(redCopy, strength, titlePosition + Vector2.left * Random.Range(shift * 0.5f, shift));
        Copy(blueCopy, strength, titlePosition + Vector2.right * Random.Range(shift * 0.5f, shift));
    }

    private static void Copy(Text copy, float strength, Vector2 position)
    {
        copy.enabled = strength > 0f;
        copy.rectTransform.anchoredPosition = position;
    }
}
