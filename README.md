<h1>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="brand/contextconvert-logo-light.png">
  <img src="brand/contextconvert-logo.png" width="360" alt="ContextConvert">
</picture>
</h1>

Convert photos, video, and audio locally from the Windows 11 File Explorer menu. Right-click a photo, open **ContextConvert**, and choose **JPEG**. `IMG_9201.HEIC` produces `IMG_9201.jpeg` in the same folder. The original stays in place by default.

## Install on Windows 11 x64

1. [Download ContextConvert 0.5.0 for Windows 11 x64](https://github.com/yaboijbigs/ContextConvert/releases/download/v0.5.0/ContextConvert-0.5.0.0-x64.msix).
2. Double-click the MSIX. App Installer shows **Bigbee Solutions** as the publisher. Select **Install** or **Update**. Windows verifies the signing certificate automatically.
3. Right-click a supported file and open **ContextConvert**. If Windows groups extensions, look under **App extensions**. On builds with **Customize menu**, you can pin ContextConvert to the main menu.

**Upgrading from the original 0.1 preview?** Uninstall the preview in **Settings → Apps → Installed apps** first. Windows treats the Bigbee Solutions release as a new package because its publisher changed. Your media stays in its folders.

## Convert files in Explorer

Select a HEIC photo and choose **ContextConvert → JPEG**. Here the command is pinned to the main menu. You can also [find it under App extensions](docs/images/menu-image.png).

![ContextConvert pinned in the main right-click menu offers JPEG, PNG, WebP, BMP and TIFF for a HEIC photo](docs/images/menu-pinned.png)

Select a MOV video to see **MP4** and **WebM** alongside audio extraction formats such as **MP3** and **WAV**.

![The ContextConvert menu on a MOV file offers MP4, WebM and five audio formats](docs/images/menu-video.png)

Conversions run offline using the included tools. Selecting several files offers their shared output formats. The app saves one output next to each original, adding a number when the destination name already exists. Longer jobs display progress and a **Cancel** button. Completed outputs survive cancellation, and a bad file gets its own error in the batch results.

**Compress a file** — Right-click a PNG and choose **ContextConvert → Compress** for lossless compression. **Compress (256 colors)** can save more space but may change colors and gradients. Both keep the dimensions. ContextConvert saves a smaller copy as `photo (compressed).png` and skips files that do not shrink. Compression always keeps the original, even with recycling enabled.

**Other formats** — Compress also works on JPEG, WebP, TIFF, supported videos, MP3, M4A, AAC, FLAC and OGG. Lossy encoders can reduce quality. Use still images and standard media files, since animation, extra video tracks, subtitles and metadata may be lost. HEIC, HEIF and BMP offer **Compress to WebP**, WAV offers **Compress to FLAC**, and self-contained SVG offers **Compress to SVGZ**. Batch actions appear only when shared by every selection.

**Recycle originals (0.4.0 and later)** — Open **ContextConvert** from Start, check **Move originals to the Recycle Bin after conversion**, and select **Save**. This applies to future Explorer conversions on local fixed drives. Each original moves only after its output is saved. Failed or unfinished files stay in place. Extracting audio keeps the source video. Headless jobs always keep originals.

| Input | Output choices |
| --- | --- |
| HEIC, HEIF, SVG, JPEG, PNG, WebP, BMP, TIFF still images | JPEG, PNG, WebP, BMP, TIFF |
| MOV, MP4, MKV, AVI, WebM video | MP4, MOV, WebM, MP3, M4A, WAV, FLAC, OGG |
| MP3, M4A, AAC, WAV, FLAC, OGG audio | MP3, M4A, WAV, FLAC, OGG |

The menu omits the input format. Audio targets extract sound from a video. A silent video returns an error when you request audio. JPEG uses a solid background for transparent pixels. MP4 copies compatible H.264 video and AAC audio where possible.

**SVG input requires version 0.3.0 or later.** Choose **PNG** to keep a transparent background or **JPEG** for white. ContextConvert uses the SVG's dimensions or its viewBox when dimensions are omitted. Embed linked images and styles in the SVG for offline conversion.

## Uninstall

Open **Settings → Apps → Installed apps → ContextConvert → Uninstall**. Converted files stay in their folders. If you previously installed the 0.1 preview certificate, you can also remove **ContextConvert Preview** from **Manage computer certificates → Trusted People → Certificates**. Its thumbprint is `91B8EABEBC2CEDB815BC7527328E45A96C87B5C0`.

## Build

Use 64-bit Windows 11, Visual Studio 2022 with Desktop development with C++, CMake, the Windows 11 SDK, and the .NET 10 SDK. See [the build instructions](packaging/README.md) for staging the codecs, building the two binaries, and signing an MSIX.

ContextConvert is free and [MIT licensed](LICENSE). The bundled ImageMagick and FFmpeg binaries retain their upstream licenses. Their [matching converter sources and build materials](https://github.com/yaboijbigs/ContextConvert/releases/tag/v0.1.0-preview.1) are available on GitHub.
