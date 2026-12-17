#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <shellapi.h>
#include <strsafe.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <cwctype>
#include <new>
#include <string>
#include <utility>
#include <vector>

namespace {

constexpr CLSID CLSID_ContextConvertMenu =
    {0x4f781e59, 0x52fa, 0x47ef, {0x93, 0x4b, 0x6b, 0xaf, 0x82, 0xec, 0x22, 0xb4}};

enum class Target : size_t {
    Jpeg,
    Png,
    Webp,
    Bmp,
    Tiff,
    Mp4,
    Mov,
    Webm,
    Mp3,
    M4a,
    Wav,
    Flac,
    Ogg,
    Compress,
    CompressPalette,
    CompressWebp,
    CompressFlac,
    CompressSvgz,
    Count
};

struct TargetInfo {
    const wchar_t* id;
    const wchar_t* title;
};

constexpr std::array<TargetInfo, static_cast<size_t>(Target::Count)> kTargets{{
    {L"jpeg", L"JPEG"},
    {L"png", L"PNG"},
    {L"webp", L"WebP"},
    {L"bmp", L"BMP"},
    {L"tiff", L"TIFF"},
    {L"mp4", L"MP4"},
    {L"mov", L"MOV"},
    {L"webm", L"WebM"},
    {L"mp3", L"MP3"},
    {L"m4a", L"M4A"},
    {L"wav", L"WAV"},
    {L"flac", L"FLAC"},
    {L"ogg", L"OGG"},
    {L"compress", L"Compress"},
    {L"compress-palette", L"Compress (256 colors)"},
    {L"compress-webp", L"Compress to WebP"},
    {L"compress-flac", L"Compress to FLAC"},
    {L"compress-svgz", L"Compress to SVGZ"},
}};

std::atomic<long> g_objectCount{0};
std::atomic<long> g_serverLocks{0};
HMODULE g_module = nullptr;

std::wstring ExtensionOf(const std::wstring& path) {
    const size_t slash = path.find_last_of(L"\\/");
    const size_t dot = path.find_last_of(L'.');
    if (dot == std::wstring::npos || (slash != std::wstring::npos && dot < slash)) {
        return {};
    }
    std::wstring extension = path.substr(dot + 1);
    std::transform(extension.begin(), extension.end(), extension.begin(),
                   [](wchar_t character) { return static_cast<wchar_t>(towlower(character)); });
    return extension;
}

bool IsImage(const std::wstring& extension) {
    return extension == L"heic" || extension == L"heif" || extension == L"jpg" ||
           extension == L"jpeg" || extension == L"png" || extension == L"webp" ||
           extension == L"bmp" || extension == L"tif" || extension == L"tiff" ||
           extension == L"svg";
}

bool IsVideo(const std::wstring& extension) {
    return extension == L"mov" || extension == L"mp4" || extension == L"mkv" ||
           extension == L"avi" || extension == L"webm";
}

bool IsAudio(const std::wstring& extension) {
    return extension == L"mp3" || extension == L"m4a" || extension == L"aac" ||
           extension == L"wav" || extension == L"flac" || extension == L"ogg";
}

bool IsVideoTarget(Target target) {
    return target == Target::Mp4 || target == Target::Mov || target == Target::Webm;
}

bool IsAudioTarget(Target target) {
    return target == Target::Mp3 || target == Target::M4a || target == Target::Wav ||
           target == Target::Flac || target == Target::Ogg;
}

bool SameFormat(const std::wstring& extension, Target target) {
    switch (target) {
    case Target::Jpeg:
        return extension == L"jpeg" || extension == L"jpg";
    case Target::Tiff:
        return extension == L"tif" || extension == L"tiff";
    case Target::Mp4:
    case Target::Mov:
    case Target::Webm:
    case Target::Png:
    case Target::Webp:
    case Target::Bmp:
    case Target::Mp3:
    case Target::M4a:
    case Target::Wav:
    case Target::Flac:
    case Target::Ogg:
        return extension == kTargets[static_cast<size_t>(target)].id;
    case Target::Compress:
    case Target::CompressWebp:
    case Target::CompressFlac:
    case Target::CompressSvgz:
    case Target::Count:
        return false;
    }
    return false;
}

bool SupportsTarget(const std::wstring& extension, Target target) {
    if (target == Target::CompressPalette) return extension == L"png";
    if (target >= Target::Compress) {
        if (extension == L"heic" || extension == L"heif" || extension == L"bmp")
            return target == Target::CompressWebp;
        if (extension == L"wav") return target == Target::CompressFlac;
        if (extension == L"svg") return target == Target::CompressSvgz;
        return target == Target::Compress && (IsImage(extension) || IsVideo(extension) || IsAudio(extension));
    }
    if (IsImage(extension)) {
        const bool imageTarget = target == Target::Jpeg || target == Target::Png ||
                                 target == Target::Webp || target == Target::Bmp ||
                                 target == Target::Tiff;
        return imageTarget && !SameFormat(extension, target);
    }

    if (IsVideo(extension)) {
        return (IsVideoTarget(target) && !SameFormat(extension, target)) || IsAudioTarget(target);
    }

    if (IsAudio(extension)) {
        return IsAudioTarget(target) && !SameFormat(extension, target);
    }

    return false;
}

HRESULT GetSelectionPaths(IShellItemArray* items, std::vector<std::wstring>* paths) {
    if (items == nullptr || paths == nullptr) {
        return E_INVALIDARG;
    }

    DWORD count = 0;
    HRESULT result = items->GetCount(&count);
    if (FAILED(result) || count == 0) {
        return FAILED(result) ? result : E_INVALIDARG;
    }

    paths->clear();
    paths->reserve(count);
    for (DWORD index = 0; index < count; ++index) {
        IShellItem* item = nullptr;
        result = items->GetItemAt(index, &item);
        if (FAILED(result)) {
            return result;
        }

        SFGAOF attributes = 0;
        result = item->GetAttributes(SFGAO_FOLDER, &attributes);
        if (FAILED(result) || (attributes & SFGAO_FOLDER) != 0) {
            item->Release();
            return FAILED(result) ? result : E_INVALIDARG;
        }

        PWSTR path = nullptr;
        result = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
        item->Release();
        if (FAILED(result) || path == nullptr) {
            CoTaskMemFree(path);
            return FAILED(result) ? result : E_FAIL;
        }

        paths->emplace_back(path);
        CoTaskMemFree(path);
    }
    return S_OK;
}

HRESULT GetSupportedTargetMask(IShellItemArray* items, uint32_t* mask) {
    if (mask == nullptr) {
        return E_POINTER;
    }
    *mask = 0;
    std::vector<std::wstring> paths;
    const HRESULT result = GetSelectionPaths(items, &paths);
    if (FAILED(result)) {
        return result;
    }

    for (size_t targetIndex = 0; targetIndex < kTargets.size(); ++targetIndex) {
        const auto target = static_cast<Target>(targetIndex);
        if (std::all_of(paths.begin(), paths.end(), [target](const std::wstring& path) {
                return SupportsTarget(ExtensionOf(path), target);
            })) {
            *mask |= (1u << targetIndex);
        }
    }
    return S_OK;
}

bool SelectionSupportsTarget(IShellItemArray* items, Target target) {
    uint32_t mask = 0;
    if (FAILED(GetSupportedTargetMask(items, &mask))) {
        return false;
    }
    return (mask & (1u << static_cast<size_t>(target))) != 0;
}

std::string WideToUtf8(const std::wstring& value) {
    if (value.empty()) {
        return {};
    }
    const int required = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.data(),
                                              static_cast<int>(value.size()), nullptr, 0,
                                              nullptr, nullptr);
    if (required <= 0) {
        return {};
    }
    std::string result(static_cast<size_t>(required), '\0');
    if (WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.data(),
                            static_cast<int>(value.size()), result.data(), required,
                            nullptr, nullptr) != required) {
        return {};
    }
    return result;
}

std::string JsonEscape(const std::string& value) {
    std::string escaped;
    escaped.reserve(value.size() + 8);
    constexpr char hex[] = "0123456789abcdef";
    for (unsigned char character : value) {
        switch (character) {
        case '"': escaped += "\\\""; break;
        case '\\': escaped += "\\\\"; break;
        case '\b': escaped += "\\b"; break;
        case '\f': escaped += "\\f"; break;
        case '\n': escaped += "\\n"; break;
        case '\r': escaped += "\\r"; break;
        case '\t': escaped += "\\t"; break;
        default:
            if (character < 0x20) {
                escaped += "\\u00";
                escaped.push_back(hex[(character >> 4) & 0x0f]);
                escaped.push_back(hex[character & 0x0f]);
            } else {
                escaped.push_back(static_cast<char>(character));
            }
        }
    }
    return escaped;
}

std::wstring QuoteArgument(const std::wstring& argument) {
    std::wstring quoted = L"\"";
    size_t backslashes = 0;
    for (wchar_t character : argument) {
        if (character == L'\\') {
            ++backslashes;
            continue;
        }
        if (character == L'"') {
            quoted.append(backslashes * 2 + 1, L'\\');
            quoted.push_back(character);
            backslashes = 0;
            continue;
        }
        quoted.append(backslashes, L'\\');
        backslashes = 0;
        quoted.push_back(character);
    }
    quoted.append(backslashes * 2, L'\\');
    quoted.push_back(L'"');
    return quoted;
}

HRESULT GetModuleDirectory(std::wstring* directory) {
    if (directory == nullptr) {
        return E_POINTER;
    }
    std::array<wchar_t, 32768> modulePath{};
    const DWORD length = GetModuleFileNameW(g_module, modulePath.data(),
                                            static_cast<DWORD>(modulePath.size()));
    if (length == 0 || length >= modulePath.size()) {
        return HRESULT_FROM_WIN32(GetLastError());
    }
    std::wstring path(modulePath.data(), length);
    const size_t separator = path.find_last_of(L"\\/");
    if (separator == std::wstring::npos) {
        return E_FAIL;
    }
    *directory = path.substr(0, separator);
    return S_OK;
}

HRESULT WriteJobFile(Target target, const std::vector<std::wstring>& paths,
                     std::wstring* jobPath) {
    std::array<wchar_t, MAX_PATH + 1> tempDirectory{};
    const DWORD directoryLength = GetTempPathW(static_cast<DWORD>(tempDirectory.size()),
                                               tempDirectory.data());
    if (directoryLength == 0 || directoryLength >= tempDirectory.size()) {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    GUID guid{};
    HRESULT result = CoCreateGuid(&guid);
    if (FAILED(result)) {
        return result;
    }
    std::array<wchar_t, 40> guidText{};
    if (StringFromGUID2(guid, guidText.data(), static_cast<int>(guidText.size())) == 0) {
        return E_FAIL;
    }

    std::wstring path = tempDirectory.data();
    path += L"ContextConvert-";
    path += guidText.data() + 1;
    path.resize(path.size() - 1);
    path += L".json";

    std::string json = "{\"target\":\"";
    json += WideToUtf8(kTargets[static_cast<size_t>(target)].id);
    json += "\",\"files\":[";
    for (size_t index = 0; index < paths.size(); ++index) {
        if (index != 0) {
            json += ',';
        }
        const std::string encodedPath = WideToUtf8(paths[index]);
        if (encodedPath.empty()) {
            return HRESULT_FROM_WIN32(ERROR_NO_UNICODE_TRANSLATION);
        }
        json += '"';
        json += JsonEscape(encodedPath);
        json += '"';
    }
    json += "]}";

    const HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
                                    FILE_ATTRIBUTE_TEMPORARY, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    size_t written = 0;
    while (written < json.size()) {
        const DWORD chunkSize = static_cast<DWORD>(std::min<size_t>(
            json.size() - written, static_cast<size_t>(MAXDWORD)));
        DWORD bytesWritten = 0;
        if (!WriteFile(file, json.data() + written, chunkSize, &bytesWritten, nullptr) ||
            bytesWritten == 0) {
            const DWORD error = GetLastError();
            CloseHandle(file);
            DeleteFileW(path.c_str());
            return HRESULT_FROM_WIN32(error == ERROR_SUCCESS ? ERROR_WRITE_FAULT : error);
        }
        written += bytesWritten;
    }

    if (!FlushFileBuffers(file)) {
        const DWORD error = GetLastError();
        CloseHandle(file);
        DeleteFileW(path.c_str());
        return HRESULT_FROM_WIN32(error);
    }
    CloseHandle(file);
    *jobPath = std::move(path);
    return S_OK;
}

HRESULT LaunchWorker(Target target, IShellItemArray* items) {
    std::vector<std::wstring> paths;
    HRESULT result = GetSelectionPaths(items, &paths);
    if (FAILED(result)) {
        return result;
    }
    const bool allSupported = std::all_of(paths.begin(), paths.end(), [target](const std::wstring& path) {
        return SupportsTarget(ExtensionOf(path), target);
    });
    if (!allSupported) {
        return E_INVALIDARG;
    }

    std::wstring jobPath;
    result = WriteJobFile(target, paths, &jobPath);
    if (FAILED(result)) {
        return result;
    }

    std::wstring directory;
    result = GetModuleDirectory(&directory);
    if (FAILED(result)) {
        DeleteFileW(jobPath.c_str());
        return result;
    }

    std::wstring workerPath = directory + L"\\ContextConvert.exe";
    std::wstring commandLine = QuoteArgument(workerPath) + L" --job " + QuoteArgument(jobPath);
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(workerPath.c_str(), commandLine.data(), nullptr, nullptr, FALSE,
                        CREATE_UNICODE_ENVIRONMENT, nullptr, directory.c_str(),
                        &startup, &process)) {
        const DWORD error = GetLastError();
        DeleteFileW(jobPath.c_str());
        return HRESULT_FROM_WIN32(error);
    }
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return S_OK;
}

class MenuCommand final : public IExplorerCommand {
public:
    explicit MenuCommand(bool isRoot, Target target = Target::Count)
        : isRoot_(isRoot), target_(target) {
        ++g_objectCount;
    }

    ~MenuCommand() {
        --g_objectCount;
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** object) override {
        if (object == nullptr) {
            return E_POINTER;
        }
        *object = nullptr;
        if (iid == IID_IUnknown || iid == IID_IExplorerCommand) {
            *object = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return ++references_;
    }

    ULONG STDMETHODCALLTYPE Release() override {
        const ULONG remaining = --references_;
        if (remaining == 0) {
            delete this;
        }
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray* items, LPWSTR* title) override {
        if (title == nullptr) {
            return E_POINTER;
        }
        const wchar_t* value = isRoot_ ? L"ContextConvert" : kTargets[static_cast<size_t>(target_)].title;
        if (isRoot_ && items != nullptr) {
            UpdateTargetCache(items);
        }
        return SHStrDupW(value, title);
    }

    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, LPWSTR* icon) override {
        if (icon == nullptr) {
            return E_POINTER;
        }
        *icon = nullptr;
        if (!isRoot_) {
            return E_NOTIMPL;
        }
        std::wstring directory;
        const HRESULT result = GetModuleDirectory(&directory);
        if (FAILED(result)) {
            return result;
        }
        return SHStrDupW((directory + L"\\ContextConvert.exe,0").c_str(), icon);
    }

    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, LPWSTR* tooltip) override {
        if (tooltip == nullptr) {
            return E_POINTER;
        }
        *tooltip = nullptr;
        return E_NOTIMPL;
    }

    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* canonicalName) override {
        if (canonicalName == nullptr) {
            return E_POINTER;
        }
        *canonicalName = GUID_NULL;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override {
        if (state == nullptr) {
            return E_POINTER;
        }
        bool visible = false;
        if (isRoot_) {
            if (items == nullptr) {
                hasCachedTargetMask_.store(false, std::memory_order_release);
            } else {
                visible = UpdateTargetCache(items) != 0;
            }
        } else {
            visible = SelectionSupportsTarget(items, target_);
        }
        *state = visible ? ECS_ENABLED : ECS_HIDDEN;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) override {
        if (isRoot_) {
            return E_NOTIMPL;
        }
        const HRESULT result = LaunchWorker(target_, items);
        if (FAILED(result)) {
            const DWORD error = HRESULT_FACILITY(result) == FACILITY_WIN32
                                    ? HRESULT_CODE(result)
                                    : ERROR_GEN_FAILURE;
            std::array<wchar_t, 512> message{};
            const wchar_t* format = L"ContextConvert could not start the %ls conversion. %ls";
            std::array<wchar_t, 256> detail{};
            FormatMessageW(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS,
                           nullptr, error, 0, detail.data(), static_cast<DWORD>(detail.size()), nullptr);
            StringCchPrintfW(message.data(), message.size(), format,
                             kTargets[static_cast<size_t>(target_)].title, detail.data());
            MessageBoxW(nullptr, message.data(), L"ContextConvert", MB_OK | MB_ICONERROR);
        }
        return result;
    }

    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) override {
        if (flags == nullptr) {
            return E_POINTER;
        }
        *flags = isRoot_ ? ECF_HASSUBCOMMANDS : ECF_DEFAULT;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** commands) override;

private:
    uint32_t UpdateTargetCache(IShellItemArray* items) {
        uint32_t mask = 0;
        const HRESULT result = GetSupportedTargetMask(items, &mask);
        const uint32_t availableMask = SUCCEEDED(result) ? mask : 0;
        cachedTargetMask_.store(availableMask, std::memory_order_relaxed);
        hasCachedTargetMask_.store(true, std::memory_order_release);
        return availableMask;
    }

    std::atomic<ULONG> references_{1};
    std::atomic<uint32_t> cachedTargetMask_{0};
    std::atomic<bool> hasCachedTargetMask_{false};
    bool isRoot_;
    Target target_;
};

class CommandEnumerator final : public IEnumExplorerCommand {
public:
    explicit CommandEnumerator(uint32_t mask, ULONG index = 0) : mask_(mask), index_(index) {
        ++g_objectCount;
    }

    ~CommandEnumerator() {
        --g_objectCount;
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** object) override {
        if (object == nullptr) {
            return E_POINTER;
        }
        *object = nullptr;
        if (iid == IID_IUnknown || iid == IID_IEnumExplorerCommand) {
            *object = static_cast<IEnumExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return ++references_;
    }

    ULONG STDMETHODCALLTYPE Release() override {
        const ULONG remaining = --references_;
        if (remaining == 0) {
            delete this;
        }
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE Next(ULONG count, IExplorerCommand** commands,
                                   ULONG* fetched) override {
        if (commands == nullptr || (count != 1 && fetched == nullptr)) {
            return E_POINTER;
        }
        ULONG produced = 0;
        while (produced < count && index_ < kTargets.size()) {
            const ULONG targetIndex = index_++;
            if ((mask_ & (1u << targetIndex)) == 0) {
                continue;
            }
            commands[produced] = new (std::nothrow) MenuCommand(false, static_cast<Target>(targetIndex));
            if (commands[produced] == nullptr) {
                if (fetched != nullptr) {
                    *fetched = produced;
                }
                return E_OUTOFMEMORY;
            }
            ++produced;
        }
        if (fetched != nullptr) {
            *fetched = produced;
        }
        return produced == count ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Skip(ULONG count) override {
        ULONG skipped = 0;
        while (skipped < count && index_ < kTargets.size()) {
            const ULONG targetIndex = index_++;
            if ((mask_ & (1u << targetIndex)) != 0) {
                ++skipped;
            }
        }
        return skipped == count ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Reset() override {
        index_ = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Clone(IEnumExplorerCommand** enumerator) override {
        if (enumerator == nullptr) {
            return E_POINTER;
        }
        *enumerator = new (std::nothrow) CommandEnumerator(mask_, index_);
        return *enumerator == nullptr ? E_OUTOFMEMORY : S_OK;
    }

private:
    std::atomic<ULONG> references_{1};
    uint32_t mask_;
    ULONG index_;
};

HRESULT MenuCommand::EnumSubCommands(IEnumExplorerCommand** commands) {
    if (commands == nullptr) {
        return E_POINTER;
    }
    *commands = nullptr;
    if (!isRoot_) {
        return E_NOTIMPL;
    }
    const uint32_t allTargets = (1u << kTargets.size()) - 1u;
    const uint32_t targetMask = hasCachedTargetMask_.load(std::memory_order_acquire)
                                    ? cachedTargetMask_.load(std::memory_order_relaxed)
                                    : allTargets;
    *commands = new (std::nothrow) CommandEnumerator(targetMask);
    return *commands == nullptr ? E_OUTOFMEMORY : S_OK;
}

class MenuClassFactory final : public IClassFactory {
public:
    MenuClassFactory() {
        ++g_objectCount;
    }

    ~MenuClassFactory() {
        --g_objectCount;
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** object) override {
        if (object == nullptr) {
            return E_POINTER;
        }
        *object = nullptr;
        if (iid == IID_IUnknown || iid == IID_IClassFactory) {
            *object = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return ++references_;
    }

    ULONG STDMETHODCALLTYPE Release() override {
        const ULONG remaining = --references_;
        if (remaining == 0) {
            delete this;
        }
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** object) override {
        if (outer != nullptr) {
            return CLASS_E_NOAGGREGATION;
        }
        MenuCommand* command = new (std::nothrow) MenuCommand(true);
        if (command == nullptr) {
            return E_OUTOFMEMORY;
        }
        const HRESULT result = command->QueryInterface(iid, object);
        command->Release();
        return result;
    }

    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override {
        if (lock) {
            ++g_serverLocks;
        } else {
            --g_serverLocks;
        }
        return S_OK;
    }

private:
    std::atomic<ULONG> references_{1};
};

} // namespace

extern "C" BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = instance;
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow(void) {
    return g_objectCount.load() == 0 && g_serverLocks.load() == 0 ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID classId, REFIID iid, LPVOID* object) {
    if (!IsEqualCLSID(classId, CLSID_ContextConvertMenu)) {
        return CLASS_E_CLASSNOTAVAILABLE;
    }
    MenuClassFactory* factory = new (std::nothrow) MenuClassFactory();
    if (factory == nullptr) {
        return E_OUTOFMEMORY;
    }
    const HRESULT result = factory->QueryInterface(iid, object);
    factory->Release();
    return result;
}
