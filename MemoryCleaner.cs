using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace MemoryOrb
{
    public struct MemoryInfo
    {
        public ulong TotalBytes;
        public ulong AvailableBytes;
        public uint LoadPercent;
    }

    public sealed class CleanResult
    {
        public MemoryInfo Before;
        public MemoryInfo After;
        public int AttemptedProcesses;
        public int CleanedProcesses;
        public long TrimmedBytes;
        public bool Elevated;
        public bool DeepCleaned;
        public int StandbyPurgeStatus;

        public long AvailableGain
        {
            get
            {
                if (After.AvailableBytes <= Before.AvailableBytes) return 0;
                return (long)Math.Min(long.MaxValue, After.AvailableBytes - Before.AvailableBytes);
            }
        }
    }

    public static class MemoryCleaner
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_SET_QUOTA = 0x0100;

        private const int SystemMemoryListInformation = 80;
        private const int MemoryPurgeStandbyList = 4;

        public static MemoryInfo GetMemoryInfo()
        {
            Native.MEMORYSTATUSEX status = new Native.MEMORYSTATUSEX();
            status.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (!Native.GlobalMemoryStatusEx(ref status))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            MemoryInfo info = new MemoryInfo();
            info.TotalBytes = status.ullTotalPhys;
            info.AvailableBytes = status.ullAvailPhys;
            info.LoadPercent = status.dwMemoryLoad;
            return info;
        }

        public static MemoryInfo GetMemoryInfoSafe()
        {
            try
            {
                return GetMemoryInfo();
            }
            catch
            {
                MemoryInfo info = new MemoryInfo();
                return info;
            }
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Returns the largest memory consumers (working set summed per process name),
        /// e.g. "msedge 1.42 GB · WeChat 620 MB". Used by the context menu header.
        /// </summary>
        public static string GetTopProcessSummary(int count)
        {
            if (count <= 0) return "";
            try
            {
                Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                Process[] processes = Process.GetProcesses();
                foreach (Process process in processes)
                {
                    try
                    {
                        long workingSet = process.WorkingSet64;
                        if (workingSet <= 0) continue;
                        string name = process.ProcessName;
                        long existing;
                        totals[name] = totals.TryGetValue(name, out existing) ? existing + workingSet : workingSet;
                    }
                    catch
                    {
                        // Some system processes cannot be queried; skip them.
                    }
                    finally
                    {
                        try { process.Dispose(); } catch { }
                    }
                }

                List<KeyValuePair<string, long>> ordered = new List<KeyValuePair<string, long>>(totals);
                ordered.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b)
                {
                    return b.Value.CompareTo(a.Value);
                });

                StringBuilder summary = new StringBuilder();
                for (int i = 0; i < ordered.Count && i < count; i++)
                {
                    if (summary.Length > 0) summary.Append(" · ");
                    summary.Append(ordered[i].Key).Append(' ').Append(UiUtil.FormatBytes(ordered[i].Value));
                }
                return summary.ToString();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Trims the working set of every process we can open. When running elevated,
        /// the standby list is also purged, which is where the "deep" cleanup comes from.
        /// </summary>
        public static CleanResult Clean()
        {
            CleanResult result = new CleanResult();
            result.Elevated = IsAdministrator();
            result.Before = GetMemoryInfo();
            result.StandbyPurgeStatus = -1;

            Native.EnablePrivilege("SeDebugPrivilege");

            int selfId = Process.GetCurrentProcess().Id;
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch
            {
                processes = new Process[0];
            }

            foreach (Process process in processes)
            {
                try
                {
                    int pid = process.Id;
                    if (pid <= 4 || pid == selfId) continue;
                    result.AttemptedProcesses++;

                    IntPtr handle = Native.OpenProcess(
                        PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | PROCESS_SET_QUOTA, false, pid);
                    if (handle == IntPtr.Zero)
                    {
                        handle = Native.OpenProcess(
                            PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, pid);
                    }
                    if (handle == IntPtr.Zero) continue;

                    try
                    {
                        ulong beforeWorkingSet = 0;
                        Native.PROCESS_MEMORY_COUNTERS_EX counters = new Native.PROCESS_MEMORY_COUNTERS_EX();
                        counters.cb = (uint)Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS_EX));
                        bool hadBefore = Native.GetProcessMemoryInfo(handle, out counters, counters.cb);
                        if (hadBefore) beforeWorkingSet = counters.WorkingSetSize.ToUInt64();

                        if (Native.EmptyWorkingSet(handle))
                        {
                            result.CleanedProcesses++;
                            if (hadBefore)
                            {
                                Native.PROCESS_MEMORY_COUNTERS_EX afterCounters = new Native.PROCESS_MEMORY_COUNTERS_EX();
                                afterCounters.cb = (uint)Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS_EX));
                                if (Native.GetProcessMemoryInfo(handle, out afterCounters, afterCounters.cb))
                                {
                                    ulong afterWorkingSet = afterCounters.WorkingSetSize.ToUInt64();
                                    if (beforeWorkingSet > afterWorkingSet)
                                        result.TrimmedBytes += (long)(beforeWorkingSet - afterWorkingSet);
                                }
                            }
                        }
                    }
                    finally
                    {
                        Native.CloseHandle(handle);
                    }
                }
                catch
                {
                    // Protected / exited processes are expected to fail; continue.
                }
                finally
                {
                    try { process.Dispose(); } catch { }
                }
            }

            // Only an elevated process holds SeProfileSingleProcessPrivilege.
            if (result.Elevated)
            {
                Native.EnablePrivilege("SeProfileSingleProcessPrivilege");
                int command = MemoryPurgeStandbyList;
                result.StandbyPurgeStatus = Native.NtSetSystemInformation(
                    SystemMemoryListInformation, ref command, sizeof(int));
                result.DeepCleaned = result.StandbyPurgeStatus == 0;
            }

            result.After = GetMemoryInfo();
            return result;
        }
    }
}
