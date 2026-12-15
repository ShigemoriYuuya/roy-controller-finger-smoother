"""Isolated owner-release QA, Windows x64, Python 3.12+, standard library only.

The only driver call is the isolation export; there is no device or install mode.
"""
import argparse
import csv
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess as sp
import sys
import time
import uuid
import zipfile

EXE = "RoyFingerSmootherOwner3.exe"
DLL = "driver_roy_finger_smoother_owner3.dll"
ALPHA = "Local\\RoyAssistOwner3Test_"
CONFIG = "Local\\RoyFingerSmootherOwner3Test_"
ZERO = "0" * 32


def require(cond, why):
    if not cond:
        raise RuntimeError(why)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def save(path, obj):
    path.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def inventory(root, times=False):
    return {p.relative_to(root).as_posix(): (sha(p), p.stat().st_mtime_ns) if times else sha(p)
            for p in sorted(root.rglob("*")) if p.is_file()}


def unpack(path, dest):
    # Run only an already reviewed local archive matching the supplied SHA-256.
    with zipfile.ZipFile(path) as z:
        expected = {}
        require(sum(i.file_size for i in z.infolist()) < 1 << 30, "unexpected ZIP size")
        for info in z.infolist():
            name = info.filename.rstrip("/")
            parts = name.split("/")
            require("\\" not in name and ":" not in name and all(
                s and s == s.rstrip(". ") and not Path(s).is_reserved() for s in parts
            ), "invalid archive path")
            if info.is_dir():
                continue
            p = dest.joinpath(*parts)
            p.parent.mkdir(exist_ok=True, parents=True)
            with z.open(info) as src, p.open("xb") as dst:
                digest = hashlib.sha256()
                while data := src.read(1024 * 1024):
                    digest.update(data)
                    dst.write(data)
                expected[name] = digest.hexdigest()
    require(inventory(dest) == expected, "ZIP / extraction mismatch")
    exe, = dest.rglob(EXE)
    dll, = dest.rglob(DLL)
    require(exe.parent.name == "app" and
            dll == exe.parent.parent / "owner-driver" / "roy_finger_smoother_owner3" / "bin" / "win64" / DLL,
            "unexpected package layout")
    return expected, exe, dll


def fixture(case):
    profile = case / "profile"
    local, roaming, temp = profile / "Local", profile / "Roaming", case / "temp"
    for name in ("RoyFingerSmoother/config.json", "RoyFingerSmoother/presets.json",
                 "RoyControllerFix/config.json", "RoyFingerSmootherPreview/assist.json",
                 "RoyFingerSmootherOwnerPreview/config.json", "openvr/openvrpaths.vrpath"):
        p = local / name
        p.parent.mkdir(parents=True, exist_ok=True)
        save(p, {"fixture": uuid.uuid4().hex})
    temp.mkdir()
    for name in ("config.json", "config.bak.json", "roy_finger_smoother.vrmanifest"):
        p = roaming / "RoyFingerSmoother" / name
        p.parent.mkdir(parents=True, exist_ok=True)
        save(p, {"fixture": uuid.uuid4().hex, "presets": ["protected"]})
    env = os.environ.copy()
    env.update(USERPROFILE=str(profile), LOCALAPPDATA=str(local), APPDATA=str(roaming),
               VR_PATHREG_OVERRIDE=str(local / "openvr/openvrpaths.vrpath"), TMP=str(temp),
               TEMP=str(temp), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(temp / "bundle"),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    return profile, env


def win(lib, name, result, *args):
    fn = getattr(lib, name)
    fn.restype, fn.argtypes = result, args
    return fn


ptr, u32, u64, wide = c.c_void_p, c.c_uint32, c.c_uint64, c.c_wchar_p
kernel, user = c.WinDLL("kernel32"), c.WinDLL("user32")
open_map = win(kernel, "OpenFileMappingW", ptr, u32, c.c_int, wide)
map_view = win(kernel, "MapViewOfFile", ptr, ptr, u32, u32, u32, c.c_size_t)
unmap = win(kernel, "UnmapViewOfFile", c.c_int, ptr)
close = win(kernel, "CloseHandle", c.c_int, ptr)
window_pid = win(user, "GetWindowThreadProcessId", u32, ptr, c.POINTER(u32))
post = win(user, "PostMessageW", c.c_int, ptr, u32, c.c_size_t, c.c_ssize_t)


def close_main(proc, settings):
    # Test-only receipt, verified against our child's PID. No desktop enumeration.
    hwnd = json.loads((settings / "owner-ready.json").read_text(encoding="utf-8-sig"))["hwnd"]
    pid = u32()
    window_pid(hwnd, c.byref(pid))
    require(proc.poll() is None and pid.value == proc.pid and post(hwnd, 0x10, 0, 0),
            "could not post WM_CLOSE to isolated GUI")


def watch(prefix, guid, size, timeout=4):
    require(prefix in (ALPHA, CONFIG) and uuid.UUID(guid).hex == guid and guid != ZERO, "test maps only")
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        h = open_map(4, False, prefix + guid)  # FILE_MAP_READ, never create a map
        if h:
            address = map_view(h, 4, 0, 0, size)
            close(h)
            require(address, "MapViewOfFile")
            return address
        time.sleep(0.01)
    raise RuntimeError("GUID map not ready: " + prefix)


def snapshot(address, pos, n):
    # Only on x64. Read the aligned 64-bit sequence before and after the payload;
    # ignore odd or torn slots. This is a sampling probe, not an exhaustive trace.
    seq = u64.from_address(address + pos).value
    if seq and not seq % 2:
        block = c.string_at(address + pos + 8, n)
        if seq == u64.from_address(address + pos).value and u64.from_address(address).value == 0xA103:
            return seq, block
    return 0, b""


def host(dll, guid, expected):
    require(dll.is_absolute() and dll.name == DLL and sha(dll) == expected, "isolated DLL host")
    require(re.fullmatch("[0-9a-f]{32}", guid), "invalid channel syntax")
    # Restrict dependency search to the DLL's own directory and System32.
    proc = win(c.CDLL(str(dll), winmode=0x900), "RoyOwnerRunIsolated", c.c_int, wide)
    return proc(guid)


def launch(case, env, args, log):
    si = sp.STARTUPINFO()
    si.dwFlags |= sp.STARTF_USESHOWWINDOW
    si.wShowWindow = sp.SW_HIDE
    with (case / (log + ".txt")).open("xb") as out:
        return sp.Popen(args, cwd=case, env=env, stdout=out, stderr=sp.STDOUT, stdin=sp.DEVNULL,
                        startupinfo=si, creationflags=sp.CREATE_NO_WINDOW)


def native(case, env, dll, guid, log):
    return launch(case, env, [sys.executable, "-I", "-B", __file__, "--isolated-host",
                              str(dll), guid, sha(dll)], log)


def wait(proc, timeout=10):
    try:
        return proc.wait(timeout)
    except sp.TimeoutExpired:
        # Only a test process created here, never another user's process.
        proc.kill()
        proc.wait()
        raise


def negative(out, exe, dll):
    case = out / "invalid"
    profile, env = fixture(case)
    before = inventory(profile, times=True)
    codes = {"empty-dll-guid": wait(native(case, env, dll, ZERO, "zero"), 20)}
    require(codes["empty-dll-guid"] == 1, "DLL must reject empty GUID")
    for name, channel, root in [("zero-exe", ZERO, case / "unused"),
                                ("existing", uuid.uuid4().hex, profile),
                                ("relative", uuid.uuid4().hex, "relative"),
                                ("normal-tree", uuid.uuid4().hex, profile / "Local/RoyFingerSmoother/child"),
                                ("owner-tree", uuid.uuid4().hex, profile / "Local/RoyFingerSmootherOwnerPreview/child")]:
        args = [exe, "--owner-ipc-test", channel, "--preview-root", root, "--minimized"]
        codes[name] = wait(launch(case, env, args, name))
        require(codes[name] == 2, "GUI must reject " + name)
    require(before == inventory(profile, times=True) and not (case / "unused").exists()
            and not (case / "relative").exists() and not list(profile.rglob("child")), "invalid launch wrote settings")
    return codes


def sample(case, alpha, config, gui):
    frames, commands, times = {}, {}, [0, 0]
    configs = set()
    changes = [0, 0]
    heartbeat = set()
    end = time.monotonic() + 10
    while time.monotonic() < end:
        require(gui.poll() is None, "GUI exited during probe")
        payload = c.string_at(config, 256)
        magic, enabled, linked, rev = struct.unpack_from("<4I", payload)
        if rev and not rev % 2 and rev == u32.from_address(config + 12).value:
            require(magic == 0x46534D31 and enabled == 1, "smoothing not enabled")
            configs.add(payload)
            heartbeat.add(u32.from_address(config + 256).value)
        seq, data = snapshot(alpha, 8, 1104)
        if seq and seq not in commands:
            t = struct.unpack_from("<Q", data)[0]
            require(t and data[8:] == bytes(1096), "non-empty B2 command")
            commands[seq] = t
        for h in (0, 1):
            seq, f = snapshot(alpha, 1120 + 840 * h, 832)
            if not seq:
                continue
            ms, gen, serial, revision, ring, pinky = struct.unpack_from("<4Qdd", f)
            require(ms and gen and serial and revision == ring == pinky == 0, "invalid R1 or nonzero B2")
            key = (h, gen, serial)
            if key not in frames:
                require(ms >= times[h], "frame timestamp went backwards")
                times[h] = ms
                changes[h] += f[48:440] != f[440:832]
                frames[key] = (ms, hashlib.sha256(f[24:]).hexdigest())
        time.sleep(.002)
    with (case / "frames.csv").open("x", newline="") as f:
        w = csv.writer(f)
        w.writerow(["hand", "generation", "serial", "time_ms", "revision_delta_poses_sha256"])
        w.writerows([*k, *v] for k, v in frames.items())
    with (case / "commands.csv").open("x", newline="") as f:
        w = csv.writer(f)
        w.writerow(["sequence", "time_ms", "nonzero_bytes_excluding_time"])
        w.writerows([seq, t, 0] for seq, t in commands.items())
    counts = [sum(k[0] == h for k in frames) for h in (0, 1)]
    require(min(counts) >= 50 and len(commands) >= 50 and len(configs) == 1, "insufficient IPC samples")
    require(min(changes) > 25 and len(heartbeat) > 50, "no evidence of smoothing or driver heartbeat")
    payload = configs.pop()
    (case / "smoothing.bin").write_bytes(payload)
    result = dict(left=counts[0], right=counts[1], commands=len(commands),
                  changedBySmoothing=changes, heartbeats=len(heartbeat),
                  smoothingSha256=hashlib.sha256(payload).hexdigest(),
                  maxObservedCommandGapMs=max(b - a for a, b in zip(commands.values(), list(commands.values())[1:])))
    return result, {k: v[1] for k, v in frames.items()}


def recording(settings, record):
    receipt = json.loads((settings / "owner-test.json").read_text(encoding="utf-8-sig"))
    require(receipt["exitCode"] == 0 and not receipt["observationOnly"] and receipt["connectedEver"]
            and receipt["receivedFrames"] >= 50 and not receipt["selectedEver"] and not receipt["appliedEver"]
            and receipt["observationErrors"] == 0 and receipt["recordingRequested"] is record, "GUI receipt")
    saved=json.loads((settings/"assist.json").read_text(encoding="utf-8-sig"))
    require(saved["schema"]=="roy-owner3-assist-v1" and saved["cleanExit"] and
            not any(i["selected"] for i in saved["fingers"].values()),"not clean persisted OFF")
    logs = list((settings / "Research").glob("session-*.jsonl"))
    require(len(logs) == int(record), "unexpected recording count")
    if not record:
        require(not receipt["researchCompleted"], "unexpected research completion")
        return receipt, None
    require(receipt["researchCompleted"] is True, "receipt does not confirm stop")
    lines = [json.loads(s) for s in logs[0].read_text(encoding="utf-8-sig").splitlines()]
    kinds = [r["kind"] for r in lines]
    require(kinds[0] == "start" and kinds[-1] == "stop" and kinds.count("start") == kinds.count("stop") == 1
            and lines[0]["data"]["source"] == "R1.sent" and len({r["session"] for r in lines}) == 1,
            "research log missing complete R1 session")
    totals = lines[-1]["data"]
    for h in ("left", "right"):
        require(totals[h + "PassiveMs"] + totals[h + "ArmedMs"] > 0, "no recorded " + h + " observation")
        require(totals[h + "Detections"] == totals[h + "RingCandidates"] ==
                totals[h + "PinkyCandidates"] == 1, "expected one three-cycle block per hand")
    detections = [r["data"] for r in lines if r["kind"] == "detection"]
    require(sorted(d["hand"] for d in detections) == [0, 1] and all(
        d["cycles"] == 3 and d[k]["reason"] == "review_only"
        for d in detections for k in ("ring", "pinky")), "unexpected candidate")
    return receipt, totals


def exercise(out, exe, dll, name):
    record, direct = name != "off", name == "record-close"
    guid = uuid.uuid4().hex
    case = out / name
    profile, env = fixture(case)
    before = inventory(profile, times=True)
    save(case / "before.json", before)
    settings = case / "private"
    args = [exe, "--owner-ipc-test", guid, "--preview-root", settings, "--minimized"]
    if record:
        args.append("--owner-test-record")
    driver = native(case, env, dll, guid, "driver")
    gui = a = cfg = None
    meta = dict(guid=guid, hostPid=driver.pid, exitRoute="WM_CLOSE" if direct else "GUID quit")
    try:
        a = watch(ALPHA, guid, 2800)
        if not record:
            code = wait(native(case, env, dll, guid, "collision"), 20)
            meta["collision"] = code
            require(code == 2 and driver.poll() is None, "duplicate map not rejected")
        gui = launch(case, env, args, "gui")
        meta["guiPid"] = gui.pid
        cfg = watch(CONFIG, guid, 268, 6)
        metrics, frames = sample(case, a, cfg, gui)
        meta.update(metrics)
        if record:
            active, = (settings / "Research").glob("session-*.jsonl")
            lines = active.read_bytes().splitlines()
            require(lines and json.loads(lines[0])["kind"] == "start" and
                    b'"kind":"stop"' not in b"".join(lines), "not actively recording before exit")
            meta["preExitLogRows"] = len(lines)
        if direct:
            close_main(gui, settings)
        else:
            quit_args = [exe, "--owner-ipc-test", guid, "--quit"]
            meta["quitCode"] = wait(launch(case, env, quit_args, "quit"), 20)
            require(meta["quitCode"] == 0, "GUID quit did not complete")
        meta["guiExit"] = wait(gui, 15)
        require(meta["guiExit"] == 0, "unexpected GUI exit")
        seq, last = snapshot(a, 8, 1104)
        require(seq and last[8:] == bytes(1096), "exit command not OFF")
        meta["receipt"], meta["recording"] = recording(settings, record)
    finally:
        for addr in (cfg, a):
            if addr:
                unmap(addr)
        if gui and gui.poll() is None:
            gui.kill()
            gui.wait()
        meta["driverExit"] = wait(driver, 22)
        after = inventory(profile, times=True)
        save(case / "after.json", after)
        meta["fixtureUnchanged"] = before == after
        save(case / "case.json", meta)
    require(meta["driverExit"] == 0 and meta["fixtureUnchanged"], "driver failed or fixture modified")
    return meta, frames


def main():
    require(c.sizeof(ptr) == 8 and os.name == "nt", "Windows x64 required")
    if len(sys.argv) == 5 and sys.argv[1] == "--isolated-host":
        return host(Path(sys.argv[2]), sys.argv[3], sys.argv[4])
    p = argparse.ArgumentParser()
    p.add_argument("--zip", type=Path, required=True)
    p.add_argument("--sha256", required=True)
    p.add_argument("--out", type=Path, required=True, help="new absolute directory, outside package and checkout")
    args = p.parse_args()
    out, archive = args.out, args.zip
    require(out.is_absolute() and not out.drive.startswith("\\") and out.parent.is_dir()
            and not out.exists() and not any(a.is_junction() or a.is_symlink() for a in out.parents),
            "provide an unused local output path with existing parent")
    require(archive.is_absolute() and not archive.drive.startswith("\\")
            and archive.suffix.lower() == ".zip" and sha(archive) == args.sha256.lower(), "ZIP hash mismatch")
    out.mkdir()
    dest = out / "extracted"
    expected, exe, dll = unpack(archive, dest)
    save(out / "entries.json", expected)
    result = dict(zip=archive.name, zipSha256=sha(archive), entries=len(expected),
                  runnerSha256=sha(Path(__file__)), exeSha256=sha(exe), driverSha256=sha(dll),
                  passed=False, cases={})
    try:
        result["invalid"] = negative(out, exe, dll)
        for name in ("off", "record-close", "record-quit"):
            print("running", name, flush=True)
            meta, current = exercise(out, exe, dll, name)
            result["cases"][name] = meta
            if name == "off":
                reference = current
            else:
                require(meta["smoothingSha256"] == result["cases"]["off"]["smoothingSha256"],
                        "smoothing payload differs")
                common = reference.keys() & current.keys()
                meta["commonFrames"] = [sum(k[0] == side for k in common) for side in (0, 1)]
                meta["mismatches"] = sum(reference[k] != current[k] for k in common)
                require(min(meta["commonFrames"]) >= 50 and meta["mismatches"] == 0,
                        "different or insufficient matched R1 frames")
        require(inventory(dest) == expected and sha(archive) == args.sha256.lower(),
                "extraction or ZIP changed during test")
        result["passed"] = True
    except Exception as e:
        result["failure"] = str(e)
        raise
    finally:
        save(out / "result.json", result)
    print("PASS isolated owner ZIP", result["zipSha256"])
    return 0


if __name__ == "__main__":
    sys.exit(main())
