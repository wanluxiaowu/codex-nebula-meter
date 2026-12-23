using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

// One launch per visible window lifetime. Closing the capsule by hand is respected.
sealed class LinkState {
    long launched;
    public bool Tick(long window, bool widgetRunning) {
        if (window == 0) { launched = 0; return false; }
        if (window == launched || widgetRunning) return false;
        launched = window;
        return true;
    }
    public void Adopt(long window) { launched = window; }
    public void StartFailed() { launched = 0; }
}

static class CodexLink {
    public const string WidgetMutex = @"Local\NebulaMeter-Codex-v1";
    const string WatchMutex = @"Local\NebulaMeter-Codex-Watch-v1";
    static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }
    static string Shortcut {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Nebula Meter - Codex.lnk"); }
    }
    public static bool Enabled { get { return File.Exists(Shortcut); } }

    // WScript.Shell creates a normal per-user shortcut, not a scheduled task or a service.
    static object Invoke(object item, string name, BindingFlags flags, params object[] args) {
        return item.GetType().InvokeMember(name, flags, null, item, args);
    }
    static bool ConfigureShortcut(bool? enable) {
        bool exists = Enabled;
        if (!exists && enable != true) return false;
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        object link = null;
        try {
            link = Invoke(shell, "CreateShortcut", BindingFlags.InvokeMethod, Shortcut);
            if (exists) {
                var path = (string)Invoke(link, "TargetPath", BindingFlags.GetProperty);
                var args = (string)Invoke(link, "Arguments", BindingFlags.GetProperty);
                if (!string.Equals(path, Exe, StringComparison.OrdinalIgnoreCase) || args != "--watch") {
                    if (enable == null) return false;
                    throw new IOException("启动文件夹已有同名快捷方式，请先检查其目标。");
                }
                if (enable == false) File.Delete(Shortcut);
            } else {
                Invoke(link, "TargetPath", BindingFlags.SetProperty, Exe);
                Invoke(link, "Arguments", BindingFlags.SetProperty, "--watch");
                Invoke(link, "WorkingDirectory", BindingFlags.SetProperty, Path.GetDirectoryName(Exe));
                Invoke(link, "Description", BindingFlags.SetProperty, "检测 Codex 窗口并启动 Nebula Meter");
                Invoke(link, "Save", BindingFlags.InvokeMethod);
            }
            return Enabled;
        } finally {
            if (link != null) Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
        }
    }
    static bool Running(string name) {
        Mutex other;
        if (!Mutex.TryOpenExisting(name, out other)) return false;
        other.Dispose(); return true;
    }
    static void Start(string args) {
        using (var process = Process.Start(new ProcessStartInfo(Exe, args) {
            WorkingDirectory = Path.GetDirectoryName(Exe), UseShellExecute = false,
            CreateNoWindow = true
        })) { if (process == null) throw new IOException("启动失败"); }
    }
    public static void Set(bool enable) {
        if (ConfigureShortcut(enable) != enable) throw new IOException("启动项未更新");
        if (enable && !Running(WatchMutex)) Start("--watch");
    }
    // Deliberately no WPF Application, Codex files, account access or HTTP in the watcher.
    public static int Watch() {
        bool created;
        using (var mutex = new Mutex(true, WatchMutex, out created)) {
            if (!created || !ConfigureShortcut(null)) return 0;
            var state = new LinkState();
            var window = Host.Find();
            if (Running(WidgetMutex)) state.Adopt(window.ToInt64());
            while (Enabled) {
                if (!Host.Open(window)) window = Host.Find();
                if (state.Tick(window.ToInt64(), window != IntPtr.Zero && Running(WidgetMutex))) {
                    try { Start("--attached"); }
                    catch { state.StartFailed(); Thread.Sleep(4000); }
                }
                Thread.Sleep(1500);
            }
            return 0;
        }
    }
}
