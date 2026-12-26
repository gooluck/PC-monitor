#include "Overlay.hpp"
#include <cwchar>

namespace
{
struct Hook
{
    void **slot;
    void *original;
};

SRWLOCK hookLock = SRWLOCK_INIT;
Hook hooks[128] = {};
size_t hookCount = 0;
thread_local bool presenting = false;

HMODULE SystemDxgi()
{
    static HMODULE system = []()
    {
        wchar_t path[MAX_PATH] = {};
        const UINT length = GetSystemDirectoryW(path, MAX_PATH);
        if (!length || length + 10 >= MAX_PATH) return static_cast<HMODULE>(nullptr);
        wcscat(path, L"\\dxgi.dll");
        return LoadLibraryW(path);
    }();
    return system;
}

template <typename Function>
Function SystemExport(const char *name)
{
    return reinterpret_cast<Function>(GetProcAddress(SystemDxgi(), name));
}

void **Slot(void *instance, size_t index) { return &(*static_cast<void ***>(instance))[index]; }

template <typename Function>
Function Original(void *instance, size_t index)
{
    void **slot = Slot(instance, index);
    AcquireSRWLockShared(&hookLock);
    Function function = nullptr;
    for (size_t i = 0; i < hookCount; ++i)
    {
        if (hooks[i].slot != slot) continue;
        function = reinterpret_cast<Function>(hooks[i].original);
        break;
    }
    ReleaseSRWLockShared(&hookLock);
    return function;
}

void Attach(void *instance, size_t index, void *replacement)
{
    void **slot = Slot(instance, index);
    AcquireSRWLockExclusive(&hookLock);
    if (*slot != replacement && hookCount < sizeof(hooks) / sizeof(hooks[0]))
    {
        DWORD originalProtection = 0;
        if (VirtualProtect(slot, sizeof(void *), PAGE_READWRITE, &originalProtection))
        {
            hooks[hookCount++] = {slot, InterlockedExchangePointer(slot, replacement)};
            DWORD ignored;
            VirtualProtect(slot, sizeof(void *), originalProtection, &ignored);
        }
    }
    ReleaseSRWLockExclusive(&hookLock);
}

HRESULT STDMETHODCALLTYPE Present(IDXGISwapChain *chain, UINT interval, UINT flags)
{
    using Fn = HRESULT (STDMETHODCALLTYPE *)(IDXGISwapChain *, UINT, UINT);
    auto original = Original<Fn>(chain, 8);
    if (!original) return DXGI_ERROR_INVALID_CALL;
    if (presenting || (flags & DXGI_PRESENT_TEST)) return original(chain, interval, flags);
    presenting = true;
    DrawOverlay(chain);
    HRESULT result = original(chain, interval, flags);
    presenting = false;
    return result;
}

HRESULT STDMETHODCALLTYPE Present1(IDXGISwapChain1 *chain, UINT interval, UINT flags, const DXGI_PRESENT_PARAMETERS *parameters)
{
    using Fn = HRESULT (STDMETHODCALLTYPE *)(IDXGISwapChain1 *, UINT, UINT, const DXGI_PRESENT_PARAMETERS *);
    auto original = Original<Fn>(chain, 22);
    if (!original) return DXGI_ERROR_INVALID_CALL;
    if (presenting || (flags & DXGI_PRESENT_TEST)) return original(chain, interval, flags, parameters);
    presenting = true;
    if (!parameters || (!parameters->DirtyRectsCount && !parameters->pScrollRect))
        DrawOverlay(chain);
    HRESULT result = original(chain, interval, flags, parameters);
    presenting = false;
    return result;
}

void ConnectSwapChain(IDXGISwapChain *chain)
{
    if (!chain) return;
    Attach(chain, 8, reinterpret_cast<void *>(Present));
    IDXGISwapChain1 *modern = nullptr;
    if (SUCCEEDED(chain->QueryInterface(__uuidof(IDXGISwapChain1), reinterpret_cast<void **>(&modern))))
    {
        Attach(modern, 8, reinterpret_cast<void *>(Present));
        Attach(modern, 22, reinterpret_cast<void *>(Present1));
        modern->Release();
    }
}

HRESULT STDMETHODCALLTYPE CreateSwapChain(IDXGIFactory *factory, IUnknown *device, DXGI_SWAP_CHAIN_DESC *desc, IDXGISwapChain **chain)
{
    using Fn = HRESULT (STDMETHODCALLTYPE *)(IDXGIFactory *, IUnknown *, DXGI_SWAP_CHAIN_DESC *, IDXGISwapChain **);
    auto original = Original<Fn>(factory, 10);
    if (!original) return DXGI_ERROR_INVALID_CALL;
    HRESULT result = original(factory, device, desc, chain);
    if (SUCCEEDED(result) && chain) ConnectSwapChain(*chain);
    return result;
}

HRESULT STDMETHODCALLTYPE CreateSwapChainForHwnd(IDXGIFactory2 *factory, IUnknown *device, HWND window,
    const DXGI_SWAP_CHAIN_DESC1 *desc, const DXGI_SWAP_CHAIN_FULLSCREEN_DESC *fullscreen,
    IDXGIOutput *output, IDXGISwapChain1 **chain)
{
    using Fn = HRESULT (STDMETHODCALLTYPE *)(IDXGIFactory2 *, IUnknown *, HWND, const DXGI_SWAP_CHAIN_DESC1 *,
        const DXGI_SWAP_CHAIN_FULLSCREEN_DESC *, IDXGIOutput *, IDXGISwapChain1 **);
    auto original = Original<Fn>(factory, 15);
    if (!original) return DXGI_ERROR_INVALID_CALL;
    HRESULT result = original(factory, device, window, desc, fullscreen, output, chain);
    if (SUCCEEDED(result) && chain) ConnectSwapChain(*chain);
    return result;
}

void ConnectFactory(void *factory)
{
    if (!factory) return;
    static const bool resident = []()
    {
        HMODULE module = nullptr;
        return GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            reinterpret_cast<LPCWSTR>(&ConnectFactory), &module) != FALSE;
    }();
    if (!resident) return;
    auto unknown = static_cast<IUnknown *>(factory);
    IDXGIFactory *legacy = nullptr;
    if (SUCCEEDED(unknown->QueryInterface(__uuidof(IDXGIFactory), reinterpret_cast<void **>(&legacy))))
    {
        Attach(legacy, 10, reinterpret_cast<void *>(CreateSwapChain));
        legacy->Release();
    }
    IDXGIFactory2 *modern = nullptr;
    if (SUCCEEDED(unknown->QueryInterface(__uuidof(IDXGIFactory2), reinterpret_cast<void **>(&modern))))
    {
        Attach(modern, 10, reinterpret_cast<void *>(CreateSwapChain));
        Attach(modern, 15, reinterpret_cast<void *>(CreateSwapChainForHwnd));
        modern->Release();
    }
}
}

extern "C" HRESULT WINAPI CreateDXGIFactory(REFIID interfaceId, void **factory)
{
    using Fn = HRESULT (WINAPI *)(REFIID, void **);
    auto original = SystemExport<Fn>("CreateDXGIFactory");
    if (!original) return E_NOTIMPL;
    HRESULT result = original(interfaceId, factory);
    if (SUCCEEDED(result) && factory) ConnectFactory(*factory);
    return result;
}

extern "C" HRESULT WINAPI CreateDXGIFactory1(REFIID interfaceId, void **factory)
{
    using Fn = HRESULT (WINAPI *)(REFIID, void **);
    auto original = SystemExport<Fn>("CreateDXGIFactory1");
    if (!original) return E_NOTIMPL;
    HRESULT result = original(interfaceId, factory);
    if (SUCCEEDED(result) && factory) ConnectFactory(*factory);
    return result;
}

extern "C" HRESULT WINAPI CreateDXGIFactory2(UINT flags, REFIID interfaceId, void **factory)
{
    using Fn = HRESULT (WINAPI *)(UINT, REFIID, void **);
    auto original = SystemExport<Fn>("CreateDXGIFactory2");
    if (!original) return E_NOTIMPL;
    HRESULT result = original(flags, interfaceId, factory);
    if (SUCCEEDED(result) && factory) ConnectFactory(*factory);
    return result;
}

extern "C" HRESULT WINAPI DXGIGetDebugInterface1(UINT flags, REFIID interfaceId, void **result)
{
    using Fn = HRESULT (WINAPI *)(UINT, REFIID, void **);
    auto original = SystemExport<Fn>("DXGIGetDebugInterface1");
    return original ? original(flags, interfaceId, result) : E_NOTIMPL;
}

extern "C" HRESULT WINAPI DXGIDeclareAdapterRemovalSupport()
{
    using Fn = HRESULT (WINAPI *)();
    auto original = SystemExport<Fn>("DXGIDeclareAdapterRemovalSupport");
    return original ? original() : E_NOTIMPL;
}
