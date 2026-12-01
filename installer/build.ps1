param(
    [string]$Version = "0.1.0",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$projectPath = Join-Path $root "app\Evidence.Avalonia\Evidence.csproj"
$isccCommand = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
$isccPath = if ($isccCommand) { $isccCommand.Source }
if (-not $isccPath) {
    $standardIsccPath = Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"
    if (Test-Path $standardIsccPath) {
        $isccPath = $standardIsccPath
    }
}
if (-not $isccPath) {
    throw "Inno Setup 6 was not found. Install it and make sure ISCC.exe is on PATH."
}
if (-not (Test-Path $projectPath)) {
    throw "Avalonia project not found: $projectPath"
}

$distDir = Join-Path $root "dist"
$payloadDir = Join-Path $distDir "payload"
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
if (Test-Path $payloadDir) {
    Remove-Item -Recurse -Force $payloadDir
}
New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null

& dotnet publish $projectPath --configuration $Configuration --runtime win-x64 --self-contained true `
    -p:PublishSingleFile=false --output $payloadDir
if ($LASTEXITCODE -ne 0) { throw "Avalonia application publish failed." }

$appExe = Join-Path $payloadDir "evidence.exe"
if (-not (Test-Path $appExe)) {
    throw "Application payload is missing: $appExe"
}



$libVlcDirectory = Join-Path $payloadDir "libvlc"
if (-not (Test-Path $libVlcDirectory)) {
    throw "The embedded media engine (libvlc) was not published: $libVlcDirectory"
}

foreach ($unusedArchitecture in @("win-x86", "win-arm64")) {
    $unusedPath = Join-Path $libVlcDirectory $unusedArchitecture
    if (Test-Path $unusedPath) {
        Remove-Item -LiteralPath $unusedPath -Recurse -Force
    }
}

$setupProjectPath = Join-Path $PSScriptRoot "Evidence.Setup\Evidence.Setup.csproj"
if (-not (Test-Path $setupProjectPath)) {
    throw "Avalonia installer project not found: $setupProjectPath"
}

$stagingDir = Join-Path ([System.IO.Path]::GetTempPath()) "evidence-setup-$([guid]::NewGuid().ToString('N'))"
$coreDir = Join-Path $stagingDir "core"
$shellDir = Join-Path $stagingDir "shell"
New-Item -ItemType Directory -Force -Path $coreDir | Out-Null
try {
    & $isccPath "/DAppVersion=$Version" "/O$coreDir" (Join-Path $PSScriptRoot "evidence.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }

    $coreInstallerPath = Join-Path $coreDir "evidence-install-core-$Version-windows-x64.exe"
    if (-not (Test-Path $coreInstallerPath)) {
        throw "Inno Setup package was not created: $coreInstallerPath"
    }

    & dotnet publish $setupProjectPath --configuration $Configuration --runtime win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        "-p:CoreInstallerPath=$coreInstallerPath" --output $shellDir
    if ($LASTEXITCODE -ne 0) { throw "Avalonia installer publish failed." }

    $shellExe = Join-Path $shellDir "evidence-setup.exe"
    if (-not (Test-Path $shellExe)) {
        throw "Avalonia installer executable was not created: $shellExe"
    }

    $installerPath = Join-Path $distDir "evidence-setup-$Version-windows-x64.exe"
    Copy-Item $shellExe $installerPath -Force
}
finally {
    if (Test-Path $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force
    }
}

Write-Host ('Avalonia installer created: {0}' -f $installerPath)
