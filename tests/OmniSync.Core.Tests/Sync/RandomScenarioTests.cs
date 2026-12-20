using OmniSync.Core.Sync;

namespace OmniSync.Core.Tests.Sync;

/// <summary>
/// Genera cambios al azar en los dos lados, ejecuta los planes en memoria hasta que no quede nada
/// y comprueba que ningún contenido nuevo se perdió.
/// </summary>
public class RandomScenarioTests
{
    private sealed record Node(string Id, ItemKind Kind, string Content);

    private sealed class World
    {
        public SortedDictionary<string, Node> Local { get; } = new(StringComparer.OrdinalIgnoreCase);

        public SortedDictionary<string, Node> Remote { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<BaseItem> Base { get; } = [];

        public int NextId { get; set; }

        public SyncSnapshot Snapshot() => new()
        {
            Base = Base.ToList(),
            Local = Local.Select(p => new LocalItem(p.Key, p.Value.Kind, p.Value.Id, Content(p.Value))).ToList(),
            Remote = Remote.Select(p => new RemoteItem(p.Key, p.Value.Kind, p.Value.Id, Content(p.Value))).ToList(),
            LocalComplete = true,
            RemoteComplete = true,
            DeviceName = "PC1",
        };

        private static FileContent? Content(Node node) =>
            node.Kind == ItemKind.File ? new FileContent(node.Content.Length, node.Content) : null;

        public string NewId() => (NextId++).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public void Apply(SyncOperation op)
        {
            // Al confirmar, la base de la operación se sustituye: no puede quedar la anterior.
            if (op.Base is not null && op.Type is OperationType.CreateLocalFolder or OperationType.CreateRemoteFolder
                or OperationType.Upload or OperationType.Download or OperationType.KeepBoth or OperationType.RecordBase)
            {
                Base.Remove(op.Base);
            }

            switch (op.Type)
            {
                case OperationType.CreateLocalFolder:
                    RequireParent(Local, op.Path);
                    Local.Add(op.Path, new Node(NewId(), ItemKind.Folder, ""));
                    Record(op.Path);
                    break;
                case OperationType.CreateRemoteFolder:
                    RequireParent(Remote, op.Path);
                    Remote.Add(op.Path, new Node(NewId(), ItemKind.Folder, ""));
                    Record(op.Path);
                    break;
                case OperationType.Upload:
                    RequireParent(Remote, op.Path);
                    Remote[op.Path] = Remote.TryGetValue(op.Path, out var remote)
                        ? remote with { Content = Local[op.Path].Content }
                        : new Node(NewId(), ItemKind.File, Local[op.Path].Content);
                    Record(op.Path);
                    break;
                case OperationType.Download:
                    RequireParent(Local, op.Path);
                    Local[op.Path] = new Node(NewId(), ItemKind.File, Remote[op.Path].Content);
                    Record(op.Path);
                    break;
                case OperationType.KeepBoth:
                    Local.Add(op.NewPath!, Local[op.Path]);
                    Local[op.Path] = new Node(NewId(), ItemKind.File, Remote[op.Path].Content);
                    Record(op.Path);
                    break;
                case OperationType.MoveLocal:
                    Move(Local, op.Path, op.NewPath!);
                    if (op.Base is not null)
                    {
                        MoveBase(op.Base.Path, op.NewPath!);
                    }

                    break;
                case OperationType.MoveRemote:
                    Move(Remote, op.Path, op.NewPath!);
                    MoveBase(op.Base!.Path, op.NewPath!);
                    break;
                case OperationType.UpdateBasePath:
                    // Solo su propia entrada; cada elemento de dentro tiene su operación.
                    Base.Remove(op.Base!);
                    Base.Add(op.Base! with { Path = op.NewPath! });
                    break;
                case OperationType.RecycleLocal:
                    Recycle(Local, op);
                    break;
                case OperationType.RecycleRemote:
                    Recycle(Remote, op);
                    break;
                case OperationType.RecordBase:
                    Record(op.Path);
                    break;
                case OperationType.ForgetBase:
                    Base.Remove(op.Base!);
                    break;
                default:
                    throw new InvalidOperationException(op.Type.ToString());
            }
        }

        private static void RequireParent(SortedDictionary<string, Node> side, string path)
        {
            var slash = path.LastIndexOf('/');
            Assert.True(slash < 0 || side.ContainsKey(path[..slash]), $"Falta la carpeta de {path}");
        }

        private void Recycle(SortedDictionary<string, Node> side, SyncOperation op)
        {
            // Nunca debe quedar nada dentro de una carpeta que se envía a la papelera.
            Assert.DoesNotContain(side.Keys, k => k.StartsWith(op.Path + "/", StringComparison.OrdinalIgnoreCase));
            Assert.True(side.Remove(op.Path));
            Base.Remove(op.Base!);
        }

        private static void Move(SortedDictionary<string, Node> side, string from, string to)
        {
            RequireParent(side, to);
            var moved = side.Keys
                .Where(k => k == from || k.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var key in moved)
            {
                var node = side[key];
                side.Remove(key);
                side.Add(to + key[from.Length..], node);
            }
        }

        private void MoveBase(string from, string to)
        {
            for (var i = 0; i < Base.Count; i++)
            {
                if (Base[i].Path == from || Base[i].Path.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                {
                    Base[i] = Base[i] with { Path = to + Base[i].Path[from.Length..] };
                }
            }
        }

        public void Record(string path)
        {
            var (l, r) = (Local[path], Remote[path]);
            Base.RemoveAll(b => string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase) || b.RemoteId == r.Id);
            Base.Add(new BaseItem(path, l.Kind, r.Id, l.Id, Content(l)));
        }
    }

    [Fact]
    public void Random_changes_converge_without_losing_new_content()
    {
        for (var seed = 0; seed < 5000; seed++)
        {
            try
            {
                Run(new Random(seed));
            }
            catch (Exception error)
            {
                Assert.Fail($"Semilla {seed}: {error.Message}");
            }
        }
    }

    private static void Run(Random random)
    {
        var world = new World();

        // Estado inicial igual en los dos lados.
        foreach (var (path, kind) in new[] { ("d", ItemKind.Folder), ("d/a", ItemKind.File), ("d/s", ItemKind.Folder), ("d/s/b", ItemKind.File), ("c", ItemKind.File) })
        {
            var node = new Node(world.NewId(), kind, kind == ItemKind.File ? "orig-" + path : "");
            world.Local.Add(path, node);
            world.Remote.Add(path, node);
            world.Record(path);
        }

        var written = new List<(bool Local, string Path, string Content)>();
        var counter = 0;
        for (var i = random.Next(1, 14); i > 0; i--)
        {
            var isLocal = random.Next(2) == 0;
            Mutate(world, isLocal ? world.Local : world.Remote, random, $"nuevo-{counter++}");
        }

        // Debe sobrevivir todo contenido nuevo, y lo original que ningún lado borró ni cambió.
        var originalsOnBothSides = world.Local.Values.Select(n => n.Content)
            .Intersect(world.Remote.Values.Select(n => n.Content))
            .Where(c => c.StartsWith("orig-", StringComparison.Ordinal));
        var mustSurvive = world.Local.Values.Concat(world.Remote.Values)
            .Select(n => n.Content)
            .Where(c => c.StartsWith("nuevo-", StringComparison.Ordinal))
            .Concat(originalsOnBothSides)
            .Distinct()
            .ToList();

        for (var round = 0; ; round++)
        {
            Assert.True(round < 20, "El plan no termina de converger");
            var plan = SyncPlanner.Plan(world.Snapshot());
            Assert.Equal(PlanStatus.Ready, plan.Status);
            if (plan.Operations.Count == 0)
            {
                break;
            }

            foreach (var op in plan.Operations)
            {
                world.Apply(op);
            }
        }

        Assert.Equal(
            world.Local.Select(p => (p.Key, p.Value.Kind, p.Value.Content)),
            world.Remote.Select(p => (p.Key, p.Value.Kind, p.Value.Content)));
        Assert.All(mustSurvive, content => Assert.Contains(world.Local.Values, n => n.Content == content));
    }

    private static void Mutate(World world, SortedDictionary<string, Node> side, Random random, string content)
    {
        var paths = side.Keys.ToList();
        var folders = side.Where(p => p.Value.Kind == ItemKind.Folder).Select(p => p.Key + "/").Append("").ToList();
        var target = folders[random.Next(folders.Count)] + "n" + random.Next(4);
        var path = paths.Count > 0 ? paths[random.Next(paths.Count)] : null;

        switch (random.Next(5))
        {
            case 0 when !side.ContainsKey(target):
                side.Add(target, new Node(world.NewId(), ItemKind.File, content));
                break;
            case 1 when path is not null && side[path].Kind == ItemKind.File:
                // A veces el programa guarda reemplazando el archivo, y cambia el identificador local.
                var replaced = side == world.Local && random.Next(2) == 0;
                side[path] = side[path] with { Content = content, Id = replaced ? world.NewId() : side[path].Id };
                break;
            case 2 when path is not null:
                foreach (var key in paths.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)))
                {
                    side.Remove(key);
                }

                break;
            case 3 when path is not null && !side.ContainsKey(target) && !target.StartsWith(path + "/", StringComparison.Ordinal):
                foreach (var key in paths.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)))
                {
                    var node = side[key];
                    side.Remove(key);
                    side.Add(target + key[path.Length..], node);
                }

                break;
            case 4 when !side.ContainsKey(target):
                side.Add(target, new Node(world.NewId(), ItemKind.Folder, ""));
                break;
        }
    }
}
