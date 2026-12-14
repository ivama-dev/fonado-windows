using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Fonado.Windows.Accounts;

internal interface ISessionVault
{
    bool TryWrite(Guid id, byte[] bytes);
    byte[] Read(Guid id);
    void Delete(Guid id);
}

// Only Fonado device grants. No password, SIP configuration, other targets or enumeration.
internal sealed class WindowsSessionVault : ISessionVault
{
    private const uint Generic = 1;
    // CRED_PERSIST_LOCAL_MACHINE: persists across logons of this user on this PC.
    // This is a Credential Manager value, not DPAPI's machine-wide protection flag.
    private const uint LocalToCurrentUser = 2;
    private const int MaxSize = 5 * 512;
    private const int NotFound = 1168;
    internal int WriteError { get; private set; }
    private static string Target(Guid id) => "Fonado.Windows.Session." + id.ToString("N");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint Size;
        public IntPtr Data;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, Alias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    public bool TryWrite(Guid id, byte[] bytes)
    {
        if (bytes.Length is < 1 or > MaxSize) return false;
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var value = new Credential
            {
                Type = Generic, TargetName = Target(id), UserName = "Fonado",
                Data = pin.AddrOfPinnedObject(), Size = (uint)bytes.Length, Persist = LocalToCurrentUser
            };
            var written = CredWrite(ref value, 0);
            WriteError = written ? 0 : Marshal.GetLastPInvokeError();
            return written;
        }
        finally { pin.Free(); }
    }

    public byte[] Read(Guid id)
    {
        if (!CredRead(Target(id), Generic, 0, out var buffer))
            throw new CryptographicException(Marshal.GetLastPInvokeError());
        try
        {
            var value = Marshal.PtrToStructure<Credential>(buffer);
            if (value.Type != Generic || value.Size is 0 or > MaxSize || value.Data == IntPtr.Zero)
                throw new InvalidDataException();
            var bytes = new byte[value.Size];
            Marshal.Copy(value.Data, bytes, 0, bytes.Length);
            Marshal.Copy(new byte[bytes.Length], 0, value.Data, bytes.Length);
            return bytes;
        }
        finally { CredFree(buffer); }
    }

    public void Delete(Guid id)
    {
        if (!CredDelete(Target(id), Generic, 0) && Marshal.GetLastPInvokeError() != NotFound)
            throw new IOException("Windows konnte den Fonado-Eintrag nicht entfernen.");
    }
}
