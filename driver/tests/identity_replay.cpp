// Offline callback replay. handler.inc substitutes clock, logger and property
// source only. No driver load, hooks, device, real settings, maps or services.
#include <openvr_driver.h>
#include <cstdio>
#include <cstring>
#include <cstdint>
#include <vector>
using U=std::uint64_t;
static U testMs;
struct Properties {
    bool failure{}, duplicate{}, changed{};
    void GetStringProperty(U c, vr::ETrackedDeviceProperty prop, char* out, uint32_t n,
                           vr::ETrackedPropertyError* error) {
        const bool right=c==21;
        const char* value=prop==vr::Prop_ModelNumber_String ? (right?"Roy_Right":"Roy_Left")
            :prop==vr::Prop_ControllerType_String ? "frame_controller"
            :right?"B":duplicate?"B":changed?"C":"A";
        std::snprintf(out,n,"%s",value);
        *error=(failure && !right && prop==vr::Prop_ModelNumber_String)
             ? vr::TrackedProp_UnknownProperty : vr::TrackedProp_Success;
    }
    int GetInt32Property(U c,vr::ETrackedDeviceProperty,vr::ETrackedPropertyError* error=nullptr) {
        if(error) *error=vr::TrackedProp_Success;
        return c==21 ? 2:1;
    }
} fake;
static Properties* mockProperties() { return &fake; }
#include "handler.inc"

namespace {
#define REQUIRE(x) do { if(!(x)) { std::fprintf(stderr,"FAIL %s ms=%llu line=%d: %s\n", \
    scenario.c_str(),testMs,__LINE__,#x); std::exit(1); } } while(0)
std::string scenario;
using Pose=std::array<vr::VRBoneTransform_t,kHandBoneCount>;
using Trace=std::vector<Pose>;
Pose captured{};
std::ofstream csv;
std::ifstream stable;
#ifdef ROY_SMOOTHER_PREVIEW
alpha::Channel channel{};
#endif

void create(U key,U container,int hand) {
    auto make=[](vr::IVRDriverInput*,U,const char*,const char*,const char*,
                 vr::EVRSkeletalTrackingLevel,const vr::VRBoneTransform_t*,uint32_t,U*) {
        return vr::VRInputError_None; // prefilled synthetic key
    };
    const char* path=hand==0?"/skeleton/hand/left":hand==1?"/skeleton/hand/right":"/skeleton/other";
    REQUIRE(HandleCreateSkeleton(make,nullptr,container,path,path,nullptr,
            vr::EVRSkeletalTrackingLevel(0),nullptr,0,&key)==vr::VRInputError_None);
}
vr::EVRInputError sink(vr::IVRDriverInput*,U,vr::EVRSkeletalMotionRange,
                       const vr::VRBoneTransform_t* p,uint32_t n) {
    REQUIRE(n==kHandBoneCount);
    std::memcpy(captured.data(),p,sizeof captured);
    return vr::VRInputError_None;
}
double degrees(const Pose& a,const Pose& b) {
    double m=0;
    for(unsigned i=2;i<a.size();++i)
        m=std::max(m,double(QuatAngleRad(a[i].orientation,b[i].orientation))*kRadToDeg);
    return m;
}

Trace run(bool reader) {
    Trace result;
    for(const char* name:{"steady","startup","unknown","other","reconnect","late","reuse",
                          "property","serial","duplicate","pause399","pause400","pause401","capacity"}) {
        scenario=name;
        const U start=testMs+2000;
        testMs=start;
        g_HandleInfo.clear(); g_StreamStates.clear(); g_LoggedFirstHit=true; g_StreamsStale=false;
        g_ActiveConfig=MakeDefaultPayload();
        g_ActiveConfig.linkLeftRight=0;
        g_ActiveConfig.right.fingers[1].beta=.11f;
        fake={};
#ifdef ROY_SMOOTHER_PREVIEW
        channel={}; channel.magic=alpha::magic; alpha::link=&channel;
        for(auto& s:alpha::streams) s={};
#ifdef ROY_SMOOTHER_OWNER
        identity::saturated=false; identity::missingAt=0; identity::nextInstance=0;
#endif
#endif
        create(10,20,0); create(11,21,1);
        Pose previous[2][2]{};
        U generation[2]{};
        int lost[2]{},different[2]{},missing[2]{},restore[2]{},readCount=0;
        const int paused=scenario=="pause399"?399:scenario=="pause400"?400:scenario=="pause401"?401:0;
        const bool reconnect=scenario=="reconnect" || scenario=="late";
        for(int t=0;t<=1700;++t) {
            if(t%10 && t!=699 && t!=701 && t!=1201 && t!=1331) continue;
            testMs=start+t;
            const bool injected=t>=300 && t<=800;
            if(t==300) {
                if(scenario=="other") create(40,0,-1);
                if(reconnect) create(12,22,0);
                if(scenario=="capacity") for(int k=0;k<31;++k) create(40+k,0,-1);
            }
            if(t==320 && scenario=="reuse") create(10,22,0);
            fake.failure=scenario=="property" && t>=300 && t<600;
            fake.changed=(scenario=="serial" && t>=300) || (scenario=="reuse" && t>=320);
            fake.duplicate=scenario=="duplicate" && t>=300 && t<600;
#ifdef ROY_SMOOTHER_PREVIEW
            if((scenario!="startup" || t>=60) && (!paused || t<=300 || t>300+paused)) PollRoyIdentity();
#endif
            auto send=[&](U key,int h,int range) {
                const auto r=vr::EVRSkeletalMotionRange(range);
                Pose raw{};
                for(unsigned i=0;i<raw.size();++i) {
                    double a=.55+.49*std::sin(.013*t+.31*h+.01*i+.07*range);
                    raw[i].orientation={float(std::cos(a)),0,0,float(std::sin(a))};
                    raw[i].position={{.001f*i,.002f*h,.00001f*t,1}};
                }
                const bool had=g_StreamStates.count({key,r})!=0;
                bool published=false;
                U instance=0,gen=0,age=0;
#ifdef ROY_SMOOTHER_PREVIEW
                auto& slot=channel.frame[h==1];
                const auto seq=slot.seq;
#endif
                REQUIRE(HandleUpdateSkeleton(sink,nullptr,key,r,raw.data(),31)==vr::VRInputError_None);
                const bool has=g_StreamStates.count({key,r})!=0;
                const bool smoothed=captured[8].position.v[2]!=raw[8].position.v[2];
                const bool passthrough=!std::memcmp(captured.data(),raw.data(),sizeof raw);
                REQUIRE(!smoothed || (had && has));
                REQUIRE(has || passthrough);
                const char* why=has ? smoothed?"filtered":"seed" : "not-verified";
#ifdef ROY_SMOOTHER_PREVIEW
                published=slot.seq!=seq;
                if(published) {
                    REQUIRE(range==1 && slot.data.time==testMs);
                    gen=slot.data.gen;
                    if(reader) {
                        auto snapshot=slot.data;
                        REQUIRE(snapshot.serial && snapshot.gen==gen && slot.seq==seq+2);
                        ++readCount;
                    }
#ifdef ROY_SMOOTHER_OWNER
                    REQUIRE(!slot.data.revision && !slot.data.delta[0] && !slot.data.delta[1]);
#endif
                }
#ifdef ROY_SMOOTHER_OWNER
                auto it=g_HandleInfo.find(key);
                const bool mute=identity::missingAt && testMs-identity::missingAt<=400;
                if(it==g_HandleInfo.end()) why="unknown";
                else {
                    auto& info=it->second;
                    instance=info.instance;
                    age=info.verifiedAt ? testMs-info.verifiedAt:0;
                    if(identity::saturated) why="capacity";
                    else if(!info.verified) why=paused?"expired":fake.failure?"property":"not-verified";
                    else if(mute) why=has?"obs-muted":"unknown-global";
                    else if(!has) why="conflict";
                }
                if(h==2) REQUIRE(!published && !has && passthrough);
#endif
#endif
                Pose ref=captured;
#ifdef ROY_SMOOTHER_PREVIEW
                REQUIRE(stable.read(reinterpret_cast<char*>(ref.data()),sizeof ref));
#endif
                const bool diff=std::memcmp(ref.data(),captured.data(),sizeof ref)!=0;
                const double jump=(t && h!=2) ? degrees(previous[h][range],captured):0;
                bool resumed=false;
                if(h!=2) {
                    previous[h][range]=captured;
                    if(!has) ++lost[h];
                    if(diff) ++different[h];
                    if(range) {
                        if(!published) ++missing[h];
                        if(published && generation[h] && gen!=generation[h]) { resumed=true; ++restore[h]; }
                        if(published) generation[h]=gen;
                    }
#if defined(ROY_SMOOTHER_OWNER) && !defined(PRIOR_OWNER)
                    const bool healthy=scenario=="steady" || scenario=="unknown" || scenario=="other" ||
                        (h==1 && !paused && scenario!="startup" && scenario!="duplicate" && scenario!="capacity");
                    if(healthy) REQUIRE(!diff && has && (t==0 || smoothed));
                    const bool untrusted=(scenario=="startup" && t<60) || (reconnect && t>=300 && t<=690)
                        || (scenario=="late" && t>=900 && t<=1330) || (scenario=="reuse" && t>=320 && t<450)
                        || fake.failure;
                    const bool invalid=(h==0 && untrusted) || (scenario=="startup" && t<60)
                        || (scenario=="capacity" && t>=300 && t<750)
                        || fake.duplicate || (paused && t>700 && t<=300+paused);
                    const bool quarantine=scenario=="unknown" && t>=300 && t<=1200;
                    REQUIRE(has==!invalid);
                    REQUIRE(published==bool(range && !invalid && !quarantine));
                    if(invalid) REQUIRE(passthrough);
                    if(!invalid && !had) REQUIRE(!smoothed && degrees(captured,raw)<.0001);
                    if(!invalid && had) REQUIRE(smoothed);
                    const bool split=(h==0 && ((reconnect && t==699) || (scenario=="late" && t==1331)
                        || (scenario=="reuse" && t==450) || (scenario=="serial" && t==300)
                        || (scenario=="property" && t==600))) || (scenario=="duplicate" && t==600)
                        || (scenario=="unknown" && t==1201) || (scenario=="capacity" && t==750)
                        || (paused==400 && t==701) || (paused==401 && t==710);
                    REQUIRE(resumed==bool(range && split));
                    if(split && scenario!="unknown") REQUIRE(!had);
#elif !defined(ROY_SMOOTHER_OWNER)
                    REQUIRE(!diff);
#endif
                }
                const auto phase=t<100?"startup":t<300?"steady":resumed?"resumed":t>=1400?"recovered":"injection";
                csv<<scenario<<','<<reader<<','<<t<<','<<phase<<','<<h<<','<<key<<','<<range<<','
                   <<had<<','<<has<<','<<passthrough<<','<<smoothed<<','<<why<<','<<published<<','
                   <<gen<<','<<instance<<','<<age<<','<<diff<<','<<degrees(captured,ref)<<','
                   <<degrees(captured,raw)<<','<<jump<<','<<resumed<<'\n';
                result.push_back(captured);
            };
            if(injected && (scenario=="unknown" || scenario=="other")) send(40,2,1);
            if(scenario=="late" && (t==900 || t==930)) send(10,2,1);
            for(int h:{0,1}) for(int r:{0,1}) send(!h && reconnect && t>=300 ? 12:10+h,h,r);
        }
        std::printf("%s reader=%d bypass=%d/%d diff=%d/%d missing_R1=%d/%d new_gen=%d/%d reads=%d\n",
            name,reader,lost[0],lost[1],different[0],different[1],missing[0],missing[1],restore[0],restore[1],readCount);
    }
    return result;
}
}
int main(int argc,char** argv) {
    REQUIRE(argc==2);
    csv.open(std::string(argv[1])+".csv");
    csv.precision(10);
    csv<<"case,reader,t_ms,phase,hand,key,range,had_history,has_history,raw_bytes,filtered,reason,"
         "published,generation,instance,verified_age_ms,diff_bytes,max_diff_deg,raw_delta_deg,jump_deg,new_gen\n";
#ifdef ROY_SMOOTHER_PREVIEW
    stable.open("identity_stable.bin",std::ios::binary);
#endif
    const auto a=run(false);
#ifdef ROY_SMOOTHER_PREVIEW
    REQUIRE(stable.peek()==EOF); stable.clear(); stable.seekg(0);
    const auto b=run(true);
    REQUIRE(stable.peek()==EOF && a.size()==b.size() && !std::memcmp(a.data(),b.data(),a.size()*sizeof(Pose)));
    std::printf("PASS reader OFF=ON (%zu poses, %zu bytes)\n",a.size(),a.size()*sizeof(Pose));
#else
    std::ofstream f("identity_stable.bin",std::ios::binary);
    f.write(reinterpret_cast<const char*>(a.data()),a.size()*sizeof(Pose)); f.close(); REQUIRE(f);
#endif
    csv.close(); REQUIRE(csv);
}
