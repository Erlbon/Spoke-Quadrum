using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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

            if (IsProtectedSystemInstallPath(full))
                return true;

            if (dir.StartsWith(@"\\", StringComparison.Ordinal))
            {
                errorMessage = "Quadrum Windows Service cannot be installed from a network/UNC path.";
                return false;
            }

            string normDir = NormalizeDir(dir);
            string? root = Path.GetPathRoot(dir);
            if (string.IsNullOrWhiteSpace(root) || string.Equals(normDir, NormalizeDir(root), StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Quadrum Windows Service cannot be installed directly in a drive root.";
                return false;
            }

            var driveInfo = new DriveInfo(root);
            if (driveInfo.DriveType != DriveType.Fixed || !string.Equals(driveInfo.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Quadrum Windows Service requires a local fixed NTFS drive.";
                return false;
            }

            string[] disallowed =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Path.GetTempPath(),
            };
            foreach (string bad in disallowed)
            {
                if (!string.IsNullOrWhiteSpace(bad) && normDir.StartsWith(NormalizeDir(bad), StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = "Quadrum Windows Service cannot be installed inside a user profile, Temp, or Windows directory.";
                    return false;
                }
            }

            HardenDirectoryAcl(dir);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to secure service directory ACL: {ex.Message}";
            return false;
        }
    }

    private static bool IsProtectedSystemInstallPath(string fullExePath)
    {
        string? dir = Path.GetDirectoryName(fullExePath);
        if (string.IsNullOrWhiteSpace(dir)) return false;
        string normDir = NormalizeDir(dir);
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        return roots.Any(r => !string.IsNullOrWhiteSpace(r) && normDir.StartsWith(NormalizeDir(r), StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeDir(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private static void HardenDirectoryAcl(string installDir)
    {
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        var dirInfo = new DirectoryInfo(installDir);
        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Install directory cannot be a symlink or junction.");

        var sec = dirInfo.GetAccessControl();
        sec.SetOwner(adminsSid);
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            sec.RemoveAccessRuleSpecific(rule);

        sec.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        dirInfo.SetAccessControl(sec);
    }

    public static bool InstallOrUpdateAndStart(string? exePath, out string? errorMessage)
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

        if (!EnsureProtectedServiceInstallDirectory(resolvedExe, out errorMessage))
            return false;

        QuadrumServiceConstants.EnsureProgramDataDirectories();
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
                    WaitForState(svc, SERVICE_STOPPED, 7000);
                }
                if (!DeleteService(svc)) { errorMessage = FormatWin32Error("DeleteService", Marshal.GetLastWin32Error()); return false; }
                return true;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static void EnsureSoftwareSasPolicyEnabled()
    {
        try
        {
            const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
            using var key = Registry.LocalMachine.CreateSubKey(keyPath, writable: true);
            if (key == null) return;
            int current = key.GetValue("SoftwareSASGeneration") is int existing ? existing : 0;
            int desired = current | 1;
            if (desired != current || key.GetValue("SoftwareSASGeneration") == null)
                key.SetValue("SoftwareSASGeneration", desired, RegistryValueKind.DWord);
        }
        catch
        {
        }
    }

    public static int RunCliInstall()
    {
        bool ok = InstallOrUpdateAndStart(Environment.ProcessPath, out string? err);
        QuadrumServiceConstants.AppendLog(ok ? "CLI --install-service succeeded." : $"CLI --install-service failed: {err}");
        return ok ? 0 : 1;
    }

    public static int RunCliUninstall()
    {
        bool ok = UninstallService(out string? err);
        QuadrumServiceConstants.AppendLog(ok ? "CLI --uninstall-service succeeded." : $"CLI --uninstall-service failed: {err}");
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
