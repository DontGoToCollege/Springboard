using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Springboard;

public partial class SettingsWindow : Window
{
    readonly Settings settings;
    readonly StartMenu menu;
    readonly Action<bool> setReplaceStart;
    Theme working = Theme.BuiltIns[0];
    readonly Dictionary<string, TextBox> colourBoxes = [];
    readonly CheckBox blur = new() { Content = "Blur what's behind the menu" };
    readonly Slider corners = new() { Minimum = 0, Maximum = 20, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, IsSnapToTickEnabled = true, TickFrequency = 1 };
    readonly TextBox newName = new() { Width = 160, Margin = new Thickness(0, 0, 6, 0) };
    readonly Button saveTheme = new() { Content = "Save", Padding = new Thickness(12, 3, 12, 3) };
    bool loading;

    internal SettingsWindow(Settings settings, StartMenu menu, Action<bool> setReplaceStart)
    {
        this.settings = settings;
        this.menu = menu;
        this.setReplaceStart = setReplaceStart;
        InitializeComponent();
        Title = $"Springboard {Program.Version} settings";
        BuildEditor();
        LoadValues();
    }

    void LoadValues()
    {
        ReplaceStart.IsChecked = settings.ReplaceStart;
        Combine.SelectedIndex = (int)Tweaks.CombineButtons;
        SmallButtons.SelectedIndex = (int)Tweaks.SmallTaskbarButtons;
        AlignLeft.IsChecked = Tweaks.AlignLeft;
        ClassicMenu.IsChecked = Tweaks.ClassicContextMenu;
        ReloadThemes(settings.Theme);
    }

    // ---------- apply ----------

    async void Apply_Click(object sender, RoutedEventArgs e)
    {
        settings.ReplaceStart = ReplaceStart.IsChecked == true;
        setReplaceStart(settings.ReplaceStart);
        settings.Save();

        bool restart = false;
        try
        {
            if (Combine.SelectedIndex >= 0 && (Tweaks.Combine)Combine.SelectedIndex != Tweaks.CombineButtons) { Tweaks.CombineButtons = (Tweaks.Combine)Combine.SelectedIndex; restart = true; }
            if (SmallButtons.SelectedIndex >= 0 && (Tweaks.SmallButtons)SmallButtons.SelectedIndex != Tweaks.SmallTaskbarButtons) { Tweaks.SmallTaskbarButtons = (Tweaks.SmallButtons)SmallButtons.SelectedIndex; restart = true; }
            if (AlignLeft.IsChecked != Tweaks.AlignLeft) { Tweaks.AlignLeft = AlignLeft.IsChecked == true; restart = true; }
            if (ClassicMenu.IsChecked != Tweaks.ClassicContextMenu) { Tweaks.ClassicContextMenu = ClassicMenu.IsChecked == true; restart = true; }
        }
        catch (Exception ex) { Status.Text = "Couldn't save a setting: " + ex.Message; Log.Write("Tweaks: " + ex); return; }

        if (!restart) { Status.Text = "Saved."; return; }
        ApplyButton.IsEnabled = false;
        Status.Text = "Restarting Explorer...";
        await Task.Run(Tweaks.RestartExplorer);
        ApplyButton.IsEnabled = true;
        Status.Text = "Saved, and Explorer restarted.";
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- themes ----------

    void ReloadThemes(string select)
    {
        loading = true;
        var all = Theme.All();
        ThemeList.ItemsSource = all;
        ThemeList.SelectedItem = all.FirstOrDefault(t => t.Name == select) ?? all[0];
        loading = false;
        ThemeList_SelectionChanged(ThemeList, null!);
    }

    void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || ThemeList.SelectedItem is not Theme t) return;
        working = t.Copy(t.Name);
        if (settings.Theme != t.Name) { settings.Theme = t.Name; settings.Save(); } // only on a real change (the self-check must never overwrite settings)
        loading = true;
        foreach (var (key, box) in colourBoxes) box.Text = (string)typeof(Theme).GetProperty(key)!.GetValue(working)!;
        blur.IsChecked = working.Blur;
        corners.Value = working.CornerRadius;
        newName.Text = t.BuiltIn ? t.Name + " copy" : t.Name;
        loading = false;
        saveTheme.Content = t.BuiltIn ? "Save as new theme" : "Save";
        DeleteTheme.IsEnabled = !t.BuiltIn;
        menu.ApplyTheme(working);
    }

    void BuildEditor()
    {
        (string key, string label)[] fields = [("Background", "Menu background"), ("Panel", "Program list"), ("Foreground", "Text"), ("Accent", "Accent"), ("Hover", "Highlight")];
        foreach (var (key, label) in fields)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var swatch = new Rectangle { Width = 22, Height = 22, Stroke = Brushes.Gray, Margin = new Thickness(6, 0, 0, 0) };
            var box = new TextBox { Width = 110, VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            box.TextChanged += (_, _) =>
            {
                var brush = Theme.Brush(box.Text.Trim());
                swatch.Fill = brush ?? Brushes.Transparent;
                box.BorderBrush = brush == null ? Brushes.Red : SystemColors.ControlDarkBrush;
                if (loading || brush == null) return;
                typeof(Theme).GetProperty(key)!.SetValue(working, box.Text.Trim());
                menu.ApplyTheme(working);
            };
            DockPanel.SetDock(swatch, Dock.Right);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(swatch);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            colourBoxes[key] = box;
            Editor.Children.Add(row);
        }

        blur.Margin = new Thickness(0, 8, 0, 4);
        blur.Click += (_, _) => { working.Blur = blur.IsChecked == true; menu.ApplyTheme(working); };
        Editor.Children.Add(blur);
        Editor.Children.Add(new TextBlock { Text = "Corner roundness", Margin = new Thickness(0, 6, 0, 2) });
        corners.ValueChanged += (_, _) => { if (loading) return; working.CornerRadius = corners.Value; menu.ApplyTheme(working); };
        Editor.Children.Add(corners);

        var preview = new Button { Content = "Show the menu", Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        preview.Click += (_, _) => menu.Toggle();
        Editor.Children.Add(preview);

        Editor.Children.Add(new TextBlock { Text = "Theme name", Margin = new Thickness(0, 14, 0, 2) });
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal };
        System.Windows.Automation.AutomationProperties.SetName(newName, "Theme name");
        saveRow.Children.Add(newName);
        saveRow.Children.Add(saveTheme);
        saveTheme.Click += SaveTheme_Click;
        Editor.Children.Add(saveRow);
    }

    void SaveTheme_Click(object sender, RoutedEventArgs e)
    {
        string name = newName.Text.Trim();
        if (name.Length == 0) { Status.Text = "Give the theme a name first."; return; }
        if (Theme.BuiltIns.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Status.Text = "That name belongs to a built-in theme; pick another."; return; }
        var current = ThemeList.SelectedItem as Theme;
        try
        {
            var t = working.Copy(name);
            t.Save();
            // Renaming a theme of your own replaces its old file.
            if (current is { BuiltIn: false } && current.Name != name) DeleteFile(current);
            ReloadThemes(name);
            Status.Text = $"Saved theme \"{name}\".";
        }
        catch (Exception ex) { Status.Text = "Couldn't save the theme: " + ex.Message; }
    }

    void DeleteTheme_Click(object sender, RoutedEventArgs e)
    {
        if (ThemeList.SelectedItem is not Theme { BuiltIn: false } t) return;
        if (MessageBox.Show(this, $"Delete the theme \"{t.Name}\"?", "Springboard", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        DeleteFile(t);
        ReloadThemes(Theme.BuiltIns[0].Name);
    }

    static void DeleteFile(Theme t)
    {
        string path = System.IO.Path.Combine(Theme.Dir, string.Concat(t.Name.Split(System.IO.Path.GetInvalidFileNameChars())) + ".json");
        if (File.Exists(path)) File.Delete(path);
    }
}
