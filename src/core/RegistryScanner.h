#pragma once
#include "core/InstalledProgram.h"

namespace sz {

// Lit les clés "Uninstall" : HKLM (64 bits), HKLM\WOW6432Node (32 bits) et HKCU.
// LECTURE SEULE. Peut être appelée depuis n'importe quel thread.
ScanReport scanRegistryPrograms();

}  // namespace sz
