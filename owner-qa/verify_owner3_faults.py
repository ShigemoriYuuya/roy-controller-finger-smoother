"""Additional cases, reviewed Windows owner archive only. Run after verify_owner3_off.py."""
import ctypes as c
import importlib.util
import json
from pathlib import Path
import sys
import time
import uuid

spec = importlib.util.spec_from_file_location("owner", Path(__file__).with_name("verify_owner3_off.py"))
q = importlib.util.module_from_spec(spec)
spec.loader.exec_module(q)


def check(out, exe, dll, blocked):
    # Missing peer: no demo or other fallback. Blocked Research: preserve IPC,
    # notify failure on both sides and leave an unrelated Assist fixture alone.
    guid = uuid.uuid4().hex
    case = out / ("save-denied" if blocked else "missing-peer")
    profile, env = q.fixture(case)
    before = q.inventory(profile, times=True)
    q.save(case / "before.json", before)
    root = case / "private"
    args = [exe, "--owner-ipc-test", guid, "--preview-root", root, "--minimized"]
    meta = dict(guid=guid, blocked=blocked, passed=False)
    driver = gui = alpha = config = None
    try:
        if blocked:
            args.append("--owner-test-record")
            driver = q.native(case, env, dll, guid, "driver")
            alpha = q.watch(q.ALPHA, guid, 2800)
        gui = q.launch(case, env, args, "gui")
        end = time.monotonic() + 8
        while not root.is_dir() and gui.poll() is None and time.monotonic() < end:
            time.sleep(.001)
        q.require(root.is_dir(), "no isolated root")
        if blocked:
            # Never replace an existing entry. If the worker starts first, this
            # fixture injection must fail rather than affecting the recording.
            with (root / "Research").open("xb") as f:
                f.write(b"inert file: directory creation must fail")
            with (root / "never-touch.json").open("xb") as f:
                f.write(b'{"cleanExit":true,"selected":true,"fixture":true}')
            protected = {name: q.sha(root / name) for name in ("Research", "never-touch.json")}
        while not (root / "owner-ready.json").exists() and gui.poll() is None and time.monotonic() < end:
            time.sleep(.01)
        q.require((root / "owner-ready.json").exists() and gui.poll() is None, "GUI not ready")
        if blocked:
            config = q.watch(q.CONFIG, guid, 268)
            metrics, frames = q.sample(case, alpha, config, gui)
            meta.update(metrics)
        else:
            time.sleep(1.5)
        meta["quitCode"] = q.wait(q.launch(case, env, [exe, "--owner-ipc-test", guid, "--quit"], "quit"), 20)
        meta["guiExit"] = q.wait(gui, 15)
        receipt = json.loads((root / "owner-test.json").read_text(encoding="utf-8-sig"))
        meta["receipt"] = receipt
        q.require(not receipt["observationOnly"] and not receipt["selectedEver"] and not receipt["appliedEver"]
                  and not receipt["researchCompleted"] and receipt["recordingRequested"] is blocked
                  and receipt["connectedEver"] is blocked and receipt["observationErrors"] == 0,
                  "unexpected owner receipt")
        expected = 5 if blocked else 0
        q.require(meta["quitCode"] == meta["guiExit"] == receipt["exitCode"] == expected,
                  "failure state not conveyed")
        q.require(not list(root.rglob("summary-*.json")) and not list(root.rglob("session-*.jsonl")),
                  "unexpected session or exported summary")
        if blocked:
            q.require(receipt["receivedFrames"] >= 50, "IPC stopped under write failure")
            meta["sentinels"] = protected
            q.require(all(q.sha(root / name) == digest for name, digest in protected.items()), "sentinel changed")
            seq, cmd = q.snapshot(alpha, 8, 1104)
            q.require(seq and cmd[8:] == bytes(1096), "final command not OFF")
        else:
            q.require(receipt["receivedFrames"] == 0 and not (root / "Research").exists(), "unexpected source")
    finally:
        for addr in (config, alpha):
            if addr:
                q.unmap(addr)
        if gui and gui.poll() is None:
            gui.kill()
            gui.wait()
        if driver:
            meta["driverExit"] = q.wait(driver, 22)
        after = q.inventory(profile, times=True)
        meta["fixtureUnchanged"] = before == after
        q.save(case / "after.json", after)
        q.save(case / "case.json", meta)
    q.require(meta.get("driverExit", 0) == 0 and meta["fixtureUnchanged"], "DLL failed or profile changed")
    meta["passed"] = True
    q.save(case / "case.json", meta)
    print("PASS", case.name, "exit", expected, "frames", receipt["receivedFrames"], flush=True)


def main(out, digest):
    q.require(c.sizeof(c.c_void_p) == 8 and out.is_absolute(), "Windows x64 required")
    proof = json.loads((out / "result.json").read_text(encoding="utf-8"))
    archive = out / "extracted"
    entries = json.loads((out / "entries.json").read_text(encoding="utf-8"))
    q.require(proof["passed"] and proof["zipSha256"] == digest.lower() and q.inventory(archive) == entries,
              "use the exact prior verification output")
    exe, = archive.rglob(q.EXE)
    dll, = archive.rglob(q.DLL)
    q.require(q.sha(exe) == proof["exeSha256"] and q.sha(dll) == proof["driverSha256"], "hash mismatch")
    for blocked in (False, True):
        check(out, exe, dll, blocked)
    q.require(q.inventory(archive) == entries, "extraction changed")


if __name__ == "__main__":
    main(Path(sys.argv[1]), sys.argv[2])
