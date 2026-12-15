// File: shared/shared_config.hpp
// Shared-memory contract between the SteamVR driver (C++) and the settings GUI (C#, SharedConfig.cs).
// Layout and size are part of the IPC contract: change both sides together and bump the memory name.
#pragma once
#include <cstdint>

#ifdef ROY_SMOOTHER_OWNER
constexpr wchar_t kSharedMemoryName[] = L"Local\\RoyFingerSmootherPublicPreviewConfigV1";
#elif defined(_WIN32) && defined(ROY_SMOOTHER_PREVIEW)
constexpr wchar_t kSharedMemoryName[] = L"Local\\RoyFingerSmootherPreviewConfigV1";
#else
constexpr wchar_t kSharedMemoryName[] = L"Local\\RoyFingerSmootherConfigV1";
#endif
constexpr uint32_t kSharedMagic = 0x46534D31;  // "FSM1"

#pragma pack(push, 4)
struct FingerParamBlock {
    uint32_t enabled;     // 0 or 1
    float minCutoff;      // 1-Euro filter cutoff at low speed [Hz] (lower = smoother)
    float beta;           // speed coefficient (higher = follows fast motion with less lag)
    float dCutoff;        // cutoff of the derivative (speed) filter [Hz], usually 1.0
    float deadzoneDeg;    // backlash deadzone on the input [deg]; small oscillations below this are ignored
};

// Index: 0=thumb, 1=index, 2=middle, 3=ring, 4=pinky, 5=aux bones (on/off only; aux uses its finger's params)
struct HandConfigBlock {
    FingerParamBlock fingers[6];
};

// Offset 0..255 (GUI -> Driver)
// configRevision is a seqlock: odd = being written, even = stable
struct SharedConfigPayload {
    uint32_t magic;           // offset 0..3   (kSharedMagic)
    uint32_t masterEnabled;   // offset 4..7   (0 or 1)
    uint32_t linkLeftRight;   // offset 8..11  (1 = apply left-hand settings to both hands)
    uint32_t configRevision;  // offset 12..15 (Seqlock: even=stable, odd=writing)
    HandConfigBlock left;     // offset 16..135
    HandConfigBlock right;    // offset 136..255
};

// Offset 256..267 (Driver -> GUI)
struct DriverStatusBlock {
    uint32_t driverHeartbeat;      // offset 256..259
    uint32_t skeletonHookHits;     // offset 260..263
    uint32_t hookedInterfaceMask;  // offset 264..267 (bit0=IVRDriverInput_003, bit1=_004, bit2=_005)
};

struct SharedMemoryBlock {
    SharedConfigPayload payload;  // offset 0..255
    DriverStatusBlock status;     // offset 256..267
};
#pragma pack(pop)

static_assert(sizeof(FingerParamBlock) == 20, "FingerParamBlock size mismatch");
static_assert(sizeof(HandConfigBlock) == 120, "HandConfigBlock size mismatch");
static_assert(sizeof(SharedConfigPayload) == 256, "SharedConfigPayload size mismatch");
static_assert(sizeof(DriverStatusBlock) == 12, "DriverStatusBlock size mismatch");
static_assert(sizeof(SharedMemoryBlock) == 268, "SharedMemoryBlock size mismatch");
