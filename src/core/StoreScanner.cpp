// IMPORTANT : <unknwn.h> avant les en-têtes winrt quand WIN32_LEAN_AND_MEAN est défini.
#include <unknwn.h>
#include <winrt/Windows.ApplicationModel.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Management.Deployment.h>

#include <format>
#include <string>

#include "core/StoreScanner.h"

namespace sz {
namespace {

namespace wa = winrt::Windows::ApplicationModel;
namespace wm = winrt::Windows::Management::Deployment;

std::wstring toWide(const winrt::hstring& h) { return std::wstring(h.c_str(), h.size()); }

// Certaines propriétés (DisplayName, InstalledPath...) lèvent une exception pour des paquets
// atypiques. On ne veut pas perdre le paquet entier pour autant : valeur vide en cas d'échec.
template <typename F>
std::wstring tryGet(F&& getter) {
    try {
        return toWide(getter());
    } catch (const winrt::hresult_error&) {
        return {};
    }
}

// Garde RAII : libère WinRT à la sortie de la fonction, quel que soit le chemin (return, exception).
struct ApartmentGuard {
    ~ApartmentGuard() { winrt::uninit_apartment(); }
};

}  // namespace

ScanReport scanStorePrograms(std::stop_token stop) {
    ScanReport report;

    try {
        // MTA : pas de boucle de messages nécessaire sur notre thread de travail.
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
    } catch (const winrt::hresult_error& e) {
        report.warnings.push_back(std::format(L"WinRT init failed: {}", std::wstring(e.message())));
        return report;
    }
    ApartmentGuard guard;

    try {
        wm::PackageManager manager;
        // Chaîne vide = tous les utilisateurs (nécessite l'élévation administrateur).
        for (const auto& package : manager.FindPackagesForUser(L"")) {
            if (stop.stop_requested()) break;
            try {
                // On ne liste que les vraies applications :
                //  - frameworks (VC++ runtime...), paquets de ressources/langue, bundles : techniques
                //  - signature "System" : composants de Windows, non désinstallables
                if (package.IsFramework() || package.IsResourcePackage() || package.IsBundle()) continue;
                if (package.SignatureKind() == wa::PackageSignatureKind::System) continue;

                const auto id = package.Id();
                InstalledProgram p;
                p.source = ProgramSource::Store;
                p.packageFullName = toWide(id.FullName());
                p.id = p.packageFullName;
                p.keyName = toWide(id.Name());

                // DisplayName vaut parfois "ms-resource:..." ou vide : on retombe sur le nom technique.
                p.name = tryGet([&] { return package.DisplayName(); });
                if (p.name.empty() || p.name.starts_with(L"ms-resource:")) p.name = p.keyName;

                p.publisher = tryGet([&] { return package.PublisherDisplayName(); });
                if (p.publisher.empty() || p.publisher.starts_with(L"ms-resource:"))
                    p.publisher = toWide(id.Publisher());

                const auto v = id.Version();
                p.version = std::format(L"{}.{}.{}.{}", v.Major, v.Minor, v.Build, v.Revision);
                p.installLocation = tryGet([&] { return package.InstalledPath(); });

                report.programs.push_back(std::move(p));
            } catch (const winrt::hresult_error& e) {
                report.warnings.push_back(std::format(L"Skipped a Store package: {}", std::wstring(e.message())));
            }
        }
    } catch (const winrt::hresult_error& e) {
        report.warnings.push_back(std::format(
            L"Store apps unavailable (administrator rights needed?): {}", std::wstring(e.message())));
    }
    return report;
}

}  // namespace sz
