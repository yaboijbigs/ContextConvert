[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$destination = Join-Path $root 'out\codec-sources'
New-Item -ItemType Directory -Force -Path $destination | Out-Null
$tag = '7.1.2-37'
$assets = [ordered]@{
    'ImageMagick-7.1.2-37-Windows.7z' = '42ae5b27b97e9fd72e5f5026838ffa5c0d33a653fc162ea6d91d4c200d2902d0'
    'ImageMagick-7.1.2-37-portable-Q8-x64.cdx.json' = '89fabdc37227404e4e453657234713265ef1743af548c4ab67c66ee02ab69efd'
}
foreach ($name in $assets.Keys) {
    $file = Join-Path $destination $name
    if (-not (Test-Path -LiteralPath $file)) {
        $url = "https://github.com/ImageMagick/ImageMagick/releases/download/$tag/$name"
        & curl.exe --fail --location --retry 3 --silent --show-error --output "$file.download" $url
        if ($LASTEXITCODE -ne 0) { throw "Could not download $name." }
        if ((Get-FileHash -LiteralPath "$file.download" -Algorithm SHA256).Hash -ne $assets[$name]) {
            throw "ImageMagick source checksum mismatch for $name."
        }
        Move-Item -LiteralPath "$file.download" -Destination $file
    } elseif ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $assets[$name]) {
        throw "ImageMagick source checksum mismatch for $name."
    }
}
