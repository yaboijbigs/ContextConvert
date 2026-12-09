[CmdletBinding()]
param(
    [switch]$SkipImageMagick,
    [switch]$SkipFFmpeg
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$downloadRoot = Join-Path $repositoryRoot 'out\codec-downloads'
$imageStage = Join-Path $repositoryRoot 'out\codec-stage\tools\image'
$mediaStage = Join-Path $repositoryRoot 'out\codec-stage\tools\media'
$sourceRoot = Join-Path $repositoryRoot 'out\codec-sources'

$imageRuntimeFiles = @(
    'colors.xml',
    'configure.xml',
    'delegates.xml',
    'english.xml',
    'LICENSE.txt',
    'locale.xml',
    'log.xml',
    'magick.exe',
    'mime.xml',
    'NOTICE.txt',
    'policy.xml',
    'sRGB.icc',
    'thresholds.xml',
    'type-ghostscript.xml',
    'type.xml'
)

function Reset-StagingContents {
    param(
        [Parameter(Mandatory)] [string]$Directory,
        [Parameter(Mandatory)] [string[]]$Keep
    )

    $stageRoot = [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot 'out\codec-stage'))
    $targetDirectory = [System.IO.Path]::GetFullPath($Directory)
    if (-not $targetDirectory.StartsWith($stageRoot + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean a directory outside the codec staging root: $targetDirectory"
    }

    foreach ($item in Get-ChildItem -LiteralPath $targetDirectory -File -Force) {
        if ($item.Name -notin $Keep) {
            Remove-Item -LiteralPath $item.FullName -Force
        }
    }
}

New-Item -ItemType Directory -Force -Path $downloadRoot, $imageStage, $mediaStage, $sourceRoot | Out-Null

function Get-GitHubAsset {
    param(
        [Parameter(Mandatory)] [string]$Repository,
        [Parameter(Mandatory)] [string]$Tag,
        [Parameter(Mandatory)] [string]$AssetName
    )

    $headers = @{ 'User-Agent' = 'ContextConvert-codec-staging' }
    $release = Invoke-RestMethod -Headers $headers -Uri "https://api.github.com/repos/$Repository/releases/tags/$Tag"
    $asset = $release.assets | Where-Object name -eq $AssetName | Select-Object -First 1
    if (-not $asset -or -not $asset.digest -or $asset.digest -notmatch '^sha256:([0-9a-f]{64})$') {
        throw "GitHub release $Repository/$Tag did not provide the expected SHA-256 asset metadata for $AssetName."
    }

    return [pscustomobject]@{
        Url = $asset.browser_download_url
        Sha256 = $Matches[1]
        Size = [long]$asset.size
    }
}

function Save-VerifiedAsset {
    param(
        [Parameter(Mandatory)] [pscustomobject]$Asset,
        [Parameter(Mandatory)] [string]$Path
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        & curl.exe --fail --location --retry 3 --output $Path $Asset.Url
        if ($LASTEXITCODE -ne 0) {
            throw "Download failed for $($Asset.Url)."
        }
    }

    $actualHash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $Asset.Sha256) {
        throw "SHA-256 mismatch for $Path. Expected $($Asset.Sha256), received $actualHash."
    }
}

function Save-SourceArchive {
    param(
        [Parameter(Mandatory)] [string]$Url,
        [Parameter(Mandatory)] [string]$Path
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        & curl.exe --fail --location --retry 3 --output $Path $Url
        if ($LASTEXITCODE -ne 0) {
            throw "Could not download corresponding source archive $Url."
        }
    }

    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

if (-not $SkipImageMagick) {
    $imageTag = '7.1.2-37'
    $imageArchiveName = 'ImageMagick-7.1.2-37-portable-Q8-x64.7z'
    $imageArchivePath = Join-Path $downloadRoot $imageArchiveName
    $imageAsset = Get-GitHubAsset -Repository 'ImageMagick/ImageMagick' -Tag $imageTag -AssetName $imageArchiveName
    Save-VerifiedAsset -Asset $imageAsset -Path $imageArchivePath

    $imageExtract = Join-Path $downloadRoot 'imagemagick-7.1.2-37-portable'
    New-Item -ItemType Directory -Force -Path $imageExtract | Out-Null
    & tar.exe -xf $imageArchivePath -C $imageExtract
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not extract the ImageMagick portable archive. Windows tar must support 7z archives.'
    }

    $magick = Get-ChildItem -LiteralPath $imageExtract -Filter magick.exe -File -Recurse | Select-Object -First 1
    if (-not $magick) {
        throw 'The ImageMagick archive did not contain magick.exe.'
    }

    Reset-StagingContents -Directory $imageStage -Keep $imageRuntimeFiles
    foreach ($fileName in $imageRuntimeFiles) {
        $sourcePath = Join-Path $magick.DirectoryName $fileName
        if (Test-Path -LiteralPath $sourcePath) {
            Copy-Item -LiteralPath $sourcePath -Destination $imageStage -Force
        }
    }

    Copy-Item -LiteralPath (Join-Path $magick.DirectoryName 'LICENSE.txt') -Destination (Join-Path $sourceRoot 'imagemagick-LICENSE.txt') -Force
    Copy-Item -LiteralPath (Join-Path $magick.DirectoryName 'NOTICE.txt') -Destination (Join-Path $sourceRoot 'imagemagick-NOTICE.txt') -Force

    $magickPath = Join-Path $imageStage 'magick.exe'
    if (-not (Test-Path -LiteralPath $magickPath)) {
        throw 'ImageMagick staging did not place magick.exe at the expected tools/image path.'
    }

    $imageVersion = & $magickPath -version 2>&1 | Out-String
    $imageFormats = & $magickPath -list format 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $imageFormats -notmatch '(?m)^\s*HEIC\*?\s') {
        throw 'The staged ImageMagick build does not report HEIC format support.'
    }

    Set-Content -LiteralPath (Join-Path $sourceRoot 'imagemagick-version.txt') -Value $imageVersion.Trim() -Encoding utf8
    Set-Content -LiteralPath (Join-Path $sourceRoot 'imagemagick-release.txt') -Value @(
        "ImageMagick release: $imageTag"
        "Asset: $imageArchiveName"
        "SHA-256: $($imageAsset.Sha256)"
        "Source: https://github.com/ImageMagick/ImageMagick/archive/refs/tags/$imageTag.zip"
        'License: ImageMagick License (see the upstream source and LICENSE file).'
    ) -Encoding utf8
}

if (-not $SkipFFmpeg) {
    $ffmpegTag = 'autobuild-2026-12-08-12-40'
    $ffmpegAssetName = 'ffmpeg-N-129650-g2b5f17425f-win64-gpl.zip'
    $ffmpegSourceCommit = '2b5f17425f8ab0b5672526491bf1d5a6801d37f0'
    $buildScriptsCommit = '451e14d68f79cb7aa7916ff7f50961fc306ffb1f'
    $ffmpegArchivePath = Join-Path $downloadRoot $ffmpegAssetName
    $ffmpegAsset = Get-GitHubAsset -Repository 'FFmpeg-Builds/FFmpeg-Builds' -Tag $ffmpegTag -AssetName $ffmpegAssetName
    Save-VerifiedAsset -Asset $ffmpegAsset -Path $ffmpegArchivePath

    $ffmpegExtract = Join-Path $downloadRoot 'ffmpeg-N-129650-g2b5f17425f-win64-gpl'
    if (-not (Test-Path -LiteralPath $ffmpegExtract)) {
        Expand-Archive -LiteralPath $ffmpegArchivePath -DestinationPath $ffmpegExtract -Force
    }

    $ffmpegExe = Get-ChildItem -LiteralPath $ffmpegExtract -Filter ffmpeg.exe -File -Recurse | Select-Object -First 1
    $ffprobeExe = Get-ChildItem -LiteralPath $ffmpegExtract -Filter ffprobe.exe -File -Recurse | Select-Object -First 1
    if (-not $ffmpegExe -or -not $ffprobeExe) {
        throw 'The FFmpeg archive did not contain both ffmpeg.exe and ffprobe.exe.'
    }

    Copy-Item -LiteralPath $ffmpegExe.FullName -Destination $mediaStage -Force
    Copy-Item -LiteralPath $ffprobeExe.FullName -Destination $mediaStage -Force
    $ffmpegLicense = Get-ChildItem -LiteralPath $ffmpegExtract -File -Filter LICENSE.txt -Recurse | Select-Object -First 1
    if ($ffmpegLicense) {
        Copy-Item -LiteralPath $ffmpegLicense.FullName -Destination (Join-Path $mediaStage 'LICENSE.txt') -Force
        Copy-Item -LiteralPath $ffmpegLicense.FullName -Destination (Join-Path $sourceRoot 'ffmpeg-LICENSE.txt') -Force
    }

    $ffmpegVersion = & (Join-Path $mediaStage 'ffmpeg.exe') -hide_banner -version 2>&1 | Out-String
    $ffmpegBuildConfig = & (Join-Path $mediaStage 'ffmpeg.exe') -hide_banner -buildconf 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $ffmpegBuildConfig -notmatch '(?m)--enable-gpl' -or $ffmpegBuildConfig -match '(?m)--enable-nonfree') {
        throw 'The staged FFmpeg build is not the expected GPL build or unexpectedly enables nonfree components.'
    }

    $ffmpegVersion | Set-Content -LiteralPath (Join-Path $sourceRoot 'ffmpeg-version.txt') -Encoding utf8
    $ffmpegBuildConfig | Set-Content -LiteralPath (Join-Path $sourceRoot 'ffmpeg-buildconf.txt') -Encoding utf8
    $encoderList = & (Join-Path $mediaStage 'ffmpeg.exe') -hide_banner -encoders 2>&1 | Out-String
    foreach ($encoder in @('libx264', 'libvpx-vp9', 'libmp3lame', 'libvorbis', 'libopus', 'aac', 'flac')) {
        if ($encoderList -notmatch [regex]::Escape($encoder)) {
            throw "The staged FFmpeg build is missing required encoder $encoder."
        }
    }

    $ffmpegSourcePath = Join-Path $sourceRoot "ffmpeg-$ffmpegSourceCommit-source.zip"
    $buildScriptsSourcePath = Join-Path $sourceRoot "ffmpeg-build-scripts-$buildScriptsCommit.zip"
    $ffmpegSourceHash = Save-SourceArchive -Url "https://github.com/FFmpeg/FFmpeg/archive/$ffmpegSourceCommit.zip" -Path $ffmpegSourcePath
    $buildScriptsSourceHash = Save-SourceArchive -Url "https://github.com/FFmpeg-Builds/FFmpeg-Builds/archive/$buildScriptsCommit.zip" -Path $buildScriptsSourcePath

    $dependencySourceDirectory = Join-Path $sourceRoot 'ffmpeg-download-cache'
    $dependencySourceArchive = Join-Path $dependencySourceDirectory 'cache.tar.gz'
    if (-not (Test-Path -LiteralPath $dependencySourceArchive -PathType Leaf)) {
        $existingParts = Get-ChildItem -LiteralPath $sourceRoot -Filter 'ffmpeg-dependencies-cache.tar.gz.part-*' -File -ErrorAction SilentlyContinue
        if ($existingParts.Count -gt 0) {
            & (Join-Path $PSScriptRoot 'Join-FFmpeg-SourceParts.ps1')
            if ($LASTEXITCODE -ne 0) {
                throw 'Could not reconstruct the pinned FFmpeg dependency source archive from release parts.'
            }
            New-Item -ItemType Directory -Force -Path $dependencySourceDirectory | Out-Null
            Move-Item -LiteralPath (Join-Path $sourceRoot 'ffmpeg-dependencies-cache.tar.gz') -Destination $dependencySourceArchive -Force
        }
    }
    if (-not (Test-Path -LiteralPath $dependencySourceArchive -PathType Leaf)) {
        if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
            throw 'The pinned FFmpeg dependency source archive is missing. Install GitHub CLI, or place the archive parts under out/codec-sources and run Join-FFmpeg-SourceParts.ps1.'
        }

        New-Item -ItemType Directory -Force -Path $dependencySourceDirectory | Out-Null
        & gh run download 48056669892 --repo FFmpeg-Builds/FFmpeg-Builds --name download-cache --dir $dependencySourceDirectory
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dependencySourceArchive -PathType Leaf)) {
            throw 'Could not download the pinned FFmpeg dependency source archive from GitHub Actions.'
        }
    }

    & (Join-Path $PSScriptRoot 'Split-FFmpeg-SourceArchive.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not split the corresponding FFmpeg dependency source archive.'
    }
    $dependencySourceManifest = Join-Path $sourceRoot 'ffmpeg-dependencies-cache-parts.txt'
    $dependencySourceSummary = Get-Content -LiteralPath $dependencySourceManifest -Raw

    @(
        "FFmpeg-Builds tag: $ffmpegTag"
        "FFmpeg source revision: $ffmpegSourceCommit"
        "FFmpeg-Builds source revision: $buildScriptsCommit"
        "Asset: $ffmpegAssetName"
        "SHA-256: $($ffmpegAsset.Sha256)"
        "FFmpeg source archive: $([System.IO.Path]::GetFileName($ffmpegSourcePath)) SHA-256 $ffmpegSourceHash"
        "Build script archive: $([System.IO.Path]::GetFileName($buildScriptsSourcePath)) SHA-256 $buildScriptsSourceHash"
        'Dependency sources: Split source parts plus ffmpeg-dependencies-cache-parts.txt. Reconstruct with Join-FFmpeg-SourceParts.ps1.'
        $dependencySourceSummary.TrimEnd()
        'FFmpeg license: GPL-3.0-or-later for this build. The build enables libx264 and other GPL components, but does not enable --enable-nonfree.'
    ) | Set-Content -LiteralPath (Join-Path $sourceRoot 'ffmpeg-release.txt') -Encoding utf8

    @(
        'FFmpeg and ffprobe are distributed under GPL-3.0-or-later for this build.'
        "FFmpeg revision: $ffmpegSourceCommit"
        "Build scripts: FFmpeg-Builds/FFmpeg-Builds at $buildScriptsCommit"
        'The executable is a static build. Its corresponding source and third-party dependency sources are included in the release source archives.'
        'FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.'
    ) | Set-Content -LiteralPath (Join-Path $mediaStage 'NOTICE.txt') -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $mediaStage 'NOTICE.txt') -Destination (Join-Path $sourceRoot 'ffmpeg-NOTICE.txt') -Force
}
