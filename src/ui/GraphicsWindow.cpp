#include "ui/GraphicsWindow.h"

#include <imgui.h>
#include <imgui_impl_dx11.h>
#include <imgui_impl_win32.h>

#include <filesystem>

// Cette fonction est définie dans imgui_impl_win32.cpp mais volontairement non exposée par l'en-tête.
extern IMGUI_IMPL_API LRESULT ImGui_ImplWin32_WndProcHandler(HWND hWnd, UINT msg, WPARAM wParam, LPARAM lParam);

namespace sz {
namespace {
constexpr wchar_t kClassName[] = L"SZUninstallerWindow";
}

GraphicsWindow::~GraphicsWindow() {
    // Ordre inverse de la création : ImGui d'abord (il utilise le device), puis la fenêtre.
    if (imguiReady_) {
        ImGui_ImplDX11_Shutdown();
        ImGui_ImplWin32_Shutdown();
        ImGui::DestroyContext();
    }
    // Les ComPtr libèrent device/swapchain tout seuls en fin de destructeur.
    renderTarget_.Reset();
    swapChain_.Reset();
    context_.Reset();
    device_.Reset();
    if (hwnd_) DestroyWindow(hwnd_);
    if (classRegistered_) UnregisterClassW(kClassName, instance_);
}

bool GraphicsWindow::create(HINSTANCE instance, const wchar_t* title, int width, int height) {
    instance_ = instance;

    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.style = CS_CLASSDC;
    wc.lpfnWndProc = &GraphicsWindow::wndProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = kClassName;
    if (!RegisterClassExW(&wc)) return false;
    classRegistered_ = true;

    // La taille de départ est en pixels "96 dpi" : on la met à l'échelle de l'écran.
    const float systemScale = static_cast<float>(GetDpiForSystem()) / 96.0f;
    hwnd_ = CreateWindowExW(0, kClassName, title, WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT,
                            static_cast<int>(static_cast<float>(width) * systemScale),
                            static_cast<int>(static_cast<float>(height) * systemScale), nullptr, nullptr,
                            instance, this);  // 'this' arrive dans WM_NCCREATE (lpCreateParams)
    if (!hwnd_) return false;

    if (!createDevice()) return false;

    ShowWindow(hwnd_, SW_SHOWDEFAULT);
    UpdateWindow(hwnd_);

    setupImGui();
    return true;
}

bool GraphicsWindow::createDevice() {
    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 2;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferDesc.RefreshRate.Numerator = 60;
    sd.BufferDesc.RefreshRate.Denominator = 1;
    sd.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = hwnd_;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;

    const D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_0};
    D3D_FEATURE_LEVEL obtained{};

    HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, levels, 2,
                                               D3D11_SDK_VERSION, &sd, swapChain_.ReleaseAndGetAddressOf(),
                                               device_.ReleaseAndGetAddressOf(), &obtained,
                                               context_.ReleaseAndGetAddressOf());
    if (hr == DXGI_ERROR_UNSUPPORTED) {
        // Pas de GPU compatible (VM !) : repli sur le rasteriseur logiciel WARP. Plus lent mais fiable.
        hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, levels, 2,
                                           D3D11_SDK_VERSION, &sd, swapChain_.ReleaseAndGetAddressOf(),
                                           device_.ReleaseAndGetAddressOf(), &obtained,
                                           context_.ReleaseAndGetAddressOf());
    }
    if (FAILED(hr)) return false;
    return createRenderTarget();
}

bool GraphicsWindow::createRenderTarget() {
    Microsoft::WRL::ComPtr<ID3D11Texture2D> backBuffer;
    if (FAILED(swapChain_->GetBuffer(0, IID_PPV_ARGS(backBuffer.GetAddressOf())))) return false;
    return SUCCEEDED(device_->CreateRenderTargetView(backBuffer.Get(), nullptr,
                                                     renderTarget_.ReleaseAndGetAddressOf()));
}

void GraphicsWindow::setupImGui() {
    IMGUI_CHECKVERSION();
    ImGui::CreateContext();
    ImGuiIO& io = ImGui::GetIO();
    io.ConfigFlags |= ImGuiConfigFlags_NavEnableKeyboard;
    io.IniFilename = nullptr;  // pas de imgui.ini : on n'écrit rien sur le disque sans le dire
    io.LogFilename = nullptr;

    dpiScale_ = ImGui_ImplWin32_GetDpiScaleForHwnd(hwnd_);

    ImGui::StyleColorsDark();
    ImGuiStyle& style = ImGui::GetStyle();
    style.WindowRounding = 0.0f;
    style.FrameRounding = 4.0f;
    style.ScaleAllSizes(dpiScale_);

    // Police : Segoe UI (police système, rien à embarquer dans l'exe). Les polices ImGui sont en
    // pixels : on multiplie par le facteur DPI pour rester net sur les écrans haute résolution.
    // Limite connue : si la fenêtre change d'écran à DPI différent, la police n'est pas recalculée.
    wchar_t windowsDir[MAX_PATH]{};
    const UINT len = GetWindowsDirectoryW(windowsDir, MAX_PATH);
    bool fontLoaded = false;
    if (len > 0 && len < MAX_PATH) {
        const auto fontPath = std::filesystem::path(windowsDir) / L"Fonts" / L"segoeui.ttf";
        if (std::filesystem::exists(fontPath))
            fontLoaded = io.Fonts->AddFontFromFileTTF(fontPath.string().c_str(), 16.0f * dpiScale_) != nullptr;
    }
    if (!fontLoaded) {
        ImFontConfig cfg;
        cfg.SizePixels = 13.0f * dpiScale_;
        io.Fonts->AddFontDefault(&cfg);
    }

    ImGui_ImplWin32_Init(hwnd_);
    ImGui_ImplDX11_Init(device_.Get(), context_.Get());
    imguiReady_ = true;
}

bool GraphicsWindow::pollEvents() {
    MSG msg;
    while (PeekMessageW(&msg, nullptr, 0U, 0U, PM_REMOVE)) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
        if (msg.message == WM_QUIT) return false;
    }
    return true;
}

bool GraphicsWindow::shouldSkipFrame() {
    if (IsIconic(hwnd_)) {
        Sleep(20);
        return true;
    }
    // Fenêtre entièrement masquée par une autre : inutile de dessiner.
    if (occluded_ && swapChain_->Present(0, DXGI_PRESENT_TEST) == DXGI_STATUS_OCCLUDED) {
        Sleep(20);
        return true;
    }
    occluded_ = false;
    return false;
}

void GraphicsWindow::beginFrame() {
    if (pendingWidth_ != 0 && pendingHeight_ != 0) {
        renderTarget_.Reset();  // les buffers doivent être libérés avant ResizeBuffers
        swapChain_->ResizeBuffers(0, pendingWidth_, pendingHeight_, DXGI_FORMAT_UNKNOWN, 0);
        pendingWidth_ = pendingHeight_ = 0;
        createRenderTarget();
    }
    ImGui_ImplDX11_NewFrame();
    ImGui_ImplWin32_NewFrame();
    ImGui::NewFrame();
}

void GraphicsWindow::endFrame() {
    ImGui::Render();
    const float clear[4] = {0.08f, 0.08f, 0.09f, 1.0f};
    ID3D11RenderTargetView* targets[] = {renderTarget_.Get()};
    context_->OMSetRenderTargets(1, targets, nullptr);
    context_->ClearRenderTargetView(renderTarget_.Get(), clear);
    ImGui_ImplDX11_RenderDrawData(ImGui::GetDrawData());

    const HRESULT hr = swapChain_->Present(1, 0);  // 1 = synchronisé sur l'écran (vsync)
    occluded_ = (hr == DXGI_STATUS_OCCLUDED);
}

LRESULT CALLBACK GraphicsWindow::wndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    if (msg == WM_NCCREATE) {
        // On range le pointeur 'this' dans la fenêtre pour le retrouver à chaque message.
        const auto* cs = reinterpret_cast<const CREATESTRUCTW*>(lParam);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
    }
    if (ImGui_ImplWin32_WndProcHandler(hwnd, msg, wParam, lParam)) return TRUE;

    auto* self = reinterpret_cast<GraphicsWindow*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    switch (msg) {
        case WM_SIZE:
            if (self && self->swapChain_ && wParam != SIZE_MINIMIZED) {
                self->pendingWidth_ = LOWORD(lParam);
                self->pendingHeight_ = HIWORD(lParam);
            }
            return 0;
        case WM_DPICHANGED: {
            // Windows suggère une nouvelle taille/position adaptée au nouvel écran.
            const RECT* r = reinterpret_cast<const RECT*>(lParam);
            SetWindowPos(hwnd, nullptr, r->left, r->top, r->right - r->left, r->bottom - r->top,
                         SWP_NOZORDER | SWP_NOACTIVATE);
            return 0;
        }
        case WM_SYSCOMMAND:
            if ((wParam & 0xfff0) == SC_KEYMENU) return 0;  // désactive le menu Alt
            break;
        case WM_DESTROY:
            if (self) self->hwnd_ = nullptr;  // la fenêtre n'existe plus : le destructeur ne la détruira pas
            PostQuitMessage(0);
            return 0;
        default:
            break;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

}  // namespace sz
