[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WorkerExe,
    [Parameter(Mandatory)][string]$MenuDll,
    [ValidateSet('AzureArtifactSigning', 'Unsigned')][string]$SigningMode = 'AzureArtifactSigning',
    [string]$SigningCredentialsScript,
    [string]$ArtifactSigningDlibPath,
    [string]$SignToolPath,
    [string]$TimestampUrl = 'http://timestamp.acs.microsoft.com'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$manifest = [xml](Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw)
$version = $manifest.Package.Identity.Version
$publisher = $manifest.Package.Identity.Publisher
$expectedPublisher = 'CN=Bigbee Solutions, O=Bigbee Solutions, L=Phoenix, S=Arizona, C=US'
if ($publisher -ne $expectedPublisher) {
    throw "The manifest publisher must match the verified Bigbee Solutions signing identity: $expectedPublisher"
}

$kitRoot = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$sdk = Get-ChildItem (Join-Path $kitRoot 'bin') -Directory | Where-Object {
    $_.Name -match '^10\.\d+\.\d+\.\d+$' -and
    (Test-Path (Join-Path $_ 'x64\makeappx.exe'))
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $sdk) { throw 'Install the Windows 11 SDK packaging tools.' }

$clientToolsBin = if ($env:ARTIFACT_SIGNING_CLIENT_TOOLS_PATH) {
    $env:ARTIFACT_SIGNING_CLIENT_TOOLS_PATH
} else {
    Join-Path ${env:ProgramFiles(x86)} 'Microsoft\ArtifactSigningClientTools\bin'
}
$dlib = if ($ArtifactSigningDlibPath) { $ArtifactSigningDlibPath } else { Join-Path $clientToolsBin 'Azure.CodeSigning.Dlib.dll' }
if ($SigningMode -eq 'AzureArtifactSigning') {
    if (-not $SignToolPath) {
        $clientSignTool = Join-Path $clientToolsBin 'signtool.exe'
        if (Test-Path -LiteralPath $clientSignTool -PathType Leaf) {
            $SignToolPath = $clientSignTool
        } else {
            $SignToolPath = Join-Path $sdk.FullName 'x64\signtool.exe'
            if ([version]$sdk.Name -lt [version]'10.0.26100.0' -or -not (Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
                throw 'Install Microsoft Azure Artifact Signing Client Tools, including its SignTool dlib and compatible SignTool.'
            }
        }
    }
    if (-not (Test-Path -LiteralPath $SignToolPath -PathType Leaf)) { throw "SignTool not found at '$SignToolPath'." }
    if (-not (Test-Path -LiteralPath $dlib -PathType Leaf)) {
        throw "Azure Artifact Signing dlib not found at '$dlib'. Install Microsoft Azure Artifact Signing Client Tools or pass -ArtifactSigningDlibPath."
    }
    if ($SigningCredentialsScript) {
        if (-not (Test-Path -LiteralPath $SigningCredentialsScript -PathType Leaf)) {
            throw "Signing credentials script not found at '$SigningCredentialsScript'."
        }
        . $SigningCredentialsScript
    }
}

$codecRoot = Join-Path $root 'out\codec-stage'
$resolvedWorker = (Resolve-Path -LiteralPath $WorkerExe).Path
$runtimeNotices = Join-Path (Split-Path $resolvedWorker -Parent) 'licenses\dotnet'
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
$buildId = [Guid]::NewGuid().ToString('N')
$metadata = Join-Path $root ('out\signing-metadata-' + $buildId + '.json')
New-Item -ItemType Directory -Force -Path $release,$layout | Out-Null
$finalName = if ($SigningMode -eq 'Unsigned') { "ContextConvert-$version-x64-unsigned.msix" } else { "ContextConvert-$version-x64.msix" }
$msix = Join-Path $release $finalName
$stagingMsix = Join-Path $release "ContextConvert-$version-x64.$buildId.staging.msix"
try {
    Copy-Item -LiteralPath $resolvedWorker -Destination (Join-Path $layout 'ContextConvert.exe')
    Copy-Item -LiteralPath $MenuDll -Destination (Join-Path $layout 'ContextConvertMenu.dll')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.xml') -Destination $layout
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'assets') -Destination (Join-Path $layout 'Assets') -Recurse
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $layout 'LICENSE.txt')
    Get-ChildItem -LiteralPath $codecRoot | Copy-Item -Destination $layout -Recurse
    $licenses = New-Item -ItemType Directory -Force -Path (Join-Path $layout 'licenses')
    Copy-Item -LiteralPath $runtimeNotices -Destination (Join-Path $licenses.FullName 'dotnet') -Recurse
    if (Test-Path -LiteralPath "$resolvedWorker.config") {
        Copy-Item -LiteralPath "$resolvedWorker.config" -Destination $layout
    }

    & (Join-Path $sdk.FullName 'x64\makeappx.exe') pack /d $layout /p $stagingMsix
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed ($LASTEXITCODE)." }

    if ($SigningMode -eq 'AzureArtifactSigning') {
        $metadataObject = [ordered]@{
            Endpoint = 'https://wus2.codesigning.azure.net/'
            CodeSigningAccountName = 'jbigstvsigning'
            CertificateProfileName = 'jbigstvpublic'
        }
        $metadataObject | ConvertTo-Json | Set-Content -LiteralPath $metadata -Encoding utf8

        & $SignToolPath sign /v /fd SHA256 /tr $TimestampUrl /td SHA256 /dlib $dlib /dmdf $metadata $stagingMsix
        if ($LASTEXITCODE -ne 0) { throw "Azure Artifact Signing failed ($LASTEXITCODE)." }

        & $SignToolPath verify /pa /v $stagingMsix
        if ($LASTEXITCODE -ne 0) { throw "SignTool signature verification failed ($LASTEXITCODE)." }
    }

    if (Test-Path -LiteralPath $msix) {
        [IO.File]::Replace($stagingMsix, $msix, [System.Management.Automation.Language.NullString]::Value)
    } else {
        [IO.File]::Move($stagingMsix, $msix)
    }
    Get-Item -LiteralPath $msix
} finally {
    $resolvedLayout = [IO.Path]::GetFullPath($layout)
    $allowedRoot = [IO.Path]::GetFullPath((Join-Path $root 'out')) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedLayout.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $resolvedLayout -Leaf) -match '^layout-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedLayout -Recurse -Force
    }
    if (Test-Path -LiteralPath $metadata) { Remove-Item -LiteralPath $metadata -Force }
    if (Test-Path -LiteralPath $stagingMsix) {
        Remove-Item -LiteralPath $stagingMsix -Force
    }
}
