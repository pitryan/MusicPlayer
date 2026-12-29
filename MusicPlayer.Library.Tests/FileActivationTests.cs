using MusicPlayer.Services;

namespace MusicPlayer.Library.Tests;

public sealed class FileActivationTests
{
    [Fact]
    public void LaunchWithoutFilesDoesNotInterruptRestoreOrReplaceInitialSelection()
    {
        var activation = new FileActivation();
        activation.Redirect([]);

        Assert.False(activation.RestoreToken.IsCancellationRequested);
        Assert.Equal(["first.wav"], activation.Attach(["first.wav"], _ => Assert.Fail()));
    }

    [Fact]
    public void LatestSelectionBeforeWindowIsReadyWinsAndCancelsRestore()
    {
        var activation = new FileActivation();
        var token = activation.RestoreToken;
        activation.Redirect(["second.wav"]);
        activation.Redirect(["a.flac", "b.flac"]);
        activation.Redirect([]);

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(["a.flac", "b.flac"], activation.Attach(["first.wav"], _ => Assert.Fail()));
    }

    [Fact]
    public void ReadyWindowReceivesEachActivationIncludingBringToFront()
    {
        var activation = new FileActivation();
        var received = new List<IReadOnlyList<string>>();
        Assert.Empty(activation.Attach([], received.Add));
        activation.Redirect(["open.flac"]);
        activation.Redirect([]);

        Assert.False(activation.RestoreToken.IsCancellationRequested);
        Assert.Collection(received, files => Assert.Equal(["open.flac"], files), files => Assert.Empty(files));
    }

    [Fact]
    public async Task RedirectDuringHandoffReachesExactlyOneDestination()
    {
        var activation = new FileActivation();
        var forwarded = new List<string>();
        var redirect = Task.Run(() => activation.Redirect(["new.wav"]));
        var initial = activation.Attach([], forwarded.AddRange);
        await redirect;

        Assert.Equal("new.wav", Assert.Single(initial.Concat(forwarded)));
    }
}
