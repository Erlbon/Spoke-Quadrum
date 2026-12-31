using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Roda.Common;

namespace Quadrum.Rdp;

/// <summary>
/// The name and password for Remote Desktop, asked for in Windows' own box. With "Remember me" ticked, Windows'
/// Credential Manager keeps them under Quadrum's name for this computer (IronRDP itself never remembers a password).
/// </summary>
internal sealed record RdpSignIn(string User, string Password, bool Remember)
{
    private const int ErrorCancelled = 1223;
    private const uint ErrorLogonFailure = 1326;
    private const uint GenericType = 1;
    private const uint PersistOnThisComputer = 2;
    private const uint PlainPassword = 0x1, RememberBox = 0x2;

    public static RdpSignIn? Saved(string target)
    {
        if (!CredReadW(target, GenericType, 0, out IntPtr found)) return null;
        try
        {
            var saved = Marshal.PtrToStructure<Credential>(found);
            string password = Marshal.PtrToStringUni(saved.Blob, (int)saved.BlobSize / sizeof(char));
            return new RdpSignIn(saved.UserName ?? "", password, Remember: false);
        }
        finally { CredFree(found); }
    }

    /// <summary>Null when the box is cancelled.</summary>
    public static RdpSignIn? Ask(IntPtr owner, string computer, string? user, bool refused)
    {
        var text = new BoxText
        {
            Size = Marshal.SizeOf<BoxText>(),
            Owner = owner,
            Message = RodaLanguage.Text($"These credentials will be used to connect to {computer}."),
            Caption = RodaLanguage.Text("Enter your credentials"),
        };
        uint filledSize = 0;
        CredPackAuthenticationBufferW(0, user ?? "", "", IntPtr.Zero, ref filledSize);
        IntPtr filled = Marshal.AllocCoTaskMem((int)filledSize);
        IntPtr answer = IntPtr.Zero;
        uint answerSize = 0;
        try
        {
            if (!CredPackAuthenticationBufferW(0, user ?? "", "", filled, ref filledSize)) throw new Win32Exception();
            uint package = 0;
            bool remember = false;
            int result = CredUIPromptForWindowsCredentialsW(ref text, refused ? ErrorLogonFailure : 0, ref package,
                filled, filledSize, out answer, out answerSize, ref remember, PlainPassword | RememberBox);
            if (result == ErrorCancelled) return null;
            if (result != 0) throw new Win32Exception(result);

            int userLength = 514, domainLength = 338, passwordLength = 257;
            var name = new StringBuilder(userLength);
            var domain = new StringBuilder(domainLength);
            var password = new StringBuilder(passwordLength);
            if (!CredUnPackAuthenticationBufferW(0, answer, answerSize, name, ref userLength, domain, ref domainLength, password, ref passwordLength))
                throw new Win32Exception();
            return new RdpSignIn(domain.Length > 0 ? $@"{domain}\{name}" : name.ToString(), password.ToString(), remember);
        }
        finally
        {
            Marshal.FreeCoTaskMem(filled);
            if (answer != IntPtr.Zero)
            {
                Marshal.Copy(new byte[answerSize], 0, answer, (int)answerSize);
                Marshal.FreeCoTaskMem(answer);
            }
        }
    }

    public void Save(string target)
    {
        if (Password.Length == 0) return;   // nothing to remember, and it could not be read back
        IntPtr blob = Marshal.StringToCoTaskMemUni(Password);
        try
        {
            var credential = new Credential
            {
                Type = GenericType,
                TargetName = target,
                BlobSize = (uint)(Password.Length * sizeof(char)),
                Blob = blob,
                Persist = PersistOnThisComputer,
                UserName = User,
            };
            CredWriteW(ref credential, 0);   // a PC may forbid saved passwords; then it asks again next time
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public static void Forget(string target) => CredDeleteW(target, GenericType, 0);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BoxText
    {
        public int Size;
        public IntPtr Owner;
        public string Message;
        public string Caption;
        public IntPtr Banner;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);

    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    private static extern int CredUIPromptForWindowsCredentialsW(ref BoxText text, uint error, ref uint package,
        IntPtr filled, uint filledSize, out IntPtr answer, out uint answerSize, ref bool remember, uint flags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredPackAuthenticationBufferW(uint flags, string user, string password, IntPtr packed, ref uint size);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredUnPackAuthenticationBufferW(uint flags, IntPtr packed, uint size, StringBuilder user, ref int userLength,
        StringBuilder domain, ref int domainLength, StringBuilder password, ref int passwordLength);
}
