#include "core/RegistryKey.h"

#include <iterator>

namespace sz {

std::optional<RegistryKey> RegistryKey::open(HKEY parent, const std::wstring& subKey, REGSAM access,
                                             LONG* error) {
    HKEY handle = nullptr;
    const LONG rc = RegOpenKeyExW(parent, subKey.c_str(), 0, access, &handle);
    if (error) *error = rc;
    if (rc != ERROR_SUCCESS) return std::nullopt;
    return RegistryKey(handle);
}

std::vector<std::wstring> RegistryKey::subKeyNames() const {
    std::vector<std::wstring> names;
    wchar_t buffer[256];  // un nom de clé fait au maximum 255 caractères
    for (DWORD index = 0;; ++index) {
        DWORD length = static_cast<DWORD>(std::size(buffer));
        const LONG rc = RegEnumKeyExW(key_, index, buffer, &length, nullptr, nullptr, nullptr, nullptr);
        if (rc != ERROR_SUCCESS) break;  // ERROR_NO_MORE_ITEMS = fin normale ; autre = on s'arrête
        names.emplace_back(buffer, length);
    }
    return names;
}

bool RegistryKey::hasValue(const wchar_t* name) const {
    return RegQueryValueExW(key_, name, nullptr, nullptr, nullptr, nullptr) == ERROR_SUCCESS;
}

std::optional<std::wstring> RegistryKey::readString(const wchar_t* name) const {
    DWORD type = 0;
    DWORD bytes = 0;
    // 1er appel : type et taille en octets.
    if (RegQueryValueExW(key_, name, nullptr, &type, nullptr, &bytes) != ERROR_SUCCESS)
        return std::nullopt;
    if (type != REG_SZ && type != REG_EXPAND_SZ) return std::nullopt;

    // +1 caractère : garantit un '\0' final même si la donnée stockée n'en a pas.
    std::wstring value(bytes / sizeof(wchar_t) + 1, L'\0');
    if (RegQueryValueExW(key_, name, nullptr, &type, reinterpret_cast<LPBYTE>(value.data()),
                         &bytes) != ERROR_SUCCESS)
        return std::nullopt;  // la valeur a changé entre-temps : on abandonne proprement

    if (const auto nul = value.find(L'\0'); nul != std::wstring::npos) value.resize(nul);

    if (type == REG_EXPAND_SZ && !value.empty()) {
        // "%ProgramFiles%\\App" -> "C:\\Program Files\\App"
        const DWORD needed = ExpandEnvironmentStringsW(value.c_str(), nullptr, 0);
        if (needed > 0) {
            std::wstring expanded(needed, L'\0');
            const DWORD written = ExpandEnvironmentStringsW(value.c_str(), expanded.data(), needed);
            if (written > 0 && written <= needed) {
                expanded.resize(written - 1);  // 'written' inclut le '\0' final
                return expanded;
            }
        }
    }
    return value;
}

std::optional<DWORD> RegistryKey::readDword(const wchar_t* name) const {
    DWORD type = 0;
    DWORD data = 0;
    DWORD bytes = sizeof(data);
    if (RegQueryValueExW(key_, name, nullptr, &type, reinterpret_cast<LPBYTE>(&data), &bytes) !=
            ERROR_SUCCESS ||
        type != REG_DWORD)
        return std::nullopt;
    return data;
}

}  // namespace sz
