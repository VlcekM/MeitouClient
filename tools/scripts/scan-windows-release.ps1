# Scan the final Windows downloads and their unpacked contents before upload. Run on a disposable Windows runner.
param(
    [Parameter(Mandatory)][string] $Directory,
    [Parameter(Mandatory)][string[]] $Required
)

$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $Directory).FullName
foreach ($pattern in $Required) {
    $matchesFound = @(Get-ChildItem -LiteralPath $root -File -Filter $pattern)
    if ($matchesFound.Count -ne 1 -or !$matchesFound[0].Length) { throw "Expected one nonempty $pattern in $root" }
}

# GitHub's Windows image excludes its build drives. A custom scan with -DisableRemediation ignores exclusions,
# scans archives and leaves detections unremediated, so a detection cannot return success after cleaning the file.
function Invoke-DefenderScan([string] $Path) {
    & $scanner -Scan -ScanType 3 -File $Path -DisableRemediation
    if ($LASTEXITCODE -ne 0) { throw "Defender detected a threat or could not scan $Path (exit $LASTEXITCODE)" }
}

# Windows Installer can be busy on a hosted runner (0x80070652). Only retry the update, never a scan.
function Update-DefenderSignatures {
    foreach ($delay in 0, 15, 30, 60) {
        if ($delay) { Start-Sleep -Seconds $delay }

        & $scanner -SignatureUpdate -MMPC
        if ($LASTEXITCODE -eq 0) { return }
    }

    throw "Defender signature update failed (exit $LASTEXITCODE)"
}

$scanner = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
if ($env:GITHUB_ACTIONS -eq 'true') { Update-DefenderSignatures }

$status = Get-MpComputerStatus
if (!$status.AMServiceEnabled -or !$status.AntivirusSignatureVersion -or $status.DefenderSignaturesOutOfDate) {
    throw 'Defender service or current signatures unavailable'
}
Write-Host "Defender engine $($status.AMEngineVersion), signatures $($status.AntivirusSignatureVersion)"

Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($file in Get-ChildItem -LiteralPath $root -File -Force) {
    Invoke-DefenderScan $file.FullName
    if ($file.Extension -notin '.zip', '.nupkg') { continue }

    # Use a separate directory per package outside the upload tree. The runner clears its temp directory after the job.
    $unpacked = Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString())
    [IO.Compression.ZipFile]::ExtractToDirectory($file.FullName, $unpacked)
    if (!(Get-ChildItem -LiteralPath $unpacked -File -Recurse -Force | Select-Object -First 1)) { throw "Empty package $($file.Name)" }
    Invoke-DefenderScan $unpacked
}
