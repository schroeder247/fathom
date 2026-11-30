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
/// every manager's localized keys and forces rediscovery. <see cref="FromFile"/> generates one once and
/// keeps it.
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
    public int Boots { get; init; } = Boots;

    private static byte[] Copy(ReadOnlyMemory<byte> engineId) => engineId.ToArray();

    /// <summary>Value equality: the same octets and the same boots count.</summary>
    public bool Equals(SnmpEngineIdentity? other)
        => other is not null && Boots == other.Boots && _engineId.AsSpan().SequenceEqual(other._engineId);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(_engineId);
        hash.Add(Boots);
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
    public static SnmpEngineIdentity FromEngineId(byte[] engineId, int boots = 1)
    {
        ArgumentNullException.ThrowIfNull(engineId);
        if (engineId.Length is < 5 or > 32) throw new ArgumentException("snmpEngineID must be 5–32 octets (RFC 3411 §5)", nameof(engineId));
        ArgumentOutOfRangeException.ThrowIfNegative(boots);
        return new SnmpEngineIdentity(engineId, boots);
    }

    /// <summary>
    /// Mint a fresh RFC 3411 §5 engine ID — your enterprise number, format 5 (administratively assigned
    /// octets), and 16 cryptographically random octets. Unique without enumerating hardware.
    /// <para>
    /// This is a <b>new</b> identity every call, so it belongs at provisioning time, not at startup: an
    /// agent that mints one per process has a different identity on every restart. <see cref="FromFile"/>
    /// is the startup form.
    /// </para>
    /// </summary>
    /// <param name="enterpriseNumber">
    /// Your organisation's IANA Private Enterprise Number. The documentation's examples use 99999, which is
    /// assigned to nobody — fine in a lab, wrong in production, where a collision means two engines share
    /// key-localization material.
    /// </param>
    public static SnmpEngineIdentity Create(uint enterpriseNumber)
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
        return new SnmpEngineIdentity(id, 1);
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
    public static SnmpEngineIdentity FromFile(string path, uint enterpriseNumber)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);

        // A lock file rather than the state file itself, because the update is a RENAME and a process
        // cannot portably rename over a handle it holds open.
        using FileStream gate = Lock(full + ".lock");

        SnmpEngineIdentity next = Advance(
            File.Exists(full) ? FromText(File.ReadAllText(full, Encoding.UTF8), full) : null,
            enterpriseNumber);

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
    private static void Backoff(int attempt) => Thread.Sleep(Math.Min(50, 1 + attempt) + Random.Shared.Next(5));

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

    private static SnmpEngineIdentity Advance(SnmpEngineIdentity? stored, uint enterpriseNumber)
    {
        if (stored is null) return Create(enterpriseNumber);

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
                "re-provisioned with a new snmpEngineID — delete the state file to mint one, and re-localize " +
                "every manager's credentials against it. Starting would bind a port and authenticate nothing.");

        return stored with { Boots = stored.Boots + 1 };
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
            // unknown keys are ignored, as everywhere else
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
