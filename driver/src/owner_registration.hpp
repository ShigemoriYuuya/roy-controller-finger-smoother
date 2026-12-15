// Read-only startup checks. No registration command, mutation or automatic recovery.
#pragma once
#include <set>
#include <cwctype>
#include <vector>
namespace owner {
namespace fs = std::filesystem;
using Json = nlohmann::json;
constexpr wchar_t stableDll[] = L"driver_roy_finger_smoother.dll";
constexpr wchar_t owner2Dll[] = L"driver_roy_finger_smoother_owner.dll";
constexpr wchar_t ownerDll[] = L"driver_roy_finger_smoother_owner3.dll";

// Only ordinary local paths. Do not follow junctions / symlinks, accept ADS, or
// interpret relative paths using vrserver's (unspecified) current directory.
inline bool ordinary(fs::path path, bool directory) {
    path.make_preferred();
    const auto& text=path.native();
    if (text.find(L"\\\\")!=std::wstring::npos || !path.is_absolute() || path.root_name().native().size()!=2 ||
        text.find(L'\0')!=std::wstring::npos || text.find(L':',2)!=std::wstring::npos ||
        GetDriveTypeW(path.root_path().c_str())!=DRIVE_FIXED) return false;
    fs::path current=path.root_path();
    for (const auto& part:path.relative_path()) {
        if (part.empty()) continue;
        const auto& s=part.native();
        if (s.find_first_of(L"<>|?*\"")!=std::wstring::npos || std::iswspace(s.front()) ||
            std::iswspace(s.back())) return false;
        for (size_t i=0;i<s.size();++i)
            if (s[i]<32 || (s[i]=='~' && i+1<s.size() && std::iswdigit(s[i+1]))) return false;
        const auto stem=s.substr(0,s.find(L'.'));
        if (!_wcsicmp(stem.c_str(),L"con") || !_wcsicmp(stem.c_str(),L"aux") ||
            !_wcsicmp(stem.c_str(),L"prn") || !_wcsicmp(stem.c_str(),L"nul") ||
            (stem.size()==4 && std::iswdigit(stem[3]) &&
             (!_wcsnicmp(stem.c_str(),L"lpt",3) || !_wcsnicmp(stem.c_str(),L"com",3)))) return false;
        if (part.native().back()=='.' || part.native().back()==' ') return false;
        current /= part;
        DWORD a=GetFileAttributesW(current.c_str());
        if (a==INVALID_FILE_ATTRIBUTES || (a&FILE_ATTRIBUTE_REPARSE_POINT)) return false;
    }
    return directory ? fs::is_directory(path) : fs::is_regular_file(path) && fs::hard_link_count(path)==1;
}
inline Json readObject(const fs::path& file) {
    if (!ordinary(file,false) || fs::file_size(file)>1024*1024) return nullptr;
    std::ifstream in(file,std::ios::binary);
    if (!in) return nullptr;
    std::vector<std::set<std::string>> stack;
    bool valid=true;
    const auto check=[&](int depth, Json::parse_event_t event, Json& value) {
        if (depth>31) throw std::runtime_error("nesting");
        if (event==Json::parse_event_t::object_start) stack.emplace_back();
        if (event==Json::parse_event_t::object_end) stack.pop_back();
        if (event==Json::parse_event_t::key) {
            auto key=value.get<std::string>();
            for (char& c:key) c=char(std::tolower(static_cast<unsigned char>(c)));
            if (!stack.back().insert(key).second) valid=false;
        }
        return true;
    };
    auto data=Json::parse(in,check);
    return valid && data.is_object() ? data : Json(nullptr);
}
inline bool same(const fs::path& a,const fs::path& b) {
    return CompareStringOrdinal(a.c_str(),-1,b.c_str(),-1,TRUE)==CSTR_EQUAL;
}
inline bool validRegistration(const fs::path& registry, const fs::path& loaded) noexcept {
    try {
        auto doc=readObject(registry);
        if (doc.size()!=6 || doc.at("jsonid")!="vrpathreg" || !doc.at("version").is_number_integer() || doc.at("version")!=1 ||
            !ordinary(loaded,false) || !same(loaded.filename(),ownerDll)) return false;
        for (const auto key:{"runtime","config","log"}) {
            const auto& paths=doc.at(key);
            if (!paths.is_array() || paths.empty()) return false;
            for (const auto& v:paths)
                if (v.get<std::string>().find_first_not_of(" \r\n\t")==std::string::npos) return false;
        }
        const auto& list=doc.at("external_drivers");
        if (!list.is_array() || list.empty() || list.size()>128) return false;
        std::vector<fs::path> seen;
        std::set<std::string> names;
        bool found=false;
        for (const auto& item:list) {
            const auto path=fs::u8path(item.get<std::string>());
            if (!ordinary(path,true)) return false;
            for (const auto& prior:seen) if (fs::equivalent(prior,path)) return false;
            seen.push_back(path);
            const auto manifest=readObject(path/L"driver.vrdrivermanifest");
            auto name=manifest.at("name").get<std::string>();
            if (name.empty() || name.find_first_not_of("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.-")!=std::string::npos ||
                (manifest.contains("directory") && manifest.at("directory")!="")) return false;
            for (auto it=manifest.begin();it!=manifest.end();++it) {
                if (!_stricmp(it.key().c_str(),"resourceOnly") && it.value()!=false) return false;
                if (!_stricmp(it.key().c_str(),"directory") && it.key()!="directory") return false;
            }
            for (char& c:name) c=char(std::tolower(static_cast<unsigned char>(c)));
            const auto dir=path/L"bin"/L"win64";
            const auto image=dir/("driver_"+name+".dll");
            if (!ordinary(image,false) || fs::file_size(image)==0) return false;
            if (!names.insert(name).second || fs::exists(dir/owner2Dll) || fs::exists(dir/stableDll) || name=="roy_finger_smoother") return false;
            if (name=="roy_finger_smoother_owner3") {
                const auto dll=dir/ownerDll;
                if (found || manifest.at("name")!=name || manifest.at("alwaysActivate")!=true ||
                    manifest.at("resourceOnly")!=false || manifest.at("directory")!="" ||
                    !ordinary(dll,false) || !fs::equivalent(loaded,dll)) return false;
                found=true;
            } else if ((name.find("roy")!=std::string::npos && name.find("smooth")!=std::string::npos) ||
                       fs::exists(dir/ownerDll)) return false;
        }
        return found;
    } catch (...) { return false; }
}
inline bool noLegacyMapping() noexcept {
    if (GetModuleHandleW(stableDll) || GetModuleHandleW(owner2Dll)) return false;
    for (const auto name:{L"Local\\RoyFingerSmootherConfigV1",L"Local\\RoyFingerSmootherPreviewConfigV1",
                          L"Local\\RoyFingerSmootherOwnerConfigV1",L"Local\\RoySmootherOwnerAlphaV1",
                          L"Local\\RoySmootherPreviewAlphaV1"}) {
        // Existence probe only. Never map, adopt or write a foreign section.
        HANDLE h=OpenFileMappingW(FILE_MAP_READ,FALSE,name);
        if (h) { CloseHandle(h); return false; }
        if (GetLastError()!=ERROR_FILE_NOT_FOUND) return false;
    }
    return true;
}
inline bool allowStartup() noexcept {
    try {
        for (const auto name:{L"VR_PATHREG_OVERRIDE",L"VR_OVERRIDE",L"VR_ADDITIONAL_DRIVERS",L"VR_CONFIG_PATH",L"VR_LOG_PATH"}) {
            if (GetEnvironmentVariableW(name,nullptr,0) || GetLastError()!=ERROR_ENVVAR_NOT_FOUND) return false;
        }
        HMODULE self{};
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&allowStartup),&self)) return false;
        wchar_t file[32768]{};
        const DWORD n=GetModuleFileNameW(self,file,DWORD(std::size(file)));
        if (!n || n>=std::size(file)) return false;
        PWSTR local=nullptr;
        if (FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData,0,nullptr,&local))) return false;
        fs::path dir(local);
        CoTaskMemFree(local);
        return noLegacyMapping() && validRegistration(dir/L"openvr"/L"openvrpaths.vrpath",file);
    } catch (...) { return false; }
}
} // namespace owner
