#pragma once
#include <filesystem>
#include <string>

namespace sz {

// Réglages de l'application, stockés dans "settings.ini" À CÔTÉ de l'exécutable
// (=> version portable : rien n'est écrit dans le registre ni dans AppData).
// Format : une ligne "clé=valeur" par réglage.
struct Settings {
    std::string language = "auto";  // "auto", "en", "fr"...

    static Settings load();   // un fichier absent ou illisible donne simplement les valeurs par défaut
    bool save() const;        // false si l'écriture échoue (dossier protégé...) : non bloquant

    static std::filesystem::path filePath();
};

}  // namespace sz
