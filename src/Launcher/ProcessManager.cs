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
        private readonly Logger _log;
        private readonly List<Process> _children = new List<Process>();
        private readonly string _heartbeatPath;
        private Timer _heartbeatTimer;
        private bool _disposed;

        public bool IsFirstInstance { get; private set; }

        public ProcessManager(Logger log)
        {
            _log = log;

            // 1. Single-instance mutex
            _mutexHandle = NativeMethods.CreateMutex(IntPtr.Zero, true, NativeMethods.MUTEX_NAME);
            int err = Marshal.GetLastWin32Error();
            IsFirstInstance = err == 0;
            if (!IsFirstInstance)
            {
                _log.Info("[MUTEX] Another instance already running. Exiting.");
                return;
            }
            _log.Info("[MUTEX] First instance acquired.");

            // 2. Job Object with KILL_ON_JOB_CLOSE
            _jobHandle = NativeMethods.CreateJobObject(IntPtr.Zero, NativeMethods.JOB_NAME);
            if (_jobHandle == IntPtr.Zero)
            {
                _log.Error("[JOB] Failed to create Job Object: " + Marshal.GetLastWin32Error());
                return;
            }

            var extInfo = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            extInfo.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int size = Marshal.SizeOf(typeof(NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(extInfo, ptr, false);
            bool ok = NativeMethods.SetInformationJobObject(
                _jobHandle,
                NativeMethods.JobObjectInfoClass.ExtendedLimitInformation,
                ptr, (uint)size);
            Marshal.FreeHGlobal(ptr);

            if (!ok)
                _log.Error("[JOB] Failed to set kill-on-close: " + Marshal.GetLastWin32Error());
            else
                _log.Info("[JOB] Job Object created with KILL_ON_JOB_CLOSE");

            // 3. Heartbeat — check for stale previous session
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string dbDir = Path.Combine(appData, "DeepCharts");
            Directory.CreateDirectory(dbDir);
            _heartbeatPath = Path.Combine(dbDir, "heartbeat.txt");

            if (File.Exists(_heartbeatPath))
            {
                string prev = File.ReadAllText(_heartbeatPath).Trim();
                if (prev.Length > 0)
                {
                    long ts;
                    if (long.TryParse(prev, out ts))
                    {
                        DateTime prevTime = DateTime.FromFileTime(ts);
                        if ((DateTime.UtcNow - prevTime).TotalSeconds > 90)
                            _log.Warn("[HEARTBEAT] Previous session heartbeat stale \u2014 may have hung.");
                    }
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
            if (!File.Exists(exePath))
            {
                _log.Error("[PROC] Not found: " + exePath);
                return null;
            }

            var psi = new ProcessStartInfo(exePath, args ?? "")
            {
                WorkingDirectory = workingDir ?? Path.GetDirectoryName(exePath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var proc = new Process { StartInfo = psi };
            string name = Path.GetFileNameWithoutExtension(exePath);

            proc.OutputDataReceived += (s, e) => { if (e.Data != null) _log.Info(string.Format("[{0}] {1}", name, e.Data)); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) _log.Error(string.Format("[{0}] {1}", name, e.Data)); };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            if (_jobHandle != IntPtr.Zero)
            {
                bool assigned = NativeMethods.AssignProcessToJobObject(_jobHandle, proc.Handle);
                if (!assigned)
                    _log.Warn(string.Format("[JOB] Assign {0} PID {1} failed: {2}", name, proc.Id, Marshal.GetLastWin32Error()));
                else
                    _log.Info(string.Format("[JOB] Assigned {0} PID {1}", name, proc.Id));
            }

            // Crash detection — just log for now
            proc.Exited += (s, e) =>
            {
                _log.Warn(string.Format("[CRASH] {0} exited unexpectedly with code {1}", name, proc.ExitCode));
            };
            proc.EnableRaisingEvents = true;

            lock (_children) { _children.Add(proc); }
            _log.Info(string.Format("[PROC] Started {0} (PID {1}): {2}", name, proc.Id, exePath));
            return proc;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_heartbeatTimer != null) _heartbeatTimer.Dispose();

            lock (_children)
            {
                foreach (var p in _children)
                {
                    try { if (!p.HasExited) p.Kill(); }
                    catch { }
                }
            }

            if (_mutexHandle != IntPtr.Zero)
                NativeMethods.ReleaseMutex(_mutexHandle);
        }
    }
}
