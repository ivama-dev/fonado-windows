using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using StartupTask = global::Windows.ApplicationModel.StartupTask;
using StartupTaskState = global::Windows.ApplicationModel.StartupTaskState;

namespace Fonado.Windows.Desktop;

public sealed record StartupRegistrationState(bool Enabled, bool CanChange, bool RequiresWindowsSettings, string Message);

// Windows owns packaged startup tasks. The Run entry is only for the unpackaged
// desktop build; never change Windows' separate StartupApproved/policy settings.
public sealed class WindowsStartupRegistration
{
    public const string TaskId = "FonadoStartup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Fonado";
    private readonly string command;
    public bool IsPackaged { get; }

    public WindowsStartupRegistration()
    {
        uint length = 0;
        var result = GetCurrentPackageFullName(ref length, IntPtr.Zero);
        IsPackaged = result switch
        {
            122 => true, // ERROR_INSUFFICIENT_BUFFER: a package name exists.
            15700 => false, // APPMODEL_ERROR_NO_PACKAGE.
            _ => throw new Win32Exception(result)
        };
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Der Fonado-Programmpfad ist nicht verfügbar.");
        command = "\"" + Path.GetFullPath(executable) + "\" --startup";
    }

    // Call once for new settings. Later app launches must only read the state,
    // so a choice made in Windows is not silently undone on the next launch.
    public async Task<StartupRegistrationState> InitializeAsync(bool enableDefault)
    {
        if (IsPackaged) return await ReadAsync();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var existing = key?.GetValue(RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (existing is null && enableDefault) return await SetEnabledAsync(true);
            return LocalState(existing);
        }
        catch (Exception ex) when (IsAccessFailure(ex)) { return Unavailable(); }
    }

    public async Task<StartupRegistrationState> ReadAsync()
    {
        try
        {
            if (IsPackaged) return PackagedState((await StartupTask.GetAsync(TaskId)).State);
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return LocalState(key?.GetValue(RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        }
        catch (Exception ex) when (IsAccessFailure(ex)) { return Unavailable(); }
    }

    public async Task<StartupRegistrationState> SetEnabledAsync(bool enabled)
    {
        try
        {
            if (IsPackaged)
            {
                var task = await StartupTask.GetAsync(TaskId);
                if (task.State is StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy or StartupTaskState.EnabledByPolicy)
                    return PackagedState(task.State);
                if (enabled)
                {
                    return task.State == StartupTaskState.Enabled
                        ? PackagedState(task.State)
                        : PackagedState(await task.RequestEnableAsync());
                }
                task.Disable();
                return PackagedState((await StartupTask.GetAsync(TaskId)).State);
            }

            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            var existing = key.GetValue(RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var state = LocalState(existing);
            if (!state.CanChange) return state;
            if (enabled) key.SetValue(RunValue, command, RegistryValueKind.String);
            else if (existing is not null) key.DeleteValue(RunValue, throwOnMissingValue: false);
            return LocalState(key.GetValue(RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        }
        catch (Exception ex) when (IsAccessFailure(ex)) { return Unavailable(); }
    }

    private StartupRegistrationState LocalState(object? value)
    {
        if (value is null) return new(false, true, false, "Fonado startet nicht automatisch mit Windows.");
        if (value is string text && string.Equals(text.Trim(), command, StringComparison.OrdinalIgnoreCase))
            return new(true, true, false, "Für dieses Windows-Konto eingerichtet. Windows kann den Autostart zusätzlich in den Autostart-Einstellungen deaktivieren.");
        return new(false, false, true, "Ein anderer Fonado-Autostarteintrag ist vorhanden. Bitte prüfe ihn in den Windows-Autostart-Einstellungen.");
    }

    private static StartupRegistrationState PackagedState(StartupTaskState state) => state switch
    {
        StartupTaskState.Enabled => new(true, true, false, "Fonado startet automatisch mit Windows."),
        StartupTaskState.Disabled => new(false, true, false, "Fonado startet nicht automatisch mit Windows."),
        StartupTaskState.DisabledByUser => new(false, false, true, "Du hast den Autostart in Windows deaktiviert. Du kannst ihn dort wieder aktivieren."),
        StartupTaskState.DisabledByPolicy => new(false, false, true, "Eine Windows-Richtlinie deaktiviert den Autostart. Bitte wende dich bei Bedarf an deine Administration."),
        StartupTaskState.EnabledByPolicy => new(true, false, true, "Eine Windows-Richtlinie aktiviert den Autostart."),
        _ => Unavailable()
    };

    private static bool IsAccessFailure(Exception exception) => exception is
        UnauthorizedAccessException or SecurityException or IOException or COMException or InvalidOperationException;

    private static StartupRegistrationState Unavailable() => new(false, false, true,
        "Die Autostart-Einstellung konnte nicht gelesen oder geändert werden. Bitte prüfe die Windows-Autostart-Einstellungen.");

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
