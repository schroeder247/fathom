// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Fathom;

/// <summary>
/// <b>A macOS keychain</b>: each secret a generic password, its service one word for all of Fathom's and its account the
/// secret's name, through <c>SecItem</c> in the Security framework.
/// </summary>
/// <remarks>
/// <para>
/// The keychains that are files, and not the data protection keychain: that one is not there for a daemon, nor for a
/// program without an app's bundle and entitlements (TN3137). One keychain is read and written, the default one: the
/// user's login keychain, and for a daemon the System keychain. The search list would find another keychain's item of the
/// same name.
/// </para>
/// <para>
/// <b>Who may read an item is the item's</b>: the program that saved it, and any other the user lets when macOS asks. So
/// a secret is saved as a new item in place of the old, never into the one that is there: another program may have made
/// that one first, open to itself, to read what is put in it.
/// </para>
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed partial class KeychainVault(string service, string? keychain) : FathomSecretVault
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private const int Done = 0;
    private const int NotFound = -25300;                                                  // errSecItemNotFound
    private const uint Unlocked = 1;                                                      // kSecUnlockStateStatus
    private const uint Utf8Encoding = 0x08000100;                                         // kCFStringEncodingUTF8

    public override string Kind => FathomSystemSecrets.Keychain;

    public static KeychainVault Open(IReadOnlyDictionary<string, string> settings)
        => new(Said(settings, "Service") ?? DefaultService, Said(settings, "Keychain") is { } said ? Path.GetFullPath(said) : null);

    public override IReadOnlyList<string> Names()
    {
        using Owned chain = Chain();
        using Owned query = Query(chain, null);
        Put(query, "kSecMatchLimit", Constant("kSecMatchLimitAll"));
        Put(query, "kSecReturnAttributes", True);                                         // what an item is called, which macOS gives without asking the user
        int status = SecItemCopyMatching(query.Value, out nint found);
        if (status is NotFound) return NothingIn<IReadOnlyList<string>>(chain, []);
        Check(status, "listing its secrets");
        using var items = new Owned(found);
        var names = new List<string>();
        for (nint i = 0; i < CFArrayGetCount(items.Value); i++)
            if (CFDictionaryGetValue(CFArrayGetValueAtIndex(items.Value, i), Constant("kSecAttrAccount")) is not 0 and var account) names.Add(Text(account));
        return [.. names.Order(StringComparer.OrdinalIgnoreCase)];
    }

    private protected override string? Read(string name)
    {
        using Owned chain = Chain();
        using Owned query = Query(chain, name);
        Put(query, "kSecMatchLimit", Constant("kSecMatchLimitOne"));
        Put(query, "kSecReturnData", True);
        int status = SecItemCopyMatching(query.Value, out nint found);
        if (status is NotFound) return NothingIn<string?>(chain, null);
        Check(status, $"reading '{name}'");
        using var data = new Owned(found);
        byte[] plain = new byte[CFDataGetLength(data.Value)];
        try
        {
            Marshal.Copy(CFDataGetBytePtr(data.Value), plain, 0, plain.Length);
            return Utf8.GetString(plain);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private protected override void Write(string name, string secret)
    {
        using Owned chain = Chain();
        bool replacing = Delete(chain, name);
        byte[] plain = Utf8.GetBytes(secret);
        try
        {
            using Owned item = Item(name);
            using Owned label = String($"Fathom: {name}");
            using var data = new Owned(CFDataCreate(0, plain, plain.Length));
            Put(item, "kSecAttrLabel", label.Value);
            Put(item, "kSecValueData", data.Value);
            Put(item, "kSecUseKeychain", chain.Value);
            Check(SecItemAdd(item.Value, 0), $"saving '{name}'{(replacing ? ", whose earlier secret is removed," : string.Empty)}");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private protected override bool Delete(string name)
    {
        using Owned chain = Chain();
        return Delete(chain, name);
    }

    private bool Delete(Owned chain, string name)
    {
        // The one item: its service and account are what makes it one, and in a keychain that is a file a delete takes one.
        using Owned query = Query(chain, name);
        int status = SecItemDelete(query.Value);
        if (status is NotFound) return NothingIn(chain, false);
        Check(status, $"removing '{name}'");
        return true;
    }

    // The keychain itself, whether it is named or the default.
    private Owned Chain()
    {
        // Opening one that is not there succeeds, and says so when it is asked anything.
        int status = keychain is null ? SecKeychainCopyDefault(out nint opened) : SecKeychainOpen(keychain, out opened);
        Check(status, "opening it");
        var chain = new Owned(opened);
        try
        {
            Check(SecKeychainGetStatus(chain.Value, out _), "opening it");
            return chain;
        }
        catch
        {
            chain.Dispose();
            throw;
        }
    }

    // A locked keychain can answer that there is no such item, which
    // would be said as a secret that was never saved.
    private T NothingIn<T>(Owned chain, T nothing)
        => SecKeychainGetStatus(chain.Value, out uint state) is Done && (state & Unlocked) == 0
            ? throw new InvalidOperationException($"{Place} is locked; unlock it (security unlock-keychain)")
            : nothing;

    private string Place => keychain is null ? "the keychain" : $"the keychain '{keychain}'";

    private Owned Item(string? name)
    {
        var item = new Owned(CFDictionaryCreateMutable(0, 0, Address(CoreFoundation, "kCFTypeDictionaryKeyCallBacks"), Address(CoreFoundation, "kCFTypeDictionaryValueCallBacks")));
        Put(item, "kSecClass", Constant("kSecClassGenericPassword"));
        using Owned of = String(service);
        Put(item, "kSecAttrService", of.Value);
        if (name is null) return item;
        using Owned account = String(name);
        Put(item, "kSecAttrAccount", account.Value);
        return item;
    }

    private Owned Query(Owned chain, string? name)
    {
        Owned query = Item(name);
        using var only = new Owned(CFArrayCreate(0, [chain.Value], 1, Address(CoreFoundation, "kCFTypeArrayCallBacks")));
        Put(query, "kSecMatchSearchList", only.Value);
        return query;
    }

    private void Check(int status, string doing)
    {
        if (status is Done) return;
        string why = $"error {status}";
        if (SecCopyErrorMessageString(status, 0) is not 0 and var message)
        {
            using var said = new Owned(message);
            why = $"{Text(said.Value)} ({status})";
        }

        throw new InvalidOperationException($"{Place} refused {doing}: {why}");
    }

    // What a dictionary holds it keeps for itself, so each value here may be let go once it is in.
    private static void Put(Owned dictionary, string key, nint value) => CFDictionarySetValue(dictionary.Value, Constant(key), value);

    private static Owned String(string text)
    {
        byte[] bytes = Utf8.GetBytes(text);
        return new(CFStringCreateWithBytes(0, bytes, bytes.Length, Utf8Encoding, 0));
    }

    private static string Text(nint text)
    {
        byte[] bytes = new byte[CFStringGetMaximumSizeForEncoding(CFStringGetLength(text), Utf8Encoding) + 1];
        return CFStringGetCString(text, bytes, bytes.Length, Utf8Encoding) != 0
            ? System.Text.Encoding.UTF8.GetString(bytes.AsSpan(0, bytes.AsSpan().IndexOf((byte)0)))
            : string.Empty;
    }

    private static nint True => Marshal.ReadIntPtr(Address(CoreFoundation, "kCFBooleanTrue"));

    // A constant of the framework's is a variable it exports, holding the string.
    private static nint Constant(string name) => Marshal.ReadIntPtr(Address(Security, name));

    private static nint Address(string library, string name) => NativeLibrary.GetExport(NativeLibrary.Load(library), name);

    /// <summary>A Core Foundation object this holds a reference to.</summary>
    private sealed class Owned : SafeHandle
    {
        public Owned(nint value)
            : base(0, ownsHandle: true)
        {
            if (value == 0) throw new InvalidOperationException("Core Foundation gave no object");
            SetHandle(value);
        }

        public nint Value => handle;

        public override bool IsInvalid => handle == 0;

        protected override bool ReleaseHandle()
        {
            CFRelease(handle);
            return true;
        }
    }

    // Both libraries by their full path, so nothing beside the program can stand in for them.
    [LibraryImport(Security)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecItemCopyMatching(nint query, out nint result);

    [LibraryImport(Security)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecItemAdd(nint attributes, nint result);

    [LibraryImport(Security)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecItemDelete(nint query);

    [LibraryImport(Security)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecKeychainCopyDefault(out nint keychain);

    [LibraryImport(Security, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecKeychainOpen(string path, out nint keychain);

    [LibraryImport(Security)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecKeychainGetStatus(nint keychain, out uint status);

    [LibraryImport(Security)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SecCopyErrorMessageString(int status, nint reserved);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void CFRelease(nint value);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keyCallBacks, nint valueCallBacks);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void CFDictionarySetValue(nint dictionary, nint key, nint value);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDictionaryGetValue(nint dictionary, nint key);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFArrayCreate(nint allocator, nint[] values, nint count, nint callBacks);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFArrayGetCount(nint array);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDataCreate(nint allocator, byte[] bytes, nint length);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDataGetLength(nint data);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDataGetBytePtr(nint data);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFStringCreateWithBytes(nint allocator, byte[] bytes, nint length, uint encoding, byte isExternalRepresentation);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFStringGetLength(nint text);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);

    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte CFStringGetCString(nint text, byte[] buffer, nint size, uint encoding);
}
