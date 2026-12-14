// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Samples.Lab;

// The lab the PowerShell documentation runs against: two switches on loopback until Ctrl+C.
//   dotnet run --project samples/Lab               core-1 on 127.0.0.1:1161, core-2 on 127.0.0.1:1162
//   dotnet run --project samples/Lab -- 2161 2162  other ports
int port1 = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 1161;
int port2 = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 1162;

(ISnmpListener core1, ISnmpListener core2) = LabDevices.Serve(new IPEndPoint(IPAddress.Loopback, port1), new IPEndPoint(IPAddress.Loopback, port2));
await using (core1)
await using (core2)
{
    Console.WriteLine($"core-1 answers on {core1.EndPoint}, core-2 on {core2.EndPoint} (community '{LabDevices.Community}'). Ctrl+C stops the lab.");
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    try { await Task.Delay(Timeout.Infinite, stop.Token); }
    catch (OperationCanceledException) { }
}
