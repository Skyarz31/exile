#pragma once
#include <windows.h>

#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace sz {

// Enveloppe RAII d'un HKEY : la clé est TOUJOURS fermée à la destruction, même en cas d'exception.
// Non copiable (une poignée = un propriétaire), mais déplaçable.
// Cette classe est en LECTURE SEULE : aucune méthode ne modifie le registre.
class RegistryKey {
public:
    RegistryKey() noexcept = default;
    explicit RegistryKey(HKEY owned) noexcept : key_(owned) {}  // prend la propriété de la poignée
    ~RegistryKey() { close(); }

    RegistryKey(const RegistryKey&) = delete;
    RegistryKey& operator=(const RegistryKey&) = delete;
    RegistryKey(RegistryKey&& other) noexcept : key_(std::exchange(other.key_, nullptr)) {}
    RegistryKey& operator=(RegistryKey&& other) noexcept {
        if (this != &other) {
            close();
            key_ = std::exchange(other.key_, nullptr);
        }
        return *this;
    }

    // Ouvre une sous-clé. Retourne nullopt en cas d'échec ; le code d'erreur Win32 est
    // copié dans *error si fourni (ERROR_FILE_NOT_FOUND = la clé n'existe pas).
    static std::optional<RegistryKey> open(HKEY parent, const std::wstring& subKey, REGSAM access,
                                           LONG* error = nullptr);

    HKEY handle() const noexcept { return key_; }

    std::vector<std::wstring> subKeyNames() const;
    bool hasValue(const wchar_t* name) const;
    // REG_SZ ou REG_EXPAND_SZ (variables d'environnement développées). nullopt si absent/autre type.
    std::optional<std::wstring> readString(const wchar_t* name) const;
    std::optional<DWORD> readDword(const wchar_t* name) const;

private:
    void close() noexcept {
        if (key_) {
            RegCloseKey(key_);
            key_ = nullptr;
        }
    }
    HKEY key_ = nullptr;
};

}  // namespace sz
