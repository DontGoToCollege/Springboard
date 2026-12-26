using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Springboard;

static class Program
{
    public static string Version => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?";

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();

        // --quit asks the running copy to shut down cleanly (Quit in the tray menu), e.g. before an update replaces it.
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Springboard-quit");
        if (args.Contains("--quit")) { quit.Set(); return 0; }

        using var single = new Mutex(true, @"Local\Springboard", out bool first);
        if (!first) return 0;

        Log.Write($"Springboard {Version} starting");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write("Unhandled: " + e.Exception); e.Handled = true; };

        var settings = Settings.Load();
        var menu = new StartMenu(settings);
        using var hooks = new InputHooks { Enabled = settings.ReplaceStart };
        menu.Locate = () => hooks.Current;
        hooks.StartRequested += () => app.Dispatcher.BeginInvoke(menu.Toggle);
        hooks.Start();
        menu.Rescan();
        var explorerHook = new ExplorerHook();
        explorerHook.Start();

        SettingsWindow? settingsWindow = null;
        void OpenSettings()
        {
            if (settingsWindow == null)
            {
                settingsWindow = new SettingsWindow(settings, menu, on => hooks.Enabled = on);
                settingsWindow.Closed += (_, _) => settingsWindow = null;
                settingsWindow.Show();
            }
            settingsWindow.Activate();
        }
        menu.SettingsRequested += OpenSettings;

        using var tray = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "Springboard " + Version, Visible = true };
        var trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Open Start menu", null, (_, _) => menu.Toggle());
        trayMenu.Items.Add("Settings", null, (_, _) => OpenSettings());
        trayMenu.Items.Add("-");
        trayMenu.Items.Add("Quit Springboard", null, (_, _) => app.Shutdown());
        tray.ContextMenuStrip = trayMenu;
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenSettings(); };

        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(() => app.Shutdown()), null, -1, true);
        app.Run();
        explorerHook.Dispose();
        tray.Visible = false;
        Log.Write("Springboard stopped");
        return 0;
    }

    /// <summary>The tray icon: four rounded tiles, drawn rather than shipped.</summary>
    static Drawing.Icon MakeIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x3A, 0x96, 0xDD));
            foreach (var (x, y) in new[] { (2, 2), (17, 2), (2, 17), (17, 17) })
                g.FillRectangle(brush, x, y, 13, 13);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }
}

/// <summary>Run with --selftest: checks the parts that don't need real input, writes selftest.log, exit code 0 = all passed.</summary>
static class SelfTest
{
    public static int Run()
    {
        var Version = Program.Version;
        var lines = new List<string>();
        int fails = 0;
        void Check(string what, bool ok, string detail = "") { lines.Add($"{(ok ? "PASS" : "FAIL")} {what} {detail}".TrimEnd()); if (!ok) fails++; }
        void Warn(string what) => lines.Add("WARN " + what);

        try
        {
            // Lone Win tap opens; Win+E, and Win held while clicking, don't.
            var t = new WinKeyTracker();
            Check("lone Win tap", !t.OnKey(Native.VK_LWIN, true) & t.OnKey(Native.VK_LWIN, false));
            t.OnKey(Native.VK_LWIN, true); t.OnKey(0x45, true); t.OnKey(0x45, false);
            Check("Win+E is not a tap", !t.OnKey(Native.VK_LWIN, false));
            t.OnKey(Native.VK_RWIN, true); t.OnKey(Native.VK_RWIN, true); // auto-repeat
            Check("held Win (auto-repeat) still a tap", t.OnKey(Native.VK_RWIN, false));
            t.OnKey(Native.VK_LWIN, true); t.MarkUsed();
            Check("Win+click is not a tap", !t.OnKey(Native.VK_LWIN, false));
            Check("stray Win up is not a tap", !t.OnKey(Native.VK_LWIN, false));

            Check("built-in themes parse", Theme.BuiltIns.All(b => new[] { b.Background, b.Panel, b.Foreground, b.Accent, b.Hover }.All(c => Theme.Brush(c) != null)));
            Check("bad colour rejected", Theme.Brush("#nope") == null);

            var root = Programs.Scan();
            int count = Programs.All(root).Count();
            Check("programs found", count > 0, $"({count}, {root.Folders.Count} folders)");
            Check("search works", count == 0 || Programs.Search(root, Programs.All(root).First().Name[..1]).Count > 0);
            var withIcon = Programs.All(root).Take(10).Count(a => a.Icon != null);
            Check("icons load", withIcon > 0, $"({withIcon}/10)");

            _ = Tweaks.CombineButtons; _ = Tweaks.SmallTaskbarButtons; _ = Tweaks.AlignLeft; _ = Tweaks.ClassicContextMenu;
            Check("tweaks readable", true);

            // Loads the hook DLL as an image only (DONT_RESOLVE_DLL_REFERENCES: its startup code doesn't run), so nothing reaches Explorer.
            IntPtr hookDll = ExplorerHook.Extract() ? Injector.LoadLibraryEx(ExplorerHook.DllPath, IntPtr.Zero, 0x1) : IntPtr.Zero;
            Check("hook DLL saved and loadable", hookDll != IntPtr.Zero, ExplorerHook.DllPath);
            if (hookDll != IntPtr.Zero) Injector.FreeLibrary(hookDll);

            using var hooks = new InputHooks();
            var (taskbar, start) = hooks.LocateNow();
            if (start.Right > start.Left) Check("Start button found", true, $"({start.Left},{start.Top})-({start.Right},{start.Bottom})");
            else Warn("Start button not found (is Explorer running?)");

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var menu = new StartMenu(new Settings());
            Check("menu builds", menu.ScanNow() == count);
            foreach (var th in Theme.BuiltIns) menu.ApplyTheme(th);
            Check("themes apply", true);
            var window = new SettingsWindow(new Settings(), menu, _ => { });
            Check("settings window builds", true);
            Check("window titles carry the version", window.Title.Contains(Version) && menu.Title.Contains(Version), window.Title);
        }
        catch (Exception e) { Check("no crash", false, e.ToString()); }

        Directory.CreateDirectory(Log.Dir);
        File.WriteAllLines(Path.Combine(Log.Dir, "selftest.log"), lines);
        return fails == 0 ? 0 : 1;
    }
}
