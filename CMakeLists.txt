cmake_minimum_required(VERSION 3.21)
project(SZUninstaller VERSION 0.1.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Runtime C statique (/MT) : pas de dépendance à vcruntime140.dll => un seul .exe.
# Doit être défini AVANT add_executable. Cohérent avec le triplet vcpkg x64-windows-static.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

# Dear ImGui (avec les backends Win32 + DirectX 11) installé par vcpkg (voir vcpkg.json)
find_package(imgui CONFIG REQUIRED)

add_executable(SZUninstaller WIN32
    src/main.cpp
    src/core/StringUtil.cpp
    src/core/RegistryKey.cpp
    src/core/RegistryScanner.cpp
    src/core/StoreScanner.cpp
    src/core/ProgramRepository.cpp
    src/i18n/Localization.cpp
    src/settings/Settings.cpp
    src/ui/GraphicsWindow.cpp
    src/ui/MainView.cpp
    # Le manifeste (droits administrateur, DPI, chemins longs) est fusionné dans l'exe.
    resources/app.manifest
)

target_include_directories(SZUninstaller PRIVATE src)

target_compile_definitions(SZUninstaller PRIVATE
    UNICODE _UNICODE          # API Win32 en version "W" (UTF-16) partout
    WIN32_LEAN_AND_MEAN       # n'inclut pas les en-têtes Windows rarement utiles
    NOMINMAX                  # évite les macros min/max qui cassent std::min/std::max
)

if(MSVC)
    target_compile_options(SZUninstaller PRIVATE
        /W4 /permissive- /utf-8 /EHsc /Zc:__cplusplus)
    # Le manifeste fourni contient déjà requestedExecutionLevel. Sans ceci, l'éditeur de liens
    # en ajoute un second (asInvoker) et la fusion échoue (erreur c1010001).
    target_link_options(SZUninstaller PRIVATE /MANIFESTUAC:NO)
endif()

target_link_libraries(SZUninstaller PRIVATE
    imgui::imgui
    d3d11 dxgi
    WindowsApp   # C++/WinRT : applications du Store (MSIX)
)
