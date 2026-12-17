using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace WalkingPad;

internal static class UpdateCredentials
{
    private const uint Generic = 1;
    private const uint LocalMachine = 2;
    private const int NotFound = 1168;

    internal static bool IsFineGrainedToken(string token) =>
        Regex.IsMatch(token, @"\Agithub_pat_[A-Za-z0-9_-]{20,250}\z");

    internal static string? Read(string repository)
    {
        if (!CredRead(Key(repository), Generic, 0, out nint handle))
        {
            if (Marshal.GetLastWin32Error() == NotFound) return null;
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(handle);
            if (credential.BlobSize is 0 or > 1024 || credential.Blob == 0) return null;
            string? token = Marshal.PtrToStringUni(credential.Blob, (int)credential.BlobSize / 2);
            return token is not null && IsFineGrainedToken(token) ? token : null;
        }
        finally { CredFree(handle); }
    }

    internal static void Save(string repository, string token)
    {
        if (!IsFineGrainedToken(token)) throw new ArgumentException("Le jeton doit être un jeton GitHub précis (github_pat_…).");
        nint buffer = Marshal.StringToCoTaskMemUni(token);
        try
        {
            var credential = new Credential
            {
                TargetName = Key(repository), Type = Generic, Persist = LocalMachine, UserName = "GitHub",
                Blob = buffer, BlobSize = (uint)(token.Length * 2)
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(buffer); }
    }

    internal static void Remove(string repository)
    {
        if (!CredDelete(Key(repository), Generic, 0) && Marshal.GetLastWin32Error() != NotFound)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static string Key(string repository) => "WalkingPad/GitHub/" + repository.ToLowerInvariant();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public string? Comment;
        public FILETIME LastWritten;
        public uint BlobSize;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes;
        public string? TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint credential);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint credential);
}
