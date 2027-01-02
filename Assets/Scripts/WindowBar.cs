using UnityEngine;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
#endif

/// <summary>
/// A thin bar at the top of the screen with minimize, window/fullscreen and close. Only there while the mouse is free, so never during play.
/// As a window the game has the normal title bar of Windows, then only the way back to fullscreen is left. F11 works at any time.
/// Creates itself when the game starts.
/// </summary>
public class WindowBar : MonoBehaviour
{
    private const float Height = 30f, ButtonWidth = 52f; // laid out for a height of 1024 like the other menus

    private static WindowBar instance;
    private float sureUntil;
    private GUIStyle style;

    private static bool IsFull => Screen.fullScreen && !Application.isEditor || Application.isEditor && showInEditor;
    /// <summary>For looking at it in the editor.</summary>
    public static bool showInEditor;

    private static bool Visible => (!Application.isEditor || showInEditor) && Cursor.lockState == CursorLockMode.None && Cursor.visible;
    /// <summary>Pixels at the top right that are covered by the buttons.</summary>
    public static float Covered => Visible ? (IsFull ? 3f : 1f) * ButtonWidth * Screen.height / 1024f : 0f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (instance != null) return;
        instance = new GameObject("Window Bar").AddComponent<WindowBar>();
        DontDestroyOnLoad(instance.gameObject);
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.F11)) Toggle();
    }

    private static void Toggle()
    {
        if (DisplaySettings.Instance != null && !Application.isEditor) DisplaySettings.Instance.ToggleFullscreen();
    }

    void OnGUI()
    {
        if (!Visible) return;
        GUI.depth = -100; // above everything else
        if (style == null) style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 15 };
        float scale = Screen.height / 1024f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float width = Screen.width / scale;

        if (!IsFull)
        {
            if (Button(new Rect(width - ButtonWidth, 0f, ButtonWidth, Height), false, out Rect full)) Toggle();
            Frame(new Rect(full.center.x - 7f, full.center.y - 5f, 14f, 10f));
            return;
        }

        Fill(new Rect(0f, 0f, width, Height), new Color(0.02f, 0.02f, 0.03f, 0.75f));
        if (CanMinimize)
        {
            if (Button(new Rect(width - ButtonWidth * 3f, 0f, ButtonWidth, Height), false, out Rect small)) Minimize();
            Fill(new Rect(small.center.x - 7f, small.center.y + 3f, 14f, 1.6f), Color.white);
        }

        if (Button(new Rect(width - ButtonWidth * 2f, 0f, ButtonWidth, Height), false, out Rect window)) Toggle();
        Frame(new Rect(window.center.x - 3f, window.center.y - 7f, 10f, 9f));
        Frame(new Rect(window.center.x - 7f, window.center.y - 3f, 10f, 9f));

        // The first click only asks, a whole round is lost quickly
        bool asking = Time.unscaledTime < sureUntil;
        Rect close = new Rect(width - ButtonWidth, 0f, ButtonWidth, Height);
        if (asking) Fill(close, new Color(0.72f, 0.1f, 0.09f));
        if (Button(close, true, out _))
        {
            if (asking) Application.Quit();
            sureUntil = Time.unscaledTime + 3f;
        }
        if (asking) GUI.Label(close, "sure?", style);
        else
        {
            Matrix4x4 before = GUI.matrix;
            foreach (float angle in new[] { 45f, -45f })
            {
                GUI.matrix = Matrix4x4.Translate(close.center * scale) * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, angle)) * Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                Fill(new Rect(-8f, -0.8f, 16f, 1.6f), Color.white);
                GUI.matrix = before;
            }
        }
    }

    private static bool Button(Rect rect, bool red, out Rect area)
    {
        area = rect;
        if (rect.Contains(Event.current.mousePosition)) Fill(rect, red ? new Color(0.72f, 0.1f, 0.09f, 0.9f) : new Color(1f, 1f, 1f, 0.14f));
        return GUI.Button(rect, GUIContent.none, GUIStyle.none);
    }

    private static void Frame(Rect r)
    {
        Fill(new Rect(r.x, r.y, r.width, 1.5f), Color.white);
        Fill(new Rect(r.x, r.yMax - 1.5f, r.width, 1.5f), Color.white);
        Fill(new Rect(r.x, r.y, 1.5f, r.height), Color.white);
        Fill(new Rect(r.xMax - 1.5f, r.y, 1.5f, r.height), Color.white);
    }

    private static void Fill(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    private static readonly bool CanMinimize = true;
    private static void Minimize() => ShowWindow(GetActiveWindow(), 6);
#else
    private static readonly bool CanMinimize = Application.isEditor; // only Windows can be asked for that
    private static void Minimize() { }
#endif
}
