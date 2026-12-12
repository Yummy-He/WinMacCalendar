param(
    [Parameter(Mandatory = $true)]
    [string]$OutDir,

    [ValidateSet('true', 'false')]
    [string]$SelfContained = 'true',

    [string]$Version = '',

    [string]$Dotnet = 'dotnet',

    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$csproj = Join-Path $repoRoot 'WinMacCalendar.csproj'
$launcherSrc = Join-Path $repoRoot 'Launcher\Launcher.cs'
$iconPath = Join-Path $repoRoot 'Resources\Calendar.ico'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$projXml = Get-Content $csproj
    $Version = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = '1.0.0' }
}
$coreVer = ($Version -split '-')[0]
$parts = $coreVer -split '\.'
$asmVersion = if ($parts.Count -ge 4) { ($parts[0..3] -join '.') } else { "$coreVer.0" }

if (-not [System.IO.Path]::IsPathRooted($OutDir)) {
    $OutDir = Join-Path $repoRoot $OutDir
}
$appDir = Join-Path $OutDir 'app'

if (Test-Path $OutDir) {
    Remove-Item $OutDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

# 1. Publish main WPF application into <OutDir>\app\ (zero single-file decompression overhead).
$pubArgs = @(
    'publish', $csproj,
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', $SelfContained,
    "-p:Version=$Version",
    "-p:AssemblyVersion=$asmVersion",
    "-p:FileVersion=$asmVersion",
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    '-o', $appDir
)
if ($NoRestore) { $pubArgs += '--no-restore' }

& $Dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# 2. Build ultra-lightweight (~15 KB) WinExe launcher directly into <OutDir>\WinMacCalendar.exe.
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "Built-in C# compiler not found at $csc"
}

$verFile = Join-Path $OutDir '_launcher_ver.cs'
$launcherExe = Join-Path $OutDir 'WinMacCalendar.exe'
@"
using System.Reflection;
[assembly: AssemblyVersion("$asmVersion")]
[assembly: AssemblyFileVersion("$asmVersion")]
[assembly: AssemblyInformationalVersion("$Version")]
"@ | Set-Content -Path $verFile -Encoding UTF8

try {
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ "/win32icon:$iconPath" "/out:$launcherExe" $launcherSrc $verFile
    if ($LASTEXITCODE -ne 0) { throw "Launcher compilation failed with exit code $LASTEXITCODE" }
}
finally {
    if (Test-Path $verFile) { Remove-Item $verFile -Force }
}

# 3. Verify exact 2-entry shallow root layout and complete Fonts payload.
$rootEntries = (Get-ChildItem $OutDir | Select-Object -ExpandProperty Name | Sort-Object) -join ','
if ($rootEntries -ne 'app,WinMacCalendar.exe') {
    throw "Unexpected publish root layout: $rootEntries (expected: app,WinMacCalendar.exe)"
}
if (-not (Test-Path (Join-Path $appDir 'WinMacCalendar.exe'))) {
    throw "Missing app\WinMacCalendar.exe"
}
$fontCount = (Get-ChildItem (Join-Path $appDir 'Fonts') -File -ErrorAction SilentlyContinue).Count
$expectedFontCount = (Get-ChildItem (Join-Path $repoRoot 'Resources\Fonts') -File).Count
if ($fontCount -ne $expectedFontCount) {
    throw "Expected $expectedFontCount font files in app\Fonts, found $fontCount"
}

$launcherKb = [math]::Round((Get-Item $launcherExe).Length / 1KB, 1)
Write-Host "Packaged cleanly -> $OutDir (Root: [$rootEntries] | Launcher: ${launcherKb} KB | app/Fonts: $fontCount files)"
