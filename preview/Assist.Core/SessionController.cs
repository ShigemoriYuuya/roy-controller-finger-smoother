using System.Runtime.InteropServices;

namespace RoyAssist.Core;

// A single lock serializes control changes, frame handling and lifetime. No UI dependency.
// The background poller renews the driver's lease even while WPF is busy repainting.
public sealed class SessionController : IDisposable
{
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    readonly object sync = new(), closing = new();
    readonly Action? beforeSave;
    readonly Candidate?[] pending = new Candidate?[4];
    Candidate?[]? writing;
    Task<bool>? writer;
    CancellationTokenSource? cancelWrite;
    readonly SettingsStore store;
    readonly Func<ulong> clock;
    readonly Func<IAlphaTransport?> factory;
    readonly Thread? worker;
    readonly Joint[][] standards = Profiles.Standards();
    readonly InputFrame?[] frames = new InputFrame?[2];
    readonly ulong[] acknowledged = new ulong[4], issuedAt = new ulong[4];
    readonly CalibrationResult?[] results = new CalibrationResult?[4];
    readonly Candidate?[] candidates = new Candidate?[4];
    readonly record struct Candidate(ulong Gen, Joint[] Profile);
    IAlphaTransport? link;
    Calibration? measuring;
    Command? written;
    ulong? saveAt, lastTick, lastRx;
    ulong retry, openedAt, revision = 1;
    volatile bool closed;
    string message;
    volatile SessionSnapshot snapshot = null!;
    public SessionSnapshot Snapshot => snapshot;
    // One-way tap. Never supply a mutable frame, a product profile or a command handle.
    // Only a non-blocking producer may be installed, and only after explicit consent.
    public volatile Action<int, ulong, ulong, ulong, long, double[], double[]>? Observation;
    long observationEpoch;
    readonly long[] handBreaks = new long[2]; // under sync, not shared with the settings writer
    long observerErrors;
    public long ObservationErrors => Interlocked.Read(ref observerErrors);
    public void SmoothingChanged() => Interlocked.Increment(ref observationEpoch);

    double[] SentAngles(InputFrame f, int i)
    {
        if (!Pose.Valid(f.Sent, i)) return [double.NaN, double.NaN, double.NaN];
        var result = new double[3];
        for (int k = 0; k < 3; k++)
        {
            var j = standards[i][k];
            result[k] = Pose.Angle(j.O, j.U, f.Sent[Profiles.Position(i) + k][3..]);
        }
        return result;
    }
    bool Editable => !ObservationOnly && !closed && store.Error.Length == 0;
    public bool ObservationOnly { get; }
    public long ReceivedFrames { get; private set; }
    public bool SelectedEver { get; private set; }
    public bool AppliedEver { get; private set; }

    // Observation mode has no Assist settings path, not even on shutdown.
    public SessionController(Func<IAlphaTransport?> factory)
        : this(null, factory, GetTickCount64, null)
    {
        worker = new Thread(Poll) { IsBackground = true, Name = "RoyAssist.Observer" };
        worker.Start();
    }

    public SessionController(string settingsPath, Func<IAlphaTransport?> factory)
        : this(settingsPath, factory, GetTickCount64)
    {
        worker = new Thread(Poll) { IsBackground = true, Name = "RoyAssist.Session" };
        worker.Start();
    }

    internal SessionController(string settingsPath, Func<IAlphaTransport?> factory, Func<ulong> clock)
        : this(settingsPath, factory, clock, null) { }

    internal SessionController(string? settingsPath, Func<IAlphaTransport?> factory, Func<ulong> clock, Action? beforeSave)
    {
        this.beforeSave = beforeSave;
        this.clock = clock;
        this.factory = factory;
        ObservationOnly = settingsPath == null;
        store = settingsPath == null ? new SettingsStore() : new SettingsStore(settingsPath);
        message = store.Notice.Length > 0 ? store.Notice : "使う指にチェックを入れてください。計測は任意です。";
        // Persist the crash marker before opening a transport or enabling output.
        if (!ObservationOnly && !store.Save(false)) SaveFailed();
        Update(clock());
    }

    void Poll()
    {
        while (!closed)
        {
            Tick();
            Thread.Sleep(20);
        }
    }

    static bool Fresh(ulong t, ulong now) => now >= t && now - t < 350;
    bool Valid(int i, ulong now) => frames[i / 2] is { } f && Fresh(f.Time, now) && Pose.Valid(f.Sent, i);
    bool Paused(int i) => measuring?.Includes(i / 2) == true;
    bool Active(int i, ulong now) => Editable && store.Controls[i].Selected && !Paused(i) && Valid(i, now);
    bool Personal(int i) => store.Controls[i].Base == "personal" && store.SavedProfiles[i] != null;
    Joint[] Profile(int i) => Personal(i) ? store.SavedProfiles[i]! : standards[i];
    void Changed(ulong now) { revision++; if (saveAt != 0) saveAt = now + 300; }
    void Uncheck(int hand, ulong now, bool notify = true)
    {
        bool changed = false;
        for (int i = 0; i < 4; i++)
        {
            if (hand >= 0 && i / 2 != hand) continue;
            if (store.Controls[i].Selected)
            {
                store.Controls[i] = store.Controls[i] with { Selected = false };
                changed = true;
            }
        }
        if (changed && notify) { revision++; saveAt = now; }
    }
    void Loss(int hand, ulong now, string reason)
    {
        // A single lost owner hand must not reset the healthy hand's research window.
        // Only disconnecting the whole transport or changing smoothing affects both.
        if (hand >= 0) handBreaks[hand]++;
        else Interlocked.Increment(ref observationEpoch);
        Uncheck(hand, now);
        for (int h = 0; h < 2; h++)
        {
            if (hand >= 0 && h != hand) continue;
            frames[h] = null;
            measuring?.Lost(h);
            for (int i = h * 2; i < h * 2 + 2; i++)
            {
                acknowledged[i] = 0;
                if (candidates[i] != null) results[i] = new(false, 0, 0, "接続が変わったため計測をやり直してください。");
                CancelAcceptance(i);
                candidates[i] = null;
            }
        }
        message = reason;
    }
    void Disconnect(ulong now)
    {
        // Best-effort explicit stop even for transports whose Dispose only releases handles.
        try { link?.TryWrite(new Command(now, 0, new FingerCommand?[4])); }
        catch (Exception e) when (TransportError(e)) { }
        // Reopen an idle map as before, but it is not a lost connection until
        // at least one fresh input arrived on this particular link.
        if (lastRx.HasValue)
            Loss(-1, now, "ドライバーとの接続が切れました。再接続後に使う指を選び直してください。");
        measuring = null;
        Release(now);
    }
    void Release(ulong now)
    {
        var old = link;
        link = null;
        lastRx = null;
        written = null;
        retry = now + 500;
        try { old?.Dispose(); } catch (Exception e) when (TransportError(e)) { }
    }
    static bool TransportError(Exception e) => e is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or InvalidDataException or WaitHandleCannotBeOpenedException;

    void Expire(ulong now)
    {
        if (lastTick > now || written is { } cmd && (cmd.Time > now || now - cmd.Time >= 400))
        {
            written = null;
            if (lastRx.HasValue || lastTick > now)
                Loss(-1, now, "通信が途切れたため全指をオフにしました。使う指を選び直してください。");
        }
        lastTick = now;
        for (int h = 0; h < 2; h++)
            if (frames[h] is { } frame && !Fresh(frame.Time, now))
                Loss(h, now, (h == 0 ? "左手" : "右手") + "の入力が途切れました。この手の指を選び直してください。");
    }
    void Receive(int h, InputFrame f, ulong now)
    {
        if ((int)f.Hand != h || f.Gen == 0 || f.Serial == 0 || f.Time > now)
        {
            if (frames[h] != null) Loss(h, now, "機器または時刻を確認できないため、該当する手をオフにしました。");
            return;
        }
        if (!Fresh(f.Time, now)) return;
        if (frames[h] is { } prev)
        {
            if (f.Serial <= prev.Serial || f.Time < prev.Time) return;
            if (f.Gen != prev.Gen) Loss(h, now, "機器が切り替わったため、該当する手の指をオフにしました。");
        }
        // Native rejects the whole invalid hand before any bend. A corrupt
        // frame must not keep a previous pose active or enter calibration.
        if (!Pose.ValidObservation(f.Raw) || !Pose.ValidObservation(f.Sent))
        {
            if (frames[h] != null) Loss(h, now, "姿勢が不正なため、該当する手の指をオフにしました。");
            Offer(h, f, invalid: true);
            return;
        }
        // This response must correspond to an earlier publish, not a command
        // about to be sent during this tick (e.g. after a GUI restart).
        for (int i = h * 2; i < h * 2 + 2; i++)
            acknowledged[i] = written is { } sent && sent.Revision == f.Revision
                && sent.Fingers[i]?.Gen == f.Gen && f.Time >= issuedAt[i] ? f.Revision : 0;
        // GetTickCount64 can repeat while the transport publishes a higher serial.
        // Do not present two samples at an identical tick as two physical instants.
        // Keep the original receive, acknowledgement and manual measurement intact.
        bool sameTick = frames[h] is { } prior && prior.Gen == f.Gen && prior.Time == f.Time;
        frames[h] = f;
        lastRx = now;
        if (!sameTick) ReceivedFrames++;
        measuring?.Feed(f);
        if (!sameTick) Offer(h, f, invalid: false);
    }
    void Offer(int h, InputFrame f, bool invalid)
    {
        if (Observation is { } offer)
        {
            try
            {
                // Tap is pre-B2. B2 edits and loss of the opposite hand are not a smoothing epoch.
                long version = unchecked(Interlocked.Read(ref observationEpoch) + handBreaks[h]);
                // Missing a single bad observation would let a candidate bridge the fault.
                // Even on a repeated tick send an invalid marker, never a second valid sample.
                if (invalid)
                    offer(h, f.Time, f.Gen, f.Serial, version, [double.NaN, 0, 0], [double.NaN, 0, 0]);
                else
                    offer(h, f.Time, f.Gen, f.Serial, version, SentAngles(f, 2*h), SentAngles(f, 2*h + 1));
            }
            catch (Exception) { Interlocked.Increment(ref observerErrors); }
        }
    }
    void Publish(ulong now, bool off = false)
    {
        if (link == null) return;
        Expire(now);
        var entries = new FingerCommand?[4];
        if (!off && !ObservationOnly)
            for (int i = 0; i < 4; i++)
                if (Active(i, now))
                {
                    var s = store.Controls[i];
                    entries[i] = new(frames[i / 2]!.Gen, s.DeadZone, s.Level, s.OpenOverride ?? s.DeadZone, Profile(i), s.Limit, s.Sensitivity);
                }
        Command command = new(now, entries.Any(x => x != null) ? revision : 0, entries);
        try
        {
            if (link.TryWrite(command))
            {
                for (int i = 0; i < 4; i++)
                    if (entries[i] == null || written?.Revision != revision || written.Fingers[i]?.Gen != entries[i]!.Gen)
                    {
                        issuedAt[i] = now;
                        acknowledged[i] = 0;
                    }
                written = command;
                return;
            }
        }
        catch (Exception e) when (TransportError(e)) { }
        Disconnect(now);
    }

    // At most one immutable snapshot is in flight. Later edits coalesce in
    // Controls / pending until the next write; no disk wait under sync.
    void SaveNow()
    {
        if (!Editable) return;
        if (writer != null) { saveAt = 0; return; }
        saveAt = null;
        var controls = store.Controls.ToArray();
        writing = pending.ToArray();
        var updates = writing.Select(c => c?.Profile).ToArray();
        cancelWrite = new();
        var token = cancelWrite.Token;
        writer = Task.Run(() => store.Write(false, controls, updates, beforeSave, token, stage: true));
    }

    void CancelAcceptance(int i)
    {
        if (pending[i] == null) return;
        pending[i] = null;
        if (writing?[i] != null) cancelWrite!.Cancel();
        // Even if cancellation raced the atomic replace, rewrite the last
        // committed profiles and the latest controls in the next serial write.
        saveAt = 0;
    }

    void FinishSave()
    {
        if (writer is not { IsCompleted: true }) return;
        bool ok = writer.GetAwaiter().GetResult();
        writer = null;
        bool cancelled = cancelWrite!.IsCancellationRequested;
        cancelWrite.Dispose();
        cancelWrite = null;
        var saved = writing!;
        writing = null;
        if (!ok) { SaveFailed(); return; }
        if (cancelled) { saveAt = 0; return; }

        for (int i = 0; i < 4; i++)
        {
            if (saved[i] is not { } c) continue;
            if (pending[i] != c || candidates[i] != c || frames[i / 2]?.Gen != c.Gen)
            {
                saveAt = 0;
                continue;
            }
            // Merge only the successful profile. Never copy older selections
            // or slider values back into the live state.
            store.Commit(i, c.Profile);
            saveAt = 0; // publish confirmed profiles in the next serialized disk snapshot
            pending[i] = candidates[i] = null;
            results[i] = null;
            message = "自分の設定を保存しました。";
            revision++;
        }
    }

    void SaveFailed()
    {
        Array.Clear(pending);
        measuring = null;
        Array.Clear(candidates);
        Array.Clear(results);
        var now = clock();
        Uncheck(-1, now);
        saveAt = null;
        Publish(now, true);
    }

    ulong ReadInputs(ulong now)
    {
        if (link != null)
        {
            try
            {
                for (int h = 0; h < 2; h++)
                    if (link.TryRead((Hand)h, out var f))
                    {
                        now = clock();
                        Expire(now);
                        Receive(h, f, now);
                    }
                now = clock();
                ulong since = lastRx ?? openedAt;
                if (now < since || now - since > 2000) Disconnect(now);
            }
            catch (Exception e) when (TransportError(e)) { Disconnect(clock()); }
        }
        return now;
    }

    public void Tick()
    {
        lock (sync)
        {
            if (closed) return;
            ulong now = clock();
            Expire(now);
            if (link == null && now >= retry && (ObservationOnly || Editable))
            {
                retry = now + 500;
                try { link = factory(); openedAt = clock(); }
                catch (Exception e) when (TransportError(e)) { }
            }
            now = ReadInputs(now);
            if (measuring != null && now >= measuring.End) Finish(now);
            // Consume pending disconnects and expiry before promoting a profile.
            Expire(clock());
            FinishSave();
            Publish(clock());
            if (saveAt <= now && Editable) SaveNow();
            Update(clock());
        }
    }

    void Update(ulong now)
    {
        var rows = new FingerRow[4];
        for (int i = 0; i < 4; i++)
        {
            var s = store.Controls[i];
            var f = frames[i / 2];
            bool seen = Valid(i, now);
            double gauge = seen ? Pose.Gauge(f!.Sent, i, Profile(i)) : 0;
            double? delta = null;
            if (Active(i, now) && acknowledged[i] == revision && written?.Revision == revision && written.Fingers[i]?.Gen == f!.Gen
                && f.Revision == revision && f.Delta is { Length: 2 } && double.IsFinite(f.Delta[i % 2]) && f.Delta[i % 2] >= 0)
                delta = f.Delta[i % 2];
            (string status, string text) = !s.Selected ? ("off", "オフ")
                : Paused(i) ? ("paused", "計測中・一時停止")
                : !seen ? ("waiting", "入力待ち")
                : delta == null ? ("pending", "反映待ち")
                : delta >= .05 ? ("active", $"補正中 {delta:0.0}°")
                : ("nochange", "補正選択・変化なし");
            SelectedEver |= s.Selected;
            AppliedEver |= delta.HasValue;
            rows[i] = new((Hand)(i / 2), (Finger)(i % 2), s, delta.HasValue, seen, delta, gauge, status, text,
                Personal(i) ? "personal" : "standard", store.SavedProfiles[i] != null, results[i]);
        }
        bool prep = measuring != null && now < measuring.Start;
        ulong limit = measuring == null ? now : prep ? measuring.Start : measuring.End;
        snapshot = new(link != null && frames.Any(f => f != null && Fresh(f.Time, now)), link != null, Editable,
            message, store.Error, saveAt.HasValue || writer != null, measuring == null ? "idle" : prep ? "prep" : "measuring",
            limit > now ? (limit - now) / 1000.0 : 0, measuring?.Hand, revision, Array.AsReadOnly(rows));
    }

    // Single-field UI edits must not reapply a stale selection after a disconnect.
    public void Adjust(Hand hand, Finger finger, Func<FingerSettings, FingerSettings> edit)
    {
        int i = Profiles.Index(hand, finger);
        lock (sync)
        {
            if (!Editable) return;
            Expire(clock());
            Set(hand, finger, edit(store.Controls[i]));
            Update(clock());
        }
    }
    public void Set(Hand hand, Finger finger, FingerSettings settings)
    {
        int i = Profiles.Index(hand, finger);
        lock (sync)
        {
            if (!Editable) return;
            var prior = store.Controls[i];
            if (settings == prior)
            {
                // Choosing the current base again can supersede a pending adoption.
                CancelAcceptance(i);
                return;
            }
            if (settings.DeadZone is < 0 or > 100 || settings.Level is < 0 or > 300 ||
                settings.Limit is < 0 or > 45 || settings.Sensitivity is < 100 or > 300 ||
                ((i & 1) == 0 && (settings.Level > 100 || settings.Limit != 10 || settings.Sensitivity != 100)) ||
                settings.OpenOverride is < 0 or > 100 || settings.Base is not ("standard" or "personal") ||
                settings.Base == "personal" && store.SavedProfiles[i] == null && store.Controls[i].Base != "personal") return;
            ulong now = clock();
            if (prior.Base != settings.Base || prior.Selected && !settings.Selected) CancelAcceptance(i);
            store.Controls[i] = settings;
            Changed(now);
            Publish(now);
            Update(now);
        }
    }
    public void AllOff()
    {
        lock (sync)
        {
            if (closed) return;
            ulong now = clock();
            revision++;
            Publish(now, true);
            Uncheck(-1, now, false);
            measuring = null;
            message = "全指をオフにしました。使う指を選ぶと再開します。";
            for (int i = 0; i < 4; i++) CancelAcceptance(i);
            SaveNow();
            Update(clock());
        }
    }

    public void StartCalibration(Hand? hand = null)
    {
        lock (sync)
        {
            ulong now = clock();
            Expire(now);
            if (!Editable || measuring != null || now > ulong.MaxValue - 11500 ||
                hand is not (null or Hand.Left or Hand.Right)) return;
            if (link == null || !frames.Where((x, h) => hand == null || (int)hand == h).Any(x => x != null))
            {
                message = "計測する手の入力を確認してください。";
                Update(now);
                return;
            }
            measuring = new Calibration(hand, now, standards);
            for (int i = 0; i < 4; i++)
                if (Paused(i)) { CancelAcceptance(i); results[i] = null; candidates[i] = null; }
            message = "開いた状態から、普段の力で握って少し止め、開いて少し止めます。10秒で約3往復し、最後は開きます。";
            revision++;
            Publish(now);
            Update(now);
        }
    }
    public void CancelCalibration()
    {
        lock (sync)
        {
            if (measuring == null) return;
            measuring = null;
            message = "計測を中止しました。設定は変えていません。";
            revision++;
            Publish(clock());
            Update(clock());
        }
    }

    void Finish(ulong now)
    {
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            if (!Paused(i)) continue;
            var r = measuring!.Judge(i);
            if (r.Profile != null && frames[i / 2] is { } f && f.Gen == r.Gen && Fresh(f.Time, now))
            {
                count++;
                candidates[i] = new(f.Gen, r.Profile);
                double a = Profile(i)[0].C, b = r.Profile[0].C;
                int d = store.Controls[i].DeadZone;
                results[i] = new(true, r.Cycles, r.Used,
                    $"付け根（{Profiles.First(i)}） 握り幅 {a:0}° → {b:0}°　握り側の遊び（D{d}） {a * .0016 * d:0.0}° → {b * .0016 * d:0.0}°");
            }
            else results[i] = new(false, r.Cycles, r.Used, "更新なし：" + r.FailureText + "。以前の設定を保ちます。");
        }
        measuring = null;
        message = $"計測が終了しました（{count} 指で候補あり）。採用するまで元の設定を使います。";
        revision++;
    }
    public void AcceptCalibration(Hand hand, Finger finger)
    {
        int i = Profiles.Index(hand, finger);
        lock (sync)
        {
            if (!Editable || Paused(i)) return;
            // Consume any already queued disconnect/generation change before
            // committing a candidate. Tick is serialized by the same monitor.
            Tick();
            if (!Editable) return;
            var now = clock();
            Expire(now);
            if (candidates[i] is { } c && frames[i / 2] is { } f && f.Gen == c.Gen)
            {
                if (pending[i] == null)
                {
                    pending[i] = c;
                    SaveNow();
                }
            }
            Update(clock());
        }
    }
    public void RejectCalibration(Hand hand, Finger finger)
    {
        int i = Profiles.Index(hand, finger);
        lock (sync)
        {
            if (closed) return;
            CancelAcceptance(i);
            results[i] = null;
            candidates[i] = null;
            Update(clock());
        }
    }
    public bool Close()
    {
        // Concurrent callers wait for the same final result, never the IPC lock.
        lock (closing)
        {
            var finalProfiles = new Joint[]?[4];
            lock (sync)
            {
                if (closed) return store.Error.Length == 0;
                closed = true;
                measuring = null;
                Publish(clock(), true);
                // No more ON commands. Check any queued generation change
                // before freezing valid, approved adoptions (including checks OFF).
                if (pending.Any(c => c != null))
                {
                    ReadInputs(clock());
                    var now = clock();
                    Expire(now);
                    for (int i = 0; i < 4; i++)
                    {
                        if (pending[i] is { } c && candidates[i] == c
                            && frames[i / 2]?.Gen == c.Gen && Valid(i, now))
                            finalProfiles[i] = c.Profile;
                        CancelAcceptance(i);
                    }
                }
                Release(clock());
                Array.Clear(frames);
                saveAt = 0;
                Update(clock());
            }
            writer?.GetAwaiter().GetResult();
            bool ok = ObservationOnly || store.Write(true, store.Controls.ToArray(), finalProfiles, beforeSave);
            lock (sync)
            {
                writer = null;
                writing = null;
                cancelWrite?.Dispose();
                cancelWrite = null;
                saveAt = null;
                if (!ok) SaveFailed();
                else for (int i = 0; i < 4; i++)
                    if (finalProfiles[i] is { } profile) store.Commit(i, profile);
                Update(clock());
                return ok;
            }
        }
    }
    public void Dispose()
    {
        Close();
        worker?.Join(250);
    }
}
