// Adapted from Roy Assist IPC tests. Copyright (c) 2026 ShigetaMorio, MIT.
// A fresh test GUID is mandatory. Never call alpha::start or connect to SteamVR.
#define NOMINMAX
#include <windows.h>
#include "preview_alpha.hpp"
#include <cstddef>
#include <cstdio>
#include <cwchar>
#include <string>
using namespace alpha;
static_assert(sizeof(U)==8 && sizeof(double)==8 && sizeof(float)==4 && alignof(Channel)==8);
static_assert(sizeof(Channel)==2800 && offsetof(Channel,command)==8 && offsetof(Channel,frame)==1120);
static_assert(sizeof(Slot<Frame>)==840 && offsetof(Slot<Frame>,data)==8 && offsetof(Slot<Command>,data)==8);
static_assert(sizeof(Command)==1104 && offsetof(Command,time)==0 && offsetof(Command,revision)==8 && offsetof(Command,finger)==16);
static_assert(sizeof(Finger)==272 && offsetof(Finger,gen)==0 && offsetof(Finger,dead)==8 &&
              offsetof(Finger,level)==16 && offsetof(Finger,open)==24 && offsetof(Finger,joints)==32);
static_assert(sizeof(Joint)==80 && offsetof(Joint,o)==0 && offsetof(Joint,u)==32 &&
              offsetof(Joint,c)==56 && offsetof(Joint,sigma)==64 && offsetof(Joint,target)==72);
static_assert(sizeof(Frame)==832 && offsetof(Frame,time)==0 && offsetof(Frame,gen)==8 &&
              offsetof(Frame,serial)==16 && offsetof(Frame,revision)==24 && offsetof(Frame,delta)==32 &&
              offsetof(Frame,pose)==48);
constexpr U flag=0x1234567800010203ull;
static bool payload(const Command &cmd) {
    Command expected{};
    expected.time=cmd.time;
    expected.revision=flag;
    for (int i=0;i<4;i++) {
        auto& f=expected.finger[i/2][i%2];
        f.gen=1; f.dead=25+i; f.level=50+i; f.open=70+i;
        for(int j=0;j<3;j++) {
            double c=50+i*3+j;
            f.joints[j]={{1,0,0,0},{1,0,0},c,1.+.25*j,c+10};
        }
    }
    return !memcmp(&expected,&cmd,sizeof cmd);
}
int wmain(int argc,wchar_t** argv) {
    if(argc!=2 || wcslen(argv[1])!=32 || wcsspn(argv[1], L"0123456789abcdef")!=32) return 2;
    auto map=std::wstring(L"Local\\RoyAssistOwner3Test_")+argv[1];
    handle=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(Channel),map.c_str());
    if(!handle || GetLastError()==ERROR_ALREADY_EXISTS) return 3;
    alpha::link=static_cast<Channel*>(MapViewOfFile(handle,FILE_MAP_WRITE,0,0,sizeof(Channel)));
    if(!alpha::link) return 4;
    alpha::link->magic=alpha::magic;
    puts("READY"); fflush(stdout);
    const U epoch=GetTickCount64();
    bool on=false, off=false;
    while(GetTickCount64()-epoch<10000) {
        auto now=GetTickCount64();
        Command cmd{};
        if(receive(cmd) && now>=cmd.time && now-cmd.time<=400) {
            if(cmd.revision) {
                if(!payload(cmd)) { stop();return 5; }
                on=true;
            } else if(on) {
                Command empty{}; empty.time=cmd.time;
                if(memcmp(&empty,&cmd,sizeof cmd)!=0) {stop();return 6;}
                off=true;break;
            }
        }
        for(int h=0;h<2;h++){
            Bone raw[31]{}, sent[31]{};
            for(int i=0;i<31;i++){
                for(int j=0;j<3;j++){
                    raw[i].position.v[j]=float(100*h+i+j*.25);
                    sent[i].position.v[j]=-raw[i].position.v[j];
                }
                raw[i].orientation={.984807753f,.173648178f,0,0}; // 20 degrees
                sent[i].orientation={.965925826f,.258819045f,0,0}; // 30 degrees
            }
            Frame out{};
            streams[h].sample(h,1,now,raw,sent,out);
            // Do not release the acknowledgement before the independent
            // byte comparison above. A command can arrive between the two reads.
            if(on || !out.revision) report(h,out);
        }
        Sleep(3);
    }
    stop();
    if(!off) return 7;
    puts("PASS cpp: exact 1104 bytes received; OFF acknowledged");
    return 0;
}
