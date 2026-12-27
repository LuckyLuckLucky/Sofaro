using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>The credential store of Windows. Entries belong to this user on this PC, and all of Sofaro's begin with "Sofaro/".</summary>
public sealed class CredentialStore : ISecretStore
{
    private const string Prefix = "Sofaro/";
    private const int Generic = 1, ThisPc = 2, LargestValue = 2560;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags, Type;
        public nint TargetName, Comment;
        public long LastWritten;
        public int BlobSize;
        public nint Blob;
        public int Persist, AttributeCount;
        public nint Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CredReadW(string target, int type, int flags, out nint credential);
    [DllImport("advapi32", SetLastError = true, ExactSpelling = true)]
    private static extern bool CredWriteW(in Credential credential, int flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32")]
    private static extern void CredFree(nint credential);

    private static string Target(string name) =>
        name.Length is > 0 and < 200 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? Prefix + name : throw new ArgumentException("Not a name of a key", nameof(name));

    public string? Read(string name)
    {
        if (!CredReadW(Target(name), Generic, 0, out var found)) return null;
        try
        {
            var entry = Marshal.PtrToStructure<Credential>(found);
            return entry.BlobSize is > 0 and <= LargestValue && entry.BlobSize % 2 == 0 ? Marshal.PtrToStringUni(entry.Blob, entry.BlobSize / 2) : null;
        }
        finally { CredFree(found); }
    }

    // The messages name an error number only.
    public void Write(string name, string value)
    {
        var target = Target(name);
        var bytes = Encoding.Unicode.GetBytes(value);
        if (bytes.Length is 0 or > LargestValue) throw new ArgumentException("Empty or too long", nameof(value));
        nint at = Marshal.StringToHGlobalUni(target), user = Marshal.StringToHGlobalUni("Sofaro"), blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            if (!CredWriteW(new Credential { Type = Generic, TargetName = at, BlobSize = bytes.Length, Blob = blob, Persist = ThisPc, UserName = user }, 0))
                throw new Win32Exception();
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(user);
            Marshal.FreeHGlobal(at);
        }
    }

    public bool Delete(string name) => CredDeleteW(Target(name), Generic, 0);
}
