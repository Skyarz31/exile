#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace sz {

// D'où vient l'entrée ? Utile à l'étape 2 (la méthode de désinstallation diffère)
// et à l'étape 3 (où chercher les résidus).
enum class ProgramSource {
    RegistryMachine64,  // HKLM\SOFTWARE\...\Uninstall
    RegistryMachine32,  // HKLM\SOFTWARE\WOW6432Node\...\Uninstall (programmes 32 bits)
    RegistryUser,       // HKCU\SOFTWARE\...\Uninstall
    Store,              // application MSIX / Microsoft Store
};

struct InstalledProgram {
    ProgramSource source = ProgramSource::RegistryMachine64;

    std::wstring id;               // identifiant unique et stable (chemin de clé ou nom complet du paquet)
    std::wstring keyName;          // nom de la sous-clé (souvent un GUID) - registre uniquement
    std::wstring registryPath;     // ex. HKLM\SOFTWARE\...\Uninstall\{GUID} - registre uniquement
    std::wstring packageFullName;  // ex. Microsoft.WindowsCalculator_11.x_x64__8wekyb3d8bbwe - Store

    std::wstring name;
    std::wstring version;
    std::wstring publisher;
    std::wstring installDate;      // "AAAA-MM-JJ" si le format est reconnu
    std::wstring installLocation;
    std::wstring uninstallString;
    std::wstring quietUninstallString;
    std::wstring displayIcon;

    std::uint64_t estimatedSizeKb = 0;  // 0 = inconnue

    bool isUpdate = false;           // correctif / mise à jour (masqué par défaut dans l'interface)
    bool isSystemComponent = false;  // SystemComponent=1 (masqué par défaut)
    bool isWindowsInstaller = false; // paquet MSI
};

// Résultat d'un scan : les programmes + des avertissements non bloquants (diagnostic, en anglais).
struct ScanReport {
    std::vector<InstalledProgram> programs;
    std::vector<std::wstring> warnings;
};

}  // namespace sz
