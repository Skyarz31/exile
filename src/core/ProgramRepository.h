#pragma once
#include <atomic>
#include <mutex>
#include <optional>
#include <stop_token>
#include <string>
#include <thread>
#include <vector>

#include "core/InstalledProgram.h"

namespace sz {

// Photo de la liste à un instant donné, transmise du thread de travail au thread d'interface.
struct ProgramSnapshot {
    std::vector<InstalledProgram> programs;
    std::vector<std::wstring> warnings;
    bool complete = false;   // false = résultat partiel (registre seul, Store en cours)
    double elapsedMs = 0.0;
};

// Charge la liste des programmes dans un thread séparé, sans jamais bloquer l'interface.
//
// Principe de communication entre threads : le thread de travail ne touche JAMAIS à l'interface.
// Il dépose un ProgramSnapshot dans une "boîte aux lettres" protégée par un mutex ; l'interface
// vient la relever à chaque image avec takeSnapshot(). Simple et sans verrou long.
class ProgramRepository {
public:
    ProgramRepository() = default;
    ProgramRepository(const ProgramRepository&) = delete;
    ProgramRepository& operator=(const ProgramRepository&) = delete;

    // Lance un chargement en arrière-plan. Sans effet si un chargement est déjà en cours.
    void refreshAsync();

    bool isLoading() const noexcept { return loading_.load(); }

    // Retourne le dernier résultat déposé (et le retire de la boîte), ou nullopt s'il n'y en a pas.
    std::optional<ProgramSnapshot> takeSnapshot();

private:
    void run(std::stop_token stop);
    void publish(ProgramSnapshot snapshot);

    std::atomic<bool> loading_{false};
    std::mutex mutex_;
    std::optional<ProgramSnapshot> pending_;  // protégé par mutex_

    // DOIT rester le DERNIER membre : les membres sont détruits dans l'ordre inverse de leur
    // déclaration, donc le thread est arrêté et joint (jthread) pendant que mutex_ et pending_
    // existent encore.
    std::jthread worker_;
};

}  // namespace sz
