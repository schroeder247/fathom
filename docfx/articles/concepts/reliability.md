# Reliability: what a restart keeps

Fathom is a library in your process, so its reliability is your host's plus a small number of things it keeps for
itself. This page says what lives where, what a restart loses, and what running two copies means. The steps are in
[Deploy Fathom](../how-to/deploy.md), [Add resilience](../how-to/resilience.md) and
[Keep a durable store](../how-to/durability.md).

## Where state lives

| State | Lives in | After a restart |
| --- | --- | --- |
| The configuration | the file, the directory or the host's configuration | read again; the process starts from what it says |
| What each target last answered (`Current`) | memory | empty until the first poll answers |
| Samples already taken | memory, unless a `store` sink keeps them | gone, except what the store flushed |
| The phase of each poll within its interval | computed from each target's place in its scope | the same spread as before, so load does not bunch up |
| An open circuit, a rate window, requests in flight | memory | closed and empty: every target is tried again |
| A device's SNMPv3 engine id, boots and clock | memory, learned by discovery | discovered again on the first request |
| A served agent's own engine id and boots | a file, when you name one | boots goes up by one, as RFC 3414 requires |
| A receiver's engine identity | `EngineId` or `EngineIdFile`, else minted | with neither, inform senders discover it again |

A monitor has no history of its own: a reader that attaches late starts from the next sample
([Watching](watching.md)). History is a window over the stream or a sink.

## What to persist

Two things are worth a file on a disk that survives the process.

- **The engine identity of anything you serve.** A manager that has seen boots 7 refuses boots 7 again as a replay,
  so an agent or an inform receiver that restarts without its identity can lock managers out
  ([Use SNMPv3](../how-to/snmpv3.md#3-persist-the-engine-identity)).
- **The samples you cannot take again.** A counter read at 10:00 cannot be read at 10:00 later. Name a `store` sink
  on the watch that matters ([Keep a durable store](../how-to/durability.md)). On shutdown, what was taken by then is
  flushed.

Everything else is rebuilt from the configuration and the network within one poll interval.

## A device that stops answering

One silent device does not slow the others: each target has its own timeout, retransmits and circuit, and the words
that set them cascade from the environment down ([Add resilience](../how-to/resilience.md)). A poll that fails is
counted and logged, the monitor's `Status` says the target is broken, and the health check reports it
([Monitor Fathom](../how-to/monitor-fathom.md)).

## Two copies of one configuration

There is no clustering and no leader election. Two processes on the same configuration both poll every device, and
both evaluate every watch, so each rule matches twice and each sink is written twice.

| You want | Do this |
| --- | --- |
| Availability | run one active process under a supervisor that restarts it (`Restart=on-failure`, a Kubernetes Deployment with one replica); a restart costs one poll interval of data |
| A warm standby | start the second process only when the first is gone; that is your orchestrator's job, not Fathom's |
| More capacity | split the estate: give each process its own environments, so no target is in two files ([Scale an environment](../how-to/scale-an-environment.md)) |
| Traps that survive a restart | have devices send informs, which are retried by the sender, or send to two receivers and de-duplicate downstream |

## Next steps

- [Deploy Fathom](../how-to/deploy.md).
- [Limits and known issues](../reference/limits-and-known-issues.md).
- [Troubleshoot](../how-to/troubleshoot.md).
