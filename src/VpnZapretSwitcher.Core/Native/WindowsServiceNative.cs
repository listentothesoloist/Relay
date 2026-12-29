using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VpnZapretSwitcher.Core.Native;

public enum WinServiceState : uint
{
    Unknown = 0,
    Stopped = 1,
    StartPending = 2,
    StopPending = 3,
    Running = 4,
    ContinuePending = 5,
    PausePending = 6,
    Paused = 7
}

public static class WindowsServiceNative
{
    private const uint SC_MANAGER_ALL_ACCESS = 0x000F003F;
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;

    private const uint SERVICE_ALL_ACCESS = 0x000F01FF;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_STOP = 0x0020;
    private const uint DELETE = 0x00010000;

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_DEMAND_START = 0x00000003;
    private const uint SERVICE_ERROR_NORMAL = 0x00000001;

    private const uint SERVICE_CONFIG_SERVICE_SID_INFO = 5;
    private const uint SERVICE_SID_TYPE_UNRESTRICTED = 1;

    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const int SC_STATUS_PROCESS_INFO = 0;
    private const int SC_ENUM_PROCESS_INFO = 0;

    private const uint SERVICE_WIN32 = 0x00000030;
    private const uint SERVICE_STATE_ALL = 0x00000003;

    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_MORE_DATA = 234;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;

    public static bool ServiceExists(string serviceName)
    {
        return GetServiceStatus(serviceName).Exists;
    }

    public static (bool Exists, WinServiceState State, int ProcessId) GetServiceStatus(string serviceName)
    {
        var detailed = GetServiceDetailedStatus(serviceName);
        return (detailed.Exists, detailed.State, detailed.ProcessId);
    }

    public static (bool Exists, WinServiceState State, int ProcessId, uint Win32ExitCode, uint ServiceSpecificExitCode)
        GetServiceDetailedStatus(string serviceName)
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return (false, WinServiceState.Unknown, 0, 0, 0);

        try
        {
            IntPtr service = OpenServiceW(scm, serviceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                return (false, WinServiceState.Unknown, 0, 0, 0);
            }

            try
            {
                if (TryQueryServiceStatusProcess(service, out var status))
                {
                    return (
                        true,
                        (WinServiceState)status.dwCurrentState,
                        (int)status.dwProcessId,
                        status.dwWin32ExitCode,
                        status.dwServiceSpecificExitCode);
                }
                return (true, WinServiceState.Unknown, 0, 0, 0);
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static void CreateAndStartTunnelService(string serviceName, string displayName, string binaryPathName)
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось открыть Service Control Manager.");
        }

        try
        {
            IntPtr service = CreateServiceW(
                scm,
                serviceName,
                displayName,
                SERVICE_ALL_ACCESS,
                SERVICE_WIN32_OWN_PROCESS,
                SERVICE_DEMAND_START,
                SERVICE_ERROR_NORMAL,
                binaryPathName,
                null,
                IntPtr.Zero,
                "Nsi\0\0",
                null,
                null);

            if (service == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"Не удалось создать службу {serviceName} (Win32 error {err}).");
            }

            try
            {
                var sidInfo = new SERVICE_SID_INFO { dwServiceSidType = SERVICE_SID_TYPE_UNRESTRICTED };
                if (!ChangeServiceConfig2W(service, SERVICE_CONFIG_SERVICE_SID_INFO, ref sidInfo))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, $"Не удалось задать SERVICE_SID_TYPE_UNRESTRICTED для {serviceName} (Win32 error {err}).");
                }

                if (!StartServiceW(service, 0, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, $"Не удалось запустить службу {serviceName} (Win32 error {err}).");
                }
            }
            catch
            {
                DeleteServiceNative(service);
                throw;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static async Task<bool> StopServiceAsync(
        string serviceName,
        TimeSpan timeout,
        bool forceKillPidOnTimeout = false,
        CancellationToken ct = default)
    {
        var initial = GetServiceStatus(serviceName);
        if (!initial.Exists || initial.State == WinServiceState.Stopped)
            return true;

        int knownPid = initial.ProcessId;

        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm != IntPtr.Zero)
        {
            try
            {
                IntPtr service = OpenServiceW(scm, serviceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
                if (service != IntPtr.Zero)
                {
                    try
                    {
                        if (!ControlService(service, SERVICE_CONTROL_STOP, out _))
                        {
                            int err = Marshal.GetLastWin32Error();
                            if (err == ERROR_SERVICE_NOT_ACTIVE)
                                return true;
                        }
                    }
                    finally
                    {
                        CloseServiceHandle(service);
                    }
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            var status = GetServiceStatus(serviceName);
            if (!status.Exists || status.State == WinServiceState.Stopped)
                return true;

            if (status.ProcessId > 0)
                knownPid = status.ProcessId;

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        if (forceKillPidOnTimeout && knownPid > 0)
        {
            try
            {
                using var proc = Process.GetProcessById(knownPid);
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
            catch
            {
                // Process may have already exited or be a kernel driver with PID 0/4.
            }

            await Task.Delay(250, ct).ConfigureAwait(false);
            var finalStatus = GetServiceStatus(serviceName);
            return !finalStatus.Exists || finalStatus.State == WinServiceState.Stopped;
        }

        return false;
    }

    public static bool DeleteService(string serviceName)
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return false;

        try
        {
            IntPtr service = OpenServiceW(scm, serviceName, DELETE);
            if (service == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST;
            }

            try
            {
                return DeleteServiceNative(service);
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static List<(string Name, WinServiceState State, int ProcessId)> FindServicesByPrefix(string prefix)
    {
        var results = new List<(string Name, WinServiceState State, int ProcessId)>();
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == IntPtr.Zero) return results;

        try
        {
            uint bytesNeeded = 0;
            uint servicesReturned = 0;
            uint resumeHandle = 0;

            EnumServicesStatusExW(
                scm,
                SC_ENUM_PROCESS_INFO,
                SERVICE_WIN32,
                SERVICE_STATE_ALL,
                IntPtr.Zero,
                0,
                out bytesNeeded,
                out servicesReturned,
                ref resumeHandle,
                null);

            if (bytesNeeded == 0) return results;

            IntPtr buffer = Marshal.AllocHGlobal((int)bytesNeeded);
            try
            {
                resumeHandle = 0;
                bool ok = EnumServicesStatusExW(
                    scm,
                    SC_ENUM_PROCESS_INFO,
                    SERVICE_WIN32,
                    SERVICE_STATE_ALL,
                    buffer,
                    bytesNeeded,
                    out bytesNeeded,
                    out servicesReturned,
                    ref resumeHandle,
                    null);

                if (!ok && Marshal.GetLastWin32Error() != ERROR_MORE_DATA)
                    return results;

                int structSize = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESSW>();
                for (int i = 0; i < servicesReturned; i++)
                {
                    IntPtr itemPtr = IntPtr.Add(buffer, i * structSize);
                    var item = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESSW>(itemPtr);
                    string? name = Marshal.PtrToStringUni(item.lpServiceName);
                    if (name is not null && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add((name, (WinServiceState)item.ServiceStatusProcess.dwCurrentState, (int)item.ServiceStatusProcess.dwProcessId));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }

        return results;
    }

    private static bool TryQueryServiceStatusProcess(IntPtr service, out SERVICE_STATUS_PROCESS status)
    {
        int size = Marshal.SizeOf<SERVICE_STATUS_PROCESS>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, buffer, (uint)size, out _))
            {
                status = Marshal.PtrToStructure<SERVICE_STATUS_PROCESS>(buffer);
                return true;
            }
            status = default;
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_SID_INFO
    {
        public uint dwServiceSidType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ENUM_SERVICE_STATUS_PROCESSW
    {
        public IntPtr lpServiceName;
        public IntPtr lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateServiceW(
        IntPtr hSCManager,
        string lpServiceName,
        string lpDisplayName,
        uint dwDesiredAccess,
        uint dwServiceType,
        uint dwStartType,
        uint dwErrorControl,
        string lpBinaryPathName,
        string? lpLoadOrderGroup,
        IntPtr lpdwTagId,
        string? lpDependencies,
        string? lpServiceStartName,
        string? lpPassword);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2W(IntPtr hService, uint dwInfoLevel, ref SERVICE_SID_INFO lpInfo);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(
        IntPtr hService,
        int infoLevel,
        IntPtr lpBuffer,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", EntryPoint = "DeleteService", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteServiceNative(IntPtr hService);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(
        IntPtr hSCManager,
        int infoLevel,
        uint dwServiceType,
        uint dwServiceState,
        IntPtr lpServices,
        uint cbBufSize,
        out uint pcbBytesNeeded,
        out uint lpServicesReturned,
        ref uint lpResumeHandle,
        string? pszGroupName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);
}
