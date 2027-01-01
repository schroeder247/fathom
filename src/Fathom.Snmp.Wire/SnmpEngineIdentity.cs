// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Fathom.Snmp;

/// <summary>
/// An authoritative engine's durable identity: its <b>snmpEngineID</b> (RFC 3411 §5) and its
/// <b>snmpEngineBoots</b> counter (RFC 3414 §2.2). Both must survive a restart, and the RFC says so — this
/// is the type that makes that a one-liner instead of an exercise.
/// <para>
/// <b>Why boots is not bookkeeping.</b> A localized key is derived from the engine ID, and replay protection
/// is derived from (boots, time). An engine's time legitimately goes backwards exactly once — at a reboot —
/// and incrementing boots is the only way to say so. A correct manager refuses an authenticated reply whose
/// clock has run backwards (RFC 3414 §3.2 7b), because that is what a replayed capture looks like. So an
/// agent that restarts with the same boots value is <b>indistinguishable from an attacker</b>, and every
/// manager that had talked to it locks it out — permanently, as far as its cached engine entry is concerned.
/// A v3 agent that does not persist these two facts goes dark the first time it is restarted.
/// </para>
/// <para>
/// <b>Why the engine ID must not be invented per process.</b> It keys the localized credentials, so two
/// agents sharing one engine ID share key material, and an agent that changes its ID on restart invalidates
/// every manager's localized keys and forces rediscovery. <see cref="FromFile(string, uint, TimeProvider)"/>
/// generates one once and keeps it.
/// </para>
/// <para>
/// <b>And the engine's clock goes with them.</b> snmpEngineTime is counted from the start that moved boots,
/// so it is a fact of the identity as well: whatever speaks under it — the engine answering requests, every
/// sender of its traps — tells <see cref="Time"/>, never a count of its own.
/// </para>
/// </summary>
/// <param name="EngineId">The snmpEngineID: 5–32 octets, per RFC 3411 §5.</param>
/// <param name="Boots">snmpEngineBoots — how many times this engine has started since its ID was assigned.</param>
public sealed record SnmpEngineIdentity(ReadOnlyMemory<byte> EngineId, int Boots)
{
    /// <summary>RFC 3411 §5 format byte 5: administratively assigned octets.</summary>
    private const byte AdministrativelyAssignedOctets = 5;

    // The octets are OWNED, never aliased: a positional record over the caller's memory would keep it (so a
    // later write to it silently changes this identity) and compare it by reference (so two reads of the
    // same state file are "different" engines). Copy in, hand out a read-only view, and let equality and
    // hashing speak for the bytes — the value semantics a record promises, done with the BCL's own
    // primitives (MemoryExtensions.SequenceEqual, HashCode.AddBytes) rather than the synthesized compare.
    private readonly byte[] _engineId = Copy(EngineId);

    /// <summary>The snmpEngineID octets (5–32, RFC 3411 §5), as a read-only view — the identity cannot be altered through it.</summary>
    public ReadOnlyMemory<byte> EngineId
    {
        get => _engineId;
        init => _engineId = Copy(value);
    }

    /// <summary>snmpEngineBoots — how many times this engine has started since its ID was assigned.</summary>
    public int Boots { get => ReadClock().Boots; init => _initialBoots = value; }

    private readonly int _initialBoots = Boots;
    private DurableClock? _durable;

    // One clock per engine (RFC 3414 §2.2): snmpEngineTime is the engine's, counted since its boots last
    // moved, and an identity is established once per start — which is when they moved. So the count begins
    // with the identity and is read from it by everything that speaks under it: the engine that answers
    // requests, and every sender of its traps, however many are made and whenever. Counted by each of them
    // from its own construction, a sender made ten minutes after the first told a time ten minutes behind
    // under the same engine ID and boots, which to a receiver is a replay (§3.2 7b).
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly long _began = TimeProvider.System.GetTimestamp();

    /// <summary>An identity whose engine time is counted on <paramref name="timeProvider"/>, from now.</summary>
    /// <param name="engineId">The snmpEngineID: 5–32 octets, per RFC 3411 §5.</param>
    /// <param name="boots">snmpEngineBoots for this run.</param>
    /// <param name="timeProvider">The clock snmpEngineTime advances on.</param>
    public SnmpEngineIdentity(ReadOnlyMemory<byte> engineId, int boots, TimeProvider timeProvider)
        : this(engineId, boots)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _began = timeProvider.GetTimestamp();
    }

    /// <summary>
    /// snmpEngineTime (RFC 3414 §2.2): the whole seconds since this run of the engine began, which is when
    /// this identity was established. One count for the engine: a <c>UsmEngine</c> built on this identity and
    /// every trap sent under it tell this time, so a manager or a receiver that has learned the engine's
    /// clock from one of them finds the next within the window.
    /// </summary>
    public int Time => ReadClock().Time;

    // At the maximum time RFC 3414 §2.2.2 counts a restart. Take one timestamp for both fields.
    internal (int Boots, int Time) ReadClock()
    {
        long seconds = Math.Max(0, _timeProvider.GetElapsedTime(_began).Ticks / TimeSpan.TicksPerSecond);
        long restarts = seconds / int.MaxValue;
        int boots = (int)Math.Min(MaxBoots, _initialBoots + restarts);
        if (restarts > 0) _durable?.Advance(this, boots);
        return (boots, (int)(seconds % int.MaxValue));
    }

    // Share the persistence guard across record copies. A stale process or a copy edited with “with”
    // must never overwrite a newer run's state.
    private sealed class DurableClock(string path, int initialBoots)
    {
        private readonly Lock _gate = new();
        private readonly int _initial = initialBoots;
        private int _saved = initialBoots;

        public void Advance(SnmpEngineIdentity owner, int boots)
        {
            if (Volatile.Read(ref _saved) >= boots) return;
            lock (_gate)
            {
                if (_saved >= boots) return;
                Started(path, stored =>
                {
                    if (owner._initialBoots != _initial || stored is null || stored.Boots != _saved
                        || !stored.EngineId.Span.SequenceEqual(owner.EngineId.Span))
                        throw new InvalidOperationException("The persisted engine identity changed before the clock rolled over.");
                    return new SnmpEngineIdentity(owner.EngineId, boots);
                });
                Volatile.Write(ref _saved, boots);
            }
        }
    }

    /// <summary>The clock <see cref="Time"/> is counted on.</summary>
    internal TimeProvider TimeProvider => _timeProvider;

    private static byte[] Copy(ReadOnlyMemory<byte> engineId)
        => engineId.Length is >= 5 and <= 32 ? engineId.ToArray()
            : throw new ArgumentException("snmpEngineID requires 5–32 octets (RFC 3411 §5)", nameof(engineId));

    /// <summary>Value equality: the same octets and starting boots count, stable as the clock advances.</summary>
    public bool Equals(SnmpEngineIdentity? other)
        => other is not null && _initialBoots == other._initialBoots && _engineId.AsSpan().SequenceEqual(other._engineId);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(_engineId);
        hash.Add(_initialBoots);
        return hash.ToHashCode();
    }

    /// <summary>The identity as an operator reads it: the hex engine ID and the boots count (never the array's type name).</summary>
    public override string ToString() => $"{Convert.ToHexString(_engineId)} boots={Boots.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>RFC 3414 §2.2: boots latches here rather than wrapping, and a latched engine is never timely.</summary>
    public const int MaxBoots = int.MaxValue;

    /// <summary>
    /// Build an identity around an engine ID you already have (a vendor-assigned one, or a value your
    /// configuration carries), with the boots counter you are responsible for advancing.
    /// </summary>
    /// <param name="engineId">The snmpEngineID; 5–32 octets.</param>
    /// <param name="boots">snmpEngineBoots for this run — one higher than the previous run's.</param>
    /// <param name="timeProvider">The clock <see cref="Time"/> advances on; the system clock if null.</param>
    public static SnmpEngineIdentity FromEngineId(byte[] engineId, int boots = 1, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(engineId);
        if (engineId.Length is < 5 or > 32) throw new ArgumentException("snmpEngineID must be 5–32 octets (RFC 3411 §5)", nameof(engineId));
        ArgumentOutOfRangeException.ThrowIfNegative(boots);
        return new SnmpEngineIdentity(engineId, boots, timeProvider ?? TimeProvider.System);
    }

    /// <summary>
    /// Mint a fresh RFC 3411 §5 engine ID — your enterprise number, format 5 (administratively assigned
    /// octets), and 16 cryptographically random octets. Unique without enumerating hardware.
    /// <para>
    /// This is a <b>new</b> identity every call, so it belongs at provisioning time, not at startup: an
    /// agent that mints one per process has a different identity on every restart.
    /// <see cref="FromFile(string, uint, TimeProvider)"/> is the startup form.
    /// </para>
    /// </summary>
    /// <param name="enterpriseNumber">
    /// Your organisation's IANA Private Enterprise Number. The documentation's examples use 99999, which is
    /// assigned to nobody — fine in a lab, wrong in production, where a collision means two engines share
    /// key-localization material.
    /// </param>
    /// <param name="timeProvider">The clock <see cref="Time"/> advances on; the system clock if null.</param>
    public static SnmpEngineIdentity Create(uint enterpriseNumber, TimeProvider? timeProvider = null)
    {
        if (enterpriseNumber is 0 or > 0x7FFFFFFF)
            throw new ArgumentOutOfRangeException(nameof(enterpriseNumber), enterpriseNumber, "an IANA Private Enterprise Number is 1..2147483647");

        var id = new byte[4 + 1 + 16];
        // RFC 3411 §5: the first four octets are the enterprise number with the high bit SET, which is what
        // distinguishes this format from the pre-RFC 3411 layout.
        id[0] = (byte)(0x80 | ((enterpriseNumber >> 24) & 0x7F));
        id[1] = (byte)((enterpriseNumber >> 16) & 0xFF);
        id[2] = (byte)((enterpriseNumber >> 8) & 0xFF);
        id[3] = (byte)(enterpriseNumber & 0xFF);
        id[4] = AdministrativelyAssignedOctets;
        RandomNumberGenerator.Fill(id.AsSpan(5));
        return new SnmpEngineIdentity(id, 1, timeProvider ?? TimeProvider.System);
    }

    /// <summary>
    /// The startup form: read this engine's identity from <paramref name="path"/>, <b>increment the boots
    /// counter</b>, write it back, and return the run's identity. On first use it mints an engine ID with
    /// <see cref="Create"/> and starts boots at 1.
    /// <para>
    /// Call it <b>once per process start</b>, before serving — that is what makes the count mean what RFC
    /// 3414 §2.2 says it means. The file is the non-volatile storage the RFC requires; put it somewhere that
    /// survives (a state directory, not <c>/tmp</c>), and back it up with the credentials it belongs to.
    /// </para>
    /// </summary>
    /// <param name="path">The state file. Its directory is created if missing.</param>
    /// <param name="enterpriseNumber">Your IANA Private Enterprise Number, used only when minting a new ID.</param>
    /// <param name="timeProvider">The clock <see cref="Time"/> advances on; the system clock if null.</param>
    public static SnmpEngineIdentity FromFile(string path, uint enterpriseNumber, TimeProvider? timeProvider = null)
        => Started(path, stored => stored is null
            ? Create(enterpriseNumber, timeProvider)
            : new SnmpEngineIdentity(stored.EngineId, NextBoots(stored), timeProvider ?? TimeProvider.System));

    /// <summary>
    /// The startup form for an engine ID that is <b>given</b> — a vendor-assigned one, a value the
    /// configuration carries — rather than minted: the identity is <paramref name="engineId"/>, and
    /// <paramref name="path"/> is where its boots counter is kept, read, incremented and written back as
    /// <see cref="FromFile(string, uint, TimeProvider)"/> does it.
    /// <para>
    /// Being handed the ID does not excuse the count. RFC 3414 §2.2 wants snmpEngineBoots in non-volatile
    /// storage whoever chose the ID, and §3.2 (7a) rests on it: an engine that starts every run at the same
    /// boots value accepts yesterday's captured request again as soon as its restarted clock comes back
    /// within 150 seconds of the capture.
    /// </para>
    /// <para>
    /// The count only ever advances. A file that last held another engine ID keeps its count under the new
    /// one: starting again at 1 is what the RFC permits for an ID never used before, and a file cannot know
    /// that — an ID set back to one it held earlier would meet its own old traffic at the old count.
    /// </para>
    /// </summary>
    /// <param name="path">The state file. Its directory is created if missing.</param>
    /// <param name="engineId">The snmpEngineID; 5–32 octets.</param>
    /// <param name="timeProvider">The clock <see cref="Time"/> advances on; the system clock if null.</param>
    public static SnmpEngineIdentity FromFile(string path, byte[] engineId, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(engineId);
        if (engineId.Length is < 5 or > 32) throw new ArgumentException("snmpEngineID must be 5–32 octets (RFC 3411 §5)", nameof(engineId));
        return Started(path, stored => new SnmpEngineIdentity(engineId, stored is null ? 1 : NextBoots(stored), timeProvider ?? TimeProvider.System));
    }

    /// <summary>
    /// Where an engine whose ID is given keeps its boots counter when nothing names a file: one file per
    /// engine ID, <c>fathom-snmp/engines/{engine ID as hex}.state</c>, under the directory a service manager
    /// gives the process for its state (systemd's <c>STATE_DIRECTORY</c>, from <c>StateDirectory=</c>) or,
    /// with none, under the account's local application data — where Fathom's other per-account state lives.
    /// </summary>
    /// <param name="engineId">The snmpEngineID.</param>
    /// <exception cref="IOException">The process has neither directory, so there is nowhere the count would survive it.</exception>
    public static string StateFile(ReadOnlySpan<byte> engineId)
    {
        // systemd hands over a list when a unit declares several directories, separated as a search path is
        // (a colon, where systemd runs); the first is the unit's own.
        string root = Environment.GetEnvironmentVariable("STATE_DIRECTORY")?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (root.Length == 0)
            throw new IOException(
                "this account has no local application data directory and STATE_DIRECTORY is not set, so there is nowhere to keep snmpEngineBoots across a restart");
        return Path.Combine(root, "fathom-snmp", "engines", Convert.ToHexString(engineId) + ".state");
    }

    // One start of one engine, counted: read what the file holds, let the caller say what this run's identity
    // is, and put it back so that the next start reads it.
    private static SnmpEngineIdentity Started(string path, Func<SnmpEngineIdentity?, SnmpEngineIdentity> run)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);

        // A lock file rather than the state file itself, because the update is a RENAME and a process
        // cannot portably rename over a handle it holds open.
        using FileStream gate = Lock(full + ".lock");

        SnmpEngineIdentity next = run(File.Exists(full) ? FromText(File.ReadAllText(full, Encoding.UTF8), full) : null);

        // Write-then-rename, because the obvious form is not safe here. Truncating the file and writing
        // into it leaves a window in which the file exists and is EMPTY — and an empty state file reads as
        // a first start, which mints a new engine ID and resets the counter. A crash badly timed by a few
        // microseconds would therefore invalidate every manager's localized keys across the environment, which
        // is a far worse outcome than the crash. A rename is atomic: the file is either the old identity or
        // the new one, never nothing.
        string staging = full + ".tmp";
        using (var writing = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] payload = Encoding.UTF8.GetBytes(Format(next));
            writing.Write(payload, 0, payload.Length);
            writing.Flush(flushToDisk: true);   // to the DEVICE: a counter that survives the process but not
                                                // the host is not the non-volatile storage RFC 3414 §2.2 asks for
        }
        Replace(staging, full);
        next._durable = new DurableClock(full, next._initialBoots);
        return next;
    }

    // The rename waits for its turn the same way the lock does. On Windows a rename over a file that another
    // handle has open without FileShare.Delete is refused (ERROR_ACCESS_DENIED → UnauthorizedAccessException),
    // and the ordinary way such a handle exists is a reader that opened the file a moment ago — a monitoring
    // script, a backup, another agent's read — and will close it in microseconds. Failing the update over that
    // would be the same mistake the lock avoids: an exception on the durability path over an ordinary event.
    // Same bounded, jittered wait, same give-up message shape.
    private static void Replace(string staging, string destination)
    {
        long started = TimeProvider.System.GetTimestamp();
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(staging, destination, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && TimeProvider.System.GetElapsedTime(started) < LockTimeout)
            {
                Backoff(attempt);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"'{destination}' stayed open in another process for more than {LockTimeout.TotalSeconds:0} seconds, " +
                    "so the engine's updated boot counter could not be moved into place; the previous identity is intact.", ex);
            }
        }
    }

    // Short, jittered: several processes released together must not collide again in lockstep.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "retry jitter for a file lock — timing spread, not a secret; nothing here is guessable to any advantage")]
    // RS0030: a blocking backoff inside the synchronous retry of a file lock another process holds -- nothing waits
    // on it to observe time, so there is no clock to inject.
#pragma warning disable RS0030
    private static void Backoff(int attempt) => Thread.Sleep(Math.Min(50, 1 + attempt) + Random.Shared.Next(5));
#pragma warning restore RS0030

    /// <summary>How long to wait for another starting process to finish its update before giving up.</summary>
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    // A lock, not a try-lock. Two containers coming up against a shared volume is an ordinary event, and the
    // loser should WAIT for its turn rather than fail to start — an exception here would take down the agent
    // whose durability this whole type exists to provide. FileShare.None is the mutual exclusion; the retry
    // is what turns "someone else has it" from an error into a queue.
    // §0a: Polly rejected — but NOT because this path is static and synchronous: Polly v8 pipelines are
    // synchronous (ResiliencePipeline.Execute) and perfectly constructible as a `static readonly` field, so
    // that earlier reason was simply wrong. The real reason is the shape of the wait. This retries until a
    // WALL-CLOCK DEADLINE and then throws a tailored IOException naming the file and what it serialises;
    // Polly models ATTEMPTS, not deadlines, so the equivalent is AddTimeout wrapping AddRetry(int.MaxValue)
    // and catching TimeoutRejectedException to re-shape it — more moving parts for the same twelve lines,
    // and one more place for the give-up message to get lost. The deadline is read from TimeProvider.System, as
    // every clock read in the library is: no seam exists on a static path to inject another, and nothing here is
    // scheduled or windowed that a test would time-travel, but there is still one clock, not two.
    // A named Mutex is no replacement for the lock file, as it was for the MIB signing key: it is one machine's,
    // and this file is shared by containers on one volume, which is exactly the case the lock exists for.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "retry jitter for a file lock — timing spread, not a secret; nothing here is guessable to any advantage")]
    private static FileStream Lock(string path)
    {
        long started = TimeProvider.System.GetTimestamp();
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (TimeProvider.System.GetElapsedTime(started) < LockTimeout)
            {
                Backoff(attempt);
            }
            catch (IOException ex)
            {
                throw new IOException(
                    $"another process has held '{path}' for more than {LockTimeout.TotalSeconds:0} seconds. " +
                    "That file serialises snmpEngineBoots updates; if no other agent is starting, delete it.", ex);
            }
        }
    }

    /// <summary>This run's snmpEngineBoots, given what the last run's state file holds.</summary>
    private static int NextBoots(SnmpEngineIdentity stored)
    {
        // RFC 3414 §2.2: the counter does not wrap — wrapping would silently make yesterday's captured
        // traffic timely again — and an engine that has exhausted it "must be re-configured" with a new
        // snmpEngineID.
        //
        // Refusing to start is the only useful thing to do about that. Handing back a latched identity
        // produces an agent that binds its port, accepts requests, and authenticates none of them, because
        // an engine at the ceiling is never timely (RFC 3414 §3.2 7) — dark, with the reason a number in a
        // file nobody is looking at. An exception at startup names it.
        if (stored.Boots >= MaxBoots)
            throw new InvalidOperationException(
                $"snmpEngineBoots has reached its RFC 3414 §2.2 ceiling ({MaxBoots}) for engine " +
                $"{Convert.ToHexString(stored.EngineId.Span)}. The counter must not wrap, so this engine has to be " +
                "re-provisioned with a new snmpEngineID — delete the state file (to mint one, or to begin the count " +
                "of the one now configured), and re-localize every manager's credentials against it. Starting " +
                "would bind a port and authenticate nothing.");

        return stored.Boots + 1;
    }

    /// <summary>Render the state file: two <c>key = value</c> lines, so an operator can read and audit it.</summary>
    /// <param name="identity">The identity to render.</param>
    public static string Format(SnmpEngineIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return $"engineId = {Convert.ToHexString(identity.EngineId.Span)}\nboots = {identity.Boots.ToString(CultureInfo.InvariantCulture)}\n";
    }

    /// <summary>Parse a state file, or null when it is empty (a first start).</summary>
    /// <param name="text">The file's contents.</param>
    /// <param name="path">The file's path, named in any error so a bad file is findable.</param>
    public static SnmpEngineIdentity? FromText(string text, string path = "engine state")
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.AsSpan().Trim().IsEmpty) return null;

        byte[]? engineId = null;
        int? boots = null;
        foreach ((string key, string value) in KeyValueText.Lines(text))
        {
            if (key.Equals("engineId", StringComparison.OrdinalIgnoreCase))
            {
                try { engineId = Convert.FromHexString(value); }
                catch (FormatException) { throw new FormatException($"{path}: 'engineId' is not hex"); }
            }
            else if (key.Equals("boots", StringComparison.OrdinalIgnoreCase))
            {
                boots = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int b)
                    ? b
                    : throw new FormatException($"{path}: 'boots' is not a non-negative integer");
            }
            // an unknown key is passed over: nothing here is a credential, and both lines a state needs are required below
        }

        // A half-written state file is worse than none: minting a fresh engine ID because the boots line was
        // lost would invalidate every manager's localized keys. Refuse it and let an operator look.
        if (engineId is null || boots is null)
            throw new FormatException($"{path}: an engine state file needs both 'engineId' and 'boots'; found {(engineId is null ? "no engineId" : "no boots")}");
        if (engineId.Length is < 5 or > 32)
            throw new FormatException($"{path}: snmpEngineID must be 5–32 octets (RFC 3411 §5), found {engineId.Length}");
        return new SnmpEngineIdentity(engineId, boots.Value);
    }
}
