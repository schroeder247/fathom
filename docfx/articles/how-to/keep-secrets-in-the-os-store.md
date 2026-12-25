# Keep secrets in the operating system's store

A config refers to a secret, `secret://ops/core-routers/auth`, and the operating system keeps it: DPAPI on Windows, the
Keychain on macOS, the Secret Service on Linux. The file can then be shared, committed or lost, and says nothing.

## Prerequisites

- A config file ([Use the CLI](cli.md#build-a-config) starts one).
- On Linux, `libsecret` (the package `libsecret-1-0` or `libsecret`) and a desktop session with an unlocked keyring.
- In your own program, the package `Fathom.Snmp.Secrets.System` and `services.AddFathomSystemSecrets()`. The command line and
  the PowerShell module have it.

## 1. Declare the store and save a secret

# [CLI](#tab/cli)

```text
fathom secret init ops --config fathom.yaml
fathom secret set ops/core-routers/auth --config fathom.yaml
```

# [PowerShell](#tab/powershell)

<!-- not run: it writes the store of whoever runs it -->
```powershell
Add-FathomSecretStore -Name ops -Kind keychain
Set-FathomSecret -Name ops/core-routers/auth
Save-FathomConfig
```

---

Both ask for the secret and show none of it. The first writes this in the config:

```yaml
Fathom:
  Secrets:
    ops: { Kind: keychain }
```

Write the reference where the secret would be, `AuthPassword: secret://ops/core-routers/auth`, and check that everything the
config refers to can be read:

```text
fathom config validate --resolve --config fathom.yaml
```

In PowerShell, save a secret before the config refers to it: a session does not take a config with a secret it cannot read.

## 2. Know who can read it

All three keep a secret from the machine's other users and from whoever takes the disk. None keeps it from an administrator,
nor from every program you run yourself:

| Store | Who can read a secret |
| --- | --- |
| `dpapi`, `Scope: CurrentUser` | any program your account runs, on this machine |
| `dpapi`, `Scope: LocalMachine` | whoever can read the file: administrators, the system, and the accounts you add |
| `keychain` | the program that saved it; macOS asks you before another gets it |
| `secret-service` | any program in your session while the keyring is unlocked; one with an empty password is not encrypted on the disk |

- **On macOS the program is what is trusted, not the script.** A secret saved from PowerShell can be read by any script `pwsh`
  runs, and one saved by a program started as `dotnet app.dll` by any other started that way. macOS asks again after the program
  is updated, unless it is signed.
- **A locked keychain asks for its password.** macOS shows its own box, and after *Cancel* Fathom reports `User canceled the
  operation. (-128)`. Unlock it first with `security unlock-keychain` where no one can answer, such as over SSH.
- **A config reads what it refers to as you.** One from somebody else could name your store, refer to a secret in it and send it to
  a device of theirs. Run only configs you trust, and say in your own, with the store's `Allow`, which secrets it is for.
- The names of the secrets are not secret in any of them. Do not put anything in a name.

## 3. Give a service its secrets

A service has no one to ask and often no session, so it needs more care than a person's own machine.

- **Windows.** Use `Scope: LocalMachine`, and save from an elevated prompt. Any user of the machine can decrypt what is
  encrypted for the machine, so the file is what protects it: Fathom makes `%ProgramData%\fathom-snmp\secrets.json` for
  administrators and the system alone, and refuses to read one that everyone may, or that somebody else made. Let the
  service's account read it, and Fathom keeps that when it saves again:

  ```text
  icacls "%ProgramData%\fathom-snmp\secrets.json" /grant "NT SERVICE\YourService:R"
  ```

- **macOS.** A daemon has the System keychain, and only the program that saved an item may read it there, so the service's own
  program saves it, with `FathomSecretVault.Set`.
- **Linux.** A service has no Secret Service. Use the `files` kind over systemd's `LoadCredentialEncrypted=`, which encrypts
  each file to the machine: [Run as a service](run-as-a-service.md#3-secrets-as-files).

## 4. Replace one

Save it again under the same name. A running host reads it at the store's next `Refresh` (`Refresh: 5m` on the store), and
otherwise when it next starts. `fathom secret list` and `Get-FathomSecret` name what nothing refers to any more, for
`secret remove` and `Remove-FathomSecret`.

## Next steps

- [The `Secrets` section](../reference/config-file.md#secrets), with the vault kinds
- [Harden a deployment](harden-a-deployment.md)
