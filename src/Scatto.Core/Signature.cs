using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Scatto.Core;

public enum SignatureState { None, Valid, Broken }

/// <summary>La firma digitale dentro un programma, controllata da Windows senza usare la rete.</summary>
public static class Signature
{
    public static (string? Signer, SignatureState State) Of(string path)
    {
        string? signer;
        try
        {
#pragma warning disable SYSLIB0057 // per i programmi firmati non c'è un'alternativa
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        catch (CryptographicException) { return (null, SignatureState.None); }
        const int badDigest = unchecked((int)0x80096010);
        return Verify(path) switch { 0 => (signer, SignatureState.Valid), badDigest => (signer, SignatureState.Broken), _ => (null, SignatureState.None) };
    }

    static int Verify(string path)
    {
        const uint noUi = 2, aFile = 1, noRevocation = 0x10, cacheOnly = 0x1000;
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var file = new FileInfoData { Size = Marshal.SizeOf<FileInfoData>(), Path = path };
        var pointer = Marshal.AllocHGlobal(file.Size);
        Marshal.StructureToPtr(file, pointer, false);
        try
        {
            var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), Ui = noUi, Choice = aFile, File = pointer, Flags = noRevocation | cacheOnly };
            return WinVerifyTrust(-1, ref action, ref data);
        }
        finally
        {
            Marshal.DestroyStructure<FileInfoData>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoData { public int Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public int Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Choice; public IntPtr File;
        public uint State; public IntPtr StateData, Url; public uint Flags, Context; public IntPtr Settings;
    }

    [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
