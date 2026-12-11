using Brutal.ImGuiApi;
using Brutal.Numerics;
using CineCam.Director;
using CineCam.Director.Assembly;
using CineCam.Editing;
using CineCam.Features.Assembly;
using KSA;

namespace CineCam.Features.Ui;

// The assembly block of the Take setup.
internal static class AssemblyPanel
{
    private static readonly string?[] Bays = [null, "+y", "-y", "+z", "-z"];

    public static void Draw(EditSession session)
    {
        if (session.Take is not { } take)
            return;
        bool changed = false;
        Widgets.Section(UiText.MessageText("assembly.section", "Assembly"));
        bool on = take.Assembly != null;
        if (Widgets.Check(UiText.MessageText("assembly.on", "Build the vehicle piece by piece"), ref on,
                UiText.MessageText("assembly.on_tip", "Shows a copy of the vehicle that is built piece by piece, as in an assembly building, while the vehicle stands on the pad. The real vehicle stays where it is and shows again at the end. A replay and a render of the take show it too.")))
        {
            take.Assembly = on ? new TakeAssembly() : null;
            changed = true;
        }

        if (take.Assembly is { } assembly)
        {
            if (assembly.At.Kind == TriggerKind.Event)
            {
                Widgets.Muted(UiText.Format("text.assembly_at_event", $"Starts at the event {assembly.At.Event}. Change it in the shot file."));
            }
            else
            {
                double at = assembly.At.Kind == TriggerKind.Time ? assembly.At.Time : 0.0;
                if (Widgets.Num(UiText.MessageText("assembly.at", "Start (take seconds)"), ref at, 0.1f, 0.0, 3600.0, "%.1f"))
                {
                    assembly.At = Trigger.AtTime(at);
                    changed = true;
                }
            }

            bool fixedLength = assembly.TargetDuration.HasValue;
            if (Widgets.Check(UiText.MessageText("assembly.fixed", "Fixed length"), ref fixedLength,
                    UiText.MessageText("assembly.fixed_tip", "Scales every move so that the assembly lasts this long. Without it the length follows the size of the vehicle.")))
            {
                assembly.TargetDuration = fixedLength ? 40.0 : null;
                changed = true;
            }

            if (assembly.TargetDuration is double length)
            {
                if (Widgets.Num(UiText.MessageText("assembly.length", "Length (s)"), ref length, 0.5f, TakeAssembly.MinTargetDuration, TakeAssembly.MaxTargetDuration, "%.0f"))
                {
                    assembly.TargetDuration = length;
                    changed = true;
                }
            }

            ErectMode erect = assembly.Erect;
            if (Widgets.Enum(UiText.MessageText("assembly.erect", "Raise the first stage"), ref erect, null,
                    UiText.MessageText("assembly.erect_tip", "Auto builds a long first stage lying on the ground and then raises it. On always does it, Off builds it standing.")))
            {
                assembly.Erect = erect;
                changed = true;
            }

            string? bay = assembly.Bay;
            if (Widgets.Choice(UiText.MessageText("assembly.bay", "Bay side"), ref bay, Bays, b => b ?? UiText.MessageText("assembly.bay_auto", "Auto"), null,
                    UiText.MessageText("assembly.bay_tip", "The side of the vehicle, in its own axes, where pieces wait and the first stage lies. Auto takes the side away from the ground gear and the side boosters.")))
            {
                assembly.Bay = bay;
                changed = true;
            }

            bool hide = assembly.HideVehicle;
            if (Widgets.Check(UiText.MessageText("assembly.hide", "Hide the real vehicle"), ref hide,
                    UiText.MessageText("assembly.hide_tip", "Off keeps the real vehicle in the picture while the copy is built around it.")))
            {
                assembly.HideVehicle = hide;
                changed = true;
            }

            bool crane = assembly.Crane;
            if (Widgets.Check(UiText.MessageText("assembly.crane", "Crane cable and hook"), ref crane,
                    UiText.MessageText("assembly.crane_tip", "Draws a cable and a hook that hold a piece while the crane lifts it over or slides it in.")))
            {
                assembly.Crane = crane;
                changed = true;
            }

            AssemblyCameraMode camera = assembly.Camera;
            if (Widgets.Enum(UiText.MessageText("assembly.camera", "Camera"), ref camera, null,
                    UiText.MessageText("assembly.camera_tip", "Shots keeps the shots of the take. Auto turns the camera slowly about the piece that moves and the parts in place while the assembly plays.")))
            {
                assembly.Camera = camera;
                changed = true;
            }

            string fold = AssemblyOrderEdit.HasSettings(assembly)
                ? UiText.Format("text.assembly_order_changed", $"Order of the pieces ({assembly.Pieces.Count} changed)")
                : UiText.MessageText("assembly.order_auto", "Order of the pieces (automatic)");
            if (Widgets.Fold(fold, "##assembly-order"))
                changed |= DrawOrder(assembly);
        }

        if (changed)
            session.Changed();
    }

    #region Order of the pieces

    private const int RowsShown = 8;

    private static readonly PieceMotion[] Motions = [PieceMotion.Auto, PieceMotion.Crane, PieceMotion.InPlace, PieceMotion.Slide];

    private static readonly double[] Paces = [0.5, 0.75, 1.0, 1.5, 2.0, 3.0];

    private static readonly string[] Heads =
        [UiText.MessageText("assembly.order_number", "No."), UiText.MessageText("assembly.order_piece", "Piece"), UiText.MessageText("assembly.order_move", "How")];

    // The selection holds the key of a line, so it stays on the same pieces when the line moves.
    private static string? _selected;

    private static bool DrawOrder(TakeAssembly assembly)
    {
        AssemblyPlan? plan = AssemblyPreview.Plan(assembly, out string problem);
        if (plan == null)
        {
            Widgets.Muted(UiText.MessageText("assembly.order_none", "The list shows the pieces of the vehicle on the pad, or of the recorded vehicle in a replay."));
            if (problem.Length > 0)
                Widgets.Muted(problem);
            return ResetButton(assembly);
        }

        Widgets.Muted(UiText.Format("text.assembly_order_intro", $"The planner builds the pieces of {AssemblyPreview.Vehicle} in this order. Select a piece to move it earlier or later, to change how it comes to its place, or to show it in place from the start. Pieces of a symmetry set and the halves of a fairing move together."));
        DrawList(plan);
        bool changed = false;
        int index = plan.Order.FindIndex(e => _selected != null && e.Keys.Contains(_selected, StringComparer.Ordinal));
        if (index >= 0)
            changed = DrawSelected(assembly, plan, index);

        int unknown = assembly.Pieces.Count(p => !plan.Order.Any(e => e.Keys.Contains(p.Key, StringComparer.Ordinal)));
        if (unknown > 0)
            Widgets.Colored(UiText.Format("text.assembly_order_unknown", $"{unknown} setting(s) name pieces that this vehicle does not have, so they have no effect. Reset removes them."), Widgets.WarnColor);
        return ResetButton(assembly) || changed;
    }

    private static void DrawList(AssemblyPlan plan)
    {
        float size = ImGui.GetFontSize();
        float width = ConsoleStyle.ContentAvailWidth();
        float[] columns = [ConsoleWidgets.RowLabelInsetPx, size * 2.4f, Math.Max(size * 11f, width - size * 8.5f)];
        Widgets.ListHeader(Heads, columns);
        float rowH = ConsoleStyle.FrameHeightPx + ImGui.GetStyle().ItemSpacing.Y;
        float height = rowH * Math.Min(plan.Order.Count, RowsShown);
        ImGui.BeginChild("##cinecam-assembly-order".AsSpan(), new float2?(new float2(0f, height)), ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground);
        try
        {
            for (int i = 0; i < plan.Order.Count; i++)
            {
                AssemblyOrderEntry entry = plan.Order[i];
                string[] cells = [UiText.Format("", $"{i + 1}"), entry.Label, MoveText(entry)];
                bool selected = _selected != null && entry.Keys.Contains(_selected, StringComparer.Ordinal);
                if (Widgets.ListRow(UiText.Concat("##assembly-piece-", i), cells, columns, selected, false, entry.Fixed || entry.Skip ? 1 : -1))
                    _selected = selected ? null : entry.Key;
                if (ImGui.IsItemHovered())
                    Widgets.Tip(RowTip(entry));
            }
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private static bool DrawSelected(TakeAssembly assembly, AssemblyPlan plan, int index)
    {
        AssemblyOrderEntry entry = plan.Order[index];
        bool changed = false;
        Widgets.Label(UiText.Format("text.assembly_order_selected", $"{index + 1}. {entry.Label}"), ConsoleStyle.TextLabel);
        if (entry.Note.Length > 0)
        {
            Widgets.Colored(UiText.MessageText("assembly.order_waits", "This piece comes later than asked, because it can only come after the piece that it joins, and a fairing only after the payload that it closes around."), Widgets.WarnColor);
            Widgets.Muted(entry.Note);
        }

        if (entry.Fixed)
        {
            Widgets.Muted(UiText.MessageText("assembly.order_fixed", "The ground gear and the first stage are built first and in place. Raise the first stage above decides if the first stage is built lying and then raised."));
        }
        else
        {
            if (Widgets.Button(UiText.MessageText("assembly.order_earlier", "EARLIER"), AssemblyOrderEdit.CanMove(plan, index, -1),
                    UiText.MessageText("assembly.order_earlier_tip", "Builds this piece before the piece above it. A piece never comes before every piece that it joins.")))
                changed |= AssemblyOrderEdit.Move(assembly, plan, index, -1, AssemblyPreview.Automatic);
            Widgets.SameLine();
            if (Widgets.Button(UiText.MessageText("assembly.order_later", "LATER"), AssemblyOrderEdit.CanMove(plan, index, 1),
                    UiText.MessageText("assembly.order_later_tip", "Builds this piece after the piece below it.")))
                changed |= AssemblyOrderEdit.Move(assembly, plan, index, 1, AssemblyPreview.Automatic);

            PieceMotion motion = entry.Motion;
            if (Widgets.Choice(UiText.MessageText("assembly.order_motion", "Motion"), ref motion, Motions, m => UiText.EnumValue(m), MotionTip,
                    UiText.MessageText("assembly.order_motion_tip", "How the piece comes to its place. Auto chooses by the kind of the piece: a crane for a stage or a payload, a slide for a side booster, a radial close for fairing halves.")))
            {
                AssemblyOrderEdit.SetMotion(assembly, entry, motion);
                changed = true;
            }

            // A time from the file that is not one of the choices stays in the list, so the list shows what plays.
            double pace = entry.Pace;
            double[] paces = Paces.Contains(pace) ? Paces : Paces.Append(pace).Order().ToArray();
            if (Widgets.Choice(UiText.MessageText("assembly.order_pace", "Time"), ref pace, paces, p => UiText.Format("", $"x{p:0.##}"), null,
                    UiText.MessageText("assembly.order_pace_tip", "Stretches every step of this piece: x2 takes twice as long. A fixed length of the assembly still scales the whole plan.")))
            {
                AssemblyOrderEdit.SetPace(assembly, entry, pace);
                changed = true;
            }
        }

        bool skip = entry.Skip;
        if (Widgets.Check(UiText.MessageText("assembly.order_skip", "In place from the start"), ref skip,
                UiText.MessageText("assembly.order_skip_tip", "Shows this piece at its place for the whole assembly and does not build it. Other pieces can still join it, and nothing appears at the end in one frame.")))
        {
            AssemblyOrderEdit.SetSkip(assembly, entry, skip);
            changed = true;
        }

        return changed;
    }

    private static bool ResetButton(TakeAssembly assembly)
    {
        if (!Widgets.Button(UiText.MessageText("assembly.order_reset", "RESET TO AUTOMATIC"), AssemblyOrderEdit.HasSettings(assembly),
                UiText.MessageText("assembly.order_reset_tip", "Removes every change of the order, the motions, the times and the pieces in place from the start, so the planner decides everything again.")))
            return false;
        AssemblyOrderEdit.Reset(assembly);
        return true;
    }

    private static string MoveText(AssemblyOrderEntry entry)
    {
        string text = UiText.EnumValue(entry.Move);
        if (entry.Pace != 1.0)
            text = UiText.Concat(text, UiText.Format("", $" x{entry.Pace:0.##}"));
        return entry.Note.Length > 0 ? UiText.Concat(text, " !") : text;
    }

    private static string RowTip(AssemblyOrderEntry entry)
    {
        string tip = UiText.Format("text.assembly_order_row_tip", $"{UiText.EnumValue(entry.Kind)}, key {entry.Key}");
        return entry.Note.Length > 0 ? UiText.Concat(UiText.Concat(tip, "\n\n"), entry.Note) : tip;
    }

    private static string MotionTip(PieceMotion motion) => motion switch
    {
        PieceMotion.Crane => UiText.MessageText("assembly.motion_crane_tip", "Built in the bay beside the pad, lifted above everything placed and lowered into place."),
        PieceMotion.InPlace => UiText.MessageText("assembly.motion_in_place_tip", "Built part by part where it stands at the end."),
        PieceMotion.Slide => UiText.MessageText("assembly.motion_slide_tip", "Built on the ground beside the piece it joins, raised to its height and slid in from the side."),
        _ => UiText.MessageText("assembly.motion_auto_tip", "The planner chooses by the kind of the piece."),
    };

    #endregion
}
