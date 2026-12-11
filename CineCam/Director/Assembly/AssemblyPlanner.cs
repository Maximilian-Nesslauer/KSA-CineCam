using System.Globalization;

namespace CineCam.Director.Assembly;

/// <summary>
/// Plans how a vehicle is built piece by piece, as in a vehicle assembly building. The tree is cut at every
/// enabled decoupler into sub-assemblies (pieces); each piece is built from its lowest part along its
/// connections, and the pieces are then stacked: ground gear first, the lowest stage as the base, side
/// pieces slid in, upper pieces lifted by a crane, payload, and the shell around the payload last.
/// </summary>
/// <remarks>
/// The liaison graph of the parts is the part tree (De Fazio and Whitney 1987, IEEE J. Robotics and
/// Automation 3(6)); a plan is one path through the AND/OR graph of its sub-assemblies (Homem de Mello and
/// Sanderson 1990, IEEE Trans. Robotics and Automation 6(2)). Small parts move with their larger neighbor
/// and offsets are in units of the box diagonal, after Li, Agrawala, Curless and Salesin 2008, "Automated
/// generation of interactive 3D exploded view diagrams", ACM TOG 27(3). Copies of a symmetry group are added
/// together, after Agrawala et al. 2003, "Designing effective step-by-step assembly instructions", ACM TOG 22(3).
/// </remarks>
public static class AssemblyPlanner
{
    public static AssemblyPlan Plan(AssemblyInput input, AssemblyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        List<string> problems = input.Validate();
        if (problems.Count > 0)
            throw new ArgumentException("the assembly input is not a part tree: " + string.Join("; ", problems), nameof(input));
        return new Run(input, (options ?? new AssemblyOptions()).Clone()).Plan();
    }

    private sealed class Piece
    {
        public int Id;
        public List<int> Parts = [];
        public Box3 Box;
        public PieceKind Kind = PieceKind.Other;
        public readonly List<Link> Links = [];
        public int Neighbor = -1;
        public bool Placed;
        public double LargestVolume;

        public V3 Axis => Box.Centre;

        public int LowestKey => Parts[0];
    }

    /// <summary>A cut edge seen from one piece: the part on this side, the other piece and the part there.</summary>
    private readonly record struct Link(int Here, int OtherPiece, int There, int Sequence);

    private sealed class ShellGroup
    {
        public List<int> Members = [];
        public int Neighbor;
        public List<int> Enclosed = [];
        public Box3 Box;
    }

    private sealed class Run
    {
        private readonly AssemblyInput _input;
        private readonly AssemblyOptions _o;
        private readonly List<AssemblyPart> _parts;
        private readonly int _n;
        private readonly Box3[] _box;
        private readonly List<int>[] _children;
        private readonly HashSet<long> _cut = [];
        private readonly List<string> _warnings = [];
        private readonly int[] _pieceOf;
        private readonly int[] _host;
        private readonly int[] _symmetry;
        private readonly List<Piece> _pieces = [];
        private readonly List<ShellGroup> _shells = [];
        private readonly double _d;
        private readonly double _ground;
        private V3 _axis;
        private double _baseRadius;
        private V3 _bay;

        private readonly bool[] _placed;
        private readonly int[] _stepOfPart;
        private readonly List<AssemblyStep> _steps = [];
        private readonly Dictionary<int, double> _appear = [];
        private readonly Dictionary<int, List<AssemblySegment>> _partTracks = [];
        private readonly Dictionary<int, List<AssemblySegment>> _pieceTracks = [];
        private readonly Dictionary<int, Rigid> _spots = [];
        private readonly Dictionary<int, int> _spotMoves = [];
        private double _gate;
        private double _lastEnd;

        public Run(AssemblyInput input, AssemblyOptions options)
        {
            _input = input;
            _o = options;
            _parts = input.Parts;
            _n = _parts.Count;
            _box = new Box3[_n];
            _children = new List<int>[_n];
            for (int i = 0; i < _n; i++)
            {
                AssemblyPart p = _parts[i];
                V3 lo = new(Math.Min(p.BoundsMin.X, p.BoundsMax.X), Math.Min(p.BoundsMin.Y, p.BoundsMax.Y), Math.Min(p.BoundsMin.Z, p.BoundsMax.Z));
                V3 hi = new(Math.Max(p.BoundsMin.X, p.BoundsMax.X), Math.Max(p.BoundsMin.Y, p.BoundsMax.Y), Math.Max(p.BoundsMin.Z, p.BoundsMax.Z));
                _box[i] = new Box3(lo, hi);
                _children[i] = [];
            }

            for (int i = 0; i < _n; i++)
            {
                if (_parts[i].Parent >= 0)
                    _children[_parts[i].Parent].Add(i);
            }

            Box3 all = _box[0];
            for (int i = 1; i < _n; i++)
                all = Box3.Union(all, _box[i]);
            _d = Math.Max(all.Diagonal, 1e-3);
            _ground = all.Min.X;
            _axis = all.Centre;
            _pieceOf = new int[_n];
            _host = new int[_n];
            _placed = new bool[_n];
            _stepOfPart = new int[_n];
            Array.Fill(_stepOfPart, -1);
            _bay = new V3(0.0, 0.0, -1.0);
            _symmetry = DeriveSymmetry();
        }

        /// <summary>
        /// The symmetry groups of the input, widened to children that the editor saved without a group: the
        /// children of one template on the copies of a group form a group of their own, level by level.
        /// </summary>
        private int[] DeriveSymmetry()
        {
            int[] group = _parts.Select(p => p.Symmetry).ToArray();
            int next = group.DefaultIfEmpty(-1).Max() + 1;
            for (bool changed = true; changed;)
            {
                changed = false;
                var found = new SortedDictionary<(int Group, string Template), List<int>>();
                for (int i = 0; i < _n; i++)
                {
                    int parent = _parts[i].Parent;
                    if (group[i] >= 0 || parent < 0 || group[parent] < 0)
                        continue;
                    var key = (group[parent], _parts[i].TemplateId);
                    if (!found.TryGetValue(key, out List<int>? members))
                        found[key] = members = [];
                    members.Add(i);
                }

                foreach (List<int> members in found.Values)
                {
                    if (members.Select(k => _parts[k].Parent).Distinct().Count() < 2)
                        continue;
                    foreach (int k in members)
                        group[k] = next;
                    next++;
                    changed = true;
                }
            }

            // Copies on one parent at the same height and the same distance from its axis are one group too,
            // such as the engines of a cluster that the editor saved as several pairs.
            var root = Enumerable.Range(0, next).ToArray();
            int Find(int g)
            {
                while (root[g] != g)
                    g = root[g] = root[root[g]];
                return g;
            }

            for (int parent = 0; parent < _n; parent++)
            {
                V3 axis = _box[parent].Centre;
                List<int> kids = _children[parent];
                for (int a = 0; a < kids.Count; a++)
                {
                    for (int b = a + 1; b < kids.Count; b++)
                    {
                        int i = kids[a], j = kids[b];
                        if (_parts[i].TemplateId != _parts[j].TemplateId || !Mirrored(i, j, axis))
                            continue;
                        if (group[i] < 0 && group[j] < 0)
                        {
                            group[i] = group[j] = next;
                            Array.Resize(ref root, next + 1);
                            root[next] = next;
                            next++;
                        }
                        else if (group[i] < 0)
                        {
                            group[i] = group[j];
                        }
                        else if (group[j] < 0)
                        {
                            group[j] = group[i];
                        }
                        else
                        {
                            int gi = Find(group[i]), gj = Find(group[j]);
                            if (gi != gj)
                                root[Math.Max(gi, gj)] = Math.Min(gi, gj);
                        }
                    }
                }
            }

            for (int i = 0; i < _n; i++)
            {
                if (group[i] >= 0)
                    group[i] = Find(group[i]);
            }

            return group;
        }

        private bool Mirrored(int i, int j, V3 axis)
        {
            double tolerance = Math.Max(_o.HeightGrid, 0.02 * _box[i].Diagonal);
            return Math.Abs(_box[i].Centre.X - _box[j].Centre.X) <= tolerance
                && Math.Abs(OffAxis(_box[i].Centre, axis) - OffAxis(_box[j].Centre, axis)) <= tolerance
                && OffAxis(_box[i].Centre, _box[j].Centre) > tolerance;
        }

        private static long EdgeKey(int a, int b) => ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);

        private bool IsInterior(int key) => _parts[key].Has(PartTags.Interior) && _parts[key].Parent >= 0;

        public AssemblyPlan Plan()
        {
            ReadCuts();
            BuildPieces();
            Classify();
            List<List<int>> automatic = OrderPieces(out int basePiece);
            List<Line> order = ApplySettings(automatic, basePiece);
            ChooseBay(basePiece);
            Schedule(order, basePiece);
            SweepCheck();
            SpotCheck();
            double duration = _lastEnd + _o.EndHold;
            if (_o.TargetDuration is double target && target > 0.0 && duration > 1e-9)
                duration = Scale(target, duration);
            return Assemble(duration);
        }

        #region Pieces

        private void ReadCuts()
        {
            foreach (AssemblyCut cut in _input.Cuts)
            {
                bool inRange = cut.A >= 0 && cut.A < _n && cut.B >= 0 && cut.B < _n;
                if (!inRange || (_parts[cut.A].Parent != cut.B && _parts[cut.B].Parent != cut.A))
                {
                    _warnings.Add($"the cut between parts {cut.A} and {cut.B} is not a tree edge and is ignored");
                    continue;
                }

                int child = _parts[cut.A].Parent == cut.B ? cut.A : cut.B;
                if (IsInterior(child))
                {
                    _warnings.Add($"the cut at the interior part {child} is ignored, because an interior part stays with its host");
                    continue;
                }

                _cut.Add(EdgeKey(cut.A, cut.B));
            }
        }

        private void BuildPieces()
        {
            var root = new int[_n];
            for (int i = 0; i < _n; i++)
                root[i] = i;

            int Find(int i)
            {
                while (root[i] != i)
                {
                    root[i] = root[root[i]];
                    i = root[i];
                }

                return i;
            }

            for (int i = 0; i < _n; i++)
            {
                int parent = _parts[i].Parent;
                if (parent >= 0 && !_cut.Contains(EdgeKey(i, parent)))
                {
                    int a = Find(i), b = Find(parent);
                    if (a != b)
                        root[Math.Max(a, b)] = Math.Min(a, b);
                }
            }

            var ids = new Dictionary<int, int>();
            for (int i = 0; i < _n; i++)
            {
                int r = Find(i);
                if (!ids.TryGetValue(r, out int id))
                {
                    id = _pieces.Count;
                    ids[r] = id;
                    _pieces.Add(new Piece { Id = id, Box = _box[i] });
                }

                Piece piece = _pieces[id];
                piece.Parts.Add(i);
                piece.Box = Box3.Union(piece.Box, _box[i]);
                piece.LargestVolume = Math.Max(piece.LargestVolume, _box[i].Volume);
                _pieceOf[i] = id;
            }

            for (int i = 0; i < _n; i++)
            {
                int h = i;
                while (IsInterior(h))
                    h = _parts[h].Parent;
                _host[i] = h;
            }

            foreach (AssemblyCut cut in _input.Cuts)
            {
                if (cut.A < 0 || cut.A >= _n || cut.B < 0 || cut.B >= _n || !_cut.Contains(EdgeKey(cut.A, cut.B)))
                    continue;
                int pa = _pieceOf[cut.A], pb = _pieceOf[cut.B];
                if (pa == pb || _pieces[pa].Links.Any(l => l.Here == cut.A && l.There == cut.B))
                    continue;
                _pieces[pa].Links.Add(new Link(cut.A, pb, cut.B, cut.Sequence));
                _pieces[pb].Links.Add(new Link(cut.B, pa, cut.A, cut.Sequence));
            }
        }

        private bool PieceHas(Piece piece, PartTags tag) => piece.Parts.Any(k => _parts[k].Has(tag));

        private static double OffAxis(V3 point, V3 axis) =>
            Math.Sqrt((point.Y - axis.Y) * (point.Y - axis.Y) + (point.Z - axis.Z) * (point.Z - axis.Z));

        private void Classify()
        {
            var fixedKind = new bool[_pieces.Count];
            foreach (Piece piece in _pieces)
            {
                if (PieceHas(piece, PartTags.Ground))
                {
                    piece.Kind = PieceKind.Ground;
                    fixedKind[piece.Id] = true;
                }
            }

            bool ShellCandidate(Piece p) => !fixedKind[p.Id] && !PieceHas(p, PartTags.Engine) && !PieceHas(p, PartTags.Tank);

            // A shell is a group of at least two pieces cut from one neighbor in one sequence around another piece.
            var groups = new SortedDictionary<(int Neighbor, int Sequence), List<int>>();
            foreach (Piece piece in _pieces.Where(ShellCandidate))
            {
                foreach (Link link in piece.Links)
                {
                    var key = (link.OtherPiece, link.Sequence);
                    if (!groups.TryGetValue(key, out List<int>? members))
                        groups[key] = members = [];
                    if (!members.Contains(piece.Id))
                        members.Add(piece.Id);
                }
            }

            foreach (((int neighbor, int _), List<int> members) in groups)
            {
                List<int> free = members.Where(m => !fixedKind[m]).ToList();
                if (free.Count < 2)
                    continue;
                Box3 box = _pieces[free[0]].Box;
                foreach (int m in free)
                    box = Box3.Union(box, _pieces[m].Box);
                List<int> enclosed = _pieces
                    .Where(p => !free.Contains(p.Id) && p.Id != neighbor && p.Kind != PieceKind.Ground && box.Contains(p.Box.Centre))
                    .Select(p => p.Id).ToList();
                if (enclosed.Count == 0)
                    continue;
                foreach (int m in free)
                {
                    _pieces[m].Kind = PieceKind.Shell;
                    _pieces[m].Neighbor = neighbor;
                    fixedKind[m] = true;
                }

                _shells.Add(new ShellGroup { Members = free, Neighbor = neighbor, Enclosed = enclosed, Box = box });
            }

            foreach (ShellGroup shell in _shells)
            {
                shell.Enclosed = shell.Enclosed.Where(e => !fixedKind[e] || _pieces[e].Kind == PieceKind.Payload).ToList();
                foreach (int e in shell.Enclosed)
                {
                    _pieces[e].Kind = PieceKind.Payload;
                    fixedKind[e] = true;
                }
            }

            foreach (Piece piece in _pieces)
            {
                if (fixedKind[piece.Id])
                    continue;
                bool stage = PieceHas(piece, PartTags.Engine) || PieceHas(piece, PartTags.Tank);
                if (stage && SideLink(piece) is int neighbor)
                {
                    piece.Kind = PieceKind.Side;
                    piece.Neighbor = neighbor;
                }
                else
                {
                    piece.Kind = stage ? PieceKind.Stage : PieceKind.Other;
                }
            }
        }

        /// <summary>
        /// The neighbor that a piece hangs on from the side, well off the neighbor axis. The part of the piece at
        /// the cut is the tree child of the cut edge and joins through a surface joint: a booster on a radial
        /// decoupler of the core, or a radial decoupler that leaves with its booster. The core on the other
        /// side of the same edge is not a side piece of the booster.
        /// </summary>
        private int? SideLink(Piece piece)
        {
            foreach (Link link in piece.Links)
            {
                if (_parts[link.Here].Parent != link.There || _parts[link.Here].Joint != JointKind.Surface)
                    continue;
                Piece other = _pieces[link.OtherPiece];
                if (OffAxis(piece.Box.Centre, other.Axis) > _o.SideAxisFraction * other.Box.Radius)
                    return other.Id;
            }

            return null;
        }

        private static int Rank(PieceKind kind) => kind switch
        {
            PieceKind.Ground => 0,
            PieceKind.Side => 1,
            PieceKind.Stage => 2,
            PieceKind.Other => 3,
            PieceKind.Payload => 4,
            _ => 5,
        };

        private long Grid(double x) => (long)Math.Round(x / Math.Max(_o.HeightGrid, 1e-6));

        private List<List<int>> OrderPieces(out int basePiece)
        {
            var order = new List<List<int>>();
            foreach (Piece g in _pieces.Where(p => p.Kind == PieceKind.Ground).OrderBy(p => Grid(p.Box.Min.X)).ThenBy(p => p.LowestKey))
            {
                g.Placed = true;
                order.Add([g.Id]);
            }

            V3 centre = _axis;
            List<Piece> stages = _pieces.Where(p => p.Kind == PieceKind.Stage).ToList();
            List<Piece> pool = stages.Count > 0 ? stages : _pieces.Where(p => p.Kind != PieceKind.Ground).ToList();
            Piece? first = pool
                .OrderBy(p => Grid(p.Box.Min.X))
                .ThenBy(p => OffAxis(p.Box.Centre, centre))
                .ThenBy(p => p.LowestKey)
                .FirstOrDefault();
            basePiece = first?.Id ?? -1;
            if (first != null)
            {
                first.Placed = true;
                order.Add([first.Id]);
                _axis = first.Axis;
                _baseRadius = first.Box.Radius;
            }
            else
            {
                _baseRadius = _pieces.Count > 0 ? _pieces.Max(p => p.Box.Radius) : 0.0;
            }

            while (true)
            {
                List<Piece> candidates = _pieces
                    .Where(p => !p.Placed && p.Links.Any(l => _pieces[l.OtherPiece].Placed))
                    .Where(p => p.Kind != PieceKind.Shell || ShellOf(p.Id) is not ShellGroup s || s.Enclosed.All(e => _pieces[e].Placed))
                    .OrderBy(p => Rank(p.Kind))
                    .ThenBy(p => Grid(p.Box.Min.X))
                    .ThenBy(p => p.LowestKey)
                    .ToList();
                Piece? next = candidates.FirstOrDefault();
                if (next == null)
                {
                    next = _pieces.Where(p => !p.Placed).OrderBy(p => p.LowestKey).FirstOrDefault();
                    if (next == null)
                        break;
                    _warnings.Add($"piece P{next.Id} is not joined to the placed pieces and comes last");
                    next.Placed = true;
                    order.Add([next.Id]);
                    continue;
                }

                List<int> set = SetOf(next, candidates);
                foreach (int id in set)
                    _pieces[id].Placed = true;
                order.Add(set);
            }

            foreach (Piece p in _pieces)
                p.Placed = false;
            return order;
        }

        #region Settings of the user

        /// <summary>The pieces that move in one step, with the setting of the user that names one of them.</summary>
        private sealed class Line
        {
            public List<int> Set = [];
            public List<string> Keys = [];
            public string Label = "";
            public bool Fixed;
            public AssemblyPieceSetting? Setting;
            public string Note = "";
            public PieceMove Move;

            public bool Skip => Setting?.Skip == true;

            public PieceMotion Motion => Setting?.Motion ?? PieceMotion.Auto;

            public double Pace => Setting?.Pace is double pace && double.IsFinite(pace)
                ? Math.Clamp(pace, AssemblyPieceSetting.MinPace, AssemblyPieceSetting.MaxPace)
                : 1.0;
        }

        private List<Line> _lines = [];
        private double _pace = 1.0;

        private string PieceKey(Piece piece) =>
            string.Create(CultureInfo.InvariantCulture, $"{piece.LowestKey}:{_parts[piece.LowestKey].TemplateId}");

        private string SetLabel(List<int> set)
        {
            List<string> labels = set.Select(id => PieceLabel(_pieces[id])).ToList();
            if (labels.Count > 1 && labels.All(l => l == labels[0]))
                return string.Create(CultureInfo.InvariantCulture, $"{labels[0]} x{labels.Count}");
            return string.Join(" + ", labels);
        }

        /// <summary>
        /// Applies the settings of the user to the automatic order: a line with a wanted place moves there, and the
        /// other lines keep their order around it. A line that would come before every piece it joins, or a shell
        /// before its payload, waits until they are placed, and its note says why. Ground gear and the base piece
        /// keep their places, and a line that is in place from the start counts as placed from the start.
        /// </summary>
        private List<Line> ApplySettings(List<List<int>> automatic, int basePiece)
        {
            List<Line> lines = automatic.Select(set => new Line
            {
                Set = set,
                Keys = set.Select(id => PieceKey(_pieces[id])).ToList(),
                Label = SetLabel(set),
                Fixed = _pieces[set[0]].Kind == PieceKind.Ground || set[0] == basePiece,
            }).ToList();

            int unknown = 0, twice = 0, fixedOrder = 0, fixedMotion = 0;
            foreach (AssemblyPieceSetting setting in _o.Pieces)
            {
                if (setting == null || setting.IsDefault)
                    continue;
                Line? line = lines.FirstOrDefault(l => l.Keys.Contains(setting.Key, StringComparer.Ordinal));
                if (line == null)
                {
                    unknown++;
                    continue;
                }

                if (line.Setting != null)
                {
                    twice++;
                    continue;
                }

                line.Setting = setting;
                if (line.Fixed && setting.Order.HasValue)
                    fixedOrder++;
                if (line.Fixed && setting.Motion != PieceMotion.Auto)
                    fixedMotion++;
            }

            if (unknown > 0)
                _warnings.Add($"{unknown} piece setting(s) name pieces that this vehicle does not have and are ignored");
            if (twice > 0)
                _warnings.Add($"{twice} piece setting(s) name a piece that an earlier setting names and are ignored");
            if (fixedOrder > 0)
                _warnings.Add("the ground gear and the first stage keep their places at the start of the order");
            if (fixedMotion > 0)
                _warnings.Add("the ground gear and the first stage are built in place, and the raise option decides if the first stage is raised");

            int fixedCount = lines.TakeWhile(l => l.Fixed).Count();
            List<Line> moved = lines.Where(l => !l.Fixed && l.Setting?.Order != null).ToList();
            List<Line> wanted = lines.Where(l => !moved.Contains(l)).ToList();
            foreach (Line line in moved.OrderBy(l => l.Setting!.Order!.Value).ThenBy(lines.IndexOf))
                wanted.Insert(Math.Clamp(line.Setting!.Order!.Value, fixedCount, wanted.Count), line);

            foreach (Piece p in _pieces)
                p.Placed = false;
            foreach (int id in wanted.Where(l => l.Skip).SelectMany(l => l.Set))
                _pieces[id].Placed = true;

            var result = new List<Line>();
            var waiting = new List<Line>();

            void Emit(Line line)
            {
                if (!line.Fixed)
                {
                    foreach (int id in line.Set.Where(id => _pieces[id].Neighbor < 0))
                        _pieces[id].Neighbor = PlacedNeighbor(_pieces[id], line.Set);
                }

                foreach (int id in line.Set)
                    _pieces[id].Placed = true;
                result.Add(line);
                for (int i = 0; i < waiting.Count;)
                {
                    if (!Ready(waiting[i]))
                    {
                        i++;
                        continue;
                    }

                    Line next = waiting[i];
                    waiting.RemoveAt(i);
                    // Only a line that asked for a place gets a note. A line that waits for a piece that joins
                    // nothing, which the automatic order already put last, was never asked to come earlier.
                    if (next.Setting?.Order != null)
                    {
                        bool encloses = next.Set.Any(id => ShellOf(id) is ShellGroup s && s.Enclosed.Any(line.Set.Contains));
                        next.Note = $"{next.Label} comes after {line.Label}, because it {(encloses ? "closes around" : "joins")} it";
                        _warnings.Add(next.Note);
                    }

                    Emit(next);
                    i = 0;
                }
            }

            foreach (Line line in wanted)
            {
                if (Ready(line))
                    Emit(line);
                else
                    waiting.Add(line);
            }

            // A line that never becomes ready joins no placed piece; the automatic order already warned about it.
            while (waiting.Count > 0)
            {
                Line line = waiting[0];
                waiting.RemoveAt(0);
                Emit(line);
            }

            foreach (Piece p in _pieces)
                p.Placed = false;
            _lines = result;
            return result;
        }

        /// <summary>The rule of a frontier candidate: each piece of the line joins a placed piece, and a shell comes after its payload.</summary>
        private bool Ready(Line line)
        {
            if (line.Fixed || line.Skip)
                return true;
            foreach (int id in line.Set)
            {
                Piece piece = _pieces[id];
                if (!piece.Links.Any(l => _pieces[l.OtherPiece].Placed && !line.Set.Contains(l.OtherPiece)))
                    return false;
                if (piece.Kind == PieceKind.Shell && ShellOf(id) is ShellGroup shell && !shell.Enclosed.All(e => _pieces[e].Placed))
                    return false;
            }

            return true;
        }

        private AssemblyOrderEntry Entry(Line line) => new()
        {
            Key = line.Keys[0],
            Keys = line.Keys.ToList(),
            Pieces = line.Set.ToList(),
            Kind = _pieces[line.Set[0]].Kind,
            Label = line.Label,
            Fixed = line.Fixed,
            Motion = line.Motion,
            Move = line.Move,
            Skip = line.Skip,
            Pace = line.Pace,
            Requested = line.Fixed ? null : line.Setting?.Order,
            Note = line.Note,
        };

        #endregion

        private ShellGroup? ShellOf(int piece) => _shells.FirstOrDefault(s => s.Members.Contains(piece));

        private int PlacedNeighbor(Piece piece, List<int> set) =>
            piece.Links.Where(l => _pieces[l.OtherPiece].Placed && !set.Contains(l.OtherPiece))
                .Select(l => l.OtherPiece).OrderBy(id => id).DefaultIfEmpty(-1).First();

        /// <summary>The pieces that move in one step with a chosen piece: its shell group, or its mirrored copies.</summary>
        private List<int> SetOf(Piece chosen, List<Piece> candidates)
        {
            if (chosen.Kind == PieceKind.Shell && ShellOf(chosen.Id) is ShellGroup shell)
                return shell.Members.Where(m => !_pieces[m].Placed).OrderBy(m => m).ToList();
            var set = new List<int> { chosen.Id };
            int neighbor = PlacedNeighbor(chosen, set);
            HashSet<int> groups = chosen.Parts.Select(k => _symmetry[k]).Where(s => s >= 0).ToHashSet();
            if (groups.Count == 0)
                return set;
            foreach (Piece other in candidates)
            {
                if (other.Id == chosen.Id || other.Kind != chosen.Kind || other.Parts.Count != chosen.Parts.Count)
                    continue;
                if (PlacedNeighbor(other, set) != neighbor)
                    continue;
                if (other.Parts.Any(k => groups.Contains(_symmetry[k])))
                    set.Add(other.Id);
            }

            set.Sort();
            return set;
        }

        private static readonly V3[] BaySides =
        [
            new(0.0, 0.0, -1.0), new(0.0, 1.0, 0.0), new(0.0, 0.0, 1.0), new(0.0, -1.0, 0.0),
            new V3(0.0, 1.0, -1.0) / Math.Sqrt(2.0), new V3(0.0, 1.0, 1.0) / Math.Sqrt(2.0),
            new V3(0.0, -1.0, 1.0) / Math.Sqrt(2.0), new V3(0.0, -1.0, -1.0) / Math.Sqrt(2.0),
        ];

        /// <summary>
        /// The bay side: the given one, or the side of the axis or the diagonal that is farthest from the ground
        /// gear, the side pieces and the radial parts of the base piece. The centres of the parts off the axis
        /// decide first, because a ring around the pad reaches every side alike; the reach of all boxes breaks
        /// a tie.
        /// </summary>
        private void ChooseBay(int basePiece)
        {
            if (_o.Bay is V3 given)
            {
                _bay = new V3(0.0, given.Y, given.Z).NormalizedOr(new V3(0.0, 0.0, -1.0));
                return;
            }

            List<int> blockers = _pieces
                .Where(p => p.Kind is PieceKind.Ground or PieceKind.Side)
                .SelectMany(p => p.Parts)
                .Concat(basePiece >= 0 ? _pieces[basePiece].Parts.Where(IsRadial) : [])
                .ToList();
            if (blockers.Count == 0)
                return;
            List<int> offAxis = blockers.Where(k => OffAxis(_box[k].Centre, _axis) > 0.25 * Math.Max(_baseRadius, 1e-3)).ToList();
            _bay = BaySides
                .Select((b, i) => (Side: b, Index: i))
                .OrderBy(c => Grid(offAxis.Select(k => V3.Dot(_box[k].Centre - _axis, c.Side)).DefaultIfEmpty(0.0).Max()))
                .ThenBy(c => Grid(Reach(c.Side, blockers)))
                .ThenBy(c => c.Index)
                .First().Side;
        }

        /// <summary>How far the boxes of some parts reach from the axis along a direction across it.</summary>
        private double Reach(V3 side, IEnumerable<int> parts)
        {
            double reach = 0.0;
            foreach (int k in parts)
            {
                Box3 b = _box[k];
                double y = side.Y >= 0.0 ? b.Max.Y : b.Min.Y;
                double z = side.Z >= 0.0 ? b.Max.Z : b.Min.Z;
                reach = Math.Max(reach, (y - _axis.Y) * side.Y + (z - _axis.Z) * side.Z);
            }

            return reach;
        }

        #endregion

        #region Parts

        private bool IsDetail(int key)
        {
            AssemblyPart part = _parts[key];
            if (part.Has(PartTags.Leg) || part.Has(PartTags.Rcs))
                return true;
            return _box[key].Volume < _o.DetailVolume * _pieces[_pieceOf[key]].LargestVolume;
        }

        /// <summary>0 for a main part, 1 for a detail, 2 for a landing leg, which comes last.</summary>
        private int DetailRank(int key) => _parts[key].Has(PartTags.Leg) ? 2 : IsDetail(key) ? 1 : 0;

        private bool IsRadial(int key)
        {
            Piece piece = _pieces[_pieceOf[key]];
            return _parts[key].Joint == JointKind.Surface
                || OffAxis(_box[key].Centre, piece.Axis) > _o.RadialFraction * piece.Box.Radius;
        }

        private IEnumerable<int> TreeNeighbors(int key)
        {
            int parent = _parts[key].Parent;
            if (parent >= 0 && !_cut.Contains(EdgeKey(key, parent)))
                yield return parent;
            foreach (int child in _children[key])
            {
                if (!_cut.Contains(EdgeKey(key, child)))
                    yield return child;
            }
        }

        /// <summary>The placed tree neighbor with the largest box, which a part is placed against.</summary>
        private int Anchor(int key) => TreeNeighbors(key)
            .Where(k => _placed[k])
            .OrderByDescending(k => _box[k].Volume)
            .ThenBy(k => k)
            .DefaultIfEmpty(-1)
            .First();

        private bool IsLander(Piece piece) =>
            _o.LanderStructureFirst
            && PieceHas(piece, PartTags.Leg)
            && !piece.Links.Any(l => _pieces[l.OtherPiece].Box.Centre.X > piece.Box.Centre.X);

        private int BasePart(Piece piece)
        {
            List<int> all = piece.Parts.Where(k => !IsInterior(k) && !_placed[k]).ToList();
            bool lander = IsLander(piece);

            // The trunk is the largest main part near the axis. A part whose centre lies within the trunk
            // radius stands in the stack; an engine under a side tank that reaches lower does not.
            int trunk = all.Where(k => !IsDetail(k) && !IsRadial(k)).DefaultIfEmpty(all[0])
                .OrderByDescending(k => _box[k].Volume).ThenBy(k => k).First();
            double trunkRadius = Math.Max(_box[trunk].Radius, _o.HeightGrid);
            bool Central(int k) => OffAxis(_box[k].Centre, piece.Axis) <= trunkRadius;
            IEnumerable<Func<int, bool>> filters =
            [
                k => !IsDetail(k) && Central(k) && !(lander && _parts[k].Has(PartTags.Engine)),
                k => !IsDetail(k) && Central(k),
                k => !IsDetail(k) && !IsRadial(k),
                k => !IsDetail(k),
                _ => true,
            ];
            List<int> pool = all;
            foreach (Func<int, bool> filter in filters)
            {
                pool = all.Where(filter).ToList();
                if (pool.Count > 0)
                    break;
            }

            return pool
                .OrderBy(k => Math.Round(_box[k].Min.X, 3))
                .ThenBy(k => OffAxis(_box[k].Centre, piece.Axis))
                .ThenByDescending(k => _box[k].Volume)
                .ThenBy(k => k)
                .First();
        }

        /// <summary>One step of a piece build: its parts, the placed neighbor of each (-1 for the first part of a piece) and the start offset of each.</summary>
        private sealed record Unit(List<int> Parts, Dictionary<int, int> Anchors, Dictionary<int, V3> Starts, double Length);

        /// <summary>The order of the parts of one or more pieces that are built together, as groups of parts.</summary>
        private List<Unit> PartOrder(List<int> pieceIds)
        {
            var domain = pieceIds.SelectMany(id => _pieces[id].Parts).Where(k => !IsInterior(k)).OrderBy(k => k).ToList();
            var units = new List<Unit>();
            var local = new HashSet<int>();

            // The anchor and the way in of each part come from the parts placed before its unit.
            void Place(List<int> unit)
            {
                var anchors = unit.ToDictionary(k => k, Anchor);
                var starts = new Dictionary<int, V3>();
                double length = 0.0;
                foreach (int k in unit)
                {
                    starts[k] = PartStart(k, anchors[k], out double l);
                    length = Math.Max(length, l);
                }

                foreach (int k in unit)
                {
                    _placed[k] = true;
                    local.Add(k);
                    foreach (int i in _parts.Where(p => _host[p.Key] == k && p.Key != k).Select(p => p.Key))
                        _placed[i] = true;
                }

                units.Add(new Unit(unit, anchors, starts, length));
            }

            List<int> Group(int key)
            {
                int s = _symmetry[key];
                if (s < 0)
                    return [key];
                return domain.Where(k => !_placed[k] && _symmetry[k] == s).ToList();
            }

            bool Ready(int k) => TreeNeighbors(k).Any(n => _placed[n]);

            while (domain.Any(k => !_placed[k]))
            {
                List<int> open = domain.Where(k => !_placed[k] && Ready(k)).ToList();
                if (open.Count == 0)
                {
                    List<Piece> openPieces = pieceIds.Select(id => _pieces[id]).Where(p => p.Parts.Any(k => !IsInterior(k) && !_placed[k])).ToList();
                    Piece start = openPieces.FirstOrDefault(p => !p.Parts.Any(local.Contains)) ?? openPieces[0];
                    int basePart = BasePart(start);
                    var started = pieceIds.Where(id => _pieces[id].Parts.Any(local.Contains)).ToHashSet();
                    List<int> baseUnit = Group(basePart).Where(k => k == basePart || !started.Contains(_pieceOf[k])).ToList();
                    Place(baseUnit);
                    continue;
                }

                var seen = new HashSet<int>();
                var ready = new List<List<int>>();
                var partial = new List<List<int>>();
                foreach (int k in open)
                {
                    if (seen.Contains(k))
                        continue;
                    List<int> group = Group(k);
                    foreach (int g in group)
                        seen.Add(g);
                    if (group.All(Ready))
                        ready.Add(group);
                    else
                        partial.Add(group.Where(Ready).ToList());
                }

                List<List<int>> pick = ready.Count > 0 ? ready : partial;
                List<int> best = pick
                    .OrderBy(u => u.Min(DetailRank))
                    .ThenBy(u => IsRadial(u[0]) ? 1 : 0)
                    .ThenBy(u => u.Min(k => Grid(_box[k].Min.X)))
                    .ThenBy(u => u.Min())
                    .First();
                Place(best);
            }

            return units;
        }

        /// <summary>The start offset of a part step: away from the anchor along the snapped direction.</summary>
        private V3 PartStart(int key, int anchor, out double length)
        {
            return PartStart(key, anchor, _pieces[_pieceOf[key]], out length);
        }

        /// <summary>The start offset of a part step, with the axis of the piece that the part joins.</summary>
        private V3 PartStart(int key, int anchor, Piece frame, out double length)
        {
            V3 direction = V3.UnitX;
            if (anchor >= 0)
            {
                V3 centre = _box[key].Centre;
                Box3 a = _box[anchor];
                var across = new V3(0.0, centre.Y - a.Centre.Y, centre.Z - a.Centre.Z);
                if (_parts[key].Joint == JointKind.Surface && across.Length > _o.SurfaceAxisFraction * a.Radius)
                {
                    direction = across.NormalizedOr(V3.UnitX);
                }
                else
                {
                    V3 d = centre - a.Centre;
                    if (d.Length < 1e-9)
                        direction = V3.UnitX;
                    else if (Math.Abs(d.X) >= _o.AxialSnap * d.Length)
                        direction = d.X >= 0.0 ? V3.UnitX : -V3.UnitX;
                    else
                        direction = new V3(0.0, d.Y, d.Z).NormalizedOr(V3.UnitX);
                }

                // A part that sits on the axis of its piece, such as a deck on top of an off-axis column,
                // comes along the axis and not across it through the rest of the piece.
                if (direction.X == 0.0 && OffAxis(centre, frame.Axis) <= _o.SurfaceAxisFraction * frame.Box.Radius)
                    direction = centre.X >= a.Centre.X ? V3.UnitX : -V3.UnitX;
            }

            V3 first = Start(key, direction, out length);
            if (!Blocked(key, anchor, first, frame))
                return first;

            // A blocked approach comes from above instead, as a crane would lower it, or else from below.
            foreach (V3 other in new[] { V3.UnitX, -V3.UnitX })
            {
                if (other == direction)
                    continue;
                V3 start = Start(key, other, out double l);
                if (!Blocked(key, anchor, start, frame))
                {
                    length = l;
                    return start;
                }
            }

            return first;
        }

        private V3 Start(int key, V3 direction, out double length)
        {
            length = _box[key].ExtentAlong(direction);
            double distance = StartDistance(length);
            if (direction == V3.UnitX)
                distance = Math.Max(distance, _o.LowerLengthFactor * length);
            return direction * distance;
        }

        /// <summary>Whether a part on its way in from a start offset passes through a placed part of the piece it joins.</summary>
        private bool Blocked(int key, int anchor, V3 start, Piece frame)
        {
            double own = Math.Max(_box[key].Volume, 1e-9);
            double limit = _o.SweepOverlap * own;
            foreach (int k in frame.Parts)
            {
                if (k == key || k == anchor || !_placed[k] || Box3.OverlapVolume(_box[key], _box[k]) > limit)
                    continue;
                foreach (double f in new[] { 1.0, 0.66, 0.33 })
                {
                    var moved = new Box3(_box[key].Min + start * f, _box[key].Max + start * f);
                    if (Box3.OverlapVolume(moved, _box[k]) > limit)
                        return true;
                }
            }

            return false;
        }

        private double StartDistance(double length)
        {
            double low = Math.Max(_o.StartMinimum, _o.StartMinimumDiagonal * _d);
            double high = Math.Max(low, _o.StartMaximumDiagonal * _d);
            return Math.Min(Math.Max(_o.StartLengthFactor * length + _o.StartDiagonal * _d, low), high);
        }

        /// <summary>The time of a part step, times the pace of the line that is scheduled.</summary>
        private double PartTime(double length) => _pace *
            Math.Clamp(_o.PartTimeBase + _o.PartTimeLog * Math.Log2(1.0 + Math.Max(length, 0.0)), _o.PartTimeMinimum, Math.Max(_o.PartTimeMinimum, _o.PartTimeMaximum));

        #endregion

        #region Schedule

        private void Schedule(List<Line> order, int basePiece)
        {
            _gate = _o.LeadIn;
            _lastEnd = _o.LeadIn - _o.Hold;
            foreach (Line line in order.Where(l => l.Skip))
                PlaceAtStart(line);
            foreach (Line line in order.Where(l => !l.Skip))
            {
                _pace = line.Pace;
                List<int> set = line.Set;
                Piece first = _pieces[set[0]];
                if (first.Kind == PieceKind.Ground || first.Id == basePiece || first.Neighbor < 0)
                {
                    line.Move = BuildInPlace(set, basePiece) ? PieceMove.Raise : PieceMove.InPlace;
                    continue;
                }

                bool single = set.All(id => _pieces[id].Parts.Count(k => !IsInterior(k)) == 1);
                PieceMove automatic = single
                    ? first.Kind == PieceKind.Shell ? PieceMove.Close : PieceMove.Part
                    : first.Kind switch { PieceKind.Side => PieceMove.Slide, PieceKind.Shell => PieceMove.Close, _ => PieceMove.Crane };
                line.Move = line.Motion switch
                {
                    PieceMotion.Crane => PieceMove.Crane,
                    PieceMotion.Slide => PieceMove.Slide,
                    PieceMotion.InPlace => single ? automatic : PieceMove.InPlace,
                    _ => automatic,
                };
                if (line.Move == PieceMove.InPlace)
                    BuildInPlace(set, basePiece);
                else if (single && line.Move == automatic)
                    MoveSingleParts(set);
                else
                    BuildAndMove(set, line.Move);
            }

            _pace = 1.0;
        }

        /// <summary>A line that the user put in place from the start shows at its place from plan time 0 and is not built.</summary>
        private void PlaceAtStart(Line line)
        {
            List<int> parts = line.Set.SelectMany(id => _pieces[id].Parts).ToList();
            AddStep(StepKind.Piece, parts, line.Set, 0.0, 0.0, [], "in place from the start: " + line.Label);
            foreach (int k in parts)
                _placed[k] = true;
            line.Move = PieceMove.Present;
        }

        private int AddStep(StepKind kind, List<int> parts, List<int> pieces, double start, double end, List<int> after, string label)
        {
            var step = new AssemblyStep
            {
                Id = _steps.Count,
                Kind = kind,
                Parts = parts.OrderBy(k => k).ToList(),
                Pieces = pieces.Distinct().OrderBy(p => p).ToList(),
                Start = start,
                End = end,
                After = after.Distinct().OrderBy(s => s).ToList(),
                Label = label,
            };
            _steps.Add(step);
            foreach (int k in step.Parts)
            {
                _stepOfPart[k] = step.Id;
                _appear[k] = start;
            }

            _lastEnd = Math.Max(_lastEnd, end);
            return step.Id;
        }

        private List<int> WithInterior(IEnumerable<int> keys)
        {
            var set = keys.ToHashSet();
            return Enumerable.Range(0, _n).Where(k => set.Contains(_host[k])).ToList();
        }

        /// <summary>Schedules the part steps of pieces that are built together, at their current spots.</summary>
        private void BuildParts(List<int> pieceIds)
        {
            foreach (Unit unit in PartOrder(pieceIds))
            {
                var after = new List<int>();
                foreach (int anchor in unit.Anchors.Values)
                {
                    if (anchor >= 0 && _stepOfPart[_host[anchor]] >= 0)
                        after.Add(_stepOfPart[_host[anchor]]);
                }

                double time = PartTime(unit.Length);
                double start = Math.Max(_gate, after.Select(s => _steps[s].End).DefaultIfEmpty(0.0).Max());
                double end = start + time;
                List<int> parts = WithInterior(unit.Parts);
                foreach (int k in parts)
                {
                    V3 from = unit.Starts[_host[k]];
                    _partTracks[k] = [new AssemblySegment(start, end, Rigid.Translation(from), Rigid.Identity, AssemblyEase.EaseOutCubic)];
                }

                StepKind kind = unit.Parts.Count > 1 ? StepKind.Group : StepKind.Part;
                AddStep(kind, parts, unit.Parts.Select(k => _pieceOf[k]).ToList(), start, end, after, Names(unit.Parts));
                _gate = start + _o.Overlap * time;
            }
        }

        /// <summary>Builds pieces at their final places, and raises the base piece when it was built lying. Returns true when it raised it.</summary>
        private bool BuildInPlace(List<int> set, int basePiece)
        {
            if (_pieces[set[0]].Kind == PieceKind.Shell)
                _gate = Math.Max(_gate, _lastEnd + _o.Hold);
            ClearPlaced(set);
            BuildParts(set);
            Piece piece = _pieces[set[0]];
            if (piece.Id != basePiece || !ShouldErect(piece))
                return false;

            // The piece lies along the bay while it is built, turned about its lowest point on its axis and
            // lifted so that it rests on the ground, and is then raised in one move.
            Q4 q0 = Q4.FromTo(V3.UnitX, _bay);
            var pivot = new V3(_ground, piece.Axis.Y, piece.Axis.Z);
            Box3 lying = piece.Box.Transformed(q0, pivot - q0.Rotate(pivot));
            var lift = new V3(_ground - lying.Min.X, 0.0, 0.0);

            // Ground gear that stands where the piece would lie, such as a ring around the pad, pushes it out
            // along the bay; the piece then slides back onto the axis while it rises.
            var height = new Box3(lying.Min + lift, lying.Max + lift);
            List<int> gear = _pieces.Where(p => p.Kind == PieceKind.Ground).SelectMany(p => p.Parts)
                .Where(k => _box[k].Min.X < height.Max.X && _box[k].Max.X > height.Min.X).ToList();
            double from = (_bay.Y >= 0.0 ? lying.Min.Y : lying.Max.Y) - _axis.Y;
            double fromZ = (_bay.Z >= 0.0 ? lying.Min.Z : lying.Max.Z) - _axis.Z;
            double near = from * _bay.Y + fromZ * _bay.Z;
            double push = gear.Any(k => Box3.OverlapVolume(height, _box[k]) > 0.0)
                ? Math.Max(0.0, Reach(_bay, gear) + _o.MarginDiagonal * _d - near)
                : 0.0;
            var spot = new Rigid(q0, lift + _bay * push, pivot);
            _spots[piece.Id] = spot;
            double start = _lastEnd + _o.Hold;
            double end = start + _o.ErectTime * _pace;
            _pieceTracks[piece.Id] = [new AssemblySegment(start, end, spot, new Rigid(Q4.Identity, V3.Zero, pivot), AssemblyEase.EaseInOutSine)];
            _spotMoves[piece.Id] = AddStep(StepKind.Erect, [], [piece.Id], start, end, LastStepOf(set), "raise " + PieceLabel(piece));
            _gate = end + _o.Hold;
            return true;
        }

        private bool ShouldErect(Piece piece)
        {
            if (_o.Erect == ErectMode.Off)
                return false;
            bool follows = _pieces.Any(p => p.Id != piece.Id && p.Kind != PieceKind.Ground);
            if (_o.Erect == ErectMode.On)
                return true;
            double diameter = 2.0 * Math.Max(piece.Box.Radius, 1e-6);
            return follows && piece.Box.Size.X >= _o.ErectRatio * diameter;
        }

        private List<int> LastStepOf(List<int> set)
        {
            var parts = set.SelectMany(id => _pieces[id].Parts).ToHashSet();
            int last = -1;
            foreach (AssemblyStep step in _steps)
            {
                if (step.Parts.Any(parts.Contains))
                    last = step.Id;
            }

            return last >= 0 ? [last] : [];
        }

        private void ClearPlaced(List<int> set)
        {
            foreach (int id in set)
            {
                foreach (int k in _pieces[id].Parts)
                    _placed[k] = false;
            }
        }

        /// <summary>Single-part pieces skip the build spot and come in like a part, the shell radially from the axis it closes around.</summary>
        private void MoveSingleParts(List<int> set)
        {
            double length = 0.0;
            var after = new List<int>();
            var starts = new Dictionary<int, V3>();
            bool shell = _pieces[set[0]].Kind == PieceKind.Shell;
            foreach (int id in set)
            {
                Piece piece = _pieces[id];
                int key = piece.Parts.First(k => !IsInterior(k));
                int anchor = piece.Links.Where(l => _placed[l.There]).Select(l => l.There).DefaultIfEmpty(-1).Min();
                if (shell)
                {
                    V3 across = Across(piece);
                    starts[id] = across * (_o.ShellDistanceFactor * piece.Box.Radius);
                    length = Math.Max(length, piece.Box.ExtentAlong(across));
                }
                else
                {
                    Piece frame = anchor >= 0 ? _pieces[_pieceOf[anchor]] : piece;
                    starts[id] = PartStart(key, anchor, frame, out double l);
                    length = Math.Max(length, l);
                }

                if (anchor >= 0 && _stepOfPart[anchor] >= 0)
                    after.Add(_stepOfPart[anchor]);
            }

            double time = PartTime(length);
            double start = Math.Max(shell ? _lastEnd + _o.Hold : _gate, after.Select(s => _steps[s].End).DefaultIfEmpty(0.0).Max());
            double end = start + time;
            var parts = new List<int>();
            foreach (int id in set)
            {
                Piece piece = _pieces[id];
                _spots[id] = Rigid.Translation(starts[id]);
                _pieceTracks[id] = [new AssemblySegment(start, end, Rigid.Translation(starts[id]), Rigid.Identity, AssemblyEase.EaseOutCubic)];
                parts.AddRange(piece.Parts);
                foreach (int k in piece.Parts)
                    _placed[k] = true;
            }

            AddStep(StepKind.Piece, parts, set, start, end, after, Names(set.Select(id => _pieces[id].Parts.First(k => !IsInterior(k)))));
            _gate = shell ? end + _o.Hold : start + _o.Overlap * time;
        }

        /// <summary>Builds pieces at their spots and then moves them to their places by the crane, a slide or a radial close.</summary>
        private void BuildAndMove(List<int> set, PieceMove move)
        {
            double craneSpeed = Math.Max(_o.CraneSpeedDiagonal * _d, _o.CraneSpeedMinimum);
            List<int> standing = Enumerable.Range(0, _n).Where(k => _placed[k]).ToList();
            double top = standing.Select(k => _box[k].Max.X).DefaultIfEmpty(_ground).Max();
            var paths = new Dictionary<int, List<V3>>();
            Box3 setBox = set.Select(id => _pieces[id].Box).Aggregate(Box3.Union);
            foreach (int id in set)
            {
                Piece piece = _pieces[id];
                List<V3> path = move switch
                {
                    PieceMove.Slide => SidePath(piece, standing),
                    PieceMove.Close => [Across(piece) * (_o.ShellDistanceFactor * piece.Box.Radius), V3.Zero],
                    _ => CranePath(setBox, top, standing),
                };
                paths[id] = path;
                _spots[id] = Rigid.Translation(path[0]);
            }

            // A shell is built only when its payload stands, as when it closes from the side, so its halves never
            // hang in the bay while the payload is still on its way.
            if (_pieces[set[0]].Kind == PieceKind.Shell)
                _gate = Math.Max(_gate, _lastEnd + _o.Hold);
            ClearPlaced(set);
            BuildParts(set);

            int legs = paths.Values.Max(p => p.Count) - 1;
            var times = new double[legs];
            for (int i = 0; i < legs; i++)
            {
                double distance = paths.Values.Where(p => i + 1 < p.Count).Select(p => (p[i + 1] - p[i]).Length).DefaultIfEmpty(0.0).Max();
                times[i] = Math.Max(distance / craneSpeed, _o.CraneSegmentMinimum) * _pace;
            }

            double start = _lastEnd + _o.Hold;
            double t = start;
            foreach (int id in set)
                _pieceTracks[id] = [];
            for (int i = 0; i < legs; i++)
            {
                AssemblyEase ease = i == legs - 1 ? AssemblyEase.EaseOutCubic : AssemblyEase.EaseInOutSine;
                foreach (int id in set)
                {
                    List<V3> path = paths[id];
                    if (i + 1 < path.Count)
                        _pieceTracks[id].Add(new AssemblySegment(t, t + times[i], Rigid.Translation(path[i]), Rigid.Translation(path[i + 1]), ease));
                }

                t += times[i];
            }

            int moveStep = AddStep(StepKind.Piece, [], set, start, t, LastStepOf(set), (move == PieceMove.Slide ? "slide in " : move == PieceMove.Close ? "close " : "lift ") + string.Join(" + ", set.Select(id => PieceLabel(_pieces[id]))));
            _steps[moveStep].Crane = move != PieceMove.Close;
            foreach (int id in set)
                _spotMoves[id] = moveStep;
            _gate = t + _o.Hold;
        }

        private V3 Across(Piece piece)
        {
            V3 axis = piece.Neighbor >= 0 ? _pieces[piece.Neighbor].Axis : _axis;
            return new V3(0.0, piece.Box.Centre.Y - axis.Y, piece.Box.Centre.Z - axis.Z).NormalizedOr(_bay);
        }

        /// <summary>A side piece stands on the ground out from its neighbor axis, rises or sinks to its height, and slides in.</summary>
        /// <remarks>
        /// A piece that stands on the axis of its neighbor, such as an upper stage that the user slides in, has no
        /// side of its own: it waits in the bay, beyond the reach of everything standing, as for the crane.
        /// </remarks>
        private List<V3> SidePath(Piece piece, List<int> standing)
        {
            V3 axis = piece.Neighbor >= 0 ? _pieces[piece.Neighbor].Axis : _axis;
            double radius = piece.Neighbor >= 0 ? _pieces[piece.Neighbor].Box.Radius : _baseRadius;
            double now = OffAxis(piece.Box.Centre, axis);
            bool onAxis = now <= _o.SideAxisFraction * radius;
            V3 across = onAxis ? _bay : Across(piece);
            double spot = radius + 2.0 * piece.Box.Radius + _o.MarginDiagonal * _d;
            if (onAxis)
                spot = Math.Max(spot, Math.Max(_baseRadius, Reach(_bay, standing)) + 0.5 * piece.Box.ExtentAlong(_bay) + _o.MarginDiagonal * _d);
            V3 outward = across * Math.Max(spot - now, 0.0);
            var down = new V3(_ground - piece.Box.Min.X, 0.0, 0.0);
            return Math.Abs(down.X) > 0.01 * _d ? [outward + down, outward, V3.Zero] : [outward, V3.Zero];
        }

        /// <summary>
        /// A piece waits in the bay on the ground beyond the reach of everything standing, is lifted above
        /// everything placed, carried across and lowered.
        /// </summary>
        /// <remarks>
        /// The pieces of one step share the box of the whole set and so one path, which keeps the copies of a
        /// symmetry set apart in the bay and lowers them together beside the piece they join.
        /// </remarks>
        private List<V3> CranePath(Box3 box, double top, List<int> standing)
        {
            double reach = Math.Max(_baseRadius, Reach(_bay, standing)) + 0.5 * box.ExtentAlong(_bay) + _o.MarginDiagonal * _d;
            V3 c = box.Centre;
            var spot = new V3(_ground - box.Min.X, _axis.Y + _bay.Y * reach - c.Y, _axis.Z + _bay.Z * reach - c.Z);
            double lift = top + _o.ClearanceDiagonal * _d - box.Min.X;
            if (lift <= spot.X)
                return [spot, new V3(spot.X, 0.0, 0.0), V3.Zero];
            var up = spot with { X = lift };
            return [spot, up, new V3(lift, 0.0, 0.0), V3.Zero];
        }

        #endregion

        #region Checks and output

        /// <summary>
        /// Warns when a moving part passes through a placed part by more than the option fraction of its own
        /// volume. Pairs that already overlap that much at their final places are nested and are left out.
        /// </summary>
        private void SweepCheck()
        {
            var probe = Assemble(_lastEnd + _o.EndHold);
            foreach (AssemblyStep step in _steps)
            {
                List<int> moving = step.Kind is StepKind.Part or StepKind.Group
                    ? step.Parts
                    : step.Pieces.SelectMany(id => _pieces[id].Parts).ToList();
                var movingSet = moving.ToHashSet();
                List<int> still = Enumerable.Range(0, _n)
                    .Where(k => !movingSet.Contains(k) && _appear.TryGetValue(k, out double a) && a < step.Start)
                    .ToList();
                bool Touch(int m, int k) => _parts[m].Parent == k || _parts[k].Parent == m;
                string? example = null;
                int hits = 0;
                foreach (int m in moving)
                {
                    double own = Math.Max(_box[m].Volume, 1e-9);
                    bool hit = false;
                    for (int s = 0; s < 7 && !hit; s++)
                    {
                        double time = step.Start + (step.End - step.Start) * s / 8.0;
                        PartPose pm = probe.Evaluate(m, time);
                        Box3 bm = _box[m].Transformed(pm.Q, pm.T);
                        foreach (int k in still)
                        {
                            if (Touch(m, k) || Box3.OverlapVolume(_box[m], _box[k]) > _o.SweepOverlap * own)
                                continue;
                            PartPose pk = probe.Evaluate(k, time);
                            if (Box3.OverlapVolume(bm, _box[k].Transformed(pk.Q, pk.T)) > _o.SweepOverlap * own)
                            {
                                hit = true;
                                example ??= $"{_parts[m].Name} through {_parts[k].Name}";
                                break;
                            }
                        }
                    }

                    if (hit)
                        hits++;
                }

                if (hits > 0)
                    _warnings.Add($"step {step.Id} ({step.Label}): {hits} moving part(s) pass through placed parts, for example {example}");
            }
        }

        /// <summary>
        /// Warns when a piece at its build spot, or the base piece lying before it is raised, overlaps a part
        /// that stands at that time.
        /// </summary>
        private void SpotCheck()
        {
            var probe = Assemble(_lastEnd + _o.EndHold);
            foreach ((int id, int move) in _spotMoves.OrderBy(e => e.Key))
            {
                double time = _steps[move].Start;
                var own = _pieces[id].Parts.ToHashSet();
                var others = Enumerable.Range(0, _n)
                    .Where(k => !own.Contains(k) && _appear.TryGetValue(k, out double a) && a <= time)
                    .Select(k => (Key: k, Box: Posed(probe, k, time)))
                    .ToList();
                int hit = -1, by = -1;
                foreach (int m in _pieces[id].Parts)
                {
                    Box3 at = Posed(probe, m, time);
                    foreach ((int key, Box3 box) in others)
                    {
                        if (Box3.OverlapVolume(at, box) > 0.05 * Math.Max(Math.Min(at.Volume, box.Volume), 1e-9))
                        {
                            hit = key;
                            by = m;
                            break;
                        }
                    }

                    if (hit >= 0)
                        break;
                }

                if (hit >= 0)
                    _warnings.Add($"the build spot of P{id} puts {_parts[by].Name} into {_parts[hit].Name}");
            }
        }

        private Box3 Posed(AssemblyPlan probe, int key, double time)
        {
            PartPose pose = probe.Evaluate(key, time);
            return _box[key].Transformed(pose.Q, pose.T);
        }

        // Scales the times after the lead-in so that the plan lasts the target. The lead-in keeps its length, because it
        // is the short wait before the first part comes in, and a longer plan must not make the empty start longer.
        private double Scale(double target, double duration)
        {
            double lead = Math.Clamp(_o.LeadIn, 0.0, duration);
            if (target <= lead || duration - lead <= 1e-9)
                lead = 0.0;
            double factor = (target - lead) / (duration - lead);
            double Map(double t) => t <= lead ? t : lead + (t - lead) * factor;
            foreach (AssemblyStep step in _steps)
            {
                step.Start = Map(step.Start);
                step.End = Map(step.End);
            }

            foreach (int k in _appear.Keys.ToList())
                _appear[k] = Map(_appear[k]);
            foreach (Dictionary<int, List<AssemblySegment>> tracks in new[] { _partTracks, _pieceTracks })
            {
                foreach (List<AssemblySegment> track in tracks.Values)
                {
                    for (int i = 0; i < track.Count; i++)
                        track[i] = track[i] with { T0 = Map(track[i].T0), T1 = Map(track[i].T1) };
                }
            }

            return Map(duration);
        }

        private AssemblyPlan Assemble(double duration) => new()
        {
            Vehicle = _input.Vehicle,
            PartCount = _n,
            Duration = duration,
            Options = _o,
            Pieces = _pieces.Select(p => new AssemblyPiece
            {
                Id = p.Id,
                Kind = p.Kind,
                Parts = p.Parts.ToList(),
                Spot = _spots.GetValueOrDefault(p.Id, Rigid.Identity),
                Neighbor = p.Neighbor,
                Label = PieceLabel(p),
            }).ToList(),
            Steps = _steps,
            Order = _lines.Select(Entry).ToList(),
            Appear = new Dictionary<int, double>(_appear),
            PartTracks = _partTracks.ToDictionary(e => e.Key, e => e.Value.ToList()),
            PieceTracks = _pieceTracks.Where(e => e.Value.Count > 0).ToDictionary(e => e.Key, e => e.Value.ToList()),
            Warnings = _warnings.ToList(),
        };

        private string PieceLabel(Piece piece)
        {
            int count = piece.Parts.Count;
            int largest = piece.Parts.Where(k => !IsInterior(k)).DefaultIfEmpty(piece.Parts[0])
                .OrderByDescending(k => _box[k].Volume).ThenBy(k => k).First();
            string name = _parts[largest].Name.Length > 0 ? _parts[largest].Name : _parts[largest].TemplateId;
            return count > 1 ? string.Create(CultureInfo.InvariantCulture, $"{name} and {count - 1} more") : name;
        }

        private string Names(IEnumerable<int> keys)
        {
            var counts = new List<(string Name, int Count)>();
            foreach (int k in keys.OrderBy(k => k))
            {
                string name = _parts[k].Name.Length > 0 ? _parts[k].Name : _parts[k].TemplateId;
                int i = counts.FindIndex(c => c.Name == name);
                if (i >= 0)
                    counts[i] = (name, counts[i].Count + 1);
                else
                    counts.Add((name, 1));
            }

            return string.Join(", ", counts.Select(c => c.Count > 1 ? $"{c.Name} x{c.Count}" : c.Name));
        }

        #endregion
    }
}
