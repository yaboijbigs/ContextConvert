# ContextConvert

Convert photos, video, and audio locally from the Windows 11 File Explorer menu. Right-click a photo, open **ContextConvert**, and choose **JPEG**. `IMG_9201.HEIC` produces `IMG_9201.jpeg` in the same folder. The original stays in place.

## Install the Windows 11 x64 preview

1. Download the **.msix** and **ContextConvert-Preview.cer** from the [GitHub releases page](https://github.com/yaboijbigs/ContextConvert/releases).
2. The preview uses a self-signed code-signing certificate. Open the **.cer**, check the **Details → Thumbprint** value against the release notes, and choose **Install Certificate**. Select **Local Machine**, approve the administrator prompt, then choose **Place all certificates in the following store → Trusted People**.
3. Double-click the **.msix** and select **Install**. If Explorer already had a menu open, close it and right-click a supported file again. If necessary, sign out and back in to refresh Explorer's extensions.
4. On Windows builds with **Customize menu**, use its **App extensions** settings to put **ContextConvert** in the main menu. You can also open it from **App extensions**.

Conversions run offline using the included tools. Selecting several files offers their shared output formats. The app saves one output next to each original, adding a number when the destination name already exists. Longer jobs display progress and a **Cancel** button. Completed outputs survive cancellation, and a bad file gets its own error in the batch results.

| Input | Output choices |
| --- | --- |
| HEIC, HEIF, JPEG, PNG, WebP, BMP, TIFF still images | JPEG, PNG, WebP, BMP, TIFF |
| MOV, MP4, MKV, AVI, WebM video | MP4, MOV, WebM, MP3, M4A, WAV, FLAC, OGG |
| MP3, M4A, AAC, WAV, FLAC, OGG audio | MP3, M4A, WAV, FLAC, OGG |

The menu omits the input format. Audio targets extract sound from a video. A silent video returns an error when you request audio. JPEG uses a solid background for transparent pixels. MP4 copies compatible H.264 video and AAC audio where possible.

## Uninstall

Open **Settings → Apps → Installed apps → ContextConvert → Uninstall** to remove the application and its Explorer registration. Converted files stay in their folders. To remove the preview certificate too, open **Manage computer certificates → Trusted People → Certificates** and remove the **ContextConvert Preview** certificate with the release thumbprint.

## Build

Use 64-bit Windows 11, Visual Studio 2022 with Desktop development with C++, CMake, the Windows 11 SDK, and the .NET 10 SDK. See [the build instructions](packaging/README.md) for staging the codecs, building the two binaries, and signing an MSIX.

ContextConvert's source is [MIT licensed](LICENSE). The converter executables and their dependencies retain their upstream licenses. The release includes the third-party notices and corresponding source downloads.
