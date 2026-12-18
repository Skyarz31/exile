#pragma once
// Conversions de chaînes. Windows parle UTF-16 (std::wstring), Dear ImGui parle UTF-8 (std::string).
// On garde du UTF-16 dans le "modèle" (pour les appels Win32) et on convertit à l'affichage.
#include <string>
#include <string_view>

namespace sz::str {

std::string toUtf8(std::wstring_view wide);
std::wstring fromUtf8(std::string_view utf8);

// Minuscules "Unicode" (LCMapStringEx), pas seulement ASCII comme std::tolower.
std::wstring toLower(std::wstring_view s);

// Comparaison insensible à la casse : -1, 0 ou 1.
int compareNoCase(std::wstring_view a, std::wstring_view b);

}  // namespace sz::str
