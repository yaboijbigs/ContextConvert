[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$sourceArchive = Join-Path $repositoryRoot 'out\codec-sources\ffmpeg-download-cache\cache.tar.gz'
$sourceRoot = Join-Path $repositoryRoot 'out\codec-sources'
$partPrefix = Join-Path $sourceRoot 'ffmpeg-dependencies-cache.tar.gz.part'
$maximumPartBytes = 1800000000L
$buffer = New-Object byte[] (4 * 1024 * 1024)

if (-not (Test-Path -LiteralPath $sourceArchive -PathType Leaf)) {
    throw "The matching FFmpeg dependency cache is missing: $sourceArchive"
}

$manifestPath = Join-Path $sourceRoot 'ffmpeg-dependencies-cache-parts.txt'
if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
    $existingManifest = Get-Content -LiteralPath $manifestPath
    $expectedSourceHashLine = $existingManifest | Where-Object { $_ -like 'Original SHA-256: *' } | Select-Object -First 1
    $actualSourceHash = (Get-FileHash -LiteralPath $sourceArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expectedSourceHashLine -and ($expectedSourceHashLine -split ': ', 2)[1] -eq $actualSourceHash) {
        $partsValid = $true
        $records = $existingManifest | Where-Object { $_ -match '^ffmpeg-dependencies-cache\.tar\.gz\.part-\d{3} ' }
        foreach ($record in $records) {
            $columns = $record -split ' ', 3
            $existingPart = Join-Path $sourceRoot $columns[0]
            if (-not (Test-Path -LiteralPath $existingPart -PathType Leaf)) {
                $partsValid = $false
                break
            }

            $existingFile = Get-Item -LiteralPath $existingPart
            $existingHash = (Get-FileHash -LiteralPath $existingPart -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($existingFile.Length -ne [long]$columns[1] -or $existingHash -ne $columns[2]) {
                $partsValid = $false
                break
            }
        }

        if ($partsValid -and $records.Count -gt 0) {
            Write-Output "Existing $($records.Count) source parts match archive SHA-256 $actualSourceHash"
            return
        }
    }
}

$archiveStream = [System.IO.File]::OpenRead($sourceArchive)
$partRecords = [System.Collections.Generic.List[object]]::new()
try {
    $partNumber = 1
    while ($archiveStream.Position -lt $archiveStream.Length) {
        $partPath = '{0}-{1:D3}' -f $partPrefix, $partNumber
        $partStream = [System.IO.File]::Create($partPath)
        $partBytes = [Math]::Min($maximumPartBytes, $archiveStream.Length - $archiveStream.Position)
        try {
            $remaining = $partBytes
            while ($remaining -gt 0) {
                $readSize = [int][Math]::Min($buffer.Length, $remaining)
                $bytesRead = $archiveStream.Read($buffer, 0, $readSize)
                if ($bytesRead -le 0) {
                    throw 'Unexpected end of the dependency source archive.'
                }

                $partStream.Write($buffer, 0, $bytesRead)
                $remaining -= $bytesRead
            }
        }
        finally {
            $partStream.Dispose()
        }

        $partRecords.Add([pscustomobject]@{
            Name = [System.IO.Path]::GetFileName($partPath)
            Bytes = [long]$partBytes
            Sha256 = (Get-FileHash -LiteralPath $partPath -Algorithm SHA256).Hash.ToLowerInvariant()
        })
        $partNumber++
    }
}
finally {
    $archiveStream.Dispose()
}

$archiveHash = (Get-FileHash -LiteralPath $sourceArchive -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = @(
    'FFmpeg-Builds matching dependency source archive'
    'GitHub Actions run: 48056669892'
    "Original archive: cache.tar.gz ($((Get-Item -LiteralPath $sourceArchive).Length) bytes)"
    "Original SHA-256: $archiveHash"
    'Concatenate the parts in numeric order to reconstruct cache.tar.gz.'
    ''
)
foreach ($part in $partRecords) {
    $manifest += "{0} {1} {2}" -f $part.Name, $part.Bytes, $part.Sha256
}

$manifest | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Output "Created $($partRecords.Count) parts. Original SHA-256: $archiveHash"
