<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Configuration, all the way down

One configuration, every section of the options graph, followed from the YAML text to the flat `IConfiguration` map, to the
bound and validated `FathomConfiguration`, to the composed tree, to the plan every leaf ends up polling, and then to
the named things the configuration declares — a device outside any environment, a receiver, an agent — asked for by name. The output under
each layer is from a run of `dotnet run --project samples/Configured`; timestamps and ephemeral ports vary.

## The configuration

```yaml
# One configuration, every section the options graph has. Three things sit under the root, and they answer three
# different questions.
#
#   Environments   The tree: WHERE a device is, and HOW it is reached. An environment is an address space;
#                  its scopes narrow the reach words (Community, User, Timeout, Retries) and the cadence
#                  (Interval, Stagger). Its Variables say WHAT every target beneath pulls; they add up going
#                  down. The deepest level that speaks has the last word, and a level that says nothing costs nothing.
#
#   Watches        Subscriptions: WHICH of the pulled samples to react to (Where), the sinks they feed and the
#                  rules on them. A watch never polls.
#
#   Policies       Enforcement: IF the device is this, THEN this must hold -- over whatever its row said.
#                  In force only where assigned (Policies: [name]); the nearest assignment speaks last.
Fathom:
  Security:                       # composed FIRST (its section says Order = 10): a target may name a user below
    Users:
      - Name: ops
        Auth: HmacSha1
        AuthPassword: ops-auth-passphrase
        Priv: Aes128
        PrivPassword: ops-priv-passphrase

  # Mibs:                         # where extra modules come from; the standard corpus is built in, so this
  #   Directories:                # section is only written when a deployment has vendor modules to import
  #     - /etc/fathom/mibs
  #   Modules:
  #     - /etc/fathom/mibs/ACME-FANS-MIB.mib

  Policies:                       # enforcement: a condition and an effect, in force where a level assigns it
    loopback-retries:
      When: In("127.0.0.0/8")                                          # by where the device is
      Effect: Modify
      Set:
        Retries: 1                # ... so every device on loopback retries once, in whatever scope it sits
    core-community:
      When: Name.StartsWith("core-")                                  # by what the device is called
      Set:                        # Modify is the default effect
        Community: public         # the credential stated once for a class of device, not per row
    vault-is-v3:
      When: ResolvedEndPoint.Port == 18199
      Set:
        User: ops                 # naming a user means v3; vault-1 needs no Version of its own

  Environments:
    lab:                          # one address space: the lab. A second customer's 10.0.0.1 would be a second environment.
      Interval: 00:00:02              # the environment's word: two seconds unless something nearer says otherwise
      Timeout: 00:00:01               # one exchange may take a second
      Retries: 1
      Stagger: 00:00:01               # spread the scopes' first ticks across one second
      Policies: [loopback-retries, core-community, vault-is-v3]   # assigned here: in force for every device in lab
      Variables:                      # what every target in lab pulls
        - Name: counters
          Objects: [sysUpTime.0, ifInOctets.1]
          Interval: 00:00:01          # the variable's own cadence, which the tree's words do not override

      Scopes:
        east:                     # a site; a scope may hold scopes, keyed by path (east/rack-3)
          Interval: 00:00:01      # east polls every second
          Stagger: 00:00:01       # and spreads its own children across a second
          Variables:              # ADDED to what the levels above pull: every level may add, and none has to
            - Objects: [system]   # know what the others said
            - Objects: [ifTable]
              Interval: 00:00:00.5        # interface counters twice a second
          Timeout: 00:00:00.5 # east answers in half a second or not at all
          Logging:
            Kinds:
              Wire: Debug     # east's datagrams and PDUs, on every provider
            Providers:
              Console: Warning    # ... but the console sees only warnings from here down
          Targets:
            core-1:
              Address: 127.0.0.1:18161
            core-2:
              Address: 127.0.0.1:18162
              Interval: 00:00:03      # this target is slow; poll it every three seconds ...
              Variables:              # ... it adds the enterprise subtree to east's two, and names ifTable again
                - Objects: [ifTable]            # ... which re-paces that one pull rather than adding a second
                  Interval: 00:00:01
                - Objects: [1.3.6.1.4.1]        # the enterprise subtree, at the target's cadence
              Channel:
                Timeout: 00:00:00.25            # a conversation fact, not a polling one
                Retries: 0
        west:                     # says nothing: inherits the environment's two seconds
          Targets:
            edge-1:
              Address: 127.0.0.1:18163
              Community: public
              Variables:
                - Objects: [system]       # edge-1 also pulls its system group
        secure:
          Targets:
            vault-1:
              Address: 127.0.0.1:18199

      Targets:                    # a target may also sit directly under the environment
        stray-1:
          Address: 127.0.0.1:18164
          Community: public

  Targets:                        # devices outside any environment (the default one's): reached by name, no variable pulls them
    lab-core-1:
      Address: 127.0.0.1:18161
      Community: not-the-real-one   # the real one arrives from a secret file (see Program.cs); the device refuses this
      Channel:
        Timeout: 00:00:01

  Receivers:                      # where traps and informs arrive; a stream, not a node of the tree
    traps:
      Bind: 127.0.0.1:0           # port 0: any free port
      Buffer: 100
      WhenFull: DropOldest

  Agents:                         # what this process serves; the configuration names it, code supplies the state
    sim:
      Bind: 127.0.0.1:18170
      Community: public
      Concurrency: 4

  Watches:                        # subscriptions: which pulled samples to react to; a watch never polls
    counters:
      Where: Object.Name == "ifInOctets.1"
      Rules:                      # rules on the data are the plane's: every sample it sees, fully stamped
        - When: Object.Name == "ifInOctets.1" && Value > 19000
          Level: Warning
          Message: a busy port

  Logging:                        # logging policy is a word at a level, like Interval: this is context-wide
    Level: Information
```

## The layers

### 1. The configuration

```text
   Fathom:
     Security:                       # composed FIRST (its section says Order = 10): a target may name a user below
       Users:
         - Name: ops
           Auth: HmacSha1
           AuthPassword: ops-auth-passphrase
           Priv: Aes128
           PrivPassword: ops-priv-passphrase
     Policies:                       # enforcement: a condition and an effect, in force everywhere unless assigned somewhere
       loopback-retries:
         When: In("127.0.0.0/8")                                          # by where the device is
         Effect: Modify
         Set:
           Retries: 1                # ... so every device on loopback retries once, in whatever scope it sits
       core-community:
         When: Name.StartsWith("core-")                                  # by what the device is called
         Set:                        # Modify is the default effect
           Community: public         # the credential stated once for a class of device, not per row
       vault-is-v3:
         When: ResolvedEndPoint.Port == 18199
         Set:
           User: ops                 # naming a user means v3; vault-1 needs no Version of its own
     Environments:
       lab:                          # one address space: the lab. A second customer's 10.0.0.1 would be a second environment.
   ...
```

### 2. IConfiguration: the YAML became the flat Section:Key map every provider speaks (reload on change)

```text
   Agents:sim:Bind = 127.0.0.1:18170
   Agents:sim:Community = public
   Agents:sim:Concurrency = 4
   Environments:lab:Interval = 00:00:02
   Environments:lab:Policies:0 = loopback-retries
   Environments:lab:Policies:1 = core-community
   Environments:lab:Policies:2 = vault-is-v3
   Environments:lab:Retries = 1
   Environments:lab:Scopes:east:Interval = 00:00:01
   Environments:lab:Scopes:east:Logging:Kinds:Wire = Debug
   Environments:lab:Scopes:east:Logging:Providers:Console = Warning
   Environments:lab:Scopes:east:Stagger = 00:00:01
   Environments:lab:Scopes:east:Targets:core-1:Address = 127.0.0.1:18161
   Environments:lab:Scopes:east:Targets:core-2:Address = 127.0.0.1:18162
   Environments:lab:Scopes:east:Targets:core-2:Channel:Retries = 0
   Environments:lab:Scopes:east:Targets:core-2:Channel:Timeout = 00:00:00.25
   Environments:lab:Scopes:east:Targets:core-2:Interval = 00:00:03
   Environments:lab:Scopes:east:Targets:core-2:Variables:0:Interval = 00:00:01
   Environments:lab:Scopes:east:Targets:core-2:Variables:0:Objects:0 = ifTable
   Environments:lab:Scopes:east:Targets:core-2:Variables:1:Objects:0 = 1.3.6.1.4.1
   Environments:lab:Scopes:east:Timeout = 00:00:00.5
   Environments:lab:Scopes:east:Variables:0:Objects:0 = system
   Environments:lab:Scopes:east:Variables:1:Interval = 00:00:00.5
   Environments:lab:Scopes:east:Variables:1:Objects:0 = ifTable
   Environments:lab:Scopes:secure:Targets:vault-1:Address = 127.0.0.1:18199
   Environments:lab:Scopes:west:Targets:edge-1:Address = 127.0.0.1:18163
   Environments:lab:Scopes:west:Targets:edge-1:Community = public
   Environments:lab:Scopes:west:Targets:edge-1:Variables:0:Objects:0 = system
   ... 59 keys in all
```

The YAML adapter is the framework's own `FileConfigurationProvider` seam (`YamlConfiguration.cs`, shared with the tour); reload-on-change and path handling come with it.

### 3. The options graph: Bind validates the whole configuration before anything starts

```text
   environment 'lab': Interval=00:00:02 Timeout=00:00:01 Retries=1 Stagger=00:00:01
   security   (SnmpSecurityOptions       ) 1 user(s): ops (HmacSha1/Aes128)
   mibs       (SnmpMibOptions            ) 0 director(ies), 0 module(s)
   identify   (SnmpIdentifyOptions       ) ?
   policies   (FathomPolicyOptions       ) 3: core-community (Modify), loopback-retries (Modify), vault-is-v3 (Modify)
   resilience (FathomResilienceOptions   ) ?
   environments (FathomEnvironmentOptions  ) 1: lab (3 scope(s))
   targets    (SnmpTargetOptions         ) 1: lab-core-1
   receivers  (SnmpReceiverOptions       ) 1: traps @ 127.0.0.1:0, buffer 100 DropOldest
   agents     (SnmpAgentOptions          ) 1: sim @ 127.0.0.1:18170
   watches    (FathomWatchOptions        ) 1: counters (where Object.Name == "ifInOctets.1", 1 rule(s))
   sinks      (FathomSinkOptions         ) ?
   api        (FathomApiOptions          ) ?
```

`FathomConfigurationSections.InOrder`, `Key` and `OptionsType` are generated from the `[OptionsSection]` attributes on the options types, so the sections and their composition order are declared once, on the types.

### 4. A typo stops the deployment, with the path to it

```text
   'ErrorOnUnknownConfiguration' was set on the provided BinderOptions, but the following properties were not found on the instance of Fathom.FathomConfiguration: 'Scopes'
```

`FathomConfiguration.Bind` binds strictly — a key the graph does not have (here a `Scopes:` section at the root, where only `Environments:` may hold one) is refused by name before the graph validator runs; in DI the same binding and validation run under `ValidateOnStart`.

### 5. The host is the context: its own configuration is the configuration, AddFathom() binds it, and what the configuration declares starts with the host

```text
   context fathom  (says nothing)
      environment lab  says: interval 2s stagger 1s
         scope east  says: interval 1s stagger 1s
            target core-1: 127.0.0.1:18161 V2c timeout 0.5s retries 1  (says nothing)
               branch system (1.3.6.1.2.1.1)  (says nothing)
               branch sysUpTime.0 (1.3.6.1.2.1.1.3.0)  says: interval 1s
               branch ifTable (1.3.6.1.2.1.2.2)  says: interval 0.5s
               branch ifInOctets.1 (1.3.6.1.2.1.2.2.1.10.1)  says: interval 1s
            target core-2: 127.0.0.1:18162 V2c timeout 0.25s retries 1  says: interval 3s
               branch system (1.3.6.1.2.1.1)  (says nothing)
               branch sysUpTime.0 (1.3.6.1.2.1.1.3.0)  says: interval 1s
               branch ifTable (1.3.6.1.2.1.2.2)  says: interval 1s
               branch ifInOctets.1 (1.3.6.1.2.1.2.2.1.10.1)  says: interval 1s
               branch 1.3.6.1.4.1 (1.3.6.1.4.1)  (says nothing)
         scope secure  (says nothing)
            target vault-1: 127.0.0.1:18199 V3 timeout 1s retries 1 user ops  (says nothing)
               branch sysUpTime.0 (1.3.6.1.2.1.1.3.0)  says: interval 1s
               branch ifInOctets.1 (1.3.6.1.2.1.2.2.1.10.1)  says: interval 1s
         scope west  (says nothing)
            target edge-1: 127.0.0.1:18163 V2c timeout 1s retries 1  (says nothing)
               branch system (1.3.6.1.2.1.1)  (says nothing)
               branch sysUpTime.0 (1.3.6.1.2.1.1.3.0)  says: interval 1s
               branch ifInOctets.1 (1.3.6.1.2.1.2.2.1.10.1)  says: interval 1s
         target stray-1: 127.0.0.1:18164 V2c timeout 1s retries 1  (says nothing)
            branch sysUpTime.0 (1.3.6.1.2.1.1.3.0)  says: interval 1s
            branch ifInOctets.1 (1.3.6.1.2.1.2.2.1.10.1)  says: interval 1s
      environment default  (says nothing)
         target lab-core-1: 127.0.0.1:18161 V2c timeout 1s retries 2  (says nothing)
            branch 1 (1)  (says nothing)
   core-1's own section of the configuration: Address = 127.0.0.1:18161, Interval = (inherited)
```

The tree's shape is the configuration's shape: the context (`FathomEnvironments`, the root) holds the environment, the environment its scopes and targets. Variables add up: a level adds what it pulls to the levels above, because "what should this device be asked" is a set-valued question. core-1 pulls the environment's two counters and east's two branches; core-2 adds the enterprise subtree and names `ifTable` again, which re-paces it to a second rather than pulling it twice. A target's `Channel` block is a conversation fact and lands on the `SnmpTarget` (core-2's timeout is a quarter second); a policy's `Set` lands there too (every loopback target retries once, vault-1 is v3 with user `ops`); `Interval`/`Stagger` are polling words and land on the node.

### 5b. The logging policy, as the filter rules the framework applies: a level at a node is a rule on the categories under its path

```text
   (every provider) Fathom.Polls                     Information
   Console          Fathom.Polls.lab.east            Warning
   (every provider) Fathom.Reads                     Information
   Console          Fathom.Reads.lab.east            Warning
   (every provider) Fathom.Rules                     Information
   Console          Fathom.Rules.lab.east            Warning
   (every provider) Fathom.Wire                      Information
   (every provider) Fathom.Wire.lab.east             Debug
   Console          Fathom.Wire.lab.east             Warning
```

### 6. The cascade: what one plan becomes at every leaf (environment -> scope -> target -> branch)

```text
   asked: every 10s, 4 objects (the wire words are the target's, settled once: see layer 5)
   fathom/lab/east/core-1/system          every    1s  offset    0s  objects 2
   fathom/lab/east/core-1/sysUpTime.0     every    1s  offset    0s  objects 0
   fathom/lab/east/core-1/ifTable         every  0.5s  offset    0s  objects 2
   fathom/lab/east/core-1/ifInOctets.1    every    1s  offset    0s  objects 1
   fathom/lab/east/core-2/system          every    3s  offset    0s  objects 2
   fathom/lab/east/core-2/sysUpTime.0     every    1s  offset    0s  objects 0
   fathom/lab/east/core-2/ifTable         every    1s  offset    0s  objects 2
   fathom/lab/east/core-2/ifInOctets.1    every    1s  offset    0s  objects 1
   fathom/lab/east/core-2/1.3.6.1.4.1     every    3s  offset    0s  objects 0
   fathom/lab/secure/vault-1/sysUpTime.0  every    1s  offset    0s  objects 0
   fathom/lab/secure/vault-1/ifInOctets.1 every    1s  offset    0s  objects 1
   fathom/lab/west/edge-1/system          every    2s  offset    0s  objects 2
   fathom/lab/west/edge-1/sysUpTime.0     every    1s  offset    0s  objects 0
   fathom/lab/west/edge-1/ifInOctets.1    every    1s  offset    0s  objects 1
   fathom/lab/stray-1/sysUpTime.0         every    1s  offset    0s  objects 0
   fathom/lab/stray-1/ifInOctets.1        every    1s  offset    0s  objects 1
   fathom/default/lab-core-1/1            every   10s  offset    0s  objects 4
```

`plan.With(overrides)` at each container is the same call the tree makes inside `Observe`; `SnmpVariableScope.Refine` is the branch's last word and keeps only the objects under its prefix (the enterprise branch covers none of the four, so it polls nothing). The wire words (timeout, retries) are not on the plan any more: they are the target's, settled once when the tree composed (layer 5).

### 7. The same, observed: each leaf's first tick shows the stagger each container assigned (four seconds of stream)

```text
   9 leaves polling
   east/core-1/ifTable            first tick at +0.55s
   east/core-1/system             first tick at +1.01s
   west/edge-1/ifTable            first tick at +1.34s
   east/core-2/ifTable            first tick at +1.50s
   /stray-1/ifTable               first tick at +1.67s
   west/edge-1/system             first tick at +2.34s
   /stray-1/system                first tick at +2.68s
   east/core-2/system             first tick at +3.51s
```

Offsets come from each container's stagger width divided among its children, in order. `Where` pruned vault-1, so the environment has three children: east at +0, west at +1/3 s, stray-1 at +2/3 s — which is exactly where edge-1 and stray-1 first ticked, one interval later. Inside east, its one-second width spreads core-1 and core-2 half a second apart.

### 8. A device by its name, a keyed service — declared outside any environment, so no variable pulls it; its community came from a secret file

```text
   lab-core-1 -> 127.0.0.1:18161, timeout 1s, community *** (redacted on its own): sysName.0 = core-1
   the secret file overrode the YAML's placeholder: True (the read above answered only because it did)
```

### 9. The receiver the configuration declares, opened when the host started, resolved by its name

```text
   traps bound at 127.0.0.1:54461
   received linkUp: ifIndex.3 = 3
```

### 10. The agent the configuration declares, bound when the host started, resolved by its name as a keyed service

```text
   sim bound at 127.0.0.1:18170: sysName.0 = sim-1
```

### 11. The plane: what the tree's variables pull, one instance for every consumer that asks; a watch is a view of it

```text
   11 leaves pulling sysUpTime.0, ifInOctets.1 every 00:00:01 (and what each scope adds); same instance again: True
   lab/east/core-1 ifIndex.1 = 1
   lab/east/core-1 ifIndex.2 = 2
   lab/east/core-1 ifDescr.1 = eth0
```

The plane is everything the configuration's variables pull, started with the host; every consumer that asks for `FathomDataPlane` shares that one poll, and the `counters` watch is a view of it that feeds its rule.

### 12. Reload: edit the file, and the tree follows — the options re-bind, and the environment composes itself again, keeping what did not change

```text
   before: Fathom:Environments:lab:Interval = 00:00:02; the tree's word: 00:00:02
   after:  Fathom:Environments:lab:Interval = 00:00:09; the tree's word: 00:00:09 (the same root, re-composed; its 11 poll(s) re-paced under the same plane)
```

The options graph re-binds on every file change (`IOptionsMonitor`), and the tree follows it: the same root, the changed environment composed again, the running polls re-paced.

### 13. Health: the SDK's one check under the host's health service — composed, and every watched target answering

```text
   fathom: Degraded — 4 of 6 target(s) have answered (environments=lab, default, targets=6, leaves=11, answered=4, polls=11, answering=9, ticks=36, failures=1, lastFailure=SnmpUnreachableException: '127.0.0.1:18199' did not answer within 2s (2 attempts of 1s))
   and the same state in process, folded up the tree: FathomPollStatus { Polls = 11, Answering = 9, Broken = 0, Ticks = 36, Failures = 1, LastTickAt = 12/21/2026 17:36:11 +00:00, LastDuration = 00:00:00.0061729, LastFailureAt = 12/21/2026 17:36:10 +00:00, LastFailure = SnmpUnreachableException: '127.0.0.1:18199' did not answer within 2s (2 attempts of 1s) }

CONFIGURED-DONE
```

vault-1 is composed but deliberately not served, so the check stays `Degraded` and names the target that did not answer.
