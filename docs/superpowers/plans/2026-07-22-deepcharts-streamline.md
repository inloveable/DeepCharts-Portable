# DeepCharts Streamline Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn DeepCharts into a one-click-launch, zero-Python-dependency trading tool that works on any fresh Windows PC with a single installer.

**Architecture:** `DeepChartsLauncher.exe` (our C#, the only thing users launch) spawns and supervises 3 child processes — `DeepChartsProxy.exe` (PyInstalled Python, combined proxy+hist_server), `VolumetricaBridge.exe`, and `Deepchart.Core.exe`. A Windows Job Object guarantees children die with the parent. Credential Manager stores CQG login secrets. One multiplexed log file. Zero config on clean install.

**Tech Stack:** C# (.NET Framework 4.8, no runtime to install), Python 3.11 + PyInstaller `--onedir`, Inno Setup for installer, Windows Credential Manager (OS-native), Windows Job Objects (OS-native).

**Permanent constraint:** Bridge and Core are closed-source third-party binaries. We can read their traffic, start/stop them, and supervise them — but cannot modify, patch, or add interfaces to them. All supervision logic lives in the launcher because that's the only component we fully control.

---

## File Map

| Path | Action | Purpose |
|------|--------|---------|
| `src/Launcher/DeepChartsLauncher.cs` | Create | Main entry point — Main(), arg parsing, first-run credential dialog, orchestration |
| `src/Launcher/ProcessManager.cs` | Create | Job Object, child process spawn/monitor, crash detection, heartbeat, single-instance mutex |
| `src/Launcher/TrayIcon.cs` | Create | Tray icon with context menu (Open Logs, Restart, Exit), update notification |
| `src/Launcher/NativeMethods.cs` | Create | All P/Invoke declarations: Job Object, Credential Manager, kernel32, advapi32 |
| `src/Launcher/DeepChartsLauncher.csproj` | Create | .NET Framework 4.8 project, C# 10, Windows-specific |
| `src/proxy/entrypoint.py` | Create | Combined entrypoint that runs proxy + hist_server in one asyncio event loop |
| `src/proxy/bridge_mitm_proxy.py` | Copy from `proxy/mitm/` | Unchanged — proxy logic |
| `src/proxy/vol_hist_server.py` | Copy from `proxy/mitm/` | Unchanged — historical server logic (refactored to expose `create_server()`) |
| `src/proxy/config.py` | Copy from `proxy/mitm/` | Unchanged — configuration (already has .env support) |
| `src/proxy/cqg/` | Copy from `proxy/cqg/` | Unchanged — protobuf modules |
| `src/proxy/pyinstaller_build.ps1` | Create | PyInstaller `--onedir` build script |
| `src/proxy/requirements.txt` | Copy from `proxy/mitm/` | Unchanged |
| `build.ps1` | Create (root) | Orchestrates everything: PyInstaller + msbuild + ISCC |
| `installer/DeepChartsSetup.iss` | Modify | Update for new paths, add code signing, add Credential Manager note |
| `README.md` | Rewrite | One paragraph + build instructions + closed-source dependency note |
| `launcher/BridgeWrapper.cs` | Delete | Replaced by DeepChartsLauncher |
| `launcher/BridgeWrapper.exe` | Delete | Old binary |
| `app/BridgeWrapper.exe` | Delete | Old binary |
| `scripts/` | Delete | Entire directory |
| `proxy/mitm/vol_hist_server.py` | Delete | Moved to src/proxy/ |
| `proxy/mitm/test_tls_*.py` | Delete | All TLS test files |
| `proxy/mitm/tls_test*.py` | Delete | All TLS test files |
| `proxy/mitm/.env.template` | Delete | Credentials handled by Credential Manager |
| `.python_path` | Delete | No longer needed — PyInstalled proxy is a .exe |
| `start_all.ps1` | Delete | No longer needed |

---

## Task Dependency Order

Build order is determined by file dependencies, not priority. The launcher components must be built in dependency order: Logger → NativeMethods → ProcessManager → TrayIcon → CredentialManager → Program. Only then can the installer be updated and old files deleted.

| Dep Order | Task | Depends On | Can Parallel |
|-----------|------|------------|--------------|
| 1 | Code Signing | nothing | Yes |
| 2 | Logger | nothing | Yes (with Tasks 3, 5) |
| 3 | NativeMethods | nothing | Yes (with Tasks 2, 5) |
| 4 | ProcessManager | Tasks 2, 3 | No |
| 5 | TrayIcon | Task 2 | Yes (with Tasks 3, 6) |
| 6 | CredentialManager | Task 3 | Yes (with Tasks 2, 5) |
| 7 | Program.cs | Tasks 2-6 | No |
| 8 | Update Notice | Task 5 | No |
| 9 | Combined Proxy | nothing | Yes (with Tasks 1-8) |
| 10 | Installer Polish | Tasks 1-9 | No |
| 11 | Delete + Restructure | Task 10 | No |
| 12 | Integration Test | Tasks 1-11 | No |

---

### Task 1: Code Signing Setup

**Files:**
- Create: `installer/signing-config.md` (instructions, not code)
- Modify: `build.ps1` (add signing step)

- [ ] **Step 1: Set up Azure Trusted Signing**

```powershell
# Instructions — run once manually or in CI:
# 1. Create Azure Trusted Signing account in Azure Portal
# 2. Create certificate profile
# 3. Install SignTool (included in Windows SDK)
# 4. Set these env vars in CI or locally:
#    $env:AZURE_TRUSTED_SIGNING_ACCOUNT = "DeepCharts"
#    $env:AZURE_TRUSTED_SIGNING_PROFILE = "DeepChartsCodeSigning"
#    $env:AZURE_TRUSTED_SIGNING_ENDPOINT = "https://wus.codesigning.azure.net"
# 5. Install NuGet package: Azure.Identity + Azure.Security.KeyVault.Certificates
```

Alternative for development: use a self-signed cert:

```powershell
# Dev-only self-signed cert (NOT for distribution):
New-SelfSignedCertificate -Type Custom -Subject "CN=DeepChartsDev" `
  -KeyUsage DigitalSignature -TextExtension "2.5.29.37={text}1.3.6.1.5.5.7.3.3" `
  -CertStoreLocation "Cert:\CurrentUser\My"
```

- [ ] **Step 2: Create `installer/signing-config.md`** with the signing setup instructions.

- [ ] **Step 3: Add signing to `build.ps1`** (skeleton, populated in installer step)

```powershell
# In build.ps1, after binaries are built:
function Sign-File {
    param([string]$Path)
    $signAccount = $env:AZURE_TRUSTED_SIGNING_ACCOUNT
    if (-not $signAccount) { Write-Host "Skipping signing (no Azure account configured)"; return }
    & signtool sign /fd SHA256 /tr "http://timestamp.digicert.com" /td SHA256 `
        /v "$Path"
}
```

- [ ] **Step 4: Verify signing works**

Run: `signtool verify /pa /v "path\to\signed.exe"`
Expected: "Successfully verified: SHA256 hash match"

---

### Task 3: DeepChartsLauncher — NativeMethods

**Files:**
- Create: `src/Launcher/NativeMethods.cs`

This file contains ALL P/Invoke declarations. Keeping them together avoids duplication and makes security audit easier.

- [ ] **Step 1: Write NativeMethods.cs**

```csharp
using System;
using System.Runtime.InteropServices;

namespace DeepChartsLauncher
{
    internal static class NativeMethods
    {
        // ─── Job Object ─────────────────────────────────────────────────────
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetInformationJobObject(
            IntPtr hJob, JobObjectInfoClass infoClass,
            IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        internal enum JobObjectInfoClass : int
        {
            ExtendedLimitInformation = 9
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public ulong ProcessMemoryLimit;
            public ulong JobMemoryLimit;
            public ulong PeakProcessMemoryUsed;
            public ulong PeakJobMemoryUsed;
        }

        internal const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        internal const string JOB_NAME = "DeepChartsLauncherJob";

        // ─── Single-instance mutex ──────────────────────────────────────────
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern IntPtr CreateMutex(
            IntPtr lpMutexAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInitialOwner, string lpName);

        internal const string MUTEX_NAME = @"Global\DeepChartsLauncher_{B4E7A3C1-9F2D-4A8E-B6C5-1D3F7A9E2B8C}";

        // ─── Credential Manager ─────────────────────────────────────────────
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredWrite(ref CREDENTIAL pCredential, uint flags);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredRead(
            string target, CRED_TYPE type, uint flags, out IntPtr pCredential);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredFree(IntPtr pCredential);

        internal enum CRED_TYPE : uint
        {
            GENERIC = 1
        }

        internal enum CRED_PERSIST : uint
        {
            SESSION = 1,
            LOCAL_MACHINE = 2,
            ENTERPRISE = 3
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct CREDENTIAL
        {
            public uint Flags;
            public CRED_TYPE Type;
            [MarshalAs(UnmanagedType.LPWStr)] public string TargetName;
            [MarshalAs(UnmanagedType.LPWStr)] public string Comment;
            public long LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public CRED_PERSIST Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            [MarshalAs(UnmanagedType.LPWStr)] public string TargetAlias;
            [MarshalAs(UnmanagedType.LPWStr)] public string UserName;
        }

        internal const string CRED_TARGET = "DeepCharts/CQG";
    }
}
```

- [ ] **Step 2: Verify compilation**

Run: `csc.exe /target:module /out:NativeMethods.netmodule src/Launcher/NativeMethods.cs`
Expected: File created with no errors.

---

### Task 4: DeepChartsLauncher — ProcessManager

**Files:**
- Create: `src/Launcher/ProcessManager.cs`

- [ ] **Step 1: Write ProcessManager.cs**

```csharp
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeepChartsLauncher
{
    internal class ProcessManager : IDisposable
    {
        private readonly IntPtr _jobHandle;
        private readonly IntPtr _mutexHandle;
        private readonly string _baseDir;
        private readonly Logger _log;
        private readonly List<ManagedProcess> _children = new();
        private readonly string _heartbeatPath;
        private Timer _heartbeatTimer;
        private bool _disposed;

        public bool IsFirstInstance { get; private set; }

        public ProcessManager(string baseDir, Logger log)
        {
            _baseDir = baseDir;
            _log = log;

            // Single-instance mutex
            _mutexHandle = NativeMethods.CreateMutex(IntPtr.Zero, true, NativeMethods.MUTEX_NAME);
            int err = Marshal.GetLastWin32Error();
            IsFirstInstance = err == 0;
            if (!IsFirstInstance)
            {
                _log.Info("[MUTEX] Another instance is already running. Exiting.");
                return;
            }
            _log.Info("[MUTEX] First instance acquired.");

            // Job Object — children die with parent
            _jobHandle = NativeMethods.CreateJobObject(IntPtr.Zero, NativeMethods.JOB_NAME);
            if (_jobHandle == IntPtr.Zero)
            {
                _log.Error("[JOB] Failed to create Job Object: " + Marshal.GetLastWin32Error());
                return;
            }

            var extendedInfo = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            extendedInfo.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int size = Marshal.SizeOf(typeof(NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(extendedInfo, ptr, false);
            bool ok = NativeMethods.SetInformationJobObject(
                _jobHandle, NativeMethods.JobObjectInfoClass.ExtendedLimitInformation,
                ptr, (uint)size);
            Marshal.FreeHGlobal(ptr);

            if (!ok)
                _log.Error("[JOB] Failed to set kill-on-close: " + Marshal.GetLastWin32Error());
            else
                _log.Info("[JOB] Job Object created with KILL_ON_JOB_CLOSE");

            // Heartbeat path
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string dbDir = Path.Combine(appData, "DeepCharts");
            Directory.CreateDirectory(dbDir);
            _heartbeatPath = Path.Combine(dbDir, "heartbeat.txt");

            // Check for stale heartbeat from previous session
            if (File.Exists(_heartbeatPath))
            {
                string prev = File.ReadAllText(_heartbeatPath).Trim();
                if (prev.Length > 0 && long.TryParse(prev, out long ts))
                {
                    DateTime prevTime = DateTime.FromFileTime(ts);
                    if ((DateTime.UtcNow - prevTime).TotalSeconds > 90)
                        _log.Warn("[HEARTBEAT] Previous session heartbeat is stale — may have hung.");
                }
            }
        }

        public void StartHeartbeat()
        {
            _heartbeatTimer = new Timer(_ =>
            {
                try { File.WriteAllText(_heartbeatPath, DateTime.UtcNow.ToFileTime().ToString()); }
                catch { }
            }, null, TimeSpan.Zero, TimeSpan.FromSeconds(30));
            _log.Info("[HEARTBEAT] Started (30s interval)");
        }

        public Process StartChild(string exePath, string args = null, string workingDir = null)
        {
            if (!IsFirstInstance) return null;

            var psi = new ProcessStartInfo(exePath, args ?? "")
            {
                WorkingDirectory = workingDir ?? Path.GetDirectoryName(exePath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var proc = new Process { StartInfo = psi };
            var managed = new ManagedProcess { Process = proc, Name = Path.GetFileNameWithoutExtension(exePath) };

            // Capture stdout/stderr into log
            proc.OutputDataReceived += (s, e) => { if (e.Data != null) _log.Info($"[{managed.Name}] {e.Data}"); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) _log.Error($"[{managed.Name}] {e.Data}"); };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            // Assign to Job Object
            if (_jobHandle != IntPtr.Zero)
            {
                bool assigned = NativeMethods.AssignProcessToJobObject(_jobHandle, proc.Handle);
                if (!assigned)
                    _log.Warn($"[JOB] Failed to assign {managed.Name} (PID {proc.Id}): " + Marshal.GetLastWin32Error());
                else
                    _log.Info($"[JOB] Assigned {managed.Name} (PID {proc.Id}) to Job Object");
            }

            // Crash detection
            proc.Exited += (s, e) =>
            {
                int code = proc.ExitCode;
                _log.Warn($"[CRASH] {managed.Name} exited unexpectedly with code {code}");
                TrayIcon.Notify("DeepCharts",
                    $"{managed.Name} crashed (exit code {code}).\nRight-click tray icon → Restart.");
            };
            proc.EnableRaisingEvents = true;

            lock (_children) _children.Add(managed);
            _log.Info($"[PROC] Started {managed.Name} (PID {proc.Id}): {exePath}");
            return proc;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _heartbeatTimer?.Dispose();

            // Kill children
            lock (_children)
            {
                foreach (var c in _children)
                {
                    try { if (!c.Process.HasExited) c.Process.Kill(); }
                    catch { }
                }
            }

            if (_jobHandle != IntPtr.Zero) NativeMethods.SetInformationJobObject(
                _jobHandle, NativeMethods.JobObjectInfoClass.ExtendedLimitInformation,
                IntPtr.Zero, 0); // triggers kill-on-close
            if (_mutexHandle != IntPtr.Zero) NativeMethods.ReleaseMutex(_mutexHandle);
        }

        private class ManagedProcess
        {
            public Process Process { get; set; }
            public string Name { get; set; }
        }
    }
}
```

Note: Add `[DllImport("kernel32.dll")] static extern bool ReleaseMutex(IntPtr hMutex);` to NativeMethods.cs.

- [ ] **Step 2: Verify compilation**

Run: `csc.exe /target:module /out:ProcessManager.netmodule src/Launcher/ProcessManager.cs`
Expected: Compiles cleanly.

---

### Task 2: DeepChartsLauncher — Logger

**Files:**
- Create: `src/Launcher/Logger.cs`

- [ ] **Step 1: Write Logger.cs**

```csharp
using System;
using System.IO;
using System.Text;

namespace DeepChartsLauncher
{
    internal class Logger : IDisposable
    {
        private readonly StreamWriter _writer;
        private readonly object _lock = new();
        private readonly string _logDir;
        private readonly string _logFile;

        public string LogPath => _logFile;

        public Logger()
        {
            _logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeepCharts", "logs");
            Directory.CreateDirectory(_logDir);
            _logFile = Path.Combine(_logDir, "deepcharts.log");
            _writer = new StreamWriter(_logFile, false, Encoding.UTF8) { AutoFlush = true };

            // Trim old logs — keep last 5 MB
            try
            {
                var fi = new FileInfo(_logFile);
                if (fi.Exists && fi.Length > 5 * 1024 * 1024)
                {
                    string archive = Path.Combine(_logDir, $"deepcharts_{DateTime.Now:yyyyMMdd_HHmmss}.log");
                    File.Move(_logFile, archive);
                }
            }
            catch { }
        }

        public void Info(string msg) => Write("INFO", msg);
        public void Warn(string msg) => Write("WARN", msg);
        public void Error(string msg) => Write("ERROR", msg);

        private void Write(string level, string msg)
        {
            string line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}";
            lock (_lock)
            {
                _writer.WriteLine(line);
                Console.WriteLine(line);
            }
        }

        public void Dispose()
        {
            lock (_lock) { _writer?.Close(); }
        }
    }
}
```

- [ ] **Step 2: Verify compilation**

Run: `csc.exe /target:module /out:Logger.netmodule src/Launcher/Logger.cs`
Expected: Compiles cleanly.

---

### Task 5: DeepChartsLauncher — TrayIcon

**Files:**
- Create: `src/Launcher/TrayIcon.cs`

- [ ] **Step 1: Write TrayIcon.cs**

```csharp
using System;
using System.Diagnostics;
using System.Windows.Forms;

namespace DeepChartsLauncher
{
internal class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly Logger _log;
    private static TrayIcon _instance;

    public TrayIcon(Logger log)
    {
        _instance = this;
        _log = log;

        _menu = new ContextMenuStrip();
        _menu.Items.Add("Open Logs Folder", null, (s, e) => OpenLogs());
        _menu.Items.Add("Restart Bridge", null, (s, e) => RestartBridge());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Check for Updates", null, (s, e) => CheckUpdate());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (s, e) => Application.Exit());

        _icon = new NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath),
            ContextMenuStrip = _menu,
            Text = "DeepCharts",
            Visible = true
        };

        log.Info("[TRAY] Tray icon created");
        CheckUpdateSilent();
    }

    public static void Notify(string title, string text)
    {
        _instance?._icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
    }

        private void OpenLogs()
        {
            string dir = Path.GetDirectoryName(_log.LogPath);
            if (dir != null) Process.Start("explorer.exe", dir);
        }

        private void CheckUpdateSilent()
        {
            // Background HTTP GET to GitHub Releases
            try
            {
                using var wc = new System.Net.WebClient();
                wc.DownloadStringCompleted += (s, e) =>
                {
                    if (e.Error != null) return;
                    // Parse version.json — shows tray notification if newer
                    // (simplified: just check HTTP status)
                };
                wc.DownloadStringAsync(new Uri("https://api.github.com/repos/sires11017/DeepCharts-Portable/releases/latest"));
            }
            catch { }
        }

        private void CheckUpdate()
        {
            try
            {
                Process.Start("https://github.com/sires11017/DeepCharts-Portable/releases");
            }
            catch { }
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }
    }
}
```

Add reference via `System.Windows.Forms` and `System.Drawing`.

- [ ] **Step 2: Verify compilation**

Run: `csc.exe /target:module /out:TrayIcon.netmodule /reference:System.Windows.Forms.dll,System.Drawing.dll src/Launcher/TrayIcon.cs`
Expected: Compiles cleanly.

---

### Task 6: DeepChartsLauncher — CredentialManager class

**Files:**
- Create: `src/Launcher/CredentialManager.cs`

- [ ] **Step 1: Write CredentialManager.cs**

```csharp
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DeepChartsLauncher
{
    internal static class CredentialHelper
    {
        public static bool StoreCredentials(string username, string password)
        {
            byte[] blob = Encoding.Unicode.GetBytes(password);
            var cred = new NativeMethods.CREDENTIAL
            {
                Type = NativeMethods.CRED_TYPE.GENERIC,
                TargetName = NativeMethods.CRED_TARGET,
                UserName = username,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = Marshal.AllocHGlobal(blob.Length),
                Persist = NativeMethods.CRED_PERSIST.LOCAL_MACHINE,
                Comment = "DeepCharts CQG login"
            };
            Marshal.Copy(blob, 0, cred.CredentialBlob, blob.Length);

            bool result = NativeMethods.CredWrite(ref cred, 0);
            Marshal.FreeHGlobal(cred.CredentialBlob);
            return result;
        }

        public static (string username, string password) ReadCredentials()
        {
            IntPtr ptr;
            bool ok = NativeMethods.CredRead(NativeMethods.CRED_TARGET, NativeMethods.CRED_TYPE.GENERIC, 0, out ptr);
            if (!ok) return (null, null);

            try
            {
                var cred = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(ptr);
                string username = cred.UserName;
                byte[] blob = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, blob, 0, (int)cred.CredentialBlobSize);
                string password = Encoding.Unicode.GetString(blob).TrimEnd('\0');
                return (username, password);
            }
            finally
            {
                NativeMethods.CredFree(ptr);
            }
        }

        public static bool DeleteCredentials()
        {
            // P/Invoke for CredDelete
            return CredDelete(NativeMethods.CRED_TARGET, NativeMethods.CRED_TYPE.GENERIC, 0);
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CredDelete(string target, NativeMethods.CRED_TYPE type, uint flags);

        // DPAPI fallback — writes encrypted file, no external deps
        private static readonly string _fallbackPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeepCharts", "credentials.enc");

        public static void StoreFallback(string username, string password)
        {
            string data = $"{username}\0{password}";
            byte[] plain = Encoding.UTF8.GetBytes(data);
            byte[] encrypted = System.Security.Cryptography.ProtectedData.Protect(
                plain, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            System.IO.File.WriteAllBytes(_fallbackPath, encrypted);
        }

        public static (string, string) ReadFallback()
        {
            if (!System.IO.File.Exists(_fallbackPath)) return (null, null);
            try
            {
                byte[] encrypted = System.IO.File.ReadAllBytes(_fallbackPath);
                byte[] plain = System.Security.Cryptography.ProtectedData.Unprotect(
                    encrypted, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                string data = Encoding.UTF8.GetString(plain);
                int sep = data.IndexOf('\0');
                if (sep < 0) return (null, null);
                return (data[..sep], data[(sep + 1)..]);
            }
            catch { return (null, null); }
        }
    }
}
```

Add `System.Security.Cryptography` using.

- [ ] **Step 2: Verify compilation**

Run: `csc.exe /target:module /out:CredentialManager.netmodule src/Launcher/CredentialManager.cs`
Expected: Compiles cleanly.

---

### Task 7: DeepChartsLauncher — Program.cs (Main entry point)

**Files:**
- Create: `src/Launcher/Program.cs`
- Create: `src/Launcher/DeepChartsLauncher.csproj`

This ties everything together: Main() orchestrates the full startup sequence.

- [ ] **Step 1: Write Program.cs**

```csharp
using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DeepChartsLauncher
{
    static class Program
    {
        private static Logger _log;
        private static ProcessManager _processManager;
        private static TrayIcon _tray;

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string repoRoot = FindRepoRoot(baseDir);

            _log = new Logger();
            _log.Info("=== DeepCharts Launcher v1.0 ===");
            _log.Info("BaseDir: " + baseDir);

            _processManager = new ProcessManager(baseDir, _log);
            if (!_processManager.IsFirstInstance)
                return; // mutex failed — another instance is running

            _processManager.StartHeartbeat();

            _tray = new TrayIcon(_log);

            // -- Credential check --
            var (username, password) = CredentialHelper.ReadCredentials();
            if (username == null)
                (username, password) = CredentialHelper.ReadFallback();

            if (username == null)
            {
                _log.Info("[CRED] No stored credentials — showing first-run dialog");
                if (!ShowCredentialDialog())
                {
                    _log.Error("[CRED] No credentials provided — cannot continue");
                    TrayIcon.Notify("DeepCharts", "No CQG credentials configured. Exiting.");
                    Cleanup();
                    return;
                }
                // Retry read after dialog
                (username, password) = CredentialHelper.ReadCredentials();
                if (username == null)
                    (username, password) = CredentialHelper.ReadFallback();
            }

            _log.Info($"[CRED] Using CQG user: {username}");

            // -- Set env vars for proxy --
            Environment.SetEnvironmentVariable("CQG_USERNAME", username, EnvironmentVariableTarget.Process);
            Environment.SetEnvironmentVariable("CQG_PASSWORD", password, EnvironmentVariableTarget.Process);

            // -- Start proxy --
            string proxyExe = FindProxyExe(repoRoot);
            if (proxyExe != null)
                _processManager.StartChild(proxyExe, workingDir: repoRoot);
            else
                _log.Error("[PROXY] DeepChartsProxy.exe not found — proxy will not start");

            // -- Start Bridge --
            string bridgeExe = Path.Combine(repoRoot, "app", "bridge", "VolumetricaBridge.exe");
            if (File.Exists(bridgeExe))
                _processManager.StartChild(bridgeExe, workingDir: Path.Combine(repoRoot, "app", "bridge"));
            else
                _log.Error("[BRIDGE] VolumetricaBridge.exe not found at " + bridgeExe);

            // -- Start Core --
            string coreExe = Path.Combine(repoRoot, "app", "Deepchart.Core.exe");
            if (File.Exists(coreExe))
                _processManager.StartChild(coreExe, workingDir: Path.Combine(repoRoot, "app"));
            else
                _log.Error("[CORE] Deepchart.Core.exe not found at " + coreExe);

            // -- Run message loop (tray icon) --
            Application.Run();

            Cleanup();
        }

        private static string FindRepoRoot(string baseDir)
        {
            // Walk up to find proxy/ directory
            string dir = baseDir;
            for (int i = 0; i < 5; i++)
            {
                if (Directory.Exists(Path.Combine(dir, "proxy")) ||
                    Directory.Exists(Path.Combine(dir, "src", "proxy")))
                    return dir;
                dir = Path.GetDirectoryName(dir);
                if (dir == null) break;
            }
            return baseDir;
        }

        private static string FindProxyExe(string repoRoot)
        {
            string[] candidates = {
                Path.Combine(repoRoot, "src", "proxy", "dist", "DeepChartsProxy", "DeepChartsProxy.exe"),
                Path.Combine(repoRoot, "proxy", "dist", "DeepChartsProxy", "DeepChartsProxy.exe"),
            };
            foreach (var c in candidates)
                if (File.Exists(c)) return c;
            return null;
        }

        private static bool ShowCredentialDialog()
        {
            // Simple WinForms dialog for first-run credential entry
            var form = new Form
            {
                Text = "DeepCharts — CQG Login",
                Width = 400, Height = 220,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen
            };

            var lblUser = new Label { Text = "CQG Username:", Left = 20, Top = 20, Width = 120 };
            var txtUser = new TextBox { Left = 150, Top = 18, Width = 200 };
            var lblPass = new Label { Text = "CQG Password:", Left = 20, Top = 55, Width = 120 };
            var txtPass = new TextBox { Left = 150, Top = 53, Width = 200, UseSystemPasswordChar = true };
            var btnSave = new Button { Text = "Save", Left = 150, Top = 95, Width = 100 };
            var btnCancel = new Button { Text = "Cancel", Left = 260, Top = 95, Width = 80, DialogResult = DialogResult.Cancel };
            var lblNote = new Label
            {
                Text = "Credentials stored in Windows Credential Manager.",
                Left = 20, Top = 135, Width = 350,
                Font = new System.Drawing.Font("Segoe UI", 8, System.Drawing.FontStyle.Italic),
                ForeColor = System.Drawing.Color.Gray
            };

            btnSave.Click += (s, e) =>
            {
                string u = txtUser.Text.Trim();
                string p = txtPass.Text;
                if (string.IsNullOrEmpty(u) || string.IsNullOrEmpty(p))
                {
                    MessageBox.Show("Username and password are required.", "Validation",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                bool stored = CredentialHelper.StoreCredentials(u, p);
                if (!stored)
                {
                    // Fallback to DPAPI
                    CredentialHelper.StoreFallback(u, p);
                    _log.Info("[CRED] Stored via DPAPI fallback");
                }
                else
                    _log.Info("[CRED] Stored in Credential Manager");
                form.DialogResult = DialogResult.OK;
                form.Close();
            };

            form.Controls.AddRange(new Control[] { lblUser, txtUser, lblPass, txtPass, btnSave, btnCancel, lblNote });
            form.CancelButton = btnCancel;
            return form.ShowDialog() == DialogResult.OK;
        }

        private static void Cleanup()
        {
            _tray?.Dispose();
            _processManager?.Dispose();
            _log?.Dispose();
        }
    }
}
```

- [ ] **Step 2: Create DeepChartsLauncher.csproj**

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net48</TargetFramework>
    <LangVersion>10</LangVersion>
    <UseWindowsForms>true</UseWindowsForms>
    <AssemblyName>DeepChartsLauncher</AssemblyName>
    <ApplicationIcon>..\..\app\deepcharts.ico</ApplicationIcon>
    <PlatformTarget>x64</PlatformTarget>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System.Windows.Forms" />
    <Reference Include="System.Drawing" />
    <Reference Include="System.Security" />
  </ItemGroup>
</Project>
```

- [ ] **Step 3: Build and verify**

Run: `msbuild src/Launcher/DeepChartsLauncher.csproj /p:Configuration=Release`
Expected: `src/Launcher/bin/Release/net48/DeepChartsLauncher.exe` is produced. File size ~30 KB.

- [ ] **Step 4: Test launcher starts and shows tray icon**

Run: `start src/Launcher/bin/Release/net48/DeepChartsLauncher.exe`
Expected: Tray icon appears, log written to `%LOCALAPPDATA%\DeepCharts\logs\deepcharts.log`

---

### Task 8: Update Notice

**Files:**
- Modify: `src/Launcher/TrayIcon.cs` (already has CheckUpdateSilent — wire it up)

- [ ] **Step 1: Wire up real version check in TrayIcon.cs**

Replace the simplified CheckUpdateSilent with a real version.json parser:

```csharp
private void CheckUpdateSilent()
{
    try
    {
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
        using var wc = new System.Net.WebClient();
        wc.Headers.Add("User-Agent", "DeepChartsLauncher/1.0");
        wc.DownloadStringCompleted += (s, e) =>
        {
            if (e.Error != null || e.Cancelled) return;
            try
            {
                // Parse JSON: find the "tag_name" of latest release
                var doc = System.Text.Json.JsonDocument.Parse(e.Result);
                string latest = doc.RootElement.GetProperty("tag_name").GetString();
                if (!string.IsNullOrEmpty(latest) &&
                    string.Compare(latest.TrimStart('v'), "1.0.0",
                        StringComparison.OrdinalIgnoreCase) > 0)
                {
                    _log.Info($"[UPDATE] New version available: {latest}");
                    Notify("Update Available",
                        $"DeepCharts {latest} is ready.\nClick tray menu → Check for Updates");
                }
            }
            catch (Exception ex)
            {
                _log.Debug($"[UPDATE] Parse failed: {ex.Message}");
            }
        };
        wc.DownloadStringAsync(new Uri("https://api.github.com/repos/sires11017/DeepCharts-Portable/releases/latest"));
    }
    catch (Exception ex)
    {
        _log.Debug($"[UPDATE] Check failed: {ex.Message}");
    }
}
```

Add `using System.Text.Json;` at top.

Add a Debug() method to Logger.cs:
```csharp
public void Debug(string msg) => Write("DEBUG", msg);
```

- [ ] **Step 2: Rebuild launcher and verify**

Run: `msbuild src/Launcher/DeepChartsLauncher.csproj /p:Configuration=Release`
Expected: Clean build.

---

### Task 9: Combine Proxy + Historical Server

**Files:**
- Create: `src/proxy/entrypoint.py`
- Create: `src/proxy/pyinstaller_build.ps1`
- Copy: `proxy/mitm/bridge_mitm_proxy.py` → `src/proxy/bridge_mitm_proxy.py`
- Modify: `src/proxy/bridge_mitm_proxy.py` (add `create_server()` function)
- Modify: `src/proxy/vol_hist_server.py` (add `create_server()` function)

- [ ] **Step 1: Refactor bridge_mitm_proxy.py to expose create_server()**

Add this function before the `main()` block:

```python
async def create_server():
    """Start the proxy server and return it. Used by entrypoint.py for combining with hist_server."""
    global client_ctx
    ensure_ca()

    server_ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    server_ctx.load_cert_chain(CERT, KEY)

    client_ctx = ssl.create_default_context()
    client_ctx.check_hostname = False
    client_ctx.verify_mode    = ssl.CERT_NONE

    server = await asyncio.start_server(handle, config.BRIDGE_PROXY_BIND_HOST, PROXY_PORT, ssl=server_ctx)
    log.info(f"[*] Bridge MITM Proxy listening on {config.BRIDGE_PROXY_BIND_HOST}:{PROXY_PORT}")
    return server
```

Replace the `main()` function:
```python
async def main():
    server = await create_server()
    async with server:
        await server.serve_forever()
```

- [ ] **Step 2: Refactor vol_hist_server.py to expose create_server()**

Replace `main()` with a factory:

```python
async def create_server():
    """Start the mock historical server and return it."""
    logging.getLogger("websockets.server").setLevel(logging.WARNING)
    server = await websockets.serve(
        handle_client,
        config.VOL_HIST_HOST,
        config.VOL_HIST_PORT,
        process_request=process_request,
        ping_interval=10,
        ping_timeout=5,
        close_timeout=30,
    )
    log.info(f"[*] Historical mock server on ws://{config.VOL_HIST_HOST}:{config.VOL_HIST_PORT}")
    return server

async def main():
    log.info("=" * 60)
    log.info("[*] Volumetrica Historical Mock Server")
    log.info("=" * 60)
    server = await create_server()
    async with server:
        await asyncio.Future()
```

- [ ] **Step 3: Create entrypoint.py**

```python
#!/usr/bin/env python3
"""
Combined entry point for DeepChartsProxy.
Runs both the CQG MITM proxy (port 443) and the historical mock server (port 12010)
in the same asyncio event loop.
"""
import asyncio
import logging
import os

logging.basicConfig(
    level=logging.DEBUG,
    format="%(asctime)s [%(levelname)s] %(message)s",
    handlers=[logging.StreamHandler()],
)

async def main():
    # Import both server modules
    import bridge_mitm_proxy as proxy
    import vol_hist_server as hist

    proxy_server = await proxy.create_server()
    hist_server = await hist.create_server()

    print("=== DeepCharts Proxy ===")
    print(f"  CQG proxy:  https://0.0.0.0:443")
    print(f"  Hist mock:  ws://0.0.0.0:12010")
    print("=" * 24)

    # Run both servers concurrently
    async with proxy_server, hist_server:
        await asyncio.gather(
            proxy_server.serve_forever(),
            hist_server.serve_forever()
        )

if __name__ == "__main__":
    asyncio.run(main())
```

- [ ] **Step 4: Create pyinstaller_build.ps1**

```powershell
param(
    [string]$Python = "python",
    [string]$OutputDir = "$PSScriptRoot\dist"
)

$ErrorActionPreference = "Stop"

# Ensure PyInstaller is available
$pipOutput = & $Python -m pip install pyinstaller 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Error "Failed to install PyInstaller: $pipOutput"
    exit 1
}

# Build --onedir (NOT onefile — avoids AV false positives)
$distDir = Join-Path $OutputDir "DeepChartsProxy"
if (Test-Path $distDir) { Remove-Item -Recurse -Force $distDir }

& $Python -m PyInstaller `
    --onedir `
    --name "DeepChartsProxy" `
    --distpath $OutputDir `
    --workpath "$PSScriptRoot\build" `
    --add-data "$PSScriptRoot\config.py;." `
    --add-data "$PSScriptRoot\..\..\certs;certs" `
    --hidden-import "WebAPI.webapi_2_pb2" `
    --hidden-import "WebAPI.user_session_2_pb2" `
    --hidden-import "WebAPI.market_data_2_pb2" `
    --hidden-import "WebAPI.historical_2_pb2" `
    --hidden-import "google.protobuf" `
    --clean `
    "$PSScriptRoot\entrypoint.py"

if ($LASTEXITCODE -ne 0) {
    Write-Error "PyInstaller build failed"
    exit 1
}

Write-Host "DeepChartsProxy.exe built at: $distDir\DeepChartsProxy.exe"
```

- [ ] **Step 5: Run PyInstaller build and verify**

Run: `powershell -File src/proxy/pyinstaller_build.ps1`
Expected: `src/proxy/dist/DeepChartsProxy/DeepChartsProxy.exe` exists. Run it briefly to confirm it starts and listens on ports 443 and 12010.

---

### Task 11: Delete Everything

**Files:** Delete all files listed below.

- [ ] **Step 1: Delete launcher/BridgeWrapper.cs and launcher/BridgeWrapper.exe**

```powershell
Remove-Item -Force "launcher/BridgeWrapper.cs", "launcher/BridgeWrapper.exe"
Remove-Item -Force "app/BridgeWrapper.exe"
```

- [ ] **Step 2: Delete all TLS test files**

```powershell
Remove-Item -Force "proxy/mitm/test_tls_client.py", "proxy/mitm/test_tls_server.py"
Remove-Item -Force "proxy/mitm/tls_test.py", "proxy/mitm/tls_test_fixed.py"
Remove-Item -Force "proxy/mitm/tls_test_log.py", "proxy/mitm/tls_test_manual.py"
Remove-Item -Force "proxy/mitm/tls_test_selector.py"
```

- [ ] **Step 3: Delete all support scripts**

```powershell
Remove-Item -Recurse -Force "scripts"
Remove-Item -Force "start_all.ps1", ".python_path", "proxy/mitm/.env.template"
Remove-Item -Force "proxy/mitm/vol_hist_server.py"
```

- [ ] **Step 4: Delete old proxy mitm __pycache__**

```powershell
Remove-Item -Recurse -Force "proxy/mitm/__pycache__" -ErrorAction SilentlyContinue
```

- [ ] **Step 5: Delete old .gitkeep or stub files**

Check for any remaining stub files:
```powershell
Get-ChildItem -Recurse -Filter ".gitkeep" | Remove-Item -Force
```

- [ ] **Step 6: Verify deletions**

Run: `Get-ChildItem -Recurse -Filter "BridgeWrapper*" | Select-Object FullName`
Expected: Empty (no BridgeWrapper files remain).

---

### Task 10: Installer Polish

**Files:**
- Modify: `installer/DeepChartsSetup.iss`

- [ ] **Step 1: Update ISS script for new paths and signing**

Key changes to the ISS file:
- Source paths point to `src/Launcher/bin/Release/net48/DeepChartsLauncher.exe` instead of old BridgeWrapper
- Source paths point to `src/proxy/dist/DeepChartsProxy/` for PyInstalled proxy
- Remove old PowerShell scripts from installation
- Add SignedUninstaller directive
- Add comment about CA cert trust boundary in README

```inno
; Partial diff of key changes:

[Setup]
; ...
AppId={{D3E7F1A2-8B4C-4A5E-9F6D-2C1B8A7E4F3C}}
SignedUninstaller=yes

[Files]
; Launcher
Source: "src\Launcher\bin\Release\net48\DeepChartsLauncher.exe"; DestDir: "{app}"
; Proxy (PyInstalled — one dir)
Source: "src\proxy\dist\DeepChartsProxy\*"; DestDir: "{app}\proxy"; Flags: recursesubdirs createallsubdirs
; Bridge + Core (unchanged)
Source: "app\bridge\*"; DestDir: "{app}\bridge"; Flags: recursesubdirs createallsubdirs
Source: "app\Deepchart.Core.exe"; DestDir: "{app}"
Source: "app\Deepchart.Core.exe.config"; DestDir: "{app}"

; Remove old scripts (no longer needed)
; scripts\* was here — deleted
```

- [ ] **Step 2: Add CA cert disclosure to README (written in Task 12)**

---

### Task 12: Repo Restructure & README

**Files:**
- Create: `README.md` (rewrite)
- Modify: `.gitignore`
- Create: `build.ps1` (root orchestrator)

- [ ] **Step 1: Write README.md**

```markdown
# DeepCharts

Real-time futures charting with CQG market data.

**Permanent constraint:** This project depends on two closed-source third-party binaries
(`VolumetricaBridge.exe` and `Deepchart.Core.exe`) which we cannot read, patch, or add
interfaces to. All supervision and integration code works around this constraint — see
`src/Launcher/` for the harness layer.

## Requirements

- Windows 10/11 (x64)
- A valid CQG demo or live account

## Build

```powershell
.\build.ps1
```

Produces `output\DeepCharts-Setup-x.x.x.exe` — a signed, one-click installer.

## Install

Run the installer. It handles:
- Installing the application
- Setting up the CQG connection proxy (TLS interception on `demoapi.cqg.com:443`
  to patch login credentials — a self-signed CA cert is installed to the Trusted
  Root store for this purpose)
- Windows Defender exclusion for the install directory
- Start menu & desktop shortcuts

## Runtime

Double-click `DeepChartsLauncher.exe`. On first run, enter your CQG credentials.
Credentials are stored in the Windows Credential Manager (or DPAPI-encrypted as
fallback). The launcher spawns the proxy, bridge, and charting application, and
supervises them via a Windows Job Object.
```

- [ ] **Step 2: Write root build.ps1**

```powershell
param(
    [string]$Version = "1.0.0",
    [string]$Configuration = "Release",
    [switch]$Sign
)

$ErrorActionPreference = "Stop"
$rootDir = $PSScriptRoot

Write-Host "=== DeepCharts Build v$Version ==="

# 1. Build launcher
Write-Host "[1/3] Building DeepChartsLauncher..."
msbuild "$rootDir\src\Launcher\DeepChartsLauncher.csproj" /p:Configuration=$Configuration /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw "Launcher build failed" }

# 2. Build proxy (PyInstaller)
Write-Host "[2/3] Building DeepChartsProxy..."
& "$rootDir\src\proxy\pyinstaller_build.ps1"
if ($LASTEXITCODE -ne 0) { throw "Proxy build failed" }

# 3. Build installer
Write-Host "[3/3] Building installer..."
$issPath = "$rootDir\installer\DeepChartsSetup.iss"
if (-not (Test-Path $issPath)) { throw "ISS file not found: $issPath" }

if ($Sign) {
    # Sign binaries before packaging
    & "$rootDir\installer\sign-binaries.ps1"
}

& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" $issPath /dMyAppVersion=$Version
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }

Write-Host "=== Build complete ==="
```

- [ ] **Step 3: Update .gitignore**

```gitignore
# Build output
src/Launcher/bin/
src/Launcher/obj/
src/proxy/dist/
src/proxy/build/
output/

# Python (source only)
__pycache__/
*.pyc
*.pyo

# Credentials (never commit)
*.enc
credentials.txt

# OS files
Thumbs.db
.DS_Store
```

- [ ] **Step 4: Create the restructured directories**

```powershell
# Ensure new structure exists
New-Item -ItemType Directory -Force -Path "src\Launcher"
New-Item -ItemType Directory -Force -Path "src\proxy"
```

- [ ] **Step 5: Verify repo structure**

Run: `Get-ChildItem -Recurse -Depth 2 | Where-Object { $_.PSIsContainer } | Select-Object FullName`
Expected clean structure matching the file map.

---

### Task 13: Final Integration Test

- [ ] **Step 1: Full build**

Run: `.\build.ps1 -Version 1.0.0`
Expected: All three build steps succeed. Installer produced in `output\`.

- [ ] **Step 2: Run installer on a test machine**

Install on a clean Windows VM or test machine.
Expected: No SmartScreen warning (if signed). Quick install. Desktop shortcut created.

- [ ] **Step 3: First-run flow**

Double-click `DeepChartsLauncher.exe`.
Expected: Credential dialog appears. Enter CQG credentials. All 3 child processes start.
Tray icon appears with context menu.

- [ ] **Step 4: Verify log**

Check `%LOCALAPPDATA%\DeepCharts\logs\deepcharts.log`
Expected: Clean startup log with no errors.

- [ ] **Step 5: Kill launcher**

Kill `DeepChartsLauncher.exe` from Task Manager.
Expected: All child processes die within seconds (Job Object).

- [ ] **Step 6: Launch again**

Double-click again.
Expected: Single-instance mutex allows second launch (first is dead). New session starts cleanly.

---

## Summary

| Before | After |
|--------|-------|
| 5+ processes (proxy, hist_server, bridge, core, wrapper) | 4 processes (launcher, proxy, bridge, core) |
| Python 3.11 required (specific version) | No Python needed (PyInstalled) |
| 10+ support scripts | 0 scripts |
| Plaintext credentials in .env | Credential Manager + DPAPI fallback |
| No crash recovery | Job Object + crash detection + heartbeat |
| Unsigned installer (SmartScreen block) | Signed installer |
| Orphan processes on crash | OS-guaranteed cleanup |
| Multiple log files | One multiplexed log |
| Config file at install dir | Config at %LOCALAPPDATA% |
