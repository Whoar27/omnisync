using System.Diagnostics;
using System.Text;

namespace OmniSync.Infrastructure.Tests;

/// <summary>Mata de verdad el proceso a mitad de una transferencia y vuelve a arrancar.</summary>
public sealed class PowerCutTests : IDisposable
{
    private readonly Rig _rig = new();
    private readonly TempFolder _temp = new();

    public void Dispose()
    {
        _rig.Dispose();
        _temp.Dispose();
    }

    private async Task KillMidwayAsync(string remoteId, string cloudText)
    {
        _rig.Store.Dispose();
        var signal = _temp.Full("aviso");
        var start = new ProcessStartInfo("dotnet") { CreateNoWindow = true };
        foreach (var argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "OmniSync.CrashHost.dll"),
            _rig.Root, _rig.Database, remoteId, cloudText, signal,
        })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        try
        {
            for (var waited = 0; !File.Exists(signal); waited += 50)
            {
                Assert.False(process.HasExited, "El proceso terminó antes de llegar a la transferencia.");
                Assert.True(waited < 30_000, "El proceso no llegó a la transferencia.");
                await Task.Delay(50);
            }
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        _rig.Reopen();
    }

    [Fact]
    public async Task Killed_while_downloading_keeps_the_old_file_and_finishes_later()
    {
        var file = _rig.CloudFile("a.txt", "versión anterior");
        await _rig.Sync();
        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("versión nueva de la nube"));

        await KillMidwayAsync(file.Id, "versión nueva de la nube");

        Assert.Equal("versión anterior", _rig.Read("a.txt"));
        Assert.Single(_rig.Store.Pending("par"));

        var result = await _rig.Runner().RunAsync();

        Assert.Empty(result.Skipped);
        Assert.Equal(Encoding.UTF8.GetByteCount("versión nueva de la nube") / 2, _rig.Cloud.ResumedAt);
        Assert.Equal(["a.txt=versión nueva de la nube"], _rig.LocalState());
        Assert.Empty(_rig.Store.Pending("par"));
    }

    [Fact]
    public async Task Killed_while_uploading_keeps_the_local_change_and_sends_it_later()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();
        _rig.Write("a.txt", "mi cambio");

        await KillMidwayAsync(file.Id, "base");

        Assert.Equal("mi cambio", _rig.Read("a.txt"));
        await _rig.Runner().RunAsync();
        Assert.Equal(["a.txt=mi cambio"], _rig.CloudState());
        Assert.Equal(_rig.CloudState(), _rig.LocalState());
    }
}
