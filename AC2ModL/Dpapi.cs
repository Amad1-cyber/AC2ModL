using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AC2ModL;

/// <summary>
/// Windows data protection (DPAPI) for the current Windows user: bytes that only this user on this PC can read back. A saved
/// password is sealed with it, together with "entropy" naming the account, so a sealed value cannot be moved to another account
/// or another PC. No package needed: this calls crypt32 directly.
/// </summary>
internal static class Dpapi
{
    private const int UiForbidden = 0x1; // never pop a Windows prompt

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    public static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, protect: true);

    /// <exception cref="CryptographicException">Not this Windows user, not this PC, wrong entropy, or damaged data.</exception>
    public static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, protect: false);

    private static byte[] Run(byte[] data, byte[] entropy, bool protect)
    {
        var input = Pin(data);
        var extra = Pin(entropy);
        try
        {
            var ok = protect
                ? CryptProtectData(ref input, null, ref extra, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var result)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref extra, IntPtr.Zero, IntPtr.Zero, UiForbidden, out result);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());

            try
            {
                var bytes = new byte[result.Length];
                Marshal.Copy(result.Data, bytes, 0, result.Length);
                return bytes;
            }
            finally { LocalFree(result.Data); }
        }
        finally
        {
            Release(input);
            Release(extra);
        }
    }

    private static DataBlob Pin(byte[] bytes)
    {
        var blob = new DataBlob { Length = bytes.Length, Data = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1)) };
        Marshal.Copy(bytes, 0, blob.Data, bytes.Length);
        return blob;
    }

    private static void Release(DataBlob blob)
    {
        if (blob.Data == IntPtr.Zero) return;
        for (var i = 0; i < blob.Length; i++) Marshal.WriteByte(blob.Data, i, 0); // wipe plaintext before freeing
        Marshal.FreeHGlobal(blob.Data);
    }
}
