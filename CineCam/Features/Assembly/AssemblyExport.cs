using System.Text;
using System.Text.Json;
using Brutal.Logging;
using Brutal.Numerics;
using CineCam.Core;
using CineCam.Director;
using CineCam.Director.Assembly;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>
/// Writes the assembly files of a vehicle for other tools: input.json (the game-free model of the vehicle),
/// plan.json (the order and motion) and parts.json (the models that each full part draws).
/// </summary>
internal static class AssemblyExport
{
    public const string Usage = "cinecam_assembly export [vehicle id]: writes the assembly files of the controlled vehicle or of the named vehicle";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true };

    /// <summary>The console command. The text after the command name is "export" and an optional vehicle id with spaces.</summary>
    public static void Command(string text)
    {
        string trimmed = text.Trim();
        string verb = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (!verb.Equals("export", StringComparison.OrdinalIgnoreCase))
        {
            DefaultCategory.Log.Warning("[CineCam] Usage: " + Usage);
            return;
        }

        string name = trimmed.Length > verb.Length ? trimmed[verb.Length..].Trim() : "";
        Vehicle? vehicle = Find(name);
        if (vehicle == null)
        {
            DefaultCategory.Log.Warning(name.Length == 0
                ? "[CineCam] The assembly export needs a controlled vehicle or the id of a vehicle."
                : $"[CineCam] No vehicle has the id \"{name}\".");
            return;
        }

        try
        {
            string folder = Write(vehicle, out AssemblyPlan plan, out List<string> warnings);
            foreach (string warning in warnings)
                DefaultCategory.Log.Warning($"[CineCam] Assembly of {vehicle.Id}: {warning}");
            DefaultCategory.Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[CineCam] Wrote the assembly files of {vehicle.Id} ({plan.PartCount} parts, {plan.Pieces.Count} pieces, {plan.Duration:F1} s) to {folder}."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            DefaultCategory.Log.Error($"[CineCam] The assembly files of {vehicle.Id} could not be written: {ex.Message}");
        }
        catch (Exception ex)
        {
            // A console command must not throw into the terminal of the game, so an error of the game code that reads
            // the vehicle ends only the export.
            DefaultCategory.Log.Error($"[CineCam] The assembly of {vehicle.Id} could not be exported: {ex}");
        }
    }

    public static Vehicle? Find(string id)
    {
        if (id.Length == 0)
            return Program.ControlledVehicle is { IsDisposed: false } controlled ? controlled : null;
        if (Universe.CurrentSystem is not { } system)
            return null;
        foreach (Vehicle vehicle in system.All.OfType<Vehicle>())
        {
            if (!vehicle.IsDisposed && string.Equals(vehicle.Id, id, StringComparison.OrdinalIgnoreCase))
                return vehicle;
        }

        return null;
    }

    public static string FolderOf(string vehicleId) => Path.Combine(CineCamPaths.AssemblyFolder, TakeFolders.SafeName(vehicleId));

    /// <summary>Writes the three files from the live part tree of a vehicle and returns their folder.</summary>
    public static string Write(Vehicle vehicle, out AssemblyPlan plan, out List<string> warnings)
    {
        warnings = new List<string>();
        List<Part> order = AssemblyInputBuilder.Order(vehicle.Parts);
        AssemblyInput input = AssemblyInputBuilder.Build(order, vehicle.Id, "game", warnings);
        plan = AssemblyPlanner.Plan(input, new AssemblyOptions());
        warnings.AddRange(plan.Warnings);
        string folder = FolderOf(vehicle.Id);
        Directory.CreateDirectory(folder);
        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(folder, "input.json"), AssemblyJson.WriteInput(input), utf8);
        File.WriteAllText(Path.Combine(folder, "plan.json"), AssemblyJson.WritePlan(plan), utf8);
        File.WriteAllText(Path.Combine(folder, "parts.json"), PartsJson(vehicle.Id, order), utf8);
        return folder;
    }

    /// <summary>
    /// Per full part in key order: its final pose in the vehicle assembly frame and each model that it draws, with
    /// the mesh and material ids of the part XML and the matrix from the model to the full part. The matrices are
    /// row-major for row vectors, as Brutal.Numerics double4x4, so the translation is the last row.
    /// </summary>
    public static string PartsJson(string vehicleId, List<Part> order)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("version", 1);
            w.WriteString("vehicle", vehicleId);
            w.WriteString("frame", "vehicleAsmb");
            w.WriteStartArray("parts");
            for (int key = 0; key < order.Count; key++)
            {
                Part part = order[key];
                w.WriteStartObject();
                w.WriteNumber("key", key);
                w.WriteString("templateId", part.Template?.Id ?? part.Id);
                w.WriteString("name", part.DisplayName);
                Vector(w, "position", part.PositionVehicleAsmb);
                doubleQuat q = part.Asmb2VehicleAsmb;
                w.WriteStartArray("rotation");
                foreach (double v in new[] { q.X, q.Y, q.Z, q.W })
                    w.WriteNumberValue(Round(v));
                w.WriteEndArray();
                Vector(w, "scale", part.Scale);
                w.WriteStartArray("models");
                WriteModels(w, part, part);
                foreach (Part sub in part.SubParts)
                    WriteModels(w, part, sub);
                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WriteModels(Utf8JsonWriter w, Part full, Part owner)
    {
        double4x4 matrix = MatrixToFull(full, owner);
        foreach (PartModelModule model in owner.Modules.Get<PartModelModule>())
            Model(w, "model", owner, model.PartModel.Template.Mesh?.Ref, model.PartModel.Template.Material?.Ref, matrix);
        foreach (PartModelGlassModule glass in owner.Modules.Get<PartModelGlassModule>())
            Model(w, "glass", owner, glass.PartModelGlass.Template.Mesh?.Ref, glass.PartModelGlass.Template.Material?.Ref, matrix);
        foreach (PartModelDynamicModule dynamic in owner.Modules.Get<PartModelDynamicModule>())
            Model(w, "dynamic", owner, dynamic.PartModelDynamic.Template.Mesh?.Ref, dynamic.PartModelDynamic.Template.Material?.Ref, matrix);
    }

    // Part.ComputeMatrixAsmb2VehicleAsmb multiplies the matrices of the part parents up to the full part, whose own
    // matrix places it in the vehicle, so the chain without that last matrix is the model relative to the full part.
    private static double4x4 MatrixToFull(Part full, Part owner)
    {
        if (ReferenceEquals(owner, full))
            return double4x4.Identity;
        double4x4 matrix = owner.MatrixAsmb2ParentAsmb;
        for (Part? parent = owner.PartParent; parent != null && !ReferenceEquals(parent, full); parent = parent.PartParent)
            matrix *= parent.MatrixAsmb2ParentAsmb;
        return matrix;
    }

    private static void Model(Utf8JsonWriter w, string kind, Part owner, string? mesh, string? material, in double4x4 matrix)
    {
        w.WriteStartObject();
        w.WriteString("kind", kind);
        w.WriteString("subpart", owner.Template?.Id ?? owner.Id);
        w.WriteString("mesh", mesh ?? "");
        w.WriteString("material", material ?? "");
        w.WriteStartArray("matrix");
        foreach (double v in new[]
                 {
                     matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24,
                     matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44,
                 })
            w.WriteNumberValue(Round(v));
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Vector(Utf8JsonWriter w, string name, double3 v)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(Round(v.X));
        w.WriteNumberValue(Round(v.Y));
        w.WriteNumberValue(Round(v.Z));
        w.WriteEndArray();
    }

    private static double Round(double value)
    {
        double rounded = Math.Round(value, 6);
        return rounded == 0.0 ? 0.0 : rounded;
    }
}
