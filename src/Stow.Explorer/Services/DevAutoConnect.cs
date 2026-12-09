using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Stow.Client;

namespace Stow.Explorer.Services;

/// <summary>
/// Development helper that automatically connects Stow.Explorer to a running local StowDB instance
/// or starts the shop sample (Stow.Sample.Shop) as a managed child process that terminates cleanly when Explorer exits.
/// </summary>
public static class DevAutoConnect
{
    private static readonly object _lock = new();
    private static Process? _childProcess;
    private static IntPtr _jobHandle = IntPtr.Zero;

    /// <summary>
    /// Spec 007 R11a.3: connects to the local development server, or says why it did not. Null when connected.
    /// </summary>
    public static async Task<string?> TryConnectAsync(StowApiClient client, ExplorerSession session)
    {
        var handoff = DevHandoff.Read();

        if (handoff is null)
        {
            TryStartDevHost();

            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(200);
                handoff = DevHandoff.Read();
                if (handoff != null) break;
            }
        }

        if (handoff is null)
        {
            return "No local development server announced itself (no dev handoff file). Start one with "
                + "dotnet run --project samples/Stow.Sample.Shop, or connect by hand below.";
        }

        try
        {
            var res = await client.GetWhoAmIAsync(handoff.ServerUrl, handoff.Token);
            if (res.IsSuccess && res.Data != null)
            {
                session.ServerUrl = handoff.ServerUrl;
                session.Token = handoff.Token;
                session.WhoAmI = res.Data;
                session.Touch();
                return null;
            }

            return $"The local server at {handoff.ServerUrl} refused the development token: "
                + (res.Error is { } error ? $"{error.Code}: {error.Message}" : $"it answered {res.StatusCode} with no error body.");
        }
        catch (Exception ex)
        {
            return $"The local server at {handoff.ServerUrl} did not answer ({ex.GetType().Name}: {ex.Message}). "
                + "It may have stopped; start it again, or connect by hand below.";
        }
    }

    private static void TryStartDevHost()
    {
        lock (_lock)
        {
            if (_childProcess != null && !_childProcess.HasExited) return;

            var currentDir = AppDomain.CurrentDomain.BaseDirectory;
            var dir = new DirectoryInfo(currentDir);
            string? sampleProj = null;

            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "samples", "Stow.Sample.Shop", "Stow.Sample.Shop.csproj");
                if (File.Exists(candidate))
                {
                    sampleProj = candidate;
                    break;
                }
                dir = dir.Parent;
            }

            if (sampleProj == null) return;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"run --project \"{sampleProj}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                _childProcess = Process.Start(psi);
                if (_childProcess != null)
                {
                    AttachToJobObject(_childProcess);

                    AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                    {
                        try { if (!_childProcess.HasExited) _childProcess.Kill(true); } catch { }
                    };
                }
            }
            catch
            {
            }
        }
    }

    private static void AttachToJobObject(Process process)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (_jobHandle == IntPtr.Zero)
            {
                _jobHandle = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = 0x2000 // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                };
                var extendedInfo = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                {
                    BasicLimitInformation = info
                };
                int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr extendedInfoPtr = Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.StructureToPtr(extendedInfo, extendedInfoPtr, false);
                    SetInformationJobObject(_jobHandle, 9, extendedInfoPtr, (uint)length);
                }
                finally
                {
                    Marshal.FreeHGlobal(extendedInfoPtr);
                }
            }

            AssignProcessToJobObject(_jobHandle, process.Handle);
        }
        catch
        {
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryLimit;
        public nuint PeakJobMemoryLimit;
    }
}
