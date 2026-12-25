$ErrorActionPreference = "Stop"
$expectedName = "SohamKulkarni.OrbitEverythingonemoveaway"
$expectedPublisher = "CN=AF9FE92F-BC0C-494C-97CE-FE848D55B57E"
$expectedDisplayName = "Soham Kulkarni"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$artifacts = Join-Path $root "artifacts"
$publish = Join-Path $artifacts "store-publish"
$stage = Join-Path $artifacts "store-stage"
$output = Join-Path $artifacts "store"

function Clear-ArtifactsDirectory([string]$path) {
    $absolute = [IO.Path]::GetFullPath($path)
    $prefix = [IO.Path]::GetFullPath($artifacts) + [IO.Path]::DirectorySeparatorChar
    if (-not $absolute.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove a directory outside artifacts: $absolute"
    }
    if (Test-Path -LiteralPath $absolute) { Remove-Item -LiteralPath $absolute -Recurse -Force }
    New-Item -Path $absolute -ItemType Directory -Force | Out-Null
}

Clear-ArtifactsDirectory $publish
Clear-ArtifactsDirectory $stage
New-Item -Path $output -ItemType Directory -Force | Out-Null

[xml]$project = Get-Content (Join-Path $root "Orbit.csproj")
$version = [string]$project.Project.PropertyGroup[0].Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Orbit.csproj Version must have three numeric parts for MSIX packaging." }
$packageVersion = "$version.0"

Push-Location $root
try {
    & dotnet publish .\Orbit.csproj -c Release -r win-x64 --self-contained true -p:DistributionChannel=Store -p:PublishSingleFile=false -p:NuGetAudit=false -p:Version=$version -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Store publish failed." }
} finally { Pop-Location }

if (Test-Path (Join-Path $publish "Velopack.dll")) { throw "The Store build must not contain Velopack." }
Copy-Item -Path (Join-Path $publish "*") -Destination $stage -Recurse -Force
Get-ChildItem -Path $stage -Recurse -Filter *.pdb | Remove-Item -Force

$assets = Join-Path $stage "Assets"
New-Item -Path $assets -ItemType Directory -Force | Out-Null
Add-Type -AssemblyName PresentationCore
$source = Join-Path $root "resources\Brand\orbit.png"
foreach ($item in @(
    @{ Name = "StoreLogo.png"; Size = 50 },
    @{ Name = "Square44x44Logo.png"; Size = 44 },
    @{ Name = "Square150x150Logo.png"; Size = 150 }
)) {
    $bitmap = [System.Windows.Media.Imaging.BitmapImage]::new()
    $bitmap.BeginInit()
    $bitmap.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
    $bitmap.UriSource = [Uri]$source
    $bitmap.DecodePixelWidth = $item.Size
    $bitmap.EndInit()
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $file = [IO.File]::Create((Join-Path $assets $item.Name))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}

$manifest = Get-Content (Join-Path $PSScriptRoot "AppxManifest.xml.in") -Raw
$manifest = $manifest.Replace("@VERSION@", $packageVersion)
$manifestPath = Join-Path $stage "AppxManifest.xml"
[IO.File]::WriteAllText($manifestPath, $manifest, [Text.UTF8Encoding]::new($false))
[xml]$manifestXml = Get-Content $manifestPath
$identity = $manifestXml.Package.Identity
if ($identity.Name -cne $expectedName -or $identity.Publisher -cne $expectedPublisher -or
    $manifestXml.Package.Properties.PublisherDisplayName -cne $expectedDisplayName -or
    $identity.Version -cne $packageVersion) {
    throw "MSIX manifest does not match Orbit's reserved Partner Center identity and version."
}

$sdkBin = "C:\Program Files (x86)\Windows Kits\10\bin"
$makeappx = Get-ChildItem -Path $sdkBin -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\makeappx.exe$' } |
    Sort-Object -Property FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $makeappx) { throw "Windows SDK MakeAppx.exe was not found." }

$msix = Join-Path $output ("Orbit_{0}_x64.msix" -f $packageVersion)
$log = Join-Path $output "makeappx.log"
& $makeappx pack /d $stage /p $msix /o *> $log
if ($LASTEXITCODE -ne 0) { Get-Content $log -Tail 30; throw "MakeAppx failed." }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($msix)
try {
    $entry = $archive.GetEntry("AppxManifest.xml")
    if (-not $entry) { throw "MSIX is missing AppxManifest.xml." }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { [xml]$packedManifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $packedIdentity = $packedManifest.Package.Identity
    if ($packedIdentity.Name -cne $expectedName -or $packedIdentity.Publisher -cne $expectedPublisher -or
        $packedManifest.Package.Properties.PublisherDisplayName -cne $expectedDisplayName -or
        $packedIdentity.Version -cne $packageVersion) {
        throw "Packed MSIX identity does not match Partner Center."
    }
} finally { $archive.Dispose() }
Write-Output "Created unsigned Store MSIX: $msix"
Write-Output "Verified identity: $($packedIdentity.Name), $($packedIdentity.Publisher), $($packedIdentity.Version)"
