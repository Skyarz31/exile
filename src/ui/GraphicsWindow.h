#pragma once
#include <d3d11.h>
#include <dxgi.h>
#include <windows.h>
#include <wrl/client.h>  // Microsoft::WRL::ComPtr : smart pointer COM (RAII), équivalent de unique_ptr

namespace sz {

// "Couche plateforme" : fenêtre Win32 + Direct3D 11 + initialisation de Dear ImGui.
// Le reste de l'application ne connaît que pollEvents / beginFrame / endFrame.
class GraphicsWindow {
public:
    GraphicsWindow() = default;
    ~GraphicsWindow();
    GraphicsWindow(const GraphicsWindow&) = delete;
    GraphicsWindow& operator=(const GraphicsWindow&) = delete;

    bool create(HINSTANCE instance, const wchar_t* title, int width, int height);

    // Traite les messages Windows en attente. Retourne false quand l'utilisateur ferme la fenêtre.
    bool pollEvents();
    // true si on peut sauter cette image (fenêtre réduite/masquée) : économise CPU et GPU.
    bool shouldSkipFrame();

    void beginFrame();  // démarre une image ImGui
    void endFrame();    // dessine et affiche l'image

private:
    static LRESULT CALLBACK wndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

    bool createDevice();
    bool createRenderTarget();
    void setupImGui();

    HWND hwnd_ = nullptr;
    HINSTANCE instance_ = nullptr;
    bool classRegistered_ = false;
    bool imguiReady_ = false;
    bool occluded_ = false;
    float dpiScale_ = 1.0f;
    UINT pendingWidth_ = 0, pendingHeight_ = 0;  // redimensionnement reçu, appliqué à l'image suivante

    Microsoft::WRL::ComPtr<ID3D11Device> device_;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context_;
    Microsoft::WRL::ComPtr<IDXGISwapChain> swapChain_;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> renderTarget_;
};

}  // namespace sz
