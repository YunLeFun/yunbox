param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidateSet('x64', 'ARM64')]
    [string]$Platform = 'x64',
    [switch]$Run
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$iconScript = Join-Path $PSScriptRoot 'generate_windows_icon.ps1'
$projPath = Join-Path $repoRoot 'apps\windows\src\YunBox.Desktop\YunBox.Desktop.csproj'
$cliDist = Join-Path $repoRoot 'packages\cli\dist'
$rid = if ($Platform -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
$stageDir = Join-Path $repoRoot "apps\windows\publish\$Configuration-$rid"

function Assert-NativeSuccess {
    param([string]$Step)
    if ($LASTEXITCODE -ne 0) {
        throw "$Step failed with exit code $LASTEXITCODE"
    }
}

Write-Host "==> Generating brand icon..." -ForegroundColor Cyan
pwsh -NoProfile -ExecutionPolicy Bypass -File $iconScript
Assert-NativeSuccess "Icon generation"

Write-Host "==> Building CLI packages..." -ForegroundColor Cyan
Push-Location $repoRoot
try {
    pnpm -r --filter '!@yunbox/docs' run build
    Assert-NativeSuccess "CLI build"
}
finally {
    Pop-Location
}

Write-Host "==> Publishing YunBox.Desktop ($Configuration, $Platform)..." -ForegroundColor Cyan
if (Test-Path $stageDir) {
    Remove-Item $stageDir -Recurse -Force
}
dotnet publish $projPath `
    -c $Configuration `
    -p:Platform=$Platform `
    -r $rid `
    --self-contained false `
    -o $stageDir `
    --nologo
Assert-NativeSuccess "dotnet publish"

Write-Host "==> Bundling CLI dist into stage..." -ForegroundColor Cyan
$stageCli = Join-Path $stageDir 'cli'
New-Item -ItemType Directory -Path $stageCli -Force | Out-Null
Copy-Item (Join-Path $cliDist '*') $stageCli -Recurse -Force

$nodeExe = (Get-Command node.exe -ErrorAction SilentlyContinue)?.Source
if ($nodeExe) {
    $runtime = @{ node = $nodeExe } | ConvertTo-Json
    Set-Content -Path (Join-Path $stageDir 'runtime.json') -Value $runtime -Encoding UTF8
}

$exePath = Join-Path $stageDir 'YunBox.Desktop.exe'
if (-not (Test-Path $exePath)) {
    throw "Expected executable not found: $exePath"
}

Write-Host "==> Ready: $exePath" -ForegroundColor Green
if ($Run) {
    Start-Process -FilePath $exePath
}
