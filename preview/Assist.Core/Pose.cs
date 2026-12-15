namespace RoyAssist.Core;

internal static class Pose
{
    static bool Bone(double[]? p) => p is { Length: 7 } && p.All(double.IsFinite)
        && Math.Sqrt(p[3]*p[3] + p[4]*p[4] + p[5]*p[5] + p[6]*p[6]) is > .98 and < 1.02;

    // Match the native Owner R1 sanity bound on parent-space xyz (metres).
    internal static bool ValidObservation(double[][] pose)
    {
        if (pose is not { Length: 14 }) return false;
        foreach (var p in pose)
            if (!Bone(p) || Math.Abs(p[0]) > 1000 || Math.Abs(p[1]) > 1000 || Math.Abs(p[2]) > 1000)
                return false;
        return true;
    }

    public static bool Valid(double[][] pose, int i)
    {
        if (pose is not { Length: 14 } || !Bone(pose[0]) || !Bone(pose[1]) || !Bone(pose[12 + i % 2])) return false;
        int start = Profiles.Position(i) - 1;
        for (int b = start; b < start + 5; b++) if (!Bone(pose[b])) return false;
        return true;
    }

    public static double[] Normalize(double[] q)
    {
        double n = Math.Sqrt(q.Sum(x => x*x));
        return q.Select(x => x/n).ToArray();
    }
    static double[] Difference(double[] a, double[] b) => [
        a[0]*b[0] + a[1]*b[1] + a[2]*b[2] + a[3]*b[3],
        a[0]*b[1] - a[1]*b[0] - a[2]*b[3] + a[3]*b[2],
        a[0]*b[2] + a[1]*b[3] - a[2]*b[0] - a[3]*b[1],
        a[0]*b[3] - a[1]*b[2] + a[2]*b[1] - a[3]*b[0]];
    public static double Angle(double[] o, double[] u, double[] q)
    {
        var d = Difference(o, Normalize(q));
        double v = d[1]*u[0] + d[2]*u[1] + d[3]*u[2];
        if (d[0] < 0) v = -v;
        return d[0]*d[0] + v*v < 1e-12 ? double.NaN : 2 * Math.Atan2(v, Math.Abs(d[0])) * (180 / Math.PI);
    }
    public static double Dist(double[] o, double[] q)
    {
        var d = Difference(Normalize(o), Normalize(q));
        return Math.Atan2(Math.Sqrt(d[1]*d[1]+d[2]*d[2]+d[3]*d[3]), Math.Abs(d[0])) * (360 / Math.PI);
    }
    public static double Gauge(double[][] pose, int i, Joint[] joints)
    {
        double sum = 0; int n = 0;
        for (int k = 1; k < 3; k++)
        {
            var j = joints[k];
            double a = Angle(j.O, j.U, pose[Profiles.Position(i)+k][3..]);
            if (double.IsFinite(a)) { sum += a/j.C; n++; }
        }
        return n > 0 ? Math.Clamp(sum/n, 0, 1) : 0;
    }
}
