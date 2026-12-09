# Build the Windows preview

Use an x64 Developer PowerShell with Visual Studio 2022, its C++ CMake tools and the Windows 11 SDK. Run these commands from the repository root.

## Stage conversion tools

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

## Verify installed conversions

Download the [reference iPhone 12 mini photo](https://dl.photoprism.app/samples/Brands/Apple/Apple%20iPhone%2012%20mini/20230224_142047_BE5A46AD.heic) from the PhotoPrism sample collection for the portrait check. The test uses a copy. It generates the other fixtures and saves the results under `out/qa`.

```powershell
$package = Get-AppxPackage JBigs.ContextConvert
.\packaging\Test-Preview.ps1 -AppDirectory $package.InstallLocation -IPhoneSample path/to/reference.heic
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
