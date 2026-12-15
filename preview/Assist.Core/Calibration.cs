namespace RoyAssist.Core;

// Alpha 0.2A, sent endpoints only. The raw/sent gap is a diagnostic, not a rejection gate.
// Source timestamps, not arrival intervals, define the measurement window and contiguous holds.
internal sealed class Calibration
{
    public Hand? Hand { get; }
    public ulong Start { get; }
    public ulong End { get; }
    readonly Joint[][] standards;
    readonly Batch[] batches = [new(), new(), new(), new()];
    readonly StreamState[] streams = [new(), new()];
    sealed class StreamState
    {
        public ulong Gen;
        public ulong? Last;
        public bool Lost, Changed;
    }
    sealed class Batch
    {
        public int Segment;
        public readonly List<Sample> Samples = [];
    }
    sealed record Sample(ulong Time, int Segment, double[] Sent, double[] Raw, double[][] Q)
    {
        public double Bend => (Sent[1] + Sent[2]) / 2;
    }
    sealed record Visit(char Kind, int Segment)
    {
        public List<Sample> Settled { get; } = [];
        public double Rep => Median(Settled.Select(x => x.Bend));
    }
    sealed record Cycle(Visit Open, Visit Closed, Visit Return)
    {
        public double Amp => Closed.Rep - Open.Rep;
    }
    public sealed record Result(ulong Gen, Joint[]? Profile, int Cycles, int Used,
        string[] Why, double? Release = null, double[]? RawGap = null)
    {
        public string FailureText => Why.FirstOrDefault() switch
        {
            "no_frames" => "入力がありません",
            "no_signal" => "開閉の幅が足りません",
            "few_cycles" => "開閉の往復が足りません",
            "few_samples" => "開閉の端で少し長く止めてください",
            "repro" => "同じ力で繰り返してください",
            "release" => "最後に指を開いてください",
            "joint_c" => "関節の開閉幅が足りません",
            "snr" => "開閉幅に対してばらつきが大きすぎます",
            "inverted" => "開閉の向きを判別できません",
            "device" => "機器の接続が変わりました",
            "redecompose" => "関節の姿勢を読み取れません",
            _ => "計測中に入力が途切れました"
        };
    }

    public Calibration(Hand? hand, ulong start, Joint[][] standards)
    {
        Hand = hand;
        Start = checked(start + 1500);
        End = checked(Start + 10000);
        this.standards = standards;
    }
    public bool Includes(int h) => Hand == null || (int)Hand == h;
    public void Lost(int h) => streams[h].Lost = true;
    public void Feed(InputFrame f)
    {
        int h = (int)f.Hand;
        if (h is < 0 or > 1 || !Includes(h) || f.Time < Start || f.Time >= End) return;
        var state = streams[h];
        if (f.Gen == 0 || state.Gen != 0 && f.Gen != state.Gen) { state.Changed = true; return; }
        state.Gen = f.Gen;
        if (f.Time == state.Last) return;
        if (f.Time < state.Last) { batches[h*2].Segment++; batches[h*2+1].Segment++; return; }
        if (f.Time - (state.Last ?? Start) > 500) state.Lost = true;
        bool gapped = state.Last.HasValue && f.Time - state.Last.Value > 100;
        state.Last = f.Time;
        for (int i = h*2; i <= h*2+1; i++)
        {
            var batch = batches[i];
            if (gapped) batch.Segment++;
            if (!Pose.Valid(f.Raw, i) || !Pose.Valid(f.Sent, i)) { batch.Segment++; continue; }
            double[] raw = new double[3], sent = new double[3];
            double[][] q = new double[3][];
            int k = 0;
            for (; k < 3; k++)
            {
                int j = Profiles.Position(i)+k;
                var axis = standards[i][k];
                q[k] = f.Sent[j][3..];
                sent[k] = Pose.Angle(axis.O, axis.U, q[k]);
                raw[k] = Pose.Angle(axis.O, axis.U, f.Raw[j][3..]);
                if (!double.IsFinite(raw[k]) || !double.IsFinite(sent[k])) break;
            }
            if (k == 3) batch.Samples.Add(new(f.Time, batch.Segment, sent, raw, q));
            else batch.Segment++;
        }
    }

    static double Median(IEnumerable<double> values)
    {
        var a = values.ToArray();
        Array.Sort(a);
        return (a[(a.Length-1)/2] + a[a.Length/2]) / 2;
    }
    static double[] Center(IEnumerable<double[]> quats)
    {
        var q = quats.ToArray();
        var first = q[0];
        for (int i = 1; i < q.Length; i++)
            if (q[i].Zip(first, (x,y) => x*y).Sum() < 0) q[i] = q[i].Select(x => -x).ToArray();
        return Pose.Normalize(Enumerable.Range(0,4).Select(j => Median(q.Select(v => v[j]))).ToArray());
    }

    // A short excursion back into a zone is not a hold. Merge separated holds only
    // when the intervening movement never reached a qualifying opposite endpoint.
    static List<Cycle> Detect(List<Sample> samples, double lo, double hi)
    {
        char Zone(double x) => x <= lo ? 'L' : x >= hi ? 'H' : 'M';
        List<Visit> visits = [];
        for (int a = 0, b; a < samples.Count; a = b+1)
        {
            char kind = Zone(samples[a].Bend);
            int segment = samples[a].Segment;
            b = a;
            while (b+1 < samples.Count && Zone(samples[b+1].Bend) == kind && samples[b+1].Segment == segment) b++;
            if (kind == 'M' || samples[b].Time - samples[a].Time < 100) continue;
            if (visits.Count == 0 || visits[^1].Kind != kind || visits[^1].Segment != segment)
                visits.Add(new(kind, segment));
            for (int j = (a+b+1)/2; j <= b; j++) visits[^1].Settled.Add(samples[j]);
        }
        List<Cycle> cycles = [];
        for (int i = 0; i + 2 < visits.Count; i++)
            if (visits[i].Kind == 'L' && visits[i+1].Kind == 'H' && visits[i+2].Kind == 'L'
                && visits[i].Segment == visits[i+2].Segment)
                cycles.Add(new(visits[i], visits[i+1], visits[i+2]));
        return cycles;
    }
    static double Mad(double[][] groups) => Median(groups.SelectMany(group =>
    {
        double middle = Median(group);
        return group.Select(x => Math.Abs(x - middle));
    }));

    public Result Judge(int i)
    {
        var stream = streams[i/2];
        var samples = batches[i].Samples;
        int n = 0, used = 0;
        Result Fail(string why) => new(stream.Gen, null, n, used, [why]);
        if (stream.Changed) return Fail("device");
        if (stream.Lost || stream.Last.HasValue && End - stream.Last.Value > 500) return Fail("disconnect");
        if (samples.Count == 0) return Fail("no_frames");

        var sorted = samples.Select(x => x.Bend).Order().ToArray();
        double p10 = sorted[(int)(.10 * (sorted.Length-1))], p90 = sorted[(int)(.90 * (sorted.Length-1))];
        double span = p90-p10;
        if (span < 5) return Fail("no_signal");
        var cycles = Detect(samples, p10 + .20*span, p90 - .20*span);
        n = cycles.Count;
        if (n < 3) return Fail("few_cycles");
        double midAmp = Median(cycles.Select(c => c.Amp)), openMid = Median(cycles.Select(c => c.Open.Rep));
        if (midAmp <= 0) return Fail("no_signal");
        var keep = cycles.Where(c => Math.Abs(c.Amp - midAmp) <= .2*midAmp &&
            Math.Abs(c.Open.Rep - openMid) <= .2*midAmp).ToArray();
        used = keep.Length;
        if (used < 3) return Fail("repro");
        var opens = keep.Select(c => c.Open).Append(keep[^1].Return).ToArray();
        var closes = keep.Select(c => c.Closed).ToArray();
        if (Math.Min(opens.Sum(v => v.Settled.Count), closes.Sum(v => v.Settled.Count)) < 15) return Fail("few_samples");
        HashSet<string> why = [];
        var profile = new Joint[3];
        var gaps = new double[3];
        bool invalid = false;
        for (int k = 0; k < 3; k++)
        {
            var axis = standards[i][k];
            var o = Center(opens.Select(v => Center(v.Settled.Select(s => s.Q[k]))));
            double[][] Angles(Visit[] visits) => visits.Select(v => v.Settled.Select(s =>
                Pose.Angle(o, axis.U, s.Q[k])).ToArray()).ToArray();
            var low = Angles(opens);
            var high = Angles(closes);
            if (low.Concat(high).Any(g => g.Any(x => !double.IsFinite(x)))) { why.Add("redecompose"); continue; }
            double c = Median(high.Select(Median)) - Median(low.Select(Median));
            double sigma = Math.Max(.25, 1.4826 * Math.Max(Mad(low), Mad(high)));
            gaps[k] = opens.Concat(closes).Max(v => Math.Abs(Median(v.Settled.Select(s => s.Raw[k])) -
                Median(v.Settled.Select(s => s.Sent[k]))));
            var closed = Center(closes.SelectMany(v => v.Settled).Select(s => s.Q[k]));
            if (Pose.Dist(axis.O, closed) <= Pose.Dist(axis.O, o)) why.Add("inverted");
            else if (c < 5) why.Add("joint_c");
            else if (c/sigma < 8) why.Add("snr");
            if (c is >= 5 and < 150 && sigma is > 0 and <= 180)
                profile[k] = Profiles.Create(o, axis.U, c, sigma);
            else invalid = true;
        }
        double release = (opens[^1].Rep - openMid) / midAmp;
        if (Math.Abs(release) > .20) why.Add("release");
        if (invalid && why.Count == 0) why.Add("joint_c");
        string[] priority = ["release", "joint_c", "snr", "inverted", "redecompose"];
        return new(stream.Gen, why.Count == 0 ? profile : null, n, used, priority.Where(why.Contains).ToArray(),
            release, gaps);
    }
}
