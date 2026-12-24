using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Quadrum.Service;

/// <summary>
/// Pure Win32 Service Control Manager (SCM) lifecycle manager for <c>QuadrumService</c>
/// (install, start, stop, uninstall, NTFS ACL hardening, crash recovery, and Software SAS policy).
/// Adapted from MIT-licensed OpenUU's <c>WindowsServiceManager.cs</c> (cards 2575D, 2911A).
/// </summary>
public static class QuadrumServiceManager
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;

    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_AUTO_START = 0x00000002;
    private const uint SERVICE_ERROR_NORMAL = 0x00000001;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;

    internal const uint SERVICE_STOPPED = 0x00000001;
    internal const uint SERVICE_START_PENDING = 0x00000002;
    internal const uint SERVICE_STOP_PENDING = 0x00000003;
    internal const uint SERVICE_RUNNING = 0x00000004;

    private const uint SERVICE_CONFIG_DESCRIPTION = 1;
    private const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;
    private const int SC_ACTION_RESTART = 1;

    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SERVICE_STATUS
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
    private struct SERVICE_DESCRIPTIONW
    {
        public IntPtr lpDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SC_ACTION
    {
        public int Type;
        public uint Delay;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_FAILURE_ACTIONSW
    {
        public uint dwResetPeriod;
        public IntPtr lpRebootMsg;
        public IntPtr lpCommand;
        public uint cActions;
        public IntPtr lpsaActions;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateServiceW(
        IntPtr hSCManager, string lpServiceName, string lpDisplayName, uint dwDesiredAccess,
        uint dwServiceType, uint dwStartType, uint dwErrorControl, string lpBinaryPathName,
        string? lpLoadOrderGroup, IntPtr lpdwTagId, string? lpDependencies,
        string? lpServiceStartName, string? lpPassword);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(
        IntPtr hService, uint dwServiceType, uint dwStartType, uint dwErrorControl,
        string? lpBinaryPathName, string? lpLoadOrderGroup, IntPtr lpdwTagId,
        string? lpDependencies, string? lpServiceStartName, string? lpPassword, string? lpDisplayName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig2W(IntPtr hService, uint dwInfoLevel, IntPtr lpInfo);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    public static bool EnsureProtectedServiceInstallDirectory(string exePath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            string full = Path.GetFullPath(exePath);
            string? dir = Path.GetDirectoryName(full);
            if (string.IsNullOrWhiteSpace(dir))
            {
                errorMessage = $"Invalid executable directory: {exePath}";
                return false;
            }

            string? parent = Path.GetDirectoryName(dir);
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            };
            // Elsewhere an ordinary user may be able to rename a parent folder and put their own Quadrum.exe in its place.
            if (!roots.Contains(parent, StringComparer.OrdinalIgnoreCase))
            {
                errorMessage = $@"The Quadrum service runs as SYSTEM, so Quadrum must be in its own folder directly in Program Files, for example {roots[0]}\Spoke-Quadrum. It is now in {dir}.";
                return false;
            }

            ServiceFolderSecurity.ResetToInherited(new DirectoryInfo(dir), ServiceFolderSecurity.Administrators);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to secure service directory ACL: {ex.Message}";
            return false;
        }
    }

    /// <summary>Installs the service and starts it. <paramref name="port"/> is saved in host-config.json; 0 keeps the port there.</summary>
    public static bool InstallOrUpdateAndStart(string? exePath, int port, out string? errorMessage)
    {
        errorMessage = null;
        string resolvedExe = !string.IsNullOrWhiteSpace(exePath)
            ? exePath.Trim()
            : (Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Quadrum.exe"));
        if (!File.Exists(resolvedExe))
        {
            errorMessage = $"Executable not found: {resolvedExe}";
            return false;
        }

        try
        {
            QuadrumServiceConstants.EnsureProgramDataDirectories();
        }
        catch (Exception ex)
        {
            errorMessage = $"Could not secure {QuadrumServiceConstants.ProgramDataDir}: {ex.Message}";
            return false;
        }

        if (!EnsureProtectedServiceInstallDirectory(resolvedExe, out errorMessage))
            return false;

        if (port != 0)
        {
            try
            {
                // A service that runs already reads the file only when it starts.
                if (QuadrumHostConfigStore.SetPort(QuadrumServiceConstants.HostConfigPath, port) && !StopService(9000, out errorMessage))
                    return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errorMessage = $"Could not save port {port} in {QuadrumServiceConstants.HostConfigPath}: {ex.Message}";
                return false;
            }
        }

        EnsureSoftwareSasPolicyEnabled();

        string binaryCmd = $"\"{resolvedExe}\" --service";
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
        {
            errorMessage = FormatWin32Error("OpenSCManager", Marshal.GetLastWin32Error());
            return false;
        }

        try
        {
            IntPtr svc = OpenServiceW(scm, QuadrumServiceConstants.ServiceName, SERVICE_ALL_ACCESS);
            bool existed = svc != IntPtr.Zero;

            if (!existed)
            {
                svc = CreateServiceW(
                    scm,
                    QuadrumServiceConstants.ServiceName,
                    QuadrumServiceConstants.ServiceDisplayName,
                    SERVICE_ALL_ACCESS,
                    SERVICE_WIN32_OWN_PROCESS,
                    SERVICE_AUTO_START,
                    SERVICE_ERROR_NORMAL,
                    binaryCmd,
                    null, IntPtr.Zero, null, null, null);
                if (svc == IntPtr.Zero)
                {
                    errorMessage = FormatWin32Error("CreateService", Marshal.GetLastWin32Error());
                    return false;
                }
            }

            try
            {
                if (existed)
                {
                    if (!ChangeServiceConfigW(
                            svc, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                            binaryCmd, null, IntPtr.Zero, null, "LocalSystem", null, QuadrumServiceConstants.ServiceDisplayName))
                    {
                        errorMessage = FormatWin32Error("ChangeServiceConfig", Marshal.GetLastWin32Error());
                        return false;
                    }
                }

                ConfigureServiceMetadata(svc);

                if (!StartServiceW(svc, 0, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_ALREADY_RUNNING)
                    {
                        errorMessage = FormatWin32Error("StartService", err);
                        return false;
                    }
                }

                if (!WaitForState(svc, SERVICE_RUNNING, 9000))
                {
                    errorMessage = "Timed out waiting for QuadrumService to enter RUNNING state.";
                    return false;
                }
                return true;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static bool StartExistingService(out string? errorMessage)
    {
        errorMessage = null;
        EnsureSoftwareSasPolicyEnabled();

        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) { errorMessage = FormatWin32Error("OpenSCManager", Marshal.GetLastWin32Error()); return false; }

        try
        {
            IntPtr svc = OpenServiceW(scm, QuadrumServiceConstants.ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) { errorMessage = FormatWin32Error("OpenService", Marshal.GetLastWin32Error()); return false; }
            try
            {
                if (!StartServiceW(svc, 0, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_ALREADY_RUNNING) { errorMessage = FormatWin32Error("StartService", err); return false; }
                }
                if (!WaitForState(svc, SERVICE_RUNNING, 9000)) { errorMessage = "Timed out waiting for QuadrumService to start."; return false; }
                return true;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static bool StopService(int timeoutMs, out string? errorMessage)
    {
        errorMessage = null;
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) { errorMessage = FormatWin32Error("OpenSCManager", Marshal.GetLastWin32Error()); return false; }

        try
        {
            IntPtr svc = OpenServiceW(scm, QuadrumServiceConstants.ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_SERVICE_DOES_NOT_EXIST) return true;
                errorMessage = FormatWin32Error("OpenService", err);
                return false;
            }
            try
            {
                if (QueryServiceStatus(svc, out var st) && st.dwCurrentState == SERVICE_STOPPED) return true;
                if (!ControlService(svc, SERVICE_CONTROL_STOP, out _))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_NOT_ACTIVE) { errorMessage = FormatWin32Error("ControlService", err); return false; }
                }
                if (!WaitForState(svc, SERVICE_STOPPED, timeoutMs)) { errorMessage = "Timed out waiting for QuadrumService to stop."; return false; }
                return true;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static bool UninstallService(out string? errorMessage)
    {
        errorMessage = null;
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero) { errorMessage = FormatWin32Error("OpenSCManager", Marshal.GetLastWin32Error()); return false; }

        try
        {
            IntPtr svc = OpenServiceW(scm, QuadrumServiceConstants.ServiceName, SERVICE_ALL_ACCESS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_SERVICE_DOES_NOT_EXIST) return true;
                errorMessage = FormatWin32Error("OpenService", err);
                return false;
            }
            try
            {
                if (QueryServiceStatus(svc, out var st) && st.dwCurrentState != SERVICE_STOPPED)
                {
                    ControlService(svc, SERVICE_CONTROL_STOP, out _);
                    if (!WaitForState(svc, SERVICE_STOPPED, 7000)) { errorMessage = "Timed out waiting for QuadrumService to stop."; return false; }
                }
                if (!DeleteService(svc)) { errorMessage = FormatWin32Error("DeleteService", Marshal.GetLastWin32Error()); return false; }
                return true;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private const string SasPolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string SasPolicyValue = "SoftwareSASGeneration";

    public static void EnsureSoftwareSasPolicyEnabled()
    {
        try
        {
            if (!QuadrumServiceConstants.IsProgramDataPrivate()) return;
            using var key = Registry.LocalMachine.CreateSubKey(SasPolicyKey, writable: true);
            EnableSasPolicy(key, QuadrumServiceConstants.PreviousSasPolicyPath);
        }
        catch
        {
        }
    }

    /// <summary>Lets services send Ctrl+Alt+Del, and first writes down what the policy was (empty when it was not set).</summary>
    internal static void EnableSasPolicy(RegistryKey key, string previousPath)
    {
        int? current = key.GetValue(SasPolicyValue) as int?;
        int desired = (current ?? 0) | 1;
        if (desired == current) return;
        File.WriteAllText(previousPath, current?.ToString() ?? "");
        key.SetValue(SasPolicyValue, desired, RegistryValueKind.DWord);
    }

    /// <summary>Puts the policy back, unless Quadrum never changed it or someone has changed it since.</summary>
    internal static void RestoreSasPolicy(RegistryKey key, string previousPath)
    {
        if (!File.Exists(previousPath)) return;
        int? previous = int.TryParse(File.ReadAllText(previousPath), out int value) ? value : null;
        if (key.GetValue(SasPolicyValue) as int? != ((previous ?? 0) | 1)) return;
        if (previous == null) key.DeleteValue(SasPolicyValue);
        else key.SetValue(SasPolicyValue, previous.Value, RegistryValueKind.DWord);
    }

    /// <summary>Puts the policy back and deletes the PIN, certificate and logs.</summary>
    private static bool RemoveServiceTraces(out string? errorMessage)
    {
        errorMessage = null;
        if (!Directory.Exists(QuadrumServiceConstants.ProgramDataDir)) return true;
        try
        {
            // Someone else could have changed what is in there, or put in a link that leads the deletion elsewhere.
            if (!QuadrumServiceConstants.IsProgramDataPrivate())
                throw new InvalidOperationException("other users can change the folder. Delete it yourself.");
            using (var key = Registry.LocalMachine.CreateSubKey(SasPolicyKey, writable: true))
                RestoreSasPolicy(key, QuadrumServiceConstants.PreviousSasPolicyPath);
            Directory.Delete(QuadrumServiceConstants.ProgramDataDir, recursive: true);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"The service is removed, but not {QuadrumServiceConstants.ProgramDataDir}: {ex.Message}";
            return false;
        }
    }

    public static int RunCliInstall(int port)
    {
        bool ok = InstallOrUpdateAndStart(Environment.ProcessPath, port, out string? err);
        QuadrumServiceConstants.AppendLog(ok ? "CLI --install-service succeeded." : $"CLI --install-service failed: {err}");
        if (!ok) Console.Error.WriteLine(err);
        return ok ? 0 : 1;
    }

    public static int RunCliUninstall()
    {
        bool ok = UninstallService(out string? err) && RemoveServiceTraces(out err);
        if (!ok)
        {
            QuadrumServiceConstants.AppendLog($"CLI --uninstall-service failed: {err}");
            Console.Error.WriteLine(err);
        }
        return ok ? 0 : 1;
    }

    public static int RunCliStart()
    {
        bool ok = StartExistingService(out string? err);
        QuadrumServiceConstants.AppendLog(ok ? "CLI --start-service succeeded." : $"CLI --start-service failed: {err}");
        return ok ? 0 : 1;
    }

    public static int RunCliStop()
    {
        bool ok = StopService(8000, out string? err);
        QuadrumServiceConstants.AppendLog(ok ? "CLI --stop-service succeeded." : $"CLI --stop-service failed: {err}");
        return ok ? 0 : 1;
    }

    private static void ConfigureServiceMetadata(IntPtr svc)
    {
        IntPtr descPtr = IntPtr.Zero;
        IntPtr descStructPtr = IntPtr.Zero;
        try
        {
            descPtr = Marshal.StringToHGlobalUni(QuadrumServiceConstants.ServiceDescription);
            var desc = new SERVICE_DESCRIPTIONW { lpDescription = descPtr };
            descStructPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SERVICE_DESCRIPTIONW>());
            Marshal.StructureToPtr(desc, descStructPtr, false);
            ChangeServiceConfig2W(svc, SERVICE_CONFIG_DESCRIPTION, descStructPtr);
        }
        catch { }
        finally
        {
            if (descStructPtr != IntPtr.Zero) Marshal.FreeHGlobal(descStructPtr);
            if (descPtr != IntPtr.Zero) Marshal.FreeHGlobal(descPtr);
        }

        IntPtr actionsPtr = IntPtr.Zero;
        IntPtr failStructPtr = IntPtr.Zero;
        try
        {
            var actions = new[]
            {
                new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 3000 },
                new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 5000 },
                new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 10000 },
            };
            int actionSize = Marshal.SizeOf<SC_ACTION>();
            actionsPtr = Marshal.AllocHGlobal(actionSize * actions.Length);
            for (int i = 0; i < actions.Length; i++)
                Marshal.StructureToPtr(actions[i], IntPtr.Add(actionsPtr, i * actionSize), false);

            var fail = new SERVICE_FAILURE_ACTIONSW
            {
                dwResetPeriod = 86400,
                cActions = (uint)actions.Length,
                lpsaActions = actionsPtr,
            };
            failStructPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SERVICE_FAILURE_ACTIONSW>());
            Marshal.StructureToPtr(fail, failStructPtr, false);
            ChangeServiceConfig2W(svc, SERVICE_CONFIG_FAILURE_ACTIONS, failStructPtr);
        }
        catch { }
        finally
        {
            if (failStructPtr != IntPtr.Zero) Marshal.FreeHGlobal(failStructPtr);
            if (actionsPtr != IntPtr.Zero) Marshal.FreeHGlobal(actionsPtr);
        }
    }

    private static bool WaitForState(IntPtr svc, uint desiredState, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (QueryServiceStatus(svc, out var st) && st.dwCurrentState == desiredState)
                return true;
            Thread.Sleep(150);
        }
        return QueryServiceStatus(svc, out var finalSt) && finalSt.dwCurrentState == desiredState;
    }

    private static string FormatWin32Error(string op, int win32) =>
        $"{op} failed (Win32 {win32}): {new Win32Exception(win32).Message}";
}
