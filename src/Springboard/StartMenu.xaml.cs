using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Springboard;

public partial class StartMenu : Window
{
    readonly Settings settings;
    ProgramFolder programs = new() { Name = "All Programs" };
    DateTime scannedAt = DateTime.MinValue;
    bool scanning;

    public event Action? SettingsRequested;
    /// <summary>Where Start is, in physical pixels; supplied by the hooks.</summary>
    internal Func<(Native.RECT Taskbar, Native.RECT Start)>? Locate { get; set; }

    internal StartMenu(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        Title = $"Springboard {Program.Version}";
        UserName.Text = Environment.UserName;
        BuildPlaces();
        ApplyTheme(Theme.Find(settings.Theme));
        Deactivated += (_, _) => Hide();
        // Esc and typing work wherever focus is (a right-click moves it to a list): Esc clears the search first, then closes.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; SearchBox.Focus(); } else Hide();
            e.Handled = true;
        };
        PreviewTextInput += (_, e) =>
        {
            if (SearchBox.IsKeyboardFocused || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            SearchBox.Focus();
            SearchBox.AppendText(e.Text);
            SearchBox.CaretIndex = SearchBox.Text.Length;
            e.Handled = true;
        };
        AllTree.PreviewMouseRightButtonDown += (_, e) => { if (Ancestor<TreeViewItem>(e.OriginalSource) is { } item) item.IsSelected = true; };
        SourceInitialized += (_, _) =>
        {
            Native.SetBlur(new WindowInteropHelper(this).Handle, currentTheme?.Blur == true);
        };
    }

    // ---------- showing ----------

    public void Toggle()
    {
        if (IsVisible) { Hide(); return; }
        ShowView(View.Pinned);
        SearchBox.Text = "";
        RefreshPinned();
        Position();
        // A harmless synthesized key lifts Windows' foreground lock, so the menu really gets focus.
        Native.SendKeys((Native.VK_DUMMY, false), (Native.VK_DUMMY, true));
        Show();
        Activate();
        Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        SearchBox.Focus();
        if (DateTime.Now - scannedAt > TimeSpan.FromSeconds(30)) Rescan();
    }

    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

    void Position()
    {
        var (taskbar, start) = Locate?.Invoke() ?? default;
        IntPtr tray = Native.FindWindow("Shell_TrayWnd", null);
        double scale = tray != IntPtr.Zero ? GetDpiForWindow(tray) / 96.0 : 1;
        if (scale <= 0) scale = 1;
        if (taskbar.Right <= taskbar.Left)
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left; Top = wa.Bottom - Height;
            return;
        }
        if (start.Right <= start.Left) start = taskbar;
        // Open beside whichever screen edge the taskbar is on, lined up with Start.
        var screen = System.Windows.Forms.Screen.FromHandle(tray).Bounds;
        double w = Width * scale, h = Height * scale, x, y;
        bool vertical = taskbar.Bottom - taskbar.Top > taskbar.Right - taskbar.Left;
        if (vertical)
        {
            x = taskbar.Left - screen.Left < screen.Right - taskbar.Right ? taskbar.Right : taskbar.Left - w;
            y = start.Top;
        }
        else
        {
            x = start.Left;
            y = taskbar.Top - screen.Top < screen.Bottom - taskbar.Bottom ? taskbar.Bottom : taskbar.Top - h;
        }
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - w));
        y = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - h));
        Left = x / scale;
        Top = y / scale;
    }

    public void Rescan()
    {
        if (scanning) return;
        scanning = true;
        var t = new Thread(() =>
        {
            ProgramFolder result;
            try { result = Programs.Scan(); }
            catch (Exception e) { Log.Write("Scan: " + e.Message); result = programs; }
            Dispatcher.BeginInvoke(() =>
            {
                programs = result; scannedAt = DateTime.Now; scanning = false;
                AllTree.ItemsSource = programs.Children.ToList();
                RefreshPinned();
                if (SearchBox.Text.Length > 0) SearchBox_TextChanged(SearchBox, null!);
            });
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); // the shell's Apps folder is an STA COM object
        t.Start();
    }

    /// <summary>For the self-check: scan on this thread.</summary>
    internal int ScanNow() { programs = Programs.Scan(); AllTree.ItemsSource = programs.Children.ToList(); return Programs.All(programs).Count(); }

    // ---------- theme ----------

    Theme? currentTheme;

    internal void ApplyTheme(Theme t)
    {
        currentTheme = t;
        var bg = Theme.Brush(t.Background) ?? Brushes.Black;
        var panel = Theme.Brush(t.Panel) ?? Brushes.DimGray;
        var fg = Theme.Brush(t.Foreground) ?? Brushes.White;
        Resources["Bg"] = bg;
        Resources["Panel"] = panel;
        Resources["Fg"] = fg;
        // Text on the program list follows the list's own brightness, so a light list on a dark menu stays readable.
        Resources["PanelFg"] = Luma(panel.Color) > 0.6 ? Brushes.Black : (Luma(fg.Color) > 0.5 ? fg : Brushes.White);
        Resources["Accent"] = Theme.Brush(t.Accent) ?? Brushes.DodgerBlue;
        Resources["Hover"] = Theme.Brush(t.Hover) ?? new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));
        Frame.CornerRadius = new CornerRadius(Math.Clamp(t.CornerRadius, 0, 24));
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.SetBlur(hwnd, t.Blur);
    }

    static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 * (c.A / 255.0) + (1 - c.A / 255.0) * 0.1;

    // ---------- views ----------

    enum View { Pinned, All, Results }

    void ShowView(View v)
    {
        PinnedList.Visibility = v == View.Pinned ? Visibility.Visible : Visibility.Collapsed;
        PinnedHint.Visibility = v == View.Pinned && PinnedList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AllTree.Visibility = v == View.All ? Visibility.Visible : Visibility.Collapsed;
        ResultList.Visibility = v == View.Results ? Visibility.Visible : Visibility.Collapsed;
        AllButton.Visibility = v == View.Results ? Visibility.Collapsed : Visibility.Visible;
        AllButtonText.Text = v == View.All ? "‹  Back" : "All Programs  ›";
    }

    View Current => AllTree.IsVisible ? View.All : ResultList.IsVisible ? View.Results : View.Pinned;

    void RefreshPinned()
    {
        var all = Programs.All(programs).ToList();
        PinnedList.ItemsSource = settings.Pinned
            .Select(p => all.FirstOrDefault(a => a.Target.Equals(p, StringComparison.OrdinalIgnoreCase))
                         ?? (File.Exists(p) || p.Contains('!') ? new AppEntry { Name = Path.GetFileNameWithoutExtension(p.Split('!')[0]), Target = p } : null))
            .Where(a => a != null).ToList();
        if (Current == View.Pinned) ShowView(View.Pinned);
    }

    void AllButton_Click(object sender, RoutedEventArgs e) => ShowView(Current == View.All ? View.Pinned : View.All);

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (text.Length == 0) { ShowView(View.Pinned); return; }
        ResultList.ItemsSource = Programs.Search(programs, text);
        ResultList.SelectedIndex = ResultList.Items.Count > 0 ? 0 : -1;
        ShowView(View.Results);
    }

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Current == View.Results) { Launch((ResultList.SelectedItem ?? (ResultList.Items.Count > 0 ? ResultList.Items[0] : null)) as AppEntry); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up)
        {
            var list = Current == View.Results ? ResultList : Current == View.Pinned ? PinnedList : null;
            if (list == null || list.Items.Count == 0) return;
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
            list.ScrollIntoView(list.SelectedItem);
            e.Handled = true;
        }
    }

    // ---------- launching ----------

    void Launch(AppEntry? app, bool admin = false)
    {
        if (app == null) return;
        Hide();
        app.Launch(admin);
    }

    void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is AppEntry a) Launch(a);
    }

    void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Launch(((ListBox)sender).SelectedItem as AppEntry);
    }

    void Tree_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var item = Ancestor<TreeViewItem>(e.OriginalSource);
        if (item?.DataContext is AppEntry a) Launch(a);
        else if (item != null && e.OriginalSource is not System.Windows.Controls.Primitives.ToggleButton) item.IsExpanded = !item.IsExpanded;
    }

    void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && AllTree.SelectedItem is AppEntry a) Launch(a);
    }

    static T? Ancestor<T>(object source) where T : DependencyObject
    {
        var d = source as DependencyObject;
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // ---------- right-click menu ----------

    AppEntry? menuTarget;

    void AppMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menuTarget = menu.PlacementTarget switch
        {
            ListBox l => l.SelectedItem as AppEntry,
            TreeView t => t.SelectedItem as AppEntry,
            _ => null,
        };
        if (menuTarget == null) { menu.IsOpen = false; return; }
        bool pinned = settings.Pinned.Contains(menuTarget.Target, StringComparer.OrdinalIgnoreCase);
        ((MenuItem)menu.Items[0]).Header = pinned ? "Unpin from Start" : "Pin to Start";
        ((MenuItem)menu.Items[1]).IsEnabled = !menuTarget.IsStoreApp;
        ((MenuItem)menu.Items[2]).IsEnabled = !menuTarget.IsStoreApp;
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (menuTarget == null) return;
        if (settings.Pinned.RemoveAll(p => p.Equals(menuTarget.Target, StringComparison.OrdinalIgnoreCase)) == 0) settings.Pinned.Add(menuTarget.Target);
        settings.Save();
        RefreshPinned();
    }

    void RunAdmin_Click(object sender, RoutedEventArgs e) => Launch(menuTarget, admin: true);
    void OpenLocation_Click(object sender, RoutedEventArgs e) { Hide(); menuTarget?.OpenLocation(); }

    // ---------- places and power ----------

    void BuildPlaces()
    {
        (string name, string target)[] places =
        [
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
            ("Downloads", "shell:Downloads"),
            ("", ""),
            ("This PC", "shell:MyComputerFolder"),
            ("Control Panel", "shell:ControlPanelFolder"),
            ("Settings", "ms-settings:"),
            ("Run...", "shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}"),
        ];
        foreach (var (name, target) in places)
        {
            if (name == "") { Places.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), Margin = new Thickness(10, 6, 10, 6) }); continue; }
            var b = new Button { Content = name, Style = (Style)Resources["Flat"] };
            b.Click += (_, _) => { Hide(); Open(target); };
            Places.Children.Add(b);
        }
    }

    static void Open(string target)
    {
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Process.Start("explorer.exe", target);
            else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e) { Log.Write($"Open {target}: {e.Message}"); }
    }

    static void Shutdown(string args) => Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });

    void PowerMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = PowerMore.ContextMenu!;
        menu.PlacementTarget = PowerMore;
        menu.IsOpen = true;
    }

    void ShutDown_Click(object sender, RoutedEventArgs e) { Hide(); Shutdown("/s /hybrid /t 0"); }
    void Restart_Click(object sender, RoutedEventArgs e) { Hide(); Shutdown("/r /t 0"); }
    void SignOut_Click(object sender, RoutedEventArgs e) { Hide(); Shutdown("/l"); }
    void Sleep_Click(object sender, RoutedEventArgs e) { Hide(); Native.SetSuspendState(false, false, false); }
    void Lock_Click(object sender, RoutedEventArgs e) { Hide(); Native.LockWorkStation(); }
    void Settings_Click(object sender, RoutedEventArgs e) { Hide(); SettingsRequested?.Invoke(); }
}
