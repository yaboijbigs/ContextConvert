# Exercises the installed (or staged) worker using the same on-disk job as Explorer.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDirectory,
    [string]$IPhoneSample
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $AppDirectory).Path
$worker = Join-Path $app 'ContextConvert.exe'
$magick = Join-Path $app 'tools\image\magick.exe'
$ffmpeg = Join-Path $app 'tools\media\ffmpeg.exe'
$probe = Join-Path $app 'tools\media\ffprobe.exe'
$work = Join-Path (Split-Path $PSScriptRoot -Parent) ('out\qa\run-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null

function Assert($condition, [string]$message) {
    if (-not $condition) { throw $message }
}
function Run-Job([string]$target, [string[]]$files, [string]$FailedFile) {
    $jobPath = Join-Path $work ([Guid]::NewGuid().ToString('N') + '.json')
    $json = @{target=$target;files=$files} | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($jobPath,$json)
    $stderr = "$jobPath.stderr"
    $process = Start-Process -FilePath $worker -ArgumentList @('--headless','--job',('"' + $jobPath + '"')) `
        -RedirectStandardOutput "$jobPath.stdout" -RedirectStandardError $stderr -Wait -PassThru -WindowStyle Hidden
    $details = Get-Content -Raw -LiteralPath $stderr
    $expectedExitCode = if ($FailedFile) { 1 } else { 0 }
    Assert ($process.ExitCode -eq $expectedExitCode) "Unexpected exit code $($process.ExitCode) for $target. $details"
    if ($FailedFile) { Assert ($details -match [regex]::Escape($FailedFile)) "Expected the error to identify $FailedFile. $details" }
}
function Media-Hashes([string]$path) {
    $hashes = @(& $ffmpeg -nostdin -v error -i $path -map '0:v:0' -map '0:a:0' -c copy -f streamhash -hash sha256 - |
        Where-Object { $_ -match '^\d+,' })
    Assert ($LASTEXITCODE -eq 0 -and $hashes.Count -eq 2) "Missing video or audio in $path"
    return ($hashes -join '|')
}

$webp = Join-Path $work 'alpha & color.webp'
$mov = Join-Path $work 'camera.mov'
$bad = Join-Path $work 'broken.webp'
& $magick -size 64x32 xc:none -fill red -draw 'rectangle 20,8 40,25' $webp
Assert ($LASTEXITCODE -eq 0) 'WebP fixture creation failed'
& $ffmpeg -v error -f lavfi -i 'testsrc2=size=128x96:rate=12' -f lavfi -i 'sine=frequency=500:sample_rate=48000' -t 1 -c:v libx264 -pix_fmt yuv420p -c:a aac $mov
Assert ($LASTEXITCODE -eq 0) 'MOV fixture creation failed'
[IO.File]::WriteAllText($bad,'This is an intentionally corrupt WebP fixture.')
$svg = Join-Path $work 'vector & shapes.SVG'
$linked = Join-Path $work 'linked.svg'
[IO.File]::WriteAllText($svg, @'
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 96 48">
  <defs><rect id="tile" x="20" y="10" width="56" height="28" fill="#007755"/></defs>
  <use href="#tile"/>
</svg>
'@)
[IO.File]::WriteAllText($linked, '<svg xmlns="http://www.w3.org/2000/svg" width="64" height="32"><image href="other.png"/></svg>')
$inputs = @($webp,$mov,$bad,$svg,$linked)
$before = @($inputs | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })

Run-Job png @($bad,$webp,$svg) -FailedFile 'broken.webp'
$png = [IO.Path]::ChangeExtension($webp,'png')
Assert (Test-Path -LiteralPath $png) 'The valid file following the corrupt file was skipped'
Assert (-not (Test-Path -LiteralPath (Join-Path $work 'broken.png'))) 'A corrupt input produced a final file'
$alpha = & $magick $png -format '%[fx:p{0,0}.a] %[fx:p{24,16}.a]' 'info:'
Assert ($alpha -eq '0 1') "Unexpected transparent and opaque pixel values: $alpha"
$originalPngHash = (Get-FileHash -LiteralPath $png).Hash
Run-Job png @($webp)
Assert ((Test-Path -LiteralPath (Join-Path $work 'alpha & color (1).png')) -and
    (Get-FileHash -LiteralPath $png).Hash -eq $originalPngHash) 'Collision handling replaced an existing file'

$svgPng = [IO.Path]::ChangeExtension($svg,'png')
$pixels = & $magick $svgPng -format '%wx%h %[fx:p{0,0}.a] %[fx:p{48,24}.a] %[fx:p{48,24}.g>0.3]' 'info:'
Assert ($pixels -eq '96x48 0 1 1') "SVG viewBox, transparency or referenced shape was lost: $pixels"
Run-Job jpeg @($linked,$svg) -FailedFile 'linked.svg'
Assert (-not (Test-Path -LiteralPath (Join-Path $work 'linked.jpeg'))) 'Externally linked SVG produced an incomplete image'
$svgJpeg = [IO.Path]::ChangeExtension($svg,'jpeg')
$white = & $magick $svgJpeg -format '%[fx:min(p{0,0}.r,min(p{0,0}.g,p{0,0}.b))>0.95]' 'info:'
Assert ($white -eq '1') 'SVG transparency was not composited onto white in JPEG'
foreach ($target in 'webp','bmp','tiff') {
    Run-Job $target @($svg)
    $output = [IO.Path]::ChangeExtension($svg,$target)
    $geometry = & $magick identify -format '%wx%h' $output
    Assert ($geometry -eq '96x48') "Unexpected SVG to $target dimensions: $geometry"
}

Run-Job mp4 @($mov)
$mp4 = [IO.Path]::ChangeExtension($mov,'mp4')
Assert ((Media-Hashes $mov) -eq (Media-Hashes $mp4)) 'Remux changed the H.264 or AAC stream'
& $ffmpeg -nostdin -v error -xerror -i $mp4 -f null -
Assert ($LASTEXITCODE -eq 0) 'MP4 failed video/audio decoding'
Run-Job mp3 @($mov)
$audio = & $probe -v error -show_entries 'stream=codec_name' -of 'csv=p=0' ([IO.Path]::ChangeExtension($mov,'mp3'))
Assert ($audio -eq 'mp3') 'Audio extraction did not produce an MP3 audio stream'

$dual = Join-Path $work 'two tracks.mov'
& $ffmpeg -nostdin -v error -i $mov -f lavfi -i 'sine=frequency=800:sample_rate=48000' -map '0:v' -map '0:a' -map '1:a' -c copy -c:a:1 pcm_s16le -t 1 $dual
Assert ($LASTEXITCODE -eq 0) 'Two-track fixture creation failed'
Run-Job mp4 @($dual)
$dualOut = [IO.Path]::ChangeExtension($dual,'mp4')
$codecs = & $probe -v error -show_entries 'stream=codec_name' -of 'csv=p=0' $dualOut
Assert (($codecs -join ',') -eq 'h264,aac,aac') 'Expected video and both soundtracks in the MP4'
Assert ((Media-Hashes $dual) -eq (Media-Hashes $dualOut)) 'The compatible tracks changed while transcoding the PCM track'

if ($IPhoneSample) {
    $photo = Join-Path $work 'iPhone portrait.heic'
    Copy-Item -LiteralPath $IPhoneSample -Destination $photo
    $photoHash = (Get-FileHash -LiteralPath $photo).Hash
    Assert ($photoHash -eq '0142BF3E7119AA7527638434FFD777AA8557A33D19251F77FC6434B4F0875157') 'Pass the reference iPhone 12 mini photo described in packaging/README.md'
    Run-Job jpeg @($photo)
    $geometry = & $magick identify -format '%wx%h' ([IO.Path]::ChangeExtension($photo,'jpeg'))
    Assert ($geometry -eq '3024x4032') "Expected upright 3024x4032 photograph, got $geometry"
    Run-Job png @($photo)
    $large = [IO.Path]::ChangeExtension($photo,'png')
    $originalHash = (Get-FileHash -LiteralPath $large).Hash
    Run-Job compress @($bad,$large) -FailedFile 'broken.webp'
    $lossless = Join-Path $work 'iPhone portrait (compressed).png'
    Assert ((Get-Item $lossless).Length -lt (Get-Item $large).Length) 'Expected smaller PNG'
    $pixels = & $magick identify -format '%[#]' $large
    Assert ((& $magick identify -format '%[#]' $lossless) -eq $pixels) 'Lossless compression changed pixels'
    Run-Job compress-palette @($large)
    $palette = Join-Path $work 'iPhone portrait (compressed) (1).png'
    Assert ((Get-Item $palette).Length -lt (Get-Item $large).Length) 'Expected smaller indexed PNG'
    Assert ((& $magick identify -format '%wx%h' $palette) -eq '3024x4032') 'Compression changed dimensions'
    Assert ((Get-FileHash -LiteralPath $large).Hash -eq $originalHash) 'Original PNG changed'
    Assert ((Get-FileHash -LiteralPath $photo).Hash -eq $photoHash) 'Original HEIC changed'
}
$after = @($inputs | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })
Assert (($before -join ',') -eq ($after -join ',')) 'Original input content changed'
Write-Host "Conversion checks passed. Results: $work"
