using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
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
    string BaseDir;
    string PythonExe;
    Process ProxyProc;
    Process HistProc;
    Process BridgeProc;
    Process CoreProc;
    System.Windows.Forms.Timer HealthTimer;
    System.Windows.Forms.Timer LogTimer;
    TextBox TxtLog;
    Label LblProxy;
    Label LblBridge;
    Label LblCore;
    Label LblCQG;
    Button BtnStart;
    Button BtnStop;
    Button BtnCred;
    bool Running;
    string SavedUser;
    string SavedPass;
    int ProxyPid;
    int HistPid;
    string LastLogPath;
    long LastLogOffset;
    public MainForm()
    {
        BaseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        this.Text = "DeepCharts Portable";
        this.Size = new Size(720, 540);
        this.MinimumSize = new Size(600, 400);
        this.StartPosition = FormStartPosition.CenterScreen;
        this.Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        this.FormClosing += MainForm_FormClosing;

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
        LblBridge = MakeStatus("Bridge");
        LblCore = MakeStatus("Core");
        LblCQG = MakeStatus("CQG");

        statusPanel.Controls.Add(LblProxy);
        statusPanel.Controls.Add(LblBridge);
        statusPanel.Controls.Add(LblCore);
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
        Log("DeepCharts Portable v1.0");
        Log("Base: " + BaseDir);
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
        if (Running)
        {
            e.Cancel = true;
            this.Hide();
        }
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
        string localPy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Python");
        if (Directory.Exists(localPy))
        {
            foreach (string d in Directory.GetDirectories(localPy, "Python3*"))
            {
                string exe = Path.Combine(d, "python.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        return null;
    }

    void LoadCreds()
    {
        string credFile = Path.Combine(BaseDir, "creds.dat");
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
            File.WriteAllBytes(Path.Combine(BaseDir, "creds.dat"), data);
            SavedUser = user;
            SavedPass = pass;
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

        string capturedUser = tbUser.Text;
        string capturedPass = tbPass.Text;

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
        if (PythonExe == null)
        {
            Log("ERROR: Python 3 not found. Run scripts\\install.ps1 as Admin first.");
            return;
        }
        if (!string.IsNullOrEmpty(SavedUser))
            Log("Credentials saved for: " + SavedUser);
        KillOld();
        Thread.Sleep(2000);
        StartAll();
    }

    void KillOld()
    {
        foreach (Process proc in Process.GetProcessesByName("python"))
        {
            try { proc.Kill(); Log("Killed old python PID " + proc.Id); }
            catch { }
        }
        string[] names = new string[] { "VolumetricaBridge", "BridgeWrapper", "Deepchart.Core" };
        foreach (string name in names)
        {
            foreach (Process proc in Process.GetProcessesByName(name))
            {
                try { proc.Kill(); Log("Killed old " + name + " PID " + proc.Id); }
                catch { }
            }
        }
        Thread.Sleep(2000);
    }

    void SetEnv()
    {
        if (!string.IsNullOrEmpty(SavedUser))
        {
            Environment.SetEnvironmentVariable("CQG_USERNAME", SavedUser, EnvironmentVariableTarget.Process);
            Environment.SetEnvironmentVariable("CQG_PASSWORD", SavedPass, EnvironmentVariableTarget.Process);
            Log("CQG_USERNAME set (len=" + SavedUser.Length + ")");
        }
    }

    void StartAll()
    {
        if (Running) return;
        string proxyDir = Path.Combine(BaseDir, "proxy", "mitm");
        string histScript = Path.Combine(proxyDir, "vol_hist_server.py");
        string bridgeProxy = Path.Combine(proxyDir, "bridge_mitm_proxy.py");

        if (!File.Exists(histScript) || !File.Exists(bridgeProxy))
        {
            Log("Proxy scripts not found at " + proxyDir);
            return;
        }

        try
        {
            SetEnv();
            HistProc = StartHidden(PythonExe, "\"" + histScript + "\"", proxyDir);
            HistPid = HistProc.Id;
            Log("vol_hist_server started, PID: " + HistPid);
            Thread.Sleep(2000);

            ProxyProc = StartHidden(PythonExe, "\"" + bridgeProxy + "\"", proxyDir);
            ProxyPid = ProxyProc.Id;
            Log("bridge_mitm_proxy started, PID: " + ProxyPid);

            if (!WaitForPorts(30))
            {
                Log("Ports 443/12010 not ready after 30s!");
                StopAll();
                return;
            }
            Log("Proxies ready (443, 12010)");

            string bridgeExe = Path.Combine(BaseDir, "app", "bridge", "VolumetricaBridge.exe");
            string wrapperExe = Path.Combine(BaseDir, "app", "BridgeWrapper.exe");
            if (File.Exists(bridgeExe))
            {
                if (File.Exists(wrapperExe))
                {
                    BridgeProc = StartHidden(wrapperExe, "--wait", Path.Combine(BaseDir, "app", "bridge"));
                    Log("Bridge started via wrapper, PID: " + BridgeProc.Id);
                }
                else
                {
                    BridgeProc = StartHidden(bridgeExe, "", Path.Combine(BaseDir, "app", "bridge"));
                    Log("Bridge started directly, PID: " + BridgeProc.Id);
                }
            }
            Thread.Sleep(3000);

            string coreExe = Path.Combine(BaseDir, "app", "Deepchart.Core.exe");
            if (File.Exists(coreExe))
            {
                ProcessStartInfo corePsi = new ProcessStartInfo(coreExe);
                corePsi.WorkingDirectory = Path.GetDirectoryName(coreExe);
                corePsi.UseShellExecute = true;
                CoreProc = Process.Start(corePsi);
                Log("Core started, PID: " + CoreProc.Id);
            }

            Running = true;
            this.BeginInvoke((MethodInvoker)delegate
            {
                BtnStart.Enabled = false;
                BtnStop.Enabled = true;
            });
            Log("=== DeepCharts running ===");
        }
        catch (Exception ex)
        {
            Log("Start error: " + ex.Message);
            StopAll();
        }
    }

    void StopAll()
    {
        Process[] procs = new Process[] { CoreProc, BridgeProc, ProxyProc, HistProc };
        foreach (Process p in procs)
        {
            if (p != null && !p.HasExited)
            {
                try { p.Kill(); p.WaitForExit(3000); }
                catch { }
            }
        }
        CoreProc = null; BridgeProc = null; ProxyProc = null; HistProc = null;
        Running = false;
        this.BeginInvoke((MethodInvoker)delegate
        {
            BtnStart.Enabled = true;
            BtnStop.Enabled = false;
        });
        Log("=== Stopped ===");
    }

    void HealthTimer_Tick(object sender, EventArgs e)
    {
        bool proxyOk = ProxyProc != null && !ProxyProc.HasExited;
        bool bridgeOk = BridgeProc != null && !BridgeProc.HasExited;
        bool coreOk = CoreProc != null && !CoreProc.HasExited;
        SetStatus(LblProxy, proxyOk);
        SetStatus(LblBridge, bridgeOk);
        SetStatus(LblCore, coreOk);
        SetStatus(LblCQG, Running && proxyOk);

        if (Running)
        {
            if (!proxyOk && ProxyProc != null)
            {
                Log("[!] Proxy crashed — restarting...");
                ProxyProc = null;
                Thread restart = new Thread(RestartProxy);
                restart.IsBackground = true;
                restart.Start();
            }
            if (!bridgeOk && BridgeProc != null)
            {
                Log("[!] Bridge crashed — restarting...");
                BridgeProc = null;
                Thread restart = new Thread(RestartBridge);
                restart.IsBackground = true;
                restart.Start();
            }
        }
    }

    void RestartProxy()
    {
        try
        {
            string proxyDir = Path.Combine(BaseDir, "proxy", "mitm");
            string bridgeProxy = Path.Combine(proxyDir, "bridge_mitm_proxy.py");
            ProxyProc = StartHidden(PythonExe, "\"" + bridgeProxy + "\"", proxyDir);
            ProxyPid = ProxyProc.Id;
            Log("Proxy restarted, PID: " + ProxyPid);
        }
        catch (Exception ex)
        {
            Log("Proxy restart failed: " + ex.Message);
        }
    }

    void RestartBridge()
    {
        try
        {
            string bridgeExe = Path.Combine(BaseDir, "app", "bridge", "VolumetricaBridge.exe");
            if (File.Exists(bridgeExe))
            {
                BridgeProc = StartHidden(bridgeExe, "", Path.Combine(BaseDir, "app", "bridge"));
                Log("Bridge restarted, PID: " + BridgeProc.Id);
            }
        }
        catch (Exception ex)
        {
            Log("Bridge restart failed: " + ex.Message);
        }
    }

    bool WaitForPorts(int maxSec)
    {
        for (int i = 0; i < maxSec; i++)
        {
            if (IsPortOpen(443) && IsPortOpen(12010)) return true;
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
        return Process.Start(psi);
    }

    void LogTimer_Tick(object sender, EventArgs e)
    {
        if (!Running) return;
        try
        {
            string logDir = Path.Combine(BaseDir, "logs");
            if (!Directory.Exists(logDir)) return;
            string[] files = Directory.GetFiles(logDir, "bridge_mitm_*.log");
            if (files.Length == 0) return;

            string latest = files[0];
            foreach (string f in files)
            {
                FileInfo fi = new FileInfo(f);
                FileInfo li = new FileInfo(latest);
                if (fi.LastWriteTime > li.LastWriteTime) latest = f;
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
            TxtLog.BeginInvoke((MethodInvoker)delegate { AppendLog(msg); });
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
    }
}
