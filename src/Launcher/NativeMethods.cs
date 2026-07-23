using System;
using System.Runtime.InteropServices;

namespace DeepChartsLauncher
{
    public static class NativeMethods
    {
        // ── Job Object APIs (kernel32.dll) ──

        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        public const string JOB_NAME = "DeepChartsLauncherJob";

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(IntPtr hJob, JobObjectInfoClass infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReleaseMutex(IntPtr hMutex);

        public enum JobObjectInfoClass
        {
            ExtendedLimitInformation = 9
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public ulong ProcessMemoryLimit;
            public ulong JobMemoryLimit;
            public ulong PeakProcessMemoryUsed;
            public ulong PeakJobMemoryUsed;
        }

        // ── Single-instance mutex (kernel32.dll) ──

        public const string MUTEX_NAME = @"Global\DeepChartsLauncher_{B4E7A3C1-9F2D-4A8E-B6C5-1D3F7A9E2B8C}";

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateMutex(IntPtr lpMutexAttributes, bool bInitialOwner, string lpName);

        // ── Credential Manager (advapi32.dll) ──

        public const string CRED_TARGET = "DeepCharts/CQG";

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool CredWrite(ref CREDENTIAL pCredential, uint flags);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool CredRead(string target, CRED_TYPE type, uint flags, out IntPtr pCredential);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool CredDelete(string target, CRED_TYPE type, uint flags);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool CredFree(IntPtr pCredential);

        public enum CRED_TYPE : uint
        {
            GENERIC = 1
        }

        public enum CRED_PERSIST : uint
        {
            SESSION = 1,
            LOCAL_MACHINE = 2,
            ENTERPRISE = 3
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct CREDENTIAL
        {
            public uint Flags;
            public CRED_TYPE Type;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string TargetName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string Comment;
            public long LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public CRED_PERSIST Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string TargetAlias;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string UserName;
        }
    }
}
