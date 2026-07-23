using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DeepChartsLauncher
{
    internal static class CredentialHelper
    {
        private static readonly string FallbackPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeepCharts", "credentials.enc");

        public static bool Store(string username, string password)
        {
            byte[] blob = Encoding.Unicode.GetBytes(password);
            IntPtr ptr = Marshal.AllocHGlobal(blob.Length);
            try
            {
                Marshal.Copy(blob, 0, ptr, blob.Length);
                var cred = new NativeMethods.CREDENTIAL
                {
                    Type = NativeMethods.CRED_TYPE.GENERIC,
                    TargetName = NativeMethods.CRED_TARGET,
                    UserName = username,
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = ptr,
                    Persist = NativeMethods.CRED_PERSIST.LOCAL_MACHINE,
                    Comment = "DeepCharts CQG login"
                };
                if (NativeMethods.CredWrite(ref cred, 0))
                    return true;
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
            return StoreFallback(username, password);
        }

        private static bool StoreFallback(string username, string password)
        {
            try
            {
                string data = username + "\0" + password;
                byte[] plain = Encoding.UTF8.GetBytes(data);
                byte[] encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(FallbackPath, encrypted);
                return true;
            }
            catch { return false; }
        }

        public static (string username, string password) Read()
        {
            IntPtr ptr;
            if (NativeMethods.CredRead(NativeMethods.CRED_TARGET, NativeMethods.CRED_TYPE.GENERIC, 0, out ptr))
            {
                try
                {
                    var cred = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(ptr);
                    byte[] blob = new byte[cred.CredentialBlobSize];
                    Marshal.Copy(cred.CredentialBlob, blob, 0, (int)cred.CredentialBlobSize);
                    string password = Encoding.Unicode.GetString(blob).TrimEnd('\0');
                    return (cred.UserName, password);
                }
                finally
                {
                    NativeMethods.CredFree(ptr);
                }
            }
            return ReadFallback();
        }

        private static (string, string) ReadFallback()
        {
            if (!File.Exists(FallbackPath)) return (null, null);
            try
            {
                byte[] encrypted = File.ReadAllBytes(FallbackPath);
                byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                string data = Encoding.UTF8.GetString(plain);
                int sep = data.IndexOf('\0');
                if (sep < 0) return (null, null);
                return (data.Substring(0, sep), data.Substring(sep + 1));
            }
            catch { return (null, null); }
        }

        public static bool HasCredentials()
        {
            var (u, p) = Read();
            return !string.IsNullOrEmpty(u) && !string.IsNullOrEmpty(p);
        }
    }
}
