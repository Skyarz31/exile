#pragma once
#include <stop_token>

#include "core/InstalledProgram.h"

namespace sz {

// Liste les applications du Store (MSIX) via C++/WinRT. Doit tourner élevé (administrateur) pour
// voir les paquets de TOUS les utilisateurs ; sinon un avertissement est renvoyé et la liste est vide.
// Initialise COM/WinRT sur le thread appelant : à appeler depuis un thread de travail dédié.
// Le stop_token permet d'interrompre l'énumération (fermeture de l'application).
ScanReport scanStorePrograms(std::stop_token stop);

}  // namespace sz
