#include "core/ProgramRepository.h"

#include <algorithm>
#include <chrono>
#include <exception>
#include <iterator>

#include "core/RegistryScanner.h"
#include "core/StoreScanner.h"
#include "core/StringUtil.h"

namespace sz {
namespace {

void sortByName(std::vector<InstalledProgram>& programs) {
    std::stable_sort(programs.begin(), programs.end(), [](const InstalledProgram& a, const InstalledProgram& b) {
        return str::compareNoCase(a.name, b.name) < 0;
    });
}

}  // namespace

void ProgramRepository::refreshAsync() {
    // exchange est atomique : si loading_ valait déjà true, un autre chargement tourne -> on sort.
    if (loading_.exchange(true)) return;

    // Le chargement précédent est terminé (loading_ était false) : on récupère son thread.
    if (worker_.joinable()) worker_.join();

    worker_ = std::jthread([this](std::stop_token stop) { run(stop); });
}

std::optional<ProgramSnapshot> ProgramRepository::takeSnapshot() {
    const std::lock_guard lock(mutex_);  // verrou relâché automatiquement en sortie de fonction
    std::optional<ProgramSnapshot> result;
    result.swap(pending_);
    return result;
}

void ProgramRepository::publish(ProgramSnapshot snapshot) {
    const std::lock_guard lock(mutex_);
    pending_ = std::move(snapshot);  // remplace un éventuel snapshot pas encore consommé
}

void ProgramRepository::run(std::stop_token stop) {
    using Clock = std::chrono::steady_clock;
    const auto start = Clock::now();
    const auto elapsedMs = [&] { return std::chrono::duration<double, std::milli>(Clock::now() - start).count(); };

    ProgramSnapshot snapshot;
    try {
        // Phase 1 : le registre est quasi instantané -> la liste s'affiche tout de suite.
        ScanReport registry = scanRegistryPrograms();
        snapshot.programs = std::move(registry.programs);
        snapshot.warnings = std::move(registry.warnings);
        sortByName(snapshot.programs);
        snapshot.elapsedMs = elapsedMs();
        if (!stop.stop_requested()) publish(snapshot);  // copie : on continue à enrichir 'snapshot'

        // Phase 2 : les applications du Store sont plus lentes (WinRT) -> ajoutées ensuite.
        if (!stop.stop_requested()) {
            ScanReport store = scanStorePrograms(stop);
            snapshot.programs.insert(snapshot.programs.end(),
                                     std::make_move_iterator(store.programs.begin()),
                                     std::make_move_iterator(store.programs.end()));
            snapshot.warnings.insert(snapshot.warnings.end(),
                                     std::make_move_iterator(store.warnings.begin()),
                                     std::make_move_iterator(store.warnings.end()));
            sortByName(snapshot.programs);
        }
    } catch (const std::exception& e) {
        // Un thread ne doit jamais laisser fuiter une exception (std::terminate !).
        snapshot.warnings.push_back(L"Unexpected error: " + str::fromUtf8(e.what()));
    } catch (...) {
        snapshot.warnings.push_back(L"Unexpected unknown error");
    }

    snapshot.complete = true;
    snapshot.elapsedMs = elapsedMs();
    if (!stop.stop_requested()) publish(std::move(snapshot));
    loading_.store(false);
}

}  // namespace sz
