using System;
using System.Diagnostics;
using System.IO;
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

            _log = new Logger();
            _log.Info("=== DeepCharts Launcher v1.0 ===");
            _log.Info("BaseDir: " + baseDir);

            _processManager = new ProcessManager(_log);
            if (!_processManager.IsFirstInstance)
                return;

            _processManager.StartHeartbeat();
            _tray = new TrayIcon(_log);

            var (username, password) = CredentialHelper.Read();
            if (username == null)
            {
                _log.Info("[CRED] No stored credentials - showing first-run dialog");
                if (!ShowCredentialDialog())
                {
                    _log.Error("[CRED] No credentials provided - cannot continue");
                    TrayIcon.Notify("DeepCharts", "No CQG credentials configured. Exiting.");
                    Cleanup();
                    return;
                }
                (username, password) = CredentialHelper.Read();
            }

            _log.Info("[CRED] Using CQG user: " + username);

            Environment.SetEnvironmentVariable("CQG_USERNAME", username ?? "", EnvironmentVariableTarget.Process);
            Environment.SetEnvironmentVariable("CQG_PASSWORD", password ?? "", EnvironmentVariableTarget.Process);

            // Installer-guaranteed layout: proxy alongside app/ at same level as launcher
            string proxyExe = Path.Combine(baseDir, "proxy", "DeepChartsProxy", "DeepChartsProxy.exe");
            if (!File.Exists(proxyExe))
            {
                _log.Warn("[PROXY] Not found at install path, trying dev layout: " + proxyExe);
                proxyExe = FindProxyDevFallback(baseDir);
            }

            if (proxyExe != null)
                _processManager.StartChild(proxyExe, workingDir: baseDir);
            else
                _log.Error("[PROXY] DeepChartsProxy.exe not found — proxy will not start");

            string bridgeExe = Path.Combine(baseDir, "app", "bridge", "VolumetricaBridge.exe");
            if (!File.Exists(bridgeExe))
            {
                _log.Warn("[BRIDGE] Not found at install path, trying dev layout: " + bridgeExe);
                bridgeExe = FindAppDevFallback(baseDir, Path.Combine("app", "bridge", "VolumetricaBridge.exe"));
            }
            if (bridgeExe != null)
                _processManager.StartChild(bridgeExe, workingDir: Path.GetDirectoryName(bridgeExe));
            else
                _log.Error("[BRIDGE] VolumetricaBridge.exe not found — bridge will not start");

            string coreExe = Path.Combine(baseDir, "app", "Deepchart.Core.exe");
            if (!File.Exists(coreExe))
            {
                _log.Warn("[CORE] Not found at install path, trying dev layout: " + coreExe);
                coreExe = FindAppDevFallback(baseDir, Path.Combine("app", "Deepchart.Core.exe"));
            }
            if (coreExe != null)
                _processManager.StartChild(coreExe, workingDir: Path.GetDirectoryName(coreExe));
            else
                _log.Error("[CORE] Deepchart.Core.exe not found — Core will not start");

            _log.Info("[LAUNCHER] All processes started. Running tray icon...");
            Application.Run();

            Cleanup();
        }

        private static string FindProxyDevFallback(string baseDir)
        {
            string dir = baseDir;
            for (int i = 0; i < 10; i++)
            {
                string candidate = Path.Combine(dir, "src", "proxy", "dist", "DeepChartsProxy", "DeepChartsProxy.exe");
                if (File.Exists(candidate))
                {
                    _log.Warn("[PROXY] Using dev fallback path: " + candidate);
                    return candidate;
                }
                dir = Path.GetDirectoryName(dir);
                if (dir == null) break;
            }
            return null;
        }

        private static string FindAppDevFallback(string baseDir, string relativePath)
        {
            string dir = baseDir;
            for (int i = 0; i < 10; i++)
            {
                string candidate = Path.Combine(dir, relativePath);
                if (File.Exists(candidate))
                {
                    _log.Warn("[APP] Using dev fallback path: " + candidate);
                    return candidate;
                }
                dir = Path.GetDirectoryName(dir);
                if (dir == null) break;
            }
            return null;
        }

        private static bool ShowCredentialDialog()
        {
            var form = new Form
            {
                Text = "DeepCharts - CQG Login",
                Width = 400,
                Height = 220,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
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
                CredentialHelper.Store(u, p);
                form.DialogResult = DialogResult.OK;
                form.Close();
            };

            form.Controls.AddRange(new Control[] { lblUser, txtUser, lblPass, txtPass, btnSave, btnCancel, lblNote });
            form.CancelButton = btnCancel;
            form.ShowInTaskbar = true;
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
