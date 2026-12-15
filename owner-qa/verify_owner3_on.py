"""Exact Owner.3 release + driver via an isolated GUID and process-scoped UI Automation."""
from pathlib import Path
import hashlib,json,struct,sys,time,uuid,subprocess as sp
import verify_owner3_off as q

def sample(alpha,seconds,expected):
    end=time.perf_counter()+seconds
    cmds={};frames={}
    while time.perf_counter()<end:
        seq,p=q.snapshot(alpha,8,1104)
        if seq and seq not in cmds:
            _,rev=struct.unpack_from("<2Q",p)
            picks=[bool(struct.unpack_from("<Q",p,16+k*272)[0]) for k in range(4)]
            q.require(picks in ([False]*4,[True,False,False,False]),"unexpected finger in outgoing command")
            q.require(bool(rev)==picks[0],"wrong revision")
            cmds[seq]=picks[0]
        for h in (0,1):
            seq,f=q.snapshot(alpha,1120+840*h,832)
            if seq:
                ms,gen,n,rev,r,p=struct.unpack_from("<4Qdd",f)
                frames[h,gen,n]=(rev,r,p,hashlib.sha256(f[48:]).hexdigest())
        time.sleep(.003)
    n=sum(cmds.values())
    q.require(len(cmds)>=10 and (n>10 if expected else n==0),f"wrong direction/count: {len(cmds)} / {n}")
    return [len(cmds),n],frames

def exercise(out,exe,dll,record):
    case=out/("active-research" if record else "active-only")
    profile,env=q.fixture(case)
    before=q.inventory(profile,True)
    guid=uuid.uuid4().hex
    settings=case/"private"
    driver=q.native(case,env,dll,guid,"driver")
    gui=alpha=None
    def ui(verb):
        script=Path(__file__).with_name("Owner3UiAction.ps1").read_text(encoding="utf-8-sig")
        ps=Path(env.get("SystemRoot",r"C:\Windows"))/"System32/WindowsPowerShell/v1.0/powershell.exe"
        p=sp.run([ps,"-NoProfile","-NonInteractive","-Command","& {"+script+"} "+str(gui.pid)+" "+verb],
                 capture_output=True,timeout=7,env=env,cwd=case,creationflags=sp.CREATE_NO_WINDOW)
        q.require(p.returncode==0,f"UIA {verb}: {p.stderr!r}")
    try:
        alpha=q.watch(q.ALPHA,guid,2800)
        args=[exe,"--owner-ipc-test",guid,"--preview-root",settings]
        if record: args+=["--owner-test-record"]
        with (case/"gui-out.txt").open("xb") as f:
            gui=sp.Popen(args,cwd=case,env=env,stdin=sp.DEVNULL,stdout=f,stderr=sp.STDOUT)
        config=q.watch(q.CONFIG,guid,268,6);q.unmap(config)
        deadline=time.perf_counter()+4
        while not (settings/"owner-ready.json").exists() and gui.poll() is None and time.perf_counter()<deadline:time.sleep(.015)
        q.require((settings/"owner-ready.json").exists(),"isolated GUI not ready")
        first,_=sample(alpha,.75,False)
        ui("Open");ui("Enable")
        active,frames=sample(alpha,4.0,True)
        q.require(any(k[0]==0 and x[1]>0 for k,x in frames.items()),"no correction at selected finger")
        q.require(all(0<=x[1]<=10.00002 and x[2]==0 and (k[0]==0 or x[1]==0) for k,x in frames.items()),"wrong target or angle")
        ui("Off");time.sleep(.18)
        stop,last=sample(alpha,.65,False)
        q.require(all(x[:3]==(0,0.0,0.0) for x in last.values()),"driver still active after OFF")
        q.close_main(gui,settings);q.require(q.wait(gui,15)==0,"GUI exit failed")
        rc=json.loads((settings/"owner-test.json").read_text(encoding="utf-8-sig"))
        q.require(rc["appliedEver"] and rc["selectedEver"] and rc["researchCompleted"]==record,"bad GUI receipt")
        q.save(case/"result.json",dict(initial=first,active=active,off=stop,peakDegrees=max(x[1] for x in frames.values()),
              selectedNonzeroFrames=sum(k[0]==0 and x[1]>0 for k,x in frames.items()),receipt=rc))
        return frames
    finally:
        if alpha:q.unmap(alpha)
        if gui and gui.poll() is None:gui.kill();gui.wait()
        q.require(q.wait(driver,22)==0,"native fixture invariant failed")
        q.require(q.inventory(profile,True)==before,"mock stable profile touched")

def main(path,digest):
    proof=json.loads((path/"result.json").read_text(encoding="utf-8"))
    q.require(proof["passed"] and proof["zipSha256"]==digest.lower(),"need verified exact ZIP")
    archive=path/"extracted";exe,=archive.rglob(q.EXE);dll,=archive.rglob(q.DLL)
    q.require(q.sha(exe)==proof["exeSha256"] and q.sha(dll)==proof["driverSha256"],"different archive")
    a=exercise(path,exe,dll,False);b=exercise(path,exe,dll,True)
    keys=[k for k in a.keys()&b.keys() if a[k][1]>0 and b[k][1]>0]
    same=sum(a[k][1:]==b[k][1:] for k in keys)
    q.save(path/"applied-research-comparison.json",dict(matched=len(keys),identical=same))
    q.require(len(keys)>=10 and same==len(keys),"no equal pairs with applied B2")
    print("PASS exact ZIP B2 ON/ALL OFF and research noninterference",len(keys))
if __name__=="__main__":main(Path(sys.argv[1]),sys.argv[2])
