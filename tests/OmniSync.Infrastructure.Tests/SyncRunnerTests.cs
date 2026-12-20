using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Execution;

namespace OmniSync.Infrastructure.Tests;

public sealed class SyncRunnerTests : IDisposable
{
    private readonly Rig _rig = new();
    private readonly SyncRunner _runner;

    public SyncRunnerTests() => _runner = _rig.Runner();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task A_cycle_leaves_both_sides_equal()
    {
        _rig.Write("docs/a.txt", "local");
        _rig.CloudFile("b.txt", "nube");

        var result = await _runner.RunAsync();

        Assert.Empty(result.Skipped);
        Assert.Equal(_rig.CloudState(), _rig.LocalState());
    }

    [Fact]
    public async Task After_an_expired_cursor_nothing_is_deleted()
    {
        _rig.Write("a.txt", "uno");
        var other = _rig.CloudFile("b.txt", "dos");
        await _runner.RunAsync();

        _rig.Cloud.Remove(other.Id);
        _rig.Cloud.ExpireCursor = true;
        await _runner.RunAsync();

        Assert.Equal(["a.txt=uno", "b.txt=dos"], _rig.LocalState());
        Assert.Equal(_rig.LocalState(), _rig.CloudState());
    }

    [Fact]
    public async Task Mass_deletions_wait_for_confirmation()
    {
        for (var i = 0; i < 12; i++)
        {
            _rig.Write($"f{i}.txt", "x" + i);
        }

        await _runner.RunAsync();
        foreach (var file in Directory.GetFiles(_rig.Root))
        {
            File.Delete(file);
        }

        var held = await _runner.RunAsync();
        Assert.Equal(12, held.Plan.HeldDeletions.Count);
        Assert.Equal(12, _rig.Cloud.Nodes.Count);

        await _runner.RunAsync(held.Plan.HeldDeletions.Select(o => o.Base!.RemoteId).ToHashSet());
        Assert.Empty(_rig.Cloud.Nodes);
    }

    [Fact]
    public async Task A_missing_folder_pauses_without_touching_the_cloud()
    {
        _rig.Write("a.txt", "uno");
        await _runner.RunAsync();
        Directory.Delete(_rig.Root, recursive: true);

        var result = await _runner.RunAsync();

        Assert.Equal(PlanStatus.Paused, result.Plan.Status);
        Assert.Single(_rig.Cloud.Nodes);
    }
}
