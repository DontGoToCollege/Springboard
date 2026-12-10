using System.Runtime.InteropServices;
using System.Windows.Automation;
using static Springboard.Native;

namespace Springboard;

/// <summary>Decides when the Win key was tapped on its own (no other key in between), which is when Start should open.</summary>
sealed class WinKeyTracker
{
    bool winDown, used;

    /// <returns>true when this key event is a lone Win tap that should open Springboard instead of Windows' Start.</returns>
    public bool OnKey(uint vk, bool down)
    {
        bool isWin = vk == VK_LWIN || vk == VK_RWIN;
        if (isWin && down) { if (!winDown) { winDown = true; used = false; } return false; }
        if (isWin) { bool lone = winDown && !used; winDown = false; return lone; }
        if (winDown && down) used = true;
        return false;
    }

    public void MarkUsed() { if (winDown) used = true; }
}

/// <summary>
/// Low-level keyboard and mouse hooks on their own thread (so a busy UI never makes Windows drop them).
/// Catches a lone Win tap and left clicks on the taskbar's Start button, and raises <see cref="StartRequested"/>.
/// </summary>
sealed class InputHooks : IDisposable
{
    public event Action? StartRequested;
    public bool Enabled { get; set; } = true;

    readonly WinKeyTracker tracker = new();
    HookProc? kbProc, msProc; // kept alive: the hooks call into them
    IntPtr kbHook, msHook;
    uint threadId;
    bool swallowUp;

    volatile StartButtonInfo button = new(default, default);
    long lastRefresh;
    int refreshing;
    AutomationElement? startElement;

    record StartButtonInfo(RECT Taskbar, RECT Start);

    public void Start()
    {
        var t = new Thread(Loop) { IsBackground = true, Name = "Springboard hooks" };
        t.Start();
        RefreshSoon(force: true);
    }

    void Loop()
    {
        threadId = GetCurrentThreadId();
        kbProc = OnKeyboard; msProc = OnMouse;
        IntPtr mod = GetModuleHandle(null);
        kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, mod, 0);
        msHook = SetWindowsHookEx(WH_MOUSE_LL, msProc, mod, 0);
        if (kbHook == IntPtr.Zero || msHook == IntPtr.Zero) Log.Write($"Hook install failed: {Marshal.GetLastWin32Error()}");
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(kbHook); UnhookWindowsHookEx(msHook);
    }

    IntPtr OnKeyboard(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            if ((k.flags & LLKHF_INJECTED) == 0 && tracker.OnKey(k.vkCode, down) && Enabled)
            {
                // Swallow the real Win release, then replay it after a dummy key so Windows sees "Win+something" and leaves Start shut.
                SendKeys((VK_DUMMY, false), (VK_DUMMY, true), ((ushort)k.vkCode, true));
                StartRequested?.Invoke();
                return 1;
            }
        }
        return CallNextHookEx(kbHook, code, wParam, lParam);
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            bool real = (m.flags & LLMHF_INJECTED) == 0;
            if (msg != WM_MOUSEMOVE) tracker.MarkUsed(); // Win+click isn't a lone Win tap
            var b = button;
            if (msg == WM_MOUSEMOVE && b.Taskbar.Contains(m.pt)) RefreshSoon(); // centred taskbars move Start as apps open and close
            else if (msg == WM_LBUTTONDOWN && real && Enabled && b.Start.Contains(m.pt))
            {
                swallowUp = true;
                StartRequested?.Invoke();
                return 1;
            }
            else if (msg == WM_LBUTTONUP && swallowUp) { swallowUp = false; return 1; }
        }
        return CallNextHookEx(msHook, code, wParam, lParam);
    }

    /// <summary>Re-reads where the taskbar and its Start button are, on a pool thread, at most every 400 ms.</summary>
    public void RefreshSoon(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref lastRefresh) < 400) return;
        if (Interlocked.Exchange(ref refreshing, 1) == 1) return;
        Interlocked.Exchange(ref lastRefresh, now);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { button = Locate(); }
            catch (Exception e) { Log.Write("Locate Start button: " + e.Message); startElement = null; }
            finally { Interlocked.Exchange(ref refreshing, 0); }
        });
    }

    StartButtonInfo Locate()
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) { startElement = null; return new(default, default); }
        GetWindowRect(tray, out var taskbar);
        System.Windows.Rect r = System.Windows.Rect.Empty;
        try { if (startElement != null) r = startElement.Current.BoundingRectangle; }
        catch (ElementNotAvailableException) { startElement = null; }
        if (startElement == null || r.IsEmpty)
        {
            startElement = AutomationElement.FromHandle(tray).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"));
            r = startElement?.Current.BoundingRectangle ?? System.Windows.Rect.Empty;
        }
        var start = r.IsEmpty ? StartCorner(taskbar) : new RECT { Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom };
        return new(taskbar, start);
    }

    /// <summary>
    /// Classic taskbars (StartAllBack, ExplorerPatcher, Windows 10 style) draw their own Start orb with nothing for UI Automation to find;
    /// theirs always sits in the first square of the taskbar: left end when horizontal, top end when vertical.
    /// shortcut: assumes that square; upgrade when the Explorer patch can ask the taskbar where Start is.
    /// </summary>
    static RECT StartCorner(RECT t)
    {
        int w = t.Right - t.Left, h = t.Bottom - t.Top;
        return h > w ? new RECT { Left = t.Left, Top = t.Top, Right = t.Right, Bottom = t.Top + w }
                     : new RECT { Left = t.Left, Top = t.Top, Right = t.Left + h, Bottom = t.Bottom };
    }

    /// <summary>Where Start is now, in physical pixels (empty if not found).</summary>
    public (RECT Taskbar, RECT Start) Current => (button.Taskbar, button.Start);

    /// <summary>Synchronous lookup for the self-check.</summary>
    public (RECT Taskbar, RECT Start) LocateNow() { var b = Locate(); button = b; return (b.Taskbar, b.Start); }

    public void Dispose() { if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
}
