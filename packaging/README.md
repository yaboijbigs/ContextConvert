# Build the Windows preview

Use an x64 Developer PowerShell with Visual Studio 2022, its C++ CMake tools and the Windows 11 SDK. Run these commands from the repository root.

## Stage conversion tools

For the same binaries shipped in the preview, download the [signed x64 MSIX](https://github.com/yaboijbigs/ContextConvert/releases/download/v0.1.0-preview.1/ContextConvert-0.1.0.0-x64.msix) into `out/release`. This route also works after the upstream nightly builds expire. From a clean checkout with an empty `out/codec-stage` directory, run the following.

```powershell
$msix = 'out/release/ContextConvert-0.1.0.0-x64.msix'
if ((Get-FileHash $msix).Hash -ne 'C98E2130D09EBCA3F7EFEBAF4202489C5180B8353155BB6B5070342DB0EF9033') { throw 'Unexpected MSIX checksum.' }
makeappx unpack /p $msix /d out/preview
New-Item -ItemType Directory -Force out/codec-stage | Out-Null
Copy-Item -LiteralPath out/preview/tools -Destination out/codec-stage -Recurse
```

To collect the original upstream binaries and corresponding FFmpeg sources for release engineering, use the following script. It also retrieves the multi-gigabyte dependency source cache using an authenticated GitHub CLI. After the upstream artifact expires, download the two source parts and the parts manifest from this project's release into `out/codec-sources`.

```powershell
.\packaging\codecs\Fetch-Codecs.ps1
```

The two standalone converters and their notices go under `out/codec-stage`. ImageMagick includes an HEIC decoder. FFmpeg includes the H.264, VP9, AAC, MP3, Vorbis, FLAC, and Opus codecs used by the app.

## Compile and sign

```powershell
cmake -S native -B out/native -G "Visual Studio 17 2022" -A x64
cmake --build out/native --config Release
ctest --test-dir out/native -C Release --output-on-failure
```

Install the .NET SDK version pinned in `worker/global.json`. Build the self-contained Windows Forms worker from that directory so the SDK pin is applied. The publish step also stages the runtime notices.

```powershell
Push-Location worker
dotnet publish ContextConvert.Worker.csproj -c Release -r win-x64 -o out/app
Pop-Location
```

Create a dedicated local signing certificate and build the MSIX.

```powershell
$thumbprint = .\packaging\New-PreviewCertificate.ps1
.\packaging\Build-Package.ps1 -WorkerExe worker/out/app/ContextConvert.exe -MenuDll out/native/Release/ContextConvertMenu.dll -SigningThumbprint $thumbprint
```

The MSIX and public certificate are written to `out/release`. The private key stays in the current user's Windows certificate store and is non-exportable. Pass `-TimestampUrl` to use an RFC 3161 timestamp service. Follow the [installation instructions](../README.md#install-the-windows-11-x64-preview), trusting the certificate from your own build.

## Verify conversions

Download the [reference iPhone 12 mini photo](https://dl.photoprism.app/samples/Brands/Apple/Apple%20iPhone%2012%20mini/20230224_142047_BE5A46AD.heic) from the PhotoPrism sample collection for the portrait check. The test uses a copy. It generates the other fixtures and saves the results under `out/qa`.

```powershell
.\packaging\Test-Preview.ps1 -AppDirectory out/preview -IPhoneSample path/to/reference.heic
```

After installing, use the native smoke test to exercise the registered command. It accepts absolute paths. You can also run the conversion suite in the installed package context using Windows' `Invoke-CommandInDesktopPackage` debugging cmdlet with `-PreventBreakaway`.

```powershell
$sample = (Resolve-Path path/to/reference.heic).Path
out/native/native-smoke/Release/contextconvert_native_smoke.exe --list-installed $sample
out/native/native-smoke/Release/contextconvert_native_smoke.exe --installed JPEG $sample
```

For diagnostics, the worker also accepts `ContextConvert.exe --headless --job job.json`. Use a UTF-8 JSON object with a lowercase target and an array of absolute input paths.

```json
{"target":"jpeg","files":["C:\\Photos\\IMG_9201.HEIC"]}
```

## Redistribute

Include the upstream sources, dependency sources, notices, and build recipes matching the converter versions. For the ImageMagick binary, fetch the Windows source tree with its delegates and the CycloneDX bill of materials.

```powershell
.\packaging\codecs\Fetch-ImageSources.ps1
```

To restore the FFmpeg dependency tarball from the release, place both `ffmpeg-dependencies-cache.tar.gz.part-*` files and `ffmpeg-dependencies-cache-parts.txt` in `out/codec-sources`, then run `.\packaging\codecs\Join-FFmpeg-SourceParts.ps1`. The script verifies the reconstructed SHA-256. The release also includes the corresponding FFmpeg source and build-script revisions.
