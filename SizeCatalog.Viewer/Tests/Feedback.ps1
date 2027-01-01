param([switch]$Mock)
$ErrorActionPreference = 'Stop'
function Test-ScanFeedback($State) {
    return ($State.Status -match '12 files' -and $State.Status -match '3 folders' -and
        $State.Status -match '2 issues' -and $State.Status -match '512' -and
        $State.Path -eq 'Documents' -and $State.Stopping -like 'Cancelling*' -and
        $State.Enabled -eq $false -and $State.Late -eq $State.Stopping -and $State.Ready)
}
if ($Mock) {
    $sample = @{Status='Scanning 12 files 3 folders 512 B 2 issues'; Path='Documents'
        Stopping='Cancelling...'; Enabled=$false; Late='Cancelling...'; Ready=$true}
    if (!(Test-ScanFeedback $sample)) { throw 'Valid feedback rejected' }
    foreach ($key in $sample.Keys) {
        $bad = $sample.Clone()
        $bad[$key] = $null
        if (Test-ScanFeedback $bad) { throw "Missing $key accepted" }
    }
    'PASS feedback fixture and six omissions'
} else {
    $state = [Console]::In.ReadToEnd() | ConvertFrom-Json
    if (!(Test-ScanFeedback $state)) { throw 'Incomplete feedback' }
    'PASS actual scan and cancellation feedback'
}
