// Point d'entrée de SZ Uninstaller - étape 1 : lister les programmes installés.
#include <windows.h>

#include <exception>
#include <string>

#include "core/ProgramRepository.h"
#include "core/StringUtil.h"
#include "i18n/Localization.h"
#include "settings/Settings.h"
#include "ui/GraphicsWindow.h"
#include "ui/MainView.h"

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    try {
        sz::Settings settings = sz::Settings::load();
        sz::i18n::setLanguageSetting(settings.language);  // "auto" -> langue de Windows, sinon anglais

        // Ordre de déclaration = ordre de construction ; la destruction se fait à l'envers.
        // Le dépôt est créé AVANT la fenêtre et son scan démarre tout de suite : la liste se charge
        // pendant que la fenêtre et le GPU s'initialisent => démarrage perçu quasi instantané.
        sz::ProgramRepository repository;
        repository.refreshAsync();

        sz::GraphicsWindow window;
        if (!window.create(instance, sz::str::fromUtf8(sz::i18n::tr(sz::i18n::Key::AppTitle)).c_str(), 1100, 700)) {
            MessageBoxW(nullptr, L"Unable to create the window / Direct3D 11 device.", L"SZ Uninstaller",
                        MB_ICONERROR | MB_OK);
            return 1;
        }

        sz::MainView view(repository, settings);
        while (window.pollEvents()) {
            if (window.shouldSkipFrame()) continue;
            window.beginFrame();
            view.draw();
            window.endFrame();
        }
        return 0;
    } catch (const std::exception& e) {
        const std::wstring message = sz::str::fromUtf8(e.what());
        MessageBoxW(nullptr, message.c_str(), L"SZ Uninstaller - fatal error", MB_ICONERROR | MB_OK);
        return 2;
    }
}
