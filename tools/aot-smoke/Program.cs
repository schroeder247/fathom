// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;

// A device served on loopback, a context composed over it, and one typed read: what a trimmed, natively compiled host does.
await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
string name = await context.Environments["lab"].Targets["core-1"].GetValueAsync(SnmpV2Mib.SysName);
Console.WriteLine($"native AOT read sysName.0 = {name}");
return name == "core-1" ? 0 : 1;
