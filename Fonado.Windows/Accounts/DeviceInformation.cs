using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;

namespace Fonado.Windows.Accounts;

internal sealed record DeviceInformation(string OsVersion, string Hostname, string AppVersion)
{
    public const string Platform = "windows";
    public const string Name = "Fonado auf Windows";
    public const string Type = "desktop_app";

    public static DeviceInformation Current() => Create(Environment.OSVersion.Version.ToString(),
        Environment.MachineName, Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "");

    internal static DeviceInformation Create(string osVersion, string hostname, string appVersion) =>
        new(Text(osVersion), Text(hostname), Text(appVersion));

    internal static string Text(string? value)
    {
        var result = new StringBuilder();
        foreach (var rune in (value ?? "").EnumerateRunes().Where(r =>
                     Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format)).Take(80))
            result.Append(rune.ToString());
        return result.ToString().Trim();
    }
}

public sealed partial class PersonalDevice
{
    [JsonIgnore] public bool IsRetired => RetiredAt is > 0 || ActivityStatus == "retired";
    [JsonIgnore] public string DisplayLabel => Name + (IsRetired ? " (abgemeldet)" : Enabled == false ? " (deaktiviert)" : "");
    [JsonIgnore] public string InformationLabel
    {
        get
        {
            var parts = new List<string>();
            var platform = Platform switch
            {
                "windows" => "Windows", "macos" => "macOS", "ios" => "iOS", "android" => "Android",
                "linux" => "Linux", "browser" => "Browser", _ => ""
            };
            if (platform.Length > 0) parts.Add(platform + (DeviceInformation.Text(OsVersion) is { Length: > 0 } version ? " " + version : ""));
            if (DeviceInformation.Text(Hostname) is { Length: > 0 } hostname) parts.Add(hostname);
            if (DeviceInformation.Text(AppVersion) is { Length: > 0 } appVersion) parts.Add("Fonado " + appVersion);
            if (LastActiveAt is >= 0 and <= 253402300799)
                parts.Add("Zuletzt aktiv: " + DateTimeOffset.FromUnixTimeSeconds(LastActiveAt.Value).ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
            else parts.Add("Letzte Aktivität noch nicht erfasst");
            if (platform.Length == 0 && string.IsNullOrWhiteSpace(Hostname) && string.IsNullOrWhiteSpace(AppVersion))
                parts.Insert(0, "Geräteinformationen noch nicht erfasst");
            if (IsRetired) parts.Add("Abgemeldet – erneute Anmeldung erforderlich");
            return string.Join(" · ", parts);
        }
    }
}
