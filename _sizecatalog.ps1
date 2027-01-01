[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseSingularNouns', 'global:Invoke-Snippets', Justification='Snippets is the product name and existing public command.')]
param([switch]$VerboseSwitch)
if ($VerboseSwitch) { Write-Verbose 'Loading SizeCatalog shortcuts' -Verbose }

# Like _repos.ps1, this file is dot-sourced by the Snippets profile.
# Keep startup cheap. Only a catalog operation needs the compiled cmdlet.
function global:Invoke-Snippets {
    param([string]$Command)
    switch ($Command) {
        'sizecatalog' { Invoke-SizeCatalog @args; return }
        { $_ -in '', 'help', '--help', '-h' } {
            'snippets sizecatalog [view | empty | scan | refresh | mcp | serve | attach | help]'
            return
        }
        default { throw "Unknown Snippets command '$Command'. Try snippets sizecatalog help." }
    }
}

function global:Invoke-SizeCatalog {
    <#
    .SYNOPSIS
    Open the viewer, manage a catalog, or start its MCP server.
    .EXAMPLE
    snippets sizecatalog scan -Drive F -WorkerCount 8
    .EXAMPLE
    szc view ./SizeCatalog.sqlite
    #>
    $arguments = $args
    $action = if ($args.Count) { [string]$args[0] } else { 'view' }
    if ($action -in 'help', '--help', '-h') {
        @'
snippets sizecatalog  (shortcuts: sizecatalog, szc)
  view [database]                         Open the viewer and return immediately (default)
  empty [-DatabasePath file]              Create an empty catalog without scanning
  scan [-Path folder | -Drive F | -System] [-DatabasePath file] [-WorkerCount 4]
  refresh [-DatabasePath file] [-WorkerCount 4]
  mcp [database]                          Start a headless MCP session
  mcp-ui [database]                       Start MCP with a visible viewer
  serve NAME [database]                   Allow attachment to a desktop window
  attach NAME                             Connect to a running viewer
Default database: SizeCatalog.sqlite in the current working directory.
Scans show live progress. Ctrl+C or Windows Ctrl+Break cancels. Use -ProgressAction SilentlyContinue to hide progress.
'@
        return
    }
    if ($action -in 'scan', 'empty', 'refresh', 'view', 'mcp', 'mcp-ui', 'serve', 'attach') {
        if ($args.Count -gt 1) { $arguments = $args[1..($args.Count-1)] } else { $arguments = @() }
    } elseif ($action -like '-*' -and $action -notlike '--*') {
        $action = 'scan'
    } elseif ($action -like '--*' -or $action -match '\.(sqlite3?|db)$' -or (Test-Path -LiteralPath $action -PathType Leaf)) {
        $action = 'view'
    } else {
        throw "Unknown SizeCatalog action '$action'. Try snippets sizecatalog help."
    }
    if ($action -in 'scan', 'empty', 'refresh') {
        Import-Module (Join-Path $PSScriptRoot 'SizeCatalog/SizeCatalog.psd1') -Global -ErrorAction Stop
        switch ($action) {
            'empty'   { SizeCatalog\New-SizeCatalog -Empty @arguments }
            'refresh' { SizeCatalog\New-SizeCatalog -Refresh @arguments }
            'scan'    { SizeCatalog\New-SizeCatalog @arguments }
        }
        return
    }
    $viewer = Get-Command sizecatalog-viewer -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$viewer) { throw 'Install the Snippets.SizeCatalog.Viewer .NET tool and put its tools directory on PATH.' }
    if ($action -eq 'view') {
        if ($arguments.Count -gt 1 -or ($arguments.Count -and $arguments[0] -like '-*')) {
            & $viewer.Source @arguments
            return
        }
        # Launch the desktop without tying its lifetime to the pipeline.
        $launch = [System.Diagnostics.ProcessStartInfo]::new($viewer.Source)
        $launch.WorkingDirectory = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
        $launch.UseShellExecute = $false
        $launch.CreateNoWindow = $true
        foreach ($argument in $arguments) { $launch.ArgumentList.Add([string]$argument) }
        [System.Diagnostics.Process]::Start($launch).Dispose()
    }
    else { & $viewer.Source "--$($action.ToLowerInvariant())" @arguments }
}

Set-Alias -Scope Global -Name snippets -Value Invoke-Snippets -Description 'Snippets: [snippets] Run a Snippets command'
Set-Alias -Scope Global -Name sizecatalog -Value Invoke-SizeCatalog -Description 'Snippets: [sizecatalog] Manage file size catalogs'
Set-Alias -Scope Global -Name szc -Value Invoke-SizeCatalog -Description 'Snippets: [sizecatalog] Manage file size catalogs'
