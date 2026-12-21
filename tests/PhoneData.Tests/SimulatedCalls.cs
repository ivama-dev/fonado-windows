// Minimal test double. Call events are explicitly delivered by TransferChecks.
namespace Linphone;

internal enum CallState { IncomingReceived, OutgoingInit, OutgoingProgress, OutgoingRinging, Connected,
    StreamsRunning, Pausing, Paused, Resuming, PausedByRemote, UpdatedByRemote, Released, End, Error }
internal enum MediaEncryption { SRTP }
internal enum CallDir { Incoming, Outgoing }
internal enum Reason { DoNotDisturb, Busy, Declined }
internal sealed class Address
{
    public string Username { get; set; } = "101";
    public string Domain { get; set; } = "example.invalid";
    public readonly Dictionary<string, string> Headers = [];
    public void SetHeader(string name, string value) => Headers.Add(name, value);
    public void Clean() => Headers.Clear();
}
internal sealed class Factory
{
    public static Factory Instance { get; } = new();
    public Address CreateAddress(string uri) => new();
}
internal sealed class CallParams
{
    public bool ToneIndicationsEnabled { get; set; } = true;
    public bool RingingDisabled { get; private set; }
    public void DisableRinging(bool value) => RingingDisabled = value;
    public readonly Dictionary<string, string> Headers = [];
    public void AddCustomHeader(string name, string value) => Headers.Add(name, value);
    public string? Identity, Privacy;
    public string? GetCustomHeader(string name) => name switch { "P-Asserted-Identity" => Identity, "Privacy" => Privacy, _ => null };
    public bool AudioEnabled, VideoEnabled;
    public AudioDevice? InputAudioDevice, OutputAudioDevice;
    public MediaEncryption MediaEncryption;
}
internal enum AudioDeviceCapabilities { CapabilityRecord, CapabilityPlay }
internal sealed class AudioDevice(string id, AudioDeviceCapabilities role)
{
    public string Id => id;
    public string DeviceName => id;
    public bool UseForRinging;
    public bool HasCapability(AudioDeviceCapabilities capability) => role == capability;
}
internal sealed class Core
{
    public bool HidEnabled { get; set; } = true;
    public bool MicEnabled;
    public string? Ring;
    public bool Testing;
    public AudioDevice? DefaultInputAudioDevice, DefaultOutputAudioDevice;
    public AudioDevice[] ExtendedAudioDevices = [
        new("speaker", AudioDeviceCapabilities.CapabilityPlay), new("mic", AudioDeviceCapabilities.CapabilityRecord),
        new("headset", AudioDeviceCapabilities.CapabilityPlay), new("headset-mic", AudioDeviceCapabilities.CapabilityRecord)];
    public Core()
    {
        DefaultInputAudioDevice = ExtendedAudioDevices[1];
        DefaultOutputAudioDevice = ExtendedAudioDevices[0];
    }
    public Action? OnReload;
    public void ReloadSoundDevices() => OnReload?.Invoke();
    public void StartEchoTester(int rate) => Testing = true;
    public void StopEchoTester() => Testing = false;
    public Action<Call, CallParams>? OnInvite;
    public int Invites;
    public CallParams CreateCallParams(Call? call) => new();
    public bool ReturnNull;
    public Call? InviteAddressWithParams(Address address, CallParams settings)
    {
        Invites++;
        if (ReturnNull) return null;
        var call = new Call { State = CallState.OutgoingInit, InputAudioDevice = settings.InputAudioDevice,
            OutputAudioDevice = settings.OutputAudioDevice };
        call.RemoteAddress.Username = address.Username;
        foreach (var header in address.Headers) call.RemoteAddress.SetHeader(header.Key, header.Value);
        OnInvite?.Invoke(call, settings);
        return call;
    }
    public void RefreshRegisters() { }
}
internal sealed class Call
{
    public CallDir Dir { get; init; }
    public CallParams Params { get; set; } = new();
    public AudioDevice? InputAudioDevice, OutputAudioDevice;
    public bool SpeakerMuted, MicrophoneMuted;
    public CallState State;
    public Address RemoteAddress { get; } = new();
    public CallParams RemoteParams { get; } = new();
    public Call? ReplacedCall => null;
    public Call? TransfererCall => null;
    public bool Terminated;
    public int Transfers, Resumes;
    public double RecordVolume => 0;
    public double PlayVolume => 0;
    public void AcceptWithParams(CallParams settings) { }
    public void Decline(Reason reason) { }
    public void Pause() => State = CallState.Pausing;
    public void Resume() { State = CallState.Resuming; Resumes++; }
    public void Terminate() => Terminated = true;
    public void TransferTo(Address target) => Transfers++;
    public void TransferToAnother(Call target) => Transfers++;
}
