# Expressions

Wherever Fathom selects by a condition written as text, the condition is one of two kinds of expression. **A target
expression** says which devices: `Tag("role") == "core"`. **A sample expression** says which readings:
`Object.Name == "ifOperStatus.2" && Value.ToInt64() == 2`. Both are written in one small grammar, C#'s expression syntax
over a fixed set of members, and both are checked when they are read, before anything runs: a condition that names
something it cannot have is refused with its key, not ignored on every poll.

Text can only read: it cannot construct an object, call a method on a type outside the list below, or reach the file
system or the network. A condition a file cannot spell is a lambda in code ([The configuration file](config-file.md#what-stays-in-code)).

## Where each kind is written

| Where | Kind | For example |
| --- | --- | --- |
| a policy's `When` | target | `When: Tag("role") == "core"` |
| a policy's `Observed` | sample | `Observed: Object.Name == "ifOperStatus.1" && Value.ToInt64() == 2` |
| a watch's `Where` | target | `Where: Tag("vendor") == "cisco"` |
| a watch rule's `When` | sample | `Rules: [ { When: 'Value.ToInt64() > 90', Level: Warning, Message: busy } ]` |
| a sink's `Where` | sample | `Where: Object.Name.StartsWith("if")` |
| `fathom watch [predicate]` | sample | `fathom watch 'Target == "core-1"' --config fathom.yaml` |
| `Watch-SnmpValue -Where` | sample | `Watch-SnmpValue -Where 'Object.Name == "ifOperStatus.2"'` |
| `Add-FathomPolicy -When`, `-Observed` | target, sample | `Add-FathomPolicy -Name core -When 'Tag("role") == "core"' …` |
| `Add-FathomWatch -Where`, `-Rules` | target, sample | `Add-FathomWatch -Name ifs -Where 'Name.StartsWith("core-")' …` |
| `Add-FathomSink -Where` | sample | `Add-FathomSink -Name audit -Kind log -Where 'Failure != null'` |
| `GET /plane?where=` | sample | `/snmp/plane?where=Target%20%3D%3D%20%22core-1%22` |
| a directory entry's `fathomWhere`, `fathomWhen` | target, sample | as a watch's `Where` and a rule's `When` ([the estate from a directory](directory.md)) |

The cmdlets keep the text; it is checked when the configuration becomes the context.

## Over a target

A target expression is judged against one device, as the tree settled it: its address resolved, its identity read (once
`Identify` has run), and the policies before it applied, including tags they appended. A watch's `Where` is judged after
every policy.

| Member | Type | What it is |
| --- | --- | --- |
| `Name` | text | the target's name; its address (`10.0.0.5:161`) when the row names none |
| `Version` | `V1` · `V2c` · `V3` | compared with its name: `Version == "V3"` |
| `Tag("key")` | text or `null` | the tag's value; `null` when the device has no such tag, and `""` for a bare label (`poe`). `Tag("key") != null` asks whether it has the tag |
| `In("network")` | true or false | whether the device's resolved address is in the network, in CIDR notation (`In("10.0.0.0/8")`); `false` for a device whose name has not resolved. A network that is not CIDR is refused |
| `Implements("MODULE")` | true or false | whether the device's `sysORTable` lists the MIB module (`Implements("LLDP-MIB")`); `false` until the device has been identified. Module names compare exactly |
| `Vendor`, `Model` | text or `null` | what identification found: the enterprise's name, the `sysObjectID`'s name; `null` until identified |
| `Identity` | or `null` | the whole identification: `Identity.ObjectId`, `Identity.Enterprise` (a number), `Identity.Description`, `Identity.Modules`. Guard it: `Identity != null && Identity.Enterprise == 9` |
| `ResolvedEndPoint` | address and port | `ResolvedEndPoint.Port == 161`. A device whose name has not resolved has none, and a condition that reads it does not select that device |
| `Timeout`, `Retries`, `MaxRepetitions` | | the words the tree settled, for a condition such as `Retries > 2` |

<!-- expressions: target -->
```text
Tag("role") == "core"
Tag("poe") != null
Version == "V1"
In("10.0.0.0/8") && Name.StartsWith("edge-")
Name == "core-2" || Name == "core-3"
ResolvedEndPoint.Port == 161
Implements("LLDP-MIB")
Identity != null && Identity.Enterprise == 9
Model != null && Model.StartsWith("ciscoCat") && !Model.Contains("2960")
Retries >= 2
```

There is no `Address`: ask `In(...)` for a network, or `ResolvedEndPoint.Port` for the port. `Tags` itself cannot be
indexed or searched in text (`Tags["role"]`, `Tags.ContainsKey("role")` are refused); `Tag("role")` is the way.

## Over a sample

A sample expression is judged against one reading: what was asked, of which device, what came back, and when.

| Member | Type | What it is |
| --- | --- | --- |
| `Object.Name` | text | the object's name **with its instance**: `sysName.0`, `ifOperStatus.3`; the dotted OID when no MIB names it. Compared with `==` or `!=`, a scalar's bare name (`"sysName"`) names its one instance, as the screen shows it |
| `Object.Oid` | OID | where it lives; `Object.Oid.ToString()` is the dotted text |
| `Value` | a value | what came back, read with the methods below |
| `Text` | text | the value as the MIB renders it: an enumeration's label (`down`), a display hint's form |
| `Target`, `Scope`, `Environment` | text | where the reading came from |
| `At` | a time | when it was read |
| `Definition` | or `null` | the MIB's definition: `Definition.Name` (the object's name without the instance), `Definition.Units`, `Definition.Module`, `Definition.SyntaxName`; `null` when no MIB names it |
| `Failure` | or `null` | why the read failed; `null` when it did not |
| `DiscontinuityAt` | a time or `null` | when the counter last restarted, where the agent reports one |

`Value` is read with its methods:

| Method | Gives |
| --- | --- |
| `Value.ToInt64()`, `Value.ToInt32()`, `Value.ToUInt32()`, `Value.ToUInt64()` | the number (an INTEGER, a counter, a gauge, TimeTicks in hundredths of a second); `0` for a value that is not a number, and a Counter64 above 2⁶³ reads negative from `ToInt64()`, so read it with `ToUInt64()` |
| `Value.ToTimeSpan()` | TimeTicks as a time: `Value.ToTimeSpan().TotalDays > 30` |
| `Value.ToString(null)` | the value as plain text: a number's digits, an octet string's text. Not an enumeration's label: that is `Text` |
| `Value.Type` | its SMI type, compared with its name: `Value.Type == "Counter64"` |
| `Value.IsException` | whether the agent answered that there is nothing there (`noSuchObject`, `noSuchInstance`) |

<!-- expressions: sample -->
```text
Object.Name == "ifOperStatus.2" && Value.ToInt64() == 2
Object.Name.StartsWith("ifOperStatus.") && Text == "down"
Definition != null && Definition.Name == "ifOperStatus" && Text == "down"
Target == "core-2" && Scope == "dc-a"
Object.Name.StartsWith("hrProcessorLoad.") && Value.ToInt64() >= 90
Value.ToString(null).Contains("Linux")
Object.Name == "sysUpTime" && Value.ToTimeSpan().TotalDays > 365
Object.Name == "sysUpTime.0" && Value.ToTimeSpan().TotalDays > 365
Value.Type == "Counter64" && Value.ToUInt64() > 1000000000
Failure != null
!(Scope == "hq") && Object.Name.EndsWith("Name.0")
```

**A failed read never matches a test of its value.** A condition that reads `Value` or `Text` is judged as
`Failure == null && (…)`, so `Value.ToInt64() < 100` does not fire for a device that did not answer. A condition about
where a reading came from, or about `Failure`, judges failures too.

**A name carries its instance, and a scalar may go without it.** A scalar has one instance, `.0`, which the screen
leaves off, so `Object.Name == "sysUpTime"` holds for the reading `sysUpTime.0`, as `Object.Name == "sysUpTime.0"` does
(and `!=` is its opposite). A column's rows are many: `Object.Name == "ifOperStatus"` matches nothing a walk or a poll
returns, because each reading is one row (`ifOperStatus.1`, `ifOperStatus.2`, …). For every row of a column, write
`Object.Name.StartsWith("ifOperStatus.")`, which a Zabbix export also reads as the column, or
`Definition.Name == "ifOperStatus"`; for one row, the instance. Only `==` and `!=` read a bare name so:
`Object.Name.StartsWith`, `EndsWith` and `Contains` see the name as it is, instance and all.

## Operators and literals

| Write | Means |
| --- | --- |
| `==` `!=` `<` `<=` `>` `>=` | comparisons; a number compares with any numeric member |
| `&&` `\|\|` `!` and `( )` | and, or, not, grouping |
| `"text"` | a string, in double quotes; a quote inside it is `\"`. Single quotes hold one character, so `Tag('role')` is refused |
| `null` | nothing: `Failure != null`, `Tag("rack") == null` |
| `.StartsWith("x")`, `.EndsWith("x")`, `.Contains("x")`, `.Length` | on any text member |

Member names are not case-sensitive (`name` is `Name`); text comparisons are (`"Core-1"` is not `"core-1"`), as are tag
keys, tag values and module names.

## Writing one down

The expression is the same in every place; only the quoting around it changes.

| Where | Write |
| --- | --- |
| YAML, a key on its own line | as it is: `When: Tag("role") == "core"` |
| YAML, inside `{ … }` or starting with `!` or `"` | in single quotes: `{ When: 'Tag("role") == "core"', Effect: Deny }`; a single quote inside is `''` |
| JSON | a string, its quotes escaped: `"When": "Tag(\"role\") == \"core\""` |
| PowerShell | in single quotes: `-When 'Tag("role") == "core"'` |
| a shell | in single quotes: `fathom watch 'Target == "core-1"'` |
| a URL | encoded: `?where=Target%20%3D%3D%20%22core-1%22` |

## When one is refused

An expression is compiled when it is read, so a mistake stops the configuration where it is written, with its key and
the reason:

| Where | What is said |
| --- | --- |
| a policy's `When` | `Fathom:Policies:<name>:When: '<text>' is not a predicate over a target: <reason>` |
| a policy's `Observed` | `Fathom:Policies:<name>:Observed: '<text>' is not a predicate over a sample: <reason>` |
| a watch's `Where` | `Fathom:Watches:<name>:Where: '<text>' is not a predicate over a target: <reason>` |
| a rule's `When` | `Fathom:Watches:<name>:Rules:<n>:When: '<text>' is not a predicate over a sample: <reason>`; an empty one, `a rule has no When` |
| a sink's `Where` | `Fathom:Sinks:<name>:Where: '<text>' is not a predicate over a sample: <reason>` |
| `fathom watch`, `Watch-SnmpValue`, `GET /plane` | `'<text>' is not a predicate over a sample: <reason>`: exit code 2, a terminating error, HTTP 400 |

The reason names the mistake: `No property or field 'Adress' exists in type 'SnmpTarget'`, `Syntax error`,
`Unterminated string literal`, `')' or operator expected`. A configuration that is refused at start does not start; one
that is refused on reload is not taken, and the last good configuration stays live.

An expression that compiles can still fail on one device: `In("10.0.0.0/99")` is refused when the tree composes, and a
rule that throws on a reading is logged once (event 1030) while the other rules go on.

## Next steps

- [The configuration file](config-file.md): the keys these expressions are written in.
- [Configuration cookbook](../configuration-cookbook.md): policies, watches and rules in complete files.
