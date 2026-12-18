#include "core/StringUtil.h"

#include <windows.h>

namespace sz::str {

std::string toUtf8(std::wstring_view wide) {
    if (wide.empty()) return {};
    // 1er appel : calcule la taille nécessaire. 2e appel : convertit.
    const int size = WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()),
                                         nullptr, 0, nullptr, nullptr);
    if (size <= 0) return {};
    std::string out(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()),
                        out.data(), size, nullptr, nullptr);
    return out;
}

std::wstring fromUtf8(std::string_view utf8) {
    if (utf8.empty()) return {};
    const int size = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()),
                                         nullptr, 0);
    if (size <= 0) return {};
    std::wstring out(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), out.data(), size);
    return out;
}

std::wstring toLower(std::wstring_view s) {
    if (s.empty()) return {};
    std::wstring out(s.size(), L'\0');
    const int n = LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_LOWERCASE, s.data(),
                                static_cast<int>(s.size()), out.data(),
                                static_cast<int>(out.size()), nullptr, nullptr, 0);
    if (n <= 0) return std::wstring(s);  // échec : on renvoie le texte tel quel
    out.resize(static_cast<size_t>(n));
    return out;
}

int compareNoCase(std::wstring_view a, std::wstring_view b) {
    // CompareStringOrdinal n'aime pas les pointeurs nuls, même avec une longueur de 0.
    const wchar_t* pa = a.empty() ? L"" : a.data();
    const wchar_t* pb = b.empty() ? L"" : b.data();
    const int r = CompareStringOrdinal(pa, static_cast<int>(a.size()), pb,
                                       static_cast<int>(b.size()), TRUE);
    if (r == CSTR_LESS_THAN) return -1;
    if (r == CSTR_GREATER_THAN) return 1;
    return 0;  // égaux (ou échec : on ne trie pas)
}

}  // namespace sz::str
