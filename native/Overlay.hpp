#pragma once

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11_1.h>
#include <dxgi1_3.h>
#include <cstddef>
#include <cstdint>

struct OverlayPalette
{
    uint32_t background, text, accent, performance, efficiency;
};

struct SharedOverlay
{
    int version;
    volatile LONG sequence;
    int visible, opacity, font;
    float x, y;
    int textLength, historyCount;
    LONG paletteSequence;
    volatile LONG64 published;
    volatile LONG64 heartbeat;
    volatile LONG exclusive;
    volatile LONG drawn;
    wchar_t text[700];
    OverlayPalette palette;
    union
    {
        struct { char unused[20]; float history[64]; };
        struct
        {
            LONG styleSequence;
            int gradient;
            uint32_t rowColors[29];
            wchar_t labelFont[32], numberFont[32];
            uint32_t styleMagic;
            int extremaLayout;
            LONG extremaSequence;
            LONG colorSequence;
            LONG columnSequence;
            uint32_t fontWeightWord;
        };
    };
    volatile LONG timingSequence;
    int timingCount;
    volatile LONG64 timingTick;
    float timing[48];
    // The monitor leases a request. The response shares timingSequence with the frame samples.
    volatile LONG64 lowFpsRequestId, lowFpsRequestUntil;
    LONG64 lowFpsResponseId;
    float lowFps;
    uint64_t detailPlacement;
    uint64_t compactWidthWord;
};

static_assert(offsetof(SharedOverlay, text) == 64);
static_assert(offsetof(SharedOverlay, paletteSequence) == 36);
static_assert(offsetof(SharedOverlay, palette) == 1464);
static_assert(offsetof(SharedOverlay, history) == 1504);
static_assert(offsetof(SharedOverlay, timingSequence) == 1760);
static_assert(offsetof(SharedOverlay, styleSequence) == 1484);
static_assert(offsetof(SharedOverlay, rowColors) == 1492);
static_assert(offsetof(SharedOverlay, labelFont) == 1608);
static_assert(offsetof(SharedOverlay, numberFont) == 1672);
static_assert(offsetof(SharedOverlay, styleMagic) == 1736);
static_assert(offsetof(SharedOverlay, extremaLayout) == 1740);
static_assert(offsetof(SharedOverlay, extremaSequence) == 1744);
static_assert(offsetof(SharedOverlay, colorSequence) == 1748);
static_assert(offsetof(SharedOverlay, columnSequence) == 1752);
static_assert(offsetof(SharedOverlay, fontWeightWord) == 1756);
static_assert(offsetof(SharedOverlay, lowFpsRequestId) == 1968);
static_assert(offsetof(SharedOverlay, lowFpsRequestUntil) == 1976);
static_assert(offsetof(SharedOverlay, lowFpsResponseId) == 1984);
static_assert(offsetof(SharedOverlay, lowFps) == 1992);
static_assert(offsetof(SharedOverlay, detailPlacement) == 2000);
static_assert(offsetof(SharedOverlay, compactWidthWord) == 2008);
static_assert(sizeof(SharedOverlay) <= 2048);

void DrawOverlay(IDXGISwapChain *chain) noexcept;
