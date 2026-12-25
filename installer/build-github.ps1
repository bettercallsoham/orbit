param([string]$Version)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
[xml]$project = Get-Content (Join-Path $root "Orbit.csproj")
if (-not $Version) { $Version = [string]$project.Project.PropertyGroup[0].Version }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Use a three-part release version, such as 1.2.0." }

$publish = Join-Path $root "artifacts\github-publish"
$release = Join-Path $root "artifacts\release-v$Version"
$vpk = Join-Path $root "artifacts\tools\vpk.exe"
$notes = Join-Path $root ("docs\RELEASE_{0}.md" -f $Version)
if (-not (Test-Path $vpk)) {
    $command = Get-Command vpk -ErrorAction SilentlyContinue
    if (-not $command) { throw "Velopack CLI vpk 1.2.161 is required. Install it with: dotnet tool install vpk --version 1.2.161 --tool-path .\artifacts\tools" }
    $vpk = $command.Source
}

foreach ($directory in @($publish, $release)) {
    if (-not (Test-Path $directory)) { continue }
    $absolute = [IO.Path]::GetFullPath($directory)
    $allowed = [IO.Path]::GetFullPath((Join-Path $root "artifacts")) + [IO.Path]::DirectorySeparatorChar
    if (-not $absolute.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) { throw "Unsafe publish path: $absolute" }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
New-Item -Path $publish -ItemType Directory -Force | Out-Null
New-Item -Path $release -ItemType Directory -Force | Out-Null

Push-Location $root
try {
    & dotnet publish .\Orbit.csproj -c Release -r win-x64 --self-contained true -p:DistributionChannel=GitHub -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version -o $publish
    if ($LASTEXITCODE -ne 0) { throw "GitHub publish failed." }
    Get-ChildItem -Path $publish -Recurse -Filter *.pdb | Remove-Item -Force
    if (-not (Test-Path (Join-Path $publish "Orbit.exe")) -or -not (Test-Path (Join-Path $publish "Orbit.runtimeconfig.json"))) {
        throw "GitHub publish is missing required application files."
    }
    $packArgs = @("pack", "--packId", "Orbit", "--packVersion", $Version, "--packDir", $publish,
        "--mainExe", "Orbit.exe", "--packTitle", "Orbit", "--icon", ".\resources\Brand\orbit.ico",
        "--runtime", "win-x64", "--outputDir", $release)
    if (Test-Path $notes) { $packArgs += @("--releaseNotes", $notes) }
    & $vpk @packArgs
    if ($LASTEXITCODE -ne 0) { throw "Velopack packaging failed." }
} finally { Pop-Location }

$setup = Join-Path $release "Orbit-Setup.exe"
$packedSetup = Join-Path $release "Orbit-win-Setup.exe"
if (Test-Path $packedSetup) { Move-Item -LiteralPath $packedSetup -Destination $setup -Force }
if (-not (Test-Path $setup)) { throw "Expected installer was not produced: $setup" }
if (Test-Path $notes) { Copy-Item -LiteralPath $notes -Destination (Join-Path $release "CHANGELOG.md") -Force }
Write-Output "Created $setup and Velopack update assets in $release"
