# Learn Fathom

Learn Fathom from a first read to the most advanced things it does, on the face you work in. There are three paths, one
for each face. All three start from the same SNMP ideas and the same lab, and every level has the same parts, so you can
change paths and still know where you are.

| If you | Follow | You'll go from | To |
| --- | --- | --- | --- |
| write C# and build .NET applications | [The C# path](csharp.md) | Reading one value off one device | A service that polls an environment, keeps history, serves agents of its own, and is tested and observed |
| administer devices and write PowerShell scripts | [The PowerShell path](powershell.md) | Reading a device at the prompt | Configurations kept in files, and scripts that run on a schedule with no one at the keyboard |
| work at a terminal, in Bash, zsh or cmd | [The CLI path](cli.md) | `fathom get` | Maps of the network, templates, recordings, and scripts that act on `fathom`'s exit codes |

The PowerShell and CLI paths have no C#: every page and section they send you to is written for the shell. An
administrator can use both, since each `fathom` command mirrors a cmdlet.

## Start with the shared steps

1. **[SNMP and Fathom, in plain words](snmp-and-fathom.md):** agents, OIDs, the MIB, tables, the protocol versions, and
   the words Fathom adds — target, configuration, environment, scope — with the C# type, the cmdlet and the command for
   each task. Skip the first half if you know SNMP.
2. **[Coming from Net-SNMP](coming-from-net-snmp.md):** `snmpget`, `snmpwalk`, `snmptable`, `snmpset` and the rest,
   side by side with their `fathom` command and their cmdlet, and what differs. Read it if those tools are in your
   fingers.
3. **[The lab](lab.md):** two switches served on your own machine, so every exercise has something to read, write and
   break.

## See the levels side by side

| Stage | C# path | PowerShell path | CLI path |
| --- | --- | --- | --- |
| Beginner | [1. Read a device](csharp.md#level-1-read-a-device) | [1. Read a device](powershell.md#level-1-read-a-device) | [1. Read a device](cli.md#level-1-read-a-device) |
| Beginner | [2. Read the environment](csharp.md#level-2-read-the-environment) | [2. Walks, tables, and the MIB](powershell.md#level-2-walks-tables-and-the-mib) | [2. Walks, tables, and the MIB](cli.md#level-2-walks-tables-and-the-mib) |
| Intermediate | [3. Configure from a file](csharp.md#level-3-configure-from-a-file) | [3. Work from a configuration](powershell.md#level-3-work-from-a-configuration) | [3. Work from a configuration](cli.md#level-3-work-from-a-configuration) |
| Intermediate | [4. Write and secure](csharp.md#level-4-write-and-secure) | [4. Write and secure](powershell.md#level-4-write-and-secure) | [4. Write and secure](cli.md#level-4-write-and-secure) |
| Advanced | [5. Poll and react](csharp.md#level-5-poll-and-react) | [5. Watching, maps, and templates](powershell.md#level-5-watching-maps-and-templates) | [5. Watching, maps, templates, and recordings](cli.md#level-5-watching-maps-templates-and-recordings) |
| Advanced | [6. Run it in production](csharp.md#level-6-run-it-in-production) | [6. Run unattended](powershell.md#level-6-run-unattended) | [6. Script it](cli.md#level-6-script-it) |
| Advanced | [7. Serve and extend](csharp.md#level-7-serve-and-extend) | | |

Every level has the same four parts:

- **What you'll learn:** the skills the level adds.
- **Read:** the pages and sections to read, in order. The path links to them; it doesn't repeat them.
- **Try it:** exercises against the lab, each with a solution or a hint to compare yours with. Try first, then open it.
- **Check yourself:** what you should be able to do before you move on.

A stage is a label, not a gate. Already know the basics? Read a level's *Check yourself* list, and start at the first
level whose list you can't tick off.

## Know which page to read

The paths tell you what to read and when. The pages they send you to are of four kinds, and each kind answers a
different question:

| Kind | Answers | Where |
| --- | --- | --- |
| Quickstarts and tutorials | "Show me, step by step." | The quickstarts for [C#](../get-started/quickstart.md), [PowerShell](../get-started/quickstart-powershell.md) and [the CLI](../get-started/quickstart-cli.md); the [C# tutorial](../tutorial/index.md); the numbered [PowerShell steps](../powershell/index.md) |
| How-to guides and recipes | "How do I do this task?" | The how-to guides, from [Compose a request](../how-to/compose-a-request.md) on; the [C# cookbook](../cookbook.md), the [PowerShell cookbook](../powershell/cookbook.md) and the [configuration cookbook](../configuration-cookbook.md) |
| Reference | "What exactly does this take and return?" | The [API reference](../../api/index.md), the [cmdlet reference](../../powershell/Fathom.md) and `Get-Help`, [every CLI command](../how-to/cli.md) and `fathom help`, [the configuration file](../reference/config-file.md), [expressions](../reference/expressions.md) and [files and formats](../reference/file-formats.md) |
| Concepts | "Why does it work this way?" | [SNMP and Fathom, in plain words](snmp-and-fathom.md) for every reader; the [concept pages](../concepts/components.md) for C# |

When something fails, read [Troubleshoot](../how-to/troubleshoot.md) and [Errors and exceptions](../reference/errors.md);
at the prompt, `Get-Help about_Fathom` has the errors every cmdlet shares, and `fathom --help` lists the CLI's exit codes.

> [!CAUTION]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided "as is",
> without warranty of any kind: use it at your own risk. The exercises write to the devices they reach. Run them against
> the lab, not production.
