using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

class BridgeWrapper {
    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint uMode);
    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string lpszClass, string lpszWindow);
    [DllImport("user32.dll")]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    const uint WM_COMMAND = 0x0111;
    const uint WM_CLOSE = 0x0010;
    const uint BM_CLICK = 0x00F5;
    const uint IDOK = 1;

    static StreamWriter _log;
    static readonly object _logLock = new object();
    static volatile bool _running = true;
    static List<int> _watchPids = new List<int>();

    static void Log(string msg) {
        try {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg;
            lock (_logLock) {
                if (_log != null) { _log.WriteLine(line); _log.Flush(); }
            }
            Console.WriteLine(line);
        } catch { }
    }

    static void Main(string[] args) {
        SetErrorMode(0x0001 | 0x0002 | 0x0004 | 0x0008);

        string baseDir = Path.GetDirectoryName(
            System.Reflection.Assembly.GetExecutingAssembly().Location);
        // BridgeWrapper may be in app\ or repo root - find repo root
        string repoRoot = baseDir;
        if (!Directory.Exists(Path.Combine(repoRoot, "proxy"))) {
            repoRoot = Path.GetDirectoryName(baseDir);
        }
        string bridgePath = Path.Combine(repoRoot, "app", "bridge", "VolumetricaBridge.exe");
        string corePath = Path.Combine(repoRoot, "app", "Deepchart.Core.exe");
        string proxyDir = Path.Combine(repoRoot, "proxy", "mitm");
        string histScript = Path.Combine(proxyDir, "vol_hist_server.py");
        string bridgeProxy = Path.Combine(proxyDir, "bridge_mitm_proxy.py");
        string pythonPathFile = Path.Combine(repoRoot, ".python_path");

        string logPath = null;
        try {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DeepCharts");
            Directory.CreateDirectory(logDir);
            logPath = Path.Combine(logDir, "bridge_wrapper.log");
            _log = new StreamWriter(logPath, false, Encoding.UTF8) { AutoFlush = true };
        } catch { }

        Log("=== DeepCharts Launcher starting ===");
        Log("Base: " + baseDir);

        // --- Kill old processes ---
        KillOldProcesses();
        Thread.Sleep(2000);

        // --- 1. Find Python ---
        string python = FindPython(pythonPathFile);
        if (python == null) {
            Log("ERROR: Python not found");
            Environment.ExitCode = 1;
            Cleanup();
            return;
        }
        Log("Python: " + python);

        // --- 2. Start proxies ---
        if (!AreProxiesUp()) {
            if (!StartProxies(python, histScript, bridgeProxy, proxyDir)) {
                Log("ERROR: Failed to start proxies");
                Environment.ExitCode = 1;
                Cleanup();
                return;
            }
            if (!WaitForProxies(30)) {
                Log("ERROR: Proxies did not become ready");
                Environment.ExitCode = 1;
                Cleanup();
                return;
            }
        }
        Log("Proxies ready (443, 12010)");

        // --- 3. Start bridge ---
        Process bridgeProc = null;
        try {
            bridgeProc = Process.Start(new ProcessStartInfo {
                FileName = bridgePath,
                WorkingDirectory = Path.GetDirectoryName(bridgePath),
                UseShellExecute = false,
                CreateNoWindow = true
            });
            Log("Bridge started, PID: " + bridgeProc.Id);
            lock (_watchPids) { _watchPids.Add(bridgeProc.Id); }
        } catch (Exception ex) {
            Log("ERROR: Failed to start bridge: " + ex.Message);
        }

        // --- 4. Start Core ---
        Process coreProc = null;
        try {
            coreProc = Process.Start(new ProcessStartInfo {
                FileName = corePath,
                WorkingDirectory = Path.GetDirectoryName(corePath),
                UseShellExecute = false
            });
            Log("Core started, PID: " + coreProc.Id);
            lock (_watchPids) { _watchPids.Add(coreProc.Id); }
        } catch (Exception ex) {
            Log("ERROR: Failed to start Core: " + ex.Message);
        }

        // --- 5. Monitor dialogs ---
        _running = true;
        Thread dialogMonitor = new Thread(MonitorAllDialogs) {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        dialogMonitor.Start();
        Log("Dialog monitor started");

        // --- 6. Wait for bridge to exit ---
        if (bridgeProc != null) {
            bridgeProc.WaitForExit();
            Log("Bridge exited, code: " + bridgeProc.ExitCode);
        }

        Thread.Sleep(3000);
        _running = false;
        Thread.Sleep(1000);
        Cleanup();
    }

    static string FindPython(string pythonPathFile) {
        // Check .python_path file first
        if (File.Exists(pythonPathFile)) {
            string saved = File.ReadAllText(pythonPathFile).Trim();
            if (saved.Length > 0 && File.Exists(saved)) {
                Log("Python (config): " + saved);
                return saved;
            }
        }
        // Try common paths
        string[] searchPaths = {
            @"C:\Users\Mohammed\AppData\Local\Python\pythoncore-3.11-64\python.exe",
            @"C:\Users\Mohammed\AppData\Local\Programs\Python\Python311\python.exe",
            @"C:\Python311\python.exe"
        };
        foreach (string p in searchPaths) {
            if (File.Exists(p)) { Log("Python (search): " + p); return p; }
        }
        // Try where
        try {
            ProcessStartInfo psi = new ProcessStartInfo("where", "python");
            psi.RedirectStandardOutput = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process p = Process.Start(psi);
            string output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            if (p.ExitCode == 0 && output.Length > 0) {
                string path = output.Split('\n')[0].Trim();
                if (File.Exists(path) && !path.Contains("WindowsApps")) {
                    Log("Python (where): " + path);
                    return path;
                }
            }
        } catch { }
        return null;
    }

    static void KillOldProcesses() {
        foreach (string name in new[] { "Deepchart*", "VolumetricaBridge", "BridgeWrapper" }) {
            foreach (var p in Process.GetProcessesByName(name.Replace("*", ""))) {
                if (p.Id != Process.GetCurrentProcess().Id) {
                    try { p.Kill(); } catch { }
                }
            }
        }
        foreach (var p in Process.GetProcessesByName("python")) {
            try {
                var psi = new ProcessStartInfo("wmic", "process where \"ProcessId=" + p.Id + "\" get CommandLine /value");
                psi.RedirectStandardOutput = true;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                var proc = Process.Start(psi);
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                if (output.Contains("bridge_mitm_proxy") || output.Contains("vol_hist_server")) {
                    p.Kill();
                    Log("Killed proxy PID " + p.Id);
                }
            } catch { }
        }
    }

    static bool IsPortListening(int port) {
        try {
            IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
            foreach (var ep in props.GetActiveTcpListeners())
                if (ep.Port == port) return true;
        } catch { }
        return false;
    }

    static bool AreProxiesUp() {
        return IsPortListening(443) && IsPortListening(12010);
    }

    static bool WaitForProxies(int maxSec) {
        for (int i = 0; i < maxSec; i++) {
            if (AreProxiesUp()) return true;
            Thread.Sleep(1000);
        }
        return AreProxiesUp();
    }

    static bool StartProxies(string python, string histScript, string bridgeProxy, string workDir) {
        if (!File.Exists(histScript) || !File.Exists(bridgeProxy)) {
            Log("Proxy scripts not found at " + workDir);
            return false;
        }
        try {
            var hist = Process.Start(new ProcessStartInfo(python, "\"" + histScript + "\"") {
                WorkingDirectory = workDir,
                CreateNoWindow = true,
                UseShellExecute = false
            });
            Log("vol_hist_server started, PID: " + hist.Id);
            Thread.Sleep(2000);
            var proxy = Process.Start(new ProcessStartInfo(python, "\"" + bridgeProxy + "\"") {
                WorkingDirectory = workDir,
                CreateNoWindow = true,
                UseShellExecute = false
            });
            Log("bridge_mitm_proxy started, PID: " + proxy.Id);
            return true;
        } catch (Exception ex) {
            Log("Failed to start proxies: " + ex.Message);
            return false;
        }
    }

    static bool DismissDialog(IntPtr hWnd) {
        StringBuilder cn = new StringBuilder(256);
        GetClassName(hWnd, cn, 256);
        string className = cn.ToString();

        if (className == "#32770") {
            Log("Win32 dialog: HWND=" + hWnd);
            IntPtr hBtn = FindWindowEx(hWnd, IntPtr.Zero, "Button", "OK");
            if (hBtn == IntPtr.Zero) hBtn = FindWindowEx(hWnd, IntPtr.Zero, "Button", "&OK");
            if (hBtn == IntPtr.Zero) hBtn = FindWindowEx(hWnd, IntPtr.Zero, "Button", null);
            if (hBtn != IntPtr.Zero) PostMessage(hBtn, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            PostMessage(hWnd, WM_COMMAND, (IntPtr)IDOK, IntPtr.Zero);
            SendMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return true;
        }

        if (className.StartsWith("HwndWrapper")) {
            StringBuilder titleBuf = new StringBuilder(512);
            GetWindowText(hWnd, titleBuf, 512);
            string title = titleBuf.ToString();
            string lower = title.ToLower();
            if (lower.Contains("error") || lower.Contains("warning") ||
                lower.Contains("notification")) {
                Log("WPF dialog: HWND=" + hWnd + " Title='" + title + "'");
                SendMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return true;
            }
        }

        return false;
    }

    static void MonitorAllDialogs() {
        int dismissed = 0;
        Thread.Sleep(500);

        while (_running) {
            Thread.Sleep(500);
            try {
                EnumWindows((hWnd, _) => {
                    if (!_running) return false;
                    if (!IsWindowVisible(hWnd)) return true;

                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);

                    StringBuilder cn = new StringBuilder(256);
                    GetClassName(hWnd, cn, 256);
                    string className = cn.ToString();

                    StringBuilder titleBuf = new StringBuilder(512);
                    GetWindowText(hWnd, titleBuf, 512);
                    string title = titleBuf.ToString();

                    if (className == "#32770") {
                        StringBuilder bodyBuf = new StringBuilder(512);
                        IntPtr hStatic = FindWindowEx(hWnd, IntPtr.Zero, "Static", null);
                        if (hStatic != IntPtr.Zero)
                            GetWindowText(hStatic, bodyBuf, 512);
                        Log("Dialog #" + pid + ": Title='" + title + "' Body='" + bodyBuf + "'");
                        if (DismissDialog(hWnd)) dismissed++;
                    } else if (className.StartsWith("HwndWrapper") && title.Length > 0) {
                        string lower = title.ToLower();
                        if (lower.Contains("error") || lower.Contains("warning") ||
                            lower.Contains("notification")) {
                            Log("WPF #" + pid + " Title='" + title + "'");
                            if (DismissDialog(hWnd)) dismissed++;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            } catch { }
        }

        Log("Dialog monitor ended. Dismissed: " + dismissed);
    }

    static void Cleanup() {
        try {
            if (_log != null) { _log.Close(); _log = null; }
        } catch { }
    }
}
