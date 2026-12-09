#include <windows.h>

#include <fstream>
#include <iterator>
#include <string>

int wmain(int argc, wchar_t** argv) {
    if (argc != 3 || std::wstring(argv[1]) != L"--job") {
        return 2;
    }
    std::ifstream job(argv[2], std::ios::binary);
    if (!job) {
        return 3;
    }
    const std::string contents((std::istreambuf_iterator<char>(job)),
                               std::istreambuf_iterator<char>());
    std::wstring tempPath(32768, L'\0');
    const DWORD length = GetTempPathW(static_cast<DWORD>(tempPath.size()), tempPath.data());
    if (length == 0 || length >= tempPath.size()) {
        return 4;
    }
    tempPath.resize(length);
    const std::wstring marker = tempPath + L"ContextConvertNativeSmoke.done";
    std::ofstream output(marker, std::ios::binary | std::ios::trunc);
    if (!output) {
        return 5;
    }
    output.write(contents.data(), static_cast<std::streamsize>(contents.size()));
    output.close();
    DeleteFileW(argv[2]);
    return contents.find("\"target\":\"jpeg\"") == std::string::npos ? 6 : 0;
}
