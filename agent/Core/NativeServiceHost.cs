using System.Runtime.InteropServices;

namespace TimeSprout.Core;

public static class NativeServiceHost
{
    public const string ServiceName = "TimeSprout";

    private const int SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const int SERVICE_START_PENDING = 0x00000002;
    private const int SERVICE_RUNNING = 0x00000004;
    private const int SERVICE_STOP_PENDING = 0x00000003;
    private const int SERVICE_STOPPED = 0x00000001;
    private const int SERVICE_ACCEPT_STOP = 0x00000001;
    private const int SERVICE_ACCEPT_SHUTDOWN = 0x00000004;
    private const int SERVICE_CONTROL_STOP = 0x00000001;
    private const int SERVICE_CONTROL_SHUTDOWN = 0x00000005;

    private delegate void ServiceMainCallback(int argc, IntPtr argv);
    private delegate void ServiceCtrlHandlerCallback(int control);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRY
    {
        public string? lpServiceName;
        public ServiceMainCallback? lpServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public int dwServiceType;
        public int dwCurrentState;
        public int dwControlsAccepted;
        public int dwWin32ExitCode;
        public int dwServiceSpecificExitCode;
        public int dwCheckPoint;
        public int dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcher([In] SERVICE_TABLE_ENTRY[] lpServiceStartTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandler(string lpServiceName, ServiceCtrlHandlerCallback lpHandlerProc);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr hServiceStatus, ref SERVICE_STATUS lpServiceStatus);

    private static IntPtr _statusHandle;
    private static CancellationTokenSource? _stopCts;
    private static Func<CancellationToken, Task>? _worker;
    private static ServiceMainCallback? _serviceMainKeepAlive;
    private static ServiceCtrlHandlerCallback? _ctrlHandlerKeepAlive;

    public static void Run(Func<CancellationToken, Task> worker)
    {
        _worker = worker;
        _serviceMainKeepAlive = ServiceMain;
        var table = new SERVICE_TABLE_ENTRY[]
        {
            new() { lpServiceName = ServiceName, lpServiceProc = _serviceMainKeepAlive },
            new() { lpServiceName = null, lpServiceProc = null }
        };
        StartServiceCtrlDispatcher(table);
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _ctrlHandlerKeepAlive = ServiceCtrlHandler;
        _statusHandle = RegisterServiceCtrlHandler(ServiceName, _ctrlHandlerKeepAlive);
        if (_statusHandle == IntPtr.Zero) return;

        ReportStatus(SERVICE_START_PENDING, controlsAccepted: 0, waitHint: 3000);
        _stopCts = new CancellationTokenSource();
        ReportStatus(SERVICE_RUNNING, SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN, waitHint: 0);

        try
        {
            if (_worker is not null)
            {
                _worker(_stopCts.Token).GetAwaiter().GetResult();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            ReportStatus(SERVICE_STOPPED, controlsAccepted: 0, waitHint: 0);
        }
    }

    private static void ServiceCtrlHandler(int control)
    {
        if (control is SERVICE_CONTROL_STOP or SERVICE_CONTROL_SHUTDOWN)
        {
            ReportStatus(SERVICE_STOP_PENDING, controlsAccepted: 0, waitHint: 3000);
            try { _stopCts?.Cancel(); } catch { }
        }
    }

    private static void ReportStatus(int state, int controlsAccepted, int waitHint)
    {
        var st = new SERVICE_STATUS
        {
            dwServiceType = SERVICE_WIN32_OWN_PROCESS,
            dwCurrentState = state,
            dwControlsAccepted = controlsAccepted,
            dwWin32ExitCode = 0,
            dwServiceSpecificExitCode = 0,
            dwCheckPoint = 0,
            dwWaitHint = waitHint
        };
        SetServiceStatus(_statusHandle, ref st);
    }
}
