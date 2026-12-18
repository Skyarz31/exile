#include "i18n/Localization.h"

#include <windows.h>

#include <array>
#include <iterator>

namespace sz::i18n {
namespace {

constexpr size_t kKeyCount = static_cast<size_t>(Key::Count_);
using Table = std::array<const char*, kKeyCount>;

// Deux tableaux générés par la même table de macros => même ordre garanti.
const Table kEnglish = {
#define SZ_X(key, en, fr) en,
    SZ_STRING_TABLE(SZ_X)
#undef SZ_X
};
const Table kFrench = {
#define SZ_X(key, en, fr) fr,
    SZ_STRING_TABLE(SZ_X)
#undef SZ_X
};

const LanguageInfo kLanguages[] = {
    {"en", "English"},
    {"fr", "Français"},
};
static_assert(std::size(kLanguages) == static_cast<size_t>(Lang::Count_), "kLanguages doit couvrir tout enum Lang");

Lang g_current = Lang::English;
std::string g_setting = "auto";

// Langue d'affichage de Windows (celle de l'interface du système, pas le format des dates).
Lang detectSystemLanguage() {
    switch (PRIMARYLANGID(GetUserDefaultUILanguage())) {
        case LANG_FRENCH: return Lang::French;
        default: return Lang::English;  // repli demandé : anglais
    }
}

}  // namespace

const LanguageInfo& languageInfo(Lang lang) { return kLanguages[static_cast<size_t>(lang)]; }

void setLanguageSetting(std::string_view code) {
    for (size_t i = 0; i < std::size(kLanguages); ++i) {
        if (code == kLanguages[i].code) {
            g_current = static_cast<Lang>(i);
            g_setting = kLanguages[i].code;
            return;
        }
    }
    g_setting = "auto";
    g_current = detectSystemLanguage();
}

const std::string& languageSetting() { return g_setting; }

const char* tr(Key key) {
    const size_t index = static_cast<size_t>(key);
    if (index >= kKeyCount) return "?";
    const Table& table = (g_current == Lang::French) ? kFrench : kEnglish;
    return table[index];
}

}  // namespace sz::i18n
