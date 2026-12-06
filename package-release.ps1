[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$RuntimeIdentifier = 'win-x64',
    [string]$OutputDir,
    [switch]$SkipTests,
    [switch]$RunSelfTest
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
if (-not $version) { throw 'VERSION file is empty.' }

if (-not $OutputDir) {
    $OutputDir = Join-Path $root 'dist\release'
}
$stageDir = Join-Path $root 'dist\installer-stage'

if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
if (Test-Path -LiteralPath $OutputDir) { Remove-Item -LiteralPath $OutputDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

Write-Output "=== [1/5] Building Codex Token Glass v$version ($RuntimeIdentifier) ==="
$project = Join-Path $root 'src\CodexStatusbar\CodexStatusbar.csproj'
dotnet publish $project -c $Configuration -r $RuntimeIdentifier --self-contained true -o $stageDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

$exePath = Join-Path $stageDir 'CodexStatusbar.exe'
if (-not (Test-Path -LiteralPath $exePath)) { throw "Missing published executable: $exePath" }

if (-not $SkipTests) {
    Write-Output '=== [2/5] Running SpeedMetrics and visible-routing tests ==='
    dotnet run --project (Join-Path $root 'tests\SpeedMetrics.Tests\SpeedMetrics.Tests.csproj') -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'SpeedMetrics.Tests failed.' }

    $python = Get-Command python -ErrorAction SilentlyContinue
    if ($python) {
        & $python.Source (Join-Path $root 'tests\test_visible_routing.py') $exePath
        if ($LASTEXITCODE -ne 0) { throw 'test_visible_routing.py failed.' }
    } else {
        Write-Warning 'python not found; skipped test_visible_routing.py.'
    }

    if ($RunSelfTest) {
        $log = Join-Path $OutputDir 'self-test.txt'
        $err = Join-Path $OutputDir 'self-test.err.txt'
        $test = Start-Process -FilePath $exePath -ArgumentList @('--self-test', ('"' + (Join-Path $root 'fixtures') + '"')) -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
        Get-Content -LiteralPath $log -Tail 5
        if ($test.ExitCode -ne 0) { throw 'Built-in --self-test failed.' }
    }
} else {
    Write-Output '=== [2/5] Skipped tests (-SkipTests) ==='
}

Write-Output '=== [3/5] Staging release files and portable ZIP ==='
Copy-Item -LiteralPath (Join-Path $root 'fixtures') -Destination (Join-Path $stageDir 'fixtures') -Recurse
foreach ($file in @('LICENSE', 'LICENSE-codex-token-overlay', 'THIRD-PARTY-NOTICES.md', 'start-monitor.bat')) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $stageDir
}
foreach ($installerFile in @('setup-helper.ps1', '一键安装.cmd', '一键卸载.cmd')) {
    Copy-Item -LiteralPath (Join-Path $root "installer\$installerFile") -Destination $stageDir
}

$zipPath = Join-Path $OutputDir 'CodexTokenGlass-win-x64.zip'
Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force

Write-Output '=== [4/5] Compiling Inno Setup one-click installer ==='
$isccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
$iscc = $isccCandidates | Select-Object -First 1
if (-not $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) not found. Install JRSoftware.InnoSetup to build CodexTokenGlass-Setup-x64.exe.'
}

$issPath = Join-Path $root 'installer\CodexTokenGlass.iss'
& $iscc "/DMyAppVersion=$version" "/DStageDir=$stageDir" "/DOutputDir=$OutputDir" $issPath
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

$setupPath = Join-Path $OutputDir 'CodexTokenGlass-Setup-x64.exe'
if (-not (Test-Path -LiteralPath $setupPath)) { throw "Missing installer output: $setupPath" }

Write-Output '=== [5/5] Writing SHA256SUMS.txt ==='
$sumLines = foreach ($artifact in @($setupPath, $zipPath)) {
    $hash = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $artifact)"
}
$sumsPath = Join-Path $OutputDir 'SHA256SUMS.txt'
[IO.File]::WriteAllText($sumsPath, (($sumLines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))

Write-Output ''
Write-Output 'Release artifacts ready:'
Get-ChildItem -LiteralPath $OutputDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
Get-Content -LiteralPath $sumsPath
