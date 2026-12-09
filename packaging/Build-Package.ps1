[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WorkerExe,
    [Parameter(Mandatory)][string]$MenuDll,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$SigningThumbprint,
    [string]$TimestampUrl
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$manifest = [xml](Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw)
$version = $manifest.Package.Identity.Version
$cert = Get-Item "Cert:\CurrentUser\My\$SigningThumbprint"
if ($cert.Subject -ne $manifest.Package.Identity.Publisher -or -not $cert.HasPrivateKey) {
    throw 'Select a signing certificate with a private key matching the manifest publisher.'
}
$kitRoot = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$sdk = Get-ChildItem (Join-Path $kitRoot 'bin') -Directory | Where-Object {
    $_.Name -match '^10\.\d+\.\d+\.\d+$' -and
    (Test-Path (Join-Path $_ 'x64\makeappx.exe')) -and (Test-Path (Join-Path $_ 'x64\signtool.exe'))
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $sdk) { throw 'Install the Windows 11 SDK packaging and signing tools.' }
$codecRoot = Join-Path $root 'out\codec-stage'
$runtimeNotices = Join-Path (Split-Path (Resolve-Path $WorkerExe) -Parent) 'licenses\dotnet'
if (-not (Test-Path -LiteralPath $runtimeNotices -PathType Container)) {
    throw 'Build the self-contained worker with its accompanying .NET license notices.'
}
foreach ($required in 'tools\image\magick.exe','tools\media\ffmpeg.exe','tools\media\ffprobe.exe') {
    if (-not (Test-Path -LiteralPath (Join-Path $codecRoot $required) -PathType Leaf)) {
        throw "Missing staged converter: $required"
    }
}
$release = Join-Path $root 'out\release'
$layout = Join-Path $root ('out\layout-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $release,$layout | Out-Null
try {
    Copy-Item -LiteralPath $WorkerExe -Destination (Join-Path $layout 'ContextConvert.exe')
    Copy-Item -LiteralPath $MenuDll -Destination (Join-Path $layout 'ContextConvertMenu.dll')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.xml') -Destination $layout
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'assets') -Destination (Join-Path $layout 'Assets') -Recurse
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $layout 'LICENSE.txt')
    Get-ChildItem -LiteralPath $codecRoot | Copy-Item -Destination $layout -Recurse
    $licenses = New-Item -ItemType Directory -Force -Path (Join-Path $layout 'licenses')
    Copy-Item -LiteralPath $runtimeNotices -Destination (Join-Path $licenses.FullName 'dotnet') -Recurse
    if (Test-Path -LiteralPath "$WorkerExe.config") {
        Copy-Item -LiteralPath "$WorkerExe.config" -Destination $layout
    }
    $msix = Join-Path $release "ContextConvert-$version-x64.msix"
    & (Join-Path $sdk.FullName 'x64\makeappx.exe') pack /d $layout /p $msix /o
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed ($LASTEXITCODE)." }
    $signArgs = @('sign','/fd','SHA256','/sha1',$SigningThumbprint)
    if ($TimestampUrl) { $signArgs += @('/tr',$TimestampUrl,'/td','SHA256') }
    & (Join-Path $sdk.FullName 'x64\signtool.exe') @signArgs $msix
    if ($LASTEXITCODE -ne 0) { throw "SignTool failed ($LASTEXITCODE)." }
    Export-Certificate -Cert $cert -FilePath (Join-Path $release 'ContextConvert-Preview.cer') -Force | Out-Null
    Get-Item $msix
} finally {
    $resolvedLayout = [IO.Path]::GetFullPath($layout)
    $allowedRoot = [IO.Path]::GetFullPath((Join-Path $root 'out')) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedLayout.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $resolvedLayout -Leaf) -match '^layout-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedLayout -Recurse -Force
    }
}
