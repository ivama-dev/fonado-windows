using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Fonado.Windows.Telephony;

// A one-shot check on the SIP worker. Inspect running capture streams, never audio
// samples or volume levels. Playback alone could just be a Teams chat notification.
internal static class TeamsCallDetector
{
    internal static bool IsActive()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return HasTeamsCapture(); }
        catch { return false; } // Detection must never disrupt call delivery.
    }

    internal static bool IsTeamsProcess(uint processId, IReadOnlyDictionary<uint, (string Name, uint Parent)> processes)
    {
        // WebView2 also hosts unrelated applications. Only follow a chain of
        // WebView2 processes to a Teams host, bounded in case of recycled PIDs.
        for (var depth = 0; depth < 16 && processId != 0; depth++)
        {
            if (!processes.TryGetValue(processId, out var process)) return false;
            if (string.Equals(process.Name, "ms-teams.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(process.Name, "msteams.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(process.Name, "Teams.exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.Equals(process.Name, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return false;
            processId = process.Parent;
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    private static bool HasTeamsCapture()
    {
        const int eCapture = 1;
        const uint deviceStateActive = 1;
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? devices = null;
        Dictionary<uint, (string Name, uint Parent)>? processes = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.EnumAudioEndpoints(eCapture, deviceStateActive, out devices);
            devices.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                IAudioSessionManager2? manager = null;
                IAudioSessionEnumerator? sessions = null;
                try
                {
                    devices.Item(i, out device);
                    var iid = typeof(IAudioSessionManager2).GUID;
                    const uint clsctxInprocServer = 1;
                    device.Activate(ref iid, clsctxInprocServer, 0, out manager);
                    manager.GetSessionEnumerator(out sessions);
                    sessions.GetCount(out var sessionCount);
                    for (int j = 0; j < sessionCount; j++)
                    {
                        var pid = ActiveProcessId(sessions, j);
                        if (pid != 0 && IsTeamsProcess(pid, processes ??= ReadProcesses())) return true;
                    }
                }
                catch (COMException) { /* An endpoint may disappear during enumeration. */ }
                finally { Release(sessions); Release(manager); Release(device); }
            }
            return false;
        }
        finally { Release(devices); Release(enumerator); }
    }

    [SupportedOSPlatform("windows")]
    private static uint ActiveProcessId(IAudioSessionEnumerator sessions, int index)
    {
        const int audioSessionStateActive = 1;
        IAudioSessionControl? control = null;
        try
        {
            sessions.GetSession(index, out control);
            control.GetState(out var state);
            if (state != audioSessionStateActive || control is not IAudioSessionControl2 details) return 0;
            details.GetProcessId(out var pid);
            return pid;
        }
        catch (COMException) { return 0; } // Session ended.
        finally { Release(control); } // The two interface views share one RCW.
    }

    [SupportedOSPlatform("windows")]
    private static void Release(object? value)
    {
        if (value is not null) Marshal.ReleaseComObject(value);
    }

    private static Dictionary<uint, (string Name, uint Parent)> ReadProcesses()
    {
        const uint th32csSnapProcess = 2;
        var result = new Dictionary<uint, (string, uint)>();
        using var snapshot = CreateToolhelp32Snapshot(th32csSnapProcess, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) return result;
        do { result[entry.Id] = (entry.Name, entry.Parent); }
        while (Process32NextW(snapshot, ref entry));
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint DefaultHeap;
        public uint ModuleId, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);

    // mmdeviceapi.h / audiopolicy.h. Include inherited slots up to the final
    // method we call. COM interop translates failing HRESULTs into exceptions.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, uint context, nint parameters, out IAudioSessionManager2 manager);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(nint id, uint flags, out nint control);
        void GetSimpleAudioVolume(nint id, uint flags, out nint volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl control);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        void GetState(out int state);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName(out nint name);
        void SetDisplayName(nint name, nint context);
        void GetIconPath(out nint path);
        void SetIconPath(nint path, nint context);
        void GetGroupingParam(out Guid group);
        void SetGroupingParam(ref Guid group, nint context);
        void RegisterAudioSessionNotification(nint callback);
        void UnregisterAudioSessionNotification(nint callback);
        void GetSessionIdentifier(out nint id);
        void GetSessionInstanceIdentifier(out nint id);
        void GetProcessId(out uint pid);
    }
}
