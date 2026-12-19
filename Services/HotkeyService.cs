using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace LogiGroupPTZ.Services;

public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private readonly Dictionary<int, Action> _callbacks = new();
    private int _nextId = 100;

    public void Attach(IntPtr hwnd)
    {
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
    }

    public void UnregisterAll()
    {
        if (_source == null) return;
        foreach (int id in _callbacks.Keys) UnregisterHotKey(_source.Handle, id);
        _callbacks.Clear();
    }

    public bool TryRegister(string shortcut, Action callback)
    {
        if (_source == null || string.IsNullOrWhiteSpace(shortcut)) return false;
        if (!TryParseShortcut(shortcut, out uint mods, out uint vk)) return false;

        int id = _nextId++;
        if (RegisterHotKey(_source.Handle, id, mods | ModNoRepeat, vk))
        {
            _callbacks[id] = callback;
            return true;
        }
        return false;
    }

    public static bool TryParseShortcut(string shortcut, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        string[] parts = shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        Key? key = null;
        foreach (string part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModControl; break;
                case "alt":
                    modifiers |= ModAlt; break;
                case "shift":
                    modifiers |= ModShift; break;
                case "win":
                case "windows":
                    modifiers |= ModWin; break;
                default:
                    if (int.TryParse(part, out int digit) && digit is >= 0 and <= 9)
                        key = Key.D0 + digit;
                    else if (Enum.TryParse<Key>(part, ignoreCase: true, out var parsed))
                        key = parsed;
                    break;
            }
        }

        if (key == null || key == Key.None) return false;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key.Value);
        return vk != 0;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _callbacks.TryGetValue(wParam.ToInt32(), out var cb))
        {
            cb.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
