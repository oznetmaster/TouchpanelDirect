// Copyright (c) 2026 Neil Colvin. See LICENSE.
#if DEVTOOLS_KEYCHAIN
using CrestronHomeDevTools;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace TouchpanelDirect.Setup;

// Read only metadata for the exact named DevTools item. An unfamiliar store format,
// locked keychain or unavailable metadata always falls back to DevTools itself.
[SupportedOSPlatform("macos")]
internal static class MacCredentialVersion
{
    const string SECURITY = "/System/Library/Frameworks/Security.framework/Security";
    const string CORE = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const uint UNLOCKED = 1;
    static readonly nint Security = NativeLibrary.Load(SECURITY);
    static readonly nint Core = NativeLibrary.Load(CORE);
    static nint Symbol(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(
        name.StartsWith("kCF", StringComparison.Ordinal) ? Core : Security, name));

    [DllImport(CORE)] static extern nint CFStringCreateWithCString(nint alloc,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CORE)] static extern nint CFDictionaryCreateMutable(nint alloc, nint capacity, nint keys, nint values);
    [DllImport(CORE)] static extern void CFDictionarySetValue(nint dict, nint name, nint value);
    [DllImport(CORE)] static extern nint CFDictionaryGetValue(nint dict, nint key);
    [DllImport(CORE)] static extern nint CFArrayCreate(nint alloc, nint[] values, nint count, nint callbacks);
    [DllImport(CORE)] static extern double CFDateGetAbsoluteTime(nint date);
    [DllImport(CORE)] static extern void CFRelease(nint obj);
    [DllImport(SECURITY)] static extern int SecItemCopyMatching(nint query, out nint result);
    [DllImport(SECURITY)] static extern int SecKeychainCopyDefault(out nint keychain);
    [DllImport(SECURITY)] static extern int SecKeychainGetStatus(nint keychain, out uint status);
    [DllImport(SECURITY)] static extern int SecKeychainGetPath(nint keychain, ref uint length, [Out] byte[] path);

    internal static SessionCredentials.Version? Inspect(SessionCredentials.Scope scope)
    {
        var binding = scope.Bindings;
        var name = scope.Purpose == DevToolsCredentialPurpose.Processor ? binding.Processor : binding.CrestronDevice;
        if (string.IsNullOrEmpty(name))
            return null;
        var store = MacKeychainCredentialStore.Open(binding.StoreDirectory);
        using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(store.DirectoryPath, "store.json")));
        if (!file.RootElement.TryGetProperty("StoreId", out var id) || !id.TryGetGuid(out Guid storeId))
            return null;
        try
        {
            return Query(storeId, name);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        {
            return null;
        }
    }

    static SessionCredentials.Version? Query(Guid storeId, string name)
    {
        nint keychain = 0, list = 0, query = 0, service = 0, account = 0, result = 0;
        try
        {
            var path = new byte[4096];
            uint length = (uint)path.Length;
            if (SecKeychainCopyDefault(out keychain) != 0 || keychain == 0 ||
                SecKeychainGetStatus(keychain, out uint status) != 0 || (status & UNLOCKED) == 0 ||
                SecKeychainGetPath(keychain, ref length, path) != 0 || length > path.Length)
                return null;

            string location = Encoding.UTF8.GetString(path, 0, (int)length).TrimEnd('\0');
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.GetFullPath(location).StartsWith(Path.Combine(home, "Library", "Keychains") + "/", StringComparison.Ordinal))
                return null;

            list = CFArrayCreate(0, [keychain], 1, 0);
            query = CFDictionaryCreateMutable(0, 0, 0, 0);
            service = CFStringCreateWithCString(0, "CrestronHomeDevTools.PrivateStore." + storeId.ToString("N"), 0x08000100);
            account = CFStringCreateWithCString(0, name, 0x08000100);
            if (list == 0 || query == 0 || service == 0 || account == 0)
                return null;

            void Set(string key, nint value) => CFDictionarySetValue(query, Symbol(key), value);
            Set("kSecClass", Symbol("kSecClassGenericPassword"));
            Set("kSecMatchSearchList", list);
            Set("kSecAttrAccount", account);
            Set("kSecAttrService", service);
            Set("kSecReturnAttributes", Symbol("kCFBooleanTrue"));
            if (SecItemCopyMatching(query, out result) != 0 || result == 0)
                return null;
            nint modified = CFDictionaryGetValue(result, Symbol("kSecAttrModificationDate"));
            if (modified == 0)
                return null;
            return new SessionCredentials.Version(storeId, location, CFDateGetAbsoluteTime(modified));
        }
        finally
        {
            foreach (var item in new[] { result, query, service, account, list, keychain })
            {
                if (item != 0)
                    CFRelease(item);
            }
        }
    }
}
#endif
