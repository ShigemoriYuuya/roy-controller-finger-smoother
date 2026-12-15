// No driver loads, real settings or real registration. The "DLLs" below are
// one-byte dummy files, never executable and never registered.
void registrationGuards() {
    namespace fs=std::filesystem;
    using J=owner::Json;
    const auto root=fs::current_path()/("owner-fixture-"+std::to_string(GetCurrentProcessId()));
    CHECK(fs::create_directory(root));
    const auto own=root/"self", other=root/"other", twin=root/"twin", reg=root/"fixture.json";
    const auto img=own/"bin/win64"/owner::ownerDll;
    auto write=[](fs::path file,std::string text) {
        std::ofstream out(file,std::ios::binary);
        out<<text; out.close(); CHECK(out);
    };
    auto driver=[&](fs::path path,std::string name) {
        fs::create_directories(path/"bin/win64");
        write(path/"driver.vrdrivermanifest",J{{"name",name},{"alwaysActivate",true},
            {"resourceOnly",false},{"directory",""}}.dump());
        write(path/"bin/win64"/("driver_"+name+".dll"),"x");
    };
    driver(own,"roy_finger_smoother_owner3");
    driver(twin,"roy_finger_smoother_owner3");
    driver(other,"other");
    const J doc={{"jsonid","vrpathreg"},{"version",1},{"runtime",J::array({"fake"})},
        {"config",J::array({"fake"})},{"log",J::array({"fake"})},
        {"external_drivers",J::array({other.u8string(),own.u8string()})}};
    auto check=[&](const J& snapshot,bool pass) {
        write(reg,snapshot.dump());
        CHECK(owner::validRegistration(reg,img)==pass);
    };
    check(doc,true);
    CHECK(!owner::validRegistration(reg,twin/"bin/win64"/owner::ownerDll));
    write(reg,"{\"Version\":1,"+doc.dump().substr(1)); CHECK(!owner::validRegistration(reg,img));
    write(reg,"{"); CHECK(!owner::validRegistration(reg,img));
    J bad=doc; bad["version"]=2; check(bad,false);
    bad=doc; bad["extra"]=true; check(bad,false);
    bad=doc; bad["config"]=nullptr; check(bad,false);
    bad=doc; bad["external_drivers"]=nullptr; check(bad,false);
    bad=doc; bad["external_drivers"]=J::array({other.u8string()}); check(bad,false);
    for (auto path:{own,other,twin,root/"missing",root/"self"/".."/"other",fs::path("relative")}) {
        bad=doc; bad["external_drivers"].push_back(path.u8string()); check(bad,false);
    }
    write(other/"driver.vrdrivermanifest","{}"); check(doc,false);
    driver(other,"other.plugin"); check(doc,true);
    write(other/"driver.vrdrivermanifest",R"({"name":"other.plugin","resourceOnly":true})"); check(doc,false);
    write(other/"driver.vrdrivermanifest",R"({"name":"other.plugin","DIRECTORY":"alias"})"); check(doc,false);
    driver(other,"anotherRoy_Smoother"); check(doc,false);
    driver(other,"other"); check(doc,true);
    write(other/"bin/win64"/owner::stableDll,"x"); check(doc,false);
    driver(other,"roy_finger_smoother"); check(doc,false);
    // Exclude the intentionally conflicting stable fixture above. Each previous
    // owner regression must reject for its own reason, not a prior case.
    J alone=doc;
    alone["external_drivers"]=J::array({own.u8string()});
    const auto legacy=root/"owner2";
    driver(legacy,"roy_finger_smoother_owner");
    check(alone,true); // unrelated, unregistered files are not an active registration
    bad=alone; bad["external_drivers"].push_back(legacy.u8string()); check(bad,false);
    check(alone,true);
    CHECK(!owner::validRegistration(reg,legacy/"bin/win64"/owner::owner2Dll));
    write(own/"bin/win64"/owner::owner2Dll,"x"); check(alone,false);
    std::puts("PASS Owner.2 isolation: unregistered separate copy OK, co-registration/wrong DLL/co-located DLL refused");
    std::puts("PASS synthetic registration: owner-only + unrelated, foreign self, malformed/duplicate schema, missing, duplicate, ambiguous, legacy, alias");
}

void guards() {
    auto& left=channel.frame[0];
    auto& right=channel.frame[1];
    g_HandleInfo.clear(); g_StreamStates.clear();
    g_LoggedFirstHit=true;
    g_ActiveConfig=MakeDefaultPayload();
    channel={}; channel.magic=alpha::magic;
    auto add=[](int key,int h,int container) {
        identity::created(key,container,h?HandSide::Right:HandSide::Left,h,testMs);
    };
    auto verify=[](int key,char tag) {
        const auto info=g_HandleInfo.at(key);
        identity::verified(key,info,{tag},testMs);
    };
    auto emit=[&](int key,int h,bool publish,bool muted=false) {
        auto& slot=h?right:left;
        const auto seq=slot.seq;
        const Pose raw=input(int(testMs%180),h);
        CHECK(HandleUpdateSkeleton(sink,nullptr,key,vr::VRSkeletalMotionRange_WithoutController,
            raw.data(),kHandBoneCount)==vr::VRInputError_None);
        CHECK(slot.seq==seq+(publish?2:0));
        if (muted) CHECK(g_StreamStates.count({key,vr::VRSkeletalMotionRange_WithoutController})==1);
        if (!muted && !publish && result==vr::VRInputError_None) CHECK(!std::memcmp(raw.data(),captured.data(),sizeof raw));
    };
    testMs=10000;
    emit(10,0,false); // missed creation, no inferred hand
    add(10,0,20);
    emit(10,0,false);
    verify(10,'A'); emit(10,0,false,true);
    testMs+=250; verify(10,'A'); emit(10,0,false,true);
    testMs+=151; emit(10,0,true);
    auto gen=left.data.gen;
    auto cfg=MakeDefaultPayload();
    cfg.configRevision=5000; settings.payload=cfg; PollSharedMemory();
    emit(10,0,true); CHECK(left.data.gen==gen);
    cfg.configRevision+=2; cfg.left.fingers[3].beta=.5f;
    settings.payload=cfg; PollSharedMemory();
    emit(10,0,true); CHECK(left.data.gen!=gen);
    gen=left.data.gen;
    auto old=g_HandleInfo.at(10);
    add(10,0,21);
    identity::verified(10,old,{'A'},testMs);
    emit(10,0,false); // old result after key reuse
    verify(10,'B'); emit(10,0,true); CHECK(left.data.gen!=gen);
    gen=left.data.gen;
    verify(10,'C'); emit(10,0,true); CHECK(left.data.gen!=gen);
    gen=left.data.gen;
    verify(10,0); emit(10,0,false);
    verify(10,'C'); emit(10,0,true); CHECK(left.data.gen!=gen);
    gen=left.data.gen;
    add(12,0,21); verify(12,'C');
    emit(10,0,false); emit(12,0,false);
    testMs+=400; verify(12,'C'); emit(12,0,false);
    ++testMs; emit(12,0,true); CHECK(left.data.gen!=gen); // idle predecessor
    gen=left.data.gen;
    emit(10,0,false); emit(12,0,false); // late old handle blocks both
    testMs+=250; verify(12,'C'); emit(12,0,false);
    testMs+=151; verify(12,'C'); emit(12,0,true); CHECK(left.data.gen!=gen);
    add(11,1,22); verify(11,'C'); emit(11,1,false); emit(12,0,false); // duplicate serial
    verify(11,'D'); emit(11,1,true); emit(12,0,true);
    add(11,1,21); verify(11,'D'); emit(11,1,false); emit(12,0,false); // duplicate container
    add(11,1,22); verify(11,'D'); emit(11,1,true); emit(12,0,true);
    gen=left.data.gen;
    testMs+=401; emit(12,0,false); verify(12,'C'); emit(12,0,true);
    CHECK(left.data.gen!=gen);
    const auto seq=left.seq;
    auto replace=[](vr::IVRDriverInput*,vr::VRInputComponentHandle_t key,vr::EVRSkeletalMotionRange,
                    const vr::VRBoneTransform_t*,uint32_t) {
        identity::created(key,23,HandSide::Left,0,testMs);
        return vr::VRInputError_None;
    };
    auto hand=input(1,0);
    HandleUpdateSkeleton(replace,nullptr,12,vr::VRSkeletalMotionRange_WithoutController,hand.data(),kHandBoneCount);
    CHECK(left.seq==seq); // stale publication suppressed when sink raced recreation
    verify(12,'E');
    result=vr::VRInputError_InvalidHandle;
    CHECK(HandleUpdateSkeleton(sink,nullptr,12,vr::VRSkeletalMotionRange_WithoutController,
        hand.data(),kHandBoneCount)==result);
    CHECK(left.seq==seq);
    result=vr::VRInputError_None;
    for (unsigned i=0;i<40;++i) {
        testMs+=401; add(50+i,0,50+i); verify(50+i,'F'); emit(50+i,0,true);
    }
    CHECK(g_HandleInfo.size()<=identity::limit);
    std::puts("PASS identity: missed create, lease, stale query, same-key reuse, new key, late reactivation, serial change/loss, duplicate hand/serial/container, sink race, 40 reconnects");
    // At the boundary the reported R1 is valid. A bad R1, including one
    // outside the 14 exported bones, must not span a research generation.
    g_HandleInfo.clear(); g_StreamStates.clear();
    testMs+=500;
    add(10,0,20); add(11,1,21); verify(10,'A'); verify(11,'B');
    emit(10,0,true); emit(11,1,true);
    auto edge=input(1,0);
    edge[8].position.v[0]=-1000.f;
    CHECK(OwnerObservationValid(edge.data()));
    edge[8].position.v[0]=std::nextafter(-1000.f,-1001.f);
    CHECK(!OwnerObservationValid(edge.data()));
    const auto gL=left.data.gen,gR=right.data.gen;
    const auto sL=left.seq;
    push(edge,0,0); emit(10,0,true);
    CHECK(left.data.gen==gL && left.seq==sL+2);
    push(edge,0,1);
    CHECK(!std::memcmp(&edge[8],&captured[8],sizeof(edge[8])) && left.seq==sL+2);
    emit(10,0,true); emit(11,1,true);
    CHECK(left.data.gen!=gL && right.data.gen==gR);
    std::puts("PASS Owner-only gross position threshold, independent R0/R1, left generation split, right preserved");
    registrationGuards();
    commandGuards(input(32,0));
}
