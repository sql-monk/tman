using System.ComponentModel;
using System.Runtime.InteropServices;
using static TMan.Native.NativeMethods;

namespace TMan.Core;

public sealed class ServiceStatusRaw
{
    public string Name = "", DisplayName = "";
    public uint Type, State, ControlsAccepted;
    public int Pid;
}

public sealed class ServiceConfigRaw
{
    public uint StartType, ErrorControl, Type;
    public string BinaryPath = "", LoadOrderGroup = "", Account = "", Description = "";
    public string[] Dependencies = [];
    public bool DelayedAuto;
    public int TriggerCount;
}

/// <summary>Service Control Manager access via advapi32.</summary>
public static class ServiceManager
{
    private static string LastError() => new Win32Exception(Marshal.GetLastWin32Error()).Message;

    public static List<ServiceStatusRaw> EnumStatus()
    {
        var list = new List<ServiceStatusRaw>();
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == IntPtr.Zero) return list;
        try
        {
            int resume = 0;
            EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL, IntPtr.Zero, 0, out int needed, out _, ref resume, null);
            int size = needed + 16 * 1024;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                resume = 0;
                while (true)
                {
                    bool ok = EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL, buf, size, out needed, out int count, ref resume, null);
                    int err = ok ? 0 : Marshal.GetLastWin32Error();
                    if (!ok && err != ERROR_MORE_DATA) break;
                    int stride = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
                    for (int i = 0; i < count; i++)
                    {
                        var e = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(buf + i * stride);
                        list.Add(new ServiceStatusRaw
                        {
                            Name = Marshal.PtrToStringUni(e.lpServiceName) ?? "",
                            DisplayName = Marshal.PtrToStringUni(e.lpDisplayName) ?? "",
                            Type = e.ServiceStatusProcess.dwServiceType,
                            State = e.ServiceStatusProcess.dwCurrentState,
                            ControlsAccepted = e.ServiceStatusProcess.dwControlsAccepted,
                            Pid = (int)e.ServiceStatusProcess.dwProcessId
                        });
                    }
                    if (ok) break;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { CloseServiceHandle(scm); }
        return list;
    }

    public static Dictionary<string, ServiceConfigRaw> QueryConfigs(IEnumerable<string> names)
    {
        var result = new Dictionary<string, ServiceConfigRaw>(StringComparer.OrdinalIgnoreCase);
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return result;
        IntPtr buf = Marshal.AllocHGlobal(8192);
        int bufSize = 8192;
        try
        {
            foreach (var name in names)
            {
                IntPtr svc = OpenServiceW(scm, name, SERVICE_QUERY_CONFIG);
                if (svc == IntPtr.Zero) continue;
                try
                {
                    var cfg = new ServiceConfigRaw();
                    if (!QueryServiceConfigW(svc, buf, bufSize, out int needed) && needed > bufSize)
                    {
                        Marshal.FreeHGlobal(buf);
                        bufSize = needed + 1024;
                        buf = Marshal.AllocHGlobal(bufSize);
                        if (!QueryServiceConfigW(svc, buf, bufSize, out _)) continue;
                    }
                    var q = Marshal.PtrToStructure<QUERY_SERVICE_CONFIG>(buf);
                    cfg.Type = q.dwServiceType;
                    cfg.StartType = q.dwStartType;
                    cfg.ErrorControl = q.dwErrorControl;
                    cfg.BinaryPath = Marshal.PtrToStringUni(q.lpBinaryPathName) ?? "";
                    cfg.LoadOrderGroup = Marshal.PtrToStringUni(q.lpLoadOrderGroup) ?? "";
                    cfg.Account = Marshal.PtrToStringUni(q.lpServiceStartName) ?? "";
                    cfg.Dependencies = ReadMultiString(q.lpDependencies);

                    if (Query2(svc, SERVICE_CONFIG_DESCRIPTION, ref buf, ref bufSize))
                        cfg.Description = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf)) ?? "";
                    if (Query2(svc, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref buf, ref bufSize))
                        cfg.DelayedAuto = Marshal.ReadInt32(buf) != 0;
                    if (Query2(svc, SERVICE_CONFIG_TRIGGER_INFO, ref buf, ref bufSize))
                        cfg.TriggerCount = Marshal.ReadInt32(buf);
                    result[name] = cfg;
                }
                finally { CloseServiceHandle(svc); }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
            CloseServiceHandle(scm);
        }
        return result;
    }

    private static bool Query2(IntPtr svc, uint level, ref IntPtr buf, ref int bufSize)
    {
        if (QueryServiceConfig2W(svc, level, buf, bufSize, out int needed)) return true;
        if (needed <= bufSize) return false;
        Marshal.FreeHGlobal(buf);
        bufSize = needed + 1024;
        buf = Marshal.AllocHGlobal(bufSize);
        return QueryServiceConfig2W(svc, level, buf, bufSize, out _);
    }

    private static string[] ReadMultiString(IntPtr p)
    {
        var list = new List<string>();
        if (p == IntPtr.Zero) return [];
        while (true)
        {
            string? s = Marshal.PtrToStringUni(p);
            if (string.IsNullOrEmpty(s)) break;
            list.Add(s);
            p += (s.Length + 1) * 2;
        }
        return list.ToArray();
    }

    private static string? WithService(string name, uint access, Func<IntPtr, string?> action)
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return LastError();
        try
        {
            IntPtr svc = OpenServiceW(scm, name, access);
            if (svc == IntPtr.Zero) return LastError();
            try { return action(svc); }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static string? Start(string name) =>
        WithService(name, SERVICE_START, s => StartServiceW(s, 0, IntPtr.Zero) ? null : LastError());

    public static string? Stop(string name) =>
        WithService(name, SERVICE_STOP, s => ControlService(s, SERVICE_CONTROL_STOP, out _) ? null : LastError());

    public static string? Pause(string name) =>
        WithService(name, SERVICE_PAUSE_CONTINUE, s => ControlService(s, SERVICE_CONTROL_PAUSE, out _) ? null : LastError());

    public static string? Continue(string name) =>
        WithService(name, SERVICE_PAUSE_CONTINUE, s => ControlService(s, SERVICE_CONTROL_CONTINUE, out _) ? null : LastError());

    public static uint QueryState(string name)
    {
        uint state = 0;
        WithService(name, SERVICE_QUERY_STATUS, s =>
        {
            if (QueryServiceStatusEx(s, SC_STATUS_PROCESS_INFO, out var st, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                state = st.dwCurrentState;
            return null;
        });
        return state;
    }

    public static async Task<string?> RestartAsync(string name)
    {
        string? err = Stop(name);
        if (err != null) return err;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(500);
            if (QueryState(name) == 1) return Start(name);
        }
        return "Служба не зупинилася за 30 секунд.";
    }

    /// <summary>startType: 2 = auto, 3 = manual, 4 = disabled.</summary>
    public static string? SetStartType(string name, uint startType, bool delayed) =>
        WithService(name, SERVICE_CHANGE_CONFIG | SERVICE_QUERY_CONFIG, s =>
        {
            if (!ChangeServiceConfigW(s, SERVICE_NO_CHANGE, startType, SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
                return LastError();
            if (startType == 2)
            {
                var info = new SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = delayed ? 1 : 0 };
                if (!ChangeServiceConfig2W(s, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref info)) return LastError();
            }
            return null;
        });
}
