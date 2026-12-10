using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;

namespace Springboard;

/// <summary>
/// Loads SpringboardHook.dll into the shell's explorer.exe and keeps a pipe open to it. The DLL reports in over the pipe
/// and unloads itself when the pipe closes, so disposing this (Quit) is what takes it back out of Explorer.
/// After Explorer restarts (TaskbarCreated) the DLL is loaded into the new Explorer.
/// </summary>
sealed class ExplorerHook : IDisposable
{
    public static string PipeName => "Springboard-" + Process.GetCurrentProcess().SessionId;
    public static string DllPath => Path.Combine(Log.Dir, $"SpringboardHook-{Program.Version}.dll");

    readonly CancellationTokenSource stop = new();
    Task? server;
    CancellationTokenSource? connection; // the DLL currently connected; cancelled to send it away
    TaskbarWatcher? watcher;
    int lastPid;

    public void Start()
    {
        if (!Extract()) return;
        server = Task.Run(Serve);
        watcher = new TaskbarWatcher(() => Task.Run(Inject));
        Task.Run(Inject);
    }

    /// <summary>Saves the embedded DLL as SpringboardHook-&lt;version&gt;.dll; a new version gets a new file, so an update never collides with a loaded one.</summary>
    public static bool Extract()
    {
        try
        {
            using var res = typeof(ExplorerHook).Assembly.GetManifestResourceStream("SpringboardHook.dll")!;
            var bytes = new byte[res.Length];
            res.ReadExactly(bytes);
            Directory.CreateDirectory(Log.Dir);
            if (!File.Exists(DllPath) || !File.ReadAllBytes(DllPath).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(DllPath, bytes);
            foreach (var old in Directory.GetFiles(Log.Dir, "SpringboardHook-*.dll").Where(f => f != DllPath))
                try { File.Delete(old); } catch { } // still loaded somewhere: it goes next time
            return true;
        }
        catch (Exception e) { Log.Write("Hook: couldn't save the DLL: " + e.Message); return false; }
    }

    async Task Serve()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // shortcut: default pipe security assumes Springboard runs unelevated like Explorer; set a PipeSecurity if it ever runs elevated.
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                using var conn = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                connection = conn;
                await pipe.WaitForConnectionAsync(conn.Token);
                using var reader = new StreamReader(pipe);
                while (await reader.ReadLineAsync(conn.Token) is { } line) Log.Write("Hook: " + line);
                Log.Write("Hook: Explorer closed the pipe");
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log.Write("Hook: pipe error: " + e.Message); await Task.Delay(1000); }
        }
    }

    void Inject()
    {
        lock (stop)
        {
            if (stop.IsCancellationRequested) return;
            int pid = ShellPid();
            if (pid == 0 || pid == lastPid) return; // TaskbarCreated also fires without a restart (DPI, theme): same Explorer, already loaded
            try
            {
                // An old copy may still be unloading (Springboard restarted quickly): loading the same file again would only bump its count.
                for (int i = 0; i < 20 && IsLoaded(pid); i++) Thread.Sleep(100);
                if (IsLoaded(pid)) { Log.Write($"Hook: already loaded in Explorer {pid}"); lastPid = pid; return; }
                // The old shell process can outlive its taskbar (it keeps open folder windows), and its DLL would keep the
                // only pipe: close that connection, which unloads it, so the new shell's DLL can connect.
                if (lastPid != 0) try { connection?.Cancel(); } catch (ObjectDisposedException) { }
                bool ok = Injector.Load(pid, DllPath);
                Log.Write(ok ? $"Hook: loaded into Explorer {pid}" : $"Hook: loading into Explorer {pid} failed ({Marshal.GetLastPInvokeErrorMessage()})");
                if (ok) lastPid = pid;
            }
            catch (Exception e) { Log.Write("Hook: " + e.Message); }
        }
    }

    static int ShellPid()
    {
        IntPtr tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return 0;
        Injector.GetWindowThreadProcessId(tray, out int pid);
        return pid;
    }

    static bool IsLoaded(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.Modules.Cast<ProcessModule>().Any(m => string.Equals(m.FileName, DllPath, StringComparison.OrdinalIgnoreCase)); }
        catch { return false; } // Explorer gone
    }

    public void Dispose()
    {
        if (server == null || stop.IsCancellationRequested) return;
        lock (stop) stop.Cancel();
        watcher?.DestroyHandle();
        server.Wait(2000); // closes the pipe, which tells the DLL to unload
        int pid = lastPid;
        var sw = Stopwatch.StartNew();
        while (pid != 0 && IsLoaded(pid) && sw.ElapsedMilliseconds < 3000) Thread.Sleep(50);
        if (pid != 0) Log.Write(IsLoaded(pid) ? $"Hook: still loaded in Explorer {pid} after Quit" : $"Hook: unloaded from Explorer {pid}");
    }

    /// <summary>A hidden top-level window: Explorer broadcasts TaskbarCreated to those when it (re)starts.</summary>
    sealed class TaskbarWatcher : Forms.NativeWindow
    {
        static readonly int TaskbarCreated = Injector.RegisterWindowMessage("TaskbarCreated");
        readonly Action onCreated;
        public TaskbarWatcher(Action onCreated) { this.onCreated = onCreated; CreateHandle(new Forms.CreateParams()); }
        protected override void WndProc(ref Forms.Message m) { if (m.Msg == TaskbarCreated) onCreated(); base.WndProc(ref m); }
    }
}

/// <summary>Loads a DLL into another process: write its path there, then run LoadLibraryW on a remote thread.</summary>
static class Injector
{
    const int PROCESS_ACCESS = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400; // create thread, VM operation/read/write, query information
    const int MEM_COMMIT_RESERVE = 0x3000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

    public static bool Load(int pid, string dll)
    {
        IntPtr proc = OpenProcess(PROCESS_ACCESS, false, pid);
        if (proc == IntPtr.Zero) return false;
        try
        {
            byte[] path = Encoding.Unicode.GetBytes(dll + "\0");
            IntPtr mem = VirtualAllocEx(proc, IntPtr.Zero, path.Length, MEM_COMMIT_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero) return false;
            bool done = false;
            try
            {
                if (!WriteProcessMemory(proc, mem, path, path.Length, out _)) return false;
                // kernel32 sits at the same address in every process of a session, so our LoadLibraryW is Explorer's too.
                IntPtr loadLibrary = GetProcAddress(Native.GetModuleHandle("kernel32.dll"), "LoadLibraryW");
                IntPtr thread = CreateRemoteThread(proc, IntPtr.Zero, 0, loadLibrary, mem, 0, IntPtr.Zero);
                if (thread == IntPtr.Zero) return false;
                done = WaitForSingleObject(thread, 5000) == 0;
                GetExitCodeThread(thread, out uint module); // low 32 bits of the HMODULE; 0 = LoadLibraryW failed
                CloseHandle(thread);
                return done && module != 0;
            }
            finally { if (done) VirtualFreeEx(proc, mem, 0, MEM_RELEASE); } // still running after 5 s: leave the few bytes rather than free them under it
        }
        finally { CloseHandle(proc); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, int size, int type, int protect);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, int size, int type);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, byte[] data, int size, out IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateRemoteThread(IntPtr proc, IntPtr attrs, int stack, IntPtr start, IntPtr param, int flags, IntPtr id);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeThread(IntPtr thread, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll")] public static extern bool FreeLibrary(IntPtr module);
}
