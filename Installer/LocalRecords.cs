// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace TouchpanelDirect.Setup;

internal static class LocalRecords
{
    internal static string Extension => OperatingSystem.IsMacOS() ? ".sealed" : ".dpapi";

    internal static void Save(string path, byte[] plaintext)
    {
        try
        {
            byte[] data;
            if (OperatingSystem.IsWindows())
                data = ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser);
            else if (OperatingSystem.IsMacOS())
            {
                var key = MacRecordKey.Read(create: true);
                try { data = Seal(path, plaintext, key); }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            else throw new PlatformNotSupportedException();

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(path, options);
            file.Write(data);
            file.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    internal static byte[] Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (OperatingSystem.IsWindows())
            return ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException();
        var key = MacRecordKey.Read(create: false);
        try { return Open(path, data, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // Bind the ciphertext to the site, run and record name even if the home directory moves.
    static byte[] Context(string path)
    {
        var parts = Path.GetFullPath(path).Split(Path.DirectorySeparatorChar);
        return Encoding.UTF8.GetBytes("TouchpanelDirect/1/" + string.Join("/", parts[^3..]));
    }

    const int HEADER = 4;
    const int NONCE = 12;
    const int TAG = 16;
    const int OFFSET = HEADER + NONCE + TAG;

    internal static byte[] Seal(string path, byte[] plaintext, byte[] key)
    {
        var data = new byte[checked(OFFSET + plaintext.Length)];
        "TPD1"u8.CopyTo(data);
        var nonce = data.AsSpan(HEADER, NONCE);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TAG);
        aes.Encrypt(nonce, plaintext, data.AsSpan(OFFSET), data.AsSpan(HEADER + NONCE, TAG), Context(path));
        return data;
    }

    internal static byte[] Open(string path, byte[] data, byte[] key)
    {
        if (data.Length < OFFSET || !data.AsSpan(0, HEADER).SequenceEqual("TPD1"u8))
            throw new CryptographicException("Unknown or truncated local record.");
        var result = new byte[data.Length - OFFSET];
        using var aes = new AesGcm(key, TAG);
        aes.Decrypt(data.AsSpan(HEADER, NONCE), data.AsSpan(OFFSET), data.AsSpan(HEADER + NONCE, TAG),
            result, Context(path));
        return result;
    }
}

// This application key is separate from named DevTools processor and panel logins.
[SupportedOSPlatform("macos")]
internal static class MacRecordKey
{
    const string SECURITY = "/System/Library/Frameworks/Security.framework/Security";
    const string CORE = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const int NOT_FOUND = -25300;
    const int DUPLICATE = -25299;
    const int SIZE = 32;
    static readonly nint Security = NativeLibrary.Load(SECURITY);
    static readonly nint Core = NativeLibrary.Load(CORE);
    static nint Symbol(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(
        name.StartsWith("kCF", StringComparison.Ordinal) ? Core : Security, name));

    [DllImport(CORE)] static extern nint CFStringCreateWithCString(nint alloc,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CORE)] static extern nint CFDictionaryCreateMutable(nint alloc, nint capacity, nint keys, nint values);
    [DllImport(CORE)] static extern void CFDictionarySetValue(nint dict, nint name, nint value);
    [DllImport(CORE)] static extern void CFRelease(nint obj);
    [DllImport(CORE)] static extern nint CFDataCreate(nint alloc, byte[] data, nint size);
    [DllImport(CORE)] static extern nint CFDataGetLength(nint data);
    [DllImport(CORE)] static extern nint CFDataGetBytePtr(nint data);
    [DllImport(SECURITY)] static extern int SecItemCopyMatching(nint query, out nint result);
    [DllImport(SECURITY)] static extern int SecItemAdd(nint attributes, nint result);

    static int Access(byte[] key, bool add)
    {
        // The dictionary borrows all references until the synchronous call returns.
        nint attributes = 0, service = 0, account = 0, data = 0;
        static nint Checked(nint value) => value != 0 ? value : throw new OutOfMemoryException();
        try
        {
            attributes = Checked(CFDictionaryCreateMutable(0, 0, 0, 0));
            service = Checked(CFStringCreateWithCString(0, "Touchpanel Direct", 0x08000100));
            account = Checked(CFStringCreateWithCString(0, "Local recovery key v1", 0x08000100));
            void Set(string name, nint value) => CFDictionarySetValue(attributes, Symbol(name), value);
            Set("kSecClass", Symbol("kSecClassGenericPassword"));
            Set("kSecAttrService", service);
            Set("kSecAttrAccount", account);
            if (add)
            {
                data = Checked(CFDataCreate(0, key, SIZE));
                Set("kSecValueData", data);
                return SecItemAdd(attributes, 0);
            }
            Set("kSecReturnData", Symbol("kCFBooleanTrue"));
            int status = SecItemCopyMatching(attributes, out data);
            if (status == 0)
            {
                if (data == 0 || CFDataGetLength(data) != SIZE)
                    throw new InvalidDataException("Invalid Keychain recovery item.");
                Marshal.Copy(CFDataGetBytePtr(data), key, 0, SIZE);
            }
            return status;
        }
        finally
        {
            if (attributes != 0) CFRelease(attributes);
            if (data != 0) CFRelease(data);
            if (service != 0) CFRelease(service);
            if (account != 0) CFRelease(account);
        }
    }

    internal static byte[] Read(bool create)
    {
        var key = new byte[SIZE];
        try
        {
            int status = Access(key, false);
            if (status == NOT_FOUND && create)
            {
                RandomNumberGenerator.Fill(key);
                status = Access(key, true);
                if (status is 0 or DUPLICATE)
                    status = Access(key, false);
            }
            if (status != 0)
                throw new ReviewException($"Cannot open the local recovery key (Keychain status {status}). Check the signed-in Mac account and Keychain access.");
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }
}
