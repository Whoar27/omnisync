using OmniSync.Core.Sync;
using static OmniSync.Core.Tests.Sync.Make;

namespace OmniSync.Core.Tests.Sync;

internal static class Make
{
    public static FileContent C(string text) => new(text.Length, text);

    public static BaseItem B(string path, string content = "v1", string? id = null) =>
        new(path, ItemKind.File, "r:" + (id ?? path), "l:" + (id ?? path), C(content));

    public static LocalItem L(string path, string content = "v1", string? id = null) =>
        new(path, ItemKind.File, "l:" + (id ?? path), C(content));

    public static RemoteItem R(string path, string content = "v1", string? id = null) =>
        new(path, ItemKind.File, "r:" + (id ?? path), C(content));

    public static BaseItem BDir(string path) => new(path, ItemKind.Folder, "r:" + path, "l:" + path);

    public static LocalItem LDir(string path, string? id = null) => new(path, ItemKind.Folder, "l:" + (id ?? path));

    public static RemoteItem RDir(string path, string? id = null) => new(path, ItemKind.Folder, "r:" + (id ?? path));

    public static SyncSnapshot Snapshot(BaseItem[]? @base = null, LocalItem[]? local = null, RemoteItem[]? remote = null) => new()
    {
        Base = @base ?? [],
        Local = local ?? [],
        Remote = remote ?? [],
        LocalComplete = true,
        RemoteComplete = true,
        DeviceName = "PC1",
    };

    public static string[] Describe(IEnumerable<SyncOperation> operations) => operations
        .Select(o => o.NewPath is null ? $"{o.Type} {o.Path}" : $"{o.Type} {o.Path} -> {o.NewPath}")
        .ToArray();
}

public class ThreeWayTableTests
{
    private static string[] Run(BaseItem[]? b = null, LocalItem[]? l = null, RemoteItem[]? r = null) =>
        Describe(SyncPlanner.Plan(Snapshot(b, l, r)).Operations);

    [Fact]
    public void Nothing_changed() => Assert.Empty(Run([B("a")], [L("a")], [R("a")]));

    [Fact]
    public void Local_change_is_uploaded() => Assert.Equal(["Upload a"], Run([B("a")], [L("a", "v2")], [R("a")]));

    [Fact]
    public void Remote_change_is_downloaded() => Assert.Equal(["Download a"], Run([B("a")], [L("a")], [R("a", "v2")]));

    [Fact]
    public void Same_change_on_both_sides_only_updates_base() =>
        Assert.Equal(["RecordBase a"], Run([B("a")], [L("a", "v2")], [R("a", "v2")]));

    [Fact]
    public void Different_changes_keep_both() =>
        Assert.Equal(["KeepBoth a.txt -> a-PC1.txt"], Run([B("a.txt")], [L("a.txt", "v2")], [R("a.txt", "v3")]));

    [Fact]
    public void Local_delete_goes_to_cloud_recycle_bin() =>
        Assert.Equal(["RecycleRemote a"], Run([B("a")], [], [R("a")]));

    [Fact]
    public void Remote_delete_goes_to_windows_recycle_bin() =>
        Assert.Equal(["RecycleLocal a"], Run([B("a")], [L("a")], []));

    [Fact]
    public void Remote_change_beats_local_delete() => Assert.Equal(["Download a"], Run([B("a")], [], [R("a", "v2")]));

    [Fact]
    public void Local_change_beats_remote_delete() => Assert.Equal(["Upload a"], Run([B("a")], [L("a", "v2")], []));

    [Fact]
    public void New_on_both_sides_with_different_content_keeps_both() =>
        Assert.Equal(["KeepBoth a -> a-PC1"], Run(l: [L("a", "x")], r: [R("a", "y")]));

    [Fact]
    public void Gone_on_both_sides_is_forgotten() => Assert.Equal(["ForgetBase a"], Run([B("a")]));

    [Fact]
    public void Local_rename_moves_in_the_cloud() =>
        Assert.Equal(["MoveRemote a -> b"], Run([B("a")], [L("b", id: "a")], [R("a")]));

    [Fact]
    public void Remote_rename_moves_locally() =>
        Assert.Equal(["MoveLocal a -> b"], Run([B("a")], [L("a")], [R("b", id: "a")]));

    [Fact]
    public void Saving_by_replacing_the_file_is_a_change_not_a_delete() =>
        Assert.Equal(["Upload a"], Run([B("a")], [L("a", "v2", id: "nuevo")], [R("a")]));

    [Fact]
    public void Conflict_copy_never_reuses_an_existing_name() =>
        Assert.Contains("KeepBoth a.txt -> a-PC1-2.txt", Run(
            [B("a.txt")],
            [L("a.txt", "v2"), L("a-PC1.txt", "otro")],
            [R("a.txt", "v3")]));
}

public class SafetyTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(50, true)]
    public void Deletions_of_earlier_rounds_count_towards_the_limit(int already, bool held)
    {
        var plan = SyncPlanner.Plan(Snapshot([B("a")], [], [R("a")]) with
        {
            DeletedThisCycle = already,
            BaseCountAtCycleStart = already + 1,
        });

        Assert.Equal(held ? 1 : 0, plan.HeldDeletions.Count);
    }

    [Fact]
    public void Excluded_paths_are_not_seen_as_deleted()
    {
        var plan = SyncPlanner.Plan(Snapshot([BDir("d"), B("d/a")], [LDir("d")], [RDir("d"), R("d/a")]) with
        {
            ExcludedPaths = new HashSet<string> { "d/a" },
        });

        Assert.Empty(plan.Operations);
    }

    [Fact]
    public void A_folder_holding_an_excluded_item_is_not_recycled()
    {
        var plan = SyncPlanner.Plan(Snapshot([BDir("d")], [LDir("d")], []) with
        {
            ExcludedPaths = new HashSet<string> { "d/enlace" },
        });

        Assert.Empty(plan.Operations);
    }

    [Fact]
    public void Temporary_and_system_files_are_ignored_on_both_sides()
    {
        var plan = SyncPlanner.Plan(Snapshot(local: [L("~$informe.docx"), L("x.tmp")], remote: [R("desktop.ini")]));

        Assert.Empty(plan.Operations);
    }

    [Fact]
    public void Moving_a_file_into_a_folder_deleted_in_the_cloud_restores_the_folder()
    {
        var plan = SyncPlanner.Plan(Snapshot(
            [BDir("d"), B("c")],
            [LDir("d"), L("d/c", id: "c")],
            [R("c")]));

        Assert.Equal(["CreateRemoteFolder d", "MoveRemote c -> d/c"], Describe(plan.Operations));
    }

    [Fact]
    public void A_file_and_a_folder_with_the_same_name_are_both_kept()
    {
        var plan = SyncPlanner.Plan(Snapshot(local: [L("x")], remote: [RDir("x")]));

        Assert.Equal(["MoveLocal x -> x-PC1"], Describe(plan.Operations));
    }

    [Fact]
    public void Renaming_onto_a_name_created_in_the_cloud_keeps_both()
    {
        var plan = SyncPlanner.Plan(Snapshot(
            [B("a")],
            [L("b", id: "a")],
            [R("a"), R("b", "otro")]));

        Assert.Equal(["MoveLocal b -> b-PC1"], Describe(plan.Operations));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void An_incomplete_listing_never_deletes(bool localComplete, bool remoteComplete)
    {
        var plan = SyncPlanner.Plan(Snapshot([B("a")]) with { LocalComplete = localComplete, RemoteComplete = remoteComplete });

        Assert.Equal(PlanStatus.Paused, plan.Status);
        Assert.Empty(plan.Operations);
    }

    [Fact]
    public void An_untrusted_database_never_deletes()
    {
        var plan = SyncPlanner.Plan(Snapshot([B("a")], [], [R("a")]) with { BaseTrusted = false });

        Assert.Equal(["Download a"], Describe(plan.Operations));
    }

    [Fact]
    public void An_unreadable_file_is_left_alone()
    {
        var plan = SyncPlanner.Plan(Snapshot([B("a")], [L("a") with { Content = null }], []));

        Assert.Empty(plan.Operations);
        Assert.Single(plan.Issues);
    }

    [Fact]
    public void Deleting_a_folder_does_not_take_new_cloud_files_with_it()
    {
        var plan = SyncPlanner.Plan(Snapshot(
            [BDir("d"), B("d/old")],
            [],
            [RDir("d"), R("d/old"), R("d/new")]));

        Assert.Equal(["CreateLocalFolder d", "Download d/new", "RecycleRemote d/old"], Describe(plan.Operations));
    }

    [Fact]
    public void Deleting_a_folder_does_not_take_new_local_files_with_it()
    {
        var plan = SyncPlanner.Plan(Snapshot([BDir("d")], [LDir("d"), L("d/new")], []));

        Assert.Equal(["CreateRemoteFolder d", "Upload d/new"], Describe(plan.Operations));
    }

    [Fact]
    public void A_folder_with_an_unreadable_file_is_not_recycled()
    {
        var plan = SyncPlanner.Plan(Snapshot(
            [BDir("d"), B("d/a")],
            [LDir("d"), L("d/a") with { Content = null }],
            []));

        Assert.Empty(plan.Operations);
    }

    [Fact]
    public void A_folder_deleted_with_its_contents_is_recycled_children_first()
    {
        var plan = SyncPlanner.Plan(Snapshot([BDir("d"), B("d/a")], [], [RDir("d"), R("d/a")]));

        Assert.Equal(["RecycleRemote d/a", "RecycleRemote d"], Describe(plan.Operations));
    }

    [Fact]
    public void A_folder_rename_moves_only_the_folder()
    {
        var plan = SyncPlanner.Plan(Snapshot(
            [BDir("d"), B("d/a", id: "a")],
            [LDir("e", id: "d"), L("e/a", id: "a")],
            [RDir("d"), R("d/a", id: "a")]));

        Assert.Equal(["MoveRemote d -> e"], Describe(plan.Operations));
    }

    [Theory]
    [InlineData(10, 10, true)]
    [InlineData(9, 9, false)]
    [InlineData(10, 100, false)]
    [InlineData(51, 1000, true)]
    public void Mass_deletions_wait_for_confirmation(int deleted, int total, bool held)
    {
        var names = Enumerable.Range(0, total).Select(i => $"f{i}").ToArray();
        var snapshot = Snapshot(
            names.Select(n => B(n)).ToArray(),
            names.Skip(deleted).Select(n => L(n)).ToArray(),
            names.Select(n => R(n)).ToArray());

        var plan = SyncPlanner.Plan(snapshot);
        Assert.Equal(held ? deleted : 0, plan.HeldDeletions.Count);
        Assert.Equal(held ? 0 : deleted, plan.Operations.Count);

        var approved = snapshot with { ApprovedDeletions = names.Select(n => "r:" + n).ToHashSet() };
        Assert.Equal(deleted, SyncPlanner.Plan(approved).Operations.Count);
    }

    [Theory]
    [InlineData("a", "A")]
    [InlineData("a", "a")]
    public void Names_that_collide_pause_the_pair(string first, string second)
    {
        var plan = SyncPlanner.Plan(Snapshot(remote: [R(first, id: "1"), R(second, id: "2")]));

        Assert.Equal(PlanStatus.Paused, plan.Status);
    }

    [Theory]
    [InlineData("../fuera")]
    [InlineData("C:/Windows/x")]
    [InlineData("/x")]
    [InlineData("a\\b")]
    public void Paths_that_escape_the_folder_pause_the_pair(string path)
    {
        var plan = SyncPlanner.Plan(Snapshot(remote: [R(path)]));

        Assert.Equal(PlanStatus.Paused, plan.Status);
    }
}
