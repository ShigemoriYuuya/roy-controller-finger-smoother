// Roy Finger Tracking Research, pinky-lab/alpha/driver.hpp, MIT.
// Copyright (c) 2026 ShigetaMorio. See ../../LICENSE.
// Preview: isolated channel, explicit layout checks, invalid-version and seqlock guards.
#pragma once
#if !defined(_WIN32) || (!defined(_M_X64) && !defined(__x86_64__))
#error Roy Assist preview requires Windows x64
#endif
#include <openvr_driver.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <cstdint>
#include <cstddef>
namespace alpha {
using U = uint64_t;
using Bone = vr::VRBoneTransform_t;
struct Joint { double o[4], u[3], c, sigma, target; };
struct Finger { U gen, dead, level, open; Joint joints[3]; };
struct Command { U time, revision; Finger finger[2][2]; };
struct Frame {
    U time, gen, serial, revision;
    double delta[2];
    float pose[2][14][7];
};
// One writer per slot. All sequence accesses are Windows full barriers.
// Single-attempt reader, never spin on a paused GUI.
template<class T> struct Slot { LONG64 seq; T data; };
struct Channel { U magic; Slot<Command> command; Slot<Frame> frame[2]; };
static_assert(sizeof(Channel)==2800 && sizeof(Frame)==832 && sizeof(Command)==1104);
static_assert(offsetof(Channel,command)==8 && offsetof(Channel,frame)==1120);
static_assert(sizeof(Slot<Frame>)==840 && offsetof(Slot<Frame>,data)==8);
static_assert(offsetof(Slot<Command>,data)==8 && sizeof(Finger)==272);
static_assert(offsetof(Frame,pose)==48 && sizeof(vr::HmdQuaternionf_t)==16);
inline HANDLE handle{};
inline Channel* link{};
#ifdef ROY_SMOOTHER_OWNER
constexpr auto name=L"Local\\RoySmootherPublicPreviewAlphaV1";
constexpr U magic=0xA103;
#else
constexpr auto name=L"Local\\RoySmootherPreviewAlphaV1";
constexpr U magic=0xA101;
#endif
inline bool compatible() {
    return link && *static_cast<volatile U*>(&link->magic)==magic;
}
inline void start() {
    handle=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(Channel),name);
    if (!handle) return;
    if (GetLastError()!=ERROR_ALREADY_EXISTS)
        link=static_cast<Channel*>(MapViewOfFile(handle,FILE_MAP_WRITE,0,0,sizeof(Channel)));
    if (link) link->magic=magic;
    else { CloseHandle(handle); handle=nullptr; }
}
inline void stop() {
    if (link) {
        if (compatible()) link->magic=0;
        UnmapViewOfFile(link);
        link=nullptr;
    }
    if (handle) { CloseHandle(handle); handle=nullptr; }
}
inline bool receive(Command& cmd) {
    if (!compatible()) return false;
    auto& slot=link->command;
    auto before=InterlockedCompareExchange64(&slot.seq,0,0);
    if (!before || (before&1)) return false;
    cmd=slot.data;
    return before==InterlockedCompareExchange64(&slot.seq,0,0) && compatible();
}
inline void report(int h, const Frame& frame) {
    if (!frame.time || !compatible()) return;
    auto& slot=link->frame[h];
    auto s=InterlockedCompareExchange64(&slot.seq,0,0);
    if ((s&1) || InterlockedCompareExchange64(&slot.seq,s+1,s)!=s) return;
    if (frame.serial>slot.data.serial) slot.data=frame;
    InterlockedIncrement64(&slot.seq);
}
inline double fade(double x) {
    x=std::clamp(x,0.,1.);
    return x*x*(3-2*x);
}
inline U strength(const Finger& f) { return f.level & 0xffff; }
inline U cap(const Finger& f) { return f.level>>16 ? (f.level>>16)&0xffff : 10; }
inline U sensitivity(const Finger& f) { return f.level>>16 ? f.level>>32 : 100; }
inline double bend(double theta,const Joint& j,const Finger& f) {
    double c=j.c,t=j.target,n=2*j.sigma,a=.0004*f.open*c,b=.0016*f.dead*c,x=theta;
    if (0<theta && theta<3*a) x=std::max(0.,1.5*(theta-a));
    else if (c-3*b<theta && theta<c) x=c-std::max(0.,1.5*(c-theta-b));
    double add=0;
    if (t-c>n) {
        add=fade((x-n)/n)*std::min(std::max(0.,t-x),std::max(0.,x)*std::clamp(t/c-1,0.,1.));
        add*=fade((x/c-.20)/.40);
        add=std::min(add,2.5*std::max(0.,x-std::min(.40*c,.20*t)));
    }
    const double limit=double(cap(f));
    double boost=.01*strength(f)*add;
    if (sensitivity(f)>100 || strength(f)>100) {
        // Add sensitivity only above measured noise. Taper at full grip.
        const double extra=.01*(sensitivity(f)-100)*std::max(0.,x)*fade((x-n)/n);
        boost=std::min(std::max(0.,std::min(180.,c+limit)-x),
                       boost+extra*std::min(1.,.01*strength(f)));
    }
    return std::clamp((x-theta)+boost,-std::min(10.,limit),limit);
}
template<class T> inline bool unit(const T* v,int n,double tol) {
    double s=0;
    for(int i=0;i<n;++i) s+=double(v[i])*v[i];
    return (1-tol)*(1-tol)<s && s<(1+tol)*(1+tol);
}
inline bool valid(const float p[7]) {
    return std::isfinite(p[0]) && std::isfinite(p[1]) && std::isfinite(p[2]) && unit(p+3,4,.02);
}
inline double apply(int k, const Finger& f, const Frame& r, Bone* sent) {
    if (!f.gen || f.gen!=r.gen || f.dead>100 || strength(f)>300 || cap(f)>45 ||
        sensitivity(f)<100 || sensitivity(f)>300 || (!k && f.level>100) || f.open>100 ||
        !(f.dead || f.open || strength(f))) return 0;
    int first=2+5*k;
    for (const auto& p:r.pose) {
        if (!valid(p[0]) || !valid(p[1]) || !valid(p[12+k])) return 0;
        for(int i=first;i<first+5;++i) if(!valid(p[i])) return 0;
    }
    constexpr double rad=3.141592653589793/360.;
    vr::HmdQuaternionf_t out[3];
    double maximum=0;
    for(int i=0;i<3;++i) {
        auto& j=f.joints[i];
        if (!unit(j.o,4,1e-4) || !unit(j.u,3,1e-5) || !(j.c>0 && j.c<180 &&
            j.sigma>0 && j.sigma<=180 && j.target>0 && j.target<=180)) return 0;
        auto q=sent[17+5*k+i].orientation;
        const auto [a,b,c,d]=j.o;
        const auto [u,v,z]=j.u;
        double w=q.w,x=q.x,y=q.y,l=q.z;
        // Project inv(open)*q onto (real, closing axis).
        double real=a*w+b*x+c*y+d*l;
        double proj=(a*x-b*w-c*l+d*y)*u+(a*y-c*w-d*x+b*l)*v+(a*l-d*w-b*y+c*x)*z;
        if (std::hypot(real,proj)<1e-6) return 0;
        double theta=std::atan2(real<0?-proj:proj,std::abs(real))/rad;
        double change=bend(theta,j,f);
        if (!std::isfinite(change)) return 0;
        out[i]=q;
        if (!change) continue;
        // q * twist(delta) keeps the original swing. No history feedback.
        double norm=std::sqrt(w*w+x*x+y*y+l*l);
        double t=std::cos(change*rad)/norm,s=std::sin(change*rad)/norm;
        out[i]={float(w*t-s*(x*u+y*v+l*z)),float(x*t+s*(w*u+y*z-l*v)),
                float(y*t+s*(w*v+l*u-x*z)),float(l*t+s*(w*z+x*v-y*u))};
        auto p=out[i];
        double dot=w*p.w+x*p.x+y*p.y+l*p.z;
        double dx=w*p.x-x*p.w-y*p.z+l*p.y,dy=w*p.y-y*p.w-l*p.x+x*p.z,dz=w*p.z-l*p.w-x*p.y+y*p.x;
        double actual=std::atan2(std::sqrt(dx*dx+dy*dy+dz*dz),std::abs(dot))/rad;
        if (!(actual<=cap(f)+.00002)) return 0;
        maximum=std::max(maximum,actual);
    }
    for(int i=0;i<3;++i) sent[17+5*k+i].orientation=out[i];
    return maximum;
}
inline int hand(const char* path) {
    if(path && !std::strcmp(path,"/skeleton/hand/left")) return 0;
    if(path && !std::strcmp(path,"/skeleton/hand/right")) return 1;
    return -1;
}
inline bool identity(int h,const char* model,const char* type,int role) {
    return (h==0 || h==1) && !std::strcmp(model,h?"Roy_Right":"Roy_Left") &&
        !std::strcmp(type,"frame_controller") && (role==0 || role==h+1);
}
template<class Map> bool unique(const Map& entries,U key,int h) {
    if(h<0 || h>1 || entries.size()>8) return false;
    auto it=entries.find(key);
    if(it==entries.end() || it->second.hand!=h) return false;
    for(const auto& kv:entries)
        if(kv.first!=key && (kv.second.hand==h || kv.second.side==it->second.side ||
           kv.second.container==it->second.container)) return false;
    return true;
}
struct Stream {
    U gen{},last{},heartbeat{},serial{};
    void reset() { ++gen; last=heartbeat=0; }
    void sample(int h,unsigned range,U now,const Bone* raw,Bone* sent,Frame& r) {
        if (range!=1 || h<0 || h>1) return;
        if (!compatible()) {
            if (last) reset();
            return;
        }
        if (!last || now-last>400 || (heartbeat && now-heartbeat>400)) reset();
        last=now;
        r.time=now; r.gen=gen; r.serial=++serial;
        constexpr int bones[]={0,1,16,17,18,19,20,21,22,23,24,25,29,30};
        for(int a=0;a<2;++a) for(int i=0;i<14;++i) {
            auto& b=(a?sent:raw)[bones[i]];
            auto p=r.pose[a][i];
            std::memcpy(p,b.position.v,12);
            std::memcpy(p+3,&b.orientation,16);
        }
        Command cmd{};
        if (!receive(cmd) || now-cmd.time>400) return;
        if (!cmd.revision) { heartbeat=0; return; }
#ifdef ROY_SMOOTHER_OWNER
        // Refuse an old hand's entire command, including its acknowledgement.
        // Never let a command for the other hand renew this hand's lease.
        const auto& fingers=cmd.finger[h];
        for (const auto& f:fingers) if (f.gen && f.gen!=gen) return;
        heartbeat=(fingers[0].gen || fingers[1].gen) ? cmd.time : 0;
#else
        heartbeat=cmd.time;
#endif
        r.revision=cmd.revision;
        for(int i=0;i<2;++i)
            r.delta[i]=apply(i,cmd.finger[h][i],r,sent);
    }
};
inline Stream streams[2]{};
}
