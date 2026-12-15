namespace RoyPreview.Research;

// The worker is the sole owner of detection state, timing and storage.
internal sealed class Observer(LocalLog log)
{
    private sealed class Hand
    {
        internal readonly Detector Detector = new();
        internal Sample? Last;
        internal bool GapOpen;
        internal long ReceivedAt, ArmUntil, Window, Generation, Settings, LabelAt;
        internal ulong? PreviousGen;
        internal long? PreviousRev;
        internal string Label = "unlabeled";
        internal bool Armed => ArmUntil > 0;
    }

    private readonly Hand[] hands = [new(), new()];
    internal readonly Totals Counts = new();
    private long now, checkpoint;
    internal long Elapsed => now;
    private bool paused;

    internal string WindowStatus
    {
        get
        {
            string ForHand(int hand) => hands[hand].Armed ? $"{Math.Max(0, hands[hand].ArmUntil - now + 999) / 1000}s" : "-";
            return hands[0].Armed || hands[1].Armed ? $" 受付/armed L:{ForHand(0)} R:{ForHand(1)}" : "";
        }
    }

    internal void Begin() => log.Write(0, "start", new { source = "R1.sent" });

    internal void Tick(long at)
    {
        long previous = now;
        now = Math.Max(now, at);
        long elapsed = now - previous;
        if (paused) Counts.Paused += elapsed;
        else for (int i = 0; i < 2; i++)
        {
            var h = hands[i];
            var c = Counts.Hands[i];
            if (h.Last is null)
            {
                if (h.GapOpen) c.Missing += elapsed;
                else c.Unconnected += elapsed; // Before the first valid receipt on start/resume.
            }
            else
            {
                long armed = Math.Clamp(h.ArmUntil - previous, 0, elapsed);
                c.PendingArmed += armed;
                c.PendingPassive += elapsed - armed;
                if (now - h.ReceivedAt > 100) Reset(i, "missing", gap: true);
            }
            if (h.Armed && now >= h.ArmUntil) Reset(i, "expired");
        }
        if (now - checkpoint >= 30000)
        {
            log.Write(now, "checkpoint", Counts.Fields(now, log.Dropped));
            checkpoint = now;
        }
    }

    internal void Control(string command, int hand, long at)
    {
        Tick(at);
        if (command is "pause" or "resume")
        {
            paused = command == "pause";
            for (int i = 0; i < 2; i++) Reset(i, command);
            log.Write(now, command, new { });
            return;
        }
        var h = hands[hand];
        if (command == "arm")
        {
            Reset(hand, "rearm");
            h.ArmUntil = now + 24000;
            h.Window++;
            log.Write(now, "arm", new { hand, h.Window });
        }
        else if (command is "game_ok" or "game_no")
            log.Write(now, "game", new { hand, window = h.Armed ? h.Window : 0, result = command, source = "self" });
        else
        {
            long window = h.Armed ? h.Window : 0;
            if (command is "cancel" or "regrip") Reset(hand, command);
            h.Label = command is "cancel" or "regrip" ? "unlabeled" : command;
            h.LabelAt = now;
            log.Write(now, "label", new { hand, window, label = command, source = "self" });
        }
    }

    internal void Push(int hand, long at, Sample x)
    {
        Tick(at);
        if (paused) return;
        var h = hands[hand];
        var count = Counts.Hands[hand];
        var prev = h.Last;
        if (x.Gen == 0 || !x.Ring.Valid || !x.Pinky.Valid)
        {
            Reset(hand, "invalid", gap: true);
            return;
        }
        if (prev is Sample p)
        {
            // Latest-value transport: skipping serial numbers is expected, going backwards isn't.
            string? broken = x.Gen != p.Gen ? "generation" : x.Revision != p.Revision ? "settings" :
                x.Ms <= p.Ms || x.Serial <= p.Serial ? "nonmonotonic" : x.Ms - p.Ms > 100 ? "missing" : null;
            if (broken != null) Reset(hand, broken, gap: true);
            else count.ConfirmPair();
        }
        if (h.PreviousGen != x.Gen) { h.Generation++; h.PreviousGen = x.Gen; }
        if (h.PreviousRev != x.Revision) { h.Settings++; h.PreviousRev = x.Revision; }
        h.GapOpen = false;
        h.Last = x;
        h.ReceivedAt = now;
        Detection? d = h.Detector.Push(x, now, out string? rejected);
        if (rejected != null)
            log.Write(now, "gate_reject", new { hand, h.Generation, h.Settings, window = h.Armed ? h.Window : 0, reason = rejected });
        if (d == null) return;
        // A manual marker does not start or reset the detector. It labels at most one
        // subsequent complete interval, never a preceding interval or the rest of a session.
        string label = h.LabelAt <= d.StartMs && now - h.LabelAt <= 24000 ? h.Label : "unlabeled";
        log.Write(now, "detection", new
        {
            hand, h.Generation, h.Settings, window = h.Armed ? h.Window : 0, mode = h.Armed ? "armed" : "passive",
            label, source = "R1.sent", d.StartMs, d.DurationMs, d.Cycles, d.Ring, d.Pinky
        });
        count.Add(h.Armed, label, d.Ring.Quality, d.Pinky.Quality);
        h.Label = "unlabeled";
        if (h.Armed) CloseArm(hand, "detected");
    }

    private void CloseArm(int hand, string reason)
    {
        var h = hands[hand];
        if (!h.Armed) return;
        log.Write(now, "arm_end", new { hand, h.Window, reason });
        h.ArmUntil = 0;
    }

    private void Reset(int hand, string reason, bool gap = false)
    {
        var h = hands[hand];
        if (gap && (h.Last != null || h.Armed))
        {
            Counts.Hands[hand].Gaps++;
            log.Write(now, "gap", new { hand, h.Generation, h.Settings, window = h.Armed ? h.Window : 0, reason });
        }
        if (h.Detector.Partial)
            log.Write(now, "gate_reject", new { hand, h.Generation, h.Settings, window = h.Armed ? h.Window : 0, reason });
        CloseArm(hand, reason);
        if (gap || reason is "pause" or "resume" or "stop")
        {
            Counts.Hands[hand].EndPair(gap);
            h.GapOpen = gap && (h.Last != null || h.GapOpen);
            h.Last = null;
        }
        h.Detector.Clear();
        if (reason != "rearm") h.Label = "unlabeled";
    }

    internal void Interrupt(int hand, long at, string reason)
    {
        Tick(at);
        Reset(hand, reason, gap: true);
    }

    internal void End(long at, long dropped)
    {
        Tick(at);
        for (int i = 0; i < 2; i++) Reset(i, "stop");
        log.Write(now, "stop", Counts.Fields(now, dropped));
    }
}
