[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$sourceRoot = Join-Path $repositoryRoot 'out\codec-sources'
$partPrefix = 'ffmpeg-dependencies-cache.tar.gz.part'
$targetArchive = Join-Path $sourceRoot 'ffmpeg-dependencies-cache.tar.gz'
$manifestPath = Join-Path $sourceRoot 'ffmpeg-dependencies-cache-parts.txt'

if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "The dependency source manifest is missing: $manifestPath"
}

$manifest = Get-Content -LiteralPath $manifestPath
$expectedHashLine = $manifest | Where-Object { $_ -like 'Original SHA-256: *' } | Select-Object -First 1
if (-not $expectedHashLine) {
    throw 'The dependency source manifest does not contain the original archive SHA-256.'
}
$expectedHash = ($expectedHashLine -split ': ', 2)[1]
$parts = Get-ChildItem -LiteralPath $sourceRoot -File -Filter "$partPrefix*" | Sort-Object Name
if ($parts.Count -eq 0) {
    throw 'No dependency source archive parts were found.'
}

$targetStream = [System.IO.File]::Create($targetArchive)
try {
    foreach ($part in $parts) {
        $partStream = [System.IO.File]::OpenRead($part.FullName)
        try {
            $partStream.CopyTo($targetStream)
        }
        finally {
            $partStream.Dispose()
        }
    }
}
finally {
    $targetStream.Dispose()
}

$actualHash = (Get-FileHash -LiteralPath $targetArchive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualHash -ne $expectedHash) {
    throw "Reconstructed archive SHA-256 mismatch. Expected $expectedHash, received $actualHash."
}

Write-Output "Reconstructed dependency source archive with SHA-256 $actualHash"
