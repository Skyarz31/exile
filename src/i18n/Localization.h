#pragma once
#include <string>
#include <string_view>

// ---------------------------------------------------------------------------------------------
// Table des textes de l'interface, en "X-macro" : UNE ligne par texte, une colonne par langue.
//   X(Clé, "English", "Français")
// Avantage : impossible d'oublier une traduction ou de décaler l'ordre entre deux langues.
// Pour AJOUTER UNE LANGUE : ajoute une colonne ici + une entrée dans Lang et kLanguages (cpp).
// Les textes sont en UTF-8 (le projet est compilé avec /utf-8).
// ---------------------------------------------------------------------------------------------
#define SZ_STRING_TABLE(X)                                                                            \
    X(AppTitle, "SZ Uninstaller", "SZ Uninstaller")                                                   \
    X(Refresh, "Refresh", "Actualiser")                                                               \
    X(SearchHint, "Search by name or publisher...", "Rechercher par nom ou éditeur...")               \
    X(ShowUpdates, "Show updates", "Afficher les mises à jour")                                       \
    X(ShowSystem, "Show system components", "Afficher les composants système")                       \
    X(Settings, "Settings", "Paramètres")                                                             \
    X(Language, "Language", "Langue")                                                                 \
    X(LanguageAuto, "Automatic (system language)", "Automatique (langue du système)")                 \
    X(Close, "Close", "Fermer")                                                                       \
    X(ColName, "Name", "Nom")                                                                         \
    X(ColPublisher, "Publisher", "Éditeur")                                                           \
    X(ColVersion, "Version", "Version")                                                               \
    X(ColSize, "Size", "Taille")                                                                      \
    X(ColDate, "Installed", "Installé le")                                                            \
    X(ColSource, "Source", "Source")                                                                  \
    X(SourceMachine64, "Registry (64-bit)", "Registre (64 bits)")                                     \
    X(SourceMachine32, "Registry (32-bit)", "Registre (32 bits)")                                     \
    X(SourceUser, "Registry (current user)", "Registre (utilisateur)")                                \
    X(SourceStore, "Microsoft Store", "Microsoft Store")                                              \
    X(Loading, "Loading", "Chargement")                                                               \
    X(StatusCount, "%zu of %zu programs", "%zu sur %zu programmes")                                   \
    X(LoadedIn, "loaded in %.0f ms", "chargé en %.0f ms")                                             \
    X(WarningsCount, "%zu warning(s)", "%zu avertissement(s)")                                        \
    X(NoSelection, "Select a program to see its details.", "Sélectionnez un programme pour voir ses détails.") \
    X(DetailLocation, "Install location", "Dossier d'installation")                                   \
    X(DetailUninstall, "Uninstall command", "Commande de désinstallation")                            \
    X(DetailQuiet, "Silent uninstall command", "Commande de désinstallation silencieuse")             \
    X(DetailKey, "Registry key", "Clé de registre")                                                   \
    X(DetailPackage, "Package full name", "Nom complet du paquet")                                    \
    X(AboutText, "Free and open source (MIT). No ads, no telemetry, no network access.",              \
      "Gratuit et open source (MIT). Aucune publicité, aucune télémétrie, aucun accès réseau.")

namespace sz::i18n {

enum class Key {
#define SZ_X(key, en, fr) key,
    SZ_STRING_TABLE(SZ_X)
#undef SZ_X
    Count_
};

enum class Lang { English, French, Count_ };

struct LanguageInfo {
    const char* code;        // code stocké dans settings.ini
    const char* nativeName;  // nom affiché dans le sélecteur (toujours dans sa propre langue)
};

const LanguageInfo& languageInfo(Lang lang);

// "auto" = langue d'affichage de Windows (anglais si non prise en charge) ; sinon "en", "fr"...
// Un code inconnu est traité comme "auto".
void setLanguageSetting(std::string_view code);
const std::string& languageSetting();

// Texte localisé (UTF-8). Valide pour toute la durée du programme.
const char* tr(Key key);

}  // namespace sz::i18n
