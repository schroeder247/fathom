// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.PowerShell;

/// <summary>
/// What every cmdlet here needs: a device to talk to, and the session's config to talk through.
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything comes from the config.</b> The channel is minted by the config's factory over its one
/// socket set — a socket set per invocation would run a busy host out of ports — with the config's MIB
/// deserialising on reception and its logging policy applied, so a read from the shell is the same read the
/// tree makes. Names resolve against the config's MIB; a target name resolves against the config's tree.
/// The module holds no state of its own: what a session has, its config has.
/// </para>
/// <para>
/// Every verb is named through the <c>Verbs*</c> constants rather than as a string, so an unapproved
/// PowerShell verb is a <b>compile error</b> — not an analyzer, not a warning at import time.
/// </para>
/// </remarks>
public abstract class SnmpCmdletBase : FathomCmdlet, IDisposable
{
    /// <summary>Only this module's cmdlets derive from it: a base open to other assemblies is an extension point nobody designed.</summary>
    private protected SnmpCmdletBase()
    {
    }

    private IDisposable? _listening;

    // The words said on the command line, bound before the first record: what overrides a device the config holds. A
    // word bound from a piped row's property is that row's, and a row naming a device the config holds (Get-SnmpTarget's
    // output) echoes its config, unset words and all (beta DOCS-001).
    private HashSet<string> _said = [];

    /// <summary>
    /// With <c>-Verbose</c> (or <c>$VerbosePreference</c> set to show it), this invocation's reads say how they went:
    /// each request, retransmit and error-status, as verbose records — written after each pipeline item and at the end.
    /// </summary>
    protected override void BeginProcessing()
    {
        _said = [.. MyInvocation.BoundParameters.Keys];
        bool verbose = MyInvocation.BoundParameters.TryGetValue("Verbose", out object? bound)
            ? bound is SwitchParameter { IsPresent: true }
            : GetVariableValue("VerbosePreference") is ActionPreference preference && preference is not (ActionPreference.SilentlyContinue or ActionPreference.Ignore);
        if (verbose && PowerShellLog.Of(Session) is { } log) _listening = log.Listen();
    }

    /// <summary>What the reads said, for a <c>-Verbose</c> invocation; a derived end calls this last.</summary>
    protected override void EndProcessing()
    {
        if (_listening is not null) this.WriteLog(Session);
    }

    /// <summary>Closes the <c>-Verbose</c> scope, however the invocation ended.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Closes the <c>-Verbose</c> scope.</summary>
    /// <param name="disposing">Whether this is <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;
        _listening?.Dispose();
        _listening = null;
    }

    /// <summary>
    /// The device: a target's name in the config (<c>core-1</c>), several by a scope's path (<c>campus/hq</c>), a wildcard
    /// (<c>core-*</c>, <c>campus/*/sw-?</c>) or <c>*</c> for all of them, an address (<c>host</c>, <c>host:port</c>,
    /// <c>[::1]:161</c>), a <see cref="SnmpTarget"/>, a node of the tree, or a row with a <c>Target</c>,
    /// <c>Address</c>, <c>ComputerName</c>, <c>HostName</c>, <c>IPAddress</c>, <c>Host</c> or <c>Name</c>
    /// column — so the tree and a spreadsheet both pipe straight into a read:
    /// <c>(Get-FathomConfig).Environments | Get-SnmpValue sysName.0</c>,
    /// <c>Import-Csv hosts.csv | Get-SnmpValue -Object sysName.0</c>.
    /// </summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true, ParameterSetName = "Device")]
    [Alias("ComputerName", "Address", "Name")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public virtual object Target { get; set; } = string.Empty;

    /// <summary>The community string, for an address given here; <c>public</c> when not given.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [SecretTextTransformation(Blank = "public")]
    public string Community { get; set; } = "public";

    /// <summary>
    /// How long one exchange may take: seconds (<c>5</c>), or with a unit (<c>500ms</c>, <c>2s</c>, <c>1m</c>), or
    /// a timespan (<c>00:00:02</c>). <c>-TimeoutSeconds</c> still binds, as the alias it used to be.
    /// </summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [Alias("TimeoutSeconds")]
    [IntervalTransformation(Blank = "5s")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How many times a request is sent again after the first goes unanswered; 2 when not given, so a silent
    /// device costs three timeouts. <c>-Retries 0</c> asks once.
    /// </summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [ValidateRange(0, 100)]
    [BlankIsUnset(2)]
    public int Retries { get; set; } = 2;

    /// <summary>The protocol version, for an address given here; v2c when not given. <c>V3</c> needs <see cref="User"/>.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [SnmpVersionTransformation]
    public SnmpVersion? Version { get; set; }

    /// <summary>
    /// For SNMPv3: a user the config declares (<c>Set-FathomConfig</c> with a <c>Security</c> section), by
    /// name. Naming one implies <c>-Version V3</c>. Passphrases never travel as parameters.
    /// </summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [Alias("UserName")]
    [BlankIsUnset(null)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? User { get; set; }

    /// <summary>
    /// <b>Several devices are each device in turn.</b> <c>-Target core-1, core-2</c> is the shell's first idiom for
    /// "these", and the cmdlet guidelines ask it of every parameter that names what is acted on: an array is processed
    /// exactly as if its devices had been piped, one <see cref="ProcessTarget"/> each.
    /// </summary>
    protected sealed override void ProcessRecord()
    {
        foreach (object device in (Several(Target) ?? [Target]).SelectMany(Beneath))
        {
            Target = device;
            ProcessOne();
        }

        if (_listening is not null) this.WriteLog(Session);
    }

    // A name of several devices -- a scope's path (campus/hq), the whole config (*), a wildcard (core-*, campus/*/sw-?) -- is
    // each of them, as the command line has it. A device's own name comes first, and a word that names nothing in the
    // config is left as it is, for an address or the error that says it is neither.
    private IEnumerable<object> Beneath(object device)
    {
        if ((device is PSObject wrapped ? wrapped.BaseObject : device) is not string word || SnmpPaths.Several(Session, word) is not { } within) return [device];
        if (within.Count > 0) return within;
        Unusable(new ErrorRecord(new ItemNotFoundException($"no target in the config matches '{word}'"), "TargetNotFound", ErrorCategory.ObjectNotFound, word));
        return [];
    }

    // One unusable item -- a name nothing answers to, a row with no device column -- is that item's error, and the
    // items beside it are still processed: a list with one decommissioned host in it is the list most worth reading.
    private void ProcessOne()
    {
        try { ProcessTarget(); }
        catch (UnusableTargetException unusable) { Unusable(unusable.ErrorRecord); }
        catch (SnmpException refused) { ThrowTerminatingError(Record(refused, Target)); }   // an argument's, before anything was sent: a read's own failure is Failed
    }

    /// <summary>What to do with an item that names no usable device: its own non-terminating error.</summary>
    /// <param name="refusal">Why, with the item as its target object.</param>
    private protected virtual void Unusable(ErrorRecord refusal) => WriteError(refusal);

    // The refusal of one pipeline item, as the record the shell shows for it. A type of its own, so the loop above
    // catches this and nothing else the shell throws through a cmdlet (a stopped pipeline is a RuntimeException too).
    private sealed class UnusableTargetException : RuntimeException
    {
        public UnusableTargetException()
        {
        }

        public UnusableTargetException(string message)
            : base(message)
        {
        }

        public UnusableTargetException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public UnusableTargetException(string message, string id, ErrorCategory category, object? item, Exception? inner = null)
            : base(message, inner, new ErrorRecord(new ItemNotFoundException(message, inner), id, category, item))
        {
        }
    }

    /// <summary>Act on the one device <see cref="Target"/> names now.</summary>
    protected abstract void ProcessTarget();

    // What `-Target a, b` binds: the shell's object[], or a list a script built. A name, a device, a node
    // and a row are each one device, whatever interfaces they happen to carry.
    private static IEnumerable<object>? Several(object target) => target switch
    {
        PSObject { BaseObject: PSCustomObject } => null,
        PSObject wrapped => Several(wrapped.BaseObject),
        string or SnmpTarget or IFathomTargetNode or System.Net.IPEndPoint or System.Net.IPAddress => null,
        System.Collections.IList many => many.Cast<object>(),
        _ => null,
    };

    /// <summary>The modules the config knows as types: what a name's compiled shape is looked up in.</summary>
    protected internal MibTypes Types => Session.Types;

    /// <summary>The target this invocation addresses.</summary>
    protected SnmpTarget Device => Destination.Target;

    // Keep the selection with the effective profile, including when it is queued for parallel processing.
    private protected readonly record struct Selection(SnmpTarget Target, IFathomTargetNode? Node = null)
    {
        internal ISnmpChannel Open(ISnmpChannelFactory factory)
            => Node is null ? factory.Create(Target) : factory.Create(Node, Target);
    }

    private protected Selection Destination => Resolve(Target);

    /// <summary>A channel to it, minted by the config.</summary>
    protected ISnmpChannel Open() => Destination.Open(Session.Channels);

    // A device the config holds -- by name, as a node piped from a scope -- is what the
    // config says it is, with this call's words over it (Override). A node piped from a scope took the
    // config's words alone, so -Timeout, -Retries and -Community applied to `-Target core-1` and not to
    // `$scope | Get-SnmpValue`, the same device.
    private Selection Resolve(object target) => (target is PSObject wrapped ? wrapped.BaseObject : target) switch
    {
        SnmpTarget device => new(device),
        IFathomTargetNode node => new(Override(node.Target, held: true), node),
        string name when Held(name, null, null) is { } node => new(Override(node.Target, held: true), node),
        // An address as the shell's own accelerator writes one ([ipaddress]'10.0.0.5'), or as Resolve-DnsName and Dns answer:
        // the same device as its text. Read as a row it would be its Address property, the obsolete reversed integer.
        System.Net.IPAddress address => Resolve(address.ToString()),
        // An endpoint as the SDK hands one out: where a receiver listens ($receiver.EndPoint), where a listener serves.
        System.Net.IPEndPoint endpoint => new(Override(new SnmpTarget
        {
            Name = endpoint.ToString(),
            EndPoint = endpoint,
            Community = Community,
            Timeout = Timeout,
        })),
        string address => new(Override(new SnmpTarget
        {
            Name = address,
            EndPoint = ParseAddress(address),
            Community = Community,
            Timeout = Timeout,
        })),
        // Anything else names its device by a property, as a row does: a row from Import-Csv, ConvertFrom-Json or
        // [pscustomobject], and equally a directory's computer object or a record a script's own class declares.
        _ => FromRow(PSObject.AsPSObject(target)),
    };

    /// <summary>The columns a row may name its device by, in the order they are trusted.</summary>
    private static readonly string[] AddressColumns = ["Target", "Address", "ComputerName", "DNSHostName", "HostName", "IPAddress", "Host", "Name"];

    // A row's device: its address column, named by its Name column when it has both -- so a spreadsheet of
    // names and addresses reads as names, and a row naming a device the config already knows is that device.
    private Selection FromRow(PSObject row)
    {
        string? Column(string name) => row.Properties[name]?.Value is { } value && value.ToString() is { Length: > 0 } text ? text.Trim() : null;

        // A row naming a device the config holds is that device, whatever address it also carries: Get-SnmpTarget's
        // rows carry both, and the device is the config's, its words and all (beta DOCS-001).
        // One that also says its environment, as those rows do, is that environment's, whatever else has the name.
        if (Column("Name") is { } held && Held(held, Column("Environment"), Column("Scope")) is { } known) return new(Override(known.Target, held: true), known);
        string address = AddressColumns.Select(Column).FirstOrDefault(value => value is not null)
            ?? throw new UnusableTargetException(
                $"'{row}' names no device: give a name in the config, an address, a target, or an object with one of the properties {string.Join(", ", AddressColumns)}",
                "NoTargetProperty", ErrorCategory.InvalidData, row);
        Selection target = Resolve(address);
        return Column("Name") is { } name && !string.Equals(name, address, StringComparison.Ordinal) && Held(address, null, null) is null
            ? new(target.Target with { Name = name })
            : target;
    }

    // The device the config holds by that name. A name several have is that item's refusal, saying where each is: the
    // first of them would be another device's values as if right, and a write on a device nobody named.
    private IFathomTargetNode? Held(string name, string? environment, string? scope)
    {
        try { return SnmpPaths.Target(Session, name, environment, scope); }
        catch (InvalidOperationException shared)
        {
            string[] places = [.. Session.Environments.Targets.OfType<FathomTargetNode>()
                .Where(node => string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)).Select(node => node.Path.Replace('.', '/'))];
            throw new UnusableTargetException(
                $"the config has {places.Length} targets named '{name}': give the path of the one you mean, {string.Join(" or ", places)}", "AmbiguousTarget", ErrorCategory.InvalidArgument, name, shared);
        }
    }

    // An address is checked where it is given, so a name the config does not hold and no host answers to is
    // refused before anything is sent, as the name it most likely is -- not as a DNS failure at the first read.
    internal static System.Net.EndPoint ParseAddress(string address)
    {
        try
        {
            System.Net.EndPoint endpoint = SnmpAddress.Parse(address);
            if (endpoint is System.Net.DnsEndPoint host) SnmpAddress.ResolveHost(host.Host);
            return endpoint;
        }
        catch (FormatException bad)
        {
            // The shell's own vocabulary for "there is nothing by that name": ObjectNotFound, an id a script can
            // match, and the name as the target object.
            string message = $"no target named '{address}' in the config, and it is not an address: {bad.Message}";
            throw new UnusableTargetException(message, "TargetNotFound", ErrorCategory.ObjectNotFound, address, bad);
        }
    }

    // A named target is what the config says it is; a word given here beside the name is the operator's override
    // of it. A device the config holds takes the command line's words only (held); an address takes a row's too.
    private SnmpTarget Override(SnmpTarget target, bool held = false)
    {
        bool Said(string word) => held ? _said.Contains(word) : MyInvocation.BoundParameters.ContainsKey(word);
        if (Said(nameof(Community))) target = target with { Community = Community };
        if (Said(nameof(Timeout))) target = target with { Timeout = Timeout };
        if (Said(nameof(Retries))) target = target with { Retries = Retries };
        if (Said(nameof(Version)) && Version is { } version) target = target with { Version = version };
        if (Said(nameof(User)) && User is { Length: > 0 } user)
        {
            IReadOnlyDictionary<string, UsmUser> users = Session.Services.GetRequiredService<IUsmUserStore>().GetUsers();   // the credentials themselves, deliberately: Options withholds them
            if (!users.TryGetValue(user, out UsmUser? known))
                throw FathomRefusals.Refused(
                    $"'{user}' is not a user the config declares; declare it with Add-SnmpUser (known: {(users.Count == 0 ? "none" : string.Join(", ", users.Keys))})",
                    "UserNotDeclared", ErrorCategory.ObjectNotFound, user);
            target = target with { Version = SnmpVersion.V3, User = known };
        }

        if (target is { Version: SnmpVersion.V3, User: null })
            throw FathomRefusals.Refused("-Version V3 needs a user: say one the config declares with -User (Add-SnmpUser declares it)", "UserRequired", ErrorCategory.InvalidArgument, target.Name);

        return target;
    }

    /// <summary>
    /// <b>Emit a stream as a stream.</b> One object at a time, on the pipeline thread, so the shell sees row
    /// one while row two is still in flight and a downstream operator can act on it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The SDK yields to the metal; this is where that reaches the shell. A cmdlet may only call
    /// <c>WriteObject</c> from the pipeline thread, so each step is awaited here and written there — but the
    /// stream is never materialised, which is the whole point.
    /// </para>
    /// <para>
    /// It is also what makes <c>| Select-Object -First 1</c> honest. PowerShell ends an upstream command by
    /// <b>throwing</b> from <c>WriteObject</c>, and that exception unwinds through this loop and disposes the
    /// enumerator, which stops the walk at the wire. Catching broadly here would silently turn a one-row
    /// request back into a whole-table walk.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">What is being read.</typeparam>
    /// <param name="items">The stream to emit.</param>
    /// <param name="activity">What to call the work in the progress record; no progress when <see langword="null"/>.</param>
    /// <param name="target">Whose read this is, for an error record; the bound target when not given.</param>
    protected void WriteAll<T>(IAsyncEnumerable<T> items, string? activity = null, object? target = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        IAsyncEnumerator<T> reading = items.GetAsyncEnumerator(StoppingToken);
        long written = 0;
        long since = TimeProvider.System.GetTimestamp();
        if (activity is not null) WriteProgress(new ProgressRecord(1, activity, "starting"));
        try
        {
            while (true)
            {
                bool more;
                try
                {
                    // Awaited off this thread, and waited for here in short steps, so what the read reports as it
                    // goes (a table's cells, a module's walks) is written as progress meanwhile -- WriteProgress, like
                    // WriteObject, belongs to the pipeline thread.
                    more = Waiting(Task.Run(async () => await reading.MoveNextAsync().ConfigureAwait(false), StoppingToken));
                }
                catch (SnmpException failure) { Failed(failure, target); return; }
                catch (OperationCanceledException) { return; }            // the shell stopped us; it says so itself

                if (!more) break;

                // On the pipeline thread, one at a time. `Select-Object -First` ends an upstream command by
                // THROWING from here (PowerShell's StopUpstreamCommandsException), which unwinds through this
                // call and disposes the enumerator below -- so the walk stops at the wire. Never catch it.
                WriteObject(reading.Current);
                written++;

                if (activity is not null && TimeProvider.System.GetElapsedTime(since) > TimeSpan.FromMilliseconds(250))
                {
                    since = TimeProvider.System.GetTimestamp();
                    WriteProgress(new ProgressRecord(1, activity, Reached(written, reading.Current)) { RecordType = ProgressRecordType.Processing });
                }
            }
        }
        finally
        {
            DrainProgress();
            if (activity is not null)
                WriteProgress(new ProgressRecord(1, activity, $"{written:N0} read") { RecordType = ProgressRecordType.Completed });

            try { Task.Run(async () => await reading.DisposeAsync().ConfigureAwait(false)).GetAwaiter().GetResult(); }
            catch (SnmpException) { /* the read already failed and said so; closing it may fail the same way */ }
            catch (OperationCanceledException) { /* stopped */ }
        }
    }

    /// <summary>How far a stream has got, in the words of what it last yielded: the object a walk has reached.</summary>
    private static string Reached(long written, object? current) => current switch
    {
        PSObject { BaseObject: SnmpVariableSample sample } => $"{written:N0} so far, at {sample.Object.Name}",
        SnmpVariableSample sample => $"{written:N0} so far, at {sample.Object.Name}",
        _ => $"{written:N0} so far",
    };

    /// <summary>
    /// Wait for <paramref name="work"/> on the pipeline thread in short steps, writing what the work reports as
    /// progress between them; then its result, or its exception as it was thrown.
    /// </summary>
    private protected TResult Waiting<TResult>(Task<TResult> work)
    {
        while (Task.WaitAny([work], 100) < 0) DrainProgress();
        DrainProgress();
        return work.GetAwaiter().GetResult();
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<ProgressRecord> _reported = new();

    /// <summary>
    /// Where a read running off the pipeline thread reports: the SDK's <see cref="IProgress{T}"/>, queued here and
    /// written as progress records on the pipeline thread (<see cref="DrainProgress"/>) — PowerShell's rule.
    /// </summary>
    private protected IProgress<ProgressRecord> Reporter => _reporter ??= new Queued(_reported);

    private Queued? _reporter;

    /// <summary>Write what has been reported, on the pipeline thread.</summary>
    private protected void DrainProgress()
    {
        while (_reported.TryDequeue(out ProgressRecord? record)) WriteProgress(record);
    }

    private sealed class Queued(System.Collections.Concurrent.ConcurrentQueue<ProgressRecord> queue) : IProgress<ProgressRecord>
    {
        public void Report(ProgressRecord value) => queue.Enqueue(value);
    }

    /// <summary>A read's own progress (an SDK <see cref="SnmpReadProgress"/>) as a record under <paramref name="id"/>, a child of <paramref name="parent"/> when there is one.</summary>
    private protected static IProgress<SnmpReadProgress> Bridge(IProgress<ProgressRecord> reporter, int id, int parent, string target)
        => new Progress(reporter, id, parent, target);

    private sealed class Progress(IProgress<ProgressRecord> reporter, int id, int parent, string target) : IProgress<SnmpReadProgress>
    {
        public void Report(SnmpReadProgress value)
            => reporter.Report(new ProgressRecord(id, $"{value.Activity} on {target}", value.Current is { } at ? $"{value.Samples:N0} objects, at {at}" : $"{value.Samples:N0} objects")
            {
                ParentActivityId = parent,
                PercentComplete = value.Total > 1 ? value.PercentComplete : -1,
                CurrentOperation = value.Total > 1 ? $"{value.Completed} of {value.Total}" : null,
            });
    }

    /// <summary>
    /// Run an async operation to completion, reporting an SNMP failure as a <b>non-terminating</b> error and
    /// answering <see langword="false"/>. Non-terminating because <see cref="Target"/> comes from the
    /// pipeline: one device that will not answer must not end a run over a hundred others. An operator who
    /// wants it to stop says <c>-ErrorAction Stop</c>, which is the shell's own way to ask.
    /// </summary>
    /// <typeparam name="T">The result.</typeparam>
    /// <param name="work">What to run.</param>
    /// <param name="result">What it produced, when it produced anything.</param>
    protected bool TryRun<T>(Func<Task<T>> work, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            result = Waiting(Task.Run(work, StoppingToken));
            return true;
        }
        catch (SnmpException failure)
        {
            result = default;
            Failed(failure);
            return false;
        }
        catch (OperationCanceledException)
        {
            result = default;
            return false;
        }
    }

    /// <summary>
    /// One device's failure, in the shell's vocabulary: the category the shell filters on, an id a script can
    /// match, and the target it happened to.
    /// </summary>
    private protected void Failed(SnmpException failure, object? target = null)
        => WriteError(Record(failure, target ?? TargetName));

    /// <summary>A failure of the SDK's as the shell's record: one id and one category for each kind, whichever cmdlet it ended (beta PSB-010).</summary>
    /// <param name="failure">What failed.</param>
    /// <param name="item">What it happened to.</param>
    internal static ErrorRecord Record(SnmpException failure, object? item) => new(failure, ErrorId(failure), Category(failure), item);

    /// <summary>What kind of failure this is, in the shell's own words rather than ours.</summary>
    internal static ErrorCategory Category(SnmpException failure) => failure switch
    {
        SnmpUnreachableException => ErrorCategory.ConnectionError,        // it did not answer
        SnmpNoSuchObjectException => ErrorCategory.ObjectNotFound,        // it answered that there is nothing there
        SnmpAuthenticationException => ErrorCategory.SecurityError,       // it refused us
        SnmpErrorException => ErrorCategory.InvalidOperation,             // it answered, with an error-status
        SnmpOverloadedException => ErrorCategory.LimitsExceeded,          // too much at once
        SnmpMessageSizeException => ErrorCategory.LimitsExceeded,         // too large for one datagram
        SnmpProtocolException => ErrorCategory.ProtocolError,             // the bytes did not parse
        SnmpRefusedException => ErrorCategory.PermissionDenied,           // this process's own policy said no
        SnmpUnknownObjectException => ErrorCategory.InvalidArgument,      // a name no MIB here defines
        SnmpRequestIdInUseException => ErrorCategory.ResourceBusy,        // the exchange had no free request id
        _ => ErrorCategory.NotSpecified,
    };

    /// <summary>
    /// The id a script matches a failure on (<c>$_.FullyQualifiedErrorId</c>, <c>-ErrorVariable</c>), one per kind:
    /// a timeout is not a refusal, and a script that retries the one should not retry the other. Every failure was
    /// <c>SnmpFailed</c>.
    /// </summary>
    internal static string ErrorId(SnmpException failure) => failure switch
    {
        SnmpUnreachableException => "SnmpNoAnswer",
        SnmpNoSuchObjectException => "SnmpNoSuchObject",
        SnmpAuthenticationException => "SnmpAuthenticationFailed",
        SnmpErrorException => "SnmpErrorStatus",
        SnmpOverloadedException => "SnmpOverloaded",
        SnmpMessageSizeException => "SnmpMessageTooLarge",
        SnmpProtocolException => "SnmpProtocolError",
        SnmpRefusedException => "SnmpRefused",
        SnmpUnknownObjectException => "SnmpUnknownObject",
        SnmpRequestIdInUseException => "SnmpBusy",
        _ => "SnmpFailed",
    };

    /// <summary>What to call the device in an error record, without asking the config to resolve it again.</summary>
    private object TargetName
    {
        get
        {
            try { return Device.Name; }
#pragma warning disable CA1031 // naming the target must never be what fails while reporting a failure
            catch (Exception) { return Target; }
#pragma warning restore CA1031
        }
    }

    /// <summary>
    /// Cancelled when the shell stops this cmdlet (Ctrl+C, <c>Select-Object -First</c>, a stopped pipeline): the
    /// engine's own token, so every read handed it stops at the wire. Named for the token rather than the state
    /// because <see cref="Cmdlet.Stopping"/> already means "is it stopping", and one word may not mean two things.
    /// </summary>
    protected CancellationToken StoppingToken => PipelineStopToken;
}

/// <summary>
/// <b>A read over every device the pipeline names, many at once.</b> The targets are gathered as they arrive,
/// then read with at most <see cref="ThrottleLimit"/> in flight, and what each answers is written as it lands.
/// </summary>
/// <remarks>
/// <para>
/// One device is read exactly as before: streamed straight to the shell with nothing buffered, so
/// <c>| Select-Object -First 1</c> still stops a walk at the wire. Two or more fan out, because the time a
/// read takes is the device's, not ours: two hundred dark hosts at five seconds each were seventeen minutes
/// one after another and are five seconds side by side.
/// </para>
/// <para>
/// A device that fails is a non-terminating error naming that device, and the others carry on. Everything a
/// device answers is stamped with its name, so interleaved answers still say whose they are.
/// </para>
/// </remarks>
public abstract class SnmpReadCmdletBase : SnmpCmdletBase
{
    /// <summary>Only this module's cmdlets derive from it: a base open to other assemblies is an extension point nobody designed.</summary>
    private protected SnmpReadCmdletBase()
    {
    }

    /// <summary>How many devices to read at once when several are piped in; 32 when not given.</summary>
    [Parameter]
    [ValidateRange(1, 1024)]
    public int ThrottleLimit { get; set; } = 32;

    private readonly List<Selection> _targets = [];

    /// <summary>Gathers the device each pipeline item names; reading starts once the pipeline has said them all.</summary>
    protected override void ProcessTarget() => _targets.Add(Destination);

    /// <summary>
    /// How to read one device. Called once, on the pipeline thread, so it may capture what the runspace owns
    /// (the config, its MIB); what it returns runs off that thread.
    /// </summary>
    private protected abstract Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> Reader();

    private readonly Dictionary<SnmpTarget, int> _children = [];

    /// <summary>
    /// The progress id a read of <paramref name="target"/> reports its own detail under, and its parent: the bar
    /// itself (1) for a lone target; a child of the n-of-m bar (2, 3, …) when several fan out.
    /// </summary>
    private protected (int Id, int Parent) ProgressIds(SnmpTarget target)
        => _children.TryGetValue(target, out int child) ? (child, 1) : (1, -1);

    /// <summary>The progress activity for a lone device's read; none when <see langword="null"/>.</summary>
    /// <param name="target">The device.</param>
    private protected virtual string? Activity(SnmpTarget target) => null;

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        try { Read(); }
        catch (SnmpException refused) { ThrowTerminatingError(Record(refused, null)); }        // a name no MIB defines, before anything was sent
        base.EndProcessing();
    }

    private void Read()
    {
        if (_targets.Count == 0) return;
        Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> read = Reader();
        ISnmpChannelFactory channels = Session.Channels;

        async IAsyncEnumerable<object> ReadOneAsync(Selection selected, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            ISnmpChannel channel = selected.Open(channels);
            await using (channel.ConfigureAwait(false))
            {
                await foreach (object item in read(selected.Target, channel, token).WithCancellation(token).ConfigureAwait(false))
                    yield return item;
            }
        }

        if (_targets.Count == 1)
        {
            SnmpTarget only = _targets[0].Target;
            WriteAll(ReadOneAsync(_targets[0], StoppingToken), Activity(only), only.Name);
            return;
        }

        for (int i = 0; i < _targets.Count; i++) _children.TryAdd(_targets[i].Target, i + 2);
        WriteFannedOut(ReadOneAsync);
    }

    private readonly record struct Outcome(object? Item, SnmpException? Failure, string Target);

    private (int, int)? ProgressIdsOf(SnmpTarget target) => _children.TryGetValue(target, out int child) ? (child, 1) : null;

    // Not a scope's read, deliberately, though a scope's read now goes on past a dark device (PHILOSOPHY-APPLIED §5.9ai):
    // the devices are the pipeline's -- names, addresses, rows, neighbours -- not a scope's nodes, each on a channel
    // minted here with this invocation's community, timeout, version and user; -Next and -MaxRepetitions read with
    // GETNEXT and GETBULK, a channel's verbs that no scope answers; ThrottleLimit bounds how many are in flight; and each
    // device reports its own progress. So each device's read is its own request and reply, and its failure is that
    // device's error record.
    private void WriteFannedOut(Func<Selection, CancellationToken, IAsyncEnumerable<object>> read)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(StoppingToken);
        // Bounded, so a device that answers faster than the shell can print waits for it rather than piling up.
        Channel<Outcome> results = Channel.CreateBounded<Outcome>(new BoundedChannelOptions(ThrottleLimit * 4) { SingleReader = true });
        int done = 0;
        int total = _targets.Count;
        Selection[] targets = [.. _targets];
        int throttle = ThrottleLimit;

        // Not started on the stop token: its finally must run, or the reader below would wait for ever.
        Task producing = Task.Run(async () =>
        {
            try
            {
                await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = throttle, CancellationToken = stop.Token }, async (selected, token) =>
                {
                    SnmpTarget target = selected.Target;
                    try
                    {
                        await foreach (object item in read(selected, token).WithCancellation(token).ConfigureAwait(false))
                            await results.Writer.WriteAsync(new Outcome(item, null, target.Name), token).ConfigureAwait(false);
                    }
                    catch (SnmpException failure)
                    {
                        await results.Writer.WriteAsync(new Outcome(null, failure, target.Name), token).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Increment(ref done);
                        if (ProgressIdsOf(target) is (int child, _)) Reporter.Report(new ProgressRecord(child, target.Name, "done") { ParentActivityId = 1, RecordType = ProgressRecordType.Completed });
                    }
                }).ConfigureAwait(false);
                results.Writer.TryComplete();
            }
            catch (OperationCanceledException)
            {
                results.Writer.TryComplete();
            }
#pragma warning disable CA1031 // anything else is handed to the reader, which rethrows it on the pipeline thread as the cmdlet's own error
            catch (Exception unexpected)
            {
                results.Writer.TryComplete(unexpected);
            }
#pragma warning restore CA1031
        });

        string activity = $"Reading {total:N0} targets, {throttle} at a time";
        long since = TimeProvider.System.GetTimestamp();
        WriteProgress(new ProgressRecord(1, activity, $"0 of {total:N0} done") { PercentComplete = 0 });
        try
        {
            while (Waiting(Task.Run(async () => await results.Reader.WaitToReadAsync(stop.Token).ConfigureAwait(false))))
            {
                while (results.Reader.TryRead(out Outcome outcome))
                {
                    // On the pipeline thread. `Select-Object -First` throws from WriteObject; the finally then
                    // stops every read still in flight, so the devices not needed are not asked.
                    if (outcome.Failure is { } failure) Failed(failure, outcome.Target);
                    else WriteObject(outcome.Item);
                }

                if (TimeProvider.System.GetElapsedTime(since) > TimeSpan.FromMilliseconds(250))
                {
                    since = TimeProvider.System.GetTimestamp();
                    int finished = Volatile.Read(ref done);
                    WriteProgress(new ProgressRecord(1, activity, $"{finished:N0} of {total:N0} done") { PercentComplete = finished * 100 / total });
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C: the shell says so itself.
        }
        finally
        {
            stop.Cancel();
            try { producing.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { /* stopped */ }
            DrainProgress();
            WriteProgress(new ProgressRecord(1, activity, "done") { RecordType = ProgressRecordType.Completed });
        }
    }

    /// <summary>A sample stamped with the device it came from; the shell reads its value through the type's own members (<see cref="SnmpSampleView"/>).</summary>
    /// <param name="sample">What the device answered.</param>
    /// <param name="target">The device.</param>
    private protected static object Stamped(SnmpVariableSample sample, SnmpTarget target)
        => sample with { Target = sample.Target ?? target.Name };
}

/// <summary>
/// Read one or more objects from a device, by MIB name or by OID — one GET, or with <c>-Next</c> one GETNEXT,
/// or with <c>-MaxRepetitions</c>/<c>-NonRepeaters</c> one GETBULK. A name means every instance it names: a scalar's
/// its one instance, in the GET; a column's every row, walked; a table's rows, as <c>Get-SnmpTable</c> gives them. A name that is a group of scalars the
/// config knows as a type (<c>system</c>) reads as that group's compiled record (<c>SnmpV2Mib+SystemGroup</c>).
/// </summary>
/// <remarks>
/// GETNEXT and GETBULK are parameters of the read verb rather than cmdlets of their own: each is one read of
/// the same objects (RFC 3416 §4.2.2/§4.2.3 differ only in which instances answer), <c>Get</c> is the
/// approved verb for a read, and a <c>Get-SnmpNextValue</c> noun would be vocabulary the protocol does not use.
/// </remarks>
/// <example>
///   <code>Get-SnmpValue core-1 sysDescr, sysName</code>
///   <code>Get-SnmpValue core-1 ifDescr -Next</code>
///   <code>Get-SnmpValue core-1 sysUpTime, ifDescr -NonRepeaters 1 -MaxRepetitions 5</code>
///   <code>Import-Csv hosts.csv | Get-SnmpValue -Object sysName</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "SnmpValue")]
[OutputType(typeof(SnmpVariableSample), typeof(PSObject))]
public sealed class GetSnmpValueCommand : SnmpReadCmdletBase
{
    /// <summary>What to read: <c>sysDescr</c> (its one instance), <c>ifDescr</c> (every row), <c>IF-MIB::ifInOctets.3</c>, or a dotted OID.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [Alias("Oid")]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays",
        Justification = "a cmdlet parameter: PowerShell binds an array-typed parameter from a comma list or the pipeline, and an array is the shape its binder expects")]
    public string[] Object { get; set; } = [];

    /// <summary>
    /// Read each object's successor rather than the object — one GETNEXT, what <c>snmpgetnext</c> asks.
    /// </summary>
    [Parameter]
    public SwitchParameter Next { get; set; }

    /// <summary>
    /// How many of the leading objects a GETBULK reads once (<c>snmpbulkget -Cn</c>); giving it, or
    /// <see cref="MaxRepetitions"/>, makes the read one GETBULK. 0 when not given.
    /// </summary>
    [Parameter]
    [ValidateRange(0, int.MaxValue)]
    public int NonRepeaters { get; set; }

    /// <summary>
    /// How many successors a GETBULK reads for each remaining object (<c>snmpbulkget -Cr</c>); giving it, or
    /// <see cref="NonRepeaters"/>, makes the read one GETBULK. 10 when not given, as Net-SNMP's.
    /// </summary>
    [Parameter]
    [ValidateRange(0, int.MaxValue)]
    public int MaxRepetitions { get; set; } = 10;

    /// <summary>For a table or a group of scalars, each object on its own, a sample with its OID and type, rather than rows or a record.</summary>
    [Parameter]
    public SwitchParameter AsList { get; set; }

    /// <inheritdoc/>
    private protected override Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> Reader()
    {
        SnmpMib mib = Mib;
        SnmpObjectReference[] asked = [.. Object.Select(name => mib.Resolve(name))];
        bool bulk = MyInvocation.BoundParameters.ContainsKey(nameof(NonRepeaters)) || MyInvocation.BoundParameters.ContainsKey(nameof(MaxRepetitions));

        // One PDU type per read: GETNEXT and GETBULK are different questions, and asking both at once is a typo.
        if (Next && bulk)
            ThrowTerminatingError(new ErrorRecord(
                new PSArgumentException("-Next reads one successor with GETNEXT; -NonRepeaters and -MaxRepetitions read many with GETBULK. Give one or the other"),
                "NextWithBulk", ErrorCategory.InvalidArgument, null));

        int nonRepeaters = NonRepeaters, maxRepetitions = MaxRepetitions;

        // A name that is a group of scalars the config knows as a type (system) reads as its record, with the one
        // GET C#'s GetAsync(SnmpV2Mib.System) sends; GETNEXT and GETBULK name instances, never groups.
        MibTypes types = Types;
        MibObject[] groups = Next || bulk || AsList ? [] : [.. asked.Select(reference => types.TryGetGroup(reference.Oid, out MibObject? group) ? group : null).OfType<MibObject>()];
        MibNode[] tables = Next || bulk || AsList ? [] : [.. asked.Select(reference => SnmpTable.TryGetDefinition(mib, reference.Oid, out MibNode? table) ? table : null).OfType<MibNode>()];
        if (groups.Length + tables.Length > 0)
        {
            SnmpObjectReference[] plain = [.. asked.Where(reference => !types.TryGetGroup(reference.Oid, out _) && !SnmpTable.TryGetDefinition(mib, reference.Oid, out _))];
            IProgress<ProgressRecord> reporter = Reporter;
            return (target, channel, cancellationToken) => WithShapesAsync(channel, plain, groups, tables, mib, types, target, (reporter, ProgressIds(target)), cancellationToken);
        }

        if (Next) return (target, channel, cancellationToken) => channel.GetNextAsync(asked, cancellationToken).Select(sample => Stamped(sample, target));
        if (bulk) return (target, channel, cancellationToken) => channel.GetBulkAsync(asked, nonRepeaters, maxRepetitions, cancellationToken).Select(sample => Stamped(sample, target));
        return (target, channel, cancellationToken) => channel.GetAsync(asked, cancellationToken).Select(sample => Stamped(sample, target));
    }


    // Objects as samples, then each group as its record, then each table as its rows.
    private static async IAsyncEnumerable<object> WithShapesAsync(
        ISnmpChannel channel, SnmpObjectReference[] plain, MibObject[] groups, MibNode[] tables, SnmpMib mib, MibTypes types, SnmpTarget target,
        (IProgress<ProgressRecord> Reporter, (int Id, int Parent) Ids) progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (plain.Length > 0)
        {
            await foreach (SnmpVariableSample sample in channel.GetAsync(plain, cancellationToken).ConfigureAwait(false))
                yield return Stamped(sample, target);
        }

        foreach (MibObject group in groups)
            yield return SnmpCompiled.Stamped(await SnmpCompiled.GroupAsync(channel, group, cancellationToken).ConfigureAwait(false), target.Name);

        foreach (MibNode table in tables)
        {
            await foreach (object row in GetSnmpTableCommand.RowsAsync(channel, table, [], mib, types, target, keyed: false, progress, cancellationToken).ConfigureAwait(false))
                yield return row;
        }
    }
}

/// <summary>Walk a subtree of a device: a sample for each object, or for a table its rows, as <c>Get-SnmpTable</c> gives them.</summary>
/// <example>
///   <code>Invoke-SnmpWalk core-1 system</code>
///   <code>Invoke-SnmpWalk core-1 ifTable -AsList</code>
/// </example>
[Cmdlet(VerbsLifecycle.Invoke, "SnmpWalk")]
[OutputType(typeof(SnmpVariableSample), typeof(PSObject))]
public sealed class InvokeSnmpWalkCommand : SnmpReadCmdletBase
{
    /// <summary>The subtree to walk.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [Alias("Oid")]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Subtree { get; set; } = "1.3.6.1.2.1";

    /// <summary>For a table, each object on its own, a sample with its OID and type, rather than the rows.</summary>
    [Parameter]
    public SwitchParameter AsList { get; set; }

    /// <inheritdoc/>
    private protected override Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> Reader()
    {
        SnmpMib mib = Mib;
        SnmpObjectReference root = mib.Resolve(Subtree);
        if (!AsList && SnmpTable.TryGetDefinition(mib, root.Oid, out MibNode? table))
        {
            MibTypes types = Types;
            IProgress<ProgressRecord> reporter = Reporter;
            return (target, channel, cancellationToken) => GetSnmpTableCommand.RowsAsync(channel, table, [], mib, types, target, keyed: false, (reporter, ProgressIds(target)), cancellationToken);
        }

        return (target, channel, cancellationToken) => channel.WalkAsync(root, cancellationToken).Select(sample => Stamped(sample, target));
    }

    /// <inheritdoc/>
    private protected override string? Activity(SnmpTarget target) => $"Walking {Subtree} on {target.Name}";
}

/// <summary>
/// Read a conceptual table as rows. A table the config knows as a type (<see cref="MibTypes"/>: the modules
/// <c>Fathom.Mibs</c> ships and those imported and compiled) is its compiled records — <c>Fathom.Mibs.IfMib+IfEntry</c>,
/// typed properties and enums, the same rows <c>GetAsync</c> answers in C#; any other table is the SDK's generic
/// <see cref="SnmpRow"/>. Either way the shell's own verbs work on it — <c>Where-Object ifOperStatus -eq up</c>,
/// <c>Sort-Object ifSpeed</c>, <c>Export-Csv</c> — and every row carries the <c>Target</c> it came from.
/// </summary>
/// <example>
///   <code>Get-SnmpTable core-1 ifTable | Where-Object ifOperStatus -eq up | Format-Table ifDescr, ifSpeed</code>
///   <code>(Get-SnmpTable core-1 ifTable -AsDictionary)[3].IfDescr</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "SnmpTable")]
[OutputType(typeof(PSObject))]
public sealed class GetSnmpTableCommand : SnmpReadCmdletBase
{
    /// <summary>The table: its descriptor (<c>ifTable</c>, <c>IF-MIB::ifTable</c>) or its OID (<c>1.3.6.1.2.1.2.2</c>). Anything else is refused.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Table { get; set; } = string.Empty;

    /// <summary>
    /// Emit the table as one object per device rather than streaming its rows: for a compiled table, the
    /// <c>IReadOnlyDictionary</c> of rows keyed by their typed INDEX (<c>$t[3]</c>); otherwise the SDK's
    /// <see cref="SnmpTable"/> (<c>$t[[Fathom.Snmp.Oid]'3']</c>).
    /// </summary>
    [Parameter]
    public SwitchParameter AsDictionary { get; set; }

    /// <summary>
    /// Only these columns: each is a walk of its own beside the others, so the rest of the table is never read, and they are
    /// what the row shows. Every other property of the row is empty.
    /// </summary>
    [Parameter]
    [Alias("Columns", "Property")]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "A PowerShell parameter binds arrays.")]
    public string[] Column { get; set; } = [];

    /// <inheritdoc/>
    private protected override Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> Reader()
    {
        SnmpMib mib = Mib;                                    // read on the pipeline thread: the runspace is thread-static
        MibTypes types = Types;
        // Resolved before the walk: a name that is not a table is refused, naming what it is, before a datagram.
        MibNode table = SnmpTable.Definition(mib, Table);
        IReadOnlyList<MibNode> columns = Column.Length > 0 ? SnmpTable.Columns(mib, Table, Column) : [];
        bool keyed = AsDictionary;
        IProgress<ProgressRecord> reporter = Reporter;
        return (target, channel, cancellationToken) => RowsAsync(channel, table, columns, mib, types, target, keyed, (reporter, ProgressIds(target)), cancellationToken);
    }

    /// <inheritdoc/>
    private protected override string? Activity(SnmpTarget target) => $"Reading {Table} on {target.Name}";

    /// <summary>A table's rows off one device, streamed when the walk is done, or the table as one object: what every cmdlet asked for a table writes.</summary>
    internal static async IAsyncEnumerable<object> RowsAsync(
        ISnmpChannel channel, MibNode definition, IReadOnlyList<MibNode> columns, SnmpMib mib, MibTypes types, SnmpTarget target, bool keyed,
        (IProgress<ProgressRecord> Reporter, (int Id, int Parent) Ids) progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string activity = $"Walking {definition.Name} on {target.Name}";
        var walk = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in (columns.Count > 0 ? channel.WalkAsync(columns, cancellationToken) : channel.WalkAsync(definition, cancellationToken)).ConfigureAwait(false))
        {
            walk.Add(sample);
            // Which column the walk is in: a table is walked column by column (RFC 3416 §4.2.2), so it is how far.
            if (walk.Count % SnmpReadProgress.Every == 1)
                progress.Reporter.Report(new ProgressRecord(progress.Ids.Id, activity, $"{walk.Count:N0} cells, in column {mib.Describe(sample.Object.Oid).Split('.')[0]}") { ParentActivityId = progress.Ids.Parent });
        }

        progress.Reporter.Report(new ProgressRecord(progress.Ids.Id, activity, $"{walk.Count:N0} cells read; shaping rows") { ParentActivityId = progress.Ids.Parent });

        if (keyed)
        {
            // A compiled record has its own table's columns and no other's, so columns of a table that extends it make a generic one.
            yield return SnmpRowView.IsWithin(definition, columns) && types.TryGetTable(definition.Oid, out MibObject? compiled)
                ? SnmpCompiled.Stamped(SnmpCompiled.Shape(compiled, walk), target.Name)
                : SnmpCompiled.Stamped(SnmpTable.Shape(mib, definition.Name, walk, columns), target.Name);
            yield break;
        }

        foreach (PSObject row in SnmpRowView.Rows(definition, walk, mib, types, target.Name, columns)) yield return row;
    }
}

/// <summary>
/// Read a whole MIB module from a device into its compiled object — C#'s <c>GetAsync&lt;TSnapshot&gt;</c>:
/// one GET for the module's scalars, one walk per table, and then plain objects, so
/// <c>$m.IfTable[3].IfDescr</c> is a property read, never a request.
/// </summary>
/// <remarks>
/// A module has no generic shape — a <see cref="SnmpVariableSet"/> of one subtree is what <c>Invoke-SnmpWalk</c> is
/// for, and a module's objects are scattered across the tree rather than under one arc — so a module the config
/// does not know as a type is refused, saying whether the MIB knows it by name (import its file to compile it)
/// or not at all.
/// </remarks>
/// <example>
///   <code>(Get-SnmpModule -Target core-1 -Module IF-MIB).IfTable[1].IfDescr</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "SnmpModule")]
[OutputType(typeof(PSObject))]
public sealed class GetSnmpModuleCommand : SnmpReadCmdletBase
{
    /// <summary>The module, by the name it declares: <c>IF-MIB</c>, <c>SNMPv2-MIB</c>.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ArgumentCompleter(typeof(MibModuleCompleter))]
    public string Module { get; set; } = string.Empty;

    /// <inheritdoc/>
    private protected override Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> Reader()
    {
        MibTypes types = Types;
        if (!types.TryGetValue(Module, out MibModuleTypes? module) || module.Snapshot is not { } snapshot)
        {
            string message = Mib.Modules.ContainsKey(Module)
                ? $"'{Module}' is in the MIB by name, but not compiled to types; import its .mib file with Import-SnmpMib to compile it (compiled: {string.Join(", ", types.Keys.Order(StringComparer.Ordinal))})"
                : $"no loaded module is called '{Module}'; the corpus holds {Mib.Modules.Count} module(s)";
            ThrowTerminatingError(new ErrorRecord(new ItemNotFoundException(message), Mib.Modules.ContainsKey(Module) ? "MibModuleNotCompiled" : "UnknownMibModule", ErrorCategory.ObjectNotFound, Module));
            return null!;
        }

        IProgress<ProgressRecord> reporter = Reporter;
        return (target, channel, cancellationToken) => SnapshotAsync(channel, snapshot, target, Bridge(reporter, ProgressIds(target).Id, ProgressIds(target).Parent, target.Name), cancellationToken);
    }

    /// <inheritdoc/>
    private protected override string? Activity(SnmpTarget target) => $"Reading {Module} on {target.Name}";

    private static async IAsyncEnumerable<object> SnapshotAsync(
        ISnmpChannel channel, Type snapshot, SnmpTarget target, IProgress<SnmpReadProgress> progress, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return SnmpCompiled.Stamped(await SnmpCompiled.SnapshotAsync(channel, snapshot, progress, cancellationToken).ConfigureAwait(false), target.Name);
    }
}

/// <summary>Write a value to a device.</summary>
[Cmdlet(VerbsCommon.Set, "SnmpValue", DefaultParameterSetName = "Device", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.High)]
[OutputType(typeof(SnmpVariableSample))]
public sealed class SetSnmpValueCommand : SnmpCmdletBase
{
    /// <inheritdoc/>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("ComputerName", "Address", "Name")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public override object Target { get => base.Target; set => base.Target = value; }

    /// <summary>All bindings for one SET per target. Pipeline records remain independent.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Batch")]
    [ValidateNotNullOrEmpty]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    public System.Collections.IDictionary Bindings { get; set; } = new System.Collections.Hashtable();

    /// <summary>What to write: a scalar's name writes its one instance (<c>sysLocation</c>, <c>sysLocation.0</c>); a column's instance (<c>ifAdminStatus.1</c>); a dotted OID.</summary>
    [Parameter(Mandatory = true, Position = 1, ParameterSetName = "Device")]
    [Alias("Oid")]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// The value to write, as the object's MIB reads it: an enumeration's label (<c>down</c>) or number, an
    /// OID's name or dotted form, text for a string — the empty string clears one.
    /// </summary>
    [Parameter(Mandatory = true, Position = 2, ParameterSetName = "Device")]
    [AllowEmptyString]
    public string Value { get; set; } = string.Empty;

    /// <summary>
    /// What the value is, for an object no loaded MIB defines: <c>Integer</c>, <c>Gauge32</c> (Unsigned32 shares its
    /// tag), <c>Counter32</c>, <c>Counter64</c>, <c>TimeTicks</c>, <c>OctetString</c>, <c>IpAddress</c> or
    /// <c>ObjectIdentifier</c>. Not needed where the MIB defines the object, whose syntax types the value; given there
    /// and different, it is refused. Without it, an object no MIB defines is refused before anything is sent.
    /// </summary>
    [Parameter(ParameterSetName = "Device")]
    [ValidateSet(nameof(SmiType.Integer), nameof(SmiType.Gauge32), nameof(SmiType.Counter32), nameof(SmiType.Counter64),
        nameof(SmiType.TimeTicks), nameof(SmiType.OctetString), nameof(SmiType.IpAddress), nameof(SmiType.ObjectIdentifier))]
    public SmiType? Type { get; set; }

    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        // The instance it changes: a scalar's name writes its one instance, and the confirmation names that.
        Selection selected = Destination;
        if (ParameterSetName == "Batch")
        {
            List<Varbind> writes = new(Bindings.Count);
            List<string> names = new(Bindings.Count);
            foreach (System.Collections.DictionaryEntry entry in Bindings)
            {
                if (entry.Key is not string name || entry.Value is null)
                {
                    ThrowTerminatingError(new ErrorRecord(new PSArgumentException("Each binding needs an object name and a value."),
                        "InvalidBinding", ErrorCategory.InvalidArgument, entry.Key));
                    return;
                }
                SnmpObjectReference instance = Mib.Instance(Mib.Resolve(name));
                writes.Add(Binding(instance, LanguagePrimitives.ConvertTo<string>(entry.Value)));
                names.Add(instance.Name);
            }
            Submit(selected, writes, string.Join(", ", names));
            return;
        }
        SnmpObjectReference target = Mib.Instance(Mib.Resolve(Object));
        Submit(selected, [Binding(target, Value)], target.Name);
    }

    private Varbind Binding(SnmpObjectReference target, string text)
    {
        // Encoded before it asks: a label the enumeration does not name is the operator's typo, refused
        // naming the labels it does, before a confirmation prompt or a datagram. An object no MIB defines has no
        // syntax to type the value by, so -Type says it, or nothing is sent: an OCTET STRING by guess is a wrongType
        // from the agent at best, and at worst a value of the wrong kind written.
        MibNode? found = Mib.Find(target.Oid);
        MibNode? definition = found?.IsObjectType == true ? found : null;               // the nearest node above is not this object's definition
        if (definition is null && Type is null)
        {
            ThrowTerminatingError(new ErrorRecord(
                new PSArgumentException(ParameterSetName == "Batch"
                    ? $"no loaded MIB defines {target.Name}. Load its MIB before writing a batch."
                    : $"no loaded MIB defines {target.Name}, so the type of '{text}' is not known: say it with -Type (Integer, Gauge32, Counter32, Counter64, TimeTicks, OctetString, IpAddress, ObjectIdentifier), or load the MIB that defines it"),
                "UntypedValue", ErrorCategory.InvalidArgument, text));
            return default;
        }

        if (definition?.Syntax is { } syntax && Type is { } given && given != syntax)
        {
            ThrowTerminatingError(new ErrorRecord(
                new PSArgumentException($"{target.Name} is {syntax} by its MIB, not {given}: leave -Type out, and the MIB types the value"),
                "ConflictingType", ErrorCategory.InvalidArgument, text));
            return default;
        }

        SnmpValue value;
        try
        {
            value = definition is not null ? Mib.Parse(text, definition)
                : Type is SmiType.ObjectIdentifier ? SnmpValue.ObjectIdentifier(Oid.TryParse(text, out Oid dotted) ? dotted : Mib.Resolve(text).Oid)
                : SnmpValue.From(text, Type);
        }
        catch (Exception wrong) when (wrong is FormatException or OverflowException)
        {
            string message = wrong is OverflowException ? $"'{text}' is outside what {definition?.Syntax ?? Type} holds" : wrong.Message;
            ThrowTerminatingError(new ErrorRecord(new PSArgumentException(message, wrong), "InvalidSnmpValue", ErrorCategory.InvalidArgument, text));
            return default;
        }

        return new Varbind(target.Oid, value);
    }

    private void Submit(Selection selected, IReadOnlyList<Varbind> values, string names)
    {
        SnmpTarget device = selected.Target;
        if (!ShouldProcess($"{device.Name} {names}", "Set SNMP value")) return;

        ISnmpChannelFactory channels = Session.Channels;
        WriteProgress(new ProgressRecord(1, "Setting SNMP values", $"{names} on {device.Name}") { CurrentOperation = $"{++_set:N0} so far" });
        WriteAll(WriteAsync(StoppingToken));

        async IAsyncEnumerable<object> WriteAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            ISnmpChannel channel = selected.Open(channels);
            await using (channel.ConfigureAwait(false))
            {
                await foreach (SnmpVariableSample sample in channel.SetAsync(values, token).ConfigureAwait(false))
                    yield return sample;
            }
        }
    }

    private int _set;

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        if (_set > 0) WriteProgress(new ProgressRecord(1, "Setting SNMP values", $"{_set:N0} set") { RecordType = ProgressRecordType.Completed });
        base.EndProcessing();
    }
}

/// <summary>Is it there, and is it an agent? A ping, then one read through the config's channel factory.</summary>
/// <example>
///   <code>Test-SnmpTarget core-1</code>
///   <code>Import-Csv hosts.csv | Test-SnmpTarget | Where-Object -Not Answers</code>
/// </example>
[Cmdlet(VerbsDiagnostic.Test, "SnmpTarget")]
[OutputType(typeof(SnmpTargetProbe))]
public sealed class TestSnmpTargetCommand : SnmpReadCmdletBase
{
    /// <summary>
    /// A test answers, it does not fail: an item that names nothing usable -- a host name that no longer resolves
    /// is the commonest -- is a probe that says so, on the output stream with the rest, so
    /// <c>| Where-Object -Not Answers</c> finds it. Nothing was asked, so it has no address and no round trip.
    /// </summary>
    private protected override void Unusable(ErrorRecord refusal)
        => WriteObject(new SnmpTargetProbe(
            refusal.TargetObject?.ToString() ?? string.Empty,
            new System.Net.IPEndPoint(System.Net.IPAddress.Any, SnmpAddress.DefaultPort),
            Reachable: false, PingRoundTrip: null, Answers: false, RoundTrip: null, SysName: null, UpTime: null,
            Error: refusal.Exception.Message)
        { Pinged = false });

    /// <inheritdoc/>
    private protected override Func<SnmpTarget, ISnmpChannel, CancellationToken, IAsyncEnumerable<object>> Reader()
    {
        return (target, channel, cancellationToken) => ProbeAsync(channel, cancellationToken);
    }

    private static async IAsyncEnumerable<object> ProbeAsync(
        ISnmpChannel channel, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return SnmpShownText.Safe(new PSObject(await channel.ProbeAsync(cancellationToken).ConfigureAwait(false)));
    }
}
