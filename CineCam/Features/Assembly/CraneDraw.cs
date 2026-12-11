using Brutal.Numerics;
using CineCam.Director;
using CineCam.Director.Assembly;
using KSA;

namespace CineCam.Features.Assembly;

/// <summary>
/// Draws the crane of an assembly as tubes of the game's SplineRenderer, which draws the lines of the parachutes in
/// the scene with depth and light (see ChuteLineRender.DrawFallback), so parts in front of the cable hide it.
/// </summary>
internal static class CraneDraw
{
    private const int RadialSegments = 6;

    // The colour of the cable and of the hook block and the beam. The fourth value is 0, as for the parachute lines.
    private static readonly float4 SteelColor = new(0.08f, 0.08f, 0.09f, 0f);
    private static readonly float4 PaintColor = new(0.75f, 0.45f, 0.04f, 0f);
    private static readonly float2 UvScale = new(1f, 1f);

    private static TextureReference? _texture;

    /// <summary>Adds the cable, the hook block and the beam of the rig for the frame of a viewport.</summary>
    public static void Draw(CraneRig rig, in double4x4 asmb2Ego, IViewport viewport, int frameIndex)
    {
        _texture ??= ModLibrary.Get<TextureReference>("DefaultPbrMap");
        var perDraw = new SplineRenderer.PerDrawData
        {
            AlbedoTextureIndex = _texture.BindlessHandle,
            NormalTextureIndex = _texture.BindlessHandle,
            PbrTextureIndex = _texture.BindlessHandle,
        };
        V3 across = V3.UnitY * (rig.BeamWidth * 0.5);
        Tube(rig.Top, rig.HookTop, (float)rig.CableRadius, SteelColor, in asmb2Ego, in perDraw, viewport, frameIndex);
        Tube(rig.Hook + V3.UnitX * (rig.HookSize * 0.25), rig.HookTop, (float)(rig.HookSize * 0.5), PaintColor, in asmb2Ego, in perDraw, viewport, frameIndex);
        V3 beam = rig.Hook + V3.UnitX * (rig.HookSize * 0.25);
        Tube(beam - across, beam + across, (float)(rig.HookSize * 0.22), PaintColor, in asmb2Ego, in perDraw, viewport, frameIndex);
    }

    // A straight tube between two points of the vehicle assembly frame.
    private static void Tube(V3 from, V3 to, float radius, in float4 color, in double4x4 asmb2Ego, in SplineRenderer.PerDrawData perDraw, IViewport viewport, int frameIndex)
    {
        if ((to - from).Length < 1e-3)
            return;
        Span<float3> ends = stackalloc float3[2];
        ends[0] = float3.Pack(AssemblyInputBuilder.ToDouble3(from).Transform(asmb2Ego));
        ends[1] = float3.Pack(AssemblyInputBuilder.ToDouble3(to).Transform(asmb2Ego));
        Span<SplineRenderer.TRSComponents> samples = stackalloc SplineRenderer.TRSComponents[2];
        SplineCurve.BuildSamples(ends, samples);
        SplineRenderer.AddTube(samples, in color, in UvScale, radius, RadialSegments, in perDraw, viewport, frameIndex);
    }
}
