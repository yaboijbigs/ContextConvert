#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlwapi.h>

#include <array>
#include <algorithm>
#include <chrono>
#include <cstdio>
#include <fstream>
#include <iostream>
#include <string>
#include <thread>
#include <cwchar>
#include <vector>

using GetClassObjectFunction = HRESULT(WINAPI*)(REFCLSID, REFIID, void**);

namespace {

constexpr CLSID CLSID_ContextConvertMenu =
    {0x4f781e59, 0x52fa, 0x47ef, {0x93, 0x4b, 0x6b, 0xaf, 0x82, 0xec, 0x22, 0xb4}};

void Require(bool condition, const char* message) {
    if (!condition) {
        std::cerr << message << '\n';
        std::exit(1);
    }
}

std::wstring Join(const std::wstring& directory, const wchar_t* name) {
    return directory + L"\\" + name;
}

std::wstring MakeTempDirectory() {
    std::array<wchar_t, MAX_PATH + 1> base{};
    Require(GetTempPathW(static_cast<DWORD>(base.size()), base.data()) != 0,
            "GetTempPathW failed");
    std::array<wchar_t, 40> guidText{};
    GUID guid{};
    Require(SUCCEEDED(CoCreateGuid(&guid)), "CoCreateGuid failed");
    Require(StringFromGUID2(guid, guidText.data(), static_cast<int>(guidText.size())) != 0,
            "StringFromGUID2 failed");
    std::wstring directory = base.data();
    directory += L"ContextConvertSmoke-";
    directory += guidText.data() + 1;
    directory.resize(directory.size() - 1);
    Require(CreateDirectoryW(directory.c_str(), nullptr) != 0, "CreateDirectoryW failed");
    return directory;
}

void CreateFixture(const std::wstring& path) {
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
    Require(file != INVALID_HANDLE_VALUE, "could not create fixture file");
    CloseHandle(file);
}

IShellItemArray* MakeShellItems(const std::vector<std::wstring>& paths) {
    std::vector<PIDLIST_ABSOLUTE> ownedIdentifiers;
    std::vector<PCIDLIST_ABSOLUTE> identifiers;
    ownedIdentifiers.reserve(paths.size());
    identifiers.reserve(paths.size());
    for (const std::wstring& path : paths) {
        PIDLIST_ABSOLUTE identifier = nullptr;
        Require(SUCCEEDED(SHParseDisplayName(path.c_str(), nullptr, &identifier, 0, nullptr)),
                "SHParseDisplayName failed");
        ownedIdentifiers.push_back(identifier);
        identifiers.push_back(identifier);
    }
    IShellItemArray* items = nullptr;
    const HRESULT result = SHCreateShellItemArrayFromIDLists(
        static_cast<UINT>(identifiers.size()), identifiers.data(), &items);
    for (PIDLIST_ABSOLUTE identifier : ownedIdentifiers) {
        CoTaskMemFree(identifier);
    }
    Require(SUCCEEDED(result) && items != nullptr, "SHCreateShellItemArrayFromIDLists failed");
    return items;
}

std::wstring CommandTitle(IExplorerCommand* command, IShellItemArray* selection) {
    PWSTR title = nullptr;
    Require(SUCCEEDED(command->GetTitle(selection, &title)) && title != nullptr,
            "GetTitle failed");
    std::wstring value(title);
    CoTaskMemFree(title);
    return value;
}

IExplorerCommand* FindChild(IExplorerCommand* root, IShellItemArray* selection,
                            const wchar_t* title, bool expectedVisible) {
    IEnumExplorerCommand* commands = nullptr;
    Require(SUCCEEDED(root->EnumSubCommands(&commands)) && commands != nullptr,
            "EnumSubCommands failed");
    IExplorerCommand* match = nullptr;
    for (;;) {
        IExplorerCommand* child = nullptr;
        ULONG fetched = 0;
        const HRESULT result = commands->Next(1, &child, &fetched);
        if (result == S_FALSE || fetched == 0) {
            break;
        }
        Require(SUCCEEDED(result), "enumerating child commands failed");
        if (CommandTitle(child, selection) == title) {
            EXPCMDSTATE state = ECS_DISABLED;
            Require(SUCCEEDED(child->GetState(selection, TRUE, &state)), "child GetState failed");
            Require((state == ECS_ENABLED) == expectedVisible,
                    expectedVisible ? "expected target is not visible" : "unexpected target is visible");
            match = child;
            break;
        }
        child->Release();
    }
    commands->Release();
    if (expectedVisible) {
        Require(match != nullptr, "expected child command was not enumerated");
    }
    if (match != nullptr && !expectedVisible) {
        match->Release();
        match = nullptr;
    }
    return match;
}

void VerifyRootState(IExplorerCommand* root, IShellItemArray* selection, bool expectedVisible) {
    EXPCMDSTATE state = ECS_DISABLED;
    Require(SUCCEEDED(root->GetState(selection, TRUE, &state)), "root GetState failed");
    Require((state == ECS_ENABLED) == expectedVisible,
            expectedVisible ? "root should be visible" : "root should be hidden");
}

size_t CountChildren(IExplorerCommand* root) {
    IEnumExplorerCommand* commands = nullptr;
    Require(SUCCEEDED(root->EnumSubCommands(&commands)) && commands != nullptr,
            "EnumSubCommands failed");
    size_t count = 0;
    for (;;) {
        IExplorerCommand* child = nullptr;
        ULONG fetched = 0;
        const HRESULT result = commands->Next(1, &child, &fetched);
        if (result == S_FALSE || fetched == 0) {
            break;
        }
        Require(SUCCEEDED(result), "enumerating child commands failed");
        ++count;
        child->Release();
    }
    commands->Release();
    return count;
}

void WaitForWorkerMarker(const std::wstring& directory, size_t expectedFileCount) {
    const std::wstring marker = Join(directory, L"ContextConvertNativeSmoke.done");
    for (int attempt = 0; attempt < 100; ++attempt) {
        if (GetFileAttributesW(marker.c_str()) != INVALID_FILE_ATTRIBUTES) {
            std::ifstream stream(marker, std::ios::binary);
            std::string contents((std::istreambuf_iterator<char>(stream)),
                                std::istreambuf_iterator<char>());
            Require(contents.find("\"target\":\"jpeg\"") != std::string::npos,
                    "worker received an unexpected target");
            Require(contents.find("batch-0.heic") != std::string::npos,
                    "worker did not receive the first batch path");
            const std::string lastName = "batch-" + std::to_string(expectedFileCount - 1) + ".heic";
            Require(contents.find(lastName) != std::string::npos,
                    "worker did not receive the last batch path");
            size_t extensionCount = 0;
            size_t extensionPosition = 0;
            while ((extensionPosition = contents.find(".heic", extensionPosition)) != std::string::npos) {
                ++extensionCount;
                extensionPosition += 5;
            }
            Require(extensionCount == expectedFileCount,
                    "worker received the wrong number of batch files");
            return;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(20));
    }
    Require(false, "worker was not launched or did not read the job manifest");
}

int RunInstalledCommand(bool listOnly, int argc, wchar_t** argv) {
    const int firstFileArgument = listOnly ? 2 : 3;
    Require(argc > firstFileArgument,
            listOnly ? "usage: --list-installed <absolute file> [more files...]"
                     : "usage: --installed <display target> <absolute file> [more files...]");
    std::vector<std::wstring> paths;
    for (int index = firstFileArgument; index < argc; ++index) {
        paths.emplace_back(argv[index]);
    }
    IShellItemArray* selection = MakeShellItems(paths);
    IExplorerCommand* root = nullptr;
    HRESULT result = CoCreateInstance(CLSID_ContextConvertMenu, nullptr, CLSCTX_LOCAL_SERVER,
                                      IID_IExplorerCommand, reinterpret_cast<void**>(&root));
    Require(SUCCEEDED(result) && root != nullptr,
            "could not activate the installed ContextConvert Explorer command");

    EXPCMDSTATE rootState = ECS_DISABLED;
    Require(SUCCEEDED(root->GetState(selection, TRUE, &rootState)),
            "installed root GetState failed");
    if (rootState != ECS_ENABLED) {
        std::wcerr << L"No shared ContextConvert formats are available for this selection.\n";
        root->Release();
        selection->Release();
        return 2;
    }

    IEnumExplorerCommand* commands = nullptr;
    Require(SUCCEEDED(root->EnumSubCommands(&commands)) && commands != nullptr,
            "installed EnumSubCommands failed");
    bool found = false;
    for (;;) {
        IExplorerCommand* child = nullptr;
        ULONG fetched = 0;
        result = commands->Next(1, &child, &fetched);
        if (result == S_FALSE || fetched == 0) {
            break;
        }
        Require(SUCCEEDED(result), "enumerating installed child commands failed");
        const std::wstring title = CommandTitle(child, selection);
        EXPCMDSTATE childState = ECS_DISABLED;
        Require(SUCCEEDED(child->GetState(selection, TRUE, &childState)),
                "installed child GetState failed");
        if (listOnly) {
            if (childState == ECS_ENABLED) {
                std::wcout << title << L'\n';
            }
        } else if (_wcsicmp(title.c_str(), argv[2]) == 0 && childState == ECS_ENABLED) {
            found = true;
            result = child->Invoke(selection, nullptr);
            child->Release();
            break;
        }
        child->Release();
    }
    commands->Release();
    root->Release();
    selection->Release();
    if (listOnly) {
        return 0;
    }
    Require(found && SUCCEEDED(result), "requested target is unavailable or conversion could not start");
    std::wcout << L"Launched ContextConvert for " << (argc - firstFileArgument)
               << L" item(s) to " << argv[2] << L".\n";
    return 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    const HRESULT apartment = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    Require(SUCCEEDED(apartment), "CoInitializeEx failed");

    if (argc >= 2 && std::wstring(argv[1]) == L"--installed") {
        return RunInstalledCommand(false, argc, argv);
    }
    if (argc >= 2 && std::wstring(argv[1]) == L"--list-installed") {
        return RunInstalledCommand(true, argc, argv);
    }
    Require(argc == 2, "usage: contextconvert_native_smoke <ContextConvertMenu.dll>");

    HMODULE module = LoadLibraryW(argv[1]);
    Require(module != nullptr, "could not load ContextConvertMenu.dll");
    auto getClassObject = reinterpret_cast<GetClassObjectFunction>(
        GetProcAddress(module, "DllGetClassObject"));
    Require(getClassObject != nullptr, "DllGetClassObject export missing");

    IClassFactory* factory = nullptr;
    Require(SUCCEEDED(getClassObject(CLSID_ContextConvertMenu, IID_IClassFactory,
                                     reinterpret_cast<void**>(&factory))),
            "DllGetClassObject failed");
    IExplorerCommand* root = nullptr;
    Require(SUCCEEDED(factory->CreateInstance(nullptr, IID_IExplorerCommand,
                                              reinterpret_cast<void**>(&root))),
            "class factory could not create the root command");
    factory->Release();

    const std::wstring directory = MakeTempDirectory();
    const std::wstring first = Join(directory, L"one.heic");
    const std::wstring second = Join(directory, L"two.webp");
    const std::wstring jpeg = Join(directory, L"already.jpeg");
    const std::wstring unsupported = Join(directory, L"unknown.txt");
    const std::wstring svg = Join(directory, L"vector.SVG");
    const std::wstring movie = Join(directory, L"sample.mov");
    const std::wstring audio = Join(directory, L"sample.mp3");
    CreateFixture(first);
    CreateFixture(second);
    CreateFixture(jpeg);
    CreateFixture(unsupported);
    CreateFixture(svg);
    CreateFixture(movie);
    CreateFixture(audio);

    const auto png = Join(directory, L"photo.png");
    CreateFixture(png);
    auto* pngSelection = MakeShellItems({png});
    VerifyRootState(root, pngSelection, true);
    FindChild(root, pngSelection, L"Compress", true)->Release();
    FindChild(root, pngSelection, L"Compress (256 colors)", true)->Release();
    FindChild(root, pngSelection, L"PNG", false);
    pngSelection->Release();
    DeleteFileW(png.c_str());

    IShellItemArray* heic = MakeShellItems({first});
    VerifyRootState(root, heic, true);
    Require(CountChildren(root) == 6, "HEIC selection did not enumerate five image outputs and compression");
    IExplorerCommand* child = FindChild(root, heic, L"JPEG", true);
    child->Release();
    FindChild(root, heic, L"MP4", false);
    child = FindChild(root, heic, L"Compress to WebP", true);
    child->Release();

    IShellItemArray* svgSelection = MakeShellItems({svg});
    VerifyRootState(root, svgSelection, true);
    Require(CountChildren(root) == 6, "SVG selection did not enumerate five image outputs and compression");
    child = FindChild(root, svgSelection, L"JPEG", true);
    child->Release();
    child = FindChild(root, svgSelection, L"PNG", true);
    child->Release();
    child = FindChild(root, svgSelection, L"WebP", true);
    child->Release();
    child = FindChild(root, svgSelection, L"BMP", true);
    child->Release();
    child = FindChild(root, svgSelection, L"TIFF", true);
    child->Release();
    FindChild(root, svgSelection, L"MP4", false);

    IShellItemArray* svgAndWebp = MakeShellItems({svg, second});
    VerifyRootState(root, svgAndWebp, true);
    Require(CountChildren(root) == 4,
            "mixed SVG and WebP selection did not filter to shared image outputs");
    child = FindChild(root, svgAndWebp, L"JPEG", true);
    child->Release();
    child = FindChild(root, svgAndWebp, L"PNG", true);
    child->Release();
    FindChild(root, svgAndWebp, L"WebP", false);

    IShellItemArray* svgAndAudio = MakeShellItems({svg, audio});
    VerifyRootState(root, svgAndAudio, false);

    IShellItemArray* imageBatch = MakeShellItems({first, second});
    VerifyRootState(root, imageBatch, true);
    Require(CountChildren(root) == 4, "mixed image selection did not filter to shared outputs");
    child = FindChild(root, imageBatch, L"JPEG", true);
    child->Release();
    child = FindChild(root, imageBatch, L"PNG", true);
    child->Release();
    FindChild(root, imageBatch, L"WebP", false);

    IShellItemArray* sameFormat = MakeShellItems({jpeg});
    VerifyRootState(root, sameFormat, true);
    child = FindChild(root, sameFormat, L"Compress", true);
    child->Release();
    FindChild(root, sameFormat, L"JPEG", false);
    IClassFactory* secondFactory = nullptr;
    Require(SUCCEEDED(getClassObject(CLSID_ContextConvertMenu, IID_IClassFactory,
                                     reinterpret_cast<void**>(&secondFactory))),
            "could not create a second factory for child state testing");
    IExplorerCommand* unfilteredRoot = nullptr;
    Require(SUCCEEDED(secondFactory->CreateInstance(nullptr, IID_IExplorerCommand,
                                                   reinterpret_cast<void**>(&unfilteredRoot))),
            "could not create an unfiltered root command");
    secondFactory->Release();
    FindChild(unfilteredRoot, sameFormat, L"JPEG", false);
    unfilteredRoot->Release();
    IShellItemArray* unsupportedBatch = MakeShellItems({first, unsupported});
    VerifyRootState(root, unsupportedBatch, false);

    IShellItemArray* videoAudioBatch = MakeShellItems({movie, audio});
    VerifyRootState(root, videoAudioBatch, true);
    Require(CountChildren(root) == 5,
            "video and audio selection did not enumerate shared audio outputs and compression");
    child = FindChild(root, videoAudioBatch, L"Compress", true);
    child->Release();
    child = FindChild(root, videoAudioBatch, L"M4A", true);
    child->Release();
    FindChild(root, videoAudioBatch, L"MP3", false);

    const std::wstring photoFolder = Join(directory, L"folder.heic");
    Require(CreateDirectoryW(photoFolder.c_str(), nullptr) != 0,
            "could not create photo-suffix folder fixture");
    IShellItemArray* folderSelection = MakeShellItems({photoFolder});
    VerifyRootState(root, folderSelection, false);

    SetEnvironmentVariableW(L"TEMP", directory.c_str());
    SetEnvironmentVariableW(L"TMP", directory.c_str());
    std::vector<std::wstring> largeBatchPaths;
    constexpr size_t largeBatchSize = 256;
    largeBatchPaths.reserve(largeBatchSize);
    for (size_t index = 0; index < largeBatchSize; ++index) {
        const std::wstring filename = L"batch-" + std::to_wstring(index) + L".heic";
        const std::wstring path = Join(directory, filename.c_str());
        CreateFixture(path);
        largeBatchPaths.push_back(path);
    }
    IShellItemArray* largeBatch = MakeShellItems(largeBatchPaths);
    VerifyRootState(root, largeBatch, true);
    Require(CountChildren(root) == 6, "large batch target list was incomplete");
    child = FindChild(root, largeBatch, L"JPEG", true);
    Require(SUCCEEDED(child->Invoke(largeBatch, nullptr)), "Invoke failed to launch the worker");
    child->Release();
    WaitForWorkerMarker(directory, largeBatchSize);

    folderSelection->Release();
    svgAndAudio->Release();
    svgAndWebp->Release();
    svgSelection->Release();
    largeBatch->Release();
    videoAudioBatch->Release();
    unsupportedBatch->Release();
    sameFormat->Release();
    imageBatch->Release();
    heic->Release();
    root->Release();
    FreeLibrary(module);
    DeleteFileW(Join(directory, L"one.heic").c_str());
    DeleteFileW(Join(directory, L"two.webp").c_str());
    DeleteFileW(Join(directory, L"already.jpeg").c_str());
    DeleteFileW(Join(directory, L"unknown.txt").c_str());
    DeleteFileW(svg.c_str());
    DeleteFileW(movie.c_str());
    DeleteFileW(audio.c_str());
    DeleteFileW(Join(directory, L"ContextConvertNativeSmoke.done").c_str());
    for (const std::wstring& path : largeBatchPaths) {
        DeleteFileW(path.c_str());
    }
    RemoveDirectoryW(photoFolder.c_str());
    RemoveDirectoryW(directory.c_str());
    CoUninitialize();
    std::wcout << L"Native Explorer command smoke test passed.\n";
    return 0;
}
