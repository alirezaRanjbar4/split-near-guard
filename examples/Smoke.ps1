param([string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $PackageDirectory) { $PackageDirectory = Join-Path $root 'artifacts' }
$feed = (Resolve-Path -LiteralPath $PackageDirectory).Path
$run = Join-Path $root ('artifacts/smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -Force | Out-Null
$config = Join-Path $run 'NuGet.Config'
$escaped = [Security.SecurityElement]::Escape($feed)
[IO.File]::WriteAllText($config, ('<configuration><packageSources><clear/><add key="local" value="' + $escaped + '"/></packageSources></configuration>'))
$oldCache = $env:NUGET_PACKAGES
try {
    $env:NUGET_PACKAGES = Join-Path $run 'packages'
    $toolDir = Join-Path $run 'tool'
    dotnet tool install SplitNearGuard.Tool --version 0.2.1 --tool-path $toolDir --configfile $config --no-cache
    if ($LASTEXITCODE -ne 0) { throw 'Installation failed.' }
    $tool = Join-Path $toolDir 'split-near-guard'
    $reportedVersion = & $tool --version
    if ($LASTEXITCODE -ne 0 -or $reportedVersion.Trim() -ne '0.2.1') { throw 'Installed version mismatch.' }
    $train = Join-Path $PSScriptRoot 'train.jsonl'
    $validation = Join-Path $PSScriptRoot 'validation.jsonl'
    $before = (Get-FileHash $train -Algorithm SHA256).Hash
    $report = & $tool $train $validation --threshold 0.5 | ConvertFrom-Json
    if ($LASTEXITCODE -ne 1 -or $report.matchingPairs -ne 1 -or $report.matches[0].jaccard -ne 0.5) { throw 'Expected matching example failed.' }
    $clear = & $tool $train $validation --threshold 0.9 | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $clear.matchingPairs -ne 0) { throw 'Expected non-matching example failed.' }
    $invalid = & $tool $train $validation --threshold 2 2> (Join-Path $run 'error.txt')
    if ($LASTEXITCODE -ne 2 -or $invalid) { throw 'Invalid argument contract failed.' }
    if ((Get-FileHash $train -Algorithm SHA256).Hash -ne $before) { throw 'Input changed.' }
    Write-Output ('Installed smoke passed: ' + $run)
    $global:LASTEXITCODE = 0
} finally { $env:NUGET_PACKAGES = $oldCache }
