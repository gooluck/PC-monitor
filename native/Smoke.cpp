#include "Overlay.hpp"
#include <cstdio>
#include <cwchar>
#include <cstring>

namespace
{
bool exiting = false;
bool toggle = false;
LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM key, LPARAM data)
{
    if (message == WM_CLOSE || (message == WM_KEYDOWN && key == VK_ESCAPE))
    {
        exiting = true;
        return 0;
    }
    if (message == WM_KEYDOWN && key == VK_F11) { toggle = true; return 0; }
    return DefWindowProcW(window, message, key, data);
}

struct TestChannel
{
    HANDLE mapping = nullptr;
    SharedOverlay *data = nullptr;
    explicit TestChannel(bool external)
    {
        if (external) return;
        wchar_t name[80];
        swprintf(name, sizeof(name) / sizeof(name[0]), L"Local\\HardwareMonitor.OSD.%lu", GetCurrentProcessId());
        mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 2048, name);
        if (mapping) data = static_cast<SharedOverlay *>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, 2048));
        if (!data) return;
        const wchar_t text[] = L"DX11 EXCLUSIVE TEST\nFPS\t60\nCPU POWER\t34.1 W\n~ABCDE..HIJKLMNOPQRSTUVWXYZABCD\n  MIN 24.0 W  MAX 64.0 W\n  P1\t50 C\n  E1\t41 C\n";
        data->opacity = 0;
        data->font = 20;
        data->x = .97f;
        data->y = .03f;
        data->textLength = sizeof(text) / sizeof(text[0]) - 1;
        std::memcpy(data->text, text, sizeof(text));
        data->visible = 1;
        data->palette = {0x191b23,0xf0f3fa,0x7bb6ff,0x9ac4ff,0x8de0bd};
        for (int i = 0; i < 29; ++i) data->rowColors[i] = i < 2 ? 0x88ccff : i < 5 ? 0xffbb77 : 0x99ddaa;
        std::wcscpy(data->labelFont, L"Segoe UI");
        std::wcscpy(data->numberFont, L"Consolas");
        data->styleMagic = 0x37545953;
        data->colorSequence = data->styleSequence = data->paletteSequence = data->sequence = 2;
        data->version = 1;
    }
    void ConnectExternal()
    {
        if (mapping) return;
        wchar_t name[80];
        swprintf(name, sizeof(name) / sizeof(name[0]), L"Local\\HardwareMonitor.OSD.%lu", GetCurrentProcessId());
        mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, name);
        if (mapping) data = static_cast<SharedOverlay *>(MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 2048));
    }
    ~TestChannel() { if (data) UnmapViewOfFile(data); if (mapping) CloseHandle(mapping); }
};
}

int main(int argc, char **argv)
{
    bool windowedProbe = argc > 1 && strcmp(argv[1], "--probe-windowed") == 0;
    bool automatic = windowedProbe || (argc > 1 && strcmp(argv[1], "--probe") == 0);
    bool flipProbe = windowedProbe && (argc <= 3 || strcmp(argv[3], "--blt") != 0);
    bool external = automatic && argc > 3 && strcmp(argv[3], "--external") == 0;
    bool transition = automatic && argc > 3
        && (!strcmp(argv[3], "--transition") || (argc > 4 && !strcmp(argv[4], "--transition")));
    bool expectLowFps = false;
    for (int i = 3; i < argc; ++i)
        if (!strcmp(argv[i], "--expect-low")) expectLowFps = true;
    if (automatic && argc > 2 && !std::freopen(argv[2], "w", stdout)) return 6;
    auto module = GetModuleHandleW(nullptr);
    WNDCLASSW options = {};
    options.style = CS_OWNDC;
    options.lpfnWndProc = WindowProc;
    options.hInstance = module;
    options.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));
    options.lpszClassName = L"MonitorDx11Smoke";
    RegisterClassW(&options);
    HWND window = CreateWindowW(options.lpszClassName, L"DX11 smoke test  |  F11 fullscreen  |  Escape exit",
        WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 960, 550, nullptr, nullptr, module, nullptr);
    if (!window) return 1;
    ShowWindow(window, SW_SHOW);
    SetForegroundWindow(window);
    SetFocus(window);
    TestChannel channel(external);
    std::printf("Test window created.\n");
    std::fflush(stdout);

    IDXGIFactory1 *factory = nullptr;
    HRESULT result = CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void **>(&factory));
    std::printf("CreateDXGIFactory1: 0x%08lx\n", result);
    std::fflush(stdout);
    if (FAILED(result)) return 2;
    factory->MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER);
    ID3D11Device *device = nullptr;
    ID3D11DeviceContext *context = nullptr;
    result = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context);
    std::printf("D3D11CreateDevice: 0x%08lx\n", result);
    std::fflush(stdout);
    if (FAILED(result)) return 3;
    DXGI_SWAP_CHAIN_DESC descriptor = {};
    descriptor.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    descriptor.SampleDesc.Count = 1;
    descriptor.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    descriptor.BufferCount = flipProbe ? 2 : 1;
    descriptor.OutputWindow = window;
    descriptor.Windowed = TRUE;
    descriptor.SwapEffect = flipProbe ? DXGI_SWAP_EFFECT_FLIP_DISCARD : DXGI_SWAP_EFFECT_DISCARD;
    descriptor.Flags = flipProbe ? 0 : DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;
    IDXGISwapChain *chain = nullptr;
    result = factory->CreateSwapChain(device, &descriptor, &chain);
    std::printf("CreateSwapChain: 0x%08lx\n", result);
    std::fflush(stdout);
    if (FAILED(result)) return 4;
    if (automatic && !windowedProbe)
    {
        IDXGIOutput *output = nullptr;
        HRESULT outputResult = chain->GetContainingOutput(&output);
        if (SUCCEEDED(outputResult) && output)
        {
            DXGI_OUTPUT_DESC info = {};
            if (SUCCEEDED(output->GetDesc(&info)))
                std::printf("Output: %ls; attached: %d; remote session: %d; foreground: %d\n",
                    info.DeviceName, info.AttachedToDesktop, GetSystemMetrics(SM_REMOTESESSION), GetForegroundWindow() == window);
        }
        result = chain->SetFullscreenState(TRUE, nullptr);
        std::printf("SetFullscreenState: 0x%08lx\n", result);
        std::fflush(stdout);
        if (output) output->Release();
    }
    auto start = GetTickCount64();
    BOOL exclusive = FALSE;
    bool observedExclusive = false;
    unsigned phase = 0;
    LONG drawsBeforeResize = 0, drawsAfterWindowed = 0;
    HRESULT windowedResult = E_PENDING, resizeResult = E_PENDING, restoreResult = E_PENDING;
    UINT fullscreenPresentCount = 0;
    unsigned successfulPresents = 0, occludedPresents = 0;
    while (!exiting && (!automatic || GetTickCount64() - start < (windowedProbe ? 9000 : transition ? 6600 : 4500)))
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        if (toggle)
        {
            toggle = false;
            chain->GetFullscreenState(&exclusive, nullptr);
            chain->SetFullscreenState(!exclusive, nullptr);
        }
        const auto elapsed = GetTickCount64() - start;
        if (transition && phase == 0 && elapsed >= 2100)
        {
            drawsBeforeResize = channel.data ? channel.data->drawn : 0;
            windowedResult = chain->SetFullscreenState(FALSE, nullptr);
            if (SUCCEEDED(windowedResult))
                resizeResult = chain->ResizeBuffers(0, 720, 405, DXGI_FORMAT_UNKNOWN, descriptor.Flags);
            ++phase;
        }
        if (transition && phase == 1 && elapsed >= 3700)
        {
            drawsAfterWindowed = channel.data ? channel.data->drawn : 0;
            restoreResult = chain->SetFullscreenState(TRUE, nullptr);
            ++phase;
        }
        if (SUCCEEDED(chain->GetFullscreenState(&exclusive, nullptr)) && exclusive) observedExclusive = true;
        ID3D11Texture2D *buffer = nullptr;
        if (SUCCEEDED(chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void **>(&buffer))))
        {
            ID3D11RenderTargetView *target = nullptr;
            if (SUCCEEDED(device->CreateRenderTargetView(buffer, nullptr, &target)))
            {
                const float values[] = {0.10f, 0.18f, 0.32f, 1.0f};
                context->ClearRenderTargetView(target, values);
                target->Release();
            }
            buffer->Release();
        }
        if (external) channel.ConnectExternal();
        else if (channel.data) InterlockedExchange64(&channel.data->published, static_cast<LONG64>(GetTickCount64()));
        auto present = chain->Present(1, 0);
        if (present == S_OK) ++successfulPresents;
        else if (present == DXGI_STATUS_OCCLUDED) ++occludedPresents;
        if (exclusive)
        {
            DXGI_FRAME_STATISTICS stats = {};
            if (SUCCEEDED(chain->GetFrameStatistics(&stats)) && stats.PresentCount > fullscreenPresentCount)
                fullscreenPresentCount = stats.PresentCount;
        }
        Sleep(12);
    }
    LONG rendered = channel.data ? channel.data->drawn : 0;
    LONG attached = channel.data && channel.data->heartbeat > 0;
    int timing = channel.data ? channel.data->timingCount : 0;
    bool live = channel.data && channel.data->textLength > 0
        && std::wcsstr(channel.data->text, L"GPU LOAD") && std::wcsstr(channel.data->text, L"FPS");
    const wchar_t lowLabel[] = L"1% LOW FPS\t";
    const wchar_t *low = live ? std::wcsstr(channel.data->text, lowLabel) : nullptr;
    double lowFps = low ? std::wcstod(low + (sizeof(lowLabel) / sizeof(*lowLabel) - 1), nullptr) : 0;
    std::printf("Attached: %ld; DXGI fullscreen: %d; Overlay draws: %ld; Frame samples: %d; Monitor labels: %d\n",
        attached, observedExclusive, rendered, timing, live);
    std::printf("DXGI fullscreen present count: %u\n", fullscreenPresentCount);
    std::printf("Successful presents: %u; occluded presents: %u\n", successfulPresents, occludedPresents);
    if (expectLowFps) std::printf("Live 1%% Low FPS: %.1f\n", lowFps);
    const bool transitioned = SUCCEEDED(windowedResult) && SUCCEEDED(resizeResult) && SUCCEEDED(restoreResult)
        && drawsBeforeResize > 0 && drawsAfterWindowed == drawsBeforeResize && rendered > drawsAfterWindowed;
    if (transition)
        std::printf("Windowed: 0x%08lx; ResizeBuffers: 0x%08lx; Restore fullscreen: 0x%08lx; Draws: %ld -> %ld -> %ld\n",
            windowedResult, resizeResult, restoreResult, drawsBeforeResize, drawsAfterWindowed, rendered);
    std::fflush(stdout);
    chain->SetFullscreenState(FALSE, nullptr);
    chain->Release();
    context->Release();
    device->Release();
    factory->Release();
    DestroyWindow(window);
    if (windowedProbe) return successfulPresents > 0 ? 0 : 5;
    return automatic && (!observedExclusive || rendered == 0 || timing == 0 || (external && !live)
        || (transition && !transitioned) || (expectLowFps && lowFps <= 0)) ? 5 : 0;
}
