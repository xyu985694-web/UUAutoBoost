using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UUAutoBoost
{
    /// <summary>
    /// Lightweight process-name enumeration via Toolhelp32. Unlike Process.GetProcesses(),
    /// it does not build Process/ThreadInfo objects for every process and thread on each scan.
    /// </summary>
    internal static class ProcessScanner
    {
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>Returns process names without the ".exe" suffix (case-insensitive set).</summary>
        public static HashSet<string> GetRunningProcessNames()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
            {
                return GetRunningProcessNamesFallback();
            }

            try
            {
                PROCESSENTRY32W entry = new PROCESSENTRY32W();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                if (!Process32First(snapshot, ref entry))
                {
                    return GetRunningProcessNamesFallback();
                }
                do
                {
                    string exe = entry.szExeFile;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            exe = exe.Substring(0, exe.Length - 4);
                        }
                        if (exe.Length > 0)
                        {
                            names.Add(exe);
                        }
                    }
                }
                while (Process32Next(snapshot, ref entry));
                if (Marshal.GetLastWin32Error() != 18) // ERROR_NO_MORE_FILES
                {
                    return GetRunningProcessNamesFallback();
                }
            }
            finally
            {
                CloseHandle(snapshot);
            }
            return names;
        }

        internal static HashSet<uint> GetProcessIdsByNames(params string[] exeNamesWithoutSuffix)
        {
            HashSet<uint> pids = new HashSet<uint>();
            if (exeNamesWithoutSuffix == null || exeNamesWithoutSuffix.Length == 0)
            {
                return pids;
            }

            HashSet<string> targetNames = new HashSet<string>(exeNamesWithoutSuffix, StringComparer.OrdinalIgnoreCase);
            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
            {
                return pids;
            }

            try
            {
                PROCESSENTRY32W entry = new PROCESSENTRY32W();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                if (!Process32First(snapshot, ref entry))
                {
                    return pids;
                }
                do
                {
                    string exe = entry.szExeFile;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            exe = exe.Substring(0, exe.Length - 4);
                        }
                        if (targetNames.Contains(exe))
                        {
                            pids.Add(entry.th32ProcessID);
                        }
                    }
                }
                while (Process32Next(snapshot, ref entry));
            }
            finally
            {
                CloseHandle(snapshot);
            }
            return pids;
        }

        private static HashSet<string> GetRunningProcessNamesFallback()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(process.ProcessName))
                        {
                            names.Add(process.ProcessName);
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            return names;
        }
    }

    /// <summary>
    /// Fast (<1 ms) local checks for UU Accelerator installation, running state, and HTTP port readiness.
    /// Avoids invoking uu-cli.exe when UU is not running or still initializing, because uu-cli.exe
    /// probes closed local ports via cpp-httplib and blocks ~20 seconds per pass when UU's HTTP server is down.
    /// </summary>
    internal static class UuEnvironment
    {
        private const uint SYNCHRONIZE = 0x00100000;
        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_INSUFFICIENT_BUFFER = 122;
        private const int AF_INET = 2;
        private const int TCP_TABLE_OWNER_PID_LISTENER = 3;

        private static readonly string[] RunningEventNames = new string[]
        {
            @"Global\Netease GACC Running Event",
            @"Global\Netease GACC Netbar Running Event",
            @"Local\Netease GACC Running Event"
        };

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenEventW")]
        private static extern IntPtr OpenEvent(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(
            IntPtr pTcpTable,
            ref int pdwSize,
            [MarshalAs(UnmanagedType.Bool)] bool bOrder,
            int ulAf,
            int tableClass,
            uint reserved);

        public static string DetectInstallDirectory()
        {
            string[] subKeys = new string[]
            {
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\NeteaseGacc",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NeteaseGacc"
            };

            for (int i = 0; i < subKeys.Length; i++)
            {
                string fromHklm = ReadInstallDirFromKey(Microsoft.Win32.Registry.LocalMachine, subKeys[i]);
                if (!string.IsNullOrEmpty(fromHklm))
                {
                    return fromHklm;
                }
                string fromHkcu = ReadInstallDirFromKey(Microsoft.Win32.Registry.CurrentUser, subKeys[i]);
                if (!string.IsNullOrEmpty(fromHkcu))
                {
                    return fromHkcu;
                }
            }

            string[] fallbacks = new string[]
            {
                @"C:\Program Files (x86)\Netease\UU",
                @"C:\Program Files\Netease\UU"
            };
            for (int i = 0; i < fallbacks.Length; i++)
            {
                if (HasUuExecutable(fallbacks[i]))
                {
                    return fallbacks[i];
                }
            }
            return "";
        }

        public static string FindLauncherExecutable(string installDir)
        {
            if (string.IsNullOrEmpty(installDir))
            {
                installDir = DetectInstallDirectory();
            }
            if (string.IsNullOrEmpty(installDir))
            {
                return "";
            }

            string launcher = System.IO.Path.Combine(installDir, "uu_launcher.exe");
            if (System.IO.File.Exists(launcher))
            {
                return launcher;
            }
            string directUu = System.IO.Path.Combine(installDir, "uu.exe");
            if (System.IO.File.Exists(directUu))
            {
                return directUu;
            }
            return "";
        }

        public static bool IsUuRunningFast()
        {
            return IsRunningKernelEventPresent() || IsUuProcessRunning(ProcessScanner.GetRunningProcessNames());
        }

        public static bool IsUuRunningFast(HashSet<string> runningProcesses)
        {
            if (IsRunningKernelEventPresent())
            {
                return true;
            }
            if (runningProcesses != null)
            {
                return IsUuProcessRunning(runningProcesses);
            }
            return IsUuProcessRunning(ProcessScanner.GetRunningProcessNames());
        }

        public static bool IsMainUuProcessRunning(HashSet<string> runningProcesses)
        {
            HashSet<string> set = runningProcesses ?? ProcessScanner.GetRunningProcessNames();
            return set.Contains("uu") || set.Contains("uu_netbar");
        }

        /// <summary>
        /// Returns true if uu.exe currently owns at least one IPv4 TCP listening socket (its local HTTP service),
        /// false if uu.exe is not listening yet, or null if the OS query could not be completed.
        /// </summary>
        public static bool? HasUuClientListeningPort()
        {
            try
            {
                HashSet<uint> pids = ProcessScanner.GetProcessIdsByNames("uu", "uu_netbar");
                if (pids.Count == 0)
                {
                    return false;
                }

                int bufferSize = 0;
                uint ret = GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (ret != 0 && ret != ERROR_INSUFFICIENT_BUFFER)
                {
                    return null;
                }
                if (bufferSize <= 0)
                {
                    return false;
                }

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
                    try
                    {
                        ret = GetExtendedTcpTable(buffer, ref bufferSize, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
                        if (ret == ERROR_INSUFFICIENT_BUFFER)
                        {
                            continue;
                        }
                        if (ret != 0)
                        {
                            return null;
                        }

                        int count = Marshal.ReadInt32(buffer, 0);
                        int offset = 4;
                        for (int i = 0; i < count; i++)
                        {
                            uint owningPid = (uint)Marshal.ReadInt32(buffer, offset + 20);
                            if (pids.Contains(owningPid))
                            {
                                return true;
                            }
                            offset += 24;
                        }
                        return false;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsUuProcessRunning(HashSet<string> processes)
        {
            if (processes == null)
            {
                return false;
            }
            return processes.Contains("uu")
                || processes.Contains("uu_launcher")
                || processes.Contains("uu_netbar");
        }

        private static bool IsRunningKernelEventPresent()
        {
            for (int i = 0; i < RunningEventNames.Length; i++)
            {
                try
                {
                    IntPtr handle = OpenEvent(SYNCHRONIZE, false, RunningEventNames[i]);
                    if (handle != IntPtr.Zero)
                    {
                        CloseHandle(handle);
                        return true;
                    }
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_ACCESS_DENIED)
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        private static string ReadInstallDirFromKey(Microsoft.Win32.RegistryKey hive, string subKeyPath)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = hive.OpenSubKey(subKeyPath, false))
                {
                    if (key == null)
                    {
                        return "";
                    }

                    string installDir = Convert.ToString(key.GetValue("InstallDir") ?? "").Trim().Trim('"');
                    if (HasUuExecutable(installDir))
                    {
                        return installDir;
                    }

                    string displayIcon = Convert.ToString(key.GetValue("DisplayIcon") ?? "").Trim().Trim('"');
                    if (!string.IsNullOrEmpty(displayIcon))
                    {
                        int comma = displayIcon.IndexOf(',');
                        if (comma > 0)
                        {
                            displayIcon = displayIcon.Substring(0, comma).Trim().Trim('"');
                        }
                        string iconDir = System.IO.Path.GetDirectoryName(displayIcon);
                        if (HasUuExecutable(iconDir))
                        {
                            return iconDir;
                        }
                    }

                    string uninstall = Convert.ToString(key.GetValue("UninstallString") ?? "").Trim().Trim('"');
                    if (!string.IsNullOrEmpty(uninstall))
                    {
                        string uninstDir = System.IO.Path.GetDirectoryName(uninstall);
                        if (HasUuExecutable(uninstDir))
                        {
                            return uninstDir;
                        }
                    }
                }
            }
            catch
            {
            }
            return "";
        }

        private static bool HasUuExecutable(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir))
            {
                return false;
            }
            return System.IO.File.Exists(System.IO.Path.Combine(dir, "uu_launcher.exe"))
                || System.IO.File.Exists(System.IO.Path.Combine(dir, "uu.exe"));
        }
    }

    internal static class MemoryTrimmer
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EmptyWorkingSet(IntPtr process);

        internal static void ReleaseAfterWindowClosed()
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                EmptyWorkingSet(GetCurrentProcess());
            }
            catch
            {
            }
        }
    }
}
