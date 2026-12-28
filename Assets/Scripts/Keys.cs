using System;
using UnityEngine;

/// <summary>Everything the player can put on another key in the settings.</summary>
public enum GameKey { Forward, Back, Left, Right, Sprint, Crouch, Interact, Bag, MoveItem, Flashlight, Reload, Chat, Dance, View, Voice, Jump, Home }

/// <summary>The current key for every action. Changes are remembered on this computer.</summary>
public static class Keys
{
    // Same order as GameKey
    private static readonly KeyCode[] Standard =
    {
        KeyCode.W, KeyCode.S, KeyCode.A, KeyCode.D, KeyCode.LeftShift, KeyCode.C, KeyCode.E, KeyCode.Tab, KeyCode.M,
        KeyCode.F, KeyCode.R, KeyCode.T, KeyCode.B, KeyCode.Q, KeyCode.V, KeyCode.Space, KeyCode.H
    };

    private static KeyCode[] current;

    private static KeyCode[] Current
    {
        get
        {
            if (current != null) return current;
            current = (KeyCode[])Standard.Clone();
            for (int i = 0; i < current.Length; i++)
                current[i] = (KeyCode)PlayerPrefs.GetInt("Key_" + (GameKey)i, (int)Standard[i]);
            return current;
        }
    }

    public static KeyCode Get(GameKey key) => Current[(int)key];
    public static bool Down(GameKey key) => Input.GetKeyDown(Get(key));
    public static bool Held(GameKey key) => Input.GetKey(Get(key));
    public static bool Up(GameKey key) => Input.GetKeyUp(Get(key));
    public static bool IsUsed(KeyCode code) => Array.IndexOf(Current, code) >= 0;

    /// <summary>-1, 0 or 1, for walking.</summary>
    public static float Axis(GameKey negative, GameKey positive) => (Held(positive) ? 1f : 0f) - (Held(negative) ? 1f : 0f);

    /// <summary>If the key is already in use, both actions swap their keys.</summary>
    public static void Set(GameKey key, KeyCode code)
    {
        int other = Array.IndexOf(Current, code);
        if (other >= 0) Current[other] = Get(key);
        Current[(int)key] = code;
        Save();
    }

    public static void ResetAll()
    {
        current = (KeyCode[])Standard.Clone();
        Save();
    }

    private static void Save()
    {
        for (int i = 0; i < Current.Length; i++) PlayerPrefs.SetInt("Key_" + (GameKey)i, (int)Current[i]);
        PlayerPrefs.Save();
    }

    /// <summary>Escape, the mouse and the number keys for the quick slots are fixed.</summary>
    public static bool CanUse(KeyCode code) =>
        code != KeyCode.None && code != KeyCode.Escape &&
        code < KeyCode.Mouse0 && !(code >= KeyCode.Alpha0 && code <= KeyCode.Alpha9);

    public static string Label(GameKey key) => Label(Get(key));

    public static string Label(KeyCode code) => code switch
    {
        KeyCode.LeftShift => "shift",
        KeyCode.RightShift => "r shift",
        KeyCode.LeftControl => "ctrl",
        KeyCode.RightControl => "r ctrl",
        KeyCode.LeftAlt => "alt",
        KeyCode.RightAlt => "alt gr",
        KeyCode.AltGr => "alt gr",
        KeyCode.CapsLock => "caps",
        KeyCode.Return => "enter",
        KeyCode.Backspace => "back",
        KeyCode.UpArrow => "up",
        KeyCode.DownArrow => "down",
        KeyCode.LeftArrow => "left",
        KeyCode.RightArrow => "right",
        KeyCode.Comma => ",",
        KeyCode.Period => ".",
        KeyCode.Minus => "-",
        _ => code.ToString().Replace("Keypad", "num ").ToLowerInvariant()
    };
}
