using System.IO.Compression;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace CineCam.Director.Replay;

/// <summary>
/// Version 3 stores crew, parachutes, explosions and additional flight state. Version 2 stores part channels,
/// neighbors, follow changes, events and vehicle state. A version 1 file has no events, states or centers of mass, so its markers
/// become events and the rest is derived from the poses.
/// </summary>
public static class ReplayFile
{
    public const int CurrentVersion = 3;
    public const int MaxBytes = 256 * 1024 * 1024;
    public const int EventLimit = 10000;

    /// <summary>The most characters of the detail of an event.</summary>
    public const int DetailLimit = 200;

    /// <summary>The loader drops the channels of a segment with more.</summary>
    public const int ChannelLimit = 4096;

    /// <summary>The most keys of all part channels of a file. The loader drops the channels of the segments over it.</summary>
    public const long ChannelValueLimit = 20000000;
    private static readonly JsonSerializerOptions Options = new() { MaxDepth = 32 };
    private sealed record Envelope(int Version, ReplayFlight Flight);

    public static void Save(string path, ReplayFlight flight)
    {
        ReplayFlight clean = Validate(flight);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new Envelope(CurrentVersion, clean), Options);
        if (json.Length > MaxBytes)
            throw new InvalidDataException(UiText.MessageText("text.73601aaa1792", "Replay is too large."));
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
                    gzip.Write(json);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    // The sizes include the comma that separates an item from the next one.
    public static long MeasureSample(ReplaySample sample) => JsonSerializer.SerializeToUtf8Bytes(sample, Options).Length + 1;
    public static long MeasureText(string text) => JsonSerializer.SerializeToUtf8Bytes(text, Options).Length + 1;
    public static long MeasureExplosion(ReplayExplosion item) => JsonSerializer.SerializeToUtf8Bytes(item, Options).Length + 1;
    public static long MeasureDestruction(ReplayDestruction item) => JsonSerializer.SerializeToUtf8Bytes(item, Options).Length + 1;
    public static long MeasureNumber(double value) => JsonSerializer.SerializeToUtf8Bytes(value, Options).Length + 1;
    public static long MeasureNumber(float value) => JsonSerializer.SerializeToUtf8Bytes(value, Options).Length + 1;

    // The extra bytes are the property name of the list.
    public static long MeasureChannels(List<ReplayChannel> channels) =>
        JsonSerializer.SerializeToUtf8Bytes(channels, Options).Length + 16;

    public static ReplayFlight Load(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxBytes) throw new InvalidDataException(UiText.MessageText("text.73601aaa1792", "Replay is too large."));
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        byte[] block = new byte[81920];
        int count;
        while ((count = gzip.Read(block)) != 0)
        {
            if (buffer.Length + count > MaxBytes) throw new InvalidDataException(UiText.MessageText("text.73601aaa1792", "Replay is too large."));
            buffer.Write(block, 0, count);
        }
        Envelope envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), Options) ?? throw new InvalidDataException(UiText.MessageText("text.717965eb0500", "Replay is empty.")); }
        catch (JsonException ex) { throw new InvalidDataException(UiText.MessageText("text.bd0bad70f515", "Replay JSON is invalid."), ex); }
        if (envelope.Version is not (1 or 2 or CurrentVersion)) throw new InvalidDataException(UiText.Format("text.fb88d5052042", $"Unsupported replay version {envelope.Version}."));
        ReplayFlight flight = Validate(envelope.Flight) with { FormatVersion = envelope.Version };
        if (envelope.Version == 1)
            flight = flight with { Events = ReplayEvents.FromMarkers(flight.Markers), FormatVersion = 1 };
        return flight;
    }

    private static ReplayFlight Validate(ReplayFlight flight)
    {
        static void Require([DoesNotReturnIf(false)] bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(UiText.Concat(UiText.MessageText("text.77f8f6f7fde6", "Invalid replay: "), message));
        }
        static bool SupportedVector(V3 v) => v.Length <= 1e16;
        static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 16 * 1024 * 1024;
        Require(flight != null, UiText.MessageText("text.23b36cdd183b", "missing flight"));
        Require(Text(flight!.GameVersion) && Text(flight.SystemId) && Text(flight.BodyId) && double.IsFinite(flight.StartTime), UiText.MessageText("text.e40f52febf80", "flight metadata"));
        Require(flight.Actors != null && flight.Markers != null && flight.Views != null && flight.Events != null, UiText.MessageText("text.20fb4589303a", "missing lists"));
        Require(flight.Actors!.Count > 0 && flight.Actors.Count <= ReplaySampling.ActorLimit && flight.Markers!.Count <= 100000 && flight.Views!.Count <= 100000
            && flight.Events!.Count <= EventLimit, UiText.MessageText("text.49a74a7e3fbc", "invalid number of items"));
        var ids = new HashSet<int>();
        var actors = new List<ReplayActor>();
        int sampleCount = 0;
        long channelValues = 0;
        foreach (ReplayActor actor in flight.Actors)
        {
            Require(actor != null && ids.Add(actor.Id) && Text(actor.Name) && actor.Segments != null && actor.Segments.Count > 0 && actor.Segments.Count <= 10000, "actor");
            Require(actor!.Kitten is not string kitten || (!string.IsNullOrWhiteSpace(kitten) && kitten.Length <= 256), UiText.MessageText("text.6e3e3d06e5ca", "actor kitten"));
            var segments = new List<ReplaySegment>();
            double previousStart = -1;
            for (int i = 0; i < actor!.Segments.Count; i++)
            {
                ReplaySegment segment = actor.Segments[i];
                Require(segment != null && double.IsFinite(segment.Start) && segment.Start >= 0 && segment.Start > previousStart && Text(segment.Definition) && segment.Samples != null && segment.Samples.Count > 0, "segment");
                Require(segment!.CenterOfMass is not V3 center || (double.IsFinite(center.Length) && center.Length <= 1e5), UiText.MessageText("text.51e49d8a84a6", "segment center of mass"));
                previousStart = segment.Start;
                sampleCount += segment.Samples.Count;
                Require(sampleCount <= 2000000, UiText.MessageText("text.299663edc03a", "too many samples"));
                var samples = new List<ReplaySample>();
                double previousTime = -1;
                foreach (ReplaySample sample in segment.Samples)
                {
                    Require(sample != null && double.IsFinite(sample.Time) && sample.Time >= segment.Start && sample.Time > previousTime && SupportedVector(sample.Position) && sample.Nozzles != null && sample.Nozzles.Length <= 4096 && float.IsFinite(sample.AmbientPressure) && float.IsFinite(sample.AirDensity) && SupportedVector(sample.AirVelocity), "sample");
                    Require(sample!.State is not ReplayState state || (float.IsFinite(state.Altitude) && float.IsFinite(state.Speed) && float.IsFinite(state.Radial)
                        && (state.Ground is not float ground || float.IsFinite(ground)) && state.Sequence >= 0 && state.Sequence <= 1000000 && state.Docked >= 0 && state.Docked <= 100000), UiText.MessageText("text.73cb9224fbec", "sample state"));
                    Require(sample.Kitten is not ReplayKitten kittenState || kittenState.IsValid(), UiText.MessageText("text.f0c510fd05ce", "sample kitten"));
                    if (i + 1 < actor.Segments.Count)
                        Require(actor.Segments[i + 1] != null && sample.Time < actor.Segments[i + 1].Start, UiText.MessageText("text.ee74bd2ca21a", "sample crosses segment boundary"));
                    previousTime = sample.Time;
                    foreach (ReplayNozzle nozzle in sample.Nozzles)
                        Require(float.IsFinite(nozzle.DutyCycle) && float.IsFinite(nozzle.ExhaustVelocity) && float.IsFinite(nozzle.ExhaustPressure) && float.IsFinite(nozzle.Temperature) && float.IsFinite(nozzle.Gamma) && float.IsFinite(nozzle.SpecificGasConstant) && float.IsFinite(nozzle.ChamberPressure) && float.IsFinite(nozzle.ChamberTemperature) && float.IsFinite(nozzle.ExitPressure) && float.IsFinite(nozzle.ExitTemperature) && SupportedVector(nozzle.Position) && SupportedVector(nozzle.Axis) && SupportedVector(nozzle.RestPosition) && SupportedVector(nozzle.RestAxis)
                            && (nozzle.Throttle is not float throttle || (float.IsFinite(throttle) && throttle >= 0f && throttle <= 2f)), "nozzle");
                    samples.Add(sample with { Rotation = ReplayTimeline.Normalize(sample.Rotation) });
                }
                List<ReplayChannel>? channels = Channels(segment.Channels, ReplayChannelKind.IsKnown, ref channelValues);
                List<ReplayChannel>? chutes = Channels(segment.Chutes, ReplayChannelKind.IsChute, ref channelValues);
                segments.Add(segment with { Samples = samples, Channels = channels, PartKey = channels == null ? null : segment.PartKey,
                    Chutes = chutes, ChuteKey = chutes == null ? null : segment.ChuteKey });
            }
            double lastTime = segments[^1].Samples[^1].Time;
            Require(actor.End is not double end || (double.IsFinite(end) && end >= lastTime), UiText.MessageText("text.613c60cfaa34", "actor end"));
            actors.Add(actor with { Segments = segments });
        }
        double duration = ReplayTimeline.Duration(flight);
        Require(flight.EndTime is not double terminalEnd || (double.IsFinite(terminalEnd) && terminalEnd >= 0), "terminal effect end");
        Require(actors[0].Segments[0].Start == 0, UiText.MessageText("text.d0e0e8215631", "the primary vehicle does not start at time zero"));
        foreach (ReplayMarker marker in flight.Markers)
            Require(marker != null && double.IsFinite(marker.Time) && marker.Time >= 0 && marker.Time <= duration && Text(marker.Label), "marker");
        foreach (ReplayEvent item in flight.Events)
            Require(item != null && double.IsFinite(item.Time) && item.Time >= 0 && item.Time <= duration && item.Name is { Length: > 0 and <= 64 }
                && EventName.TryParse(item.Name, out EventName name, out _) && name.Canonical == item.Name
                && (item.Detail is null || item.Detail.Length <= DetailLimit), "event");
        double previousFollow = 0.0;
        foreach (ReplayFollow follow in flight.Follows ?? [])
        {
            Require(follow != null && double.IsFinite(follow.Time) && follow.Time > previousFollow && follow.Time <= duration
                && actors.Find(actor => actor.Id == follow.ActorId) is { } followed && followed.Segments[0].Start <= follow.Time
                && (followed.End is not double followEnd || followEnd > follow.Time), "follow");
            previousFollow = follow!.Time;
        }
        Require((flight.Follows?.Count ?? 0) <= EventLimit, UiText.MessageText("text.300e9a121282", "too many follow changes"));
        var views = new List<ReplayView>();
        foreach (ReplayView view in flight.Views)
        {
            Require(view != null && Text(view.Name) && double.IsFinite(view.Time) && view.Time >= 0 && view.Time <= duration
                && ReplayView.SupportsPosition(view.Position, view.ActorId) && double.IsFinite(view.Fov) && view.Fov > 0 && view.Fov < 180, "view");
            views.Add(view! with { Rotation = ReplayTimeline.Normalize(view.Rotation) });
        }
        views.Sort(static (a, b) => a.Time.CompareTo(b.Time));
        var events = flight.Events.OrderBy(item => item.Time).ToList();
        Require((flight.Explosions?.Count ?? 0) <= EventLimit && (flight.Destructions?.Count ?? 0) <= EventLimit, UiText.MessageText("text.bd7859d82dac", "too many explosions"));
        foreach (ReplayExplosion item in flight.Explosions ?? [])
        {
            Require(item != null && double.IsFinite(item.Time) && item.Time >= 0 && item.Time <= duration && Text(item.Template) && item.Template.Length <= 256
                && Text(item.Body) && item.Body.Length <= 256 && SupportedVector(item.Position) && SupportedVector(item.Velocity)
                && float.IsFinite(item.Intensity) && item.Intensity >= 0 && float.IsFinite(item.AmbientPressure) && item.AmbientPressure >= 0
                && item.Seed >= 0 && item.VolumeId >= 0 && item.MergeTargetId >= 0 && item.ReplacesId >= 0, "explosion");
        }
        var volumeIds = new Dictionary<int, ReplayExplosion>();
        var presentIds = new HashSet<int>();
        foreach (ReplayExplosion item in (flight.Explosions ?? []).OrderBy(item => item.Time))
        {
            if (item.MergeTargetId > 0)
            {
                Require(item.VolumeId == 0 && item.ReplacesId == 0 && item.Seed == 0
                    && presentIds.Contains(item.MergeTargetId) && volumeIds.TryGetValue(item.MergeTargetId, out var birth)
                    && birth.Template == item.Template && birth.Body == item.Body, "explosion merge target");
            }
            else if (item.VolumeId > 0)
            {
                Require(item.Seed > 0 && volumeIds.TryAdd(item.VolumeId, item), "explosion volume identity");
                if (item.ReplacesId > 0)
                    Require(presentIds.Remove(item.ReplacesId), "explosion replacement target");
                presentIds.Add(item.VolumeId);
            }
            else Require(item.ReplacesId == 0, "unidentified explosion replacement");
        }
        foreach (ReplayDestruction item in flight.Destructions ?? [])
        {
            Require(item != null && double.IsFinite(item.Time) && item.Time >= 0 && item.Time <= duration && Text(item.Cause) && item.Cause.Length <= 64
                && float.IsFinite(item.Intensity) && float.IsFinite(item.PropellantMass) && float.IsFinite(item.AmbientPressure)
                && (item.Part == null || item.Part.Length <= 256), "destruction");
        }
        return flight with
        {
            Actors = actors, Views = views, Events = events, Follows = flight.Follows is { Count: > 0 } follows ? [.. follows] : null,
            Explosions = flight.Explosions is { Count: > 0 } explosions ? explosions.OrderBy(item => item.Time).ToList() : null,
            Destructions = flight.Destructions is { Count: > 0 } destructions ? destructions.OrderBy(item => item.Time).ToList() : null,
            Countdown = ValidCountdown(flight.Countdown, duration),
        };
    }

    // The countdown only changes the clock that the replay draws, so a list with a bad step is left out and the
    // flight still loads. A step recorded in the frame after the last sample is moved onto the end.
    private static List<ReplayCountdownStep>? ValidCountdown(List<ReplayCountdownStep>? steps, double duration)
    {
        if (steps is not { Count: > 0 } || steps.Count > EventLimit)
            return null;
        foreach (ReplayCountdownStep step in steps)
        {
            if (step == null || !double.IsFinite(step.Time) || step.Time < 0 || !Countdown.CountdownSteps.IsKnown(step.Step)
                || !double.IsFinite(step.Value) || Math.Abs(step.Value) > 1e6)
                return null;
        }

        return steps.Select(step => step with { Time = Math.Min(step.Time, duration) }).OrderBy(step => step.Time).ToList();
    }

    // The part state only changes the look of the parts, so a segment over a limit keeps its flight and
    // loses these channels.
    private static List<ReplayChannel>? Channels(List<ReplayChannel>? channels, Func<string?, bool> known, ref long channelValues)
    {
        if (channels == null)
            return null;
        if (!channels.TrueForAll(channel => channel != null && known(channel.Kind) && channel.Times != null && channel.Values != null
                && channel.Times.Count > 0 && channel.Times.Count == channel.Values.Count))
            throw new InvalidDataException(UiText.MessageText("text.45ceb8ec251c", "Invalid replay: part channel"));
        foreach (ReplayChannel channel in channels)
        {
            double previousKey = double.NegativeInfinity;
            for (int k = 0; k < channel.Times.Count; k++)
            {
                double key = channel.Times[k];
                float value = channel.Values[k];
                if (!(double.IsFinite(key) && key >= 0 && key > previousKey && float.IsFinite(value) && Math.Abs(value) <= 1e6f))
                    throw new InvalidDataException(UiText.MessageText("text.1f23ae8606d3", "Invalid replay: part channel key"));
                previousKey = key;
            }
        }

        long values = channels.Sum(channel => (long)channel.Times.Count);
        if (channels.Count > ChannelLimit || channelValues + values > ChannelValueLimit)
            return null;
        channelValues += values;
        return channels;
    }
}
