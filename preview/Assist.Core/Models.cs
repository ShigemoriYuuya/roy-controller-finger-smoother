namespace RoyAssist.Core;

public enum Hand { Left, Right }
public enum Finger { Ring, Pinky }

// Serialized in the order Left/Ring, Left/Pinky, Right/Ring, Right/Pinky.
// Packed bones 0,1,16..25,29,30. Position xyz, quaternion wxyz, monotonic milliseconds.
public interface IAlphaTransport : IDisposable
{
    bool TryRead(Hand hand, out InputFrame frame);
    bool TryWrite(Command command);
}
public sealed record InputFrame(Hand Hand, ulong Time, ulong Gen, ulong Serial, ulong Revision,
    double[] Delta, double[][] Raw, double[][] Sent);
public sealed record Joint(double[] O, double[] U, double C, double Sigma, double Target);
public sealed record FingerCommand(ulong Gen, int DeadZone, int Level, int Open, Joint[] Joints, int Limit = 10, int Sensitivity = 100);
public sealed record Command(ulong Time, ulong Revision, FingerCommand?[] Fingers);

public sealed record FingerSettings(bool Selected = false, int DeadZone = 25, int Level = 50,
    int? OpenOverride = null, string Base = "standard", int Limit = 10, int Sensitivity = 100);
public sealed record CalibrationResult(bool Ok, int Cycles, int Used, string Text);
public sealed record FingerRow(Hand Hand, Finger Finger, FingerSettings Settings, bool Applied,
    bool Seen, double? Delta, double Gauge, string Status, string Text, string ActiveBase,
    bool HasPersonal, CalibrationResult? Result);
public sealed record SessionSnapshot(bool Connected, bool Linked, bool CanEdit, string Message,
    string SaveError, bool Saving, string Phase, double Remaining, Hand? MeasuringHand,
    ulong Revision, IReadOnlyList<FingerRow> Rows);
