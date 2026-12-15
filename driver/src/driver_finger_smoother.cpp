// File: driver/src/driver_finger_smoother.cpp
#ifdef _WIN32
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <MinHook.h>
#define ROY_EXPORT extern "C" __declspec(dllexport)
#else
#include <fcntl.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unistd.h>
#define ROY_EXPORT extern "C" __attribute__((visibility("default")))
#endif

#include <openvr_driver.h>
#include <nlohmann/json.hpp>

#include "shared_config.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <cctype>
#include <cerrno>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <map>
#include <mutex>
#include <string>
#include <thread>
#include <utility>

#if defined(_WIN32) && defined(ROY_SMOOTHER_PREVIEW)
#include "preview_alpha.hpp"
#ifdef ROY_SMOOTHER_OWNER
#include "owner_registration.hpp"
#endif
#endif

namespace {

constexpr float kPi = 3.14159265358979323846f;
constexpr float kRadToDeg = 180.0f / kPi;
constexpr uint32_t kHandBoneCount = 31;
constexpr int kMaxHookSlots = 3;  // IVRDriverInput_003, IVRDriverInput_004, IVRDriverInput_005

enum class HandSide {
    Unknown,
    Left,
    Right
};

const char* HandSideToString(HandSide side) {
    switch (side) {
        case HandSide::Left: return "Left";
        case HandSide::Right: return "Right";
        default: return "Unknown";
    }
}

void LogMsg(const char* msg) {
    if (vr::VRDriverLog()) {
        vr::VRDriverLog()->Log(msg);
    }
}

// -----------------------------------------------------------------------------
// Defaults & JSON loading
// -----------------------------------------------------------------------------
HandConfigBlock MakeDefaultHandConfig() {
    HandConfigBlock hand{};
    // Same values as the GUI's built-in "Strong" preset (PresetCatalog.StrongId), so the
    // correction is consistent even if SteamVR starts before the GUI has ever written config.json.
    // {enabled, minCutoff, beta, dCutoff, deadzoneDeg}
    hand.fingers[0] = {1, 1.2f, 0.5f, 1.0f, 0.3f};  // 0: Thumb
    hand.fingers[1] = {1, 0.5f, 0.3f, 0.8f, 0.6f};  // 1: Index
    hand.fingers[2] = {1, 0.5f, 0.3f, 0.8f, 0.8f};  // 2: Middle
    hand.fingers[3] = {1, 2.0f, 0.8f, 1.0f, 0.5f};  // 3: Ring
    hand.fingers[4] = {1, 2.0f, 0.8f, 1.0f, 0.5f};  // 4: Pinky
    hand.fingers[5] = {1, 2.5f, 1.2f, 1.0f, 0.5f};  // 5: Aux
    return hand;
}

SharedConfigPayload MakeDefaultPayload() {
    SharedConfigPayload cfg{};
    cfg.magic = kSharedMagic;
    cfg.masterEnabled = 1;
    cfg.linkLeftRight = 1;
    cfg.configRevision = 2;  // even = stable
    cfg.left = MakeDefaultHandConfig();
    cfg.right = MakeDefaultHandConfig();
    return cfg;
}

std::filesystem::path GetConfigJsonPathUnchecked() {
#ifdef _WIN32
    PWSTR appDataPath = nullptr;
#ifdef ROY_SMOOTHER_PREVIEW
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &appDataPath))) {
#else
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_RoamingAppData, 0, nullptr, &appDataPath))) {
#endif
        std::filesystem::path p(appDataPath);
        CoTaskMemFree(appDataPath);
#ifdef ROY_SMOOTHER_OWNER
        return p / L"RoyFingerSmootherPublicPreview" / L"config.json";
#elif defined(ROY_SMOOTHER_PREVIEW)
        return p / L"RoyFingerSmootherPreview" / L"config.json";
#else
        return p / L"RoyFingerSmoother" / L"config.json";
#endif
    }
#else
    if (const char* xdg = std::getenv("XDG_CONFIG_HOME"); xdg && *xdg) {
        return std::filesystem::path(xdg) / "RoyFingerSmoother" / "config.json";
    }
    if (const char* home = std::getenv("HOME"); home && *home) {
        return std::filesystem::path(home) / ".config" / "RoyFingerSmoother" / "config.json";
    }
#endif
    return {};
}

// Never throws (path construction can throw std::bad_alloc or filesystem_error); empty on failure
std::filesystem::path GetConfigJsonPath() {
    try {
        return GetConfigJsonPathUnchecked();
    } catch (...) {
        return {};
    }
}

// config.json is a few KB; anything far larger is not ours and is not parsed
constexpr std::uintmax_t kMaxConfigFileBytes = 1024 * 1024;

float ClampFinite(float v, float lo, float hi, float fallback) {
    return std::isfinite(v) ? std::clamp(v, lo, hi) : fallback;
}

void ParseFingerJson(const nlohmann::json& j, FingerParamBlock& out) {
    if (!j.is_object()) return;
    if (j.contains("enabled") && j["enabled"].is_boolean()) {
        out.enabled = j["enabled"].get<bool>() ? 1u : 0u;
    }
    if (j.contains("minCutoff") && j["minCutoff"].is_number()) {
        out.minCutoff = ClampFinite(j["minCutoff"].get<float>(), 0.1f, 30.0f, out.minCutoff);
    }
    if (j.contains("beta") && j["beta"].is_number()) {
        out.beta = ClampFinite(j["beta"].get<float>(), 0.0f, 20.0f, out.beta);
    }
    if (j.contains("dCutoff") && j["dCutoff"].is_number()) {
        out.dCutoff = ClampFinite(j["dCutoff"].get<float>(), 0.1f, 20.0f, out.dCutoff);
    }
    if (j.contains("deadzoneDeg") && j["deadzoneDeg"].is_number()) {
        out.deadzoneDeg = ClampFinite(j["deadzoneDeg"].get<float>(), 0.0f, 15.0f, out.deadzoneDeg);
    }
}

void ParseHandJson(const nlohmann::json& j, HandConfigBlock& out) {
    if (!j.is_object()) return;
    static const char* kKeys[6] = {"thumb", "index", "middle", "ring", "pinky", "aux"};
    for (int i = 0; i < 6; ++i) {
        if (j.contains(kKeys[i])) {
            ParseFingerJson(j[kKeys[i]], out.fingers[i]);
        }
    }
}

enum class JsonLoadResult {
    Loaded,
    Missing,  // the file does not exist
    Failed    // exists (or could not be checked) but could not be read or parsed
};

// Reads config.json into payload. payload is changed only when the result is Loaded.
// Never throws: every filesystem call uses the error_code overloads and parsing is inside try.
JsonLoadResult LoadPayloadFromJson(SharedConfigPayload& payload) {
    try {
        const auto path = GetConfigJsonPath();
        if (path.empty()) return JsonLoadResult::Failed;
        std::error_code ec;
        const auto status = std::filesystem::status(path, ec);
        if (status.type() == std::filesystem::file_type::not_found) return JsonLoadResult::Missing;
        if (ec || status.type() != std::filesystem::file_type::regular) return JsonLoadResult::Failed;
        const auto size = std::filesystem::file_size(path, ec);
        if (ec || size > kMaxConfigFileBytes) return JsonLoadResult::Failed;

#ifdef ROY_SMOOTHER_OWNER
        if (!owner::ordinary(path,false)) return JsonLoadResult::Failed;
#endif
        std::ifstream ifs(path, std::ios::binary);
        if (!ifs.is_open()) return JsonLoadResult::Failed;
        nlohmann::json j;
#ifdef ROY_SMOOTHER_OWNER
        j = nlohmann::json::parse(ifs);
#else
        ifs >> j;
#endif
        if (!j.is_object()) return JsonLoadResult::Failed;  // null, [] or a number is not a config file

#ifdef ROY_SMOOTHER_OWNER
        if (!j.contains("schemaVersion") || j.at("schemaVersion") != 2 ||
            !j.contains("masterEnabled") || !j.at("masterEnabled").is_boolean() ||
            !j.at("linkLeftRight").is_boolean() || !j.at("left").is_object() ||
            !j.at("right").is_object()) return JsonLoadResult::Failed;
        for (auto side : {"left","right"}) {
            for (auto key : {"thumb","index","middle","ring","pinky","aux"}) {
                const auto& f = j.at(side).at(key);
                const auto valid = [&](const char* param, float lo, float hi) {
                    const auto& value = f.at(param);
                    return value.is_number() && value.get<float>() >= lo && value.get<float>() <= hi;
                };
                if (!f.at("enabled").is_boolean() || !valid("minCutoff", 0.1f, 30.f) ||
                    !valid("beta", 0.f, 20.f) || !valid("dCutoff", 0.1f, 20.f) ||
                    !valid("deadzoneDeg", 0.f, 15.f)) return JsonLoadResult::Failed;
            }
        }
#endif
        SharedConfigPayload loaded = payload;  // adopted only after everything parsed
        if (j.contains("masterEnabled") && j["masterEnabled"].is_boolean()) {
            loaded.masterEnabled = j["masterEnabled"].get<bool>() ? 1u : 0u;
        }
        if (j.contains("linkLeftRight") && j["linkLeftRight"].is_boolean()) {
            loaded.linkLeftRight = j["linkLeftRight"].get<bool>() ? 1u : 0u;
        }
        if (j.contains("left")) {
            ParseHandJson(j["left"], loaded.left);
        }
        if (j.contains("right")) {
            ParseHandJson(j["right"], loaded.right);
        }
        payload = loaded;
        return JsonLoadResult::Loaded;
    } catch (...) {
        return JsonLoadResult::Failed;
    }
}

// Finger group of each of the 31 OpenVR hand bones
// 0..1: Root/Wrist (-1 = not filtered)
// 2..5: Thumb (0), 6..10: Index (1), 11..15: Middle (2),
// 16..20: Ring (3), 21..25: Pinky (4), 26..30: Aux (5)
constexpr int kAuxGroup = 5;
constexpr uint32_t kFirstAuxBone = 26;

int GetFingerGroupForBone(uint32_t boneIndex) {
    if (boneIndex <= 1) return -1;
    if (boneIndex <= 5) return 0;
    if (boneIndex <= 10) return 1;
    if (boneIndex <= 15) return 2;
    if (boneIndex <= 20) return 3;
    if (boneIndex <= 25) return 4;
    return 5;
}

// -----------------------------------------------------------------------------
// Quaternion math & 1-Euro filter + deadzone
// -----------------------------------------------------------------------------
// Normalizes in double, so components up to FLT_MAX do not overflow when squared (in float,
// q = (1e30, 0, 0, 0) gave an infinite norm and a zero quaternion). Returns false (and identity) if q has
// no usable direction: a zero or non-finite norm.
bool TryNormalizeQuat(const vr::HmdQuaternionf_t& q, vr::HmdQuaternionf_t& out) {
    const double w = q.w, x = q.x, y = q.y, z = q.z;
    const double norm = std::sqrt(w * w + x * x + y * y + z * z);
    if (!std::isfinite(norm) || norm < 1e-6) {
        out = {1.0f, 0.0f, 0.0f, 0.0f};
        return false;
    }
    const double inv = 1.0 / norm;
    out = {static_cast<float>(w * inv), static_cast<float>(x * inv),
           static_cast<float>(y * inv), static_cast<float>(z * inv)};
    return true;
}

vr::HmdQuaternionf_t NormalizeQuat(const vr::HmdQuaternionf_t& q) {
    vr::HmdQuaternionf_t out;
    TryNormalizeQuat(q, out);
    return out;
}

vr::HmdQuaternionf_t SlerpQuat(
    const vr::HmdQuaternionf_t& a,
    vr::HmdQuaternionf_t b,
    float t) {
    float dot = a.w * b.w + a.x * b.x + a.y * b.y + a.z * b.z;
    if (dot < 0.0f) {
        dot = -dot;
        b = {-b.w, -b.x, -b.y, -b.z};
    }
    dot = std::clamp(dot, 0.0f, 1.0f);

    if (dot > 0.9995f) {
        return NormalizeQuat({
            a.w + t * (b.w - a.w),
            a.x + t * (b.x - a.x),
            a.y + t * (b.y - a.y),
            a.z + t * (b.z - a.z)
        });
    }

    float theta0 = std::acos(dot);
    float theta = theta0 * t;
    float sinTheta = std::sin(theta);
    float sinTheta0 = std::sin(theta0);

    float s0 = std::cos(theta) - dot * sinTheta / sinTheta0;
    float s1 = sinTheta / sinTheta0;

    return NormalizeQuat({
        s0 * a.w + s1 * b.w,
        s0 * a.x + s1 * b.x,
        s0 * a.y + s1 * b.y,
        s0 * a.z + s1 * b.z
    });
}

float SmoothingFactor(float dt, float cutoff) {
    float r = 2.0f * kPi * cutoff * dt;
    return r / (r + 1.0f);
}

// Rotation angle between two unit quaternions [rad].
// acos(dot) loses precision for tiny angles, so use atan2(|a-b|, |a+b|) instead.
float QuatAngleRad(const vr::HmdQuaternionf_t& a, vr::HmdQuaternionf_t b) {
    float dot = a.w * b.w + a.x * b.x + a.y * b.y + a.z * b.z;
    if (dot < 0.0f) {
        b = {-b.w, -b.x, -b.y, -b.z};
    }
    float dw = a.w - b.w, dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
    float sw = a.w + b.w, sx = a.x + b.x, sy = a.y + b.y, sz = a.z + b.z;
    float diffNorm = std::sqrt(dw * dw + dx * dx + dy * dy + dz * dz);
    float sumNorm = std::sqrt(sw * sw + sx * sx + sy * sy + sz * sz);
    return 4.0f * std::atan2(diffNorm, sumNorm);
}

// Cap the input angular speed at a physiological limit so that step jumps at capacitive
// sensor boundaries (tens of rad/s within one frame) do not fully open the filter via beta.
constexpr float kMaxPhysicalFingerSpeed = 14.0f;  // rad/s (about 800 deg/s)

// Settle cutoff that slowly pulls the anchor towards the raw input inside the deadzone.
// Strongly damps high-frequency tremor without leaving a steady offset (finger never fully extends).
constexpr float kDeadzoneSettleCutoffHz = 0.4f;

// If the update interval is longer than this (event-driven drivers, after a pause), do not warp
// to the raw value; resume smoothly by treating it as one nominal frame.
constexpr float kMaxFilterDt = 0.1f;
constexpr float kNominalDt = 1.0f / 90.0f;

bool IsFiniteTransform(const vr::VRBoneTransform_t& t) {
    return std::isfinite(t.orientation.w) && std::isfinite(t.orientation.x) &&
           std::isfinite(t.orientation.y) && std::isfinite(t.orientation.z) &&
           std::isfinite(t.position.v[0]) && std::isfinite(t.position.v[1]) &&
           std::isfinite(t.position.v[2]) && std::isfinite(t.position.v[3]);
}

#ifdef ROY_SMOOTHER_OWNER
// Reject only gross position corruption. This is a numerical guard, not a
// calibration range or an estimate of a user's hand size.
constexpr float kOwnerPositionBound=1000.f;
bool OwnerPositionInBounds(const vr::VRBoneTransform_t& t) {
    const auto& p=t.position.v;
    return std::abs(p[0])<=kOwnerPositionBound && std::abs(p[1])<=kOwnerPositionBound &&
           std::abs(p[2])<=kOwnerPositionBound;
}
bool OwnerObservationValid(const vr::VRBoneTransform_t* pose) {
    for (unsigned i=0;i<kHandBoneCount;++i) {
        const auto& b=pose[i];
        const auto& q=b.orientation;
        const float rotation[]={q.w,q.x,q.y,q.z};
        if (!IsFiniteTransform(b) || !OwnerPositionInBounds(b) ||
            std::abs(b.position.v[3])>kOwnerPositionBound || !alpha::unit(rotation,4,.02)) return false;
    }
    return true;
}
#endif

struct BoneFilterState {
    bool initialized = false;
    vr::VRBoneTransform_t prevTransform{};
    vr::HmdQuaternionf_t anchorQ{1.0f, 0.0f, 0.0f, 0.0f};  // input after the deadzone
    float prevSpeed = 0.0f;

    vr::VRBoneTransform_t Filter(
        const vr::VRBoneTransform_t& target,
        float dt,
        const FingerParamBlock& params) {
        if (params.enabled == 0) {
            initialized = false;
            return target;
        }
        // A non-finite input frame, or a rotation with no usable direction (zero, or so large that it
        // cannot be normalized): pass it through and start over from the next valid one, so the filter is
        // never initialized from it (the check at the end covers overflow inside the filter)
        vr::HmdQuaternionf_t rawQ;
        if (!IsFiniteTransform(target) ||
#ifdef ROY_SMOOTHER_OWNER
            !OwnerPositionInBounds(target) ||
#endif
            !TryNormalizeQuat(target.orientation, rawQ)) {
            initialized = false;
            return target;
        }

        if (!initialized) {
            initialized = true;
            prevTransform = target;
            prevTransform.orientation = rawQ;
            anchorQ = rawQ;
            prevSpeed = 0.0f;
            return prevTransform;
        }

        if (dt > kMaxFilterDt) {
            dt = kNominalDt;
            prevSpeed = 0.0f;
        }

        // 1. Input-side deadzone (backlash + slow settle)
        //    - Move the anchor only by the amount beyond the deadzone (no jump when leaving it)
        //    - Always pull towards rawQ with a low cutoff, so no steady error of deadzone size remains
        const vr::HmdQuaternionf_t prevAnchorQ = anchorQ;
        if (params.deadzoneDeg <= 0.0f) {
            anchorQ = rawQ;
        } else {
            float anchorAngleDeg = QuatAngleRad(anchorQ, rawQ) * kRadToDeg;
            if (anchorAngleDeg > params.deadzoneDeg) {
                float moveRatio = (anchorAngleDeg - params.deadzoneDeg) / anchorAngleDeg;
                anchorQ = SlerpQuat(anchorQ, rawQ, moveRatio);
            }
            anchorQ = SlerpQuat(anchorQ, rawQ, SmoothingFactor(dt, kDeadzoneSettleCutoffHz));
        }

        // 2. Angular speed of the input (after the deadzone): use the previous input, not the previous
        //    filter output (otherwise the output lag feeds back recursively as speed)
        float rawSpeed = std::min(QuatAngleRad(prevAnchorQ, anchorQ) / dt, kMaxPhysicalFingerSpeed);
        float dCutoff = std::max(params.dCutoff, 0.1f);
        float alphaD = SmoothingFactor(dt, dCutoff);
        float filteredSpeed = alphaD * rawSpeed + (1.0f - alphaD) * prevSpeed;

        // 3. Follow the anchor with SLERP using the adaptive cutoff
        float minCutoff = std::max(params.minCutoff, 0.1f);
        float cutoff = minCutoff + std::max(params.beta, 0.0f) * filteredSpeed;
        float alpha = SmoothingFactor(dt, cutoff);

        vr::VRBoneTransform_t out{};
        out.orientation = SlerpQuat(prevTransform.orientation, anchorQ, alpha);
        for (int i = 0; i < 3; ++i) {
            out.position.v[i] =
                prevTransform.position.v[i] +
                alpha * (target.position.v[i] - prevTransform.position.v[i]);
        }
        out.position.v[3] = target.position.v[3];

        // A non-finite input (or a result that overflowed) would stay in the filter state forever:
        // pass this frame through unchanged and start over from the next one
        if (!IsFiniteTransform(out)) {
            initialized = false;
            return target;
        }

        prevTransform = out;
        prevSpeed = filteredSpeed;
        return out;
    }
};

struct SkeletonStreamState {
    std::chrono::steady_clock::time_point lastTime{};
    bool hasTime = false;
    std::array<BoneFilterState, kHandBoneCount> bones{};
};

using StreamKey = std::pair<vr::VRInputComponentHandle_t, vr::EVRSkeletalMotionRange>;

// -----------------------------------------------------------------------------
// Global state
// -----------------------------------------------------------------------------
std::mutex g_ConfigMutex;
SharedConfigPayload g_ActiveConfig = MakeDefaultPayload();

#ifdef _WIN32
uint32_t g_LastAppliedRevision = 0;
HANDLE g_SharedMapHandle = nullptr;
SharedMemoryBlock* g_SharedMem = nullptr;
#endif
uint32_t g_HookedInterfaceMask = 0;

struct HandleInfo {
    HandSide side = HandSide::Unknown;
    vr::PropertyContainerHandle_t container = vr::k_ulInvalidPropertyContainer;
    uint32_t callsUntilRoleRetry = 0;  // calls left until the next RoleHint retry
    uint32_t roleRetryCount = 0;       // number of RoleHint retries done
#ifdef ROY_SMOOTHER_PREVIEW
#ifdef ROY_SMOOTHER_OWNER
    std::array<char,128> device{};
    uint64_t seen{}, verifiedAt{};
#endif
    int hand = -1;  // Only an exact skeleton path can qualify for Assist.
    bool verified = false;
    uint64_t instance = 0;  // Detect handle reuse during an out-of-lock property query.
#endif
};

// RoleHint retries for handles of unknown side: about every second (90 calls), at most 30 times
constexpr uint32_t kRoleRetryIntervalCalls = 90;
constexpr uint32_t kMaxRoleRetries = 30;

std::mutex g_StateMutex;
std::map<vr::VRInputComponentHandle_t, HandleInfo> g_HandleInfo;
std::map<StreamKey, SkeletonStreamState> g_StreamStates;
#ifdef ROY_SMOOTHER_OWNER
#include "owner_identity.hpp"
// Factory and the fixture session are mutually exclusive, including during setup.
// Once a real provider has been handed out, fixture mode is unavailable until exit.
enum class OwnerUse { Idle, Fixture, Driver };
std::atomic<OwnerUse> g_OwnerUse{OwnerUse::Idle};
std::chrono::steady_clock::time_point g_fixtureTime{};
#endif
bool g_LoggedFirstHit = false;
// Set while the master switch is off. The next filtered call drops every stream's history, so turning the
// correction back on does not resume from the pose the hand had when it was turned off.
std::atomic<bool> g_StreamsStale{false};

// -----------------------------------------------------------------------------
// Safe unhooking at shutdown
// Disabling the hooks does not wait for threads already running a detour, so the shared memory and the
// driver context are released only after an in-flight counter shows that every counted thread has left.
// A thread can also be between reading g_Orig*[Slot] and entering ScopedHookGuard, where no counter can
// see it. That thread only calls the original function (the guard puts it in pass-through), so the
// trampolines (MinHook) and the original pointers are never released: once the hooks were enabled they
// stay valid until the process exits, and a second Init() in the same process is refused.
// -----------------------------------------------------------------------------
std::atomic<bool> g_ShuttingDown{false};
std::atomic<bool> g_HooksEverEnabled{false};  // the hooks were (possibly partly) enabled in this process
constexpr auto kCleanupMinGrace = std::chrono::milliseconds(5);
std::atomic<int32_t> g_ActiveHookCalls{0};

struct ScopedHookGuard {
    bool active;
    ScopedHookGuard() {
        g_ActiveHookCalls.fetch_add(1, std::memory_order_seq_cst);
        active = !g_ShuttingDown.load(std::memory_order_seq_cst);
    }
    ~ScopedHookGuard() {
        g_ActiveHookCalls.fetch_sub(1, std::memory_order_seq_cst);
    }
    ScopedHookGuard(const ScopedHookGuard&) = delete;
    ScopedHookGuard& operator=(const ScopedHookGuard&) = delete;
};

HandSide DetectSideFromStrings(const char* a, const char* b);

HandSide DetectSideFromRoleHint(vr::PropertyContainerHandle_t container) {
    if (container == vr::k_ulInvalidPropertyContainer || !vr::VRProperties()) {
        return HandSide::Unknown;
    }
    vr::ETrackedPropertyError err = vr::TrackedProp_Success;
    int32_t role = vr::VRProperties()->GetInt32Property(
        container, vr::Prop_ControllerRoleHint_Int32, &err);
    if (err != vr::TrackedProp_Success) return HandSide::Unknown;
    if (role == vr::TrackedControllerRole_LeftHand) return HandSide::Left;
    if (role == vr::TrackedControllerRole_RightHand) return HandSide::Right;
    return HandSide::Unknown;
}

bool ContainsCaseInsensitive(const char* str, const char* needle) {
    if (!str || !needle) return false;
    std::string s(str);
    std::string n(needle);
    std::transform(s.begin(), s.end(), s.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    std::transform(n.begin(), n.end(), n.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return s.find(n) != std::string::npos;
}

HandSide DetectSideFromStrings(const char* a, const char* b) {
    if (ContainsCaseInsensitive(a, "left") || ContainsCaseInsensitive(b, "left")) {
        return HandSide::Left;
    }
    if (ContainsCaseInsensitive(a, "right") || ContainsCaseInsensitive(b, "right")) {
        return HandSide::Right;
    }
    return HandSide::Unknown;
}

// -----------------------------------------------------------------------------
// IVRDriverInput hooks (separate slots for 003 / 004 / 005)
// -----------------------------------------------------------------------------
using CreateSkeletonComponentFn = vr::EVRInputError(*)(
    vr::IVRDriverInput* thisPtr,
    vr::PropertyContainerHandle_t ulContainer,
    const char* pchName,
    const char* pchSkeletonPath,
    const char* pchBasePosePath,
    vr::EVRSkeletalTrackingLevel eSkeletalTrackingLevel,
    const vr::VRBoneTransform_t* pGripLimitTransforms,
    uint32_t unGripLimitTransformCount,
    vr::VRInputComponentHandle_t* pHandle);

using UpdateSkeletonComponentFn = vr::EVRInputError(*)(
    vr::IVRDriverInput* thisPtr,
    vr::VRInputComponentHandle_t ulComponent,
    vr::EVRSkeletalMotionRange eMotionRange,
    const vr::VRBoneTransform_t* pTransforms,
    uint32_t unTransformCount);

using CreateScalarComponentFn = vr::EVRInputError(*)(
    vr::IVRDriverInput* thisPtr,
    vr::PropertyContainerHandle_t ulContainer,
    const char* pchName,
    vr::VRInputComponentHandle_t* pHandle,
    vr::EVRScalarType eType,
    vr::EVRScalarUnits eUnits);

CreateSkeletonComponentFn g_OrigCreate[kMaxHookSlots] = {};
UpdateSkeletonComponentFn g_OrigUpdate[kMaxHookSlots] = {};
CreateScalarComponentFn g_OrigCreateScalar[kMaxHookSlots] = {};

// Diagnostics only: lets you check Roy's input paths (/input/finger/* etc.) in vrserver.txt
vr::EVRInputError HandleCreateScalar(
    CreateScalarComponentFn origFn,
    vr::IVRDriverInput* thisPtr,
    vr::PropertyContainerHandle_t ulContainer,
    const char* pchName,
    vr::VRInputComponentHandle_t* pHandle,
    vr::EVRScalarType eType,
    vr::EVRScalarUnits eUnits) {
    ScopedHookGuard guard;
    vr::EVRInputError err = origFn(thisPtr, ulContainer, pchName, pHandle, eType, eUnits);
    if (guard.active) {
        char logBuf[384];
        std::snprintf(
            logBuf, sizeof(logBuf),
            "[RoyFingerSmoother] CreateScalarComponent: name=%s container=%llu type=%d err=%d\n",
            pchName ? pchName : "(null)",
            static_cast<unsigned long long>(ulContainer),
            static_cast<int>(eType),
            static_cast<int>(err));
        LogMsg(logBuf);
    }
    return err;
}

vr::EVRInputError HandleCreateSkeleton(
    CreateSkeletonComponentFn origFn,
    vr::IVRDriverInput* thisPtr,
    vr::PropertyContainerHandle_t ulContainer,
    const char* pchName,
    const char* pchSkeletonPath,
    const char* pchBasePosePath,
    vr::EVRSkeletalTrackingLevel eSkeletalTrackingLevel,
    const vr::VRBoneTransform_t* pGripLimitTransforms,
    uint32_t unGripLimitTransformCount,
    vr::VRInputComponentHandle_t* pHandle) {
    ScopedHookGuard guard;
    vr::EVRInputError err = origFn(
        thisPtr, ulContainer, pchName, pchSkeletonPath, pchBasePosePath,
        eSkeletalTrackingLevel, pGripLimitTransforms, unGripLimitTransformCount, pHandle);

    if (guard.active && err == vr::VRInputError_None && pHandle &&
        *pHandle != vr::k_ulInvalidInputComponentHandle) {
        HandSide side = DetectSideFromStrings(pchName, pchSkeletonPath);
        const char* source = "path";
#ifndef ROY_SMOOTHER_OWNER
        if (side == HandSide::Unknown) {
            side = DetectSideFromRoleHint(ulContainer);
            source = (side == HandSide::Unknown) ? "none" : "roleHint";
        }
#endif

        {
            std::lock_guard<std::mutex> lock(g_StateMutex);
#ifdef ROY_SMOOTHER_OWNER
            const int h=alpha::hand(pchSkeletonPath);
            if (h>=0 && ContainsCaseInsensitive(pchName,h?"left":"right")) side=HandSide::Unknown;
            identity::created(*pHandle,ulContainer,side,h,GetTickCount64());
#elif defined(ROY_SMOOTHER_PREVIEW)
            auto& entry = g_HandleInfo[*pHandle];
            if (entry.hand >= 0) alpha::streams[entry.hand].reset();
            entry = HandleInfo{side, ulContainer};
            static uint64_t nextInstance = 0;  // protected by g_StateMutex
            entry.instance = ++nextInstance;
            entry.hand = alpha::hand(pchSkeletonPath);
            if (entry.hand >= 0) alpha::streams[entry.hand].reset();
#else
            g_HandleInfo[*pHandle] = HandleInfo{side, ulContainer};
#endif
            // Handles may be reused: drop any old filter state of this handle
            for (auto it = g_StreamStates.begin(); it != g_StreamStates.end();) {
                it = (it->first.first == *pHandle) ? g_StreamStates.erase(it) : std::next(it);
            }
        }

        char logBuf[512];
        std::snprintf(
            logBuf, sizeof(logBuf),
            "[RoyFingerSmoother] CreateSkeletonComponent: name=%s skeleton=%s side=%s (by %s) handle=%llu\n",
            pchName ? pchName : "(null)",
            pchSkeletonPath ? pchSkeletonPath : "(null)",
            HandSideToString(side),
            source,
            static_cast<unsigned long long>(*pHandle));
        LogMsg(logBuf);
    }

    return err;
}

vr::EVRInputError HandleUpdateSkeleton(
    UpdateSkeletonComponentFn origFn,
    vr::IVRDriverInput* thisPtr,
    vr::VRInputComponentHandle_t ulComponent,
    vr::EVRSkeletalMotionRange eMotionRange,
    const vr::VRBoneTransform_t* pTransforms,
    uint32_t unTransformCount) {
    ScopedHookGuard guard;
    if (!guard.active || !pTransforms || unTransformCount != kHandBoneCount) {
        return origFn(thisPtr, ulComponent, eMotionRange, pTransforms, unTransformCount);
    }

    // Count only calls that are actually filtered as a 31-bone hand skeleton
#ifdef _WIN32
    if (g_SharedMem) {
        InterlockedIncrement(reinterpret_cast<volatile LONG*>(&g_SharedMem->status.skeletonHookHits));
    }
#endif

    SharedConfigPayload cfg{};
    {
        std::lock_guard<std::mutex> lock(g_ConfigMutex);
        cfg = g_ActiveConfig;
    }

    if (cfg.masterEnabled == 0) {
        g_StreamsStale.store(true, std::memory_order_relaxed);
        return origFn(thisPtr, ulComponent, eMotionRange, pTransforms, unTransformCount);
    }

    std::array<vr::VRBoneTransform_t, kHandBoneCount> smoothed{};
#ifdef ROY_SMOOTHER_PREVIEW
    alpha::Frame frame{};
    int hand = -1;
#endif
    auto now = std::chrono::steady_clock::now();
#ifdef ROY_SMOOTHER_OWNER
    if (g_OwnerUse.load()==OwnerUse::Fixture) now=g_fixtureTime;
#endif

    {
        std::unique_lock<std::mutex> lock(g_StateMutex);
        if (g_StreamsStale.exchange(false, std::memory_order_relaxed)) {
            g_StreamStates.clear();  // the correction was off: start every stream from its current pose
#ifdef ROY_SMOOTHER_PREVIEW
            for (auto& stream : alpha::streams) stream.reset();
#endif
        }
        if (!g_LoggedFirstHit) {
            LogMsg("[RoyFingerSmoother] UpdateSkeletonComponent intercepted successfully.\n");
            g_LoggedFirstHit = true;
        }

        auto it = g_HandleInfo.find(ulComponent);
#ifdef ROY_SMOOTHER_OWNER
        // Never guess a hand. Unknown callbacks pass through and mute research;
        // other handles still require current, unambiguous identity to filter.
        const auto tick=GetTickCount64();
        if (it==g_HandleInfo.end()) identity::missed(tick);
        if (it==g_HandleInfo.end() || !identity::claim(ulComponent,it->second,tick)) {
            lock.unlock();
            return origFn(thisPtr,ulComponent,eMotionRange,pTransforms,unTransformCount);
        }
#else
        if (it == g_HandleInfo.end()) {
            // A handle whose CreateSkeletonComponent was missed because of the driver load order.
            // There is no reliable hint, so guess "Left unless a left hand is known, else Right" and log it.
            bool hasLeft = false;
            for (const auto& kv : g_HandleInfo) {
                if (kv.second.side == HandSide::Left) hasLeft = true;
            }
            HandleInfo info{};
            info.side = hasLeft ? HandSide::Right : HandSide::Left;
            it = g_HandleInfo.emplace(ulComponent, info).first;

            char logBuf[256];
            std::snprintf(
                logBuf, sizeof(logBuf),
                "[RoyFingerSmoother] WARNING: skeleton handle=%llu was created before hooks were installed. "
                "Guessed side=%s (may be swapped; use linkLeftRight or check driver load order).\n",
                static_cast<unsigned long long>(ulComponent),
                HandSideToString(info.side));
            LogMsg(logBuf);
        } else if (it->second.side == HandSide::Unknown &&
                   it->second.container != vr::k_ulInvalidPropertyContainer &&
                   it->second.roleRetryCount < kMaxRoleRetries &&
                   it->second.callsUntilRoleRetry-- == 0) {
            // RoleHint may not have been set at creation time: retry (and keep the result once known)
            it->second.callsUntilRoleRetry = kRoleRetryIntervalCalls;
            ++it->second.roleRetryCount;
            HandSide resolved = DetectSideFromRoleHint(it->second.container);
            if (resolved == HandSide::Unknown && it->second.roleRetryCount == kMaxRoleRetries) {
                char logBuf[192];
                std::snprintf(
                    logBuf, sizeof(logBuf),
                    "[RoyFingerSmoother] WARNING: side of skeleton handle=%llu is still unknown; treating as Left.\n",
                    static_cast<unsigned long long>(ulComponent));
                LogMsg(logBuf);
            }
            if (resolved != HandSide::Unknown) {
                it->second.side = resolved;
                char logBuf[160];
                std::snprintf(
                    logBuf, sizeof(logBuf),
                    "[RoyFingerSmoother] Resolved skeleton handle=%llu side=%s via roleHint.\n",
                    static_cast<unsigned long long>(ulComponent),
                    HandSideToString(resolved));
                LogMsg(logBuf);
            }
        }
#endif
        const HandSide side = it->second.side;

        const HandConfigBlock& handCfg =
            (cfg.linkLeftRight != 0 || side != HandSide::Right) ? cfg.left : cfg.right;

        auto& stream = g_StreamStates[{ulComponent, eMotionRange}];
        float dt = kNominalDt;
        if (stream.hasTime) {
            dt = std::chrono::duration<float>(now - stream.lastTime).count();
            dt = std::max(dt, 1e-4f);  // the upper bound is handled by BoneFilterState (kMaxFilterDt)
        }
        stream.lastTime = now;
        stream.hasTime = true;

        for (uint32_t i = 0; i < kHandBoneCount; ++i) {
            int group = GetFingerGroupForBone(i);
            if (group < 0) {
                smoothed[i] = pTransforms[i];
            } else if (group == kAuxGroup) {
                // Aux bones (26..30) are IK helpers that express each fingertip in root space.
                // Smooth them with the parameters of the matching finger (26=thumb ... 30=pinky) so they
                // stay aligned with the finger itself. fingers[5].enabled is only the on/off switch for Aux.
                FingerParamBlock auxParams = handCfg.fingers[i - kFirstAuxBone];
                if (handCfg.fingers[kAuxGroup].enabled == 0) {
                    auxParams.enabled = 0;
                }
                smoothed[i] = stream.bones[i].Filter(pTransforms[i], dt, auxParams);
            } else {
                smoothed[i] = stream.bones[i].Filter(
                    pTransforms[i], dt, handCfg.fingers[group]);
            }
        }
#ifdef ROY_SMOOTHER_PREVIEW
        // Only mutate the outbound copy. Frame::pose[1] is captured before B2,
        // even when no command, or an explicit Assist OFF, is present.
        hand = it->second.hand;
#ifdef ROY_SMOOTHER_OWNER
        // A bad R1 sample must split this hand's window even if the reader
        // skipped this frame. Leave the opposite hand and live output alone.
        if (eMotionRange==vr::VRSkeletalMotionRange_WithoutController &&
            (!OwnerObservationValid(pTransforms) || !OwnerObservationValid(smoothed.data()))) {
            if (alpha::streams[hand].last) alpha::streams[hand].reset();
        } else if (identity::observationReady(tick))
#else
        if (it->second.verified && alpha::unique(g_HandleInfo, ulComponent, hand) &&
            side == (hand ? HandSide::Right : HandSide::Left))
#endif
        {
            alpha::streams[hand].sample(hand, unsigned(eMotionRange), GetTickCount64(),
                                        pTransforms, smoothed.data(), frame);
        }
#endif
    }

#ifdef ROY_SMOOTHER_PREVIEW
    const auto result = origFn(thisPtr, ulComponent, eMotionRange, smoothed.data(), unTransformCount);
    if (result == vr::VRInputError_None && frame.time) {
#ifdef ROY_SMOOTHER_OWNER
        // A Create or verification change can race the original sink.
        std::lock_guard<std::mutex> lock(g_StateMutex);
        const auto it=g_HandleInfo.find(ulComponent);
        if (it==g_HandleInfo.end() || it->second.hand!=hand || frame.gen!=alpha::streams[hand].gen ||
            !identity::unique(ulComponent,it->second,GetTickCount64())) return result;
#endif
        alpha::report(hand, frame);
    }
    return result;
#else
    return origFn(thisPtr, ulComponent, eMotionRange, smoothed.data(), unTransformCount);
#endif
}

template <int Slot>
vr::EVRInputError HookedCreateSkeletonComponent(
    vr::IVRDriverInput* thisPtr,
    vr::PropertyContainerHandle_t ulContainer,
    const char* pchName,
    const char* pchSkeletonPath,
    const char* pchBasePosePath,
    vr::EVRSkeletalTrackingLevel eSkeletalTrackingLevel,
    const vr::VRBoneTransform_t* pGripLimitTransforms,
    uint32_t unGripLimitTransformCount,
    vr::VRInputComponentHandle_t* pHandle) {
    return HandleCreateSkeleton(
        g_OrigCreate[Slot], thisPtr, ulContainer, pchName, pchSkeletonPath, pchBasePosePath,
        eSkeletalTrackingLevel, pGripLimitTransforms, unGripLimitTransformCount, pHandle);
}

template <int Slot>
vr::EVRInputError HookedUpdateSkeletonComponent(
    vr::IVRDriverInput* thisPtr,
    vr::VRInputComponentHandle_t ulComponent,
    vr::EVRSkeletalMotionRange eMotionRange,
    const vr::VRBoneTransform_t* pTransforms,
    uint32_t unTransformCount) {
    return HandleUpdateSkeleton(
        g_OrigUpdate[Slot], thisPtr, ulComponent, eMotionRange, pTransforms, unTransformCount);
}

template <int Slot>
vr::EVRInputError HookedCreateScalarComponent(
    vr::IVRDriverInput* thisPtr,
    vr::PropertyContainerHandle_t ulContainer,
    const char* pchName,
    vr::VRInputComponentHandle_t* pHandle,
    vr::EVRScalarType eType,
    vr::EVRScalarUnits eUnits) {
    return HandleCreateScalar(
        g_OrigCreateScalar[Slot], thisPtr, ulContainer, pchName, pHandle, eType, eUnits);
}

#ifdef _WIN32
// -----------------------------------------------------------------------------
// Shared memory (non-blocking, tear-free reads with a seqlock)
// -----------------------------------------------------------------------------
// Values that came through shared memory are clamped like the JSON values, so a damaged or foreign
// writer can never feed NaN, infinity or out-of-range numbers into the filter
void SanitizePayload(SharedConfigPayload& p) {
    const SharedConfigPayload d = MakeDefaultPayload();
    p.masterEnabled = p.masterEnabled != 0 ? 1u : 0u;
    p.linkLeftRight = p.linkLeftRight != 0 ? 1u : 0u;
    for (int h = 0; h < 2; ++h) {
        HandConfigBlock& hand = (h == 0) ? p.left : p.right;
        const HandConfigBlock& def = (h == 0) ? d.left : d.right;
        for (int i = 0; i < 6; ++i) {
            FingerParamBlock& f = hand.fingers[i];
            const FingerParamBlock& fd = def.fingers[i];
            f.enabled = f.enabled != 0 ? 1u : 0u;
            f.minCutoff = ClampFinite(f.minCutoff, 0.1f, 30.0f, fd.minCutoff);
            f.beta = ClampFinite(f.beta, 0.0f, 20.0f, fd.beta);
            f.dCutoff = ClampFinite(f.dCutoff, 0.1f, 20.0f, fd.dCutoff);
            f.deadzoneDeg = ClampFinite(f.deadzoneDeg, 0.0f, 15.0f, fd.deadzoneDeg);
        }
    }
}

bool TryReadPayloadSeqlock(SharedConfigPayload& outPayload, uint32_t& outRev) {
    if (!g_SharedMem) return false;

    volatile LONG* revPtr = reinterpret_cast<volatile LONG*>(&g_SharedMem->payload.configRevision);
    uint32_t seq1 = static_cast<uint32_t>(InterlockedCompareExchange(revPtr, 0, 0));

    // Odd = the GUI is writing, or nothing changed
    if ((seq1 & 1u) != 0u || seq1 == 0u || seq1 == g_LastAppliedRevision) {
        return false;
    }

    std::atomic_thread_fence(std::memory_order_acquire);
    SharedConfigPayload snapshot{};
    std::memcpy(&snapshot, &g_SharedMem->payload, sizeof(SharedConfigPayload));
    std::atomic_thread_fence(std::memory_order_acquire);

    uint32_t seq2 = static_cast<uint32_t>(InterlockedCompareExchange(revPtr, 0, 0));
    if (seq1 != seq2 || snapshot.magic != kSharedMagic) {
        return false;
    }

    SanitizePayload(snapshot);
    outPayload = snapshot;
    outRev = seq1;
    return true;
}

void CleanupSharedMemory();

void InitSharedMemory() {
    // Do not carry state over if Cleanup() -> Init() runs again in the same process
    CleanupSharedMemory();
    g_LastAppliedRevision = 0;

    // config.json first, so its values apply even if the shared memory cannot be created
    SharedConfigPayload initial = MakeDefaultPayload();
#ifdef ROY_SMOOTHER_OWNER
    if (LoadPayloadFromJson(initial) != JsonLoadResult::Loaded) {
        initial.masterEnabled = 0;
        LogMsg("[RoyFingerSmoother] Settings unavailable; pass-through until GUI confirmation.\n");
    }
#else
    if (LoadPayloadFromJson(initial) == JsonLoadResult::Failed) {
        LogMsg("[RoyFingerSmoother] config.json could not be read; using built-in defaults until the app sends settings.\n");
    }
#endif
    {
        std::lock_guard<std::mutex> lock(g_ConfigMutex);
        g_ActiveConfig = initial;
    }

    g_SharedMapHandle = CreateFileMappingW(
        INVALID_HANDLE_VALUE,
        nullptr,
        PAGE_READWRITE,
        0,
        sizeof(SharedMemoryBlock),
        kSharedMemoryName);

    if (!g_SharedMapHandle) {
        LogMsg("[RoyFingerSmoother] CreateFileMappingW failed.\n");
        return;
    }

    g_SharedMem = static_cast<SharedMemoryBlock*>(
        MapViewOfFile(g_SharedMapHandle, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(SharedMemoryBlock)));

    if (!g_SharedMem) {
        CloseHandle(g_SharedMapHandle);
        g_SharedMapHandle = nullptr;
        return;
    }

    // The settings part (bytes 0..255) has exactly one writer, the GUI. The driver keeps the config.json
    // values in process memory and switches to the GUI's values once a stable revision is there
    // (now or in a later RunFrame). Earlier versions also published the JSON values here at startup; with
    // two writers, a GUI write could be overwritten and its revision rolled back.
    SharedConfigPayload fromGui{};
    uint32_t guiRev = 0;
    if (TryReadPayloadSeqlock(fromGui, guiRev)) {
        std::lock_guard<std::mutex> lock(g_ConfigMutex);
        g_ActiveConfig = fromGui;
        g_LastAppliedRevision = guiRev;
    }

    InterlockedExchange(reinterpret_cast<volatile LONG*>(&g_SharedMem->status.driverHeartbeat), 0);
    InterlockedExchange(reinterpret_cast<volatile LONG*>(&g_SharedMem->status.skeletonHookHits), 0);
    InterlockedExchange(reinterpret_cast<volatile LONG*>(&g_SharedMem->status.hookedInterfaceMask), 0);
}

void PollSharedMemory() {
    if (!g_SharedMem) return;

    InterlockedIncrement(reinterpret_cast<volatile LONG*>(&g_SharedMem->status.driverHeartbeat));

    SharedConfigPayload updated{};
    uint32_t rev = 0;
    if (TryReadPayloadSeqlock(updated, rev)) {
        // Also while no skeleton update arrives (e.g. controllers idle): OFF -> ON must still drop the history
        if (updated.masterEnabled == 0) g_StreamsStale.store(true, std::memory_order_relaxed);
        std::lock_guard<std::mutex> lock(g_ConfigMutex);
#ifdef ROY_SMOOTHER_OWNER
        // End an observation epoch when effective smoothing changes. Never feed
        // that change back to the legacy filter or treat an unchanged re-send as a reset.
        auto previous=g_ActiveConfig;
        previous.configRevision=updated.configRevision;
        if (std::memcmp(&previous,&updated,sizeof updated)) {
            std::lock_guard<std::mutex> state(g_StateMutex);
            for (auto& stream:alpha::streams) stream.reset();
        }
#endif
        g_ActiveConfig = updated;
        g_LastAppliedRevision = rev;
    }
}

void CleanupSharedMemory() {
    if (g_SharedMem) {
        UnmapViewOfFile(g_SharedMem);
        g_SharedMem = nullptr;
    }
    if (g_SharedMapHandle) {
        CloseHandle(g_SharedMapHandle);
        g_SharedMapHandle = nullptr;
    }
}

#ifdef ROY_SMOOTHER_PREVIEW
#ifdef ROY_SMOOTHER_OWNER
void PollRoyIdentity() { identity::poll(); }
#else
void UpdateRoyVerification(vr::VRInputComponentHandle_t key, const HandleInfo& snapshot, bool verified) {
    std::lock_guard<std::mutex> lock(g_StateMutex);
    auto it = g_HandleInfo.find(key);
    if (it == g_HandleInfo.end() || it->second.instance != snapshot.instance) return;
    if (it->second.verified != verified) alpha::streams[snapshot.hand].reset();
    it->second.verified = verified;
}

// RunFrame only: property queries never run on the input callback or under its lock.
void PollRoyIdentity() {
    static uint64_t last = 0;
    const auto now = GetTickCount64();
    if (!alpha::link || now - last < 200) return;
    last = now;
    std::array<std::pair<vr::VRInputComponentHandle_t, HandleInfo>, 8> snapshot{};
    size_t count = 0;
    {
        std::lock_guard<std::mutex> lock(g_StateMutex);
        if (g_HandleInfo.size() > snapshot.size()) return;
        for (const auto& row : g_HandleInfo) {
            if (row.second.hand >= 0) snapshot[count++] = row;
        }
    }
    for (size_t i = 0; i < count; ++i) {
        const auto& [key, info] = snapshot[i];
        auto props = vr::VRProperties();
        bool verified = false;
        if (props && info.container != vr::k_ulInvalidPropertyContainer) {
            char model[128]{}, type[128]{};
            vr::ETrackedPropertyError modelError{}, typeError{};
            props->GetStringProperty(info.container, vr::Prop_ModelNumber_String, model, sizeof model, &modelError);
            props->GetStringProperty(info.container, vr::Prop_ControllerType_String, type, sizeof type, &typeError);
            const int role = props->GetInt32Property(info.container, vr::Prop_ControllerRoleHint_Int32);
            verified = !modelError && !typeError && alpha::identity(info.hand, model, type, role);
        }
        UpdateRoyVerification(key, info, verified);
    }
}

#endif

void InitSettings() {
#ifdef ROY_SMOOTHER_OWNER
    // Claim the single producer before touching a shared GUI status block.
    alpha::start();
    if (!alpha::compatible()) return;
#endif
    InitSharedMemory();
    LARGE_INTEGER counter{};
    QueryPerformanceCounter(&counter);
    for (uint64_t h = 0; h < 2; ++h) {
        alpha::streams[h] = {};
        alpha::streams[h].gen = (uint64_t(counter.QuadPart) & 0x7ffffffffffffULL) + (h << 51);
    }
#ifndef ROY_SMOOTHER_OWNER
    alpha::start();  // A collision disables Assist only. Never adopt a foreign channel.
#endif
}
void PollSettings() {
#ifdef ROY_SMOOTHER_OWNER
    if (g_ShuttingDown.load()) return;
    static uint64_t lastCheck{};
    const uint64_t now=GetTickCount64();
    if (now-lastCheck>=250) {
        lastCheck=now;
        if (!owner::noLegacyMapping()) {
            g_ShuttingDown.store(true); // latch pass-through until process exit
            LogMsg("[RoyOwner] Legacy driver/map detected. Restart after resolving the conflict.\n");
            return;
        }
    }
#endif
    PollSharedMemory(); PollRoyIdentity();
}
void CleanupSettings() { alpha::stop(); CleanupSharedMemory(); }
#else
void InitSettings() { InitSharedMemory(); }
void PollSettings() { PollSharedMemory(); }
void CleanupSettings() { CleanupSharedMemory(); }
#endif

// -----------------------------------------------------------------------------
// Hooks (Windows): MinHook inline-patches the function a vtable slot points to,
// so the function address is what identifies a hook
// -----------------------------------------------------------------------------
void* HookKey(void** slot) { return *slot; }
bool HookBackendInit() { return MH_Initialize() == MH_OK; }
bool HookCreate(void** slot, void* detour, void** original) {
    return MH_CreateHook(*slot, detour, original) == MH_OK;
}
bool HookEnableAll() { return MH_EnableHook(MH_ALL_HOOKS) == MH_OK; }
bool HookDisableAll() { return MH_DisableHook(MH_ALL_HOOKS) == MH_OK; }
void HookBackendUninit() { MH_Uninitialize(); }

#else  // !_WIN32

// -----------------------------------------------------------------------------
// Settings file (Linux)
// There is no settings app on Linux, so config.json is the only source. RunFrame checks it about once a
// second and reloads it when its mtime or size changed, so edits apply while SteamVR runs.
// -----------------------------------------------------------------------------
constexpr auto kConfigPollInterval = std::chrono::seconds(1);

struct ConfigFileStamp {
    bool exists = false;
    int64_t mtimeNs = 0;
    int64_t size = 0;
    bool operator==(const ConfigFileStamp& o) const {
        return exists == o.exists && mtimeNs == o.mtimeNs && size == o.size;
    }
};

ConfigFileStamp g_ConfigStamp{};
bool g_ConfigStampValid = false;
std::chrono::steady_clock::time_point g_NextConfigPoll{};

ConfigFileStamp StatConfigFile(const std::filesystem::path& path) {
    ConfigFileStamp stamp{};
    struct stat st {};
    if (!path.empty() && ::stat(path.c_str(), &st) == 0) {
        stamp.exists = true;
        stamp.mtimeNs = static_cast<int64_t>(st.st_mtim.tv_sec) * 1000000000 + st.st_mtim.tv_nsec;
        stamp.size = static_cast<int64_t>(st.st_size);
    }
    return stamp;
}

ConfigFileStamp g_LastFailedStamp{};
bool g_HasFailedStamp = false;

void PollSettings() {
    const auto now = std::chrono::steady_clock::now();
    if (g_ConfigStampValid && now < g_NextConfigPoll) return;
    g_NextConfigPoll = now + kConfigPollInterval;

    const auto path = GetConfigJsonPath();
    const ConfigFileStamp stamp = StatConfigFile(path);
    if (g_ConfigStampValid && stamp == g_ConfigStamp) return;

    // Keys missing from the file fall back to the built-in defaults, as at startup
    SharedConfigPayload cfg = MakeDefaultPayload();
    char logBuf[512];
    const JsonLoadResult result = LoadPayloadFromJson(cfg);
    if (result == JsonLoadResult::Failed) {
        // Keep the current settings and try again next second (the stamp is not recorded, so a file that
        // could not be opened is retried even if its time and size stay the same). Log once per stamp.
        if (!g_HasFailedStamp || !(stamp == g_LastFailedStamp)) {
            g_LastFailedStamp = stamp;
            g_HasFailedStamp = true;
            std::snprintf(logBuf, sizeof(logBuf),
                "[RoyFingerSmoother] %s could not be read or parsed; keeping the current settings.\n", path.c_str());
            LogMsg(logBuf);
        }
        g_ConfigStampValid = true;  // still wait for the next poll interval
        return;
    }
    g_HasFailedStamp = false;
    g_ConfigStamp = stamp;
    g_ConfigStampValid = true;
    if (result == JsonLoadResult::Missing) {
        std::snprintf(logBuf, sizeof(logBuf),
            "[RoyFingerSmoother] %s not found; using built-in defaults.\n", path.c_str());
    } else {
        std::snprintf(logBuf, sizeof(logBuf),
            "[RoyFingerSmoother] Settings loaded from %s (masterEnabled=%u linkLeftRight=%u).\n",
            path.c_str(), cfg.masterEnabled, cfg.linkLeftRight);
    }
    if (cfg.masterEnabled == 0) g_StreamsStale.store(true, std::memory_order_relaxed);
    {
        std::lock_guard<std::mutex> lock(g_ConfigMutex);
        g_ActiveConfig = cfg;
    }
    LogMsg(logBuf);
}

nlohmann::ordered_json HandToJson(const HandConfigBlock& hand) {
    static const char* kKeys[6] = {"thumb", "index", "middle", "ring", "pinky", "aux"};
    // Rounded so the file shows 1.2, not the float's 1.2000000476837158
    const auto r = [](float v) { return std::round(static_cast<double>(v) * 1000.0) / 1000.0; };
    nlohmann::ordered_json j;
    for (int i = 0; i < 6; ++i) {
        const FingerParamBlock& f = hand.fingers[i];
        j[kKeys[i]] = {{"enabled", f.enabled != 0}, {"minCutoff", r(f.minCutoff)}, {"beta", r(f.beta)},
                       {"dCutoff", r(f.dCutoff)}, {"deadzoneDeg", r(f.deadzoneDeg)}};
    }
    return j;
}

// Writes the built-in defaults to config.json so there is a file to edit. An existing file is never
// replaced: the defaults go to a temporary file that is hard-linked into place, which fails if
// config.json was created in the meantime.
void WriteDefaultConfigIfMissing(const std::filesystem::path& path) {
    if (path.empty() || StatConfigFile(path).exists) return;
    const SharedConfigPayload cfg = MakeDefaultPayload();
    nlohmann::ordered_json j;
    j["masterEnabled"] = cfg.masterEnabled != 0;
    j["linkLeftRight"] = cfg.linkLeftRight != 0;
    j["left"] = HandToJson(cfg.left);
    j["right"] = HandToJson(cfg.right);

    std::error_code ec;
    std::filesystem::create_directories(path.parent_path(), ec);
    // A new, unique temporary file (O_EXCL): an existing file or link of that name is never opened
    const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
    const auto tmp = path.parent_path() /
        ("config.json.tmp-" + std::to_string(::getpid()) + "-" + std::to_string(stamp));
    const std::string text = j.dump(2) + "\n";
    bool ok = false;
    const int fd = ::open(tmp.c_str(), O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0644);
    if (fd >= 0) {
        ok = ::write(fd, text.data(), text.size()) == static_cast<ssize_t>(text.size());
        ok = (::close(fd) == 0) && ok;
    }
    const bool lost = ok && ::link(tmp.c_str(), path.c_str()) != 0;
    const int linkErr = errno;
    if (fd >= 0) ::unlink(tmp.c_str());
    if (lost && linkErr == EEXIST) return;  // created by someone else meanwhile: keep theirs
    ok = ok && !lost;

    char logBuf[600];
    std::snprintf(logBuf, sizeof(logBuf), ok
        ? "[RoyFingerSmoother] Wrote the built-in defaults to %s.\n"
        : "[RoyFingerSmoother] Could not write the built-in defaults to %s.\n", path.c_str());
    LogMsg(logBuf);
}

void InitSettings() {
    WriteDefaultConfigIfMissing(GetConfigJsonPath());
    g_ConfigStampValid = false;
    PollSettings();
}

void CleanupSettings() {}  // nothing is held open between polls

// -----------------------------------------------------------------------------
// Hooks (Linux): the vtable slot itself is repointed to the detour. Vtables live in read-only memory
// (RELRO), so the page is made writable just for the pointer store. Every object sharing that vtable,
// i.e. every driver's IVRDriverInput of that class, then calls the detour. The slot address is what
// identifies a hook: two vtables pointing at the same function both need patching.
// -----------------------------------------------------------------------------
struct VtableHook {
    void** slot;
    void* original;
    void* detour;
    bool patched;  // the slot currently holds our detour (as far as we know)
};
constexpr int kMaxVtableHooks = 3 * kMaxHookSlots;  // CreateScalar, CreateSkeleton, UpdateSkeleton
VtableHook g_VtableHooks[kMaxVtableHooks] = {};
int g_VtableHookCount = 0;

// Protection of the mapping that contains addr (from /proc/self/maps), or -1 if there is none
int MappingProtection(const void* addr) {
    std::FILE* maps = std::fopen("/proc/self/maps", "re");
    if (!maps) return -1;
    const auto a = reinterpret_cast<uintptr_t>(addr);
    int prot = -1;
    char line[4096 + 128];  // PATH_MAX plus the fields before the path
    while (std::fgets(line, sizeof(line), maps)) {
        unsigned long lo = 0, hi = 0;
        char perms[5] = {};
        if (std::sscanf(line, "%lx-%lx %4s", &lo, &hi, perms) != 3) continue;
        if (a >= lo && a < hi) {
            prot = (perms[0] == 'r' ? PROT_READ : 0) | (perms[1] == 'w' ? PROT_WRITE : 0) |
                   (perms[2] == 'x' ? PROT_EXEC : 0);
            break;
        }
    }
    std::fclose(maps);
    return prot;
}

// Replaces *slot with desired only if it still holds expected, so a pointer another component stored
// in the meantime is never overwritten. A slot is 8-byte aligned and never crosses a page.
bool WriteVtableSlot(void** slot, void* expected, void* desired) {
    const int prot = MappingProtection(slot);
    if (prot < 0) return false;
    const auto pageSize = static_cast<uintptr_t>(sysconf(_SC_PAGESIZE));
    void* page = reinterpret_cast<void*>(reinterpret_cast<uintptr_t>(slot) & ~(pageSize - 1));
    const bool makeWritable = (prot & PROT_WRITE) == 0;
    if (makeWritable && mprotect(page, pageSize, prot | PROT_WRITE) != 0) return false;
    void* current = expected;
    const bool stored = __atomic_compare_exchange_n(
        slot, &current, desired, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
    if (makeWritable && mprotect(page, pageSize, prot) != 0) {
        LogMsg("[RoyFingerSmoother] WARNING: could not restore the protection of a vtable page.\n");
    }
    return stored;
}

void* HookKey(void** slot) { return slot; }
bool HookBackendInit() {
    g_VtableHookCount = 0;
    return true;
}
bool HookCreate(void** slot, void* detour, void** original) {
    if (g_VtableHookCount >= kMaxVtableHooks) return false;
    void* current = __atomic_load_n(slot, __ATOMIC_SEQ_CST);
    if (current == detour) return false;  // already ours: recording it as the original would recurse
    *original = current;
    g_VtableHooks[g_VtableHookCount++] = {slot, current, detour, false};
    return true;
}
// Stops at the first slot that cannot be patched; the caller then runs HookDisableAll for the patched ones
bool HookEnableAll() {
    for (int i = 0; i < g_VtableHookCount; ++i) {
        VtableHook& hook = g_VtableHooks[i];
        if (!WriteVtableSlot(hook.slot, hook.original, hook.detour)) return false;
        hook.patched = true;
    }
    return true;
}
// Puts back the original pointer of every patched slot that still holds our detour. Returns false if a
// slot could not be restored; its record is kept (the detour stays in pass-through for the process lifetime).
bool HookDisableAll() {
    bool allRestored = true;
    for (int i = 0; i < g_VtableHookCount; ++i) {
        VtableHook& hook = g_VtableHooks[i];
        if (!hook.patched) continue;
        if (WriteVtableSlot(hook.slot, hook.detour, hook.original)) {
            hook.patched = false;
        } else if (__atomic_load_n(hook.slot, __ATOMIC_SEQ_CST) != hook.detour) {
            // Someone else replaced the slot after us (they may call our detour as their original):
            // leave their pointer alone; our detour keeps passing through
            allRestored = false;
        } else {
            allRestored = false;  // could not make the page writable
        }
    }
    return allRestored;
}
// Only used before any slot was patched
void HookBackendUninit() { g_VtableHookCount = 0; }

#endif  // _WIN32

// -----------------------------------------------------------------------------
// Stopping the hooks (shared by Cleanup() and a failed Init())
// Switches new calls to pass-through, disables the hooks and waits for counted calls to leave.
// Returns true if no counted call is still running. The trampolines are never released (see above).
// -----------------------------------------------------------------------------
bool StopHooksAndDrain() {
    g_ShuttingDown.store(true, std::memory_order_seq_cst);
    if (!HookDisableAll()) {
        LogMsg("[RoyFingerSmoother] WARNING: not every hook could be disabled; they stay in pass-through.\n");
    }

    // Always wait a minimum grace period, even if the counter is 0, so threads preempted between the
    // detour entry and fetch_add(1) can move on (MinHook does not rewind RIP in that window)
    std::this_thread::sleep_for(kCleanupMinGrace);

    // Wait up to 500 ms for threads running a detour to leave
    for (int i = 0; i < 500 && g_ActiveHookCalls.load(std::memory_order_seq_cst) > 0; ++i) {
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return g_ActiveHookCalls.load(std::memory_order_seq_cst) == 0;
}

#ifdef _WIN32
// Pins the DLL until process exit, so the detours' code stays mapped even if vrserver.exe calls
// FreeLibrary after Cleanup() or after a failed Init(). Done before any hook is enabled.
bool PinSelfModule() {
    HMODULE selfModule = nullptr;
    return GetModuleHandleExW(
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&LogMsg),
        &selfModule) != 0;
}
#else
bool PinSelfModule() { return true; }  // the .so is linked with -z nodelete (stays mapped after dlclose)
#endif

// -----------------------------------------------------------------------------
// SteamVR driver provider
// -----------------------------------------------------------------------------
class FingerSmootherProvider : public vr::IServerTrackedDeviceProvider {
public:
    vr::EVRInitError Init(vr::IVRDriverContext* pDriverContext) override {
        // Once the hooks were enabled in this process, a second Init() is refused: the trampolines and the
        // original pointers of the first one are kept for the process lifetime (a thread may still be
        // about to call them), a slot may not have been restorable, and hooking it again would record our
        // own detour as the original. SteamVR normally loads a driver once per vrserver.exe process.
        // This is checked before VR_INIT_SERVER_DRIVER_CONTEXT so the previous context pointer is kept
        // (threads still in flight after a timed-out Cleanup() may use it). The previous context object
        // may already be destroyed by vrserver, so log through a logger obtained directly from the new
        // pDriverContext instead of LogMsg (previous context).
        if (g_HooksEverEnabled.load(std::memory_order_seq_cst)) {
            constexpr const char* kRefusedMsg =
                "[RoyFingerSmoother] Init refused: the hooks were already installed once in this process.\n";
#ifdef _WIN32
            OutputDebugStringA(kRefusedMsg);
#endif
            if (pDriverContext) {
                vr::EVRInitError logErr = vr::VRInitError_None;
                auto* log = static_cast<vr::IVRDriverLog*>(
                    pDriverContext->GetGenericInterface(vr::IVRDriverLog_Version, &logErr));
                if (log && logErr == vr::VRInitError_None) {
                    log->Log(kRefusedMsg);
                }
            }
            return vr::VRInitError_Driver_Failed;
        }

        VR_INIT_SERVER_DRIVER_CONTEXT(pDriverContext);

#ifdef ROY_SMOOTHER_OWNER
        if (!owner::allowStartup()) {
            LogMsg("[RoyOwner] Registration or legacy-map preflight failed. No hooks installed.\n");
            return vr::VRInitError_Driver_Failed;
        }
#endif
        InitSettings();
#ifdef ROY_SMOOTHER_OWNER
        if (!g_SharedMem || !alpha::compatible() || !owner::noLegacyMapping()) {
            LogMsg("[RoyOwner] Missing or conflicting mappings. No hooks installed.\n");
            CleanupSettings();
            return vr::VRInitError_Driver_Failed;
        }
#endif

        if (!HookBackendInit()) {
            LogMsg("[RoyFingerSmoother] Hook setup failed.\n");
            CleanupSettings();
            return vr::VRInitError_Driver_Failed;
        }

        // Probe IVRDriverInput_003 / _004 / _005 and hook each unique vtable entry
        // Common vtable order: 5=CreateSkeletonComponent, 6=UpdateSkeletonComponent
        struct InterfaceTarget {
            const char* version;
            uint32_t maskBit;
        };
        // 005 was added in SteamVR 2.18 (used by the Steam Frame vrlink driver).
        // openvr_driver.h on OpenVR master confirms that 005 has the same vtable order as 004.
        constexpr InterfaceTarget kTargets[kMaxHookSlots] = {
            {"IVRDriverInput_003", 1u << 0},
            {"IVRDriverInput_004", 1u << 1},
            {"IVRDriverInput_005", 1u << 2}
        };
        void* const kScalarDetours[kMaxHookSlots] = {
            reinterpret_cast<void*>(&HookedCreateScalarComponent<0>),
            reinterpret_cast<void*>(&HookedCreateScalarComponent<1>),
            reinterpret_cast<void*>(&HookedCreateScalarComponent<2>)};
        void* const kCreateDetours[kMaxHookSlots] = {
            reinterpret_cast<void*>(&HookedCreateSkeletonComponent<0>),
            reinterpret_cast<void*>(&HookedCreateSkeletonComponent<1>),
            reinterpret_cast<void*>(&HookedCreateSkeletonComponent<2>)};
        void* const kUpdateDetours[kMaxHookSlots] = {
            reinterpret_cast<void*>(&HookedUpdateSkeletonComponent<0>),
            reinterpret_cast<void*>(&HookedUpdateSkeletonComponent<1>),
            reinterpret_cast<void*>(&HookedUpdateSkeletonComponent<2>)};

        void* hookedCreateAddrs[kMaxHookSlots] = {};
        void* hookedUpdateAddrs[kMaxHookSlots] = {};
        void* hookedScalarAddrs[kMaxHookSlots] = {};
        int createSlot = 0;
        int updateSlot = 0;
        int scalarSlot = 0;
        g_HookedInterfaceMask = 0;
        g_ShuttingDown.store(false);

        for (const auto& target : kTargets) {
            vr::EVRInitError err = vr::VRInitError_None;
            void* iface = pDriverContext->GetGenericInterface(target.version, &err);
            if (!iface || err != vr::VRInitError_None) {
                char probeBuf[160];
                std::snprintf(probeBuf, sizeof(probeBuf),
                    "[RoyFingerSmoother] %s not available (err=%d).\n", target.version, static_cast<int>(err));
                LogMsg(probeBuf);
                continue;
            }

            // Slots: 2=CreateScalarComponent (diagnostic log only), 5=CreateSkeletonComponent,
            // 6=UpdateSkeletonComponent. *Addr is the dedup key (see HookKey).
            void** vtable = *reinterpret_cast<void***>(iface);
            void* scalarAddr = HookKey(&vtable[2]);
            void* createAddr = HookKey(&vtable[5]);
            void* updateAddr = HookKey(&vtable[6]);

            bool scalarAlready = false;
            for (int i = 0; i < scalarSlot; ++i) {
                if (hookedScalarAddrs[i] == scalarAddr) scalarAlready = true;
            }
            if (!scalarAlready && scalarSlot < kMaxHookSlots) {
                void* detour = kScalarDetours[scalarSlot];
                if (HookCreate(&vtable[2], detour, reinterpret_cast<void**>(&g_OrigCreateScalar[scalarSlot]))) {
                    hookedScalarAddrs[scalarSlot++] = scalarAddr;
                }
            }

            bool createAlready = false;
            for (int i = 0; i < createSlot; ++i) {
                if (hookedCreateAddrs[i] == createAddr) createAlready = true;
            }
            if (!createAlready && createSlot < kMaxHookSlots) {
                void* detour = kCreateDetours[createSlot];
                if (HookCreate(&vtable[5], detour, reinterpret_cast<void**>(&g_OrigCreate[createSlot]))) {
                    hookedCreateAddrs[createSlot++] = createAddr;
                }
            }

            bool updateAlready = false;
            for (int i = 0; i < updateSlot; ++i) {
                if (hookedUpdateAddrs[i] == updateAddr) updateAlready = true;
            }
            if (!updateAlready && updateSlot < kMaxHookSlots) {
                void* detour = kUpdateDetours[updateSlot];
                if (HookCreate(&vtable[6], detour, reinterpret_cast<void**>(&g_OrigUpdate[updateSlot]))) {
                    hookedUpdateAddrs[updateSlot++] = updateAddr;
                    g_HookedInterfaceMask |= target.maskBit;
                }
            } else if (updateAlready) {
                // Versions sharing the same vtable address are all treated as hooked
                g_HookedInterfaceMask |= target.maskBit;
            }
        }

#ifdef ROY_SMOOTHER_OWNER
        if (updateSlot == 0 || createSlot == 0) {
#else
        if (updateSlot == 0) {
#endif
            LogMsg("[RoyFingerSmoother] No IVRDriverInput interface could be hooked.\n");
            HookBackendUninit();
            CleanupSettings();
            return vr::VRInitError_Driver_Failed;
        }

        if (!PinSelfModule()) {
            // Without the pin, an unload could unmap the detours while a thread is still in one
            LogMsg("[RoyFingerSmoother] Failed to pin the driver module; the hooks are not installed.\n");
            HookBackendUninit();  // nothing is enabled yet, so releasing is safe
            CleanupSettings();
            return vr::VRInitError_Driver_Failed;
        }

        // From here on the hooks may be live (MinHook and the vtable writes enable them one by one)
        g_HooksEverEnabled.store(true, std::memory_order_seq_cst);
        if (!HookEnableAll()) {
            LogMsg("[RoyFingerSmoother] Enabling the hooks failed; undoing the ones already enabled.\n");
            if (StopHooksAndDrain()) {
                CleanupSettings();
            }
            // The driver context is kept: vrserver unloads the driver after a failed Init() anyway, and
            // the module is pinned, so threads still in a detour find valid pointers
            return vr::VRInitError_Driver_Failed;
        }

#ifdef _WIN32
        if (g_SharedMem) {
            InterlockedExchange(
                reinterpret_cast<volatile LONG*>(&g_SharedMem->status.hookedInterfaceMask),
                static_cast<LONG>(g_HookedInterfaceMask));
        }
#endif

        char logBuf[128];
        std::snprintf(
            logBuf, sizeof(logBuf),
            "[RoyFingerSmoother] Hooks installed (mask=0x%X, updateSlots=%d).\n",
            g_HookedInterfaceMask, updateSlot);
        LogMsg(logBuf);

        return vr::VRInitError_None;
    }

    void Cleanup() override {
        // 1. Pass-through for new calls, disable the hooks, wait for counted calls to leave
        const bool drained = StopHooksAndDrain();

        // 2. The trampolines are never released (HookBackendUninit is not called once the hooks were
        //    enabled): a thread that read one before the hooks were disabled may still call it.
        if (drained) {
            // 3. Release only once no counted thread can reference the shared memory / driver context
            {
                std::lock_guard<std::mutex> lock(g_StateMutex);
                g_HandleInfo.clear();
                g_StreamStates.clear();
                g_LoggedFirstHit = false;
            }
            CleanupSettings();
            VR_CLEANUP_SERVER_DRIVER_CONTEXT();
        } else {
            // On timeout, intentionally keep the shared memory view and the driver context to avoid
            // vrserver.exe crashes from null VRDriverLog()/VRProperties() in running threads (the OS
            // reclaims them at process exit)
            LogMsg("[RoyFingerSmoother] Cleanup: hook calls still in flight; keeping the shared memory and the driver context.\n");
        }
    }

    const char* const* GetInterfaceVersions() override {
        return vr::k_InterfaceVersions;
    }

    void RunFrame() override {
        PollSettings();
    }

    bool ShouldBlockStandbyMode() override { return false; }
    void EnterStandby() override {}
    void LeaveStandby() override {}
};

FingerSmootherProvider g_DriverProvider;

}  // namespace

ROY_EXPORT void* HmdDriverFactory(
    const char* pInterfaceName,
    int* pReturnCode) {
    if (pInterfaceName &&
        0 == std::strcmp(vr::IServerTrackedDeviceProvider_Version, pInterfaceName)) {
#ifdef ROY_SMOOTHER_OWNER
        OwnerUse expected=OwnerUse::Idle;
        if (!g_OwnerUse.compare_exchange_strong(expected,OwnerUse::Driver) && expected!=OwnerUse::Driver) {
            if (pReturnCode) *pReturnCode=vr::VRInitError_Driver_Failed;
            return nullptr;
        }
#endif
        if (pReturnCode) {
            *pReturnCode = vr::VRInitError_None;
        }
        return &g_DriverProvider;
    }
    if (pReturnCode) {
        *pReturnCode = vr::VRInitError_Init_InterfaceNotFound;
    }
    return nullptr;
}

#ifdef ROY_SMOOTHER_OWNER
#include "owner_isolated.hpp"
#endif
