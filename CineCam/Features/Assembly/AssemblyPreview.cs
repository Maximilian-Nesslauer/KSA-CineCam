using Brutal.Logging;
using CineCam.Director.Assembly;
using CineCam.Features.Replay;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>
/// The plan of the vehicle of the take for the order list of the editor: the recorded vehicle of a replay, or else
/// the controlled vehicle. The input is built again only when the vehicle changes and the plan only when a setting
/// of the take changes, because the planner checks every move against every part.
/// </summary>
internal static class AssemblyPreview
{
    // A weak reference, so a vehicle that a save load disposed is not kept alive by the editor.
    private static WeakReference<object>? _source;
    private static int _partCount = -1;
    private static AssemblyInput? _input;
    private static string _inputProblem = "";
    private static string _planKey = "";
    private static AssemblyPlan? _plan;
    private static string _planProblem = "";
    private static List<string> _automatic = [];

    /// <summary>The name of the vehicle that the list shows, or an empty text.</summary>
    public static string Vehicle => _input?.Vehicle ?? "";

    /// <summary>The keys of the lines of the plan without piece settings, in their order.</summary>
    public static IReadOnlyList<string> Automatic => _automatic;

    /// <summary>The plan with the settings of the take, or null with the reason in <paramref name="problem"/>.</summary>
    public static AssemblyPlan? Plan(TakeAssembly settings, out string problem)
    {
        RefreshInput();
        if (_input == null)
        {
            problem = _inputProblem;
            return null;
        }

        string key = settings.PlanKey();
        if (key != _planKey)
        {
            _planKey = key;
            _plan = null;
            try
            {
                AssemblyOptions options = settings.Options();
                _plan = AssemblyPlanner.Plan(_input, options);
                if (options.Pieces.Count > 0)
                {
                    options.Pieces = [];
                    _automatic = AssemblyPlanner.Plan(_input, options).Order.Select(e => e.Key).ToList();
                }
                else
                {
                    _automatic = _plan.Order.Select(e => e.Key).ToList();
                }

                _planProblem = "";
            }
            catch (Exception ex)
            {
                // The list is only a help of the editor, so a planner error shows as its text and the take keeps its settings.
                DefaultCategory.Log.Warning($"[CineCam] The order list of the assembly could not plan {_input.Vehicle}: {ex.Message}");
                _plan = null;
                _planProblem = ex.Message;
            }
        }

        problem = _planProblem;
        return _plan;
    }

    public static void Clear()
    {
        _source = null;
        _partCount = -1;
        _input = null;
        _inputProblem = "";
        _planKey = "";
        _plan = null;
        _planProblem = "";
        _automatic = [];
    }

    private static void RefreshInput()
    {
        if (ReplaySession.Scene is { } scene)
        {
            (string Definition, string Name)? source = scene.AssemblySource();
            if (source is not { } recorded)
            {
                Set(null, -1, null, "the replay has no recorded vehicle at the start of the assembly");
                return;
            }

            if (IsSource(recorded.Definition))
                return;
            var warnings = new List<string>();
            PartTree tree;
            try
            {
                tree = ReplayParts.Decode(recorded.Definition, out _);
            }
            catch (Exception ex)
            {
                // The list is only a help of the editor, so no error of the game code that reads a recording may close it.
                DefaultCategory.Log.Warning($"[CineCam] The order list of the assembly could not decode the recorded vehicle: {ex.Message}");
                Set(recorded.Definition, -1, null, ex.Message);
                return;
            }

            try
            {
                // The copy of a replay places its interiors before the split, so the preview reads them the same way.
                tree.EnsureDerived(DerivedData.AttachedInternals);
                Set(recorded.Definition, -1, AssemblyInputBuilder.Build(tree, recorded.Name, "recording", warnings), "");
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[CineCam] The order list of the assembly could not read the recorded vehicle: {ex}");
                Set(recorded.Definition, -1, null, ex.Message);
            }
            finally
            {
                tree.Dispose();
            }

            return;
        }

        if (Program.ControlledVehicle is not { IsDisposed: false } vehicle)
        {
            Set(null, -1, null, "there is no vehicle");
            return;
        }

        if (IsSource(vehicle) && _partCount == vehicle.Parts.Count)
            return;
        try
        {
            Set(vehicle, vehicle.Parts.Count, AssemblyInputBuilder.Build(vehicle.Parts, vehicle.Id, "game", new List<string>()), "");
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[CineCam] The order list of the assembly could not read {vehicle.Id}: {ex}");
            Set(vehicle, vehicle.Parts.Count, null, ex.Message);
        }
    }

    private static bool IsSource(object? source) =>
        source == null ? _source == null : _source != null && _source.TryGetTarget(out object? held) && ReferenceEquals(held, source);

    private static void Set(object? source, int partCount, AssemblyInput? input, string problem)
    {
        if (IsSource(source) && partCount == _partCount && input == null && _input == null && problem == _inputProblem)
            return;
        _source = source == null ? null : new WeakReference<object>(source);
        _partCount = partCount;
        _input = input;
        _inputProblem = problem;
        _planKey = "";
        _plan = null;
        _planProblem = "";
    }
}
