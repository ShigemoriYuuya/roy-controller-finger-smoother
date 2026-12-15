using System.Text.Json;

namespace RoyPreview.Research;

internal sealed class LogFullException : Exception;

internal sealed class LocalLog : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly FileStream file;
    private readonly MemoryStream batch = new();
    private readonly Action? beforeWrite;
    private long room;
    internal long Dropped;
    internal string Path { get; }
    internal string Id => id;
    internal long SavedLength => file.Position;

    internal static void CheckDirectory(string root)
    {
        for (var d = new DirectoryInfo(root); d != null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked research path.");
    }
    internal bool HasRows => batch.Length > 0;

    internal LocalLog(string root, long maxBytes, Action? beforeWrite)
    {
        this.beforeWrite = beforeWrite;
        room = maxBytes;
        CheckDirectory(root);
        Directory.CreateDirectory(root);
        CheckDirectory(root);
        foreach (var previous in new DirectoryInfo(root).EnumerateFiles("session-*.jsonl"))
        {
            if ((previous.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (previous.Length >= room) throw new LogFullException();
            room -= previous.Length;
        }
        if (room <= 0) throw new LogFullException();
        Path = System.IO.Path.Combine(root, $"session-{id}.jsonl");
        file = new(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    // Batch at most one input and its shutdown events into one physical write.
    internal void Write<T>(long tMs, string kind, T data)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { v = 2, session = id, tMs, kind, data }, Json);
        if (bytes.Length + 1 > room - batch.Length || batch.Length + bytes.Length >= 65536)
            throw new LogFullException();
        batch.Write(bytes);
        batch.WriteByte(10);
    }

    internal void PrepareWrite() => beforeWrite?.Invoke();
    internal void Commit(bool final = false)
    {
        batch.WriteTo(file);
        file.Flush(flushToDisk: final);
        room -= batch.Length;
        batch.SetLength(0);
    }

    public void Dispose() { batch.Dispose(); file.Dispose(); }
}

internal sealed class Totals
{
    internal sealed class Count
    {
        internal long Passive, Armed, Unconnected, Gaps, Detections, ArmedDetections, Unlabeled,
            RingCandidates, PinkyCandidates, Held, Rejected;

        // A receipt alone is not evidence about the span after it. Keep that span
        // separate, split at arm boundaries, until its second endpoint arrives.
        internal long Missing, Boundary, PendingPassive, PendingArmed;
        internal long Pending => PendingPassive + PendingArmed;

        internal void ConfirmPair()
        {
            Passive += PendingPassive;
            Armed += PendingArmed;
            PendingPassive = PendingArmed = 0;
        }

        internal void EndPair(bool broken)
        {
            if (broken) Missing += Pending;
            else Boundary += Pending;
            PendingPassive = PendingArmed = 0;
        }

        internal void Add(bool armed, string label, string ring, string pinky)
        {
            Detections++;
            if (armed) ArmedDetections++;
            if (label == "unlabeled") Unlabeled++;
            if (ring == "candidate") RingCandidates++;
            if (pinky == "candidate") PinkyCandidates++;
            if (ring == "hold") Held++;
            if (pinky == "hold") Held++;
            if (ring == "reject") Rejected++;
            if (pinky == "reject") Rejected++;
        }
    }

    internal readonly Count[] Hands = [new(), new()];
    internal long Paused;
    internal static readonly string Empty = new Totals().Export(0, 0);

    // Explicit numeric allowlist, never a redaction of event data.
    internal Dictionary<string, long> Fields(long at, long dropped)
    {
        var d = new Dictionary<string, long> { ["v"] = 2, ["elapsedMs"] = at, ["pausedMs"] = Paused, ["dropped"] = dropped };
        for (int i = 0; i < 2; i++)
        {
            var c = Hands[i];
            string side = i == 0 ? "left" : "right";
            d[side + "PassiveMs"] = c.Passive;
            d[side + "ArmedMs"] = c.Armed;
            d[side + "UnconnectedMs"] = c.Unconnected;
            d[side + "MissingMs"] = c.Missing;
            d[side + "PendingMs"] = c.Pending;
            d[side + "BoundaryMs"] = c.Boundary;
            d[side + "Gaps"] = c.Gaps;
            d[side + "Detections"] = c.Detections;
            d[side + "ArmedDetections"] = c.ArmedDetections;
            d[side + "Unlabeled"] = c.Unlabeled;
            d[side + "RingCandidates"] = c.RingCandidates;
            d[side + "PinkyCandidates"] = c.PinkyCandidates;
            d[side + "Held"] = c.Held;
            d[side + "Rejected"] = c.Rejected;
        }
        return d;
    }

    internal string Export(long at, long dropped) => JsonSerializer.Serialize(Fields(at, dropped));
    internal string Status(long at)
    {
        static string Data(Count c) => $"{c.Detections}/{c.RingCandidates + c.PinkyCandidates}/{c.Held}/{c.Rejected}/{c.Gaps}";
        static string Time(Count c) => $"{c.Missing}/{c.Pending}/{c.Boundary}";
        return $"{at / 1000}s 検出/候補/保留/棄却/分断 (detect/candidate/hold/reject/gap) L {Data(Hands[0])} R {Data(Hands[1])}"
            + $"  確定欠測/待ち/端数 ms (missing/pending/boundary) L {Time(Hands[0])} R {Time(Hands[1])}";
    }
}
