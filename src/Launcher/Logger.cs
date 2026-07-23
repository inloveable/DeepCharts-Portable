using System;
using System.IO;
using System.Text;

namespace DeepChartsLauncher
{
    public class Logger : IDisposable
    {
        private static readonly long MaxFileSize = 5 * 1024 * 1024;
        private readonly string _logDir;
        private readonly string _logFile;
        private readonly object _lock = new object();
        private StreamWriter _writer;
        private bool _disposed;

        public string LogPath
        {
            get { return _logFile; }
        }

        public Logger()
        {
            _logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeepCharts", "logs");
            Directory.CreateDirectory(_logDir);
            _logFile = Path.Combine(_logDir, "deepcharts.log");
            _writer = new StreamWriter(_logFile, append: true, encoding: Encoding.UTF8);
            _writer.AutoFlush = true;
        }

        public void Debug(string message)
        {
            Write("DEBUG", message);
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message)
        {
            Write("ERROR", message);
        }

        private void Write(string level, string message)
        {
            lock (_lock)
            {
                if (_disposed) return;
                RotateIfNeeded();
                string line = string.Format("{0:HH:mm:ss.fff} [{1}] {2}",
                    DateTime.Now, level, message);
                _writer.WriteLine(line);
                Console.WriteLine(line);
            }
        }

        private void RotateIfNeeded()
        {
            if (!File.Exists(_logFile)) return;
            FileInfo fi = new FileInfo(_logFile);
            if (fi.Length < MaxFileSize) return;

            _writer.Close();
            _writer.Dispose();

            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string archive = Path.Combine(_logDir,
                string.Format("deepcharts_{0}.log", timestamp));
            File.Move(_logFile, archive);

            _writer = new StreamWriter(_logFile, append: false, encoding: Encoding.UTF8);
            _writer.AutoFlush = true;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_writer != null)
                {
                    _writer.Close();
                    _writer.Dispose();
                    _writer = null;
                }
            }
        }
    }
}
