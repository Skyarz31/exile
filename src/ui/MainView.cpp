#include "ui/MainView.h"

#include <imgui.h>

#include <algorithm>
#include <cstdio>

#include "core/StringUtil.h"
#include "i18n/Localization.h"

namespace sz {
namespace {

using i18n::Key;
using i18n::tr;

std::string formatSize(std::uint64_t kb) {
    if (kb == 0) return "-";  // taille inconnue
    char buffer[32];
    if (kb >= 1024ull * 1024ull)
        std::snprintf(buffer, sizeof(buffer), "%.1f GB", static_cast<double>(kb) / (1024.0 * 1024.0));
    else if (kb >= 1024ull)
        std::snprintf(buffer, sizeof(buffer), "%.1f MB", static_cast<double>(kb) / 1024.0);
    else
        std::snprintf(buffer, sizeof(buffer), "%llu KB", static_cast<unsigned long long>(kb));
    return buffer;
}

const char* sourceLabel(ProgramSource source) {
    switch (source) {
        case ProgramSource::RegistryMachine64: return tr(Key::SourceMachine64);
        case ProgramSource::RegistryMachine32: return tr(Key::SourceMachine32);
        case ProgramSource::RegistryUser: return tr(Key::SourceUser);
        case ProgramSource::Store: return tr(Key::SourceStore);
    }
    return "?";
}

// Affiche "Étiquette : valeur" si la valeur n'est pas vide.
// SÉCURITÉ : on passe toujours par "%s". Un chemin contenant "%" ne doit jamais servir de format.
void field(const char* label, const std::string& value) {
    if (value.empty()) return;
    ImGui::TextDisabled("%s:", label);
    ImGui::SameLine();
    ImGui::TextWrapped("%s", value.c_str());
}

}  // namespace

MainView::MainView(ProgramRepository& repository, Settings& settings)
    : repository_(repository), settings_(settings) {}

void MainView::draw() {
    pullSnapshot();

    // Une fenêtre ImGui qui occupe toute la zone de travail = interface "classique" non flottante.
    const ImGuiViewport* viewport = ImGui::GetMainViewport();
    ImGui::SetNextWindowPos(viewport->WorkPos);
    ImGui::SetNextWindowSize(viewport->WorkSize);
    const ImGuiWindowFlags flags = ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_NoMove |
                                   ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoBringToFrontOnFocus;
    ImGui::Begin("##main", nullptr, flags);

    drawToolbar();
    drawStatusLine();

    const float detailsHeight = ImGui::GetTextLineHeightWithSpacing() * 8.0f;
    const float tableHeight = std::max(100.0f, ImGui::GetContentRegionAvail().y - detailsHeight);
    drawTable(tableHeight);
    drawDetails();

    ImGui::End();
    drawSettingsPopup();
}

// --- Données ---------------------------------------------------------------------------------

void MainView::pullSnapshot() {
    auto snapshot = repository_.takeSnapshot();
    if (!snapshot) return;

    rows_.clear();
    rows_.reserve(snapshot->programs.size());
    for (InstalledProgram& p : snapshot->programs) {
        Row row;
        row.name = str::toUtf8(p.name);
        row.publisher = str::toUtf8(p.publisher);
        row.version = str::toUtf8(p.version);
        row.installDate = str::toUtf8(p.installDate);
        row.size = formatSize(p.estimatedSizeKb);
        row.location = str::toUtf8(p.installLocation);
        row.uninstall = str::toUtf8(p.uninstallString);
        row.quiet = str::toUtf8(p.quietUninstallString);
        row.registryOrPackage = str::toUtf8(p.source == ProgramSource::Store ? p.packageFullName : p.registryPath);
        row.searchKey = str::toLower(p.name + L"\n" + p.publisher);
        row.program = std::move(p);
        rows_.push_back(std::move(row));
    }

    warnings_.clear();
    for (const std::wstring& w : snapshot->warnings) warnings_.push_back(str::toUtf8(w));
    elapsedMs_ = snapshot->elapsedMs;
    complete_ = snapshot->complete;
    needsRebuild_ = true;  // la sélection est conservée : elle est retrouvée par son identifiant
}

int MainView::compareRows(const Row& a, const Row& b) const {
    const InstalledProgram& pa = a.program;
    const InstalledProgram& pb = b.program;
    int c = 0;
    switch (sortColumn_) {
        case ColPublisher: c = str::compareNoCase(pa.publisher, pb.publisher); break;
        case ColVersion: c = str::compareNoCase(pa.version, pb.version); break;  // texte (tri naturel : plus tard)
        case ColSize: c = (pa.estimatedSizeKb > pb.estimatedSizeKb) - (pa.estimatedSizeKb < pb.estimatedSizeKb); break;
        case ColDate: c = str::compareNoCase(pa.installDate, pb.installDate); break;  // AAAA-MM-JJ : tri texte OK
        case ColSource: c = static_cast<int>(pa.source) - static_cast<int>(pb.source); break;
        case ColName: break;
    }
    if (c == 0) c = str::compareNoCase(pa.name, pb.name);  // départage les égalités par le nom
    return c;
}

void MainView::rebuildView() {
    view_.clear();
    for (std::size_t i = 0; i < rows_.size(); ++i) {
        const InstalledProgram& p = rows_[i].program;
        if (!showUpdates_ && p.isUpdate) continue;
        if (!showSystem_ && p.isSystemComponent) continue;
        if (!queryLower_.empty() && rows_[i].searchKey.find(queryLower_) == std::wstring::npos) continue;
        view_.push_back(i);
    }
    needsRebuild_ = false;
    sortView();
}

void MainView::sortView() {
    std::stable_sort(view_.begin(), view_.end(), [this](std::size_t a, std::size_t b) {
        const int c = compareRows(rows_[a], rows_[b]);
        return sortAscending_ ? c < 0 : c > 0;
    });
    needsSort_ = false;
}

const MainView::Row* MainView::selectedRow() const {
    if (selectedId_.empty()) return nullptr;
    const auto it = std::find_if(rows_.begin(), rows_.end(),
                                 [this](const Row& r) { return r.program.id == selectedId_; });
    return it == rows_.end() ? nullptr : &*it;
}

// --- Interface -------------------------------------------------------------------------------

void MainView::drawToolbar() {
    ImGui::BeginDisabled(repository_.isLoading());  // évite de relancer un scan pendant un scan
    if (ImGui::Button(tr(Key::Refresh))) repository_.refreshAsync();
    ImGui::EndDisabled();

    ImGui::SameLine();
    ImGui::SetNextItemWidth(ImGui::GetFontSize() * 18.0f);
    if (ImGui::InputTextWithHint("##search", tr(Key::SearchHint), queryBuffer_.data(), queryBuffer_.size())) {
        queryLower_ = str::toLower(str::fromUtf8(queryBuffer_.data()));
        needsRebuild_ = true;
    }

    ImGui::SameLine();
    if (ImGui::Checkbox(tr(Key::ShowUpdates), &showUpdates_)) needsRebuild_ = true;
    ImGui::SameLine();
    if (ImGui::Checkbox(tr(Key::ShowSystem), &showSystem_)) needsRebuild_ = true;

    ImGui::SameLine();
    if (ImGui::Button(tr(Key::Settings))) openSettings_ = true;
}

void MainView::drawStatusLine() {
    ImGui::Text(tr(Key::StatusCount), view_.size(), rows_.size());  // le format vient de NOS traductions
    if (repository_.isLoading()) {
        static const char kSpinner[] = "|/-\\";
        ImGui::SameLine();
        ImGui::TextDisabled("%s %c", tr(Key::Loading), kSpinner[static_cast<int>(ImGui::GetTime() * 8.0) & 3]);
    } else if (complete_) {
        ImGui::SameLine();
        ImGui::TextDisabled(tr(Key::LoadedIn), elapsedMs_);
    }
    if (!warnings_.empty()) {
        ImGui::SameLine();
        ImGui::TextColored(ImVec4(1.0f, 0.7f, 0.2f, 1.0f), tr(Key::WarningsCount), warnings_.size());
        if (ImGui::IsItemHovered()) {
            ImGui::BeginTooltip();
            for (const std::string& w : warnings_) ImGui::TextUnformatted(w.c_str());
            ImGui::EndTooltip();
        }
    }
}

void MainView::drawTable(float height) {
    const ImGuiTableFlags flags = ImGuiTableFlags_Resizable | ImGuiTableFlags_Reorderable |
                                  ImGuiTableFlags_Hideable | ImGuiTableFlags_Sortable |
                                  ImGuiTableFlags_RowBg | ImGuiTableFlags_BordersV |
                                  ImGuiTableFlags_ScrollY | ImGuiTableFlags_SizingStretchProp;
    if (!ImGui::BeginTable("##programs", 6, flags, ImVec2(0.0f, height))) return;

    ImGui::TableSetupScrollFreeze(0, 1);  // l'en-tête reste visible quand on fait défiler
    ImGui::TableSetupColumn(tr(Key::ColName), ImGuiTableColumnFlags_DefaultSort, 4.0f, ColName);
    ImGui::TableSetupColumn(tr(Key::ColPublisher), 0, 2.5f, ColPublisher);
    ImGui::TableSetupColumn(tr(Key::ColVersion), 0, 1.2f, ColVersion);
    ImGui::TableSetupColumn(tr(Key::ColSize), ImGuiTableColumnFlags_PreferSortDescending, 1.0f, ColSize);
    ImGui::TableSetupColumn(tr(Key::ColDate), ImGuiTableColumnFlags_PreferSortDescending, 1.2f, ColDate);
    ImGui::TableSetupColumn(tr(Key::ColSource), 0, 1.8f, ColSource);
    ImGui::TableHeadersRow();

    // L'utilisateur a cliqué sur un en-tête : on mémorise la colonne et le sens, puis on retrie.
    if (ImGuiTableSortSpecs* specs = ImGui::TableGetSortSpecs()) {
        if (specs->SpecsDirty) {
            if (specs->SpecsCount > 0) {
                sortColumn_ = static_cast<ColumnId>(specs->Specs[0].ColumnUserID);
                sortAscending_ = specs->Specs[0].SortDirection == ImGuiSortDirection_Ascending;
            }
            needsSort_ = true;
            specs->SpecsDirty = false;
        }
    }
    if (needsRebuild_) rebuildView();
    else if (needsSort_) sortView();

    // ImGuiListClipper : ne dessine QUE les lignes visibles à l'écran (même avec 5000 lignes).
    ImGuiListClipper clipper;
    clipper.Begin(static_cast<int>(view_.size()));
    while (clipper.Step()) {
        for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; ++i) {
            const Row& row = rows_[view_[static_cast<std::size_t>(i)]];
            ImGui::PushID(i);  // deux programmes peuvent porter le même nom : ID distinct par ligne
            ImGui::TableNextRow();

            ImGui::TableNextColumn();
            const bool selected = row.program.id == selectedId_;
            if (ImGui::Selectable(row.name.c_str(), selected, ImGuiSelectableFlags_SpanAllColumns))
                selectedId_ = row.program.id;
            ImGui::TableNextColumn();
            ImGui::TextUnformatted(row.publisher.c_str());
            ImGui::TableNextColumn();
            ImGui::TextUnformatted(row.version.c_str());
            ImGui::TableNextColumn();
            ImGui::TextUnformatted(row.size.c_str());
            ImGui::TableNextColumn();
            ImGui::TextUnformatted(row.installDate.c_str());
            ImGui::TableNextColumn();
            ImGui::TextUnformatted(sourceLabel(row.program.source));

            ImGui::PopID();
        }
    }
    ImGui::EndTable();
}

void MainView::drawDetails() {
    ImGui::Separator();
    ImGui::BeginChild("##details", ImVec2(0.0f, 0.0f));
    if (const Row* row = selectedRow()) {
        ImGui::TextUnformatted(row->name.c_str());
        field(tr(Key::ColPublisher), row->publisher);
        field(tr(Key::ColVersion), row->version);
        field(tr(Key::DetailLocation), row->location);
        field(tr(Key::DetailUninstall), row->uninstall);
        field(tr(Key::DetailQuiet), row->quiet);
        field(row->program.source == ProgramSource::Store ? tr(Key::DetailPackage) : tr(Key::DetailKey),
              row->registryOrPackage);
    } else {
        ImGui::TextDisabled("%s", tr(Key::NoSelection));
    }
    ImGui::EndChild();
}

void MainView::drawSettingsPopup() {
    // "###settings" : l'ID du popup reste stable même si le titre change avec la langue.
    const std::string title = std::string(tr(Key::Settings)) + "###settings";
    if (openSettings_) {
        ImGui::OpenPopup(title.c_str());
        openSettings_ = false;
    }

    ImGui::SetNextWindowPos(ImGui::GetMainViewport()->GetCenter(), ImGuiCond_Appearing, ImVec2(0.5f, 0.5f));
    if (!ImGui::BeginPopupModal(title.c_str(), nullptr, ImGuiWindowFlags_AlwaysAutoResize)) return;

    ImGui::TextUnformatted(tr(Key::Language));

    // Valeur affichée dans le sélecteur
    const bool isAuto = settings_.language == "auto";
    std::string preview = tr(Key::LanguageAuto);
    for (int i = 0; i < static_cast<int>(i18n::Lang::Count_); ++i) {
        const auto& info = i18n::languageInfo(static_cast<i18n::Lang>(i));
        if (!isAuto && settings_.language == info.code) preview = info.nativeName;
    }

    ImGui::SetNextItemWidth(ImGui::GetFontSize() * 16.0f);
    if (ImGui::BeginCombo("##language", preview.c_str())) {
        const auto choose = [this](const std::string& code) {
            settings_.language = code;
            i18n::setLanguageSetting(code);
            settings_.save();  // si l'écriture échoue, le choix reste valable pour cette session
        };
        if (ImGui::Selectable(tr(Key::LanguageAuto), isAuto)) choose("auto");
        for (int i = 0; i < static_cast<int>(i18n::Lang::Count_); ++i) {
            const auto& info = i18n::languageInfo(static_cast<i18n::Lang>(i));
            if (ImGui::Selectable(info.nativeName, !isAuto && settings_.language == info.code)) choose(info.code);
        }
        ImGui::EndCombo();
    }

    ImGui::Separator();
    ImGui::TextWrapped("%s", tr(Key::AboutText));
    ImGui::Spacing();
    if (ImGui::Button(tr(Key::Close))) ImGui::CloseCurrentPopup();
    ImGui::EndPopup();
}

}  // namespace sz
