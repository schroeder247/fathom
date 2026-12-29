# Deploy Fathom

There are two things to deploy, and they suit different people. If you write C#, you deploy **your own service** that
calls `AddFathom()`. If you do not, you deploy the **`fathom` command line** with a config file and let it run
`watch`. This page covers both on Linux (systemd), Windows and in a container.

> [!IMPORTANT]
> Fathom does not ship a prebuilt daemon. The installers and the container image carry the command line, the
> PowerShell module and the SDK's packages. A long-running Fathom is one of the two shapes on this page.

## Prerequisites

- A config that validates: `fathom config validate --config fathom.yaml` exits `0`.
- For your own service: [Run as a service](run-as-a-service.md), which writes the host this page publishes.
- [Network requirements](../reference/network-requirements.md) agreed with whoever owns the firewall.

## Choose a shape

| | Your own service | The command line, running `watch` |
| --- | --- | --- |
| You write | a small C# host (`samples/Service` is one) | a `fathom.yaml` |
| Polls, watches, rules, the `log`, `file` and `webhook` sinks | yes | yes |
| History in a database, your own sinks, HTTP endpoints, health checks, custom metric exporters | yes | no (OTLP via `OTEL_EXPORTER_OTLP_ENDPOINT` only) |
| systemd readiness and watchdog, Windows service control | yes (`AddSystemd()`, `AddWindowsService()`) | no: it is a plain process the supervisor restarts |
| Alerts go to | the host's logging, wherever you send it, and a webhook | stderr, one line an alert, and a webhook |

## Your own service on Linux (systemd)

1. Publish the host for the machine it will run on. Self-contained needs no .NET on the server:

   ```bash
   dotnet publish samples/Service --configuration Release --runtime linux-x64 --self-contained --output ./publish
   ```

2. Copy `./publish` to `/opt/fathom-service`, owned by root and readable by the service's account. Create that
   account without a login shell.
3. Put each secret in its own file, readable only by root: systemd hands it to the service through
   `LoadCredential=`, and `AddKeyPerFile` reads it as the config key the file is named for.
4. Install the unit from [Run as a service](run-as-a-service.md#4-the-unit), adding the account:

   ```ini
   [Service]
   User=fathom
   AmbientCapabilities=CAP_NET_BIND_SERVICE
   ```

   The capability line is needed only if the service binds port 161 or 162; polling needs none.
5. Start it and check it: `systemctl enable --now fathom` then `systemctl status fathom`. `Type=notify` means the
   unit is `active` only once the tree is composed, so a config that does not bind shows as a failed start
   with the key named in the journal.

## Your own service on Windows

1. Publish with `--runtime win-x64 --self-contained` and copy the output to a folder such as
   `C:\Program Files\FathomService`.
2. Register it, running as a service account with no interactive logon:

   ```text
   sc.exe create FathomService binPath= "C:\Program Files\FathomService\Service.exe" start= auto obj= "NT SERVICE\FathomService"
   ```

3. `AddWindowsService()` takes the service control manager's start and stop, and sends the log to the Windows event
   log. Supply secrets as environment variables on the service or from the secret store your host already uses.
4. `sc.exe start FathomService`, then look for the started event in the Application log.

## Your own service in a container

Build the image as any .NET worker is built: publish in an SDK stage and copy into a runtime-deps image. Mount the
config read-only, mount secrets as files and point `AddKeyPerFile` at the directory, and run as a non-root
user. SNMP is UDP, so publish UDP ports where the container receives traps (`-p 162:162/udp`); polling needs none
published.

In Kubernetes, run **one replica**: two copies of one config poll every device twice. Use a liveness probe
that checks only that the process answers; [Monitor Fathom](monitor-fathom.md#3-publish-health) explains why the
`fathom` check is not a liveness signal.

## The command line as a service

`fathom watch` runs the config's polls and watches until it is stopped, exits `0` on SIGTERM, prints samples
on stdout and the log (rule matches, failed polls) on stderr.

On Linux, a unit around the installed binary:

```ini
[Unit]
Description=Fathom watch
After=network-online.target
Wants=network-online.target

[Service]
User=fathom
ExecStart=/usr/bin/fathom watch --config /etc/fathom/fathom.yaml --output jsonl
StandardOutput=append:/var/log/fathom/samples.jsonl
Restart=on-failure

[Install]
WantedBy=multi-user.target
```

stderr goes to the journal, so `journalctl -u fathom-watch -p warning` is the list of rules that matched. Keep the
community out of the YAML: the command line reads the same layers a host does, so add
`LoadCredential=Fathom__Environments__campus__Community:/etc/fathom/community` to the unit and it is read from
systemd's credentials directory by that key, as [the config file](../reference/config-file.md#how-a-file-is-read)
describes. A saved change to `fathom.yaml` is followed without a restart, and a save that does not parse is not
taken.

In a container, the published image is the command line itself:

```bash
docker run -d --name fathom-watch -v /etc/fathom:/etc/fathom:ro ghcr.io/schroeder247/fathom-snmp:<version> watch --config /etc/fathom/fathom.yaml
```

On Windows, register `fathom watch` with Task Scheduler to start at boot, or run it under the service wrapper your
organisation already uses; it is a console program and does not speak to the service control manager itself.

## Verify a deployment

- The process stays up. `samples/Service` logs `started: N target(s)` once the tree is composed; make your host say the same.
- `fathom probe` against two or three devices from the same machine and account answers.
- After one interval, samples appear (stdout for the command line; your sink or `/healthz/fathom` for a service).
- Nothing at `Warning` or above repeats in the log; if something does, [Troubleshoot](troubleshoot.md).

## Upgrade and roll back

Fathom is an alpha: a release can change config keys. Before swapping binaries, run the **new** version's
`fathom config validate` against your file; it names any key it no longer accepts. Keep the previous publish folder
or image tag, so rolling back is pointing the unit at it again. If the service keeps history in a database, back the
database up first: [Keep a durable store](durability.md).

## Next steps

- [Harden a deployment](harden-a-deployment.md).
- [Monitor Fathom](monitor-fathom.md).
- [Reliability: what a restart keeps](../concepts/reliability.md).
- [Scale an environment](scale-an-environment.md), before the device count grows.
