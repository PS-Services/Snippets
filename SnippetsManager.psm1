using namespace System.Collections
using namespace System.Collections.Generic
using namespace System.IO
using namespace System.Linq
using namespace System.Management.Automation
using namespace System.Reflection
using namespace System.Text.RegularExpressions

<#
    .Description
    The `ResultItem` class is returned by the RepositorySnippets module as list results.
#>
class ResultItem {
    [string]$Repo
    [string]$Command
    [string]$ID
    [string]$Version
    [string]$Name
    [string]$Description
    [PackageManager]$PackageManager
    [string]$Line

    ResultItem(
        [string]$r,
        [string]$i,
        [string]$v,
        [string]$n,
        [string]$ins,
        [string]$d = '',
        [PackageManager]$pm,
        [string]$l
    ) {
        $this.Repo = $r
        $this.ID = $i
        $this.Version = $v
        $this.Name = $n
        $this.Command = $ins
        $this.Description = $d
        $this.PackageManager = $pm
        $this.Line = $l
    }

    [string]ToString() {
        return $this.Line
    }
}

<#
    .Description
    The `PackageManager` class is the base class for Package Managers defined in the RepositorySnippets module.
#>
class PackageManager {
    [string]$Name
    [string]$Executable
    [Object]$Command
    [bool]$IsScript = $false
    [bool]$IsPresent = $false
    [string]$Search = 'search'
    [string]$Install = 'install'
    [string]$Upgrade = 'upgrade'
    [string]$Update = 'update'
    [string]$Uninstall = 'uninstall'
    [string]$Display = 'show'
    [Object[]]$List = 'list'
    [bool]$UseSudo = $false
    [int]$ExitCode = 0

    PackageManager(
        [string]$N,
        [string]$Exe,
        [string]$S,
        [string]$I,
        [string]$Upg,
        [string]$Upd,
        [Object[]]$L,
        [string]$Un = 'uninstall',
        [string]$D,
        [bool]$useSudo
    ) {
        $this.Name = $N
        $this.Executable = $Exe
        $this.Search = $S
        $this.Install = $I
        $this.Upgrade = $Upg
        $this.Update = $Upd
        $this.List = $L
        $this.Uninstall = $Un
        $this.Display = $D
        $this.UseSudo = $useSudo

        $this.Command = Get-Command $this.Executable -ErrorAction SilentlyContinue
        if ($this.Command) {
            $this.IsPresent = $true
            $this.IsScript = $this.Command.Source.EndsWith('.ps1')
        }
    }

    <#
        .Description
        The `ParseResultItem` method is overwridden in each `PackageManager` sub-class.

        This method parses individual lines of text and if a `ResultItem` can be created then
        it creates a new `ResultItem` and returns it, otherwise it returns `$null`.
    #>
    [ResultItem]ParseResultItem(
        [string]$Line,
        [string]$Command,
        [Switch]$Global) {
        return [ResultItem]::new($this.Name, $line, '', $line, $Command, $this, $Line)
    }

    <#
        .Description
        The `ConvertItem` method can be overwridden in each `PackageManager` sub-class.

        This method converts objects to JSON and then submits the JSON to the `ParseResultItem` method.
    #>
    [ResultItem]ConvertItem([Object]$item, [Switch]$Global, $Command) {
        [string]$json = ConvertTo-Json $item -Depth 3 -EnumsAsStrings -Compress
        if ($item -is [Microsoft.PowerShell.Commands.MemberDefinition]) {
            $def = ($item.Definition.Replace("System.Management.Automation.PSCustomObject $($item.Name)=@", '').Trim('{}'.ToCharArray()).Split(';'))

            foreach ($line in $def) {
                if ($line.StartsWith('version')) {
                    $parts = $line.Split('=')

                    [ResultItem]$resultItem = [ResultItem]::new($this.Name, $item.Name, $parts[1], $item.Name, '', '', $null, '')

                    $json = ConvertTo-Json $resultItem -Depth 3 -EnumsAsStrings -Compress
                }
            }
        }

        if ($json) {
            return $this.ParseResultItem($json.ToString(), $Command, $Global)
        }

        return $item.toString()
    }

    <#
        .Description
        The `ParseResults` method _should not_ be overwridden in each `PackageManager` sub-class.

        This method parses the results returned by a Package Manager by sending each line of text or object to
        the `ConvertItem` (for objects) or `ParseResultItem` (for text), and aggregates the results to a `List[ResultItem]`
        collection.
    #>
    [Object]ParseResults(
        [Object[]]$executeResults,
        [string]$Command,
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [switch]$Global = $false,
        [bool]$Verbose = $false) {
        $resultItems = [List[ResultItem]]::new()

        if ($Command -imatch 'search|list' ) {
            foreach ($line in $executeResults) {
                [ResultItem]$item = $null

                if ($line -is [string]) {
                    $item = $this.ParseResultItem($line, $Command, $Global)
                }
                elseif ($line -is [RemoteException] -or $line -is [ErrorRecord]) {
                    $item = $null
                }
                else {
                    $item = $this.ConvertItem($line, $Global, $Command)
                }

                if ($item) {
                    if ($Describe.IsPresent -and $Describe) {
                        $Description = $this.Invoke(
                            'info',
                            $item.ID,
                            '',
                            '',
                            $false,
                            $AllRepos,
                            $Raw,
                            $false,
                            $Global,
                            $false,
                            $false,
                            @())

                        if ($Description -is [Object[]]) {
                            $Description = $Description | Join-String -Separator ([System.Environment]::NewLine)
                        }

                        if ($Description -is [string]) {
                            $item.Description = $Description
                        }
                    }
                    $resultItems.Add($item)
                }
            }

            if (($AllRepos.IsPresent -and -not $AllRepos -and -not $Raw) -or
            (-not $AllRepos.IsPresent -and -not $Raw)) {
                if ($Verbose) {
                    return $resultItems | Sort-Object -Property ID | Format-Table -AutoSize
                }

                return $resultItems | Sort-Object -Property ID | Format-Table -AutoSize -Property Repo, Command
            }
            else {
                return $resultItems
            }
        }
        else {
            return $executeResults
        }
    }

    <#
        .Description
        The `Execute` method _should not_ be overwridden in each `PackageManager` sub-class.

        This method executes the command being invoked on the Package Manager and returns the raw results.
    #>
    [Object]Execute(
        [string]$Command,
        [Object[]]$params,
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [switch]$Global = $false,
        [bool]$Verbose = $false,
        [bool]$Sudo = $false) {
        $toExecute = $this.Command.Source

        if ($Sudo) {
            $params = @($toExecute) + $params
            $toExecute = 'sudo'
        }

        $executeResults = ''
        if ($this.IsScript) {
            Write-Verbose "[$($this.Name)] Invoke-Expression `"& `"$toExecute`" $params`"" -Verbose:$Verbose
            $executeResults = Invoke-Expression "& `"$toExecute`" $params"
        }
        else {
            Write-Verbose "[$($this.Name)] & $toExecute $params" -Verbose:$Verbose
            $executeResults = & $toExecute $params 2>&1

            try {
                $fromJson = $executeResults | ConvertFrom-Json -ErrorAction SilentlyContinue
                if ($fromJson) {
                    if ($fromJson.dependencies) {
                        $executeResults = @()
                        foreach ($dep in $fromJson.dependencies) {
                            $members = $dep | Get-Member -MemberType NoteProperty -ErrorAction SilentlyContinue
                            if ($members) {
                                foreach ($member in $members) {
                                    $executeResults += $member
                                }
                            }
                            else {
                                $executeResults = $fromJson
                                break
                            }
                        }
                    }
                    else {
                        $executeResults = $fromJson
                    }
                }
            }
            catch {
            }

            $this.ExitCode = $LASTEXITCODE
        }

        if ($this.ExitCode -ne 0) {
            if ($executeResults -is [string]) {
                return $executeResults
            }

            if ($executeResults -is [ResultItem[]]) {
                return $executeResults.Line
            }

            if ($executeResults -is [ResultItem]) {
                return $executeResults.Line
            }

            if ($executeResults -is [Object[]]) {
                [List[string]]$resultStrings = [List[string]]::new()

                foreach ($item in $executeResults) {
                    $resultStrings.Add("$item")
                }

                $resultString = [string]::Join("`n", $resultStrings);

                if ($resultString -imatch ('no [^\n]*package found')) {
                    return $null
                }

                return $resultString
            }

            throw "``$toExecute $params`` resulted in error (exit code: $LASTEXITCODE)"
        }

        if ($env:IsWindows -ieq 'true') {
            & refreshenv
        }

        return $this.ParseResults(
            $executeResults, $Command, $Install, $AllRepos, $Raw, $Describe, $Global, $Verbose)
    }

    <#
        .Description
        The `ParseResultItem` method may be overwridden in each `PackageManager` sub-class.

        This method adds parameters to the invocation to be executed.
    #>
    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        return $params
    }

    <#
        .Description
        [Depracated] The `Invoke` method _should not_ be overwridden in each `PackageManager` sub-class.

        This overload of the `Invoke` method should not be used.
    #>
    [Object]Invoke(
        [string]$Command = 'search',
        [string]$Name = $null,
        [string]$SubCommand = $null,
        [string]$Store = 'winget',
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [bool]$Verbose = $false,
        [bool]$Exact = $false) {
        return $this.Invoke($Command, $Name, $SubCommand, `
                $Store, $Install, $AllRepos, $Raw, $Describe, $false, $Verbose, $Exact, `
            @())
    }

    # Install through the selected manager, retaining its executable and policy.
    # Adapters may preserve additional options from their selected search result.
    [Object]InstallResult([ResultItem]$Item, [switch]$Global, [bool]$Verbose, [Object[]]$OtherParameters) {
        return $this.Invoke('install', $Item.ID, '', '', $false, $false, $true,
            $false, $Global, $Verbose, $false, $OtherParameters)
    }

    <#
        .Description
        The `Invoke` method _should not_ be overwridden in each `PackageManager` sub-class.

        This overload of the `Invoke` method should be called to invoke an operation on the `PackageManager`.
    #>
    [Object]Invoke(
        [string]$Command = 'search',
        [string]$Name = $null,
        [string]$SubCommand = $null,
        [string]$Store = 'winget',
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [switch]$Global = $false,
        [bool]$Verbose = $false,
        [bool]$Exact = $false,
        [Object[]]$OtherParameters = @()) {
        $itemName = $Name
        $itemCommand = $Command

        if ($Name -eq '' -and -not($Command -imatch '^(list|upgrade|update)$')) {
            $itemName = $Command
            $itemCommand = 'search'
        }

        if ($Install) {
            $itemCommand = 'search'
        }

        $params = @()

        $Sudo = $this.UseSudo

        Switch -regex ($itemCommand) {
        ('^search|find') {
                if ($this.Search) {
                    $params += $this.Search
                }
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                $params += $itemName
                $Sudo = $Sudo -and $False
            }

        ('^install') {
                $params += $this.Install
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                $params += $itemName
                $Sudo = $Sudo -and $True
            }

        ('^upgrade') {
                $params += $this.Upgrade
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                $params += $itemName
                $Sudo = $Sudo -and $True
            }

        ('^update') {
                $params += $this.Update
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                $params += $itemName
                $Sudo = $Sudo -and $True
            }

        ('^uninstall|remove') {
                $params += $this.Uninstall
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                $params += $itemName
                $Sudo = $Sudo -and $True
            }

      ('^show|details|info') {
                $params += $this.Display
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                $params += $itemName
                $Sudo = $Sudo -and $False
            }

      ('^list') {
                $params += $this.List
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                if ($itemName) {
                    $params += $itemName
                }
                $Sudo = $Sudo -and $False
            }

            default {
                $params += $itemCommand
                if ($SubCommand.Trim().Length -gt 0) {
                    $params += $SubCommand.Trim()
                }
                if ($itemName) {
                    $params += $itemName
                }
            }
        }

        if (-not $params[0]) {
            throw "``$Command`` not supported for ``$($this.Repo)``"
        }

        if ($OtherParameters) {
            $params += $OtherParameters
        }

        $params = $this.AddParameters($itemCommand, $Global, $params)

        $executeRaw = $Raw -or $Exact -or $Install
        $results = $this.Execute($itemCommand, $params, $Install, $AllRepos, $executeRaw, $Describe, $Global, $Verbose, $Sudo)

        if (-not $results) {
            return "`n[$($this.Executable)] No results.`n"
        }

        # A failed search must retain its diagnostic and must never install.
        if ($this.ExitCode -ne 0) {
            return $results
        }

        if ($Exact) {
            $results = @($results | Where-Object ID -EQ $itemName)
            if (-not $results) {
                return "`n[$($this.Executable)] No results.`n"
            }
        }

        # Aggregate searches defer installation until all managers are searched.
        if ($Install -and -not $AllRepos) {
            $firstItem = GetFirstItem -OfType ([ResultItem]) -Enum $results
            if ($firstItem) {
                return $this.InstallResult($firstItem, $Global, $Verbose, $OtherParameters)
            }
        }

        if ($Exact -and -not $AllRepos -and -not $Raw) {
            if ($Verbose) {
                return ($results | Format-Table -Property Repo, Command, Line)
            }
            return ($results | Format-Table -Property Repo, Command)
        }
        return $results
    }
}

class AptManager : PackageManager {
    AptManager() : base(
        'apt', 'apt', 'search', 'install',
        'upgrade', 'update', @('list', '--installed'), 'remove', 'info', $true
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        if ($Command -imatch 'list|info') {
            return $params
        }

        return $params + '-y'
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        # golang-github-sahilm-fuzzy-dev/stable,oldstable,testing 0.1.0-1.1 all
        $regex = [Regex]::new('^([A-Za-z0-9_\-\.+]+)\/[A-Za-z0-9_\-\,]+\s+([A-Za-z0-9\.\-+]+)\s?')

        if ($regex.IsMatch($line)) {
            $id = $regex.Match($line).Groups[1].Value.Trim()
            $ver = $regex.Match($line).Groups[2].Value.Trim()
            $desc = $null
            $index = $line.IndexOf($id)
            $nme = $line.Substring(0, $index).Trim()
            $inst = ''
            switch -regex ($Command) {
                'search' {
                    $inst = "$($this.Install) $id=$ver"
                }
                'list' {
                    $inst = "$($this.Uninstall) $id"
                }
            }

            return [ResultItem]::new(
                "sudo $($this.Executable)", $id, $ver, $nme, $inst, $desc, $this, $Line
            )
        }

        return $null
    }
}
class ZypperManager : PackageManager {
    ZypperManager() : base(
        'zypper', 'zypper', 'search', 'install',
        'upgrade', 'update', 'search', 'remove', 'info', $true
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        if ($Command -imatch 'search|list|info') {
            return $params
        }

        return $params + '-y'
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        # golang-github-sahilm-fuzzy-dev/stable,oldstable,testing 0.1.0-1.1 all
        $regex = [Regex]::new('^\s+\|\s([^\s]+)\s+\|([^|]+)\|')
        switch -regex ($Command) {
            'list' {
                $regex = [Regex]::new('^i.\s+\|\s([^\s]+)\s+\|([^|]+)\|')
            }
        }
        $ver = $null
        if ($regex.IsMatch($line)) {
            $id = $regex.Match($line).Groups[1].Value.Trim()
            #$ver = $regex.Match($line).Groups[2].Value.Trim()
            $desc = $regex.Match($line).Groups[2].Value.Trim()
            $nme = $id
            $inst = ''
            switch -regex ($Command) {
                'search' {
                    $inst = "$($this.Install) $id # $desc"
                }
                'list' {
                    $inst = "$($this.Uninstall) $id # $desc"
                }
            }

            return [ResultItem]::new(
                "sudo $($this.Executable)", $id, $ver, $nme, $inst, $desc, $this, $Line
            )
        }

        return $null
    }
}

class HomebrewManager : PackageManager {
    [string]$Store = 'main'

    HomebrewManager() : base(
        'brew', 'brew', 'search', 'install',
        'upgrade', 'update', 'list', 'uninstall', 'info', $false
    ) {
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        # golang-github-sahilm-fuzzy-dev/stable,oldstable,testing 0.1.0-1.1 all
        $regex = [Regex]::new('^([A-Za-z0-9_\-]+@?(\d*))')

        if ($regex.IsMatch($line)) {
            $id = $regex.Match($line).Groups[1].Value.Trim()

            $ver = ''
            if ($regex.Match($line).Groups.Count -gt 2) {
                $ver = $regex.Match($line).Groups[2].Value.Trim()
            }

            $desc = $null
            $inst = ''
            switch -regex ($Command) {
                'search' {
                    if ($ver.Length -eq 0) {
                        $inst = "install $id"
                    }
                    else {
                        $inst = "install $id@$ver"
                    }
                }
                'list' {
                    $inst = "uninstall $id"
                }
            }

            return [ResultItem]::new(
                $this.Executable, $id, $ver, $id, $inst, $desc, $this, $Line
            )
        }

        return $null
    }
}

class SnapManager : PackageManager {

    SnapManager() : base(
        'snap', 'snap', 'find', 'install',
        'upgrade', 'refresh', 'list', 'remove', 'info', $true
    ) {
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        # golang-github-sahilm-fuzzy-dev/stable,oldstable,testing 0.1.0-1.1 all
        $regex = [Regex]::new('^(?!Name)([\w\d\-]+)\s+([\w\d\.\-+]+)\s+[\d\s]*\s*[^\s]*\s*[^\s]+\s+(.*)')

        if ($regex.IsMatch($line)) {
            $id = $regex.Match($line).Groups[1].Value.Trim()

            $ver = ''
            if ($regex.Match($line).Groups.Count -gt 2) {
                $ver = $regex.Match($line).Groups[2].Value.Trim()
            }

            $desc = $null
            if ($regex.Match($line).Groups.Count -gt 3) {
                $desc = $regex.Match($line).Groups[3].Value.Trim()
            }
            $inst = ''
            switch -regex ($Command) {
                'search' {
                    if ($ver.Length -eq 0) {
                        $inst = "install $id"
                    }
                    else {
                        $inst = "$($this.Install) $id"
                    }
                }
                'list' {
                    $inst = "$($this.Uninstall) $id"
                }
            }

            return [ResultItem]::new(
                "sudo $($this.Executable)", $id, $ver, $id, $inst, $desc, $this, $Line
            )
        }

        return $null
    }
}

class PacmanManager : PackageManager {
    PacmanManager() : base(
        'pacman', 'pacman', '-Ss', '-S',
        '-Syu', '-Sy', '-Q', '-R', '-Si', $true
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        $result = [List[object]]::new()
        $result.Add('--color')
        $result.Add('never')

        foreach ($param in $params) {
            if (-not [string]::IsNullOrWhiteSpace([string]$param)) {
                $result.Add([string]$param)
            }
        }

        if ($Command -imatch 'install|upgrade|update|uninstall|remove') {
            $result.Add('--noconfirm')
        }

        return $result.ToArray()
    }

    [Object]Execute(
        [string]$Command,
        [Object[]]$params,
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [switch]$Global = $false,
        [bool]$Verbose = $false,
        [bool]$Sudo = $false) {
        $toExecute = $this.Command.Source

        if ($Sudo) {
            $params = @($toExecute) + $params
            $toExecute = 'sudo'
        }

        Write-Verbose "[$($this.Name)] & $toExecute $params" -Verbose:$Verbose
        $executeResults = & $toExecute $params 2>&1
        $this.ExitCode = $LASTEXITCODE

        $lines = [List[string]]::new()
        foreach ($entry in @($executeResults)) {
            if ($null -eq $entry) { continue }
            $text = "$entry".TrimEnd()
            if ($text) { $lines.Add($text) }
        }

        if ($this.ExitCode -ne 0) {
            $message = [string]::Join("`n", $lines)
            if ($this.ExitCode -eq 1 -and (
                    [string]::IsNullOrWhiteSpace($message) -or $message -match 'not found')) {
                return $null
            }

            if ($message) {
                return $message
            }

            throw "``$toExecute $params`` resulted in error (exit code: $($this.ExitCode))"
        }

        return $this.ParseResults(
            $lines.ToArray(), $Command, $Install, $AllRepos, $Raw, $Describe, $Global, $Verbose)
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        # extra/flatpak 1:1.18.2-1 [installed]
        # extra/attica 6.29.0-1 (kf6) [installed]
        # pacman 7.1.0.r9.g54d9411-2
        $regex = $null
        switch -regex ($Command) {
            'search|find' {
                $regex = [Regex]::new('^([A-Za-z0-9][A-Za-z0-9._+-]*)/([A-Za-z0-9][A-Za-z0-9._+-]*)\s+(\S+)(?:\s+.*)?$')
            }
            'list' {
                $regex = [Regex]::new('^([A-Za-z0-9][A-Za-z0-9._+-]*)\s+(\S+)$')
            }
        }

        if ($regex -and $regex.IsMatch($line)) {
            $match = $regex.Match($line)
            $id = $match.Groups[1].Value.Trim()
            $ver = $match.Groups[2].Value.Trim()
            if ($Command -imatch 'search|find') {
                $id = $match.Groups[2].Value.Trim()
                $ver = $match.Groups[3].Value.Trim()
            }

            $inst = ''
            switch -regex ($Command) {
                'search|find' {
                    $inst = "-S --noconfirm $id"
                }
                'list' {
                    $inst = "-R --noconfirm $id"
                }
            }

            $repo = $this.Executable
            if ($this.UseSudo) { $repo = "sudo $repo" }
            return [ResultItem]::new(
                $repo, $id, $ver, $id, $inst, $null, $this, $Line
            )
        }

        return $null
    }
}

class YayManager : PacmanManager {
    YayManager() : base() {
        $this.Name = 'yay'
        $this.Executable = 'yay'
        # AUR builds must run as the user; yay invokes sudo for pacman itself.
        $this.UseSudo = $false
        $this.Command = Get-Command $this.Executable -CommandType Application, ExternalScript -ErrorAction SilentlyContinue
        $this.IsPresent = [bool]$this.Command
        $this.IsScript = $this.IsPresent -and $this.Command.Source.EndsWith('.ps1')
    }
}

class MiseManager : PackageManager {
    [string]$ListedTool = ''

    MiseManager() : base(
        'mise', 'mise', 'search', 'install',
        'upgrade', 'upgrade', @('ls', '--installed', '--json'), 'uninstall', 'tool', $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        $result = @($params | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        if ($Command -eq 'list') {
            # A single-tool JSON query omits the tool name from its result.
            $this.ListedTool = ''
            if ($result.Count -gt 3 -and $result[3] -notlike '-*') { $this.ListedTool = $result[3] }
        }
        if ($Command -imatch '^(search|find)$') { $result += '--no-header' }
        if ($Global) {
            if ($Command -eq 'install') {
                $result[0] = 'use'
                $result += '--global'
            } elseif ($Command -eq 'list') {
                $result += '--global'
            }
        }
        return $result
    }

    [Object]ParseResults(
        [Object[]]$executeResults,
        [string]$Command,
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [switch]$Global = $false,
        [bool]$Verbose = $false) {
        if ($Command -eq 'list') {
            # Unfiltered JSON maps tool names to arrays; a single-tool query
            # returns only that tool's version array.
            # Flatten it before using the shared result formatting/filtering path.
            $lines = [List[object]]::new()
            foreach ($inventory in $executeResults) {
                if ($this.ListedTool -and $inventory.installed -eq $true -and $inventory.version) {
                    $lines.Add("$($this.ListedTool) $($inventory.version)")
                    continue
                }
                foreach ($tool in $inventory.PSObject.Properties) {
                    foreach ($version in $tool.Value) {
                        if ($version.installed -eq $true -and $version.version) {
                            $lines.Add("$($tool.Name) $($version.version)")
                        }
                    }
                }
            }
            $executeResults = $lines.ToArray()
        }
        return ([PackageManager]$this).ParseResults(
            $executeResults, $Command, $Install, $AllRepos, $Raw, $Describe, $Global, $Verbose)
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $text = [Regex]::Replace($Line, '\x1B\[[0-?]*[ -/]*[@-~]', '')
        $match = [Regex]::Match($text, '^([A-Za-z0-9][A-Za-z0-9._+:/@-]*)(?:\s+(.*))?$')
        if (-not $match.Success) { return $null }
        $id = $match.Groups[1].Value
        $details = $match.Groups[2].Value.Trim()
        $version = ''
        $description = ''
        $inst = ''
        switch -regex ($Command) {
            '^(search|find)$' {
                $description = $details
                $inst = "install $id"
                if ($Global) { $inst = "use --global $id" }
            }
            '^list$' {
                if (-not $details -or $details -match '\s') { return $null }
                $version = $details
                $inst = "uninstall $id@$version"
            }
            default { return $null }
        }
        return [ResultItem]::new($this.Name, $id, $version, $id, $inst, $description, $this, $Line)
    }
}

class WinGetManager : PackageManager {
    [string]$Store = 'winget'
    [switch]$InteractiveParameter = $false

    WinGetManager([string]$S, [switch]$I) : base(
        'winget', 'winget', 'search', 'install',
        'upgrade', 'update', 'list', 'uninstall', 'show', $false
    ) {
        $this.Store = $s
        $this.InteractiveParameter = $i
    }

    [Object]InstallResult([ResultItem]$Item, [switch]$Global, [bool]$Verbose, [Object[]]$OtherParameters) {
        $options = @()
        if ($Item.Version -and $Item.Version -ne 'Unknown') { $options += @('--version', $Item.Version) }
        if ($this.InteractiveParameter) { $options += '-i' }
        $selectedStore = $this.Store
        if ($Item.Version -eq 'Unknown') { $selectedStore = 'msstore' }
        if ($selectedStore) { $options += @('-s', $selectedStore) }
        if ($OtherParameters) { $options += $OtherParameters }
        return $this.Invoke('install', $Item.ID, '', $this.Store, $false, $false, $true,
            $false, $Global, $Verbose, $false, $options)
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $exp = '^.+\s+([a-zA-Z0-9\._\-]+|[a-zA-Z0-9]{12})\s+(\b|[\w\.\-]+|Unknown)\s+(?=Tag|msstore|winget)\b';
        $regex = [Regex]::new($exp)
        $id = $nme = $ver = $null
        switch -regex ($Command) {
            'list' {
                $exp = '^([^\{]+)(\{[a-zA-Z0-9\-]+\})\s+([\w\.\-]+|Unknown)';
                $regex = [Regex]::new($exp)

                if ($regex.IsMatch($line)) {
                    $nme = $regex.Match($line).Groups[1].Value.Trim()
                    $id = $regex.Match($line).Groups[2].Value.Trim()
                    $ver = $regex.Match($line).Groups[3].Value.Trim()
                }
                else {
                    $exp = '^((?:[^\s]+\s)+)\s+([^\s]+)\s+([\w\.\-]+|Unknown)';
                    $regex = [Regex]::new($exp)

                    if ($regex.IsMatch($line)) {
                        $nme = $regex.Match($line).Groups[1].Value.Trim()
                        $id = $regex.Match($line).Groups[2].Value.Trim()
                        $ver = $regex.Match($line).Groups[3].Value.Trim()
                    }
                }

                if ($nme -ieq 'Name') {
                    $id = $nme = $ver = $null
                }
            }

            default {
                if ($regex.IsMatch($line)) {
                    $id = $regex.Match($line).Groups[1].Value.Trim()
                    $ver = $regex.Match($line).Groups[2].Value.Trim()
                    $index = $line.IndexOf($id)
                    $nme = $line.Substring(0, $index).Trim()
                }
            }
        }

        if ($id) {
            $inst = ''
            $interactive = ''
            if ($this.InteractiveParameter.IsPresent -and
                $this.InteractiveParameter.ToBool()) {
                $interactive = '-i'
            }
            switch -regex ($Command) {
                'search' {
                    if ($ver -ne 'Unknown') {
                        $inst = "install $id --version $ver $interactive # $nme"
                    }
                    else {
                        $inst = "install $id -s msstore # $nme"
                    }
                }
                'list' {
                    $inst = "uninstall $id # $nme"
                }
            }

            return [ResultItem]::new(
                $this.Executable, $id, $ver, $nme, $inst, $null, $this, $Line
            )
        }
        return $null
    }
}

class ScoopManager : PackageManager {
    [string]$Store = 'main'

    ScoopManager([string]$S) : base(
        'scoop', 'scoop', 'search', 'install',
        'upgrade', 'update', 'list', 'uninstall', 'info', $false
    ) {
        $this.Store = $s
    }

    [Object]InstallResult([ResultItem]$Item, [switch]$Global, [bool]$Verbose, [Object[]]$OtherParameters) {
        $selectedName = $Item.ID
        if ($Item.Version) { $selectedName = "$selectedName@$($Item.Version)" }
        $options = @()
        if ($this.Store) { $options += @('-bucket', $this.Store) }
        if ($OtherParameters) { $options += $OtherParameters }
        return $this.Invoke('install', $selectedName, '', $this.Store, $false, $false, $true,
            $false, $Global, $Verbose, $false, $options)
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $json = ConvertFrom-Json $Line
        $ver = $json.version
        $nme = $json.name
        $inst = $Command
        switch -regex ($Command) {
            'search' {

                [string]$bucket = ''

                if ($this.Store) {
                    $bucket = "-bucket $($this.Store)"
                }

                switch ($line.Source.Length -gt 0) {
            ($True) {
                        $bucket = "-bucket $($json.Source)"
                    }
                    default {
                    }
                }

                if ($ver) {
                    $inst = "$($this.Install) $($nme)@$($ver) $bucket".Trim()
                }
                else {
                    $inst = "$($this.Install) $nme $bucket".Trim()
                }
            }
            'list' {
                $inst = "$($this.Uninstall) $nme"
            }
        }
        return [ResultItem]::new(
            $this.Executable, $nme, $ver, $nme, $inst, $null, $this, $Line
        )
    }
}

class ChocoManager : PackageManager {

    ChocoManager() : base(
        'choco', 'choco', 'search', 'install',
        'upgrade', 'update', 'list', 'uninstall', 'info', $true
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        if ($Line.Trim().IndexOf('packages installed.') -gt -1) {
            return $null
        }

        $index = $line.IndexOf('[Approved]')
        if (($Command -imatch 'search' -and $index -gt -1) -or
            -not($Command -imatch 'search')) {
            if ($index -gt -1) {
                $line = $line.Substring(0, $line.IndexOf('[Approved]')).Trim()
            }

            $nme = ''
            $ver = ''

            if ($Command -imatch 'list') {
                $regex = [Regex]::new('^(?!Chocolatey|\d)([\w_\-\.]+)\s([\w_\-\.]+)\z')

                if ($regex.IsMatch($line)) {
                    $nme = $regex.Match($line).Groups[1].Value.Trim()
                    $ver = $regex.Match($line).Groups[2].Value.Trim()
                }
            }
            else {
                $lastIndex = $line.LastIndexOf(' ')
                $nme = $line.Substring(0, $lastIndex).Trim()
                $ver = $line.Substring($lastIndex).Trim()
            }
            $inst = $Command
            switch -regex ($Command) {
                'search' {
                    $inst = "install $nme --version $ver -y"
                }
                'list' {
                    $inst = "uninstall $nme"
                }
            }
            if ($nme.Trim().Length -gt 0) {
                return [ResultItem]::new(
                    "sudo $($this.Executable)", $nme, $ver, $nme, $inst, $null, $this, $Line
                )
            }
        }

        return $null
    }
}

class NpmManager : PackageManager {

    NpmManager() : base(
        'npm', 'npm', 'search', 'install',
        'upgrade', 'update', 'list', 'uninstall', 'view', $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        if ($Command -imatch 'search|find|list') {
            $params += '--json'
        }

        if ($Global) {
            $params += '-g'
        }

        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        [Object]$json = $null

        try {
            $json = ConvertFrom-Json $Line -ErrorAction SilentlyContinue
        }
        catch {
        }

        if ($json) {
            $nme = $json.name
            $ver = $json.version
            $inst = $Command
            $description = $json.description
            switch -regex ($Command) {
                'search' {
                    $inst = "install $nme@$ver"
                }
                'list' {
                    $inst = "uninstall $nme"
                }
            }

            if ($Global -and $inst) {
                $inst = "$inst -g"
            }

            return [ResultItem]::new(
                $this.Executable, $nme, $ver, $nme, $inst, $description, $this, $Line
            )
        }

        return $null
    }
}

class PipManager : PackageManager {

    PipManager() : base(
        'pip', 'pip', $null, 'install',
        $null, $null, 'list', 'uninstall', 'show', $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        # if ($Command -imatch 'search|find|list')
        # {
        #     $params += '--json'
        # }

        # if ($Global)
        # {
        #     $params += '-g'
        # }

        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $exp = '^(?:│ 📂 )([^\s]+)\s+│\s+([\w\.\-]+)\s+'
        $regex = [Regex]::new($exp)
        $id = $nme = $ver = $null
        switch -regex ($Command) {
            'list' {
                $exp = '^(?!Package|-----)([^\s]+)\s+([\w\.\-]+)'
                $regex = [Regex]::new($exp)

                if ($regex.IsMatch($line)) {
                    $nme = $regex.Match($line).Groups[1].Value.Trim()
                    $id = $regex.Match($line).Groups[1].Value.Trim()
                    $ver = $regex.Match($line).Groups[2].Value.Trim()
                }

                if ($nme -ieq 'Package') {
                    $id = $nme = $ver = $null
                }
            }

            default {
                if ($regex.IsMatch($line)) {
                    $id = $regex.Match($line).Groups[1].Value.Trim()
                    $ver = $regex.Match($line).Groups[2].Value.Trim()
                    $nme = $id
                }
            }
        }

        if ($id) {
            $inst = ''

            switch -regex ($Command) {
                'search' {
                    $inst = "install $id@$ver"
                }
                'list' {
                    $inst = "uninstall $id"
                }
            }

            return [ResultItem]::new(
                $this.Executable, $id, $ver, $nme, $inst, $null, $this, $Line
            )
        }
        return $null
    }
}

class PipSearchManager : PackageManager {

    PipSearchManager() : base(
        'pip_search', 'pip_search', $null, $null,
        $null, $null, $null, $null, $null, $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        # if ($Command -imatch 'search|find|list')
        # {
        #     $params += '--json'
        # }

        # if ($Global)
        # {
        #     $params += '-g'
        # }

        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $exp = '^(?:│ 📂 )([^\s]+)\s+│\s+([\w\.\-]+)\s+'
        $regex = [Regex]::new($exp)
        $id = $nme = $ver = $null
        switch -regex ($Command) {
            'list' {
                $exp = '^(?!Package|-----)([^\s]+)\s+([\w\.\-]+)'
                $regex = [Regex]::new($exp)

                if ($regex.IsMatch($line)) {
                    $nme = $regex.Match($line).Groups[1].Value.Trim()
                    $id = $regex.Match($line).Groups[1].Value.Trim()
                    $ver = $regex.Match($line).Groups[2].Value.Trim()
                }

                if ($nme -ieq 'Package') {
                    $id = $nme = $ver = $null
                }
            }

            default {
                if ($regex.IsMatch($line)) {
                    $id = $regex.Match($line).Groups[1].Value.Trim()
                    $ver = $regex.Match($line).Groups[2].Value.Trim()
                    $nme = $id
                }
            }
        }

        if ($id) {
            $inst = ''

            switch -regex ($Command) {
                'search' {
                    $inst = "install $id@$ver"
                }
                'list' {
                    $inst = "uninstall $id"
                }
            }

            return [ResultItem]::new(
                $this.Executable, $id, $ver, $nme, $inst, $null, $this, $Line
            )
        }
        return $null
    }
}

class NugetManager : PackageManager {

    NugetManager() : base(
        'nuget', 'nuget', 'search', 'install',
        'update', 'update', $null, 'uninstall', $null, $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        if ($Command -imatch 'details|info') {
            $params += '-Verbose'
        }

        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $expression = '^>\s([@\w\d\-\/\.]+)\s\|\s([^\s]+)\s'
        # ^>\s([@\w\d\-\/\.]+)\s\|\s([^\s]+)\s
        if ($line -imatch $expression) {
            $regex = [Regex]::new($expression)
            $id = $regex.Match($line).Groups[1].Value.Trim()
            $ver = $regex.Match($line).Groups[2].Value.Trim()
            $nme = $id
            $inst = $Command
            switch -regex ($Command) {
                'search' {
                    $inst = "install $id -Version $ver -NonInteractive"
                }
                'list' {
                    $inst = "uninstall $id -NonInteractive"
                }
            }
            return [ResultItem]::new(
                $this.Executable, $nme, $ver, $nme, $inst, $null, $this, $Line
            )
        }

        return $null
    }
}

class DotnetManager : PackageManager {

    DotnetManager() : base(
        'dotnet', 'dotnet', $null, 'add',
        'update', $null, $null, 'remove', $null, $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        $params = @($params[0], 'package') + $params.Skip(1)

        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $expression = '^>\s([@\w\d\-\/\.]+)\s\|\s([^\s]+)\s'
        # ^>\s([@\w\d\-\/\.]+)\s\|\s([^\s]+)\s
        if ($line -imatch $expression) {
            $regex = [Regex]::new($expression)
            $id = $regex.Match($line).Groups[1].Value.Trim()
            $ver = $regex.Match($line).Groups[2].Value.Trim()
            $nme = $id
            $inst = $Command
            switch -regex ($Command) {
                'search' {
                    $inst = "install $id -Version $ver -NonInteractive"
                }
                'list' {
                    $inst = "uninstall $id -NonInteractive"
                }
            }
            return [ResultItem]::new(
                $this.Executable, $nme, $ver, $nme, $inst, $null, $this, $Line
            )
        }

        return $null
    }
}

class DotnetToolManager : PackageManager {

    DotnetToolManager() : base(
        'dotnet', 'dotnet', 'search', 'install',
        $null, 'update', 'list', 'uninstall', $null, $false
    ) {
    }

    [Object[]]AddParameters([string]$Command, [Switch]$Global, [Object[]]$params) {
        $params = @('tool') + $params

        if ($Global -and -not ($Command -imatch 'search|find')) {
            $params += '-g'
        }

        return $params
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $expression = '^(?!Package|\-)([@\w\d\-\/\.]+)[\t\s]+([^\s]+)'

        if ($line -imatch $expression) {
            $regex = [Regex]::new($expression)
            $id = $regex.Match($line).Groups[1].Value.Trim()
            $ver = $regex.Match($line).Groups[2].Value.Trim()
            $nme = $id
            $inst = $Command
            switch -regex ($Command) {
                'search' {
                    $inst = "tool $($this.Install) $id"
                }
                'list' {
                    $inst = "tool $($this.Uninstall) $id"
                }
            }

            if ($Global -and $inst) {
                $inst = "$inst -g"
            }

            return [ResultItem]::new(
                $this.Executable, $nme, $ver, $nme, $inst, $null, $this, $Line
            )
        }

        return $null
    }
}

class PSGalleryManager : PackageManager {

    PSGalleryManager() : base(
        'PSGallery', 'pwsh', 'search', 'install',
        'update', 'update', 'list', 'uninstall', 'show', $false
    ) {
        $this.IsPresent = $true
    }

    [Object]Execute(
        [string]$Command,
        [Object[]]$params,
        [switch]$Install = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [switch]$Global = $false,
        [bool]$Verbose = $false,
        [bool]$Sudo = $false) {

        # Extract the module name from params, skipping command words
        $moduleName = ''
        foreach ($p in $params) {
            if ($p -and $p -notmatch '^(search|install|list|uninstall|show|update|upgrade)$') {
                $moduleName = $p
                break
            }
        }

        # Detect whether PSResourceGet (modern) or PowerShellGet (legacy) is available
        $usePSResourceGet = $null -ne (Get-Command 'Find-PSResource' -ErrorAction SilentlyContinue)

        $executeResults = @()

        Switch -regex ($Command) {
            '^search|find' {
                if ($moduleName) {
                    if ($usePSResourceGet) {
                        $executeResults = Find-PSResource -Name "*$moduleName*" -Type Module -ErrorAction SilentlyContinue |
                            ForEach-Object { "> $($_.Name) | $($_.Version) | $($_.Description)" }
                    }
                    else {
                        $executeResults = Find-Module -Name "*$moduleName*" -ErrorAction SilentlyContinue |
                            ForEach-Object { "> $($_.Name) | $($_.Version) | $($_.Description)" }
                    }
                }
            }
            '^install' {
                if ($moduleName) {
                    if ($usePSResourceGet) {
                        Install-PSResource -Name $moduleName -Scope CurrentUser -TrustRepository -ErrorAction Stop
                    }
                    else {
                        $licenseOptions = @{}
                        if ((Get-Command Install-Module).Parameters.ContainsKey('AcceptLicense')) {
                            $licenseOptions.AcceptLicense = $true
                        }
                        Install-Module -Name $moduleName -Scope CurrentUser -Force -AllowClobber @licenseOptions -ErrorAction Stop
                    }
                    $executeResults = @("> $moduleName | installed")
                }
            }
            '^update|upgrade' {
                if ($moduleName) {
                    if ($usePSResourceGet) {
                        Update-PSResource -Name $moduleName -Scope CurrentUser -TrustRepository -ErrorAction Stop
                    }
                    else {
                        Update-Module -Name $moduleName -ErrorAction Stop
                    }
                    $executeResults = @("> $moduleName | updated")
                }
            }
            '^uninstall|remove' {
                if ($moduleName) {
                    if ($usePSResourceGet) {
                        Uninstall-PSResource -Name $moduleName -ErrorAction Stop
                    }
                    else {
                        Uninstall-Module -Name $moduleName -Force -ErrorAction Stop
                    }
                    $executeResults = @("> $moduleName | uninstalled")
                }
            }
            '^show|details|info' {
                if ($moduleName) {
                    if ($usePSResourceGet) {
                        $executeResults = Find-PSResource -Name $moduleName -Type Module -ErrorAction SilentlyContinue |
                            ForEach-Object { "> $($_.Name) | $($_.Version) | $($_.Description)" }
                    }
                    else {
                        $executeResults = Find-Module -Name $moduleName -ErrorAction SilentlyContinue |
                            ForEach-Object { "> $($_.Name) | $($_.Version) | $($_.Description)" }
                    }
                }
            }
            '^list' {
                if ($usePSResourceGet) {
                    $listParams = @{ ErrorAction = 'SilentlyContinue' }
                    if ($moduleName) { $listParams['Name'] = "*$moduleName*" }
                    $executeResults = Get-InstalledPSResource @listParams |
                        ForEach-Object { "> $($_.Name) | $($_.Version) | $($_.Description)" }
                }
                else {
                    $listParams = @{ ErrorAction = 'SilentlyContinue' }
                    if ($moduleName) { $listParams['Name'] = "*$moduleName*" }
                    $executeResults = Get-InstalledModule @listParams |
                        ForEach-Object { "> $($_.Name) | $($_.Version) | $($_.Description)" }
                }
            }
        }

        if (-not $executeResults) {
            return $null
        }

        return $this.ParseResults($executeResults, $Command, $Install, $AllRepos, $Raw, $Describe, $Global, $Verbose)
    }

    [ResultItem]ParseResultItem([string]$Line, [string]$Command, [Switch]$Global) {
        $expression = '^>\s([@\w\d\-\/\.]+)\s\|\s([^\s]+)\s*(?:\|\s*(.*))?$'

        if ($line -imatch $expression) {
            $regex = [Regex]::new($expression)
            $match = $regex.Match($line)
            $id = $match.Groups[1].Value.Trim()
            $ver = $match.Groups[2].Value.Trim()
            $description = ''
            if ($match.Groups[3].Success) { $description = $match.Groups[3].Value.Trim() }
            $nme = $id
            $inst = $Command
            switch -regex ($Command) {
                'search' {
                    $inst = "Install-Module $id -RequiredVersion $ver -Scope CurrentUser"
                }
                'list' {
                    $inst = "Uninstall-Module $id"
                }
            }
            return [ResultItem]::new(
                'PSGallery', $nme, $ver, $nme, $inst, $description, $this, $Line
            )
        }

        return $null
    }
}

function GetFirstItem([TypeInfo]$OfType, [IEnumerable]$Enum) {
    foreach ($currentItem in $Enum) {
        if ($currentItem -is $OfType) {
            $item = $currentItem
            break
        }
    }

    return $item
}

function New-PackageManager {
    param(
        [string]$Code,
        [string]$Store = $null,
        [switch]$Interactive
    )

    switch -regex ($Code) {
        '^ap$' { return [AptManager]::new() }
        '^zy$' { return [ZypperManager]::new() }
        '^br$' { return [HomebrewManager]::new() }
        '^sn$' { return [SnapManager]::new() }
        '^pm$' { return [PacmanManager]::new() }
        '^yy$' { return [YayManager]::new() }
        '^ms$' { return [MiseManager]::new() }
        '^wg$' { return [WinGetManager]::new($Store, $Interactive) }
        '^scp$' { return [ScoopManager]::new($Store) }
        '^ch$' { return [ChocoManager]::new() }
        '^np$' { return [NpmManager]::new() }
        '^ng$' { return [NugetManager]::new() }
        '^dn$' { return [DotnetManager]::new() }
        '^dt$' { return [DotnetToolManager]::new() }
        '^pp$' { return [PipManager]::new() }
        '^pps$' { return [PipSearchManager]::new() }
        '^psg$' { return [PSGalleryManager]::new() }
        default { return $null }
    }
}

function Test-PackageManagerPresent {
    param(
        [string]$Code,
        [string]$Store = $null,
        [switch]$Interactive
    )

    $manager = New-PackageManager -Code $Code -Store $Store -Interactive:$Interactive
    return [bool]($manager -and $manager.IsPresent)
}

function Register-SnippetsRepoAlias {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Description,
        [string]$Store = $null,
        [switch]$Interactive
    )

    $existing = Get-Alias -Name $Name -ErrorAction SilentlyContinue
    if (-not (Test-PackageManagerPresent -Code $Name -Store $Store -Interactive:$Interactive)) {
        if ($existing -and $existing.Description.StartsWith('Snippets: [repos]')) {
            Remove-Alias -Name $Name -Scope Global -ErrorAction SilentlyContinue
        }

        Write-Verbose "Skipping [$Name]; package manager is not installed." -Verbose:$Verbose
        return
    }

    Set-Alias -Verbose:$Verbose -Scope Global -Description $Description -Name $Name -Value Invoke-Any -Force -PassThru
}

function Add-InstalledRepoResults {
    param(
        [System.Collections.Generic.List[Object]]$Target,
        $Results
    )

    if ($null -eq $Results) { return }

    if ($Results -is [ResultItem[]] -or $Results -is [Object[]]) {
        $Target.AddRange($Results)
        return
    }

    $Target.Add($Results)
}

function Invoke-Any {
    [CmdletBinding(PositionalBinding = $True)]
    param(
        [Parameter(Position = 0)][string]$Command = 'search',
        [Parameter(Position = 1)][string]$Name = $null,
        [string]$SubCommand = $null,
        [string]$Store = $null,
        [switch]$Install = $false,
        [switch]$Interactive = $false,
        [switch]$AllRepos = $false,
        [switch]$Raw = $false,
        [switch]$Describe = $false,
        [Switch]$Exact = $false,
        [Switch]$VerboseSwitch = $false,
        [Switch]$Global = $false,
        [Object[]]$OtherParameters = $null,
        [string]$managerCode = $null
    )

    if ($managerCode) {
        $alias = $managerCode
    }
    else {
        $alias = $MyInvocation.InvocationName
    }

    $manager = New-PackageManager -Code $alias -Store $Store -Interactive:$Interactive
    if (-not $manager) {
        throw "``$alias`` is not a known package manager."
    }

    if ($manager.IsPresent) {
        $results = $manager.Invoke(
            $Command
            , $Name
            , $SubCommand
            , $Store
            , $Install
            , $AllRepos
            , $Raw
            , $Describe
            , $Global
            , $VerboseSwitch
            , $Exact
            , $OtherParameters
        )

        $results
    }
    else {
        Write-Information "$($manager.Name) is not installed."
    }
}

Export-ModuleMember -Function Invoke-Any

Register-SnippetsRepoAlias -Name pp -Description 'Snippets: [repos] PIP'
Register-SnippetsRepoAlias -Name pps -Description 'Snippets: [repos] PIP-Search'
Register-SnippetsRepoAlias -Name np -Description 'Snippets: [repos] NPM'
Register-SnippetsRepoAlias -Name ng -Description 'Snippets: [repos] NuGet'
Register-SnippetsRepoAlias -Name dn -Description 'Snippets: [repos] Dotnet'
Register-SnippetsRepoAlias -Name dt -Description 'Snippets: [repos] Dotnet Tool'
Register-SnippetsRepoAlias -Name psg -Description 'Snippets: [repos] PSGallery'
Register-SnippetsRepoAlias -Name ms -Description 'Snippets: [repos] mise'

if ($env:IsWindows -eq 'false') {
    if ($IsLinux) {
        Write-Verbose "Using Linux Repos" -Verbose:$Verbose
    }
    if ($IsMacOs) {
        Write-Verbose "Using MacOS Repos" -Verbose:$Verbose
    }
    try {
        function Invoke-AllLinux {
            [CmdletBinding(PositionalBinding = $true)]
            param(
                [Parameter(Position = 0)][string]$Command = 'search',
                [Parameter(Position = 1)][string]$Name = $null,
                [string]$SubCommand = $null,
                [string]$Store = 'winget',
                [switch]$Install = $false,
                [switch]$Interactive = $false,
                [switch]$Raw = $false,
                [switch]$Describe = $false,
                [Switch]$Exact = $false,
                [Switch]$Global = $false
            )

            if ($Name -eq '' -and -not($Command -imatch '^(list|upgrade|update)$')) {
                $Name = $Command
                $Command = 'search'
            }

            if ($Install) {
                $Raw = $Install
            }

            $results = [List[Object]]::new()
            $managerCodes = @('br', 'ms', 'psg')
            if ($IsLinux) {
                $managerCodes = @('ap', 'zy', 'sn', 'pm', 'yy') + $managerCodes
            }

            foreach ($code in $managerCodes) {
                if (-not (Test-PackageManagerPresent -Code $code)) { continue }

                $managerResults = Invoke-Any $Command $Name -Subcommand $SubCommand -AllRepos -Raw:$Raw -Describe:$Describe -Exact:$Exact -Install:$Install -Global:$Global -managerCode $code
                Add-InstalledRepoResults -Target $results -Results $managerResults
            }

            if ($Command -imatch 'search|list' -and -not $Raw) {
                if ($VerboseSwitch) {
                    $results | Sort-Object -Property Repo, ID | Format-Table -Property Repo, Command, Line -GroupBy Repo -AutoSize
                }
                else {
                    $results | Sort-Object -Property ID | Format-Table -Property Repo, Command -AutoSize
                }
            }
            else {
                $results
            }

            if ($results -is [ResultItem]) {
                [List[ResultItem]]$list = [List[ResultItem]]::new()
                $list.Add($results)
                $results = $list
            }

            $type = [ResultItem]
            $firstItem = GetFirstItem -OfType $type -Enum $results

            if ($Install -and $firstItem) {
                $firstItem.PackageManager.InstallResult($firstItem, $Global, [bool]$VerboseSwitch, @())
            }
        }

        Export-ModuleMember -Function Invoke-AllLinux

        if ($IsLinux) {
            Register-SnippetsRepoAlias -Name ap -Description 'Snippets: [repos] apt'
            Register-SnippetsRepoAlias -Name zy -Description 'Snippets: [repos] zypper'
            Register-SnippetsRepoAlias -Name sn -Description 'Snippets: [repos] snap'
            Register-SnippetsRepoAlias -Name pm -Description 'Snippets: [repos] pacman'
            Register-SnippetsRepoAlias -Name yy -Description 'Snippets: [repos] yay'
        }
        Register-SnippetsRepoAlias -Name br -Description 'Snippets: [repos] homebrew'
        Set-Alias -Verbose:$Verbose -Scope Global -Description 'Snippets: [repos] All Repos' -Name repos -Value Invoke-AllLinux -Force -PassThru

        return 'Repos aliases configured.'
    }
    catch {
        Write-Host $Error
    }
    finally {
        Write-Verbose '[repos.ps1] Leaving...' -Verbose:$Verbose
        $Verbose = $VerboseSwitch
    }
}
else {
    Write-Verbose 'Using Windows Repos' -Verbose:$Verbose

    try {
        function Invoke-All {
            [CmdletBinding(PositionalBinding = $true)]
            param(
                [Parameter(Position = 0)][string]$Command = 'search',
                [Parameter(Position = 1)][string]$Name = $null,
                [string]$SubCommand = $null,
                [ValidateSet('winget', 'scoop', 'choco')][string]$Source,
                [string]$Store = 'winget',
                [switch]$Install = $false,
                [switch]$Interactive = $false,
                [switch]$Raw = $false,
                [switch]$Describe = $false,
                [Switch]$Exact = $false,
                [Switch]$Global = $false
            )

            if ($Command -eq 'updates') {
                if (-not $Source -or -not $Name) { throw 'Use repos updates -Source winget|scoop|choco -Name <package-id>.' }
                Import-Module (Join-Path $PSScriptRoot 'SnippetsPrograms.psm1') -ErrorAction Stop -Verbose:$false
                return SnippetsPrograms\Get-SnippetsRepositoryUpdates -Source $Source -Name $Name
            }
            if ($Name -eq '' -and -not($Command -imatch '^(list|upgrade|update)$')) {
                $Name = $Command
                $Command = 'search'
            }

            $results = [List[Object]]::new()
            foreach ($code in @('wg', 'scp', 'ch', 'ms', 'psg')) {
                if (-not (Test-PackageManagerPresent -Code $code -Store $Store -Interactive:$Interactive)) { continue }

                $managerResults = Invoke-Any $Command $Name -Subcommand $SubCommand -Store $Store -Interactive:$Interactive -AllRepos -Raw:$Raw -Describe:$Describe -Exact:$Exact -Install:$Install -Global:$Global -managerCode $code
                Add-InstalledRepoResults -Target $results -Results $managerResults
            }

            if ($Command -imatch 'search|list' -and -not $Raw) {
                if ($VerboseSwitch) {
                    $results | Sort-Object -Property Repo, ID | Format-Table -Property Repo, Command, Line -GroupBy Repo -AutoSize
                }
                else {
                    $results | Sort-Object -Property ID | Format-Table -Property Repo, Command -AutoSize
                }
            }
            else {
                $results
            }

            if ($results -is [ResultItem]) {
                [List[ResultItem]]$list = [List[ResultItem]]::new()
                $list.Add($results)
                $results = $list
            }

            $type = [ResultItem]
            $firstItem = GetFirstItem -OfType $type -Enum $results

            if ($Install -and $firstItem) {
                $firstItem.PackageManager.InstallResult($firstItem, $Global, [bool]$VerboseSwitch, @())
            }
        }

        Export-ModuleMember -Function Invoke-All

        Register-SnippetsRepoAlias -Name wg -Description 'Snippets: [repos] WinGet'
        Register-SnippetsRepoAlias -Name scp -Description 'Snippets: [repos] Scoop'
        Register-SnippetsRepoAlias -Name ch -Description 'Snippets: [repos] Chocolatey'
        Set-Alias -Verbose:$Verbose -Scope Global -Description 'Snippets: [repos] All Repos' -Name repos -Value Invoke-All -Force -PassThru

        return 'Repos aliases configured.'
    }
    catch {
        Write-Host $Error
    }
    finally {
        Write-Verbose '[repos.ps1] Leaving...' -Verbose:$Verbose
        $Verbose = $VerboseSwitch
    }
}
