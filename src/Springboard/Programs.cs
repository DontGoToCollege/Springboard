using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Springboard;

/// <summary>Something the Start menu can launch: a shortcut file, or a Store app (by its app ID).</summary>
sealed class AppEntry
{
    public required string Name { get; init; }
    /// <summary>A file path, or a Store app's ID (contains '!').</summary>
    public required string Target { get; init; }
    public bool IsStoreApp => !File.Exists(Target) && Target.Contains('!');
    public string ShellPath => IsStoreApp ? @"shell:AppsFolder\" + Target : Target;

    ImageSource? icon;
    public ImageSource? Icon => icon ??= Programs.IconFor(ShellPath);

    public void Launch(bool admin = false)
    {
        try
        {
            if (IsStoreApp) Process.Start("explorer.exe", ShellPath);
            else Process.Start(new ProcessStartInfo(Target) { UseShellExecute = true, Verb = admin ? "runas" : "" });
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { } // the user cancelled the admin prompt
        catch (Exception e) { Log.Write($"Launch {Target}: {e.Message}"); }
    }

    public override string ToString() => Name; // what screen readers (and UI Automation) announce for a row

    public void OpenLocation()
    {
        if (!IsStoreApp) Process.Start("explorer.exe", $"/select,\"{Target}\"");
    }
}

sealed class ProgramFolder
{
    public required string Name { get; init; }
    public List<ProgramFolder> Folders { get; } = [];
    public List<AppEntry> Apps { get; } = [];
    /// <summary>Folders first, then apps, for the tree view.</summary>
    public IEnumerable<object> Children => Folders.Cast<object>().Concat(Apps);
}

static class Programs
{
    static readonly string[] Extensions = [".lnk", ".url", ".appref-ms"];

    /// <summary>
    /// The "All Programs" tree: both Start Menu\Programs folders merged (the user's copy wins),
    /// plus Store apps, which live only in the shell's Apps folder, at the top level.
    /// </summary>
    public static ProgramFolder Scan()
    {
        var root = new ProgramFolder { Name = "All Programs" };
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
            if (Directory.Exists(dir)) AddFolder(root, dir);
        try { AddStoreApps(root); } catch (Exception e) { Log.Write("Store apps: " + e.Message); }
        Sort(root);
        return root;
    }

    static void AddFolder(ProgramFolder into, string dir)
    {
        foreach (var file in SafeFiles(dir))
        {
            if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileNameWithoutExtension(file);
            into.Apps.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            into.Apps.Add(new AppEntry { Name = name, Target = file });
        }
        foreach (var sub in SafeDirs(dir))
        {
            string name = Path.GetFileName(sub);
            var folder = into.Folders.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (folder == null) into.Folders.Add(folder = new ProgramFolder { Name = name });
            AddFolder(folder, sub);
        }
        into.Folders.RemoveAll(f => f.Folders.Count == 0 && f.Apps.Count == 0);
    }

    static IEnumerable<string> SafeFiles(string dir) { try { return Directory.GetFiles(dir); } catch { return []; } }
    static IEnumerable<string> SafeDirs(string dir) { try { return Directory.GetDirectories(dir); } catch { return []; } }

    static void AddStoreApps(ProgramFolder root)
    {
        var known = new HashSet<string>(All(root).Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        try
        {
            dynamic folder = shell.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name, path = item.Path;
                if (path.Contains('!') && !path.Contains('\\') && known.Add(name))
                    root.Apps.Add(new AppEntry { Name = name, Target = path });
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    static void Sort(ProgramFolder f)
    {
        f.Folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        f.Apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        f.Folders.ForEach(Sort);
    }

    public static IEnumerable<AppEntry> All(ProgramFolder f) => f.Apps.Concat(f.Folders.SelectMany(All));

    /// <summary>Search: names that start with the text first, then names that contain it.</summary>
    public static List<AppEntry> Search(ProgramFolder root, string text) =>
        All(root).Where(a => a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                 .DistinctBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                 .OrderBy(a => a.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
                 .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                 .Take(30).ToList();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")] static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint attrs, ref Native.SHFILEINFO info, uint size, uint flags);
    const uint SHGFI_PIDL = 0x8;

    /// <summary>The shell's icon for a file path or shell: path (Store apps included).</summary>
    public static ImageSource? IconFor(string shellPath, bool small = false)
    {
        if (SHParseDisplayName(shellPath, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
        try
        {
            var info = new Native.SHFILEINFO();
            SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf(info), Native.SHGFI_ICON | SHGFI_PIDL | (small ? Native.SHGFI_SMALLICON : 0));
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                var img = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                return img;
            }
            finally { Native.DestroyIcon(info.hIcon); }
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }
}
