// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fathom;

/// <summary>
/// <b>DPAPI, and the file its output is kept in</b>: a JSON object of each secret's name and its encrypted bytes, written
/// whole or not at all.
/// </summary>
/// <remarks>
/// <para>
/// A name is the encryption's entropy, so an encrypted value holds under its own name only: whoever can write the file
/// cannot put one secret where another is read.
/// </para>
/// <para>
/// <b>For the machine, the file's permissions are the protection.</b> What is encrypted for the machine any of its users can
/// decrypt, so the file is made for administrators and the system alone, and one that others may read, or that somebody
/// else made, is refused. The folder it is in by default is one any user may create first; a file put there by that user is
/// theirs, and refused as such.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed partial class DpapiVault(string path, DataProtectionScope scope) : FathomSecretVault
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    // Who "everybody" is, by the names Windows gives it.
    private static readonly SecurityIdentifier[] Crowd =
    [
        new(WellKnownSidType.WorldSid, null), new(WellKnownSidType.AuthenticatedUserSid, null), new(WellKnownSidType.BuiltinUsersSid, null),
        new(WellKnownSidType.InteractiveSid, null), new(WellKnownSidType.BuiltinGuestsSid, null), new(WellKnownSidType.AnonymousSid, null),
        new(WellKnownSidType.NetworkSid, null),
    ];

    private bool Machine => scope is DataProtectionScope.LocalMachine;

    public override string Kind => FathomSystemSecrets.Dpapi;

    private protected override StringComparer Same => StringComparer.OrdinalIgnoreCase;

    public static DpapiVault Open(IReadOnlyDictionary<string, string> settings)
    {
        DataProtectionScope scope = Said(settings, "Scope") switch
        {
            null => DataProtectionScope.CurrentUser,
            // By name only: Enum.Parse would take "1", and "7".
            { } said when said.Equals(nameof(DataProtectionScope.CurrentUser), StringComparison.OrdinalIgnoreCase) => DataProtectionScope.CurrentUser,
            { } said when said.Equals(nameof(DataProtectionScope.LocalMachine), StringComparison.OrdinalIgnoreCase) => DataProtectionScope.LocalMachine,
            { } said => throw new InvalidOperationException($"Settings:Scope '{said}' is not one; it is CurrentUser, this account alone, or LocalMachine, for a service that runs as another"),
        };
        string folder = Environment.GetFolderPath(scope is DataProtectionScope.LocalMachine ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return new(Path.GetFullPath(Said(settings, "Path") ?? Path.Combine(folder, DefaultService, "secrets.json")), scope);
    }

    public override IReadOnlyList<string> Names() => [.. Held().Keys.Order(StringComparer.OrdinalIgnoreCase)];

    private protected override string? Read(string name)
    {
        // As it was written: the name in the file is the one its value is bound to, whatever case it is asked for in.
        if (Held().FirstOrDefault(one => string.Equals(one.Key, name, StringComparison.OrdinalIgnoreCase)) is not { Key: { } written, Value: { } kept }) return null;
        byte[]? plain = null;
        try
        {
            plain = ProtectedData.Unprotect(Convert.FromBase64String(kept), Entropy(written), scope);
            return Utf8.GetString(plain);
        }
        catch (Exception unread) when (unread is CryptographicException or FormatException or ArgumentException)
        {
            throw new InvalidOperationException($"'{path}' has '{name}', and Windows cannot decrypt it here: it was saved on another machine{(Machine ? string.Empty : " or by another user")}, or the file was changed. Save it again", unread);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private protected override void Write(string name, string secret)
    {
        byte[] plain = Utf8.GetBytes(secret);
        try
        {
            string kept = Convert.ToBase64String(ProtectedData.Protect(plain, Entropy(name), scope));
            Change(held =>
            {
                held.Remove(name);                                                        // the name as it is written now, and the case with it
                held[name] = kept;
                return true;
            });
        }
        catch (CryptographicException refused)
        {
            throw new InvalidOperationException($"Windows cannot encrypt for {(Machine ? "this machine" : "this account; a service account needs its profile loaded, or Scope: LocalMachine")}: {refused.Message}", refused);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private protected override bool Delete(string name) => File.Exists(path) && Change(held => held.Remove(name));

    private static byte[] Entropy(string name) => Utf8.GetBytes($"Fathom.Snmp.Secret\0{name}");

    private Dictionary<string, string> Held()
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (Machine) Trusted(file);                                                   // of the file that is open, so none can be put in its place between
            return Parsed(file);
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException) { return new(StringComparer.OrdinalIgnoreCase); }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"'{path}' cannot be read: {unread.Message}", unread); }
    }

    private Dictionary<string, string> Parsed(Stream file)
    {
        try
        {
            var held = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, string kept) in JsonSerializer.Deserialize(file, Json.Default.DictionaryStringString) ?? []) held[name] = kept;
            return held;
        }
        catch (JsonException broken) { throw new InvalidOperationException($"'{path}' is not a file of secrets Fathom wrote: {broken.Message}", broken); }
    }

    // One writer at a time, or the one that reads first and writes last would lose the other's.
    private bool Change(Func<Dictionary<string, string>, bool> change)
    {
        if (Machine && !Environment.IsPrivilegedProcess)
            throw new InvalidOperationException("Scope: LocalMachine keeps secrets for the machine, which is an administrator's to change: run elevated, or use Scope: CurrentUser");
        // For one user's file, that user's own, in every session of theirs; another cannot make it first and keep it.
        using Mutex turn = Turn();
        try
        {
            if (!turn.WaitOne(Patience)) throw new InvalidOperationException($"'{path}' is being changed by another process, and has been for {Patience.TotalSeconds:0} s");
        }
        catch (AbandonedMutexException) { }                                              // whoever had it is gone, and the file is whole whenever they went

        try
        {
            Dictionary<string, string> held = Held();
            if (!change(held)) return false;
            Folder(new DirectoryInfo(Path.GetDirectoryName(path)!));
            Save(held);
            return true;
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"'{path}' cannot be written: {unwritten.Message}", unwritten); }
        finally { turn.ReleaseMutex(); }
    }

    private Mutex Turn()
    {
        string name = $"Fathom.Snmp.Secrets:{Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(path.ToUpperInvariant())))}";
        try { return new Mutex(name, new NamedWaitHandleOptions { CurrentSessionOnly = false, CurrentUserOnly = !Machine }); }
        catch (Exception taken) when (taken is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            throw new InvalidOperationException($"'{path}' cannot be changed now: another account holds the name this takes turns by", taken);
        }
    }

    // The machine's folder is an administrator's too: whoever owns it may put an earlier file back in place of a later one.
    private void Folder(DirectoryInfo folder)
    {
        if (!Machine) folder.Create();
        else if (!folder.Exists)
        {
            var given = new DirectorySecurity();
            foreach (SecurityIdentifier who in (SecurityIdentifier[])[Administrators, LocalSystem])
                given.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            given.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            given.SetOwner(Administrators);
            if (folder.Parent is { Exists: false } above) above.Create();
            folder.Create(given);
        }
        else if (folder.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is var owner
            && !Administers(owner) && !Me().Equals(owner))
            throw new InvalidOperationException($"the folder '{folder.FullName}' is owned by {Name(owner)} and not by the administrators, so whoever that is could change what is in it; remove it, or give it to the administrators (icacls /setowner)");
    }

    private static bool Administers(IdentityReference? who) => Administrators.Equals(who) || LocalSystem.Equals(who);

    // Beside itself and then renamed over, with its permissions from the first byte.
    private void Save(Dictionary<string, string> held)
    {
        string staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream file = new FileInfo(staging).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.Synchronize, FileShare.None, 4096, FileOptions.WriteThrough, Permissions()))
                JsonSerializer.Serialize(file, held, Json.Default.DictionaryStringString);
            File.Move(staging, path, overwrite: true);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }

    // The file's own, whatever its folder gives: the machine's to administrators and the system, a user's to that user as
    // well. A file that is there keeps what an administrator gave it, a service's account that may read it say.
    private FileSecurity Permissions()
    {
        var file = new FileInfo(path);
        var given = new FileSecurity();
        if (Machine && file.Exists)
        {
            given.SetSecurityDescriptorSddlForm(file.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
        }
        else
        {
            foreach (SecurityIdentifier who in (SecurityIdentifier[])[Administrators, LocalSystem, .. Machine ? [] : new[] { Me() }])
                given.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        given.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        if (Machine) given.SetOwner(Administrators);
        return given;
    }

    private void Trusted(FileStream file)
    {
        FileSecurity said = file.GetAccessControl();
        if (!Administers(said.GetOwner(typeof(SecurityIdentifier))))
            throw new InvalidOperationException($"'{path}' is owned by {Name(said.GetOwner(typeof(SecurityIdentifier)))} and not by the administrators, so what it says is not theirs; remove it, and save the secrets again elevated");
        foreach (FileSystemAccessRule rule in said.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType is AccessControlType.Allow && Crowd.Contains(rule.IdentityReference)
                && (rule.FileSystemRights & (FileSystemRights.ReadData | FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0)
                throw new InvalidOperationException($"'{path}' is open to {Name(rule.IdentityReference)}, and any user of this machine can decrypt what is in it; give it to administrators, the system and the service's own account alone (icacls), and change the secrets it held");
        }
    }

    private static SecurityIdentifier Me()
    {
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        return me.User ?? throw new InvalidOperationException("this process runs as no user, so there is none to keep a secret for");
    }

    private static string Name(IdentityReference? who)
    {
        try { return who?.Translate(typeof(NTAccount)).Value ?? "nobody"; }
        catch (IdentityNotMappedException) { return who!.Value; }
    }

    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(Dictionary<string, string>))]
    [ExcludeFromCodeCoverage]
    private sealed partial class Json : JsonSerializerContext;
}
