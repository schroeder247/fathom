// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Fathom;

/// <summary>
/// <b>The Secret Service of the user's session</b> (GNOME Keyring, KWallet, KeePassXC), through <c>libsecret</c>, which
/// speaks its D-Bus protocol and encrypts each secret on the bus. A secret is an item with two attributes, one word for
/// all of Fathom's and the secret's name, in the default collection.
/// </summary>
/// <remarks>
/// It belongs to a login session, so a service of the machine has none: there a file per secret, from systemd's
/// <c>LoadCredentialEncrypted</c> say, is the <c>files</c> kind. The names of the secrets are not encrypted, and any program
/// in the session may read an unlocked item.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed partial class SecretServiceVault(string service) : FathomSecretVault
{
    private const string Secret = "libsecret-1.so.0";
    private const string Glib = "libglib-2.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";

    // The schema's name is an attribute of every item, so another application's are never matched.
    private const string Schema = "io.github.schroeder247.fathom.Secret";
    private const string ServiceWord = "service";
    private const string NameWord = "name";
    private const int DontMatchName = 1 << 1;                                             // SECRET_SCHEMA_DONT_MATCH_NAME
    private const int SearchAll = 1 << 1;                                                 // SECRET_SEARCH_ALL, of which none is unlocked and none loaded

    public override string Kind => FathomSystemSecrets.SecretService;

    public static SecretServiceVault Open(IReadOnlyDictionary<string, string> settings) => new(Said(settings, "Service") ?? DefaultService);

    private protected override IEnumerable<string> Listed()
        => Hidden(null) ? throw Locked("its secrets") : Found(null).OfType<string>().Distinct(StringComparer.Ordinal);

    // Whether a keyring has it and will not say so. One not unlocked since it started finds an item by its attributes, and says
    // neither those nor the item's schema: so it is asked without the schema, and what comes back with no name is this.
    private bool Hidden(string? one) => Found(one, DontMatchName).Contains(null);

    private List<string?> Found(string? one, int flags = 0) => Calling("listing its secrets", (schema, _) =>
    {
        using Table wanted = Attributes(one);
        nint found = secret_password_searchv_sync(schema, wanted.Value, SearchAll, 0, out nint error);
        Check(error, "listing its secrets");
        var names = new List<string?>();
        using Text key = new(NameWord);
        for (nint at = found; at != 0; at = Marshal.ReadIntPtr(at, IntPtr.Size))                // GList: data, next, prev
        {
            nint item = Marshal.ReadIntPtr(at);
            nint attributes = secret_retrievable_get_attributes(item);
            names.Add(Marshal.PtrToStringUTF8(g_hash_table_lookup(attributes, key.Value)));
            g_hash_table_unref(attributes);
            g_object_unref(item);
        }

        g_list_free(found);
        return names;
    }, flags);

    private protected override string? Read(string name) => Calling($"reading '{name}'", (schema, doing) =>
    {
        using Table wanted = Attributes(name);
        nint found = secret_password_lookupv_nonpageable_sync(schema, wanted.Value, 0, out nint error);
        Check(error, doing);
        // A keyring that is locked, and stays so, is answered as one without the secret.
        if (found == 0) return Hidden(name) || Found(name).Count > 0 ? throw Locked($"'{name}'") : null;
        try { return Marshal.PtrToStringUTF8(found); }
        finally { secret_password_free(found); }                                          // which clears it first
    });

    private protected override void Write(string name, string secret) => Calling($"saving '{name}'", (schema, doing) =>
    {
        using Table wanted = Attributes(name);
        using Text label = new($"Fathom: {name}"), collection = new("default"), plain = new(secret);
        int saved = secret_password_storev_sync(schema, wanted.Value, collection.Value, label.Value, plain.Value, 0, out nint error);
        Check(error, doing);
        return saved != 0 ? true : throw new InvalidOperationException($"the Secret Service refused {doing}, and did not say why");
    });

    private protected override bool Delete(string name) => Calling($"removing '{name}'", (schema, doing) =>
    {
        using Table wanted = Attributes(name);
        int removed = secret_password_clearv_sync(schema, wanted.Value, 0, out nint error);
        Check(error, doing);
        return removed != 0 || (Hidden(name) ? throw Locked($"'{name}'") : false);
    });

    private static InvalidOperationException Locked(string what) => new($"the keyring that holds {what} is locked; unlock it, which signing in to the desktop does");

    private static T Calling<T>(string doing, Func<nint, string, T> call, int flags = 0)
    {
        try
        {
            using Table words = new(owned: false);
            using Text name = new(Schema), service = new(ServiceWord), secret = new(NameWord);
            _ = g_hash_table_insert(words.Value, service.Value, 0);                           // SECRET_SCHEMA_ATTRIBUTE_STRING
            _ = g_hash_table_insert(words.Value, secret.Value, 0);
            nint schema = secret_schema_newv(name.Value, flags, words.Value);
            try { return call(schema, doing); }
            finally
            {
                secret_schema_unref(schema);
                // libsecret keeps its connection for the next call, and keeps it when the bus has gone: a host that outlived a
                // restart of the session's bus would not read a secret again. Without one held, the next call makes its own.
                secret_service_disconnect();
            }
        }
        catch (DllNotFoundException missing)
        {
            throw new InvalidOperationException("libsecret is not installed (the package libsecret-1-0, or libsecret), and it is how a program reaches the Secret Service", missing);
        }
    }

    private static void Check(nint error, string doing)
    {
        if (error == 0) return;
        // GError: a domain and a code, four bytes each, and the message.
        string why = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? "no reason given";
        g_error_free(error);
        throw new InvalidOperationException($"the Secret Service refused {doing}: {why.TrimEnd('.')}. It is part of a desktop session, unlocked by its login; a service of the machine uses the files kind");
    }

    private Table Attributes(string? name)
    {
        var table = new Table(owned: true);
        table.Add(ServiceWord, service);
        if (name is not null) table.Add(NameWord, name);
        return table;
    }

    /// <summary>A GLib hash table of strings.</summary>
    private sealed class Table : IDisposable
    {
        public Table(bool owned)
        {
            nint glib = NativeLibrary.Load(Glib, typeof(SecretServiceVault).Assembly, DllImportSearchPath.SafeDirectories);
            nint free = owned ? NativeLibrary.GetExport(glib, "g_free") : 0;
            Value = g_hash_table_new_full(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"), free, free);
        }

        public nint Value { get; }

        public void Add(string key, string value)
        {
            using Text name = new(key), text = new(value);
            _ = g_hash_table_insert(Value, g_strdup(name.Value), g_strdup(text.Value));
        }

        public void Dispose() => g_hash_table_unref(Value);
    }

    /// <summary>Text as C has it, cleared when it is let go.</summary>
    private sealed class Text : IDisposable
    {
        private readonly int _length;

        public Text(string text)
        {
            byte[] bytes = Utf8.GetBytes(text);
            _length = bytes.Length;
            Value = Marshal.AllocHGlobal(_length + 1);
            Marshal.Copy(bytes, 0, Value, _length);
            Marshal.WriteByte(Value, _length, 0);
            CryptographicOperations.ZeroMemory(bytes);
        }

        public nint Value { get; }

        public void Dispose()
        {
            Marshal.Copy(new byte[_length], 0, Value, _length);
            Marshal.FreeHGlobal(Value);
        }
    }

    // By the loader's own rules, never from beside the program.
    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint secret_schema_newv(nint name, int flags, nint attributes);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void secret_schema_unref(nint schema);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void secret_service_disconnect();

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int secret_password_storev_sync(nint schema, nint attributes, nint collection, nint label, nint password, nint cancellable, out nint error);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint secret_password_lookupv_nonpageable_sync(nint schema, nint attributes, nint cancellable, out nint error);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int secret_password_clearv_sync(nint schema, nint attributes, nint cancellable, out nint error);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint secret_password_searchv_sync(nint schema, nint attributes, int flags, nint cancellable, out nint error);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void secret_password_free(nint password);

    [LibraryImport(Secret)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint secret_retrievable_get_attributes(nint item);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint g_hash_table_new_full(nint hash, nint equal, nint freeKey, nint freeValue);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int g_hash_table_insert(nint table, nint key, nint value);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint g_hash_table_lookup(nint table, nint key);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void g_hash_table_unref(nint table);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint g_strdup(nint text);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void g_list_free(nint list);

    [LibraryImport(Glib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void g_error_free(nint error);

    [LibraryImport(GObject)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void g_object_unref(nint item);
}
