using System.Text;
using System.Text.Json;

namespace CineCam.Director.Assembly;

public sealed class AssemblyFileException(string message) : Exception(message);

/// <summary>
/// Reads and writes the assembly input and the assembly plan as JSON: camelCase names, vectors as [x, y, z],
/// quaternions as [x, y, z, w], enums as camelCase strings, and numbers rounded to 6 decimals. Dictionaries
/// are written in key order, so that one plan always gives the same text.
/// </summary>
public static class AssemblyJson
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true };

    #region Input

    public static string WriteInput(AssemblyInput input)
    {
        return Write(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("version", input.Version);
            w.WriteString("vehicle", input.Vehicle);
            w.WriteString("source", input.Source);
            w.WriteStartArray("parts");
            foreach (AssemblyPart p in input.Parts)
            {
                w.WriteStartObject();
                w.WriteNumber("key", p.Key);
                w.WriteNumber("parent", p.Parent);
                w.WriteString("templateId", p.TemplateId);
                w.WriteString("name", p.Name);
                Vector(w, "position", p.Position);
                Quaternion(w, "rotation", p.Rotation);
                Vector(w, "boundsMin", p.BoundsMin);
                Vector(w, "boundsMax", p.BoundsMax);
                w.WriteString("joint", Camel(p.Joint.ToString()));
                w.WriteStartArray("tags");
                foreach (PartTags tag in System.Enum.GetValues<PartTags>())
                {
                    if (tag != PartTags.None && p.Has(tag))
                        w.WriteStringValue(Camel(tag.ToString()));
                }

                w.WriteEndArray();
                w.WriteNumber("symmetry", p.Symmetry);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("cuts");
            foreach (AssemblyCut c in input.Cuts)
            {
                w.WriteStartObject();
                w.WriteNumber("a", c.A);
                w.WriteNumber("b", c.B);
                w.WriteNumber("sequence", c.Sequence);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    public static AssemblyInput ReadInput(string json)
    {
        using JsonDocument document = Parse(json);
        JsonElement root = Object(document.RootElement, "the file");
        var input = new AssemblyInput
        {
            Version = Int(root, "version", AssemblyInput.CurrentVersion),
            Vehicle = Text(root, "vehicle"),
            Source = Text(root, "source"),
        };
        if (input.Version > AssemblyInput.CurrentVersion)
            throw new AssemblyFileException($"version {input.Version} is newer than this reader ({AssemblyInput.CurrentVersion})");
        foreach (JsonElement e in Array(root, "parts"))
        {
            var part = new AssemblyPart
            {
                Key = Int(e, "key", input.Parts.Count),
                Parent = Int(e, "parent", -1),
                TemplateId = Text(e, "templateId"),
                Name = Text(e, "name"),
                Position = Vector(e, "position", V3.Zero),
                Rotation = Quaternion(e, "rotation"),
                BoundsMin = Vector(e, "boundsMin", V3.Zero),
                BoundsMax = Vector(e, "boundsMax", V3.Zero),
                Joint = Enum<JointKind>(e, "joint", JointKind.Stack),
                Symmetry = Int(e, "symmetry", -1),
            };
            foreach (JsonElement tag in Array(e, "tags"))
            {
                if (tag.ValueKind == JsonValueKind.String && System.Enum.TryParse(tag.GetString(), true, out PartTags value))
                    part.Tags |= value;
            }

            input.Parts.Add(part);
        }

        foreach (JsonElement e in Array(root, "cuts"))
            input.Cuts.Add(new AssemblyCut(Int(e, "a", -1), Int(e, "b", -1), Int(e, "sequence", 0)));
        return input;
    }

    #endregion

    #region Plan

    public static string WritePlan(AssemblyPlan plan)
    {
        return Write(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("version", plan.Version);
            w.WriteString("vehicle", plan.Vehicle);
            w.WriteNumber("partCount", plan.PartCount);
            Number(w, "duration", plan.Duration);
            WriteOptions(w, plan.Options);
            w.WriteStartArray("pieces");
            foreach (AssemblyPiece piece in plan.Pieces)
            {
                w.WriteStartObject();
                w.WriteNumber("id", piece.Id);
                w.WriteString("kind", Camel(piece.Kind.ToString()));
                Ints(w, "parts", piece.Parts);
                RigidValue(w, "spot", piece.Spot);
                w.WriteNumber("neighbor", piece.Neighbor);
                w.WriteString("label", piece.Label);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("steps");
            foreach (AssemblyStep step in plan.Steps)
            {
                w.WriteStartObject();
                w.WriteNumber("id", step.Id);
                w.WriteString("kind", Camel(step.Kind.ToString()));
                Ints(w, "parts", step.Parts);
                Ints(w, "pieces", step.Pieces);
                Number(w, "start", step.Start);
                Number(w, "end", step.End);
                Ints(w, "after", step.After);
                w.WriteString("label", step.Label);
                if (step.Crane)
                    w.WriteBoolean("crane", true);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("order");
            foreach (AssemblyOrderEntry entry in plan.Order)
            {
                w.WriteStartObject();
                w.WriteString("key", entry.Key);
                w.WriteStartArray("keys");
                foreach (string key in entry.Keys)
                    w.WriteStringValue(key);
                w.WriteEndArray();
                Ints(w, "pieces", entry.Pieces);
                w.WriteString("kind", Camel(entry.Kind.ToString()));
                w.WriteString("label", entry.Label);
                w.WriteBoolean("fixed", entry.Fixed);
                w.WriteString("motion", Camel(entry.Motion.ToString()));
                w.WriteString("move", Camel(entry.Move.ToString()));
                w.WriteBoolean("skip", entry.Skip);
                Number(w, "pace", entry.Pace);
                if (entry.Requested is int requested)
                    w.WriteNumber("requested", requested);
                if (entry.Note.Length > 0)
                    w.WriteString("note", entry.Note);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartObject("appear");
            foreach (KeyValuePair<int, double> e in plan.Appear.OrderBy(e => e.Key))
                Number(w, e.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Value);
            w.WriteEndObject();
            WriteTracks(w, "partTracks", plan.PartTracks);
            WriteTracks(w, "pieceTracks", plan.PieceTracks);
            w.WriteStartArray("warnings");
            foreach (string warning in plan.Warnings)
                w.WriteStringValue(warning);
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    public static AssemblyPlan ReadPlan(string json)
    {
        using JsonDocument document = Parse(json);
        JsonElement root = Object(document.RootElement, "the file");
        var plan = new AssemblyPlan
        {
            Version = Int(root, "version", AssemblyPlan.CurrentVersion),
            Vehicle = Text(root, "vehicle"),
            PartCount = Int(root, "partCount", 0),
            Duration = Double(root, "duration", 0.0),
        };
        if (plan.Version > AssemblyPlan.CurrentVersion)
            throw new AssemblyFileException($"version {plan.Version} is newer than this reader ({AssemblyPlan.CurrentVersion})");
        if (root.TryGetProperty("options", out JsonElement options) && options.ValueKind == JsonValueKind.Object)
            plan.Options = ReadOptions(options);
        foreach (JsonElement e in Array(root, "pieces"))
        {
            plan.Pieces.Add(new AssemblyPiece
            {
                Id = Int(e, "id", plan.Pieces.Count),
                Kind = Enum<PieceKind>(e, "kind", PieceKind.Other),
                Parts = IntList(e, "parts"),
                Spot = RigidValue(e, "spot"),
                Neighbor = Int(e, "neighbor", -1),
                Label = Text(e, "label"),
            });
        }

        foreach (JsonElement e in Array(root, "steps"))
        {
            plan.Steps.Add(new AssemblyStep
            {
                Id = Int(e, "id", plan.Steps.Count),
                Kind = Enum<StepKind>(e, "kind", StepKind.Part),
                Parts = IntList(e, "parts"),
                Pieces = IntList(e, "pieces"),
                Start = Double(e, "start", 0.0),
                End = Double(e, "end", 0.0),
                After = IntList(e, "after"),
                Label = Text(e, "label"),
                Crane = e.TryGetProperty("crane", out JsonElement crane) && crane.ValueKind == JsonValueKind.True,
            });
        }

        if (root.TryGetProperty("order", out JsonElement order) && order.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement e in order.EnumerateArray())
            {
                plan.Order.Add(new AssemblyOrderEntry
                {
                    Key = Text(e, "key"),
                    Keys = e.TryGetProperty("keys", out JsonElement keys) && keys.ValueKind == JsonValueKind.Array
                        ? keys.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString() ?? "").ToList()
                        : [],
                    Pieces = IntList(e, "pieces"),
                    Kind = Enum<PieceKind>(e, "kind", PieceKind.Other),
                    Label = Text(e, "label"),
                    Fixed = e.TryGetProperty("fixed", out JsonElement isFixed) && isFixed.ValueKind == JsonValueKind.True,
                    Motion = Enum<PieceMotion>(e, "motion", PieceMotion.Auto),
                    Move = Enum<PieceMove>(e, "move", PieceMove.InPlace),
                    Skip = e.TryGetProperty("skip", out JsonElement skip) && skip.ValueKind == JsonValueKind.True,
                    Pace = Double(e, "pace", 1.0),
                    Requested = e.TryGetProperty("requested", out JsonElement requested) && requested.ValueKind == JsonValueKind.Number ? requested.GetInt32() : null,
                    Note = e.TryGetProperty("note", out JsonElement note) && note.ValueKind == JsonValueKind.String ? note.GetString() ?? "" : "",
                });
            }
        }

        if (root.TryGetProperty("appear", out JsonElement appear) && appear.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in appear.EnumerateObject())
            {
                if (int.TryParse(p.Name, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int key) && p.Value.ValueKind == JsonValueKind.Number)
                    plan.Appear[key] = p.Value.GetDouble();
            }
        }

        plan.PartTracks = ReadTracks(root, "partTracks");
        plan.PieceTracks = ReadTracks(root, "pieceTracks");
        foreach (JsonElement e in Array(root, "warnings"))
        {
            if (e.ValueKind == JsonValueKind.String)
                plan.Warnings.Add(e.GetString() ?? "");
        }

        return plan;
    }

    private static void WriteOptions(Utf8JsonWriter w, AssemblyOptions o)
    {
        w.WriteStartObject("options");
        foreach (System.Reflection.PropertyInfo property in typeof(AssemblyOptions).GetProperties())
        {
            string name = Camel(property.Name);
            object? value = property.GetValue(o);
            switch (value)
            {
                case double d:
                    Number(w, name, d);
                    break;
                case bool b:
                    w.WriteBoolean(name, b);
                    break;
                case ErectMode mode:
                    w.WriteString(name, Camel(mode.ToString()));
                    break;
                case List<AssemblyPieceSetting> pieces when pieces.Count > 0:
                    w.WriteStartArray(name);
                    foreach (AssemblyPieceSetting p in pieces)
                    {
                        w.WriteStartObject();
                        w.WriteString("key", p.Key);
                        if (p.Order is int order)
                            w.WriteNumber("order", order);
                        w.WriteString("motion", Camel(p.Motion.ToString()));
                        w.WriteBoolean("skip", p.Skip);
                        Number(w, "pace", p.Pace);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    break;
                case V3 v:
                    Vector(w, name, v);
                    break;
                case null:
                    w.WriteNull(name);
                    break;
            }
        }

        w.WriteEndObject();
    }

    private static AssemblyOptions ReadOptions(JsonElement e)
    {
        var o = new AssemblyOptions();
        foreach (System.Reflection.PropertyInfo property in typeof(AssemblyOptions).GetProperties())
        {
            if (!property.CanWrite || !e.TryGetProperty(Camel(property.Name), out JsonElement value))
                continue;
            Type type = property.PropertyType;
            if (type == typeof(double) && value.ValueKind == JsonValueKind.Number)
                property.SetValue(o, value.GetDouble());
            else if (type == typeof(double?))
                property.SetValue(o, value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null);
            else if (type == typeof(bool) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                property.SetValue(o, value.GetBoolean());
            else if (type == typeof(ErectMode) && value.ValueKind == JsonValueKind.String && System.Enum.TryParse(value.GetString(), true, out ErectMode mode))
                property.SetValue(o, mode);
            else if (type == typeof(V3?))
                property.SetValue(o, value.ValueKind == JsonValueKind.Array ? Vector(e, Camel(property.Name), V3.Zero) : null);
            else if (type == typeof(List<AssemblyPieceSetting>) && value.ValueKind == JsonValueKind.Array)
            {
                o.Pieces = value.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object).Select(p => new AssemblyPieceSetting
                {
                    Key = Text(p, "key"),
                    Order = p.TryGetProperty("order", out JsonElement order) && order.ValueKind == JsonValueKind.Number ? order.GetInt32() : null,
                    Motion = Enum<PieceMotion>(p, "motion", PieceMotion.Auto),
                    Skip = p.TryGetProperty("skip", out JsonElement skip) && skip.ValueKind == JsonValueKind.True,
                    Pace = Double(p, "pace", 1.0),
                }).ToList();
            }
        }

        return o;
    }

    private static void WriteTracks(Utf8JsonWriter w, string name, Dictionary<int, List<AssemblySegment>> tracks)
    {
        w.WriteStartObject(name);
        foreach (KeyValuePair<int, List<AssemblySegment>> track in tracks.OrderBy(e => e.Key))
        {
            w.WriteStartArray(track.Key.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (AssemblySegment s in track.Value)
            {
                w.WriteStartObject();
                Number(w, "t0", s.T0);
                Number(w, "t1", s.T1);
                RigidValue(w, "from", s.From);
                RigidValue(w, "to", s.To);
                w.WriteString("ease", Camel(s.Ease.ToString()));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static Dictionary<int, List<AssemblySegment>> ReadTracks(JsonElement root, string name)
    {
        var tracks = new Dictionary<int, List<AssemblySegment>>();
        if (!root.TryGetProperty(name, out JsonElement e) || e.ValueKind != JsonValueKind.Object)
            return tracks;
        foreach (JsonProperty p in e.EnumerateObject())
        {
            if (!int.TryParse(p.Name, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int key) || p.Value.ValueKind != JsonValueKind.Array)
                continue;
            var track = new List<AssemblySegment>();
            foreach (JsonElement s in p.Value.EnumerateArray())
            {
                track.Add(new AssemblySegment(
                    Double(s, "t0", 0.0), Double(s, "t1", 0.0), RigidValue(s, "from"), RigidValue(s, "to"),
                    Enum<AssemblyEase>(s, "ease", AssemblyEase.Linear)));
            }

            tracks[key] = track;
        }

        return tracks;
    }

    /// <summary>
    /// The offset of every part at every frame from 0 to the end of a plan, for a player in another language to
    /// compare its own evaluation with: per part key one row [time, visible, qx, qy, qz, qw, tx, ty, tz] per
    /// frame, with x_now = q * x_final + t.
    /// </summary>
    public static string WriteSamples(AssemblyPlan plan, double fps)
    {
        if (!(fps > 0.0) || !double.IsFinite(fps))
            throw new ArgumentOutOfRangeException(nameof(fps), "the frame rate must be above 0");
        var times = new List<double>();
        for (int i = 0; i / fps <= plan.Duration + 1e-9; i++)
            times.Add(i / fps);
        if (times.Count == 0 || plan.Duration - times[^1] > 1e-9)
            times.Add(plan.Duration);
        var text = new StringBuilder();
        text.Append("{\"version\": 1, \"vehicle\": ").Append(JsonSerializer.Serialize(plan.Vehicle))
            .Append(", \"fps\": ").Append(Format(fps)).Append(", \"duration\": ").Append(Format(plan.Duration))
            .Append(", \"columns\": [\"time\", \"visible\", \"qx\", \"qy\", \"qz\", \"qw\", \"tx\", \"ty\", \"tz\"],\n\"parts\": {");
        for (int key = 0; key < plan.PartCount; key++)
        {
            text.Append(key == 0 ? "\n" : ",\n").Append('"').Append(key.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\": [");
            for (int i = 0; i < times.Count; i++)
            {
                PartPose pose = plan.Evaluate(key, times[i]);
                text.Append(i == 0 ? "[" : ", [").Append(Format(times[i])).Append(", ").Append(pose.Visible ? '1' : '0');
                foreach (double v in new[] { pose.Q.X, pose.Q.Y, pose.Q.Z, pose.Q.W, pose.T.X, pose.T.Y, pose.T.Z })
                    text.Append(", ").Append(Format(v));
                text.Append(']');
            }

            text.Append(']');
        }

        text.Append("\n}}\n");
        return text.ToString();
    }

    private static string Format(double value) =>
        double.IsFinite(value) ? Round(value).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) : "0";

    #endregion

    #region Helpers

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            body(writer);
        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new AssemblyFileException("the file is not valid JSON: " + ex.Message);
        }
    }

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static double Round(double value)
    {
        double rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);
        return rounded == 0.0 ? 0.0 : rounded;
    }

    private static void Number(Utf8JsonWriter w, string name, double value)
    {
        if (!double.IsFinite(value))
            throw new AssemblyFileException($"{name} is not a finite number");
        w.WriteNumber(name, Round(value));
    }

    private static void NumberValue(Utf8JsonWriter w, double value) => w.WriteNumberValue(double.IsFinite(value) ? Round(value) : 0.0);

    private static void Vector(Utf8JsonWriter w, string name, V3 v)
    {
        w.WriteStartArray(name);
        NumberValue(w, v.X);
        NumberValue(w, v.Y);
        NumberValue(w, v.Z);
        w.WriteEndArray();
    }

    private static void Quaternion(Utf8JsonWriter w, string name, Q4 q)
    {
        w.WriteStartArray(name);
        NumberValue(w, q.X);
        NumberValue(w, q.Y);
        NumberValue(w, q.Z);
        NumberValue(w, q.W);
        w.WriteEndArray();
    }

    private static void RigidValue(Utf8JsonWriter w, string name, Rigid r)
    {
        w.WriteStartObject(name);
        Quaternion(w, "q", r.Q);
        Vector(w, "t", r.T);
        Vector(w, "pivot", r.Pivot);
        w.WriteEndObject();
    }

    private static void Ints(Utf8JsonWriter w, string name, IEnumerable<int> values)
    {
        w.WriteStartArray(name);
        foreach (int v in values)
            w.WriteNumberValue(v);
        w.WriteEndArray();
    }

    private static JsonElement Object(JsonElement e, string what) =>
        e.ValueKind == JsonValueKind.Object ? e : throw new AssemblyFileException(what + " is not a JSON object");

    private static JsonElement.ArrayEnumerator Array(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement value))
            return default;
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw new AssemblyFileException(name + " is not a list");
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name, int fallback)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
            return fallback;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : throw new AssemblyFileException(name + " is not a whole number");
    }

    private static double Double(JsonElement e, string name, double fallback)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
            return fallback;
        return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : throw new AssemblyFileException(name + " is not a number");
    }

    private static List<int> IntList(JsonElement e, string name)
    {
        var list = new List<int>();
        foreach (JsonElement v in Array(e, name))
            list.Add(v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : throw new AssemblyFileException(name + " holds a value that is not a whole number"));
        return list;
    }

    private static double[] Numbers(JsonElement e, string name, int count)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
            return [];
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != count || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number))
            throw new AssemblyFileException($"{name} is not a list of {count} numbers");
        return v.EnumerateArray().Select(x => x.GetDouble()).ToArray();
    }

    private static V3 Vector(JsonElement e, string name, V3 fallback)
    {
        double[] n = Numbers(e, name, 3);
        return n.Length == 3 ? new V3(n[0], n[1], n[2]) : fallback;
    }

    private static Q4 Quaternion(JsonElement e, string name)
    {
        double[] n = Numbers(e, name, 4);
        // The written numbers have 6 decimals, so the read rotation is made a unit quaternion again.
        return n.Length == 4 ? new Q4(n[0], n[1], n[2], n[3]).Normalized() : Q4.Identity;
    }

    private static Rigid RigidValue(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement r) || r.ValueKind != JsonValueKind.Object)
            return Rigid.Identity;
        return new Rigid(Quaternion(r, "q"), Vector(r, "t", V3.Zero), Vector(r, "pivot", V3.Zero));
    }

    private static T Enum<T>(JsonElement e, string name, T fallback) where T : struct, Enum
    {
        if (!e.TryGetProperty(name, out JsonElement v))
            return fallback;
        if (v.ValueKind == JsonValueKind.String && System.Enum.TryParse(v.GetString(), true, out T value) && System.Enum.IsDefined(value))
            return value;
        throw new AssemblyFileException($"{name} has the unknown value {v.GetRawText()}");
    }

    #endregion
}
