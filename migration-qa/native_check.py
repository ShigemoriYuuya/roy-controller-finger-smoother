from pathlib import Path
import json, subprocess, sys, tempfile
root=Path(__file__).resolve().parents[1]
cpp=(root/'driver/src/driver_finger_smoother.cpp').read_text(encoding='utf8')
def block(a,b):
    i=cpp.index(a)
    return cpp[i:cpp.index(b,i)]
src="""#define ROY_SMOOTHER_OWNER
#define NOMINMAX
#include <windows.h>
#include <filesystem>
#include <fstream>
#include <algorithm>
#include <cwctype>
#include <nlohmann/json.hpp>
#include "shared_config.hpp"
namespace owner { namespace fs = std::filesystem;
"""+'inline bool ordinary('+(root/'driver/src/owner_registration.hpp').read_text(encoding='utf8').split('inline bool ordinary(')[1].split('\n}')[0]+"""
}
}
void LogMsg(const char*) {}
auto GetConfigJsonPath(){return std::filesystem::absolute("input.json");}
"""+block('HandConfigBlock MakeDefaultHandConfig()', 'std::filesystem::path GetConfigJsonPathUnchecked()')+block('constexpr std::uintmax_t kMaxConfigFileBytes','// Finger group')+"""
int main(){
"""+block('SharedConfigPayload initial = MakeDefaultPayload();','    {\n        std::lock_guard<std::mutex> lock(g_ConfigMutex);')+"""
return initial.masterEnabled ? 51 : 50;
}
"""
with tempfile.TemporaryDirectory(dir=root/'out') as temp:
    work=Path(temp)
    (work/'check.cpp').write_text(src,encoding='utf8')
    subprocess.run(['cl','/nologo','/EHsc','/std:c++17','/utf-8','/I'+str(root/'shared'),'/I'+str(Path(sys.argv[1]).resolve()),'check.cpp'],cwd=work,check=True)
    finger=dict(enabled=True,beta=1,minCutoff=1,dCutoff=1,deadzoneDeg=1)
    hand=dict.fromkeys('thumb index middle ring pinky aux'.split(),finger)
    data=dict(schemaVersion=2,masterEnabled=True,linkLeftRight=False,left=hand,right=hand,presets=[],activePresetId='',language='en')
    for name,content,expected in [('missing',None,50),('ON',json.dumps(data),51),('OFF',json.dumps(dict(data,masterEnabled=False)),50),('truncated','{',50),('partial',json.dumps(dict(data,left={})),50),('future',json.dumps(dict(data,schemaVersion=99)),50),('range',json.dumps(dict(data,right=dict(hand,pinky=dict(finger,beta=50)))),50)]:
        if content is not None: (work/'input.json').write_text(content)
        rc=subprocess.run([str(work/'check.exe')],cwd=work).returncode
        if rc!=expected: raise RuntimeError((name,rc))
        print('PASS',name)
