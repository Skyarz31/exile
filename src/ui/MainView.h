#pragma once
#include <array>
#include <cstddef>
#include <string>
#include <vector>

#include "core/InstalledProgram.h"
#include "core/ProgramRepository.h"
#include "settings/Settings.h"

namespace sz {

// Fenêtre principale : barre d'outils, tableau des programmes, panneau de détails, paramètres.
// draw() est appelé une fois par image, entre beginFrame() et endFrame().
class MainView {
public:
    MainView(ProgramRepository& repository, Settings& settings);
    void draw();

private:
    // Une ligne du tableau : le programme + ses textes déjà convertis en UTF-8.
    // On convertit UNE fois à la réception des données, pas à chaque image (60 fois/s !).
    struct Row {
        InstalledProgram program;
        std::string name, publisher, version, installDate, size, location, uninstall, quiet, registryOrPackage;
        std::wstring searchKey;  // nom + éditeur en minuscules, pour la recherche
    };

    enum ColumnId : unsigned { ColName, ColPublisher, ColVersion, ColSize, ColDate, ColSource };

    void pullSnapshot();
    void rebuildView();  // applique filtres + recherche, puis trie
    void sortView();
    int compareRows(const Row& a, const Row& b) const;
    const Row* selectedRow() const;

    void drawToolbar();
    void drawStatusLine();
    void drawTable(float height);
    void drawDetails();
    void drawSettingsPopup();

    ProgramRepository& repository_;
    Settings& settings_;

    std::vector<Row> rows_;          // toutes les données
    std::vector<std::size_t> view_;  // indices des lignes visibles, dans l'ordre d'affichage
    std::vector<std::string> warnings_;
    double elapsedMs_ = 0.0;
    bool complete_ = false;

    bool showUpdates_ = false;
    bool showSystem_ = false;
    std::array<char, 256> queryBuffer_{};
    std::wstring queryLower_;

    std::wstring selectedId_;
    ColumnId sortColumn_ = ColName;
    bool sortAscending_ = true;
    bool needsRebuild_ = false;
    bool needsSort_ = false;
    bool openSettings_ = false;
};

}  // namespace sz
