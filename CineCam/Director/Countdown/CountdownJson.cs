using System.Text.Json;
using CineCam.Director.Countdown;

namespace CineCam.Director;

// The "countdown" object of a take. An older CineCam keeps it as an unknown field of the take and writes it back.
public static partial class ShotFileJson
{
    private const string ManualStart = "manual";

    private sealed partial class Reader
    {
        private LaunchCountdown ReadCountdown(Obj obj)
        {
            var countdown = new LaunchCountdown
            {
                Length = obj.OptNum("length", LaunchCountdown.MinLength, LaunchCountdown.MaxLength) ?? LaunchCountdown.DefaultLength,
                Ignite = obj.OptBool("ignite") ?? false,
                ShowAfter = obj.OptNum("showAfter", 0.0, LaunchCountdown.MaxShowAfter) ?? LaunchCountdown.DefaultShowAfter,
                WaitTimeout = obj.OptNum("waitTimeout", LaunchCountdown.MinWaitTimeout, LaunchCountdown.MaxWaitTimeout) ?? LaunchCountdown.DefaultWaitTimeout,
            };

            if (obj.Peek("at", out JsonElement at) && at.ValueKind == JsonValueKind.String)
            {
                if (!string.Equals(obj.OptString("at")!.Trim(), ManualStart, StringComparison.OrdinalIgnoreCase))
                    throw new ShotFileException(obj.Child("at"), UiText.MessageText("text.countdown_json_at", "expected \"manual\", a take time in seconds, or an object with \"event\" or \"time\""));
                countdown.At = null;
            }
            else if (obj.Has("at"))
            {
                countdown.At = ReadTrigger(obj, "at");
                if (countdown.At.Delay < 0.0)
                {
                    _warnings.Add(UiText.WithPrefix(obj.Child("at") + ": ", UiText.MessageText("text.countdown_json_delay", "a countdown starts at its event or after it, so the delay was set to 0")));
                    countdown.At.Delay = 0.0;
                }
            }

            double? sequence = obj.OptNum("sequence", 1.0, 1e6);
            if (sequence.HasValue)
            {
                if (sequence.Value != Math.Floor(sequence.Value))
                    throw new ShotFileException(obj.Child("sequence"), UiText.MessageText("text.5015ab8d9d3b", "expected a whole number from 1"));
                countdown.Sequence = (int)sequence.Value;
            }

            string? t0 = obj.OptString("t0");
            if (t0 != null)
                countdown.T0 = Obj.ParseEnum<CountdownT0Source>(obj.Child("t0"), t0.Trim());
            if (countdown.T0 == CountdownT0Source.LaunchProvider && countdown.Ignite)
                _warnings.Add(UiText.WithPrefix(obj.Child("ignite") + ": ", UiText.MessageText("text.countdown_json_provider_ignite", "the flight computer launches when T-0 comes from it, so CineCam does not start the engines")));
            if (countdown.T0 == CountdownT0Source.LaunchProvider && obj.Peek("holds", out JsonElement listed) && listed.ValueKind == JsonValueKind.Array && listed.GetArrayLength() > 0)
                _warnings.Add(UiText.WithPrefix(obj.Child("holds") + ": ", UiText.MessageText("text.countdown_json_provider_holds", "the flight computer sets T-0, so the holds of the take do not apply")));

            double? lead = obj.OptNum("igniteLead", 0.0, LaunchCountdown.MaxIgniteLead);
            if (lead.HasValue)
            {
                if (lead.Value != Math.Floor(lead.Value))
                    throw new ShotFileException(obj.Child("igniteLead"), UiText.Format("text.countdown_json_lead", $"expected a whole number of frames from 0 to {LaunchCountdown.MaxIgniteLead}"));
                countdown.IgniteLead = (int)lead.Value;
            }

            if (obj.TryGet("holds", out JsonElement holds))
            {
                if (holds.ValueKind != JsonValueKind.Array)
                    throw new ShotFileException(obj.Child("holds"), UiText.MessageText("text.countdown_json_holds", "expected a list of holds"));
                int index = 0;
                foreach (JsonElement item in holds.EnumerateArray())
                {
                    var hold = new Obj(item, UiText.Format("", $"{obj.Child("holds")}[{index}]"));
                    double value = hold.OptNum("at", -LaunchCountdown.MaxLength, 0.0) ?? throw new ShotFileException(hold.Child("at"), UiText.MessageText("text.7d4dd646b1f8", "this field is required"));
                    if (value >= 0.0 || value < -countdown.Length)
                        throw new ShotFileException(hold.Child("at"), UiText.Format("text.countdown_json_hold_at", $"a hold is at a countdown value from {-countdown.Length:0.###} up to but not including 0"));
                    if (countdown.Holds.Any(h => h.At == value))
                        throw new ShotFileException(hold.Child("at"), UiText.MessageText("text.countdown_json_hold_twice", "two holds are at the same countdown value"));
                    var entry = new CountdownHold { At = value, Seconds = hold.ReqNum("seconds", 0.0, LaunchCountdown.MaxHoldSeconds, minExclusive: true) };
                    hold.CollectExtras(entry.Extras);
                    countdown.Holds.Add(entry);
                    index++;
                }
            }

            if (obj.TryGet("overlay", out JsonElement overlay))
                countdown.Overlay = ReadOverlay(new Obj(overlay, obj.Child("overlay")));
            obj.CollectExtras(countdown.Extras);
            return countdown;
        }

        private static CountdownOverlaySpec ReadOverlay(Obj obj)
        {
            var overlay = new CountdownOverlaySpec
            {
                Show = obj.OptBool("show") ?? true,
                Scale = obj.OptNum("scale", CountdownOverlaySpec.MinScale, CountdownOverlaySpec.MaxScale) ?? 1.0,
            };
            string? position = obj.OptString("position");
            if (position != null)
                overlay.Position = Obj.ParseEnum<CountdownPosition>(obj.Child("position"), position.Replace("-", "", StringComparison.Ordinal));
            string? style = obj.OptString("style");
            if (style != null)
                overlay.Style = Obj.ParseEnum<CountdownStyle>(obj.Child("style"), style);
            obj.CollectExtras(overlay.Extras);
            return overlay;
        }
    }

    private static void WriteCountdown(JsonOut json, LaunchCountdown countdown)
    {
        json.Key("countdown").BeginObject();
        json.Key("length").Num(countdown.Length);
        if (countdown.At == null)
            json.Key("at").Str(ManualStart);
        else if (countdown.At.Kind != TriggerKind.Time || countdown.At.Time != 0.0)
            WriteTrigger(json, countdown.At);
        if (countdown.Ignite)
            json.Key("ignite").Bool(true);
        if (countdown.T0 != CountdownT0Source.Take)
            json.Key("t0").Str(T0Text(countdown.T0));
        if (countdown.Sequence is int sequence)
            json.Key("sequence").Num(sequence);
        if (countdown.IgniteLead is int lead)
            json.Key("igniteLead").Num(lead);
        if (countdown.Holds.Count > 0)
        {
            json.Key("holds").BeginArray();
            foreach (CountdownHold hold in countdown.Holds)
            {
                json.Item().BeginObject();
                json.Key("at").Num(hold.At);
                json.Key("seconds").Num(hold.Seconds);
                WriteExtras(json, hold.Extras);
                json.EndObject();
            }

            json.EndArray();
        }

        if (countdown.ShowAfter != LaunchCountdown.DefaultShowAfter)
            json.Key("showAfter").Num(countdown.ShowAfter);
        if (countdown.WaitTimeout != LaunchCountdown.DefaultWaitTimeout)
            json.Key("waitTimeout").Num(countdown.WaitTimeout);
        if (!countdown.Overlay.IsDefault)
        {
            CountdownOverlaySpec overlay = countdown.Overlay;
            json.Key("overlay").BeginObject();
            if (!overlay.Show)
                json.Key("show").Bool(false);
            if (overlay.Position != CountdownPosition.Bottom)
                json.Key("position").Str(PositionText(overlay.Position));
            if (overlay.Style != CountdownStyle.Minimal)
                json.Key("style").Str(StyleText(overlay.Style));
            if (overlay.Scale != 1.0)
                json.Key("scale").Num(overlay.Scale);
            WriteExtras(json, overlay.Extras);
            json.EndObject();
        }

        WriteExtras(json, countdown.Extras);
        json.EndObject();
    }

    public static string StyleText(CountdownStyle style) => style.ToString().ToLowerInvariant();

    public static string T0Text(CountdownT0Source source) => source == CountdownT0Source.LaunchProvider ? "launchProvider" : "take";

    public static string PositionText(CountdownPosition position) => position switch
    {
        CountdownPosition.Top => "top",
        CountdownPosition.BottomLeft => "bottom-left",
        CountdownPosition.BottomRight => "bottom-right",
        _ => "bottom",
    };
}
