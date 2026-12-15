namespace RoyPreview.Research;

internal sealed record Finger(string Quality, string Reason, int Cycles, double[] OpenDeg, double[] ClosedDeg,
    double[] SpanDeg, double[] OpenSpreadDeg, double[] ClosedSpreadDeg);
internal sealed record Detection(long StartMs, long DurationMs, int Cycles, Finger Ring, Finger Pinky);

// Online hand gate. No arm, label, baseline profile, target, trial length or future frame input.
internal sealed class Detector
{
    private enum Phase { Seek, Open, Rising, Peak }
    private Phase phase;
    private readonly List<Sample> recent = new(), motion = new();
    private readonly List<Cycle> cycles = new();
    private ulong openSince, departure, first, quietUntil;
    private long start;
    private double baseCurl, peak;

    private sealed record Cycle(Endpoint[] Points);
    private sealed record Endpoint(Angles Before, Angles High, Angles After, bool Incomplete, bool Limited);

    internal bool Partial => cycles.Count > 0 || phase is Phase.Rising or Phase.Peak;
    internal void Clear()
    {
        phase = Phase.Seek;
        recent.Clear();
        motion.Clear();
        cycles.Clear();
        quietUntil = 0;
    }

    internal Detection? Push(Sample x, long at, out string? rejected)
    {
        rejected = null;
        if (x.Ms < quietUntil) return null;
        if (Partial && (x.Ms - first > 23000 || (phase is Phase.Rising or Phase.Peak && x.Ms - departure > 3200)))
        {
            rejected = "timeout";
            Clear();
        }
        recent.Add(x);
        while (recent.Count >= 2 && x.Ms - recent[1].Ms >= 100) recent.RemoveAt(0);
        if (x.Ms - recent[0].Ms < 100) return null;
        double lo = x.Curl, hi = x.Curl;
        foreach (var f in recent) { lo = Math.Min(lo, f.Curl); hi = Math.Max(hi, f.Curl); }
        bool stable = recent.Count >= 3 && hi - lo <= 2.5;
        bool open = stable && hi <= 14;
        if (phase == Phase.Seek)
        {
            if (open) SetOpen(x);
            return null;
        }
        if (phase == Phase.Open)
        {
            if (open)
            {
                baseCurl = x.Curl;
                if (cycles.Count == 0 || x.Ms - openSince < 650) return null;
                Detection? result = null;
                if (cycles.Count >= 3)
                    result = new Detection(start, (long)(x.Ms - first), cycles.Count, Estimate(0), Estimate(1));
                else rejected = "too_few_cycles";
                Clear();
                if (result != null) quietUntil = x.Ms + 3000;
                return result;
            }
            if (cycles.Count >= 10) { rejected = "too_many_cycles"; Clear(); return null; }
            peak = x.Curl;
            departure = x.Ms;
            if (cycles.Count == 0)
            {
                first = recent[0].Ms;
                start = Math.Max(0, at - (long)(x.Ms - first));
            }
            phase = Phase.Rising;
            motion.Clear();
            motion.AddRange(recent);
        }
        else motion.Add(x);
        peak = Math.Max(peak, x.Curl);
        if (phase == Phase.Rising)
        {
            if (stable && x.Curl - baseCurl >= 13 && peak - x.Curl <= 2.5) phase = Phase.Peak;
            else if (peak - x.Curl > 6 || (open && x.Ms - departure > 250))
            {
                if (peak - baseCurl >= 5) rejected = peak - baseCurl < 13 ? "weak_hand" : "short_endpoint";
                Clear();
            }
        }
        else if (open && peak - x.Curl >= 13)
        {
            if (Math.Abs(x.Curl - baseCurl) > 5) { rejected = "open_shift"; Clear(); return null; }
            cycles.Add(new Cycle([Extract(0), Extract(1)]));
            SetOpen(x);
        }
        return null;
    }

    private void SetOpen(Sample x)
    {
        phase = Phase.Open;
        baseCurl = x.Curl;
        openSince = recent[0].Ms;
    }

    // Search past samples of the completed cycle independently for each finger's held peak.
    private Endpoint Extract(int finger)
    {
        Angles before = motion[0].Finger(finger), after = motion[^1].Finger(finger);
        var top = before;
        bool found = false, limited = false;
        double apex = motion.Max(x => x.Finger(finger).Curl);
        for (int i = 0, k = 0; i < motion.Count; i++)
        {
            var end = motion[i];
            if (end.Ms - motion[0].Ms < 100) continue;
            while (k < i && end.Ms - motion[k + 1].Ms >= 100) k++;
            if (i - k < 2) continue;
            var a = end.Finger(finger);
            bool flat = true, moving = false, pinned = false;
            for (int j = 0; j < 3; j++)
            {
                double lo = a[j], hi = a[j];
                for (int t = k; t < i; t++)
                {
                    var v = motion[t].Finger(finger)[j];
                    lo = Math.Min(v, lo);
                    hi = Math.Max(v, hi);
                }
                flat &= hi - lo <= 1.5;
                moving |= hi - lo >= 3;
                pinned |= hi - lo < 1e-8 && a[j] - before[j] >= 5;
                limited |= hi >= 175;
            }
            // A hard flat top during neighbouring motion is a warning, not a diagnosis.
            limited |= moving && pinned;
            if (!flat || a.Curl < apex - 2.5 || found && a.Curl <= top.Curl) continue;
            found = true;
            top = a;
        }
        if (!found) top = motion.MaxBy(x => x.Finger(finger).Curl).Finger(finger);
        return new Endpoint(before, top, after, !found, limited);
    }

    private Finger Estimate(int finger)
    {
        var visits = cycles.Select(c => c.Points[finger]).ToArray();
        double[] open = new double[3], closed = new double[3], span = new double[3],
            opens = new double[3], highs = new double[3];
        for (int j = 0; j < 3; j++)
        {
            var o = visits.SelectMany(v => new[] { v.Before[j], v.After[j] }).Order().ToArray();
            var c = visits.Select(v => v.High[j]).Order().ToArray();
            open[j] = Median(o);
            closed[j] = Median(c);
            span[j] = closed[j] - open[j];
            opens[j] = o[^1] - o[0];
            highs[j] = c[^1] - c[0];
        }
        var (quality, reason) =
            span.Min() < 5 || visits.Any(v => v.High.Curl - v.Before.Curl < 13) ? ("reject", "weak_signal") :
            visits.Any(v => v.Incomplete) ? ("reject", "short_endpoint") :
            visits.Any(v => v.Limited) ? ("hold", "possible_limit") :
            highs.Max() > 2 || opens.Max() > 5 ? ("hold", "endpoint_shift") :
            ("candidate", "review_only");
        return new Finger(quality, reason, cycles.Count, open, closed, span, opens, highs);
    }

    private static double Median(double[] sorted) => (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
}
