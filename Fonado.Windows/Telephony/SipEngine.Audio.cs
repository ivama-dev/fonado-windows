using Linphone;
using System.Text.Json;

namespace Fonado.Windows.Telephony;

public sealed record AudioOption(string Id, string Name);
public sealed record AudioSnapshot(AudioOption[] Inputs, AudioOption[] Outputs, string? InputId,
    string? OutputId, bool InCall, bool Muted, double Level, bool Testing, string Notice);

public sealed partial class SipEngine
{
    private string? preferredInput;
    private string? preferredOutput;
    private bool audioDevicesChanged;
    private long audioTestUntil;
    private string audioNotice = "";
    private static string AudioPreferencesPath => Path.Combine(ExistingInstallation.DataDirectory, "audio.json");

    private void LoadAudioPreferences()
    {
        try
        {
            if (!File.Exists(AudioPreferencesPath)) return;
            var values = JsonSerializer.Deserialize<string?[]>(File.ReadAllText(AudioPreferencesPath));
            if (values is { Length: 2 }) { preferredInput = values[0]; preferredOutput = values[1]; }
        }
        catch { audioNotice = "Die gespeicherte Audioauswahl konnte nicht geladen werden."; }
    }

    private sealed record PullAudio(string InputId, string OutputId);
    private PullAudio? preparedAudio;

    internal Task ValidateCallPullAudioAsync(CancellationToken ct) => Enqueue(() =>
    {
        preparedAudio = null;
        var (input, output) = PreparePullAudio(ct);
        preparedAudio = new(input.Id, output.Id);
    });

    private (AudioDevice Input, AudioDevice Output) PreparePullAudio(CancellationToken ct)
    {
        void CheckIdle()
        {
            ct.ThrowIfCancellationRequested();
            if (!registered || call is not null || consultation is not null || sessions.Count != 0)
                throw new InvalidOperationException();
        }

        CheckIdle();
        StopAudioTest();
        // Reload can itself change the OS defaults. Keep the requested endpoints
        // across both probes, including when Fonado uses the current defaults.
        var inputId = preferredInput ?? core!.DefaultInputAudioDevice?.Id;
        var outputId = preferredOutput ?? core!.DefaultOutputAudioDevice?.Id;
        if (string.IsNullOrEmpty(inputId) || string.IsNullOrEmpty(outputId) ||
            (preparedAudio is { } prior && (prior.InputId != inputId || prior.OutputId != outputId)))
            throw new InvalidOperationException();
        core!.ReloadSoundDevices();
        CheckIdle();
        var devices = core.ExtendedAudioDevices.ToArray();
        var input = devices.FirstOrDefault(d => d.Id == inputId && d.HasCapability(AudioDeviceCapabilities.CapabilityRecord));
        var output = devices.FirstOrDefault(d => d.Id == outputId && d.HasCapability(AudioDeviceCapabilities.CapabilityPlay));
        if (input is null || output is null) throw new InvalidOperationException();
        core.DefaultInputAudioDevice = input;
        core.DefaultOutputAudioDevice = output;
        if (core.DefaultInputAudioDevice?.Id != inputId || core.DefaultOutputAudioDevice?.Id != outputId)
            throw new InvalidOperationException();
        CheckIdle();
        return (input, output);
    }

    private bool CheckPullAudio(Session session)
    {
        if (session.PullDevices is not { } expected) return true;
        if (session.AudioLost) return false;
        var native = session.Native;
        try
        {
            var devices = core!.ExtendedAudioDevices.ToArray();
            if (devices.Any(d => d.Id == expected.InputId && d.HasCapability(AudioDeviceCapabilities.CapabilityRecord)) &&
                devices.Any(d => d.Id == expected.OutputId && d.HasCapability(AudioDeviceCapabilities.CapabilityPlay)) &&
                (native.InputAudioDevice?.Id ?? core.DefaultInputAudioDevice?.Id) == expected.InputId &&
                (native.OutputAudioDevice?.Id ?? core.DefaultOutputAudioDevice?.Id) == expected.OutputId)
                return true;
        }
        catch { /* An unverifiable route must not be used for a private call. */ }
        session.AudioLost = true;
        // Do not call EndAll or select an alternative device. Terminate can
        // synchronously re-enter HandleCallState, so mark the failure first.
        try { native.SpeakerMuted = true; } catch { }
        try { native.MicrophoneMuted = true; } catch { }
        try { native.Terminate(); } catch { }
        CallPullFailed?.Invoke("Das gewählte Audiogerät ist nicht mehr verfügbar. Prüfe das Headset und den Gesprächsstatus am Smartphone.");
        return false;
    }

    private bool ApplyAudioPreferences()
    {
        if (call is not null && sessions.TryGetValue(call, out var current) && current.Pulled)
            return CheckPullAudio(current);
        var devices = core!.ExtendedAudioDevices.ToArray();
        var inputReady = Apply(true, preferredInput);
        var outputReady = Apply(false, preferredOutput);
        return inputReady && outputReady;
        bool Apply(bool input, string? preferred)
        {
            var available = devices.Where(d => d.HasCapability(input ? AudioDeviceCapabilities.CapabilityRecord : AudioDeviceCapabilities.CapabilityPlay)).ToArray();
            var current = input ? core.DefaultInputAudioDevice : core.DefaultOutputAudioDevice;
            var device = available.FirstOrDefault(d => d.Id == preferred)
                ?? available.FirstOrDefault(d => d.Id == current?.Id) ?? available.FirstOrDefault();
            if (device is null) return false;
            if (input) { core.DefaultInputAudioDevice = device; if (call is not null) call.InputAudioDevice = device; if (consultation is not null) consultation.InputAudioDevice = device; }
            else { core.DefaultOutputAudioDevice = device; if (call is not null) call.OutputAudioDevice = device; if (consultation is not null) consultation.OutputAudioDevice = device;
                foreach (var speaker in available) speaker.UseForRinging = speaker.Id == device.Id; }
            return preferred is null || device.Id == preferred;
        }
    }

    public async Task<AudioSnapshot> GetAudioAsync(bool reload = false)
    {
        AudioSnapshot? result = null;
        await Enqueue(() =>
        {
            if (reload) { StopAudioTest(); core!.ReloadSoundDevices(); ApplyAudioPreferences(); }
            var devices = core!.ExtendedAudioDevices.ToArray();
            AudioOption[] Options(AudioDeviceCapabilities capability) => devices.Where(d => d.HasCapability(capability))
                .Select(d => new AudioOption(d.Id, d.DeviceName switch { "Default Capture" => "Windows-Standardmikrofon", "Default Playback" => "Windows-Standardausgabe", _ => d.DeviceName })).DistinctBy(d => d.Id).OrderBy(d => d.Name).ToArray();
            var inputs = Options(AudioDeviceCapabilities.CapabilityRecord);
            var outputs = Options(AudioDeviceCapabilities.CapabilityPlay);
            var input = ControlledCall?.InputAudioDevice ?? core.DefaultInputAudioDevice;
            var output = ControlledCall?.OutputAudioDevice ?? core.DefaultOutputAudioDevice;
            var message = audioNotice;
            if (inputs.Length == 0 || outputs.Length == 0) message = "Kein Mikrofon oder Lautsprecher verfügbar. Bitte ein Gerät verbinden.";
            else if ((preferredInput is not null && !inputs.Any(d => d.Id == preferredInput)) ||
                     (preferredOutput is not null && !outputs.Any(d => d.Id == preferredOutput)))
                message = "Ein gewähltes Gerät fehlt. Bitte verbinde es erneut oder wähle ein anderes Gerät aus.";
            var volume = ControlledCall?.State == CallState.StreamsRunning && !muted ? ControlledCall.RecordVolume : -120;
            var level = double.IsFinite(volume) ? Math.Clamp((volume + 60) / 60.0, 0, 1) : 0;
            result = new(inputs, outputs, input?.Id, output?.Id, call is not null, muted, level, audioTestUntil != 0, message);
        });
        return result!;
    }

    public Task SelectAudioAsync(bool input, string id) => Enqueue(() =>
    {
        StopAudioTest();
        var device = core!.ExtendedAudioDevices.FirstOrDefault(d => d.Id == id && d.HasCapability(
            input ? AudioDeviceCapabilities.CapabilityRecord : AudioDeviceCapabilities.CapabilityPlay))
            ?? throw new InvalidOperationException("Gerät nicht mehr verfügbar.");
        if (input) { core.DefaultInputAudioDevice = device; if (call is not null) call.InputAudioDevice = device; if (consultation is not null) consultation.InputAudioDevice = device; preferredInput = id; }
        else { core.DefaultOutputAudioDevice = device; if (call is not null) call.OutputAudioDevice = device; if (consultation is not null) consultation.OutputAudioDevice = device; preferredOutput = id;
            foreach (var speaker in core.ExtendedAudioDevices.Where(d => d.HasCapability(AudioDeviceCapabilities.CapabilityPlay))) speaker.UseForRinging = speaker.Id == id; }
        // Only a deliberate change in the audio dialog may move a pulled call.
        if (call is not null && sessions.TryGetValue(call, out var session) && session.PullDevices is { } route)
            session.PullDevices = input ? route with { InputId = id } : route with { OutputId = id };
        audioNotice = "";
        var temporary = AudioPreferencesPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AudioPreferencesPath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new[] { preferredInput, preferredOutput }));
            File.Move(temporary, AudioPreferencesPath, true);
        }
        catch { audioNotice = "Die Auswahl gilt jetzt, konnte aber nicht dauerhaft gespeichert werden."; }
    });

    public Task TestAudioAsync(bool start) => Enqueue(() =>
    {
        StopAudioTest();
        if (!start) return;
        if (call is not null) throw new InvalidOperationException();
        try { core!.StartEchoTester(48000); audioTestUntil = Environment.TickCount64 + 15000; }
        catch { core!.StopEchoTester(); throw; }
    });

    private void StopAudioTest()
    {
        if (audioTestUntil == 0) return;
        audioTestUntil = 0;
        try { core?.StopEchoTester(); } catch { audioNotice = "Der Hörtest konnte nicht regulär beendet werden."; }
    }
}
