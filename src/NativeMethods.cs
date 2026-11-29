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
