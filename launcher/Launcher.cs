using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

class DeepChartsApp
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool firstCreated;
        Mutex mtx = new Mutex(true, "DeepChartsLauncher", out firstCreated);
        if (!firstCreated)
        {
            MessageBox.Show("DeepCharts is already running.", "DeepCharts", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using (mtx)
        {
            Application.Run(new MainForm());
        }
    }
}

class MainForm : Form
{
    // ─── Job Object (auto-kill children on crash) ──────────────────────────────
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInfoClass,
        IntPtr lpJobObjectInfo, int cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    const int JobObjectExtendedLimitInformation = 9;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public IntPtr MinimumWorkingSetSize;
        public IntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public IntPtr Affinity;
        public uint ChildProcessCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public uint ProcessMemoryLimit;
        public uint JobMemoryLimit;
        public uint PeakProcessMemoryUsed;
        public uint PeakJobMemoryUsed;
    }

    IntPtr _jobHandle;
    readonly object _stateLock = new object();

    string BaseDir;
    string DataDir;
    string PythonExe;
    bool IsNewVersion;
    int ProxyPort;
    int HistPort;
    Process ProxyProc;
    Process HistProc;
    Process BridgeProc;
    Process AppProc;
    System.Windows.Forms.Timer HealthTimer;
    System.Windows.Forms.Timer LogTimer;
    TextBox TxtLog;
    Label LblProxy;
    Label LblHistSrv;
    Label LblApp;
    Label LblCQG;
    Button BtnStart;
    Button BtnStop;
    Button BtnCred;
    bool Running;
    string SavedUser;
    string SavedPass;
    string CredFilePath;
    string LastLogPath;
    long LastLogOffset;
    long LastHealthOffset;
    int LauncherPid;
    int CoreDisconnectedCount;
    NotifyIcon TrayIcon;

    public MainForm()
    {
        BaseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        LauncherPid = Process.GetCurrentProcess().Id;
        DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeepCharts");
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(Path.Combine(DataDir, "logs"));

        // Create job object: auto-terminate child processes if launcher crashes
        _jobHandle = CreateJobObject(IntPtr.Zero, null);
        if (_jobHandle != IntPtr.Zero)
        {
            var jobInfo = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            jobInfo.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int sz = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(sz);
            Marshal.StructureToPtr(jobInfo, ptr, false);
            SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ptr, sz);
            Marshal.FreeHGlobal(ptr);
        }

        // Port configuration (can be overridden via environment variables)
        int p;
        ProxyPort = int.TryParse(Environment.GetEnvironmentVariable("BRIDGE_PROXY_PORT"), out p) ? p : 443;
        int h;
        HistPort = int.TryParse(Environment.GetEnvironmentVariable("BRIDGE_LOCAL_MOCK_PORT"), out h) ? h : 12010;

        this.Text = "DeepCharts Portable";
        this.Size = new Size(720, 540);
        this.MinimumSize = new Size(600, 400);
        this.StartPosition = FormStartPosition.CenterScreen;
        this.Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        this.FormClosing += MainForm_FormClosing;

        IsNewVersion = File.Exists(Path.Combine(BaseDir, "app", "Deepchart.exe"))
                    && !File.Exists(Path.Combine(BaseDir, "app", "Deepchart.Core.exe"));
        PythonExe = FindPython();
        LoadCreds();

        TableLayoutPanel tbl = new TableLayoutPanel();
        tbl.Dock = DockStyle.Fill;
        tbl.Padding = new Padding(10);
        tbl.ColumnCount = 1;
        tbl.RowCount = 4;
        tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Label header = new Label();
        header.Text = "DeepCharts Portable";
        header.Font = new Font("Segoe UI", 18, FontStyle.Bold);
        header.Dock = DockStyle.Top;
        header.Height = 40;
        header.TextAlign = ContentAlignment.MiddleLeft;
        tbl.Controls.Add(header);

        FlowLayoutPanel statusPanel = new FlowLayoutPanel();
        statusPanel.Dock = DockStyle.Fill;
        statusPanel.Height = 60;
        statusPanel.Padding = new Padding(0, 5, 0, 5);
        statusPanel.AutoSize = true;

        LblProxy = MakeStatus("Proxy");
        LblHistSrv = MakeStatus("HistSrv");
        LblApp = MakeStatus(IsNewVersion ? "App" : "Core");
        LblCQG = MakeStatus("CQG");

        statusPanel.Controls.Add(LblProxy);
        statusPanel.Controls.Add(LblHistSrv);
        statusPanel.Controls.Add(LblApp);
        statusPanel.Controls.Add(LblCQG);
        tbl.Controls.Add(statusPanel);

        TxtLog = new TextBox();
        TxtLog.Dock = DockStyle.Fill;
        TxtLog.Multiline = true;
        TxtLog.ReadOnly = true;
        TxtLog.ScrollBars = ScrollBars.Vertical;
        TxtLog.Font = new Font("Consolas", 9);
        TxtLog.BackColor = Color.Black;
        TxtLog.ForeColor = Color.Lime;
        tbl.Controls.Add(TxtLog);

        FlowLayoutPanel btnPanel = new FlowLayoutPanel();
        btnPanel.Dock = DockStyle.Fill;
        btnPanel.Height = 40;
        btnPanel.AutoSize = true;
        btnPanel.FlowDirection = FlowDirection.RightToLeft;

        BtnCred = new Button();
        BtnCred.Text = "Credentials";
        BtnCred.Width = 100;
        BtnCred.Height = 32;
        BtnCred.Click += BtnCred_Click;

        BtnStop = new Button();
        BtnStop.Text = "Stop All";
        BtnStop.Width = 100;
        BtnStop.Height = 32;
        BtnStop.Enabled = false;
        BtnStop.Click += BtnStop_Click;

        BtnStart = new Button();
        BtnStart.Text = "Start All";
        BtnStart.Width = 100;
        BtnStart.Height = 32;
        BtnStart.Click += BtnStart_Click;

        btnPanel.Controls.Add(BtnStart);
        btnPanel.Controls.Add(BtnStop);
        btnPanel.Controls.Add(BtnCred);
        tbl.Controls.Add(btnPanel);

        this.Controls.Add(tbl);

        TrayIcon = new NotifyIcon();
        TrayIcon.Icon = this.Icon;
        TrayIcon.Text = "DeepCharts Portable";
        TrayIcon.Visible = true;
        TrayIcon.DoubleClick += (s, e) => {
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.BringToFront();
        };
        TrayIcon.ContextMenuStrip = new ContextMenuStrip();
        TrayIcon.ContextMenuStrip.Items.Add("Show", null, (s, e) => {
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.BringToFront();
        });
        TrayIcon.ContextMenuStrip.Items.Add("Exit", null, (s, e) => {
            TrayIcon.Visible = false;
            Running = false;
            StopAll();
            Application.Exit();
        });

        Log("DeepCharts Portable v1.3");
        Log("Base: " + BaseDir);
        Log("Data: " + DataDir);
        Log("Version: " + (IsNewVersion ? "v15.6.7 (new)" : "legacy"));
        Log("Python: " + (PythonExe ?? "NOT FOUND"));

        HealthTimer = new System.Windows.Forms.Timer();
        HealthTimer.Interval = 3000;
        HealthTimer.Tick += HealthTimer_Tick;
        HealthTimer.Start();

        LogTimer = new System.Windows.Forms.Timer();
        LogTimer.Interval = 2000;
        LogTimer.Tick += LogTimer_Tick;
        LogTimer.Start();

        Thread startup = new Thread(AutoStart);
        startup.IsBackground = true;
        startup.Start();
    }

    void MainForm_FormClosing(object sender, FormClosingEventArgs e)
    {
        // Let Application.Exit() from the tray Exit menu proceed
        if (e.CloseReason == CloseReason.ApplicationExitCall)
        {
            TrayIcon.Visible = false;
            return;
        }
        // Otherwise minimize to tray instead of closing
        e.Cancel = true;
        this.WindowState = FormWindowState.Minimized;
        this.Hide();
        TrayIcon.ShowBalloonTip(1000, "DeepCharts Portable", "Running in background. Double-click tray icon to restore.", ToolTipIcon.Info);
    }

    Label MakeStatus(string name)
    {
        Label lbl = new Label();
        lbl.Text = "  " + name + "  ";
        lbl.Width = 110;
        lbl.Height = 28;
        lbl.TextAlign = ContentAlignment.MiddleCenter;
        lbl.BorderStyle = BorderStyle.FixedSingle;
        lbl.BackColor = Color.Gray;
        lbl.ForeColor = Color.White;
        lbl.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        lbl.Margin = new Padding(4);
        return lbl;
    }

    void SetStatus(Label lbl, bool ok)
    {
        lbl.BackColor = ok ? Color.Green : Color.Red;
    }

    string FindPython()
    {
        string cfgPath = Path.Combine(BaseDir, ".python_path");
        if (File.Exists(cfgPath))
        {
            string saved = File.ReadAllText(cfgPath).Trim();
            if (saved.Length > 0 && File.Exists(saved))
                return saved;
        }
        string[] cmds = new string[] { "python", "python3" };
        foreach (string cmd in cmds)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("where", cmd);
                psi.RedirectStandardOutput = true;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process p = Process.Start(psi);
                string output = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                if (p.ExitCode == 0 && output.Length > 0)
                {
                    string path = output.Split('\n')[0].Trim();
                    if (File.Exists(path) && !path.Contains("WindowsApps"))
                        return path;
                }
            }
            catch { }
        }
        return null;
    }

    void LoadCreds()
    {
        string credFile = Path.Combine(DataDir, "creds.dat");
        if (!File.Exists(credFile)) return;
        try
        {
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(credFile), null, DataProtectionScope.CurrentUser);
            string text = Encoding.UTF8.GetString(data);
            string[] parts = text.Split('\0');
            SavedUser = parts.Length > 0 ? parts[0] : "";
            SavedPass = parts.Length > 1 ? parts[1] : "";
        }
        catch
        {
            SavedUser = "";
            SavedPass = "";
        }
    }

    void SaveCreds(string user, string pass)
    {
        try
        {
            byte[] data = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(user + "\0" + pass),
                null,
                DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Path.Combine(DataDir, "creds.dat"), data);
            SavedUser = user;
            SavedPass = pass;
            Log("Credentials saved for: " + user);
        }
        catch (Exception ex)
        {
            Log("Failed to save credentials: " + ex.Message);
        }
    }

    void ShowCredDialog()
    {
        Form f = new Form();
        f.Text = "CQG Credentials";
        f.Size = new Size(360, 200);
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;
        f.MinimizeBox = false;
        f.StartPosition = FormStartPosition.CenterParent;

        TextBox tbUser = new TextBox();
        tbUser.Text = SavedUser;
        tbUser.Location = new Point(120, 20);
        tbUser.Width = 200;

        TextBox tbPass = new TextBox();
        tbPass.Text = SavedPass;
        tbPass.Location = new Point(120, 50);
        tbPass.Width = 200;
        tbPass.UseSystemPasswordChar = true;

        Button btnSave = new Button();
        btnSave.Text = "Save";
        btnSave.Location = new Point(120, 90);
        btnSave.Width = 90;

        Button btnSkip = new Button();
        btnSkip.Text = "Skip";
        btnSkip.Location = new Point(220, 90);
        btnSkip.Width = 90;
        btnSkip.DialogResult = DialogResult.Cancel;

        f.Controls.Add(new Label { Text = "Username:", Location = new Point(20, 23) });
        f.Controls.Add(tbUser);
        f.Controls.Add(new Label { Text = "Password:", Location = new Point(20, 53) });
        f.Controls.Add(tbPass);
        f.Controls.Add(btnSave);
        f.Controls.Add(btnSkip);

        btnSave.Click += (sender, e) =>
        {
            SaveCreds(tbUser.Text.Trim(), tbPass.Text);
            f.Close();
        };

        f.ShowDialog(this);
    }

    void BtnCred_Click(object sender, EventArgs e)
    {
        ShowCredDialog();
    }

    void BtnStart_Click(object sender, EventArgs e)
    {
        Thread startThread = new Thread(StartAll);
        startThread.IsBackground = true;
        startThread.Start();
    }

    void BtnStop_Click(object sender, EventArgs e)
    {
        Thread stopThread = new Thread(StopAll);
        stopThread.IsBackground = true;
        stopThread.Start();
    }

    void AutoStart()
    {
        Thread.Sleep(500);
        if (!string.IsNullOrEmpty(SavedUser))
            Log("Credentials saved for: " + SavedUser);
        KillOld();
        Thread.Sleep(2000);
        StartAll();
    }

    void KillOld()
    {
        string[] names = new string[] {
            "VolumetricaBridge", "BridgeWrapper", "Deepchart.Core", "Deepchart",
            "DeepChartsProxy", "DeepChartsHistServer"
        };
        foreach (string name in names)
        {
            foreach (Process proc in Process.GetProcessesByName(name))
            {
                if (proc.Id == LauncherPid) continue;
                try { proc.Kill(); Log("Killed stale " + name + " PID " + proc.Id); }
                catch { }
            }
        }
        KillPort(12010);
        KillPort(443);
        Thread.Sleep(2000);
    }

    void KillPort(int port)
    {
        try
        {
            var psi = new ProcessStartInfo("netstat", "-ano")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                string portStr = ":" + port;
                foreach (string line in output.Split('\n'))
                {
                    string t = line.Trim();
                    if (!t.Contains("LISTENING") && !t.Contains("TIME_WAIT") && !t.Contains("ESTABLISHED")) continue;
                    if (!t.Contains(portStr)) continue;
                    string[] parts = t.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 5)
                    {
                        int pid;
                        if (int.TryParse(parts[parts.Length - 1], out pid))
                        {
                            if (pid == LauncherPid) continue;
                            try { Process.GetProcessById(pid).Kill(); Log("Killed PID " + pid + " holding port " + port); }
                            catch { Log("Failed to kill PID " + pid + " on port " + port); }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log("KillPort(" + port + ") error: " + ex.Message);
        }
    }

    void SetEnv()
    {
        if (!string.IsNullOrEmpty(SavedUser))
        {
            string credFile = Path.Combine(BaseDir, ".creds_" + LauncherPid);
            try
            {
                // Write credentials to a file with default (user-only) permissions
                // instead of process env vars which are visible to all processes via WMI.
                File.WriteAllLines(credFile, new[] { SavedUser, SavedPass });
                Environment.SetEnvironmentVariable("CQG_CRED_FILE", credFile, EnvironmentVariableTarget.Process);
                CredFilePath = credFile;
                Log("CQG cred file created: " + credFile);
            }
            catch (Exception ex)
            {
                Log("ERROR writing cred file: " + ex.Message);
            }
        }
    }

    void StartAll()
    {
        lock (_stateLock) { if (Running) return; }

        string histBundle = Path.Combine(BaseDir, "proxy", "DeepChartsHistServer", "DeepChartsHistServer.exe");
        string proxyBundle = Path.Combine(BaseDir, "proxy", "DeepChartsProxy", "DeepChartsProxy.exe");
        string proxyDir = Path.Combine(BaseDir, "proxy", "mitm");
        string histScript = Path.Combine(proxyDir, "vol_hist_server.py");
        string bridgeProxy = Path.Combine(proxyDir, "bridge_mitm_proxy.py");

        bool useBundles = File.Exists(histBundle) && File.Exists(proxyBundle);
        bool useScripts = !useBundles && File.Exists(histScript) && File.Exists(bridgeProxy);

        if (!useBundles && !useScripts)
        {
            Log("ERROR: No proxy found (bundles or scripts)");
            return;
        }

        try
        {
            SetEnv();

            if (useBundles)
            {
                Log("[START] HistServer bundle: " + histBundle);
                HistProc = StartHidden(histBundle, "", Path.GetDirectoryName(histBundle));
                Log("[START] HistServer PID: " + HistProc.Id);
                Thread.Sleep(3000);

                if (HistProc.HasExited)
                {
                    Log("ERROR: HistServer exited immediately (exit=" + HistProc.ExitCode + ") — check logs");
                    string logDir = FindLogDir();
                    if (logDir != null)
                    {
                        string hlog = Path.Combine(logDir, "vol_hist_" + DateTime.Now.ToString("yyyyMMdd") + "*.log");
                        string[] hfiles = Directory.GetFiles(logDir, "vol_hist_" + DateTime.Now.ToString("yyyyMMdd") + "*.log");
                        if (hfiles.Length > 0)
                        {
                            string tail = ReadTail(hfiles[hfiles.Length - 1], 2000);
                            Log("[HIST LOG TAIL] " + tail);
                        }
                    }
                    return;
                }
                Log("[START] HistServer OK — port " + HistPort + " listening: " + IsPortOpen(HistPort));

                Log("[START] Proxy bundle: " + proxyBundle);
                ProxyProc = StartHidden(proxyBundle, "", Path.GetDirectoryName(proxyBundle));
                Log("[START] Proxy PID: " + ProxyProc.Id);
                Thread.Sleep(3000);

                if (ProxyProc.HasExited)
                {
                    Log("ERROR: Proxy exited immediately (exit=" + ProxyProc.ExitCode + ") — check logs");
                    string logDir = FindLogDir();
                    if (logDir != null)
                    {
                        string[] pfiles = Directory.GetFiles(logDir, "bridge_mitm_" + DateTime.Now.ToString("yyyyMMdd") + "*.log");
                        if (pfiles.Length > 0)
                        {
                            string tail = ReadTail(pfiles[pfiles.Length - 1], 2000);
                            Log("[PROXY LOG TAIL] " + tail);
                        }
                    }
                    return;
                }
                Log("[START] Proxy OK — port " + ProxyPort + " listening: " + IsPortOpen(ProxyPort));
            }
            else
            {
                Log("[START] Python scripts mode");
                HistProc = StartHidden(PythonExe, "\"" + histScript + "\"", proxyDir);
                Log("[START] vol_hist PID: " + HistProc.Id);
                Thread.Sleep(2000);
                ProxyProc = StartHidden(PythonExe, "\"" + bridgeProxy + "\"", proxyDir);
                Log("[START] proxy PID: " + ProxyProc.Id);
            }

            if (!WaitForPorts(30))
            {
                Log("ERROR: Ports 443/12010 not ready after 30s — aborting");
                StopAll();
                return;
            }
            Log("[START] All ports ready");

            string appDir = Path.Combine(BaseDir, "app");
            string newApp = Path.Combine(appDir, "Deepchart.exe");
            string oldApp = Path.Combine(BaseDir, "app", "Deepchart.Core.exe");
            string bridgeExe = Path.Combine(appDir, "bridge", "VolumetricaBridge.exe");
            string wrapperExe = Path.Combine(appDir, "BridgeWrapper.exe");

if (File.Exists(newApp))
            {
                Log("[START] v15.6.7 mode - launching " + newApp);
                Log("[START] Working dir: " + appDir);
                LaunchApp(newApp, appDir);
            }
            else if (File.Exists(oldApp))
            {
                Log("[START] Legacy mode - starting bridge + Core");
                if (File.Exists(bridgeExe))
                {
                    string wd = Path.Combine(appDir, "bridge");
                    if (File.Exists(wrapperExe))
                    {
                        BridgeProc = StartHidden(wrapperExe, "--wait", wd);
                        Log("[START] Bridge wrapper PID: " + BridgeProc.Id);
                    }
                    else
                    {
                        BridgeProc = StartHidden(bridgeExe, "", wd);
                        Log("[START] Bridge PID: " + BridgeProc.Id);
                    }
                }
                Thread.Sleep(3000);
                Log("[START] Launching Core: " + oldApp);
                LaunchApp(oldApp, appDir);
            }
            else
            {
                Log("ERROR: No app found in " + appDir);
                StopAll();
                return;
            }

            lock (_stateLock) { Running = true; }
            this.BeginInvoke((MethodInvoker)delegate
            {
                BtnStart.Enabled = false;
                BtnStop.Enabled = true;
            });
            Log("=== All services started ===");
        }
        catch (Exception ex)
        {
            Log("FATAL START ERROR: " + ex.Message);
            Log(ex.StackTrace);
            StopAll();
        }
    }

    void LaunchApp(string exe, string workDir)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe);
            psi.WorkingDirectory = workDir;
            psi.UseShellExecute = true;
            AppProc = Process.Start(psi);
            Log("[APP] Launched PID: " + AppProc.Id + " — " + exe);

            if (IsNewVersion)
            {
                Thread.Sleep(5000);
                if (AppProc.HasExited)
                {
                    Log("[APP] Bootstrapper exited (exit=" + AppProc.ExitCode + ") — .NET 10 app running as child");
                    AppProc = null;
                    FindAndTrackAppChild(workDir);
                }
                else
                {
                    Log("[APP] Bootstrapper still alive after 5s (PID " + AppProc.Id + ")");
                }
            }
        }
        catch (Exception ex)
        {
            Log("[APP] Launch failed: " + ex.Message);
        }
    }

    void FindAndTrackAppChild(string appDir)
    {
        try
        {
            Process[] deepchartProcs = Process.GetProcessesByName("Deepchart");
            foreach (Process p in deepchartProcs)
            {
                if (p.Id == LauncherPid) continue;
                try
                {
                    string path = "";
                    try { path = p.MainModule.FileName; }
                    catch { path = "(access denied)"; }
                    Log("[APP] Found Deepchart process PID " + p.Id + " — " + path);

                    if (path.Contains("app") && !p.HasExited)
                    {
                        AppProc = p;
                        Log("[APP] Tracking child process PID " + p.Id);
                        return;
                    }
                }
                catch { }
            }

            Process[] allProcs = Process.GetProcesses();
            foreach (Process p in allProcs)
            {
                try
                {
                    string name = p.ProcessName;
                    if (name.Contains("Deepchart") || name.Contains("deepchart"))
                    {
                        if (p.Id == LauncherPid) continue;
                        try
                        {
                            string path = p.MainModule.FileName;
                            if (!p.HasExited)
                            {
                                Log("[APP] Found candidate PID " + p.Id + " (" + name + ") — " + path);
                                AppProc = p;
                                return;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            Log("[APP] No child process found — app may have a UI waiting (license/login)");
        }
        catch (Exception ex)
        {
            Log("[APP] FindAndTrackAppChild error: " + ex.Message);
        }
    }

    void StopAll()
    {
        Log("[STOP] Stopping all services...");

        // Snapshot process references atomically, then kill outside lock
        Process sp, sh, sb, sa;
        lock (_stateLock)
        {
            sp = ProxyProc; sh = HistProc; sb = BridgeProc; sa = AppProc;
        }
        if (sp != null && !sp.HasExited)
            try { sp.Kill(); sp.WaitForExit(3000); Log("[STOP] Proxy killed"); } catch { }
        if (sh != null && !sh.HasExited)
            try { sh.Kill(); sh.WaitForExit(3000); Log("[STOP] HistServer killed"); } catch { }
        if (sb != null && !sb.HasExited)
            try { sb.Kill(); sb.WaitForExit(3000); Log("[STOP] Bridge killed"); } catch { }

        string[] appNames = IsNewVersion
            ? new string[] { "Deepchart" }
            : new string[] { "Deepchart.Core", "VolumetricaBridge", "BridgeWrapper" };
        foreach (string name in appNames)
        {
            foreach (Process proc in Process.GetProcessesByName(name))
            {
                if (proc.Id == LauncherPid) continue;
                try
                {
                    Log("[STOP] Killing " + name + " PID " + proc.Id);
                    proc.Kill();
                    proc.WaitForExit(2000);
                }
                catch { }
            }
        }

        if (!string.IsNullOrEmpty(CredFilePath) && File.Exists(CredFilePath))
        {
            try { File.Delete(CredFilePath); Log("[STOP] Cred file removed"); }
            catch (Exception ex) { Log("[STOP] Failed to remove cred file: " + ex.Message); }
        }

        lock (_stateLock)
        {
            ProxyProc = null; HistProc = null;
            BridgeProc = null; AppProc = null;
            Running = false;
        }
        this.BeginInvoke((MethodInvoker)delegate
        {
            BtnStart.Enabled = true;
            BtnStop.Enabled = false;
        });
        Log("=== All services stopped ===");
    }

    bool IsProcessAlive(Process p)
    {
        if (p == null) return false;
        try { return !p.HasExited; }
        catch { return false; }
    }

    bool IsAppRunning()
    {
        bool live;
        lock (_stateLock) { live = IsProcessAlive(AppProc); }
        if (live)
            return true;

        try
        {
            string[] names = IsNewVersion
                ? new string[] { "Deepchart" }
                : new string[] { "Deepchart.Core" };
            foreach (string name in names)
            {
                foreach (Process proc in Process.GetProcessesByName(name))
                {
                    if (proc.Id == LauncherPid) continue;
                    if (!proc.HasExited)
                    {
                        lock (_stateLock) { AppProc = proc; }
                        Log("[HEALTH] Found running app PID " + proc.Id);
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    string ReadNewLogChunk(ref long offset)
    {
        try
        {
            string logDir = FindLogDir();
            if (logDir == null) return "";
            string[] files = Directory.GetFiles(logDir, "bridge_mitm_*.log");
            if (files.Length == 0) return "";
            string latest = files[0];
            foreach (string f in files)
                if (File.GetLastWriteTime(f) > File.GetLastWriteTime(latest)) latest = f;

            FileInfo info = new FileInfo(latest);
            if (LastLogPath != latest)
            {
                LastLogPath = latest;
                offset = 0;
                LastHealthOffset = 0;
            }
            if (offset >= info.Length) return "";

            using (FileStream fs = new FileStream(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(offset, SeekOrigin.Begin);
                int toRead = (int)Math.Min(65536, info.Length - offset);
                byte[] buf = new byte[toRead];
                int read = fs.Read(buf, 0, toRead);
                offset += read;
                return Encoding.UTF8.GetString(buf, 0, read);
            }
        }
        catch { return ""; }
    }

    void ReadHealthLog(out int connections, out bool cqgConnected)
    {
        connections = 0;
        cqgConnected = false;
        try
        {
            string chunk = ReadNewLogChunk(ref LastHealthOffset);
            if (string.IsNullOrEmpty(chunk)) return;
            foreach (string line in chunk.Split('\n'))
            {
                if (line.Contains("[+] Connected") || line.Contains("[C->S] WebSocket") || line.Contains("login_success"))
                    connections++;
                if (line.Contains("LOGON_RESULT: code=0"))
                    cqgConnected = true;
            }
        }
        catch { }
    }

    bool IsCoreConnectedToBridge()
    {
        try
        {
            if (AppProc == null) return false;
            int pid = AppProc.Id;
            var psi = new ProcessStartInfo("netstat", "-ano")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                string pidStr = pid.ToString();
                foreach (string line in output.Split('\n'))
                {
                    string t = line.Trim();
                    if (!t.Contains("ESTABLISHED")) continue;
                    if (!t.Contains(pidStr)) continue;
                    if (t.Contains(":1100") || t.Contains(":1101") || t.Contains(":1102") || t.Contains(":1103"))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    void HealthTimer_Tick(object sender, EventArgs e)
    {
        bool proxyOk, histOk, appOk, running;
        Process proxy;
        lock (_stateLock)
        {
            proxy = ProxyProc;
            proxyOk = IsProcessAlive(ProxyProc);
            histOk = IsProcessAlive(HistProc);
            appOk = IsAppRunning();
            running = Running;
        }
        bool portProxy = IsPortOpen(ProxyPort);
        bool portHist = IsPortOpen(HistPort);
        int connCount; bool cqgConnected;
        ReadHealthLog(out connCount, out cqgConnected);

        SetStatus(LblProxy, running && proxyOk && portProxy);
        SetStatus(LblHistSrv, running && histOk && portHist);
        SetStatus(LblApp, running && appOk);
        SetStatus(LblCQG, running && proxyOk && cqgConnected);

        if (!running) return;

        if (!proxyOk && proxy != null)
        {
            lock (_stateLock)
            {
                if (ProxyProc != null && !ProxyProc.HasExited)
                    return;
                Log("[!] Proxy crashed — restarting...");
                ProxyProc = null;
            }
            Thread restart = new Thread(RestartProxy);
            restart.IsBackground = true;
            restart.Start();
        }

        if (!histOk)
        {
            lock (_stateLock)
            {
                if (HistProc != null && !HistProc.HasExited)
                    return;
                Log("[!] HistServer crashed — restarting...");
                HistProc = null;
            }
            Thread restart = new Thread(RestartHist);
            restart.IsBackground = true;
            restart.Start();
        }

        // Detect zombie Core: process alive but disconnected from Bridge
        if (appOk)
        {
            bool connected = IsCoreConnectedToBridge();
            lock (_stateLock)
            {
                if (connected)
                {
                    CoreDisconnectedCount = 0;
                }
                else
                {
                    CoreDisconnectedCount++;
                    if (CoreDisconnectedCount >= 10)
                    {
                        Log("[!] Core disconnected from Bridge for 30s — restarting BridgeWrapper+Core...");
                        CoreDisconnectedCount = 0;
                        Thread restart = new Thread(RestartBridgeWrapper);
                        restart.IsBackground = true;
                        restart.Start();
                    }
                }
            }
        }
    }

    void RestartProxy()
    {
        try
        {
            Process p;
            string proxyBundle = Path.Combine(BaseDir, "proxy", "DeepChartsProxy", "DeepChartsProxy.exe");
            if (File.Exists(proxyBundle))
            {
                p = StartHidden(proxyBundle, "", Path.GetDirectoryName(proxyBundle));
                lock (_stateLock) { ProxyProc = p; }
                Log("[RESTART] Proxy PID: " + p.Id);
            }
            else if (PythonExe != null)
            {
                string proxyDir = Path.Combine(BaseDir, "proxy", "mitm");
                string bridgeProxy = Path.Combine(proxyDir, "bridge_mitm_proxy.py");
                if (File.Exists(bridgeProxy))
                {
                    p = StartHidden(PythonExe, "\"" + bridgeProxy + "\"", proxyDir);
                    lock (_stateLock) { ProxyProc = p; }
                    Log("[RESTART] Proxy (script) PID: " + p.Id);
                }
            }
        }
        catch (Exception ex)
        {
            Log("[RESTART] Proxy failed: " + ex.Message);
        }
    }

    void RestartHist()
    {
        try
        {
            Process p;
            string histBundle = Path.Combine(BaseDir, "proxy", "DeepChartsHistServer", "DeepChartsHistServer.exe");
            if (File.Exists(histBundle))
            {
                p = StartHidden(histBundle, "", Path.GetDirectoryName(histBundle));
                lock (_stateLock) { HistProc = p; }
                Log("[RESTART] HistServer PID: " + p.Id);
            }
            else if (PythonExe != null)
            {
                string proxyDir = Path.Combine(BaseDir, "proxy", "mitm");
                string histScript = Path.Combine(proxyDir, "vol_hist_server.py");
                if (File.Exists(histScript))
                {
                    p = StartHidden(PythonExe, "\"" + histScript + "\"", proxyDir);
                    lock (_stateLock) { HistProc = p; }
                    Log("[RESTART] HistServer (script) PID: " + p.Id);
                }
            }
        }
        catch (Exception ex)
        {
            Log("[RESTART] HistServer failed: " + ex.Message);
        }
    }

    void RestartBridgeWrapper()
    {
        try
        {
            // Snapshot process refs under lock, then kill outside lock
            Process oldBridge, oldApp;
            lock (_stateLock) { oldBridge = BridgeProc; oldApp = AppProc; }
            if (oldBridge != null && IsProcessAlive(oldBridge))
            {
                int pid = oldBridge.Id;
                oldBridge.Kill();
                oldBridge.WaitForExit(10000);
                Log("[RESTART] Killed BridgeWrapper (PID " + pid + ")");
            }
            if (oldApp != null && IsProcessAlive(oldApp))
            {
                int pid = oldApp.Id;
                oldApp.Kill();
                oldApp.WaitForExit(5000);
                Log("[RESTART] Killed Core (PID " + pid + ")");
            }
            lock (_stateLock) { BridgeProc = null; AppProc = null; }

            // Wait for ports to free
            Thread.Sleep(2000);

            // Start BridgeWrapper
            string bridgeExe = Path.Combine(BaseDir, IsNewVersion ? "app" : "bridge", "BridgeWrapper.exe");
            if (!File.Exists(bridgeExe))
                bridgeExe = Path.Combine(BaseDir, IsNewVersion ? "app" : "bridge", "VolumetricaBridge.exe");
            if (File.Exists(bridgeExe))
            {
                string bridgeArgs = "";
                string bridgeDir = Path.GetDirectoryName(bridgeExe);
                // BridgeWrapper takes the bridge exe as first arg
                string volBridge = Path.Combine(bridgeDir, "VolumetricaBridge.exe");
                string coreExe = Path.Combine(bridgeDir, IsNewVersion ? "Deepchart.exe" : "Deepchart.Core.exe");
                if (bridgeExe.EndsWith("BridgeWrapper.exe") && File.Exists(volBridge))
                    bridgeArgs = "\"" + volBridge + "\"";
                if (File.Exists(coreExe))
                    bridgeArgs += " \"" + coreExe + "\"";

                Process bp = StartHidden(bridgeExe, bridgeArgs, bridgeDir);
                lock (_stateLock) { BridgeProc = bp; }
                Log("[RESTART] BridgeWrapper PID: " + bp.Id);

                // Give BridgeWrapper time to start bridge and Core
                for (int i = 0; i < 30; i++)
                {
                    Thread.Sleep(1000);
                    if (IsAppRunning() && IsCoreConnectedToBridge())
                    {
                        Log("[RESTART] Core reconnected to Bridge successfully");
                        return;
                    }
                }
                if (!IsAppRunning())
                    Log("[RESTART] Core did not start within 30s");
                else if (!IsCoreConnectedToBridge())
                    Log("[RESTART] Core started but not connected to Bridge");
            }
            else
            {
                Log("[RESTART] BridgeWrapper not found at: " + bridgeExe);
            }
        }
        catch (Exception ex)
        {
            Log("[RESTART] BridgeWrapper failed: " + ex.Message);
        }
    }

    bool WaitForPorts(int maxSec)
    {
        for (int i = 0; i < maxSec; i++)
        {
            if (IsPortOpen(ProxyPort) && IsPortOpen(HistPort)) return true;
            Thread.Sleep(1000);
        }
        return false;
    }

    bool IsPortOpen(int port)
    {
        try
        {
            IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
            foreach (System.Net.IPEndPoint ep in props.GetActiveTcpListeners())
                if (ep.Port == port) return true;
        }
        catch { }
        return false;
    }

    Process StartHidden(string exe, string args, string wd)
    {
        ProcessStartInfo psi = new ProcessStartInfo(exe, args);
        psi.WorkingDirectory = wd;
        psi.CreateNoWindow = true;
        psi.UseShellExecute = false;
        psi.RedirectStandardError = true;
        psi.RedirectStandardOutput = true;
        Process p = Process.Start(psi);
        if (_jobHandle != IntPtr.Zero)
            AssignProcessToJobObject(_jobHandle, p.Handle);
        Thread errThread = new Thread(() => {
            try
            {
                using (StreamReader reader = p.StandardError)
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0)
                            AppendLog("[STDERR] " + trimmed);
                    }
                }
            }
            catch { }
        });
        errThread.IsBackground = true;
        errThread.Start();
        return p;
    }

    string FindLogDir()
    {
        string localLogs = Path.Combine(DataDir, "logs");
        if (Directory.Exists(localLogs)) return localLogs;
        string baseLogs = Path.Combine(BaseDir, "logs");
        if (Directory.Exists(baseLogs)) return baseLogs;
        return null;
    }

    string ReadTail(string path, int bytes)
    {
        try
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int len = (int)Math.Min(bytes, fs.Length);
                fs.Seek(-len, SeekOrigin.End);
                byte[] buf = new byte[len];
                int read = fs.Read(buf, 0, len);
                return Encoding.UTF8.GetString(buf, 0, read);
            }
        }
        catch (Exception ex) { return "(read error: " + ex.Message + ")"; }
    }

    void LogTimer_Tick(object sender, EventArgs e)
    {
        if (!Running) return;
        try
        {
            string logDir = FindLogDir();
            if (logDir == null) return;
            string[] files = Directory.GetFiles(logDir, "bridge_mitm_*.log");
            if (files.Length == 0) return;

            string latest = files[0];
            foreach (string f in files)
            {
                if (File.GetLastWriteTime(f) > File.GetLastWriteTime(latest)) latest = f;
            }

            FileInfo info = new FileInfo(latest);
            if (LastLogPath != latest)
            {
                LastLogPath = latest;
                LastLogOffset = Math.Max(0, info.Length - 50000);
            }

            if (LastLogOffset >= info.Length) return;

            using (FileStream fs = new FileStream(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(LastLogOffset, SeekOrigin.Begin);
                byte[] buf = new byte[Math.Min(4096, info.Length - LastLogOffset)];
                int read = fs.Read(buf, 0, buf.Length);
                if (read > 0)
                {
                    string text = Encoding.UTF8.GetString(buf, 0, read);
                    string[] lines = text.Split('\n');
                    foreach (string line in lines)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0)
                            AppendLog(trimmed);
                    }
                    LastLogOffset += read;
                }
            }
        }
        catch { }
    }

    void AppendLog(string msg)
    {
        if (TxtLog.InvokeRequired)
        {
            try { TxtLog.BeginInvoke((MethodInvoker)delegate { AppendLog(msg); }); }
            catch { }
            return;
        }
        TxtLog.AppendText(msg + Environment.NewLine);
        if (TxtLog.TextLength > 100000)
            TxtLog.Text = TxtLog.Text.Substring(TxtLog.TextLength - 60000);
        TxtLog.SelectionStart = TxtLog.TextLength;
        TxtLog.ScrollToCaret();
    }

    void Log(string msg)
    {
        AppendLog(DateTime.Now.ToString("HH:mm:ss") + " " + msg);
        try
        {
            string logFile = Path.Combine(DataDir, "launcher.log");
            using (StreamWriter sw = new StreamWriter(logFile, true))
                sw.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg);
        }
        catch { }
    }
}
