using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CineCam.Director;

/// <summary>
/// The demo scenario of the in-game self test: one take that builds the vehicle on the pad with the automatic assembly
/// camera, counts down, starts the engines at T-0 and follows the launch. The code uses no game type.
/// </summary>
public static class AutotestDemoPlan
{
    public const string Scenario = "demo";
    public const string TakeName = "demo";
    public const double Fps = 30.0;

    /// <summary>The take time at which the assembly starts.</summary>
    public const double AssemblyAt = 0.0;

    /// <summary>The length that the assembly plan is scaled to.</summary>
    public const double AssemblyLength = 40.0;

    /// <summary>
    /// The take time at which the count starts. The automatic camera turns about the whole vehicle from the end of the
    /// assembly until the first shot of the count cuts in at this time.
    /// </summary>
    public const double CountdownAt = 43.0;

    public const double CountdownLength = 30.0;

    /// <summary>The take time of T-0.</summary>
    public const double T0 = CountdownAt + CountdownLength;

    /// <summary>The seconds after the lift-off at which the last shot ends.</summary>
    public const double AfterLiftoff = 20.0;

    /// <summary>
    /// The shot file of the demo take. The shots are in the site frame (+X up) and scale with the height of the vehicle,
    /// so a small and a large vehicle are framed alike.
    /// </summary>
    /// <param name="folder">The folder of the offline capture.</param>
    public static string ShotFile(double vehicleHeight, string site, string folder)
    {
        double h = Math.Max(vehicleHeight, 8.0);
        var shots = new[]
        {
            // Under the automatic assembly camera, which moves the camera while the assembly plays and after it.
            $"{{ \"type\": \"orbit\", \"target\": \"site\", \"center\": [0, 0, 0], \"radius\": {N(h * 1.6)}, \"height\": {N(h * 0.4)}, \"startDeg\": 200, \"degPerSec\": 3, \"lookAt\": {Vec(h * 0.5, 0, 0)}, \"duration\": {N(CountdownAt)}, \"fov\": 40 }}",
            // The count: a low wide arc of the vehicle on the pad, then a crane that rises along it.
            $"{{ \"type\": \"orbit\", \"name\": \"count-wide\", \"target\": \"site\", \"center\": [0, 0, 0], \"radius\": {N(h * 2.2)}, \"height\": {N(h * 0.12)}, \"startDeg\": 230, \"degPerSec\": 1.5, \"lookAt\": {Vec(h * 0.5, 0, 0)}, \"duration\": 13, \"fov\": 38, \"at\": {N(CountdownAt)} }}",
            $"{{ \"type\": \"crane\", \"name\": \"count-crane\", \"target\": \"site\", \"from\": {N(h * 0.2)}, \"to\": {N(h * 0.85)}, \"radius\": {N(h * 1.5)}, \"azimuth\": 300, \"duration\": 11, \"fov\": 40, \"ease\": \"inOut\", \"at\": {N(CountdownAt + 13.0)} }}",
            // A ground camera near the pad that looks up through the ignition and the lift-off.
            $"{{ \"type\": \"tripod\", \"name\": \"ground-up\", \"target\": \"site\", \"position\": {Vec(1.0, -h * 0.55, -h * 0.45)}, \"lookAt\": {Vec(h * 0.65, 0, 0)}, \"duration\": 30, \"fov\": 62, \"at\": {N(T0 - 6.0)} }}",
            // A camera far away on the ground that follows the climb, then a chase behind the vehicle.
            $"{{ \"type\": \"track\", \"name\": \"far-track\", \"target\": \"site\", \"position\": {Vec(2.0, -h * 3.2, -h * 2.0)}, \"keepSize\": true, \"duration\": 8, \"fov\": 30, \"at\": {{ \"event\": \"liftoff\", \"delay\": 4 }} }}",
            $"{{ \"type\": \"chase\", \"name\": \"chase\", \"target\": \"vehicle\", \"offset\": {Vec(-h * 0.9, h * 0.3, -h * 0.45)}, \"lookAt\": {Vec(h * 0.3, 0, 0)}, \"smoothing\": 0.8, \"duration\": {N(AfterLiftoff - 12.0)}, \"fov\": 45, \"transition\": {{ \"type\": \"blend\", \"seconds\": 1.5 }}, \"at\": {{ \"event\": \"liftoff\", \"delay\": 12 }} }}",
        };
        var sb = new StringBuilder();
        sb.Append("{\n  \"fps\": ").Append(N(Fps)).Append(",\n  \"site\": ").Append(Quote(site)).Append(",\n  \"hideUi\": true,\n");
        sb.Append("  \"capture\": { \"mode\": \"offline\", \"fps\": ").Append(N(Fps)).Append(", \"folder\": ")
            .Append(Quote(folder.Replace('\\', '/'))).Append(", \"grab\": \"swapchain\" },\n");
        sb.Append("  \"takes\": [\n    {\n      \"name\": ").Append(Quote(TakeName)).Append(",\n      \"default\": true,\n");
        sb.Append("      \"assembly\": { \"at\": ").Append(N(AssemblyAt)).Append(", \"targetDuration\": ").Append(N(AssemblyLength)).Append(", \"camera\": \"auto\" },\n");
        sb.Append("      \"countdown\": { \"length\": ").Append(N(CountdownLength)).Append(", \"at\": ").Append(N(CountdownAt))
            .Append(", \"ignite\": true, \"overlay\": { \"position\": \"bottom\", \"style\": \"webcast\" } },\n");
        sb.Append("      \"camera\": [\n        ").Append(string.Join(",\n        ", shots)).Append("\n      ]\n    }\n  ]\n}\n");
        return sb.ToString();
    }

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Vec(double x, double y, double z) => $"[{N(x)}, {N(y)}, {N(z)}]";

    private static string Quote(string text) => JsonSerializer.Serialize(text);
}
