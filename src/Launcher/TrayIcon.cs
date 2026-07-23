using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Forms;

namespace DeepChartsLauncher
{
    internal class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;
        private readonly Logger _log;
        private static TrayIcon _instance;
        private const string CurrentVersion = "1.0.0";

        public TrayIcon(Logger log)
        {
            _instance = this;
            _log = log;

            _menu = new ContextMenuStrip();
            _menu.Items.Add("Open Logs Folder", null, (s, e) => OpenLogs());
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Check for Updates", null, (s, e) => CheckForUpdates());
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

            // Background update check on startup
            System.Threading.ThreadPool.QueueUserWorkItem(_ => CheckForUpdatesSilent());
        }

        public static void Notify(string title, string text)
        {
            if (_instance != null)
                _instance._icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
        }

        private void OpenLogs()
        {
            string dir = Path.GetDirectoryName(_log.LogPath);
            if (dir != null) Process.Start("explorer.exe", dir);
        }

        private void CheckForUpdates()
        {
            try
            {
                Process.Start("https://github.com/sires11017/DeepCharts-Portable/releases");
            }
            catch { }
        }

        private void CheckForUpdatesSilent()
        {
            try
            {
                string url = "https://api.github.com/repos/sires11017/DeepCharts-Portable/releases/latest";
                using var client = new HttpClient();
                client.DefaultRequestHeaders.UserAgent.ParseAdd("DeepChartsLauncher/" + CurrentVersion);
                client.Timeout = TimeSpan.FromSeconds(10);

                string json = client.GetStringAsync(url).Result;

                using var doc = JsonDocument.Parse(json);
                string latest = doc.RootElement.GetProperty("tag_name").GetString();

                if (!string.IsNullOrEmpty(latest) && IsNewer(latest))
                {
                    _log.Info("[UPDATE] New version available: " + latest);
                    Notify("Update Available", "DeepCharts " + latest + " is ready.\nClick tray menu -> Check for Updates.");
                }
            }
            catch (Exception ex)
            {
                _log.Debug("[UPDATE] Check failed: " + ex.Message);
            }
        }

        private static bool IsNewer(string tag)
        {
            string v = tag.TrimStart('v');
            return string.Compare(v, CurrentVersion, StringComparison.OrdinalIgnoreCase) > 0;
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }
    }
}
