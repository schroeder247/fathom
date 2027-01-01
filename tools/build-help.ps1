#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#
<#
.SYNOPSIS
Turn the cmdlet pages into the help Get-Help reads: src/Fathom.Snmp.PowerShell/en-US.

.DESCRIPTION
The pages under docfx/powershell are the one source of the module's help. platyPS (Microsoft.PowerShell.PlatyPS)
compiles every cmdlet page into Fathom.Snmp.PowerShell.dll-Help.xml; about_Fathom.md becomes the plain-text
about_Fathom.help.txt, its markdown fences and the examples marker dropped. Both are committed beside the module
and copied to its output, so `Get-Help Get-SnmpValue -Full` shows the page, examples and all. Run this after
editing a page; HelpTests fails while the committed help says something the pages no longer do.

Needs PowerShell 7.6+ and: Install-PSResource -Name Microsoft.PowerShell.PlatyPS -Version 1.0.3 -Scope CurrentUser

.EXAMPLE
./tools/build-help.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$pages = Join-Path $root 'docfx/powershell'
$target = Join-Path $root 'src/Fathom.Snmp.PowerShell/en-US'
Import-Module -Name Microsoft.PowerShell.PlatyPS -MinimumVersion 1.0.3

# platyPS copies an example's markdown into the MAML whole: the ```powershell and ```Output fences, the blank
# lines between them as a U+0080 placeholder, all in the example's introduction, with its code and remarks
# empty -- so Get-Help printed the fences. Each example is rebuilt the way Get-Help lays one out: the page's
# PowerShell block as the example's code; what it printed, then the explanation, as its remarks.
function Format-Example {
    param([string] $Path, [string] $Destination)
    $maml = 'http://schemas.microsoft.com/maml/2004/10'
    $dev = 'http://schemas.microsoft.com/maml/dev/2004/10'
    $xml = [xml]::new()
    $xml.Load($Path)
    $ns = [System.Xml.XmlNamespaceManager]::new($xml.NameTable)
    $ns.AddNamespace('maml', $maml)
    $ns.AddNamespace('dev', $dev)
    $ns.AddNamespace('command', 'http://schemas.microsoft.com/maml/dev/command/2004/10')
    # PlatyPS emits pipeline binding on the parameter details but defaults the syntax copies to false.
    # Keep both views in Get-Help consistent with the page, including commands with several parameter sets.
    foreach ($command in $xml.SelectNodes('//command:command', $ns)) {
        $binding = @{}
        foreach ($parameter in $command.SelectNodes('command:parameters/command:parameter', $ns)) {
            $name = $parameter.SelectSingleNode('maml:name', $ns).InnerText
            $binding[$name] = $parameter.GetAttribute('pipelineInput')
        }
        foreach ($parameter in $command.SelectNodes('command:syntax/command:syntaxItem/command:parameter', $ns)) {
            $name = $parameter.SelectSingleNode('maml:name', $ns).InnerText
            if ($binding.ContainsKey($name)) { $parameter.SetAttribute('pipelineInput', $binding[$name]) }
        }
    }
    foreach ($example in $xml.SelectNodes('//command:example', $ns)) {
        $introduction = $example.SelectSingleNode('maml:introduction', $ns)
        $code = [System.Collections.Generic.List[string]]::new()
        $remarks = [System.Collections.Generic.List[string]]::new()
        # A fenced block with a blank line in it arrives as several paragraphs with a placeholder between, so a
        # block is gathered until its closing fence, the placeholder standing for the blank line it was.
        $block = $null
        foreach ($para in @($introduction.SelectNodes('maml:para', $ns))) {
            # An example marker and its opening fence can arrive in the same paragraph.
            $text = ($para.InnerText -replace "`r`n", "`n") -replace '(?s)^\s*<!--.*?-->\s*', ''
            $null = $introduction.RemoveChild($para)
            $blank = $text -match '^[\p{Cc}\s]*$'
            if ($null -eq $block) {
                if ($text -match '^```') { $block = [System.Collections.Generic.List[string]]::new() }
                elseif (-not $blank -and $text -notmatch '^\s*<!--') { $remarks.Add($text); continue }
                else { continue }
            }
            $block.Add($(if ($blank) { '' } else { $text }))
            $whole = $block -join "`n"
            if ($whole -match '(?s)^```(?<language>\w*)\n(?<body>.*?)\n?```$') {
                if ($Matches.language -eq 'powershell') { $code.Add($Matches.body) } else { $remarks.Add($Matches.body) }
                $block = $null
            }
        }
        $example.SelectSingleNode('dev:code', $ns).InnerText = $code -join "`n`n"
        $remarkNode = $example.SelectSingleNode('dev:remarks', $ns)
        foreach ($text in $remarks) {
            $para = $xml.CreateElement('maml', 'para', $maml)
            $para.InnerText = $text
            $null = $remarkNode.AppendChild($para)
        }
    }
    $xml.Save($Destination)
}

$staging = Join-Path ([System.IO.Path]::GetTempPath()) "fathom-help-$([guid]::NewGuid().ToString('N'))"
try {
    $help = Get-ChildItem -Path $pages -Filter '*-*.md' | Sort-Object Name | ForEach-Object { Import-MarkdownCommandHelp -Path $_.FullName }
    $maml = $help | Export-MamlCommandHelp -OutputFolder $staging
    $null = New-Item -ItemType Directory -Force -Path $target
    Format-Example -Path $maml.FullName -Destination (Join-Path $target 'Fathom.Snmp.PowerShell.dll-Help.xml')

    # An about topic is plain text: the page without its marker comment and without its fence lines.
    $about = Get-Content -Path (Join-Path $pages 'about_Fathom.md') |
        Where-Object { $_ -notmatch '^<!-- examples:' -and $_ -notmatch '^```' }
    Set-Content -Path (Join-Path $target 'about_Fathom.help.txt') -Value $about
    '{0} cmdlets and about_Fathom written to {1}' -f $help.Count, $target
}
finally {
    if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
}
