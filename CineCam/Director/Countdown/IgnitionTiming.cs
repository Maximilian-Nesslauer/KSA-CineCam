namespace CineCam.Director.Countdown;

/// <summary>
/// The lead of the engine start of a countdown, in frames, and its measurement. The game applies the staging key in
/// the input pass of the next frame (InputEvents.ApplyInputEvents runs Vehicle.ProcessInput), and the engine controller
/// becomes active one input pass later (EngineController.SetIsActive goes through InputEvents.IActivateInputBuffer), so
/// the first thrust comes some frames after the send, and how many depends on the propellant feed of the vehicle.
/// A countdown sends the engine start that many frames before T-0. It counts the frames from the send to the first
/// thrust, and the next countdown of a vehicle with the same id (Astronomical.Id, the name of the vehicle) in this game uses that count.
/// </summary>
public sealed class IgnitionTiming
{
    /// <summary>The frames from the send to the first thrust of the stock Rocket on the pad.</summary>
    public const int DefaultFrames = 2;

    // The weight of a new frame in the mean frame time, so one slow frame moves the lead only a little.
    private const double FrameWeight = 0.25;

    private static readonly Dictionary<string, int> Measured = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    private long _frame;
    private long _sentFrame = -1;
    private double _lastTime = double.NaN;
    private bool _measured;

    /// <param name="frames">The lead in frames, from <see cref="FramesFor"/>.</param>
    public IgnitionTiming(int frames)
    {
        Frames = Math.Clamp(frames, 0, LaunchCountdown.MaxIgniteLead);
    }

    public int Frames { get; }

    /// <summary>The mean take seconds of one frame, or 0 before the second frame.</summary>
    public double FrameSeconds { get; private set; }

    /// <summary>The take seconds of the lead at the current frame time.</summary>
    public double LeadSeconds => Frames * FrameSeconds;

    /// <summary>The frames from the send to the first thrust, once both came.</summary>
    public int? MeasuredFrames { get; private set; }

    /// <summary>The lead of the take when it names one, else the measured frames of the vehicle, else <see cref="DefaultFrames"/>.</summary>
    public static int FramesFor(string vehicle, int? configured)
    {
        if (configured is int frames)
            return Math.Clamp(frames, 0, LaunchCountdown.MaxIgniteLead);
        lock (Gate)
            return Measured.TryGetValue(vehicle, out int seen) ? seen : DefaultFrames;
    }

    /// <summary>Forgets the measured frames, for a test and for the unload of the mod.</summary>
    public static void Forget()
    {
        lock (Gate)
            Measured.Clear();
    }

    /// <summary>
    /// Counts one frame of the countdown at the take time. A frame in which the take time stands still, as in a pause,
    /// is not counted and keeps the frame time, so a pause between the send and the thrust does not grow the lead.
    /// </summary>
    public void Frame(double time)
    {
        double step = time - _lastTime;
        if (step > 0.0 && double.IsFinite(step))
        {
            _frame++;
            FrameSeconds = FrameSeconds > 0.0 ? FrameSeconds + (step - FrameSeconds) * FrameWeight : step;
        }

        if (double.IsFinite(time))
            _lastTime = time;
    }

    /// <summary>Notes that the engine start went out in this frame.</summary>
    public void Sent() => _sentFrame = _frame;

    /// <summary>
    /// Notes the first thrust in this frame after a send, and keeps the count for the vehicle when it is at most
    /// <see cref="LaunchCountdown.MaxIgniteLead"/>, because a longer wait means that something else held the engines.
    /// Gives the frames, or null without a send.
    /// </summary>
    public int? Thrust(string vehicle)
    {
        if (_sentFrame < 0 || _measured)
            return MeasuredFrames;
        _measured = true;
        int frames = (int)Math.Min(_frame - _sentFrame, int.MaxValue);
        MeasuredFrames = frames;
        if (frames is >= 1 and <= LaunchCountdown.MaxIgniteLead && vehicle.Length > 0)
        {
            lock (Gate)
                Measured[vehicle] = frames;
        }

        return frames;
    }
}
