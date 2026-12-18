#include "settings/Settings.h"

#include <windows.h>

#include <fstream>

namespace sz {
namespace {

std::string trim(std::string s) {
    const char* whitespace = " \t\r\n";
    s.erase(0, s.find_first_not_of(whitespace));
    const auto last = s.find_last_not_of(whitespace);
    s.erase(last == std::string::npos ? 0 : last + 1);
    return s;
}

}  // namespace

std::filesystem::path Settings::filePath() {
    std::wstring buffer(32768, L'\0');  // taille max d'un chemin Windows étendu
    const DWORD n = GetModuleFileNameW(nullptr, buffer.data(), static_cast<DWORD>(buffer.size()));
    if (n == 0 || n >= buffer.size()) return L"settings.ini";  // repli : dossier courant
    buffer.resize(n);
    return std::filesystem::path(buffer).replace_filename(L"settings.ini");
}

Settings Settings::load() {
    Settings settings;
    std::ifstream file(filePath());
    std::string line;
    while (std::getline(file, line)) {
        const auto eq = line.find('=');
        if (eq == std::string::npos) continue;
        const std::string key = trim(line.substr(0, eq));
        const std::string value = trim(line.substr(eq + 1));
        if (key == "language") settings.language = value;
    }
    return settings;
}

bool Settings::save() const {
    std::ofstream file(filePath(), std::ios::trunc);
    if (!file) return false;
    file << "language=" << language << "\n";
    return file.good();
}

}  // namespace sz
