// SPDX-License-Identifier: GPL-2.0-or-later
// Windows DPAPI, current user scope. No plaintext credential file, external
// package dependency, machine-wide key, or UI prompt from the crypto API.
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TJ.RemoteAccess.Lab;

internal static class LabSavedPasswordProtection
{
    internal const int MaxCiphertextCharacters = 4096;
    private const int UiForbidden = 1;
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { internal int Length; internal IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description,
        ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description,
        ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr data);

    private static byte[] Transform(byte[] input, string scope, bool encrypt)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Saved passwords require Windows DPAPI.");
        byte[] entropy = SHA256.HashData(Encoding.UTF8.GetBytes("TJRA.Viewer.Password.v1\n" + scope));
        GCHandle inputPin = default, entropyPin = default;
        Blob output = default;
        try
        {
            inputPin = GCHandle.Alloc(input, GCHandleType.Pinned);
            entropyPin = GCHandle.Alloc(entropy, GCHandleType.Pinned);
            var data = new Blob { Length = input.Length, Data = inputPin.AddrOfPinnedObject() };
            var context = new Blob { Length = entropy.Length, Data = entropyPin.AddrOfPinnedObject() };
            bool ok = encrypt ?
                CryptProtectData(ref data, "TJ.RemoteAccess", ref context, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output) :
                CryptUnprotectData(ref data, IntPtr.Zero, ref context, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok || output.Data == IntPtr.Zero || output.Length <= 0 ||
                output.Length > (encrypt ? MaxCiphertextCharacters : 256))
                throw new CryptographicException("Saved password could not be protected or opened for this Windows user and server identity.");
            byte[] result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                if (output.Length > 0 && output.Length <= MaxCiphertextCharacters)
                    Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
                _ = LocalFree(output.Data);
            }
            if (inputPin.IsAllocated) inputPin.Free();
            if (entropyPin.IsAllocated) entropyPin.Free();
            CryptographicOperations.ZeroMemory(entropy);
        }
    }

    internal static string Protect(string password, string scope)
    {
        if (!LabWire.ValidPassword(password) || string.IsNullOrEmpty(scope))
            throw new InvalidDataException("Enter a valid server password (6..128 printable characters).");
        byte[] plain = Encoding.UTF8.GetBytes(password);
        try
        {
            byte[] cipher = Transform(plain, scope, encrypt: true);
            try
            {
                string value = Convert.ToBase64String(cipher);
                if (value.Length > MaxCiphertextCharacters)
                    throw new CryptographicException("Protected password exceeds storage limit.");
                return value;
            }
            finally { CryptographicOperations.ZeroMemory(cipher); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal static string Unprotect(string value, string scope)
    {
        if (string.IsNullOrEmpty(scope) || value.Length is <1 or >MaxCiphertextCharacters)
            throw new CryptographicException("Invalid protected password.");
        byte[] cipher = Convert.FromBase64String(value);
        try
        {
            byte[] plain = Transform(cipher, scope, encrypt: false);
            try
            {
                string password = new UTF8Encoding(false, true).GetString(plain);
                if (!LabWire.ValidPassword(password))
                    throw new CryptographicException("Saved password is invalid.");
                return password;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        finally { CryptographicOperations.ZeroMemory(cipher); }
    }
}

// Never include a secret (or ciphertext) in logs or diagnostics.
internal sealed class LabSavedPassword(string scope, string ciphertext, string password)
{
    internal string Scope { get; } = scope;
    internal string Ciphertext { get; } = ciphertext;
    internal string Password { get; } = password;
    public override string ToString() => "[saved password]";
}
