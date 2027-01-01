$ErrorActionPreference = 'Stop'
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$project = Join-Path $PSScriptRoot 'Cmdlet/SizeCatalog.PowerShell.csproj'
$base = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Snippets/SizeCatalog'
$moduleVersion = (Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'SizeCatalog.psd1')).ModuleVersion
$cache = Join-Path $base "$moduleVersion/$rid/module"
$binary = Join-Path $cache 'SizeCatalog.PowerShell.dll'
$required = @('SizeCatalog.PowerShell.dll','Snippets.SizeCatalog.dll','GPS.SimpleThreading.dll',
    'Microsoft.Data.Sqlite.dll','SQLitePCLRaw.batteries_v2.dll','SQLitePCLRaw.provider.e_sqlite3.dll',
    'SQLitePCLRaw.core.dll', $(if ($IsWindows) {'e_sqlite3.dll'} elseif ($IsMacOS) {'libe_sqlite3.dylib'} else {'libe_sqlite3.so'}))
if ($required.Where({ !(Test-Path -LiteralPath (Join-Path $cache $_)) }, 'First')) {
    $log = & dotnet publish $project -c Release -r $rid -o $cache --nologo -p:SizeCatalogUseNuGet=true "-p:RestorePackagesPath=$base/packages" "--artifacts-path" "$base/build" 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($log -join [Environment]::NewLine) }
}
Import-Module -Name $binary -Scope Local
Export-ModuleMember -Cmdlet New-SizeCatalog
