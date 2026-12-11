namespace CineCam.Director.Assembly;

/// <summary>
/// The edits of the order list of an assembly in the editor. Each edit writes a piece setting of the take and leaves
/// out the settings that change nothing, so a take without edits keeps the automatic plan.
/// </summary>
public static class AssemblyOrderEdit
{
    /// <summary>The setting of a line, by the key of any of its pieces.</summary>
    public static AssemblyPieceSetting? Find(TakeAssembly assembly, AssemblyOrderEntry entry) =>
        assembly.Pieces.FirstOrDefault(p => entry.Keys.Contains(p.Key, StringComparer.Ordinal));

    public static bool HasSettings(TakeAssembly assembly) => assembly.Pieces.Any(p => !p.IsDefault);

    /// <summary>True when the line at an index can swap with the line next to it. Ground gear and the base piece keep their places.</summary>
    public static bool CanMove(AssemblyPlan plan, int index, int delta)
    {
        int other = index + delta;
        return index >= 0 && index < plan.Order.Count && other >= 0 && other < plan.Order.Count
            && !plan.Order[index].Fixed && !plan.Order[other].Fixed;
    }

    /// <summary>
    /// Swaps a line with the line next to it. The two lines and every line that has a place of its own then keep
    /// the place that the list shows, so the planner gives the same list back unless a rule moves a line again.
    /// When the list is then the automatic order, given as the keys of its lines, no line keeps a place of its own.
    /// </summary>
    public static bool Move(TakeAssembly assembly, AssemblyPlan plan, int index, int delta, IReadOnlyList<string>? automatic = null)
    {
        if (!CanMove(plan, index, delta))
            return false;
        List<AssemblyOrderEntry> order = plan.Order.ToList();
        (order[index], order[index + delta]) = (order[index + delta], order[index]);
        if (automatic != null && order.Select(e => e.Key).SequenceEqual(automatic, StringComparer.Ordinal))
        {
            foreach (AssemblyPieceSetting setting in assembly.Pieces)
                setting.Order = null;
            Tidy(assembly);
            return true;
        }

        var placed = new List<(AssemblyOrderEntry Entry, int Index)>();
        for (int i = 0; i < order.Count; i++)
        {
            AssemblyOrderEntry entry = order[i];
            if (!entry.Fixed && (i == index || i == index + delta || Find(assembly, entry)?.Order != null))
                placed.Add((entry, i));
        }

        foreach ((AssemblyOrderEntry entry, int i) in placed)
            Get(assembly, entry).Order = i;
        Tidy(assembly);
        return true;
    }

    public static void SetMotion(TakeAssembly assembly, AssemblyOrderEntry entry, PieceMotion motion)
    {
        Get(assembly, entry).Motion = motion;
        Tidy(assembly);
    }

    public static void SetSkip(TakeAssembly assembly, AssemblyOrderEntry entry, bool skip)
    {
        Get(assembly, entry).Skip = skip;
        Tidy(assembly);
    }

    public static void SetPace(TakeAssembly assembly, AssemblyOrderEntry entry, double pace)
    {
        Get(assembly, entry).Pace = double.IsFinite(pace)
            ? Math.Clamp(Math.Round(pace, 2), AssemblyPieceSetting.MinPace, AssemblyPieceSetting.MaxPace)
            : 1.0;
        Tidy(assembly);
    }

    /// <summary>Drops every piece setting, also those of pieces that the vehicle no longer has, so the automatic plan applies.</summary>
    public static void Reset(TakeAssembly assembly) => assembly.Pieces.Clear();

    private static AssemblyPieceSetting Get(TakeAssembly assembly, AssemblyOrderEntry entry)
    {
        if (Find(assembly, entry) is { } found)
            return found;
        var setting = new AssemblyPieceSetting { Key = entry.Key };
        assembly.Pieces.Add(setting);
        return setting;
    }

    private static void Tidy(TakeAssembly assembly) => assembly.Pieces.RemoveAll(p => p.IsDefault);
}
