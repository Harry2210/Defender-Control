using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DefenderControlRebuild.Core
{
    public class ServiceInfo
    {
        public string Name;
        public bool Exists;
        public uint State;
        public uint StartType;
        public string DisplayName = string.Empty;
        public string Error;

        public bool IsRunning { get { return State == NativeMethods.SERVICE_RUNNING; } }
        public bool IsStopped { get { return State == NativeMethods.SERVICE_STOPPED; } }
        public bool IsDisabled { get { return StartType == NativeMethods.SERVICE_DISABLED; } }
        public bool IsPending
        {
            get
            {
                return State == NativeMethods.SERVICE_START_PENDING ||
                       State == NativeMethods.SERVICE_STOP_PENDING ||
                       State == NativeMethods.SERVICE_CONTINUE_PENDING ||
                       State == NativeMethods.SERVICE_PAUSE_PENDING;
            }
        }
    }

    public static class ServiceControl
    {
        public static ServiceInfo Query(string name)
        {
            ServiceInfo info = new ServiceInfo();
            info.Name = name;

            IntPtr scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                info.Error = "OpenSCManager failed: " + NativeMethods.LastError();
                return info;
            }

            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = NativeMethods.OpenService(scm, name,
                    NativeMethods.SERVICE_QUERY_STATUS | NativeMethods.SERVICE_QUERY_CONFIG);
                if (svc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == NativeMethods.ERROR_SERVICE_DOES_NOT_EXIST)
                        return info; // Exists stays false, no error
                    info.Error = "OpenService(" + name + ") failed: " + NativeMethods.LastError();
                    return info;
                }

                info.Exists = true;

                NativeMethods.SERVICE_STATUS status = new NativeMethods.SERVICE_STATUS();
                if (NativeMethods.QueryServiceStatus(svc, ref status))
                    info.State = status.dwCurrentState;
                else
                    info.Error = "QueryServiceStatus failed: " + NativeMethods.LastError();

                uint startType;
                string displayName;
                QueryConfig(svc, out startType, out displayName);
                info.StartType = startType;
                info.DisplayName = displayName;
                return info;
            }
            finally
            {
                if (svc != IntPtr.Zero) NativeMethods.CloseServiceHandle(svc);
                NativeMethods.CloseServiceHandle(scm);
            }
        }

        private static void QueryConfig(IntPtr svc, out uint startType, out string displayName)
        {
            startType = 0xFFFFFFFF;
            displayName = string.Empty;
            uint needed;
            IntPtr buffer = Marshal.AllocHGlobal(8192);
            try
            {
                bool ok = NativeMethods.QueryServiceConfig(svc, buffer, 8192, out needed);
                if (!ok && Marshal.GetLastWin32Error() == NativeMethods.ERROR_INSUFFICIENT_BUFFER && needed > 8192)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = IntPtr.Zero;
                    buffer = Marshal.AllocHGlobal((int)needed);
                    ok = NativeMethods.QueryServiceConfig(svc, buffer, needed, out needed);
                }
                if (!ok)
                    return;

                NativeMethods.QUERY_SERVICE_CONFIG cfg =
                    (NativeMethods.QUERY_SERVICE_CONFIG)Marshal.PtrToStructure(
                        buffer, typeof(NativeMethods.QUERY_SERVICE_CONFIG));
                startType = cfg.dwStartType;
                if (cfg.lpDisplayName != IntPtr.Zero)
                    displayName = Marshal.PtrToStringUni(cfg.lpDisplayName);
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                    Marshal.FreeHGlobal(buffer);
            }
        }

        public static bool SetStartType(string name, uint startType, out string error)
        {
            error = null;
            IntPtr scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                error = "OpenSCManager failed: " + NativeMethods.LastError();
                return false;
            }

            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = NativeMethods.OpenService(scm, name, NativeMethods.SERVICE_CHANGE_CONFIG);
                if (svc == IntPtr.Zero)
                {
                    error = "OpenService(" + name + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                bool ok = NativeMethods.ChangeServiceConfig(
                    svc,
                    NativeMethods.SERVICE_NO_CHANGE,
                    startType,
                    NativeMethods.SERVICE_NO_CHANGE,
                    null, null, IntPtr.Zero, null, null, null, null);

                if (!ok)
                {
                    error = "ChangeServiceConfig(" + name + ") failed: " + NativeMethods.LastError();
                    return false;
                }
                return true;
            }
            finally
            {
                if (svc != IntPtr.Zero) NativeMethods.CloseServiceHandle(svc);
                NativeMethods.CloseServiceHandle(scm);
            }
        }

        public static bool Stop(string name, int timeoutMs, out string error)
        {
            error = null;
            IntPtr scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                error = "OpenSCManager failed: " + NativeMethods.LastError();
                return false;
            }

            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = NativeMethods.OpenService(scm, name,
                    NativeMethods.SERVICE_STOP | NativeMethods.SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code == NativeMethods.ERROR_SERVICE_DOES_NOT_EXIST)
                    {
                        error = "service not found";
                        return false;
                    }
                    error = "OpenService(" + name + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                NativeMethods.SERVICE_STATUS status = new NativeMethods.SERVICE_STATUS();
                if (!NativeMethods.QueryServiceStatus(svc, ref status))
                {
                    error = "QueryServiceStatus failed: " + NativeMethods.LastError();
                    return false;
                }
                if (status.dwCurrentState == NativeMethods.SERVICE_STOPPED)
                    return true;

                if (!NativeMethods.ControlService(svc, NativeMethods.SERVICE_CONTROL_STOP, ref status))
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code == NativeMethods.ERROR_SERVICE_NOT_ACTIVE)
                        return true;
                    error = "ControlService(STOP, " + name + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                int waited = 0;
                while (waited < timeoutMs)
                {
                    Thread.Sleep(200);
                    waited += 200;
                    if (!NativeMethods.QueryServiceStatus(svc, ref status))
                    {
                        error = "QueryServiceStatus failed while stopping: " + NativeMethods.LastError();
                        return false;
                    }
                    if (status.dwCurrentState == NativeMethods.SERVICE_STOPPED)
                        return true;
                    if (status.dwCurrentState != NativeMethods.SERVICE_STOP_PENDING)
                    {
                        error = "service entered state " + status.dwCurrentState + " while stopping";
                        return false;
                    }
                }

                error = "timed out waiting for service to stop";
                return false;
            }
            finally
            {
                if (svc != IntPtr.Zero) NativeMethods.CloseServiceHandle(svc);
                NativeMethods.CloseServiceHandle(scm);
            }
        }

        public static bool Start(string name, int timeoutMs, out string error)
        {
            error = null;
            IntPtr scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                error = "OpenSCManager failed: " + NativeMethods.LastError();
                return false;
            }

            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = NativeMethods.OpenService(scm, name,
                    NativeMethods.SERVICE_START | NativeMethods.SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    error = "OpenService(" + name + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                NativeMethods.SERVICE_STATUS status = new NativeMethods.SERVICE_STATUS();
                if (!NativeMethods.QueryServiceStatus(svc, ref status))
                {
                    error = "QueryServiceStatus failed: " + NativeMethods.LastError();
                    return false;
                }
                if (status.dwCurrentState == NativeMethods.SERVICE_RUNNING)
                    return true;

                if (!NativeMethods.StartService(svc, 0, IntPtr.Zero))
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code == NativeMethods.ERROR_SERVICE_ALREADY_RUNNING)
                        return true;
                    error = "StartService(" + name + ") failed: " + NativeMethods.LastError();
                    return false;
                }

                int waited = 0;
                while (waited < timeoutMs)
                {
                    Thread.Sleep(200);
                    waited += 200;
                    if (!NativeMethods.QueryServiceStatus(svc, ref status))
                    {
                        error = "QueryServiceStatus failed while starting: " + NativeMethods.LastError();
                        return false;
                    }
                    if (status.dwCurrentState == NativeMethods.SERVICE_RUNNING)
                        return true;
                    if (status.dwCurrentState == NativeMethods.SERVICE_STOPPED)
                    {
                        error = "service stopped while starting";
                        return false;
                    }
                }

                error = "timed out waiting for service to start";
                return false;
            }
            finally
            {
                if (svc != IntPtr.Zero) NativeMethods.CloseServiceHandle(svc);
                NativeMethods.CloseServiceHandle(scm);
            }
        }

        public static string StateName(uint state)
        {
            switch (state)
            {
                case NativeMethods.SERVICE_STOPPED: return "Stopped";
                case NativeMethods.SERVICE_START_PENDING: return "StartPending";
                case NativeMethods.SERVICE_STOP_PENDING: return "StopPending";
                case NativeMethods.SERVICE_RUNNING: return "Running";
                case NativeMethods.SERVICE_CONTINUE_PENDING: return "ContinuePending";
                case NativeMethods.SERVICE_PAUSE_PENDING: return "PausePending";
                case NativeMethods.SERVICE_PAUSED: return "Paused";
                default: return "Unknown(" + state + ")";
            }
        }

        public static string StartTypeName(uint type)
        {
            switch (type)
            {
                case NativeMethods.SERVICE_BOOT_START: return "Boot";
                case NativeMethods.SERVICE_SYSTEM_START: return "System";
                case NativeMethods.SERVICE_AUTO_START: return "Automatic";
                case NativeMethods.SERVICE_DEMAND_START: return "Manual";
                case NativeMethods.SERVICE_DISABLED: return "Disabled";
                default: return "Unknown(" + type + ")";
            }
        }
    }
}
