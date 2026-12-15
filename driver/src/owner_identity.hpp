// Included after HandleInfo and the state maps. Mutations use g_StateMutex.
// A property read is deliberately outside that mutex and never in a hook.
namespace identity {
using U = uint64_t;
constexpr size_t limit = 32;
constexpr U lease = 400;
using Serial = std::array<char,128>;
U nextInstance{};
bool saturated{};
U missingAt{};
void missed(U now) {
    // Do not assign a side to a missed handle. Quarantine observation on both
    // hands, but preserve the per-handle filters for still-verified streams.
    missingAt=now;
    for (auto& stream:alpha::streams) if (stream.last) stream.reset();
}

void forget(U key, HandleInfo& info) {
    if (info.hand>=0) alpha::streams[info.hand].reset();
    for (auto it=g_StreamStates.begin();it!=g_StreamStates.end();)
        it = it->first.first==key ? g_StreamStates.erase(it) : std::next(it);
    info.verified=false;
    info.device={};
    info.verifiedAt=0;
    info.instance=++nextInstance;
}

void created(U key, U container, HandSide side, int hand, U now) {
    // Retain recent old handles as competitors, never as a permanent blacklist.
    // A revived, retired handle cannot make the new one appear unique.
    for (auto it=g_HandleInfo.begin();it!=g_HandleInfo.end();) {
        if (it->first==key || (g_HandleInfo.size()>=limit && now-it->second.seen>lease)) {
            forget(it->first,it->second);
            it=g_HandleInfo.erase(it);
        } else ++it;
    }
    if (g_HandleInfo.size()>=limit) {
        // An untracked competitor might alias an existing hand. Require a
        // quiet lease AND fresh properties before resuming after overflow.
        saturated=true;
        missed(now);
        for (auto& [id,v]:g_HandleInfo) forget(id,v);
        return;
    }
    auto& info=g_HandleInfo[key];
    info=HandleInfo{side,container};
    info.hand=hand;
    info.seen=now;
    forget(key,info);
}

bool observationReady(U now) {
    return !missingAt || (now>=missingAt && now-missingAt>lease);
}

bool eligible(U key, const HandleInfo& info, U now) {
    if (saturated || info.hand<0 || info.hand>1 || !info.verified || !info.device[0] ||
        now-info.verifiedAt>lease || now-info.seen>lease ||
        info.side!=(info.hand?HandSide::Right:HandSide::Left)) return false;
    for (const auto& [other,v]:g_HandleInfo) {
        if (other==key || now-v.seen>lease) continue;
        if (info.container==v.container || info.hand==v.hand || info.side==v.side ||
            (v.device[0] && v.device==info.device)) return false;
    }
    return true;
}

bool unique(U key, const HandleInfo& info, U now) {
    return observationReady(now) && eligible(key,info,now);
}

bool claim(U key, HandleInfo& info, U now) {
    if (now-info.seen>lease || (info.verified && now-info.verifiedAt>lease))
        forget(key,info);
    info.seen=now;
    if (eligible(key,info,now)) return true;
    // Keep the identity evidence while ambiguous. Invalidate both in-flight
    // reports and smoothing history, so resolution cannot mix two devices.
    if (info.hand>=0 && alpha::streams[info.hand].last) alpha::streams[info.hand].reset();
    for (auto it=g_StreamStates.begin();it!=g_StreamStates.end();)
        it=it->first.first==key ? g_StreamStates.erase(it) : std::next(it);
    return false;
}

void verified(U key, const HandleInfo& expected, const Serial& device, U now) {
    std::lock_guard<std::mutex> lock(g_StateMutex);
    auto it=g_HandleInfo.find(key);
    if (it==g_HandleInfo.end() || it->second.instance!=expected.instance) return;
    auto& info=it->second;
    if (info.device!=device || (info.verified && now-info.verifiedAt>lease)) forget(key,info);
    info.device=device;
    info.verified=bool(device[0]);
    info.verifiedAt=now;
}

void poll() {
    static U last{};
    const U now=GetTickCount64();
    if (now-last<150) return;
    last=now;
    std::array<std::pair<U,HandleInfo>,limit> snapshot{};
    size_t count=0;
    {
        std::lock_guard<std::mutex> lock(g_StateMutex);
        if (g_HandleInfo.size()>limit) return;
        if (saturated) {
            if (!observationReady(now)) return;
            saturated=false; // all past property snapshots were invalidated on overflow
        }
        for (const auto& row:g_HandleInfo)
            if (row.second.hand>=0 && now-row.second.seen<=lease) snapshot[count++]=row;
    }
    auto props=vr::VRProperties();
    for (size_t i=0;i<count;++i) {
        const auto& [key,info]=snapshot[i];
        Serial serial{};
        if (props && info.container!=vr::k_ulInvalidPropertyContainer) {
            char model[128]{}, type[128]{};
            vr::ETrackedPropertyError m{},t{},r{},s{};
            props->GetStringProperty(info.container,vr::Prop_ModelNumber_String,model,sizeof model,&m);
            props->GetStringProperty(info.container,vr::Prop_ControllerType_String,type,sizeof type,&t);
            const int role=props->GetInt32Property(info.container,vr::Prop_ControllerRoleHint_Int32,&r);
            props->GetStringProperty(info.container,vr::Prop_SerialNumber_String,serial.data(),uint32_t(serial.size()),&s);
            model[sizeof model-1]=type[sizeof type-1]=0;
            if (m || t || r || s || serial.back() || !alpha::identity(info.hand,model,type,role)) serial={};
        }
        // The serial is ephemeral, never included in IPC, settings or logs.
        verified(key,info,serial,now);
    }
}
} // namespace identity
