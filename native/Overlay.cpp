#include "Overlay.hpp"
#include <d3dcompiler.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <cwchar>
#include <memory>
#include <new>

namespace
{
template <typename T>
class Com
{
    T *value = nullptr;
public:
    Com() = default;
    Com(const Com &) = delete;
    Com &operator=(const Com &) = delete;
    ~Com() { Reset(); }
    T *Get() const { return value; }
    T *operator->() const { return value; }
    explicit operator bool() const { return value != nullptr; }
    T **Out() { Reset(); return &value; }
    void Reset() { if (value) value->Release(); value = nullptr; }
};

constexpr int MaxWidth = 560;
constexpr int MaxHeight = 800;
constexpr uint32_t OutlineRgb = 0x07090e;
constexpr uint32_t GraphRgb = 0x7bb6ff;
constexpr char Shaders[] = R"(
struct Vertex { float4 position : SV_Position; float2 uv : TEXCOORD0; };
Vertex vertex(uint index : SV_VertexID)
{
    float2 p = float2((index << 1) & 2, index & 2);
    Vertex v;
    v.position = float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
    v.uv = p;
    return v;
}
Texture2D image : register(t0);
SamplerState sampling : register(s0);
float4 pixel(Vertex v) : SV_Target { return image.Sample(sampling, v.uv); }
)";

struct Snapshot
{
    LONG sequence = -1;
    int visible = 0, opacity = 0, font = 14, length = 0, historyCount = 0;
    float x = 0, y = 0;
    OverlayPalette palette = {0x191b23, 0xf0f3fa, 0x7bb6ff, 0x9ac4ff, 0x8de0bd};
    wchar_t text[701] = {};
    float history[64] = {};
    bool styled = false;
    int gradient = 0;
    int fontWeight = FW_MEDIUM;
    bool groupedColors = false;
    int extremaLayout = 0;
    bool columnHeaders = false;
    int expandedRows = -1;
    int compactWidth = 0;
    uint32_t rowColors[29] = {};
    wchar_t labelFont[32] = L"Consolas", numberFont[32] = L"Consolas";
};

class LowFrameWindow
{
    static constexpr int Capacity = 180;
    struct Frame { float milliseconds; ULONGLONG tick; };
    Frame frames[Capacity];
    int count = 0, next = 0;
public:
    void Reset() { count = next = 0; }

    void Add(float milliseconds, ULONGLONG now)
    {
        frames[next] = {milliseconds, now};
        next = (next + 1) % Capacity;
        count = std::min(Capacity, count + 1);
    }

    float Value(ULONGLONG now) const
    {
        int recent = 0;
        float slowest = 0, secondSlowest = 0;
        for (int i = 0; i < count; ++i)
        {
            if (now - frames[i].tick > 10000) continue;
            ++recent;
            const float milliseconds = frames[i].milliseconds;
            if (milliseconds > slowest)
            {
                secondSlowest = slowest;
                slowest = milliseconds;
            }
            else if (milliseconds > secondSlowest)
                secondSlowest = milliseconds;
        }
        // With at most 180 samples, the slowest ceiling 1% contains at most two intervals.
        return recent < 100 ? 0 : recent == 100 ? 1000.0f / slowest : 2000.0f / (slowest + secondSlowest);
    }
};

class Channel
{
    HANDLE map = nullptr;
    SharedOverlay *view = nullptr;
    ULONGLONG nextOpen = 0;
    ULONGLONG nextHeartbeat = 0;
    ULONGLONG nextTiming = 0;
    LARGE_INTEGER previousFrame = {};
    IDXGISwapChain *previousChain = nullptr;
    float times[48] = {};
    int nextFrame = 0, frameCount = 0;
    LONG64 lowFpsRequest = 0;
    std::unique_ptr<LowFrameWindow> lowFrames;
public:
    ~Channel() { if (view) UnmapViewOfFile(view); if (map) CloseHandle(map); }

    void Drawn() { InterlockedIncrement(&view->drawn); }

    void Record(IDXGISwapChain *chain, ULONGLONG now)
    {
        LARGE_INTEGER clock, frequency;
        if (!QueryPerformanceCounter(&clock) || !QueryPerformanceFrequency(&frequency)) return;
        const LONG64 request = view->lowFpsRequestUntil > static_cast<LONG64>(now) ? view->lowFpsRequestId : 0;
        const bool requestChanged = request != lowFpsRequest;
        if (requestChanged)
        {
            lowFpsRequest = request;
            lowFrames.reset(request != 0 ? new (std::nothrow) LowFrameWindow : nullptr);
        }
        bool clearPublishedTiming = false;
        if (previousChain != chain || clock.QuadPart - previousFrame.QuadPart > frequency.QuadPart * 2)
        {
            previousChain = chain;
            clearPublishedTiming = frameCount > 0;
            nextFrame = frameCount = 0;
            if (lowFrames) lowFrames->Reset();
        }
        else if (clock.QuadPart > previousFrame.QuadPart)
        {
            const float milliseconds = static_cast<float>((clock.QuadPart - previousFrame.QuadPart) * 1000.0 / frequency.QuadPart);
            times[nextFrame] = milliseconds;
            nextFrame = (nextFrame + 1) % 48;
            frameCount = std::min(48, frameCount + 1);
            if (lowFrames && !requestChanged) lowFrames->Add(milliseconds, now);
        }
        previousFrame = clock;
        if (!clearPublishedTiming && (now < nextTiming || frameCount == 0)) return;
        nextTiming = clearPublishedTiming ? now : now + 150;
        InterlockedIncrement(&view->timingSequence);
        view->timingCount = frameCount;
        for (int i = 0; i < frameCount; ++i)
            view->timing[i] = times[(nextFrame + 48 - frameCount + i) % 48];
        if (lowFrames || view->lowFpsResponseId != 0)
        {
            view->lowFps = lowFrames ? lowFrames->Value(now) : 0;
            view->lowFpsResponseId = lowFrames ? request : 0;
        }
        InterlockedExchange64(&view->timingTick, clearPublishedTiming ? 0 : static_cast<LONG64>(now));
        InterlockedIncrement(&view->timingSequence);
    }

    bool Read(Snapshot &snapshot, IDXGISwapChain *chain, bool exclusive)
    {
        ULONGLONG now = GetTickCount64();
        if (!view && now >= nextOpen)
        {
            nextOpen = now + 500;
            wchar_t name[80];
            swprintf(name, sizeof(name) / sizeof(name[0]), L"Local\\HardwareMonitor.OSD.%lu", GetCurrentProcessId());
            map = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
            if (map) view = static_cast<SharedOverlay *>(MapViewOfFile(map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, 2048));
            if (map && !view) { CloseHandle(map); map = nullptr; }
        }
        if (!view || view->version != 1) return false;
        Record(chain, now);
        if (now >= nextHeartbeat || view->exclusive != static_cast<LONG>(exclusive))
        {
            InterlockedExchange(&view->exclusive, exclusive ? 1 : 0);
            InterlockedExchange64(&view->heartbeat, static_cast<LONG64>(now));
            nextHeartbeat = now + 250;
        }
        LONG sequence = view->sequence;
        if (sequence & 1) return false;
        MemoryBarrier();
        const LONG64 published = view->published;
        if (published <= 0 || now - static_cast<ULONGLONG>(published) >= 2500) return false;
        snapshot.sequence = sequence;
        snapshot.visible = view->visible;
        snapshot.opacity = std::clamp(view->opacity, 0, 100);
        snapshot.font = std::clamp(view->font, 10, 26);
        snapshot.x = std::isfinite(view->x) ? std::clamp(view->x, 0.0f, 1.0f) : 0;
        snapshot.y = std::isfinite(view->y) ? std::clamp(view->y, 0.0f, 1.0f) : 0;
        snapshot.length = std::clamp(view->textLength, 0, 700);
        snapshot.historyCount = std::clamp(view->historyCount, 0, 64);
        if (sequence != 0 && view->paletteSequence == sequence)
            snapshot.palette = view->palette;
        if (sequence != 0 && view->styleMagic == 0x37545953 && view->styleSequence == sequence)
        {
            snapshot.styled = true;
            snapshot.gradient = std::clamp(view->gradient, 0, 100);
            snapshot.groupedColors = view->colorSequence == sequence;
            if (view->extremaSequence == sequence)
                snapshot.extremaLayout = std::clamp(view->extremaLayout, 0, 2);
            snapshot.columnHeaders = view->columnSequence == sequence;
            const uint64_t placement = view->detailPlacement;
            if (static_cast<uint32_t>(placement >> 32) == static_cast<uint32_t>(sequence))
                snapshot.expandedRows = std::clamp(static_cast<int>(static_cast<uint32_t>(placement)), 0, 29);
            const uint64_t widthWord = view->compactWidthWord;
            if (static_cast<uint32_t>(widthWord >> 32) == static_cast<uint32_t>(sequence))
                snapshot.compactWidth = static_cast<int>(std::clamp(static_cast<uint32_t>(widthWord), 56u, static_cast<uint32_t>(MaxWidth)));
            const uint32_t fontWeightWord = view->fontWeightWord;
            if (fontWeightWord != 0 && (fontWeightWord >> 2) == (static_cast<uint32_t>(sequence) & 0x3fffffffu))
                snapshot.fontWeight = FW_NORMAL + static_cast<int>(fontWeightWord & 3u) * 100;
            std::memcpy(snapshot.rowColors, view->rowColors, sizeof(snapshot.rowColors));
            std::memcpy(snapshot.labelFont, view->labelFont, sizeof(snapshot.labelFont));
            std::memcpy(snapshot.numberFont, view->numberFont, sizeof(snapshot.numberFont));
            snapshot.labelFont[31] = snapshot.numberFont[31] = 0;
            snapshot.historyCount = 0;
        }
        std::memcpy(snapshot.text, view->text, snapshot.length * sizeof(wchar_t));
        std::memcpy(snapshot.history, view->history, snapshot.historyCount * sizeof(float));
        MemoryBarrier();
        return view->sequence == sequence;
    }
};

class Renderer
{
    Com<ID3D11Device> device;
    Com<ID3D11DeviceContext1> context;
    Com<ID3DDeviceContextState> cleanState;
    Com<ID3D11VertexShader> vs;
    Com<ID3D11PixelShader> ps;
    Com<ID3D11SamplerState> sampler;
    Com<ID3D11BlendState> blend;
    Com<ID3D11Texture2D> image;
    Com<ID3D11ShaderResourceView> view;
    int width = 0, height = 0, anchorWidth = 0, cachedFont = 0, cachedOpacity = -1;
    uint64_t cachedContent = 0;
    HDC dc = nullptr;
    HBITMAP dib = nullptr;
    HGDIOBJ originalBitmap = nullptr;
    uint32_t *pixels = nullptr;
    uint8_t coverageMask[MaxWidth * MaxHeight] = {};

    bool Initialize(ID3D11Device *active)
    {
        if (active == device.Get()) return context && cleanState && vs && ps && sampler && blend;
        view.Reset();
        image.Reset();
        context.Reset();
        cleanState.Reset();
        vs.Reset();
        ps.Reset();
        sampler.Reset();
        blend.Reset();
        width = height = 0;
        Com<ID3D11Device1> device1;
        device.Reset();
        active->AddRef();
        *device.Out() = active;
        if (FAILED(active->QueryInterface(__uuidof(ID3D11Device1), reinterpret_cast<void **>(device1.Out()))))
            return false;
        device1->GetImmediateContext1(context.Out());
        const D3D_FEATURE_LEVEL feature = active->GetFeatureLevel();
        if (feature < D3D_FEATURE_LEVEL_10_0 ||
            FAILED(device1->CreateDeviceContextState(0, &feature, 1, D3D11_SDK_VERSION,
                __uuidof(ID3D11Device), nullptr, cleanState.Out())))
            return false;

        using Compile = decltype(&D3DCompile);
        static const auto compile = []()
        {
            HMODULE dll = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            return dll ? reinterpret_cast<Compile>(GetProcAddress(dll, "D3DCompile")) : nullptr;
        }();
        if (!compile) return false;
        Com<ID3DBlob> bytecode;
        if (FAILED(compile(Shaders, sizeof(Shaders) - 1, "overlay", nullptr, nullptr, "vertex", "vs_4_0",
            0, 0, bytecode.Out(), nullptr))
            || FAILED(active->CreateVertexShader(bytecode->GetBufferPointer(), bytecode->GetBufferSize(), nullptr, vs.Out())))
            return false;
        if (FAILED(compile(Shaders, sizeof(Shaders) - 1, "overlay", nullptr, nullptr, "pixel", "ps_4_0",
            0, 0, bytecode.Out(), nullptr))
            || FAILED(active->CreatePixelShader(bytecode->GetBufferPointer(), bytecode->GetBufferSize(), nullptr, ps.Out())))
            return false;
        D3D11_SAMPLER_DESC sampling = {};
        sampling.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
        sampling.AddressU = sampling.AddressV = sampling.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampling.ComparisonFunc = D3D11_COMPARISON_NEVER;
        if (FAILED(active->CreateSamplerState(&sampling, sampler.Out()))) return false;
        D3D11_BLEND_DESC composite = {};
        auto &target = composite.RenderTarget[0];
        target.BlendEnable = TRUE;
        target.SrcBlend = D3D11_BLEND_ONE;
        target.DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
        target.BlendOp = D3D11_BLEND_OP_ADD;
        target.SrcBlendAlpha = D3D11_BLEND_ONE;
        target.DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
        target.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        target.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        return SUCCEEDED(active->CreateBlendState(&composite, blend.Out()));
    }

    static uint64_t ContentHash(const Snapshot &snapshot)
    {
        uint64_t hash = 14695981039346656037ull;
        auto append = [&hash](const void *data, size_t bytes)
        {
            auto current = static_cast<const unsigned char *>(data);
            for (size_t i = 0; i < bytes; ++i) hash = (hash ^ current[i]) * 1099511628211ull;
        };
        append(snapshot.text, snapshot.length * sizeof(wchar_t));
        append(snapshot.history, snapshot.historyCount * sizeof(float));
        append(&snapshot.palette, sizeof(snapshot.palette));
        append(&snapshot.styled, sizeof(snapshot.styled));
        append(&snapshot.gradient, sizeof(snapshot.gradient));
        append(&snapshot.groupedColors, sizeof(snapshot.groupedColors));
        append(&snapshot.extremaLayout, sizeof(snapshot.extremaLayout));
        append(&snapshot.columnHeaders, sizeof(snapshot.columnHeaders));
        append(&snapshot.expandedRows, sizeof(snapshot.expandedRows));
        append(&snapshot.compactWidth, sizeof(snapshot.compactWidth));
        append(&snapshot.fontWeight, sizeof(snapshot.fontWeight));
        append(snapshot.rowColors, sizeof(snapshot.rowColors));
        append(snapshot.labelFont, sizeof(snapshot.labelFont));
        append(snapshot.numberFont, sizeof(snapshot.numberFont));
        return hash;
    }

    bool Rasterize(const Snapshot &snapshot)
    {
        const auto hash = ContentHash(snapshot);
        if (view && cachedContent == hash && cachedFont == snapshot.font && cachedOpacity == snapshot.opacity) return true;
        int rows = static_cast<int>(std::count(snapshot.text, snapshot.text + snapshot.length, L'\n'));
        if (!rows || rows > 29) return false;
        const int rowHeight = snapshot.font + 7;
        if (!dc)
        {
            dc = CreateCompatibleDC(nullptr);
            if (!dc) return false;
            BITMAPINFO description = {};
            description.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            description.bmiHeader.biWidth = MaxWidth;
            description.bmiHeader.biHeight = -MaxHeight;
            description.bmiHeader.biPlanes = 1;
            description.bmiHeader.biBitCount = 32;
            dib = CreateDIBSection(dc, &description, DIB_RGB_COLORS, reinterpret_cast<void **>(&pixels), nullptr, 0);
            if (!dib || !pixels) return false;
            originalBitmap = SelectObject(dc, dib);
        }
        if (!pixels) return false;

        SetBkMode(dc, TRANSPARENT);
        const int faceWeight = snapshot.styled ? FW_NORMAL : snapshot.fontWeight;
        const int strokeWeight = snapshot.styled ? std::clamp((snapshot.fontWeight - FW_NORMAL) / 100, 0, 3) * 64 : 0;
        HFONT font = CreateFontW(-snapshot.font, 0, 0, 0, faceWeight, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY, DEFAULT_PITCH, snapshot.labelFont);
        if (!font) return false;
        HFONT numberFont = CreateFontW(-snapshot.font, 0, 0, 0, faceWeight, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY, DEFAULT_PITCH, snapshot.numberFont);
        if (!numberFont) { DeleteObject(font); return false; }
        HGDIOBJ oldFont = SelectObject(dc, font);
        const bool detailLayout = snapshot.expandedRows >= 0;
        const int desiredStats = detailLayout ? 16 + snapshot.font * 10 : 20 + snapshot.font * 12;
        const int reservedStats = snapshot.extremaLayout != 0 ? std::min(MaxWidth / 2, desiredStats) : 0;
        const auto statisticsStart = [&](const wchar_t *begin, const wchar_t *end)
        {
            constexpr wchar_t prefix[] = L"  MIN ";
            return snapshot.extremaLayout == 1 ? std::search(begin, end, prefix, prefix + 6) : end;
        };
        int measuredWidth = 0;
        const wchar_t *measureStart = snapshot.text;
        for (int row = 0; !detailLayout && row < rows; ++row)
        {
            const auto end = std::find(measureStart, snapshot.text + snapshot.length, L'\n');
            if (measureStart != end && *measureStart != L'~')
            {
                const auto separator = std::find(measureStart, end, L'\t');
                SIZE label = {}, value = {};
                SelectObject(dc, font);
                GetTextExtentPoint32W(dc, measureStart, static_cast<int>(separator - measureStart), &label);
                if (separator != end)
                {
                    SelectObject(dc, numberFont);
                    const auto stats = statisticsStart(separator + 1, end);
                    GetTextExtentPoint32W(dc, separator + 1, static_cast<int>(stats - separator - 1), &value);
                }
                measuredWidth = std::max(measuredWidth, static_cast<int>(label.cx + value.cx) + 40);
            }
            measureStart = end + 1;
        }
        SelectObject(dc, font);
        const int compactLimit = MaxWidth - reservedStats;
        const int compactWidth = detailLayout ? std::min(snapshot.compactWidth > 0 ? snapshot.compactWidth : 96 + snapshot.font * 9, compactLimit)
            : std::clamp(measuredWidth, std::min(115 + snapshot.font * 12, compactLimit), compactLimit);
        anchorWidth = compactWidth + reservedStats;
        const int panelWidth = compactWidth + (snapshot.extremaLayout == 1 ? reservedStats : 0);
        const int bodyTop = 10 + (snapshot.columnHeaders ? rowHeight : 0);
        const int panelHeight = std::min(MaxHeight, bodyTop + 10 + rows * rowHeight + (snapshot.historyCount > 1 ? 31 : 0));
        int labelRight[29];
        bool graphRow[29] = {};
        std::fill_n(labelRight, rows, panelWidth);
        std::memset(pixels, 0, MaxWidth * panelHeight * sizeof(uint32_t));
        const int currentRight = compactWidth - 10;
        const int maximumRight = currentRight + reservedStats / 2;
        const int minimumRight = panelWidth - 10;
        const auto rightAligned = [&](const wchar_t *value, int count, int left, int right, int top)
        {
            if (count <= 0 || right <= left) return right;
            SIZE size = {};
            GetTextExtentPoint32W(dc, value, count, &size);
            GLYPHMETRICS metric = {};
            MAT2 identity = {{0,1},{0,0},{0,0},{0,1}};
            int bearing = 0;
            if (GetGlyphOutlineW(dc, value[count - 1], GGO_METRICS, &metric, 0, nullptr, &identity) != GDI_ERROR)
                bearing = metric.gmCellIncX - metric.gmptGlyphOrigin.x - static_cast<int>(metric.gmBlackBoxX);
            const int x = right - size.cx + bearing;
            RECT clip = {left, top, right + 1, top + rowHeight};
            ExtTextOutW(dc, x, top, ETO_CLIPPED, &clip, value, count, nullptr);
            return x;
        };
        if (snapshot.columnHeaders)
        {
            SelectObject(dc, font);
            SetTextColor(dc, RGB(220,220,220));
            rightAligned(detailLayout ? L"\u5f53\u524d\u503c" : L"NOW", 3, 10, currentRight, 10);
            if (snapshot.extremaLayout == 1)
            {
                rightAligned(detailLayout ? L"\u6700\u5927\u503c" : L"MAX", 3, compactWidth, maximumRight, 10);
                rightAligned(detailLayout ? L"\u6700\u5c0f\u503c" : L"MIN", 3, maximumRight + 5, minimumRight, 10);
            }
        }
        const wchar_t *start = snapshot.text;
        for (int row = 0; row < rows; ++row)
        {
            const int top = bodyTop + row * rowHeight;
            const auto end = std::find(start, snapshot.text + snapshot.length, L'\n');
            if (start != end && *start == L'~')
            {
                graphRow[row] = true;
                HPEN graphPen = CreatePen(PS_SOLID, 1, RGB(0, 255, 255));
                HGDIOBJ oldPen = SelectObject(dc, graphPen ? graphPen : GetStockObject(WHITE_PEN));
                if (snapshot.styled)
                {
                    HPEN baseline = CreatePen(PS_SOLID,1,RGB(80,80,80));
                    SelectObject(dc, baseline ? baseline : GetStockObject(WHITE_PEN));
                    const int bottom = top + rowHeight - 3;
                    MoveToEx(dc,10,bottom,nullptr); LineTo(dc,compactWidth-10,bottom);
                    SelectObject(dc,graphPen ? graphPen : GetStockObject(WHITE_PEN));
                    if (baseline) DeleteObject(baseline);
                }
                bool connected = false;
                int samples = static_cast<int>(end - start - 1);
                for (int i = 0; i < samples; ++i)
                {
                    wchar_t level = start[i + 1];
                    if (level < L'A' || level > L'Z') { connected = false; continue; }
                    int x = 10 + i * (compactWidth - 21) / std::max(1, samples - 1);
                    int y = top + rowHeight - 3 - (level - L'A') * (rowHeight - 5) / 25;
                    if (connected) LineTo(dc, x, y);
                    SetPixelV(dc, x, y, RGB(255,255,255));
                    MoveToEx(dc, x, y, nullptr);
                    connected = true;
                }
                SelectObject(dc, oldPen);
                if (graphPen) DeleteObject(graphPen);
                start = end + 1;
                continue;
            }
            COLORREF mask = RGB(255, 255, 255);
            if (end - start >= 4 && std::wcsncmp(start, L"FPS ", 4) == 0) mask = RGB(255, 0, 0);
            else if (end - start >= 3 && start[0] == L' ' && start[1] == L' ')
            {
                if (start[2] == L'P') mask = RGB(0, 255, 0);
                if (start[2] == L'E') mask = RGB(0, 0, 255);
            }
            if (snapshot.styled) mask = RGB(255,255,255);
            SetTextColor(dc, mask);
            const auto separator = std::find(start, end, L'\t');
            const auto stats = separator == end ? end : statisticsStart(separator + 1, end);
            int count = separator != end ? static_cast<int>(stats - separator - 1) : 0;
            int valueX = currentRight;
            if (count > 0)
            {
                SelectObject(dc, numberFont);
                valueX = rightAligned(separator + 1, count, 10, currentRight, top);
            }
            if (stats != end)
            {
                SelectObject(dc, numberFont);
                constexpr wchar_t maxPrefix[] = L"  MAX ";
                const auto maximum = std::search(stats + 6, end, maxPrefix, maxPrefix + 6);
                if (snapshot.columnHeaders && maximum != end)
                {
                    rightAligned(maximum + 6, static_cast<int>(end - maximum - 6), compactWidth, maximumRight, top);
                    rightAligned(stats + 6, static_cast<int>(maximum - stats - 6), maximumRight + 5, minimumRight, top);
                }
                else
                {
                    RECT clip = {compactWidth, top, panelWidth - 9, top + rowHeight};
                    ExtTextOutW(dc, clip.left, top, ETO_CLIPPED, &clip, stats + 2, static_cast<int>(end - stats - 2), nullptr);
                }
            }
            SelectObject(dc, font);
            RECT clip = {10, top, count > 0 ? std::max(10,valueX-8) : compactWidth-10, top + rowHeight};
            labelRight[row] = clip.right;
            ExtTextOutW(dc, 10, clip.top, ETO_CLIPPED, &clip, start, static_cast<int>(separator-start), nullptr);
            start = end + 1;
        }
        SelectObject(dc, oldFont);
        DeleteObject(font);
        DeleteObject(numberFont);

        if (snapshot.historyCount > 1)
        {
            float ceiling = 33.3f;
            for (int i = 0; i < snapshot.historyCount; ++i)
                if (std::isfinite(snapshot.history[i])) ceiling = std::max(ceiling, std::min(100.0f, snapshot.history[i]));
            auto point = [&](int i) -> POINT
            {
                const float sample = std::isfinite(snapshot.history[i]) ? std::clamp(snapshot.history[i], 0.0f, ceiling) : 0.0f;
                return {10 + i * (panelWidth - 21) / (snapshot.historyCount - 1),
                    panelHeight - 10 - static_cast<LONG>(sample / ceiling * 25)};
            };
            HPEN graphPen = CreatePen(PS_SOLID, 1, RGB(0, 255, 255));
            HGDIOBJ pen = SelectObject(dc, graphPen ? graphPen : GetStockObject(WHITE_PEN));
            POINT first = point(0);
            MoveToEx(dc, first.x, first.y, nullptr);
            for (int i = 1; i < snapshot.historyCount; ++i)
            {
                POINT next = point(i);
                LineTo(dc, next.x, next.y);
            }
            SelectObject(dc, pen);
            if (graphPen) DeleteObject(graphPen);
        }
        GdiFlush();

        for (int y = 0; y < panelHeight; ++y)
        {
            for (int x = 0; x < panelWidth; ++x)
            {
                const int offset = y * MaxWidth + x;
                const uint32_t pixel = pixels[offset];
                coverageMask[offset] = static_cast<uint8_t>(std::max({(pixel >> 16) & 255, (pixel >> 8) & 255, pixel & 255}));
            }
        }

        const int backgroundAlpha = snapshot.opacity * 255 / 100;
        for (int y = 0; y < panelHeight; ++y)
        {
            const auto row = coverageMask + y * MaxWidth;
            const auto above = coverageMask + std::max(0, y - 1) * MaxWidth;
            const auto below = coverageMask + std::min(panelHeight - 1, y + 1) * MaxWidth;
            const auto aboveOuter = coverageMask + std::max(0, y - 2) * MaxWidth;
            const auto belowOuter = coverageMask + std::min(panelHeight - 1, y + 2) * MaxWidth;
            const int index = std::clamp((y - bodyTop) / rowHeight, 0, rows - 1);
            const bool thicken = strokeWeight > 0 && (y < bodyTop || !graphRow[index]);
            for (int x = 0; x < panelWidth; ++x)
            {
                uint32_t &pixel = pixels[y * MaxWidth + x];
                // White marks regular text, RGB marks highlighted text, and cyan marks the graph.
                const int r = (pixel >> 16) & 255, g = (pixel >> 8) & 255, b = pixel & 255;
                const int normal = std::min({r, g, b});
                const int baseCoverage = row[x];
                const int emphasis = baseCoverage - normal;
                const auto highlighted = r == 0 && g == b ? GraphRgb : r == baseCoverage ? snapshot.palette.accent :
                    g == baseCoverage ? snapshot.palette.performance : snapshot.palette.efficiency;
                const int left = std::max(0, x - 1), right = std::min(panelWidth - 1, x + 1);
                const int adjacent = std::max({row[left], row[x], row[right],
                    above[left], above[x], above[right], below[left], below[x], below[right]});
                int coverage = baseCoverage;
                int outlineSupport = adjacent;
                // Adjust the rasterized strokes directly so each step also affects single-weight faces.
                if (thicken && baseCoverage < 255)
                {
                    coverage += (adjacent - baseCoverage) * strokeWeight / 255;
                    const int outer = std::max({row[std::max(0, x - 2)], row[std::min(panelWidth - 1, x + 2)],
                        aboveOuter[x], belowOuter[x]});
                    outlineSupport = std::max(adjacent, outer * strokeWeight / 255);
                }
                const int outline = (outlineSupport - coverage) * 235 / 255;
                constexpr int radius = 12;
                int dx = std::max(0, radius - std::min(x, panelWidth - 1 - x));
                int dy = std::max(0, radius - std::min(y, panelHeight - 1 - y));
                const int cornerAlpha = std::clamp((radius * radius - dx * dx - dy * dy) * 12, 0, 255);
                const int rest = (255 - coverage - outline) * backgroundAlpha * cornerAlpha / (255 * 255);
                const int alpha = coverage + outline + rest;
                auto mix = [&](int shift)
                {
                    return (normal * ((snapshot.palette.text >> shift) & 255)
                        + emphasis * ((highlighted >> shift) & 255)
                        + outline * ((OutlineRgb >> shift) & 255)
                        + rest * ((snapshot.palette.background >> shift) & 255)) / 255;
                };
                const uint32_t rgb = (snapshot.columnHeaders && y < bodyTop) || (snapshot.groupedColors && x >= labelRight[index])
                    ? snapshot.palette.text : snapshot.rowColors[index];
                const uint32_t contour = ((rgb>>16)&255)*.2126f + ((rgb>>8)&255)*.7152f + (rgb&255)*.0722f < 75 ? 0xe5edf7 : OutlineRgb;
                float factor = 1.0f;
                if (snapshot.gradient != 0)
                {
                    const float position = std::clamp((y - bodyTop - index * rowHeight) / static_cast<float>(std::max(1,snapshot.font-1)), 0.0f, 1.0f);
                    const float ceiling = 255.0f / std::max(1u,std::max({(rgb >> 16)&255,(rgb >> 8)&255,rgb&255}));
                    factor = std::min(ceiling,1.0f + snapshot.gradient / 100.0f * (.35f - .8f * position));
                }
                auto styledMix = [&](int shift)
                {
                    int ink = std::clamp(static_cast<int>(((rgb >> shift) & 255) * factor + .5f), 0, 255);
                    return (coverage * ink + outline * ((contour >> shift) & 255)
                        + rest * ((snapshot.palette.background >> shift) & 255)) / 255;
                };
                const int red = snapshot.styled ? styledMix(16) : mix(16);
                const int green = snapshot.styled ? styledMix(8) : mix(8);
                const int blue = snapshot.styled ? styledMix(0) : mix(0);
                pixel = (static_cast<uint32_t>(alpha) << 24) | (red << 16) | (green << 8) | blue;
            }
        }

        if (!view || panelWidth != width || panelHeight != height)
        {
            D3D11_TEXTURE2D_DESC texture = {};
            texture.Width = panelWidth;
            texture.Height = panelHeight;
            texture.MipLevels = texture.ArraySize = texture.SampleDesc.Count = 1;
            texture.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            texture.Usage = D3D11_USAGE_DEFAULT;
            texture.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            view.Reset();
            if (FAILED(device->CreateTexture2D(&texture, nullptr, image.Out()))
                || FAILED(device->CreateShaderResourceView(image.Get(), nullptr, view.Out()))) return false;
            width = panelWidth;
            height = panelHeight;
        }
        context->UpdateSubresource(image.Get(), 0, nullptr, pixels, MaxWidth * sizeof(uint32_t), 0);
        cachedContent = hash;
        cachedFont = snapshot.font;
        cachedOpacity = snapshot.opacity;
        return true;
    }

public:
    ~Renderer()
    {
        if (originalBitmap) SelectObject(dc, originalBitmap);
        if (dib) DeleteObject(dib);
        if (dc) DeleteDC(dc);
    }

    bool Draw(IDXGISwapChain *chain, const Snapshot &snapshot)
    {
        Com<ID3D11Device> active;
        if (FAILED(chain->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void **>(active.Out()))) || !Initialize(active.Get()))
            return false;
        Com<ID3D11Texture2D> back;
        if (FAILED(chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void **>(back.Out())))) return false;
        D3D11_TEXTURE2D_DESC description = {};
        back->GetDesc(&description);
        Com<ID3D11RenderTargetView> target;
        if (FAILED(device->CreateRenderTargetView(back.Get(), nullptr, target.Out()))) return false;

        Com<ID3DDeviceContextState> prior;
        context->SwapDeviceContextState(cleanState.Get(), prior.Out());
        const bool drawn = Rasterize(snapshot);
        if (drawn)
        {
            const float w = static_cast<float>(std::min(description.Width, static_cast<UINT>(width)));
            const float h = static_cast<float>(std::min(description.Height, static_cast<UINT>(height)));
            const auto fullWidth = static_cast<UINT>(snapshot.expandedRows >= 0 ? anchorWidth : MaxWidth);
            const float placementWidth = snapshot.extremaLayout != 0
                ? static_cast<float>(std::min(description.Width, fullWidth)) : w;
            const auto fullHeight = static_cast<UINT>(std::max(height, 20 + (snapshot.expandedRows + 1) * (snapshot.font + 7)));
            const float placementHeight = snapshot.expandedRows >= 0
                ? static_cast<float>(std::min(description.Height, fullHeight)) : h;
            D3D11_VIEWPORT viewport = {snapshot.x * (description.Width - placementWidth),
                snapshot.y * (description.Height - placementHeight), w, h, 0, 1};
            auto targetPtr = target.Get();
            auto samplerPtr = sampler.Get();
            auto viewPtr = view.Get();
            context->RSSetViewports(1, &viewport);
            context->OMSetRenderTargets(1, &targetPtr, nullptr);
            context->OMSetBlendState(blend.Get(), nullptr, 0xffffffff);
            context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context->VSSetShader(vs.Get(), nullptr, 0);
            context->PSSetShader(ps.Get(), nullptr, 0);
            context->PSSetShaderResources(0, 1, &viewPtr);
            context->PSSetSamplers(0, 1, &samplerPtr);
            context->Draw(3, 0);
            ID3D11ShaderResourceView *empty = nullptr;
            context->PSSetShaderResources(0, 1, &empty);
            context->OMSetRenderTargets(0, nullptr, nullptr);
        }
        context->SwapDeviceContextState(prior.Get(), nullptr);
        return drawn;
    }
};

SRWLOCK drawLock = SRWLOCK_INIT;
Channel channel;
Renderer renderer;
}

void DrawOverlay(IDXGISwapChain *chain) noexcept
{
    if (!TryAcquireSRWLockExclusive(&drawLock)) return;
    DXGI_SWAP_CHAIN_DESC info = {};
    if (SUCCEEDED(chain->GetDesc(&info)) && info.OutputWindow)
    {
        HWND foreground = GetForegroundWindow();
        if (foreground && (foreground == info.OutputWindow || GetAncestor(info.OutputWindow, GA_ROOT) == foreground))
        {
            BOOL fullscreen = FALSE;
            if (SUCCEEDED(chain->GetFullscreenState(&fullscreen, nullptr)))
            {
                Snapshot snapshot;
                const bool exclusive = fullscreen == TRUE;
                if (channel.Read(snapshot, chain, exclusive) && exclusive && snapshot.visible && snapshot.length &&
                    renderer.Draw(chain, snapshot))
                    channel.Drawn();
            }
        }
    }
    ReleaseSRWLockExclusive(&drawLock);
}
