using System.Collections.Concurrent;
using System.Diagnostics;

namespace RoyPreview.Research;

// This assembly knows nothing about controllers, transport, settings, or adopting candidates.
public sealed class ResearchRecorder : IDisposable
{
    private readonly object control = new();
    private readonly long maxBytes;
    private readonly int capacity;
    private readonly Action? beforeWrite;
    private readonly TimeProvider clock;
    private volatile Run? active;
    private bool disposed;

    public ResearchRecorder(string root, long maxBytes = 8 * 1024 * 1024, Action? beforeWrite = null,
        int capacity = 512, TimeProvider? clock = null)
    {
        Root = Path.GetFullPath(root);
        this.maxBytes = maxBytes;
        this.capacity = Math.Clamp(capacity, 1, 8192);
        this.beforeWrite = beforeWrite;
        this.clock = clock ?? TimeProvider.System;
    }

    public string Root { get; }
    public bool IsRunning => active?.State == Mode.Recording;
    public bool IsStopped => active is null or { State: Mode.Done };
    public bool HasCompletedSummary => active is { State: Mode.Done, Completed: true };
    public int QueueDepth => active?.Queue.Count ?? 0;
    public long Dropped => active?.Losses ?? 0;
    public string StatusText => active?.Status ?? "研究 OFF / Research off";
    public string ExportSummary() => active?.Summary ?? Totals.Empty;

    public void Start()
    {
        lock (control)
        {
            if (disposed || !IsStopped) return;
            active = new Run(this);
            active.Start();
        }
    }

    public void Pause() { lock (control) active?.Change("pause"); }
    public void Resume() { lock (control) active?.Change("resume"); }
    public void Arm(int hand) { if (hand is 0 or 1) lock (control) active?.Change("arm", hand); }
    public void Label(int hand, string kind)
    {
        if (hand is 0 or 1 && kind is ("normal" or "regrip" or "intent" or "cancel" or "unknown" or "game_ok" or "game_no"))
            lock (control) active?.Change(kind, hand);
    }
    public void Stop() { lock (control) active?.Finish(); }
    public void Dispose() { lock (control) { disposed = true; active?.Finish(); } }

    // Shutdown only, after the producer has been detached and quiesced. A queue
    // depth of zero does not imply the stop record has been flushed and closed.
    public bool CloseAndWait(int timeoutMs)
    {
        Run? run;
        lock (control)
        {
            disposed = true;
            run = active;
            run?.Finish();
        }
        return run == null || (run.WaitForExit(timeoutMs) && run.Completed);
    }

    // Only the current file created with CreateNew. Never enumerate files for deletion.
    public void DeleteSession()
    {
        lock (control)
        {
            if (active is not { State: Mode.Done } run) return;
            if (run.OwnedPath is string path && File.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked research path.");
                // A user may have moved the log or replaced it with another file.
                LocalLog.CheckDirectory(Root);
                if (new FileInfo(path).Length != run.SavedLength) throw new IOException("Log changed.");
                if (run.SavedLength > 0)
                {
                    using var reader = File.OpenText(path);
                    Span<char> header = stackalloc char[64];
                    if (!header[..reader.ReadBlock(header)].Contains(run.Id, StringComparison.Ordinal))
                        throw new IOException("Session changed.");
                }
                File.Delete(path);
            }
            active = null;
        }
    }

    // Tests only. No product thread waits for the recorder.
    public bool WaitForIdle(int timeoutMs)
    {
        var run = active;
        return run is null || SpinWait.SpinUntil(() => run.State == Mode.Done ||
            (run.State != Mode.Stopping && Volatile.Read(ref run.Pending) == 0), timeoutMs);
    }

    // Copy the six values, not the buffers. No I/O or backpressure on the caller.
    public void Offer(int hand, ulong ms, ulong gen, ulong serial, long settingsRevision, double[] ring, double[] pinky)
    {
        var run = active;
        if (hand is not (0 or 1) || run is null) return;
        int epoch = Volatile.Read(ref run.Epoch);
        if (run.State != Mode.Recording) return;
        var sample = new Sample(ms, gen, serial, settingsRevision, Angles.Copy(ring), Angles.Copy(pinky));
        run.Enqueue(new(null, hand, run.Elapsed, epoch, run.QueueLosses(hand), Stopwatch.GetTimestamp(), sample));
    }

    private enum Mode { Recording, Paused, Stopping, Done }
    private readonly record struct Item(string? Command, int Hand, long At, int Epoch = 0,
        long Losses = 0, long Enqueued = 0, Sample Sample = default, long RightLosses = 0);

    private sealed class Run
    {
        private readonly ResearchRecorder owner;
        private readonly long origin;
        private readonly object stateLock = new();
        internal readonly BlockingCollection<Item> Queue;
        internal volatile Mode State = Mode.Recording;
        internal volatile string Summary = Totals.Empty;
        internal string? OwnedPath;
        internal int Pending = 1, Epoch;
        internal bool Completed;
        internal long SavedLength;
        internal string Id = "";
        private long losses, stoppedAt;
        private readonly long[] queueLosses = new long[2];
        internal long QueueLosses(int hand) => Interlocked.Read(ref queueLosses[hand]);
        private volatile string details = "", failure = "";
        internal long Losses => Interlocked.Read(ref losses);
        internal long Elapsed => (long)owner.clock.GetElapsedTime(origin).TotalMilliseconds;
        internal string Status => (failure.Length > 0 ? failure : State switch
        {
            Mode.Recording => "研究 記録中 / Recording",
            Mode.Paused => "研究 一時停止 / Paused",
            Mode.Stopping => "研究 終了処理 / Finishing",
            _ => "研究 停止 / Stopped"
        }) + " " + details + " drop=" + Losses;

        internal Run(ResearchRecorder owner)
        {
            this.owner = owner;
            Queue = new(owner.capacity);
            origin = owner.clock.GetTimestamp();
        }

        private Thread? worker;
        internal void Start()
        {
            try
            {
                worker = new Thread(Consume) { IsBackground = true, Name = "Local research log" };
                worker.Start();
            }
            catch { worker = null; failure = "研究 起動失敗 / Worker unavailable"; State = Mode.Done; }
        }

        internal bool WaitForExit(int timeoutMs) => worker?.Join(timeoutMs) == true;

        internal bool Enqueue(Item item)
        {
            Interlocked.Increment(ref Pending);
            if (Queue.TryAdd(item, 0)) return true;
            Interlocked.Decrement(ref Pending);
            Interlocked.Increment(ref losses);
            if (item.Command == null) Interlocked.Increment(ref queueLosses[item.Hand]);
            return false;
        }

        internal void Change(string command, int hand = -1)
        {
            lock (stateLock)
            {
                if (State != (command == "resume" ? Mode.Paused : Mode.Recording)) return;
                if (command == "pause") State = Mode.Paused;
                if (command is "pause" or "resume") Interlocked.Increment(ref Epoch);
                // Controls are boundaries for both hands. Carry loss counters as they
                // stood at enqueue, not their potentially later values during dequeue.
                if (!Enqueue(new(command, hand, Elapsed, Epoch, QueueLosses(0), RightLosses: QueueLosses(1))))
                {
                    failure = "研究 キュー満杯・停止 / Control queue full";
                    Finish();
                }
                else if (command == "resume") State = Mode.Recording;
            }
        }

        internal void Finish()
        {
            lock (stateLock)
            {
                if (State is Mode.Stopping or Mode.Done) return;
                stoppedAt = Elapsed;
                State = Mode.Stopping;
            }
        }

        private void Consume()
        {
            try
            {
                using var log = new LocalLog(owner.Root, owner.maxBytes, owner.beforeWrite);
                OwnedPath = log.Path;
                Id = log.Id;
                var recorder = new Observer(log);
                recorder.Begin();
                bool beginning = true;
                int epoch = 0;
                long[] lastLoss = new long[2];
                void CheckLoss(int hand, long count, long when)
                {
                    if (count <= lastLoss[hand]) return;
                    recorder.Interrupt(hand, when, "queue_loss");
                    lastLoss[hand] = count;
                }
                void ApplyControl(Item control)
                {
                    CheckLoss(0, control.Losses, control.At);
                    CheckLoss(1, control.RightLosses, control.At);
                    recorder.Control(control.Command!, control.Hand, control.At);
                }
                long updateAt = -1;
                while (true)
                {
                    Item item = default;
                    bool got = !beginning && State != Mode.Stopping && Queue.TryTake(out item, 50);
                    long at = beginning ? 0 : got ? item.At : State == Mode.Stopping ? stoppedAt : Elapsed;
                    log.Dropped = Losses;
                    if (got && item.Command != null)
                    {
                        epoch = item.Epoch;
                        ApplyControl(item);
                    }
                    else if (got)
                    {
                        if (item.Epoch != epoch || Stopwatch.GetElapsedTime(item.Enqueued).TotalMilliseconds > 250)
                        {
                            Interlocked.Increment(ref losses);
                            recorder.Interrupt(item.Hand, at, "late");
                        }
                        else
                        {
                            CheckLoss(item.Hand, item.Losses, at);
                            recorder.Push(item.Hand, at, item.Sample);
                        }
                        lastLoss[item.Hand] = Math.Max(lastLoss[item.Hand], item.Losses);
                    }
                    else recorder.Tick(at);
                    // If Stop arrives during a slow write, finalize in the same batch.
                    // Never drain a backlog through the disk after an explicit stop.
                    bool prepared = log.HasRows;
                    if (prepared) log.PrepareWrite();
                    if (State == Mode.Stopping)
                    {
                        // No replay or extra disk writes. Preserve accepted pause/resume
                        // boundaries in this final batch, even if a write stalled.
                        while (Queue.TryTake(out var discarded))
                        {
                            if (discarded.Command is "pause" or "resume") ApplyControl(discarded);
                            else
                            {
                                Interlocked.Increment(ref losses);
                                log.Dropped = Losses;
                                if (discarded.Command == null)
                                    recorder.Interrupt(discarded.Hand, Math.Min(discarded.At, stoppedAt), "queue_loss");
                            }
                        }
                        log.Dropped = Losses;
                        for (int hand = 0; hand < 2; hand++) CheckLoss(hand, QueueLosses(hand), stoppedAt);
                        recorder.End(stoppedAt, Losses);
                        if (!prepared) log.PrepareWrite();
                        log.Commit(final: true);
                        SavedLength = log.SavedLength;
                        Publish(recorder);
                        Completed = failure.Length == 0;
                        break;
                    }
                    if (prepared)
                    {
                        log.Commit();
                        SavedLength = log.SavedLength;
                    }
                    if (at >= updateAt || item.Command != null)
                    {
                        Publish(recorder);
                        updateAt = at + 250;
                    }
                    if (got || beginning) Interlocked.Decrement(ref Pending);
                    beginning = false;
                }
            }
            catch (LogFullException) { failure = "研究 容量上限・停止 / Storage limit"; }
            catch (Exception) { failure = "研究 記録失敗・停止 / Recording failed"; }
            finally
            {
                lock (stateLock)
                {
                    State = Mode.Stopping;
                    while (Queue.TryTake(out _)) { }
                    Completed &= failure.Length == 0;
                    State = Mode.Done;
                }
            }
        }

        private void Publish(Observer recorder)
        {
            long at = recorder.Elapsed; // The worker clamps out-of-order queue timestamps.
            Summary = recorder.Counts.Export(at, Losses);
            details = recorder.Counts.Status(at) + recorder.WindowStatus;
        }
    }
}

internal readonly record struct Angles(double A, double B, double C)
{
    internal static Angles Copy(double[]? a) => a is { Length: 3 } ? new(a[0], a[1], a[2]) : new(double.NaN, 0, 0);
    internal bool Valid => Math.Abs(A) <= 180 && Math.Abs(B) <= 180 && Math.Abs(C) <= 180;
    internal double Curl => (B + C) / 2;
    internal double this[int j] => j == 0 ? A : j == 1 ? B : C;
}

internal readonly record struct Sample(ulong Ms, ulong Gen, ulong Serial, long Revision, Angles Ring, Angles Pinky)
{
    internal Angles Finger(int i) => i == 0 ? Ring : Pinky;
    internal double Curl => Math.Max(Ring.Curl, Pinky.Curl);
}
