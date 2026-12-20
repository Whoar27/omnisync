using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

public sealed class FolderWatcherTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly SemaphoreSlim _notices = new(0);
    private readonly FolderWatcher _watcher;

    public FolderWatcherTests() => _watcher = new FolderWatcher(TimeSpan.FromMilliseconds(200), () => _notices.Release());

    public void Dispose()
    {
        _watcher.Dispose();
        _notices.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Several_quick_changes_give_one_notice()
    {
        _watcher.Watch([_temp.Root]);

        _temp.Write("a.txt", "1");
        _temp.Write("sub/b.txt", "2");

        Assert.True(await _notices.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await _notices.WaitAsync(TimeSpan.FromMilliseconds(600)));
    }

    [Fact]
    public async Task Temporary_files_and_removed_folders_are_not_reported()
    {
        _watcher.Watch([_temp.Root]);
        _temp.Write("descarga.1.omnisync-part", "x");
        Assert.False(await _notices.WaitAsync(TimeSpan.FromMilliseconds(600)));

        _watcher.Watch([]);
        _temp.Write("a.txt", "1");

        Assert.False(await _notices.WaitAsync(TimeSpan.FromMilliseconds(600)));
    }
}
