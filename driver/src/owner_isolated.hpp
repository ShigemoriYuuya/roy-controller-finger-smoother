// Same DLL, separate entry point. No provider, OpenVR, hooks, settings paths,
// production map names or registration calls in this flow.
namespace fixture {
using Pose=std::array<vr::VRBoneTransform_t,kHandBoneCount>;
Pose captured{};
struct Joint { double w,x,y,z,u,v,t,c; };
// Constants from preview/Assist.Core/standard_v1.json, not a device log.
constexpr Joint joints[2][6]={
    {
        {0.988634411, -0.072687582, -0.082235432, 0.102741673, 0.04055359, 0.007935006, 0.999145856, 84.9621},
        {0.998703617, -0.00210233, -4.3554e-05, 0.050859261, 0.004380135, 0.000478944, 0.999990292, 91.7607},
        {0.997483004, -0.000890851, -0.011007078, 0.07004075, 0.008359657, 0.004331415, 0.999955677, 95.8476},
        {0.989060798, -0.06442955, -0.10561249, 0.080334133, 0.149929397, -0.001409382, 0.988695701, 47.8224},
        {0.992688992, 0.001158799, -0.000182512, 0.120694608, -0.01312504, -0.007676722, 0.999884394, 65.0008},
        {0.998561613, 0.002511564, -0.051642956, -0.014191646, 0.065382531, 0.03895058, 0.997099783, 82.0201}
    },
    {
        {0.989763411, -0.064170981, -0.09716143, 0.08252352, 0.047288181, 0.0292602, 0.998452637, 85.6934},
        {0.998468716, -0.002109285, -1.766e-06, 0.055279062, 0.004373562, 0.000424014, 0.999990346, 90.4281},
        {0.9982722, -0.000655566, -0.012675764, 0.057371688, 0.009868828, 0.005887748, 0.999933968, 95.7894},
        {0.987249678, -0.06308404, -0.126579188, 0.073049206, 0.178333529, 0.03273318, 0.983425488, 55.8179},
        {0.99344485, 0.001590661, -0.000148219, 0.114301263, -0.013478418, -0.006452516, 0.999888342, 68.4819},
        {0.996994793, -0.000769905, -0.052003685, -0.057414338, 0.068074168, 0.03440953, 0.997086702, 90.9854}
    }
};
Pose pose(int h,unsigned tick) {
    Pose input{};
    for (auto& b:input) { b.orientation.w=1; b.position.v[3]=1; }
    // Leave the first hand open until the observer has attached.
    tick=tick>100 ? tick-100 : 0;
    double phase=(tick%540<360 ? tick%120/120. : 0.);
    double a=std::clamp(std::min((phase-.18)/.18,(.87-phase)/.18),0.,1.);
    for (int i=0;i<6;++i) {
        auto [w,x,y,z,u,v,t,c]=joints[h][i];
        double angle=c*a*a*(3-2*a)*3.141592653589793/360.;
        double r=std::cos(angle),s=std::sin(angle);
        input[17+(i/3)*5+i%3].orientation={
            float(w*r-s*(x*u+y*v+z*t)),float(x*r+s*(w*u+y*t-z*v)),
            float(y*r+s*(w*v+z*u-x*t)),float(z*r+s*(w*t+x*v-y*u))};
    }
    return input;
}
vr::EVRInputError sink(vr::IVRDriverInput*,vr::VRInputComponentHandle_t,vr::EVRSkeletalMotionRange,
                       const vr::VRBoneTransform_t* data,uint32_t n) {
    if (n!=kHandBoneCount) return vr::VRInputError_InvalidHandle;
    std::memcpy(captured.data(),data,sizeof captured);
    return vr::VRInputError_None;
}
struct Session {
    ~Session() {
        alpha::stop();
        CleanupSharedMemory();
        g_HandleInfo.clear(); g_StreamStates.clear();
        for (auto& stream:alpha::streams) stream={};
        g_LoggedFirstHit=false;
        g_StreamsStale=false;
        g_ActiveConfig=MakeDefaultPayload();
        g_LastAppliedRevision=0;
        g_OwnerUse.store(OwnerUse::Idle);
    }
};
int create(HANDLE& handle,const std::wstring& name,DWORD size) {
    handle=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,size,name.c_str());
    if (!handle) return 3;
    return GetLastError()==ERROR_ALREADY_EXISTS ? 2 : 0;
}
int run(const std::wstring& id) {
    if (int rc=create(g_SharedMapHandle,L"Local\\RoyFingerSmootherOwner3Test_"+id,sizeof(SharedMemoryBlock))) return rc;
    g_SharedMem=static_cast<SharedMemoryBlock*>(MapViewOfFile(g_SharedMapHandle,FILE_MAP_WRITE,0,0,sizeof(SharedMemoryBlock)));
    if (!g_SharedMem) return 3;
    if (int rc=create(alpha::handle,L"Local\\RoyAssistOwner3Test_"+id,sizeof(alpha::Channel))) return rc;
    alpha::link=static_cast<alpha::Channel*>(MapViewOfFile(alpha::handle,FILE_MAP_WRITE,0,0,sizeof(alpha::Channel)));
    if (!alpha::link) return 3;
    g_LoggedFirstHit=true; // bypass external logger
    g_SharedMem->status.hookedInterfaceMask=4; // fixture only
    for (int h=0;h<2;++h)
        identity::created(10+h,20+h,h?HandSide::Right:HandSide::Left,h,GetTickCount64());
    alpha::link->magic=alpha::magic;
    const auto start=GetTickCount64();
    auto last=start-11;
    unsigned tick=0;
    while (GetTickCount64()-start<15000) {
        const auto ms=GetTickCount64();
        if (ms-last<11) { Sleep(1); continue; }
        last=ms;
        g_fixtureTime=std::chrono::steady_clock::time_point{std::chrono::milliseconds(11ull*++tick)};
        PollSharedMemory();
        for (int h=0;h<2;++h) {
            auto& info=g_HandleInfo.at(10+h);
            if (ms-info.seen>identity::lease) {
                identity::forget(10+h,info);
                info.seen=ms;
            }
            identity::Serial tag{char('L'+h)};
            identity::verified(10+h,info,tag,ms);
            const auto input=pose(h,tick);
            HandleUpdateSkeleton(sink,nullptr,10+h,vr::VRSkeletalMotionRange_WithoutController,input.data(),kHandBoneCount);
            if (!g_ActiveConfig.masterEnabled) {
                if (std::memcmp(captured.data(),input.data(),sizeof captured)) return 4;
                continue;
            }
            const auto& frame=alpha::link->frame[h].data;
            if (!alpha::compatible() || !frame.time ||
                frame.serial!=alpha::streams[h].serial || frame.gen!=alpha::streams[h].gen) return 4;
            constexpr int bones[]={0,1,16,17,18,19,20,21,22,23,24,25,29,30};
            double maximum[2]{};
            for (int i=0;i<14;++i) {
                const auto& b=captured[bones[i]];
                if (std::memcmp(frame.pose[1][i],b.position.v,12)) return 4;
                const float* q=frame.pose[1][i]+3;
                if (!std::memcmp(q,&b.orientation,16)) continue;
                int k=i>=8 ? 1 : 0;
                if (!(i>=3+5*k && i<=5+5*k && frame.revision && frame.delta[k]>0)) return 4;
                const auto& p=b.orientation;
                double w=q[0], x=q[1], y=q[2], z=q[3];
                double dot=w*p.w+x*p.x+y*p.y+z*p.z;
                double dx=w*p.x-x*p.w-y*p.z+z*p.y,dy=w*p.y-y*p.w-z*p.x+x*p.z,dz=w*p.z-z*p.w-x*p.y+y*p.x;
                double angle=std::atan2(std::sqrt(dx*dx+dy*dy+dz*dz),std::abs(dot))*360./3.141592653589793;
                if (!(angle<=(k==1 ? 45.00002 : 10.00002))) return 4;
                maximum[k]=std::max(maximum[k],angle);
            }
            for (int k=0;k<2;++k) if (!(std::abs(maximum[k]-frame.delta[k])<1e-6)) return 4;
        }
    }
    return 0;
}
} // namespace fixture

ROY_EXPORT int __cdecl RoyOwnerRunIsolated(const wchar_t* guidN) noexcept {
    if (!guidN || wcsnlen_s(guidN,33)!=32 || wcsspn(guidN,L"0123456789abcdef")!=32 ||
        wcsspn(guidN,L"0")==32) return 1;
    wchar_t module[32768]{};
    DWORD n=GetModuleFileNameW(nullptr,module,DWORD(std::size(module)));
    const auto name=wcsrchr(module,L'\\');
    if (!n || n>=std::size(module) || !name || !_wcsicmp(name+1,L"vrserver.exe")) return 2;
    OwnerUse expected=OwnerUse::Idle;
    if (!g_OwnerUse.compare_exchange_strong(expected,OwnerUse::Fixture)) return 2;
    fixture::Session cleanup;
    try { return fixture::run(guidN); } catch (...) { return 3; }
}
