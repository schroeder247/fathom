// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A GETBULK response is positional</b> (RFC 3416 §4.2.3). With N non-repeaters and R repeaters, the
/// binding for repetition i of repeater r sits at N + ((i−1)·R) + r, and a manager reads the response by that
/// arithmetic alone: it has no other way to tell which request binding an answer belongs to. So a repeater
/// that has run off the end keeps its place with <c>endOfMibView</c>, bindings are only ever left off the
/// <i>end</i>, and the repetitions end with the first one in which nothing was left to say.
/// </summary>
public sealed class AgentGetBulkTests
{
    private static readonly SnmpRequestContext Anyone = new()
    {
        SecurityModel = 2,
        SecurityName = "public",
        PrincipalVetted = true,
    };

    /// <summary>Four objects in two groups, so one repeater runs out while another still has rows.</summary>
    private static SnmpVariableSet System() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)),
    ], SnmpMib.Default);

    /// <summary>GETBULK carries its two counts in the error-status and error-index slots (RFC 3416 §4.2.3).</summary>
    private static SnmpMessage Bulk(int nonRepeaters, int maxRepetitions, params string[] oids) => new()
    {
        Version = SnmpVersion.V2c,
        Community = "public",
        Pdu = new Pdu
        {
            Type = PduType.GetBulkRequest,
            RequestId = 7,
            ErrorStatus = nonRepeaters,
            ErrorIndex = maxRepetitions,
            Varbinds = [.. oids.Select(o => new Varbind(Oid.Parse(o), SnmpValue.Null))],
        },
    };

    /// <summary>A response as a manager reads it: each binding's name and what kind of value it carries, in order.</summary>
    private static (Oid, SmiType)[] Laid(Pdu response) => [.. response.Varbinds.Select(binding => (binding.Oid, binding.Value.Type))];

    private static async Task<Pdu> AnswerAsync(ISnmpAgent agent, SnmpMessage request, SnmpRequestContext? context = null)
    {
        SnmpMessage? reply = await agent.HandleAsync(request, context ?? Anyone);
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    /// <summary>
    /// One 37-byte v2c datagram: non-repeaters 0, max-repetitions 2³¹−1, and a single binding, <c>2.999</c>,
    /// that lies past everything any agent holds. The first repetition is already nothing but
    /// <c>endOfMibView</c>, and RFC 3416 §4.2.3 ends the response there; an agent that goes on counting
    /// repetitions with nothing left to walk spends two billion turns of a loop on one datagram, and a worker
    /// with it. The answer is waited for a second and no longer, so the failure is this test's, not a run that
    /// never ends.
    /// </summary>
    [Fact]
    public async Task A_getbulk_with_nothing_left_to_repeat_returns_at_once()
    {
        SnmpMessage request = new BerSnmpCodec().Parse(Convert.FromHexString(
            "3023" + "020101" + "04067075626C6963"                  // v2c, "public"
            + "A516" + "020101" + "020100" + "02047FFFFFFF"         // GetBulkRequest: request-id 1, non-repeaters 0, max-repetitions 2147483647
            + "3008" + "3006" + "06028837" + "0500"));              // 2.999 = NULL
        var agent = new SnmpAgent(System());

        // On a thread of its own: the wait below measures the agent, never how long the pool took to start it.
        Task<SnmpMessage?> answering = Task.Factory.StartNew(
            () => agent.HandleAsync(request, Anyone).AsTask(), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        Assert.True(
            await Eventually.TrueAsync(() => answering.IsCompleted, TimeSpan.FromSeconds(1)),
            "a GETBULK with no live repeater was still being answered a second later: the repetitions are counted to max-repetitions with nothing left to walk");
        Varbind end = Assert.Single((await answering)!.Pdu.Varbinds);
        Assert.Equal(SmiType.EndOfMibView, end.Value.Type);
        Assert.Equal(Oid.Parse("2.999"), end.Oid);
    }

    /// <summary>
    /// Two repeaters, three repetitions: the first has one object left and then ends, the second has rows
    /// for all three. The first keeps its slot in the second and third repetition with <c>endOfMibView</c>,
    /// named by the last object it reached; left out, the fifth binding would be the second repeater's row
    /// where a manager reads the first's.
    /// </summary>
    [Fact]
    public async Task A_finished_repeater_keeps_its_place_in_every_later_repetition()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(0, 3, "1.3.6.1.2.1.1.5.0", "1.3"));

        (Oid, SmiType)[] positional =
        [
            (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.Integer), (Oid.Parse("1.3.6.1.2.1.1.1.0"), SmiType.OctetString),
            (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.EndOfMibView), (Oid.Parse("1.3.6.1.2.1.1.3.0"), SmiType.TimeTicks),
            (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.EndOfMibView), (Oid.Parse("1.3.6.1.2.1.1.5.0"), SmiType.OctetString),
        ];
        Assert.Equal(positional, Laid(reply));
    }

    /// <summary>
    /// The repetitions end with the first in which every repeater answered <c>endOfMibView</c>, however many
    /// were asked for: that repetition is sent whole, so the manager sees each repeater end, and nothing follows it.
    /// </summary>
    [Fact]
    public async Task The_repetitions_end_with_the_first_in_which_every_repeater_has_ended()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(0, 1000, "1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.1.3.0"));

        (Oid, SmiType)[] positional =
        [
            (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.Integer), (Oid.Parse("1.3.6.1.2.1.1.5.0"), SmiType.OctetString),
            (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.EndOfMibView), (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.Integer),
            (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.EndOfMibView), (Oid.Parse("1.3.6.1.2.1.2.1.0"), SmiType.EndOfMibView),
        ];
        Assert.Equal(positional, Laid(reply));
    }

    /// <summary>
    /// Bindings are left off the end of a response and nowhere else. The second of two non-repeaters is a value
    /// too large for the requester's budget; the response ends with the first, and the repeater that follows
    /// in the request is not answered in the slot the manager reads as the second non-repeater's.
    /// </summary>
    [Fact]
    public async Task A_non_repeater_that_does_not_fit_ends_the_response_there()
    {
        var agent = new SnmpAgent(SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.4.1.99.1.0"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99.2.0"), SnmpValue.OctetString(new byte[600])),
            new Varbind(Oid.Parse("1.3.6.1.4.1.99.3.0"), SnmpValue.Integer(3)),
        ], SnmpMib.Default));

        Pdu reply = await AnswerAsync(
            agent,
            Bulk(2, 5, "1.3.6.1.4.1.99.1", "1.3.6.1.4.1.99.2", "1.3.6.1.4.1.99.2.0"),
            Anyone with { MaxResponseSize = 484 });

        Assert.Equal(0, reply.ErrorStatus);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.99.1.0"), Assert.Single(reply.Varbinds).Oid);
    }

    [Fact]
    [Trait("Regression", "Standards")]
    public async Task A_bulk_answer_keeps_a_partial_last_row_in_request_order()
    {
        var agent = new SnmpAgent(System());
        var uptime = new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242));
        var name = new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"));
        int budget = uptime.EncodedLength + 2 * name.EncodedLength;

        Pdu reply = await AnswerAsync(agent, Bulk(0, 3, "1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.3.0"),
            Anyone with { MaxResponseSize = budget });

        Assert.Equal((SnmpErrorStatus.NoError, 0), (reply.Status, reply.ErrorIndex));
        Assert.Equal([uptime, name, name], reply.Varbinds);
    }

    [Theory]
    [Trait("Regression", "Standards")]
    [InlineData(0, 3, 1, 1)]
    [InlineData(1, 3, 2, 2)]
    [InlineData(1, 0, 2, 1)]
    [InlineData(3, 0, 2, 2)]
    public async Task A_binding_cap_keeps_only_the_requested_prefix(int nonRepeaters, int repetitions, int cap, int expectedCount)
    {
        var agent = new SnmpAgent(System()) { MaxVarbindsPerRequest = cap };
        SnmpMessage request = Bulk(nonRepeaters, repetitions, "1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.3.0", "1.3.6.1.2.1.1.5.0");
        var uptime = new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242));
        var name = new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"));
        Varbind[] row = [uptime, name];

        Pdu reply = await AnswerAsync(agent, request);

        Assert.Equal((SnmpErrorStatus.NoError, 0), (reply.Status, reply.ErrorIndex));
        Assert.Equal(row[..expectedCount], reply.Varbinds);
    }

    /// <summary>
    /// The agent and the twin it answers from lay a GETBULK out alike: what a manager reads over the wire is
    /// what a reader of the twin in process is given, binding for binding.
    /// </summary>
    [Fact]
    public async Task An_agent_lays_a_getbulk_out_as_its_twin_does()
    {
        SnmpTwin twin = SnmpTwin.From(System());
        string[] asked = ["1.3.6.1.2.1.1.3.0", "1.3.6.1.2.1.1.5.0", "1.3"];

        Pdu served = await AnswerAsync(new SnmpAgent(twin), Bulk(1, 6, asked));
        List<SnmpVariableSample> read = [];
        await foreach (SnmpVariableSample sample in twin.GetBulkAsync([.. asked.Select(oid => (SnmpObjectReference)Oid.Parse(oid))], 1, 6))
            read.Add(sample);

        (Oid, SmiType)[] asTheTwinReads = [.. read.Select(sample => (sample.Object.Oid, sample.Value.Type))];
        Assert.Equal(asTheTwinReads, Laid(served));
    }
}
