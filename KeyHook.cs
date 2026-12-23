using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace QuickLook.Plugin.WavLabelViewer;

/// <summary>누른 키를 받을 곳</summary>
public enum KeyRoute
{
    /// <summary>QuickLook과 포커스가 있는 창</summary>
    QuickLook,
    /// <summary>포커스가 있는 창만</summary>
    Window,
    /// <summary>아무 곳에도 전달하지 않음</summary>
    None,
}

/// <summary>
/// QuickLook이 Space, Esc, Enter, 방향키로 미리보기를 닫거나 바꾸기 전에 키를 받을 곳을 정함.
/// 나중에 건 후크가 먼저 불리고, 다음 후크를 부르지 않고 0을 반환하면 키는 창에 그대로 전달됨
/// </summary>
public sealed class KeyHook : IDisposable
{
    public const int Enter = 0x0D, Escape = 0x1B, Space = 0x20;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private const int KeyboardLowLevel = 13;

    private readonly HookProc _proc; // 네이티브에서 쓰는 동안 수거되지 않게 보관
    private readonly Func<int, KeyRoute> _route;
    private readonly Dictionary<int, KeyRoute> _pressed = new();
    private IntPtr _hook;

    /// <param name="route">키를 처음 누를 때 한 번 불림</param>
    public KeyHook(Func<int, KeyRoute> route)
    {
        this._route = route;
        this._proc = this.OnKey;
        this._hook = SetWindowsHookEx(KeyboardLowLevel, this._proc, GetModuleHandle(null), 0);
    }

    private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        var route = KeyRoute.QuickLook;
        if (code >= 0)
        {
            var key = Marshal.ReadInt32(lParam);
            if (IsQuickLookKey(key))
            {
                // 누른 채 반복되는 입력과 떼는 입력은 처음 누를 때 정한 곳으로 보냄.
                // 미리보기를 연 Space를 아직 누르고 있으면 기록이 없으므로 QuickLook이 받음
                var isDown = (int)wParam is 0x100 or 0x104; // WM_KEYDOWN, WM_SYSKEYDOWN
                if (isDown && !IsPressed(key))
                    this._pressed[key] = this._route(key);
                this._pressed.TryGetValue(key, out route);
                if (!isDown)
                    this._pressed.Remove(key);
            }
        }
        return route switch
        {
            KeyRoute.Window => IntPtr.Zero,
            KeyRoute.None => (IntPtr)1,
            _ => CallNextHookEx(this._hook, code, wParam, lParam),
        };
    }

    private static bool IsQuickLookKey(int key) => key is Enter or Escape or Space or (>= 0x25 and <= 0x28) or 0x74; // 방향키, F5

    private static bool IsPressed(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public static bool HasModifiers => IsPressed(0x10) || IsPressed(0x11) || IsPressed(0x12) || IsPressed(0x5B) || IsPressed(0x5C); // Shift, Ctrl, Alt, Win

    public static bool IsForeground(IntPtr window) => window != IntPtr.Zero && GetForegroundWindow() == window;

    // 이름을 바꾸는 중인지까지 QuickLook이 판별하므로 같은 함수를 씀. 없는 버전에서는 미리보기 창에서만 키를 받음
    private static readonly MethodInfo FocusedWindowType = Type.GetType("QuickLook.NativeMethods.QuickLook, QuickLook")
        ?.GetMethod("GetFocusedWindowType", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>탐색기나 바탕 화면처럼 QuickLook이 파일 선택을 읽는 창에 포커스가 있는지</summary>
    public static bool IsFileListFocused()
    {
        try
        {
            return FocusedWindowType != null && Convert.ToInt32(FocusedWindowType.Invoke(null, null)) != 0;
        }
        catch (TargetInvocationException e)
        {
            Debug.WriteLine(e);
            return false;
        }
    }

    public void Dispose()
    {
        if (this._hook != IntPtr.Zero)
            UnhookWindowsHookEx(this._hook);
        this._hook = IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string name);
}
