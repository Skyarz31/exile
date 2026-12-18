#include "core/RegistryScanner.h"

#include <algorithm>
#include <cwctype>
#include <format>
#include <set>

#include "core/RegistryKey.h"
#include "core/StringUtil.h"

namespace sz {
namespace {

// Les trois endroits où Windows (et les installeurs) déclarent les programmes installés.
// Remarque : on n'ouvre PAS "WOW6432Node" à la main. On demande la "vue" 32 bits avec
// KEY_WOW64_32KEY et c'est Windows qui redirige. C'est la méthode officielle et elle fonctionne
// que notre exe soit en 32 ou 64 bits.
// (const et non constexpr : HKEY_LOCAL_MACHINE est un cast de pointeur, interdit en constexpr.)
struct Location {
    HKEY root;
    REGSAM view;
    ProgramSource source;
    const wchar_t* realPath;     // chemin réellement ouvert
    const wchar_t* displayPath;  // chemin affiché/mémorisé (rend la vue 32 bits explicite)
};

const Location kLocations[] = {
    {HKEY_LOCAL_MACHINE, KEY_WOW64_64KEY, ProgramSource::RegistryMachine64,
     L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall",
     L"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall"},
    {HKEY_LOCAL_MACHINE, KEY_WOW64_32KEY, ProgramSource::RegistryMachine32,
     L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall",
     L"HKLM\\SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall"},
    {HKEY_CURRENT_USER, KEY_WOW64_64KEY, ProgramSource::RegistryUser,
     L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall",
     L"HKCU\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall"},
};

std::wstring trim(std::wstring s) {
    const auto notSpace = [](wchar_t c) { return !std::iswspace(c); };
    s.erase(s.begin(), std::find_if(s.begin(), s.end(), notSpace));
    s.erase(std::find_if(s.rbegin(), s.rend(), notSpace).base(), s.end());
    return s;
}

// InstallDate est stocké "AAAAMMJJ" par la plupart des installeurs.
std::wstring formatInstallDate(const std::wstring& raw) {
    if (raw.size() == 8 && std::all_of(raw.begin(), raw.end(), [](wchar_t c) { return c >= L'0' && c <= L'9'; }))
        return raw.substr(0, 4) + L"-" + raw.substr(4, 2) + L"-" + raw.substr(6, 2);
    return raw;
}

bool looksLikeUpdate(const RegistryKey& key) {
    // Les mises à jour Windows/Office déclarent un parent ou un ReleaseType explicite.
    if (key.hasValue(L"ParentKeyName") || key.hasValue(L"ParentDisplayName")) return true;
    const std::wstring type = str::toLower(key.readString(L"ReleaseType").value_or(L""));
    return type.find(L"update") != std::wstring::npos || type.find(L"hotfix") != std::wstring::npos ||
           type.find(L"service pack") != std::wstring::npos;
}

}  // namespace

ScanReport scanRegistryPrograms() {
    ScanReport report;
    std::set<std::wstring> seen;  // évite les doublons exacts entre vues

    for (const Location& loc : kLocations) {
        LONG error = ERROR_SUCCESS;
        auto root = RegistryKey::open(loc.root, loc.realPath, KEY_READ | loc.view, &error);
        if (!root) {
            // Clé absente = normal (ex. HKCU sans programme). Autre erreur = on le signale.
            if (error != ERROR_FILE_NOT_FOUND)
                report.warnings.push_back(std::format(L"Cannot open {} (error {})", loc.displayPath, error));
            continue;
        }

        for (const std::wstring& keyName : root->subKeyNames()) {
            // Une sous-clé illisible (droits) est ignorée sans bruit : cela arrive et n'est pas grave.
            auto key = RegistryKey::open(root->handle(), keyName, KEY_READ | loc.view);
            if (!key) continue;

            InstalledProgram p;
            p.name = trim(key->readString(L"DisplayName").value_or(L""));
            if (p.name.empty()) continue;  // pas de nom = entrée technique, pas un programme

            p.source = loc.source;
            p.keyName = keyName;
            p.registryPath = std::format(L"{}\\{}", loc.displayPath, keyName);
            p.id = p.registryPath;
            p.version = trim(key->readString(L"DisplayVersion").value_or(L""));
            p.publisher = trim(key->readString(L"Publisher").value_or(L""));
            p.installDate = formatInstallDate(key->readString(L"InstallDate").value_or(L""));
            p.installLocation = trim(key->readString(L"InstallLocation").value_or(L""));
            p.uninstallString = trim(key->readString(L"UninstallString").value_or(L""));
            p.quietUninstallString = trim(key->readString(L"QuietUninstallString").value_or(L""));
            p.displayIcon = trim(key->readString(L"DisplayIcon").value_or(L""));
            p.estimatedSizeKb = key->readDword(L"EstimatedSize").value_or(0);  // en Ko
            p.isSystemComponent = key->readDword(L"SystemComponent").value_or(0) == 1;
            p.isWindowsInstaller = key->readDword(L"WindowsInstaller").value_or(0) == 1;
            p.isUpdate = looksLikeUpdate(*key);

            const std::wstring dedupe =
                str::toLower(p.name) + L"|" + p.version + L"|" + str::toLower(p.uninstallString);
            if (!seen.insert(dedupe).second) continue;

            report.programs.push_back(std::move(p));
        }
    }
    return report;
}

}  // namespace sz
