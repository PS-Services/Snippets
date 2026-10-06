# Run with pwsh -NoProfile -File ./tests/RepoManagers.Tests.ps1.
# All package commands are mocked, including installs and sudo.
param([string]$Repository = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
function Assert-RepoTest($Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
$savedWindows = $env:IsWindows
try {
    $env:IsWindows = 'false'
    $module = Import-Module (Join-Path $Repository 'SnippetsManager.psm1') -Force -PassThru
    & $module {
        $script:Calls = [System.Collections.Generic.List[object]]::new()
        $script:Present = @('yay', 'mise', 'pacman')
        $script:FixtureExitCode = 0
        $script:YayOutput = @('aur/visual-studio-code-bin 1.99.0-1 (+100 2.5)', '    Code editor', 'extra/git 2.49.0-1 [installed]')
        $script:MiseOutput = @('node  JavaScript runtime', 'npm:@scope/tool  Scoped tool')
        function script:Get-Command {
            param($Name, $CommandType, $ErrorAction)
            if ($Name -in $script:Present) {
                [pscustomobject]@{ Source = "Invoke-${Name}Fixture" }
            }
        }
        function script:Invoke-yayFixture {
            $script:Calls.Add(@{ Source = 'yay'; Arguments = @($args | ForEach-Object { $_ }) })
            $global:LASTEXITCODE = $script:FixtureExitCode
            $script:YayOutput
        }
        function script:Invoke-miseFixture {
            $script:Calls.Add(@{ Source = 'mise'; Arguments = @($args | ForEach-Object { $_ }) })
            $global:LASTEXITCODE = $script:FixtureExitCode
            $script:MiseOutput
        }
        function script:sudo { throw 'A user package manager attempted sudo' }
        $script:Yay = New-PackageManager yy
        $script:Mise = New-PackageManager ms
        if ($script:Yay.UseSudo -or $script:Mise.UseSudo) { throw 'User package managers must not run under sudo' }
        if (-not $script:Yay.IsPresent -or -not $script:Mise.IsPresent) { throw 'Installed managers were not detected' }
        $pacmanRow = (New-PackageManager pm).ParseResultItem('extra/git 2.49.0-1', 'search', $false)
        if ($pacmanRow.Repo -ne 'sudo pacman') { throw 'Pacman elevation changed' }
        Register-SnippetsRepoAlias -Name yy -Description 'Snippets: [repos] yay' | Out-Null
        Register-SnippetsRepoAlias -Name ms -Description 'Snippets: [repos] mise' | Out-Null
    }

    & $module {
        $script:Present = @()
        Register-SnippetsRepoAlias -Name yy -Description 'Snippets: [repos] yay' | Out-Null
        Register-SnippetsRepoAlias -Name ms -Description 'Snippets: [repos] mise' | Out-Null
    }
    Assert-RepoTest (-not (Get-Alias yy,ms -ErrorAction SilentlyContinue)) 'Missing managers left stale snippet aliases'
    & $module {
        $script:Present = @('yay', 'mise', 'pacman')
        Register-SnippetsRepoAlias -Name yy -Description 'Snippets: [repos] yay' | Out-Null
        Register-SnippetsRepoAlias -Name ms -Description 'Snippets: [repos] mise' | Out-Null
    }

    # Assigned and indented alias calls must resolve their invocation names.
    $rows = @(yy search code -Raw)
    Assert-RepoTest ($rows.Count -eq 2 -and $rows[0].Repo -eq 'yay') 'Yay search parsing or alias routing failed'
    Assert-RepoTest ($rows[0].ID -eq 'visual-studio-code-bin' -and $rows[0].Version -eq '1.99.0-1') 'AUR package/version lost'
    Assert-RepoTest ($rows[0].Command -eq '-S --noconfirm visual-studio-code-bin') 'Yay install suggestion is incorrect'
    $call = & $module { $script:Calls[-1] }
    Assert-RepoTest (($call.Arguments -join '|') -eq '--color|never|-Ss|code') 'Yay search parameters are incorrect'
    & $module { $script:YayOutput = @('git 2.49.0-1', 'visual-studio-code-bin 1.99.0-1') }
    $rows = @(yy list -Raw)
    Assert-RepoTest ($rows.Count -eq 2 -and $rows[0].Command -eq '-R --noconfirm git') 'Yay list parsing failed'

    $rows = @(ms search node -Raw)
    Assert-RepoTest ($rows.Count -eq 2 -and $rows[0].Description -eq 'JavaScript runtime') 'Mise search parsing failed'
    Assert-RepoTest ($rows[1].ID -eq 'npm:@scope/tool' -and $rows[1].Command -eq 'install npm:@scope/tool') 'Scoped backend ID lost'
    $call = & $module { $script:Calls[-1] }
    Assert-RepoTest (($call.Arguments -join '|') -eq 'search|node|--no-header') 'Mise search parameters are incorrect'
    $rows = @(ms search node -Global -Raw)
    Assert-RepoTest ($rows[0].Command -eq 'use --global node') 'Mise global install suggestion is incorrect'
    & $module {
        $script:MiseOutput = @(
            '{',
            '"node": [{"version":"22.1.0","installed":true},{"version":"20.0.0","installed":true},{"version":"24.0.0","installed":false}],',
            '"npm:@scope/tool": [{"version":"1.2.3","installed":true}]',
            '}'
        )
    }
    $rows = @(ms list -Raw)
    Assert-RepoTest ($rows.Count -eq 3) 'Mise inventory dropped versions or included an uninstalled version'
    Assert-RepoTest ($rows[0].Repo -eq 'mise' -and $rows[0].Version -eq '22.1.0') 'Mise installed version lost'
    Assert-RepoTest ($rows[2].Command -eq 'uninstall npm:@scope/tool@1.2.3') 'Mise uninstall suggestion lost backend/version'
    & $module {
        $script:MiseOutput = '[{"version":"22.1.0","installed":true},{"version":"20.0.0","installed":true}]'
    }
    $rows = @(ms list node -Global -Raw)
    Assert-RepoTest ($rows.Count -eq 2 -and $rows[0].ID -eq 'node' -and $rows[0].Version -eq '22.1.0') 'Filtered mise version array was not parsed'
    $call = & $module { $script:Calls[-1] }
    Assert-RepoTest (($call.Arguments -join '|') -eq 'ls|--installed|--json|node|--global') 'Mise list filter/scope lost'
    & $module { $script:MiseOutput = '[{"version":"1.2.3","installed":true}]' }
    $rows = @(ms list npm:@scope/tool -Raw)
    Assert-RepoTest ($rows.Count -eq 1 -and $rows[0].ID -eq 'npm:@scope/tool') 'Single filtered mise version lost its tool name'

    # Exercise the real dispatcher and native argument construction for mutations,
    # while the fake executables only record arguments.
    & $module { $script:YayOutput = 'ok'; $script:MiseOutput = 'ok' }
    $cases = @(
        @{ Code='yy'; Command='install'; Name='aur/example'; Expected='--color|never|-S|aur/example|--noconfirm' },
        @{ Code='yy'; Command='upgrade'; Name=''; Expected='--color|never|-Syu|--noconfirm' },
        @{ Code='yy'; Command='update'; Name='example'; Expected='--color|never|-Sy|example|--noconfirm' },
        @{ Code='yy'; Command='update'; Name=''; Expected='--color|never|-Sy|--noconfirm' },
        @{ Code='yy'; Command='uninstall'; Name='example'; Expected='--color|never|-R|example|--noconfirm' },
        @{ Code='yy'; Command='show'; Name='example'; Expected='--color|never|-Si|example' },
        @{ Code='ms'; Command='install'; Name='node@22'; Expected='install|node@22' },
        @{ Code='ms'; Command='install'; Name='node@22'; Global=$true; Expected='use|node@22|--global' },
        @{ Code='ms'; Command='upgrade'; Name=''; Expected='upgrade' },
        @{ Code='ms'; Command='update'; Name='node'; Expected='upgrade|node' },
        @{ Code='ms'; Command='update'; Name=''; Expected='upgrade' },
        @{ Code='ms'; Command='uninstall'; Name='npm:@scope/tool@1.2.3'; Expected='uninstall|npm:@scope/tool@1.2.3' },
        @{ Code='ms'; Command='show'; Name='node'; Expected='tool|node' }
    )
    foreach ($case in $cases) {
        Invoke-Any -managerCode $case.Code -Command $case.Command -Name $case.Name -Global:([bool]$case.Global) | Out-Null
        $call = & $module { $script:Calls[-1] }
        Assert-RepoTest (($call.Arguments -join '|') -eq $case.Expected) "Command mapping failed: $($case.Code) $($case.Command)"
    }
    ms install node@22 -OtherParameters @('--force') | Out-Null
    $call = & $module { $script:Calls[-1] }
    Assert-RepoTest ($call.Arguments[-1] -eq '--force') 'Additional parameters were lost'

    & $module { $script:FixtureExitCode = 2; $script:YayOutput = 'error: connection failed'; $script:MiseOutput = 'mise ERROR connection failed' }
    $output = ms search node -Raw
    Assert-RepoTest ($output -match 'connection failed') 'Mise command failure hidden'
    $output = yy search node -Raw
    Assert-RepoTest ($output -match 'connection failed') 'Yay command failure hidden'
    & $module { $script:FixtureExitCode = 0; $script:MiseOutput = '{}'; $script:YayOutput = @() }
    Assert-RepoTest ((ms list -Raw) -match 'No results') 'Empty mise inventory failed'
    Assert-RepoTest ((yy list -Raw) -match 'No results') 'Empty yay inventory failed'

    # Both OS dispatchers are tested without contacting unrelated repositories.
    $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $Repository 'SnippetsManager.psm1'), [ref]$null, [ref]$null)
    foreach ($functionName in @('Invoke-AllLinux', 'Invoke-All')) {
        $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $functionName }, $true)
        & $module {
            param($text)
            . ([scriptblock]::Create($text.Replace('function Invoke-All', 'function script:Invoke-All').Replace('$IsLinux', '$script:FixtureLinux')))
            function script:Test-PackageManagerPresent {
                param($Code, $Store, [switch]$Interactive)
                return ($Code -eq 'yy' -and 'yay' -in $script:Present) -or ($Code -eq 'ms' -and 'mise' -in $script:Present)
            }
            $script:YayOutput = 'aur/node-bin 22.0.0-1 (+1 0.1)'
            $script:MiseOutput = 'node  JavaScript runtime'
        } $node.Extent.Text
    }
    foreach ($platform in @('Linux', 'macOS', 'Windows')) {
        $rows = @(& $module {
            param($platform)
            $script:FixtureLinux = $platform -eq 'Linux'
            if ($platform -eq 'Windows') { Invoke-All search node -Raw }
            else { Invoke-AllLinux search node -Raw }
        } $platform)
        Assert-RepoTest (@($rows | Where-Object Repo -eq 'mise').Count -eq 1) "Mise missing from $platform repos"
        $expectedYay = if ($platform -eq 'Linux') { 1 } else { 0 }
        Assert-RepoTest (@($rows | Where-Object Repo -eq 'yay').Count -eq $expectedYay) "Yay platform dispatch incorrect: $platform"
    }
    & $module { $script:Present = @(); $script:Calls.Clear(); $script:FixtureLinux = $true }
    $rows = @(& $module { Invoke-AllLinux search node -Raw })
    Assert-RepoTest ($rows.Count -eq 0 -and (& $module { $script:Calls.Count }) -eq 0) 'repos invoked an unavailable manager'
    $present = & $module { (New-PackageManager yy).IsPresent -or (New-PackageManager ms).IsPresent }
    Assert-RepoTest (-not $present) 'Missing executable was detected as installed'
    Write-Output "PASS: yay/mise aliases, command mapping, search/list parsing, versions, failures, and Linux/macOS/Windows repos dispatch on PowerShell $($PSVersionTable.PSVersion)"
} finally {
    $env:IsWindows = $savedWindows
    Remove-Module SnippetsManager -ErrorAction SilentlyContinue
}
