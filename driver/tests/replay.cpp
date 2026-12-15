// Windows x64, no driver loading, hooks, real maps, device, settings or SteamVR.
// handler.inc is generated from the driver under test. Only clock reads change.
#include <cstdint>
static std::uint64_t testMs;
#include "handler.inc"
#include <vector>

namespace {
#define CHECK(expr) do { if (!(expr)) { \
    std::fprintf(stderr, "FAIL at line %d: %s\n", __LINE__, #expr); std::exit(1); } } while (0)
using Pose = std::array<vr::VRBoneTransform_t, kHandBoneCount>;
using Trace = std::vector<Pose>;
constexpr int ticks = 180;
Pose captured{};
unsigned calls{};
vr::EVRInputError result = vr::VRInputError_None;
SharedMemoryBlock settings{};

vr::EVRInputError sink(vr::IVRDriverInput*, vr::VRInputComponentHandle_t, vr::EVRSkeletalMotionRange,
                       const vr::VRBoneTransform_t* poses, uint32_t n) {
    CHECK(n == kHandBoneCount);
    ++calls;
    std::memcpy(captured.data(), poses, sizeof(captured));
    return result;
}

Pose input(int t, int hand) {
    Pose raw{};
    for (int i = 0; i < kHandBoneCount; ++i) {
        const double angle = (52 + 49 * std::sin((t-16)*.119 + hand*.3 + i*.01)) * 3.141592653589793 / 360;
        raw[i].orientation = {float(std::cos(angle)), 0, 0, float(std::sin(angle))};
        raw[i].position = {{.001f*i, .002f*hand, .0001f*t, 1}};
    }
    return raw;
}

void push(const Pose& pose, int h, int range) {
    calls = 0;
    const auto err = HandleUpdateSkeleton(sink, nullptr, 10+h, vr::EVRSkeletalMotionRange(range),
                                          pose.data(), uint32_t(pose.size()));
    CHECK(err == result && calls == 1);
}

void save(const char* path, const Trace& trace) {
    std::ofstream f(path, std::ios::binary);
    f.write(reinterpret_cast<const char*>(trace.data()), trace.size()*sizeof(Pose));
    f.close();
    CHECK(f);
}

#ifdef ROY_SMOOTHER_PREVIEW
alpha::Channel channel{};
alpha::Finger standard[2][2]{};
std::ofstream csv;
unsigned observed = 0;
double maxAngle = 0;

void loadProfiles(const char* path) {
    std::ifstream file(path);
    auto doc = nlohmann::json::parse(file);
    for (int h : {0,1}) for (int f : {0,1}) {
        const auto key = std::string(h ? "right|" : "left|") + (f ? "pinky" : "ring");
        auto& finger = standard[h][f];
        finger.level = 50;
        finger.open = finger.dead = 25;
        for (int i=0; i<3; ++i) {
            const auto& j = doc.at("fingers").at(key).at("joints").at(std::to_string(17+5*f+i));
            auto& out = finger.joints[i];
            for (int k=0; k<4; ++k) out.o[k] = j.at("o").at(k);
            for (int k=0; k<3; ++k) out.u[k] = j.at("u").at(k);
            out.c = j.at("C");
            out.sigma = j.at("sigma");
            out.target = out.c + std::min(out.c*.2, 10.);
        }
    }
}

void vectors(const char* path) {
    std::ifstream file(path);
    auto doc = nlohmann::json::parse(file);
#ifdef ROY_SMOOTHER_OWNER
    std::ofstream out("owner_bend.csv");
#else
    std::ofstream out("bend.csv");
#endif
    out.precision(17);
    out << "case,expected,actual,abs_error\n";
    unsigned n = 0;
    double worst = 0;
    for (const auto& row : doc.at("cases")) {
        const auto& v = row.at("in");
        alpha::Joint j{{1,0,0,0},{1,0,0},v.at(1),v.at(2),v.at(3)};
        alpha::Finger f{};
        f.dead = v.at(4); f.level = v.at(5); f.open = v.at(6);
        const double y = alpha::bend(v.at(0),j,f), expected = row.at("out");
        const double err = std::abs(y-expected);
        out << ++n << ',' << expected << ',' << y << ',' << err << '\n';
        worst = std::max(worst, err);
        CHECK(err <= 1e-12 && std::abs(y) <= 10);
    }
    CHECK(n==136 && out);
    std::printf("bend: %u/136, worst absolute error %.17g\n", n, worst);
}

void command(int mode, int t) {
    auto& slot = channel.command;
    slot.seq++;
    auto& cmd = slot.data;
    cmd = {};
    cmd.time = testMs;
    if (mode && t) {
        cmd.revision = 0x1234000000000000ull + t;
        for (int h : {0,1}) for (int k : {0,1}) {
            if (t<90 && k!=h) continue; // first half: only left ring and right pinky
            auto& f = cmd.finger[h][k];
            f = standard[h][k];
            f.gen = channel.frame[h].data.gen;
            if (mode==2) {  // synthetic personal profile, not imported measurements
                f.dead = 48; f.level = 90; f.open = 5;
                for (auto& j : f.joints) {
                    j.c *= .75;
                    j.target = j.c + std::min(.2*j.c,10.);
                }
            }
        }
    }
    slot.seq++;
}

double distance(vr::HmdQuaternionf_t p, vr::HmdQuaternionf_t q) {
    const double a=p.w, b=p.x, c=p.y, d=p.z;
    const double w=a*q.w+b*q.x+c*q.y+d*q.z;
    const double x=a*q.x-b*q.w-c*q.z+d*q.y;
    const double y=a*q.y-c*q.w-d*q.x+b*q.z;
    const double z=a*q.z-d*q.w-b*q.y+c*q.x;
    return std::atan2(std::sqrt(x*x+y*y+z*z), std::abs(w))*360/3.141592653589793;
}

void checkFrame(const alpha::Frame& frame, const Pose& raw, const Pose& smoothed, int h) {
    CHECK(frame.time==testMs && frame.gen && frame.serial);
#ifdef ROY_SMOOTHER_OWNER
    bool stale=false;
    for (const auto& f:channel.command.data.finger[h]) if (f.gen && f.gen!=frame.gen) stale=true;
    CHECK(frame.revision==(stale ? 0 : channel.command.data.revision));
#else
    CHECK(frame.revision==channel.command.data.revision);
#endif
    const int bones[] = {0,1,16,17,18,19,20,21,22,23,24,25,29,30};
    for (int j=0; j<14; ++j) for (int a : {0,1}) {
        const auto& ref = (a ? smoothed : raw)[bones[j]];
        const auto p = frame.pose[a][j];
        CHECK(!std::memcmp(p, ref.position.v, 12));
        CHECK(!std::memcmp(p+3, &ref.orientation, 16));
    }
    // One direct B2 evaluation against the pre-Assist reference must equal actual output.
    Pose expected = smoothed;
    for (int k : {0,1}) {
        const auto& f = channel.command.data.finger[h][k];
        CHECK(alpha::apply(k, f, frame, expected.data()) == frame.delta[k]);
    }
    CHECK(!std::memcmp(captured.data(), expected.data(), sizeof(Pose)));
}
#endif

Trace replay(int mode, bool observer, const Trace* reference = nullptr) {
    g_HandleInfo.clear();
    g_StreamStates.clear();
    g_StreamsStale = false;
    g_LoggedFirstHit = true; // no calls into the external logger
    g_ActiveConfig = MakeDefaultPayload();
    g_LastAppliedRevision = 0;
    settings = {};
    g_SharedMem = &settings;
#ifdef ROY_SMOOTHER_PREVIEW
    channel = {};
    channel.magic = alpha::magic;
    alpha::link = &channel;
    unsigned changes[2][2]{};
    unsigned published[2]{};
#endif
    for (int h : {0,1}) {
        auto& info = g_HandleInfo[10+h];
        info.side = h ? HandSide::Right : HandSide::Left;
        info.container = 20+h;
#ifdef ROY_SMOOTHER_PREVIEW
        info.hand = h;
        info.verified = true; // synthetic Roy; property predicates are tested separately
        alpha::streams[h] = {};
#ifdef ROY_SMOOTHER_OWNER
        info.device[0]=char('A'+h);
        info.seen=info.verifiedAt=1000;
#endif
#endif
    }
    Trace trace;
    trace.reserve(4*ticks);
    for (int t=0; t<ticks; ++t) {
        testMs = 1000 + 11*t;
        auto cfg = MakeDefaultPayload();
        cfg.configRevision = 2*t+2;
        if (t>=45 && t<100) {
            cfg.linkLeftRight = 0;
            cfg.left.fingers[3].beta = .03f;
            cfg.left.fingers[5].enabled = 0;
            cfg.right.fingers[4].enabled = 0;
        }
        if (t>=120 && t<125) cfg.masterEnabled = 0;
        settings.payload = cfg;
        PollSharedMemory();
        CHECK(g_ActiveConfig.configRevision == cfg.configRevision);
#ifdef ROY_SMOOTHER_PREVIEW
        if (t) command(mode,t); // no writer at all on the first tick
        const auto original = channel.command;
#endif
        for (int h : {0,1}) for (int r : {0,1}) {
            const Pose raw = input(t,h);
#ifdef ROY_SMOOTHER_PREVIEW
#ifdef ROY_SMOOTHER_OWNER
            g_HandleInfo.at(10+h).verifiedAt=testMs;
#endif
            const auto seq = channel.frame[h].seq;
#endif
            push(raw,h,r);
            if (!cfg.masterEnabled) CHECK(!std::memcmp(raw.data(), captured.data(), sizeof(Pose)));
#ifdef ROY_SMOOTHER_PREVIEW
            const auto& baseline = reference ? reference->at(trace.size()) : captured;
            const auto& slot = channel.frame[h];
            const auto& frame = slot.data;
            const bool publishedNow = r==1 && cfg.masterEnabled;
            CHECK(slot.seq == seq + (publishedNow ? 2 : 0));
            if (publishedNow) {
                CHECK(frame.serial==++published[h]);
                checkFrame(frame,raw,baseline,h);
                if (observer) {
                    const alpha::Frame copy = frame; // model extra non-consuming snapshot reads
                    CHECK(copy.time==testMs && copy.serial==published[h] && slot.seq==seq+2);
                    ++observed;
                }
            }
            uint32_t changedMask = 0;
            for (int i=0; i<kHandBoneCount; ++i) {
                const auto& a = baseline[i];
                const auto& b = captured[i];
                CHECK(!std::memcmp(&a.position,&b.position,sizeof(a.position)));
                if (!std::memcmp(&a.orientation,&b.orientation,sizeof(a.orientation))) continue;
                CHECK(mode && publishedNow && ((i>=17 && i<=19) || (i>=22 && i<=24)));
                const int k = i>=22;
                CHECK(channel.command.data.finger[h][k].gen==frame.gen);
                const double delta = distance(a.orientation,b.orientation);
                CHECK(delta<=10.00002);
                maxAngle = std::max(maxAngle,delta);
                ++changes[h][k];
                changedMask |= 1u<<i;
            }
            CHECK(!std::memcmp(&channel.command,&original,sizeof(original)));
            CHECK(!std::memcmp(&settings.payload,&cfg,sizeof(cfg)));
            csv << mode << ',' << observer << ',' << testMs << ',' << h << ',' << r << ',' << cfg.masterEnabled
                << ',' << publishedNow << ',' << (publishedNow ? frame.gen : 0) << ',' << (publishedNow ? frame.serial : 0)
                << ',' << (publishedNow ? frame.revision : 0) << ',' << (publishedNow ? frame.delta[0] : 0)
                << ',' << (publishedNow ? frame.delta[1] : 0) << ',' << changedMask << '\n';
#endif
            trace.push_back(captured);
        }
    }
    CHECK(settings.status.skeletonHookHits==4*ticks);
#ifdef ROY_SMOOTHER_PREVIEW
    for (int h : {0,1}) {
        CHECK(published[h]==ticks-5);
        for (int k : {0,1}) CHECK((changes[h][k]>0)==(mode!=0));
    }
    std::printf("mode=%d reader=%d R1 reports=%u/%u changed rotations L=%u/%u R=%u/%u\n",
                mode,observer,published[0],published[1],changes[0][0],changes[0][1],changes[1][0],changes[1][1]);
#endif
    return trace;
}

#ifdef ROY_SMOOTHER_PREVIEW
void commandGuards(const Pose& hand) {
    channel = {};
    channel.magic = alpha::magic;
    alpha::Stream stream{};
    auto sample = [&](alpha::U now, bool active) {
        Pose sent = hand;
        alpha::Frame frame{};
        stream.sample(0,1,now,hand.data(),sent.data(),frame);
        CHECK((std::memcmp(sent.data(),hand.data(),sizeof(Pose))!=0) == active);
        return frame;
    };
    auto& cmd = channel.command.data;
    cmd.time=1000; cmd.revision=5;
    auto& finger = cmd.finger[0][0];
    finger=standard[0][0];
    finger.gen=1;
    CHECK(sample(1000,false).gen==1); // zero sequence
    channel.command.seq=1;
    CHECK(!sample(1000,false).revision);
    channel.command.seq=2;
    CHECK(sample(1000,true).revision==5);
    CHECK(sample(1400,true).gen==1); // exactly 400 ms still valid
    CHECK(sample(1401,false).gen==2);
    cmd.time=1401;
#ifdef ROY_SMOOTHER_OWNER
    CHECK(!sample(1401,false).revision); // Owner.3 rejects the acknowledgement too
#else
    CHECK(sample(1401,false).gen==2); // archived preview: no output even though revision may echo
#endif
    finger.gen=2;
    CHECK(sample(1401,true).delta[0]>0);
    channel.magic=0xA102; // unsupported version
#ifdef ROY_SMOOTHER_OWNER
    channel.magic=0xA101; // old Owner.2
#endif
    CHECK(sample(1401,false).time==0);
    channel.magic=alpha::magic;
    CHECK(sample(1402,false).gen!=2);
    finger.gen=stream.gen;
    cmd.time=1404;
    CHECK(!sample(1403,false).revision); // future
    cmd.time=1403;
    finger.level=101;
    sample(1403,false);
    finger.level=50;
    CHECK(sample(1403,true).delta[0]>0);
    cmd.revision=0;
    sample(1403,false); // immediate OFF
    cmd.revision=6;
    cmd.time=1804;
    CHECK(sample(1804,false).gen!=finger.gen); // input gap despite fresh command
    alpha::link=nullptr;
    CHECK(sample(1804,false).time==0);
    std::puts("PASS command: odd writer, lease at 400/401 ms, old generation, bad magic, future, invalid level, immediate OFF, gap");
}
#endif
#ifdef REFERENCE_OWNER2
void guards() {}
#elif defined(ROY_SMOOTHER_OWNER)
#include "owner_guards.hpp"
#elif defined(ROY_SMOOTHER_PREVIEW)
void guards() {
    CHECK(alpha::hand("/skeleton/hand/left")==0 && alpha::hand("/skeleton/hand/right")==1);
    CHECK(alpha::hand(nullptr)==-1 && alpha::hand("/other/left")==-1);
    CHECK(alpha::identity(0,"Roy_Left","frame_controller",1));
    CHECK(!alpha::identity(0,"Roy_Right","frame_controller",1));
    CHECK(!alpha::identity(1,"Roy_Right","frame_controller",1));
    CHECK(!alpha::identity(1,"Roy_Right","other",2));
    CHECK(alpha::identity(1,"Roy_Right","frame_controller",0));

    auto& slot = channel.frame[0];
    const auto seq = slot.seq;
    const Pose hand = input(32,0);
    const auto previous = g_HandleInfo[10];
    g_HandleInfo[10].verified = false;
    ++g_HandleInfo[10].instance;
    UpdateRoyVerification(10,previous,true);
    CHECK(!g_HandleInfo[10].verified); // old query returned after same-handle reuse
    push(hand,0,1);
    CHECK(slot.seq==seq);
    const auto current = g_HandleInfo[10];
    UpdateRoyVerification(10,current,true);
    CHECK(g_HandleInfo[10].verified);
    g_HandleInfo[42]=g_HandleInfo[10];
    push(hand,0,1);
    CHECK(slot.seq==seq);
    g_HandleInfo.erase(42);
    result=vr::VRInputError_InvalidHandle;
    push(hand,0,1);
    CHECK(slot.seq==seq);
    result=vr::VRInputError_None;
    const auto rev=g_LastAppliedRevision;
    settings.payload.configRevision=rev+2;
    settings.payload.magic=0;
    PollSharedMemory();
    CHECK(g_LastAppliedRevision==rev);

    commandGuards(hand);
    std::puts("PASS identity, ambiguity, sink failure, version, generation, OFF, freshness and command guards");
}
#endif
} // namespace

int main(int argc, char** argv) {
    static_assert(sizeof(Pose)==31*32);
#ifdef ROY_SMOOTHER_PREVIEW
    CHECK(argc==3);
#ifdef REFERENCE_OWNER2
    csv.open("owner2_replay.csv");
#elif defined(ROY_SMOOTHER_OWNER)
    csv.open("owner_replay.csv");
#else
    csv.open("replay.csv");
#endif
    csv.precision(17);
    csv << "mode,extra_reader,t_ms,hand,range,master,published,gen,serial,revision,ring_max,pinky_max,changed_bones_mask\n";
    loadProfiles(argv[2]);
    const auto off = replay(0,false);
#ifdef REFERENCE_OWNER2
    save("owner2_off.bin",off);
    csv.close();
    CHECK(csv);
    return 0;
#elif defined(ROY_SMOOTHER_OWNER)
    save("owner_off.bin",off);
#else
    save("preview_off.bin",off);
#endif
    for (int mode : {0,1,2}) {
        const auto a = mode==0 ? off : replay(mode,false,&off);
        const auto b = replay(mode,true,&off);
#ifdef ROY_SMOOTHER_OWNER
        if (mode) save(mode==1 ? "owner_standard.bin" : "owner_personal.bin",b);
#endif
        CHECK(a.size()==b.size() && !std::memcmp(a.data(),b.data(),a.size()*sizeof(Pose)));
    }
    csv.close();
    CHECK(csv && observed==3*2*(ticks-5));
    std::printf("PASS 3 extra-reader comparisons, %u observed snapshots, maximum angle %.9f deg\n",
                observed,maxAngle);
    vectors(argv[1]);
    guards();
#else
    save("baseline.bin",replay(0,false));
    std::puts("PASS baseline replay");
#endif
    return 0;
}
