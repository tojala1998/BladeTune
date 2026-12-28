// panelhz.exe: refresh rate of the laptop's own screen. Other screens are never touched.
//   read       shows it (changes nothing)
//   on <hz>    switches to that rate and remembers the old one in panelhz-before.txt next to this file
//   off        goes back to the remembered rate; if someone picked another rate meanwhile, that one stays
// The change is a temporary one (not saved in Windows), so a restart or sign-out also brings the normal rate back.
// Exit codes: 0 done, 1 error, 2 wrong use, 3 the laptop screen is off or mirrored right now (try again later)
#include <windows.h>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>
static bool panel(std::wstring&name){ UINT32 np=0,nm=0; std::vector<DISPLAYCONFIG_PATH_INFO> P; std::vector<DISPLAYCONFIG_MODE_INFO> M; LONG r;
  do { if(GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS,&np,&nm)) return false; P.resize(np); M.resize(nm); r=QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS,&np,P.data(),&nm,M.data(),0); } while(r==ERROR_INSUFFICIENT_BUFFER); if(r) return false; P.resize(np);
  for(auto&p:P){ auto t=p.targetInfo.outputTechnology; if(t!=DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL&&t!=DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED&&t!=DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS) continue;
    int same=0; for(auto&q:P) if(q.sourceInfo.id==p.sourceInfo.id&&q.sourceInfo.adapterId.LowPart==p.sourceInfo.adapterId.LowPart&&q.sourceInfo.adapterId.HighPart==p.sourceInfo.adapterId.HighPart) same++; if(same>1) return false;
    DISPLAYCONFIG_SOURCE_DEVICE_NAME s={}; s.header.type=DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME; s.header.size=sizeof s; s.header.adapterId=p.sourceInfo.adapterId; s.header.id=p.sourceInfo.id; if(DisplayConfigGetDeviceInfo(&s.header)) return false; name=s.viewGdiDeviceName; return true; } return false; }
static bool now(const std::wstring&n,DEVMODEW&d){ d={}; d.dmSize=sizeof d; return EnumDisplaySettingsExW(n.c_str(),ENUM_CURRENT_SETTINGS,&d,0); }
static bool nearHz(int a,int b){ return abs(a-b)<=1; }
static int change(const std::wstring&n,int hz){ DEVMODEW d; if(!now(n,d)) return -100; d.dmDisplayFrequency=hz; d.dmFields=DM_PELSWIDTH|DM_PELSHEIGHT|DM_BITSPERPEL|DM_DISPLAYFREQUENCY; LONG r=ChangeDisplaySettingsExW(n.c_str(),&d,0,CDS_TEST,0); if(!r) r=ChangeDisplaySettingsExW(n.c_str(),&d,0,0,0); if(r) return r; for(int i=0;i<20;i++){ if(now(n,d)&&nearHz(d.dmDisplayFrequency,hz)) return 0; Sleep(150); } return -101; }
int main(int c,char**v){ std::string cmd=c>1?v[1]:"read"; int hz=c>2?atoi(v[2]):0; if(!(cmd=="read"||cmd=="off"||(cmd=="on"&&c==3&&hz>=30&&hz<=360))){ puts("read | on <hz> | off"); return 2; }
  wchar_t p[MAX_PATH]; GetModuleFileNameW(0,p,MAX_PATH); std::wstring f=p; f=f.substr(0,f.find_last_of(L'\\')+1)+L"panelhz-before.txt"; int before=0,set=0; FILE*h=0; if(!_wfopen_s(&h,f.c_str(),L"r")&&h){ if(fscanf_s(h,"%d %d",&before,&set)!=2) before=0; fclose(h); }
  if(cmd=="off"&&!before){ DeleteFileW(f.c_str()); puts("nothing to undo"); return 0; }
  std::wstring n; DEVMODEW d; if(!panel(n)||!now(n,d)){ puts("the laptop screen is off or mirrored"); return 3; } int cur=d.dmDisplayFrequency;
  if(cmd=="read"){ printf("%ls %lux%lu @ %d Hz\n",n.c_str(),d.dmPelsWidth,d.dmPelsHeight,cur); return 0; }
  if(cmd=="on"){ if(cur<=hz+1){ printf("already %d Hz\n",cur); return 0; }
    if(!before){ if(_wfopen_s(&h,f.c_str(),L"w")||!h){ puts("error: can't save the old rate, nothing changed"); return 1; } int k=fprintf(h,"%d %d\n",cur,hz); if(fclose(h)||k<4){ puts("error: can't save the old rate, nothing changed"); return 1; } }
    int r=change(n,hz); if(r){ if(!before) DeleteFileW(f.c_str()); printf("error: %d Hz refused (%d)\n",hz,r); return 1; } printf("%d -> %d Hz\n",cur,hz); return 0; }
  if(!nearHz(cur,set)){ DeleteFileW(f.c_str()); printf("%d Hz, left as it is\n",cur); return 0; }
  int r=change(n,before); if(r){ printf("error: back to %d Hz refused (%d)\n",before,r); return 1; } DeleteFileW(f.c_str()); printf("%d -> %d Hz\n",cur,before); return 0; }
