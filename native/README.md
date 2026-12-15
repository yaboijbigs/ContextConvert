# Native Explorer extension

This directory builds the Windows 11 File Explorer command DLL and a native smoke test.
The DLL and `ContextConvert.exe` must be installed side by side because the shell command
starts the converter from the DLL's directory.

Build and run the native test from a Visual Studio developer prompt:

```powershell
cmake -S native -B build/native -A x64
cmake --build build/native --config Release
ctest --test-dir build/native -C Release --output-on-failure
```

The smoke executable verifies format filtering, mixed image and video/audio selections,
folder filtering, and a 256-file job manifest. It runs the real command implementation
against shell item arrays and a small `ContextConvert.exe` worker stub.
Image sources include SVG alongside HEIC, HEIF, JPEG, PNG, WebP, BMP, and TIFF. They offer
the same JPEG, PNG, WebP, BMP, and TIFF output choices as other still images.

After installing the package, use the same executable to inspect the live menu targets or
launch a conversion through the registered COM extension:

```powershell
build\native\native-smoke\Release\contextconvert_native_smoke.exe --list-installed "C:\path\photo.heic"
build\native\native-smoke\Release\contextconvert_native_smoke.exe --installed JPEG "C:\path\photo.heic"
build\native\native-smoke\Release\contextconvert_native_smoke.exe --installed MP4 "C:\path\clip.mov" "C:\path\clip-2.mov"
```

The installed-package commands need absolute file paths. They activate the registered
Explorer command through its COM surrogate, then use the same child command and worker
launch path as File Explorer.
