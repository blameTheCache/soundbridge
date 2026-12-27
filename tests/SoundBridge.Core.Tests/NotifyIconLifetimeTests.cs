using SoundBridge.Core.Shell;

namespace SoundBridge.Core.Tests;

public sealed class NotifyIconLifetimeTests
{
    [Fact]
    public void Adds_the_icon_and_opts_into_the_new_behaviour_once()
    {
        var shell = new FakeShell();
        var icon = new NotifyIconLifetime(shell.Send);

        Assert.True(icon.Show());
        Assert.True(icon.Show());

        Assert.True(shell.HasIcon);
        Assert.Equal(1, shell.VersionsSet);
    }

    [Fact]
    public void Adopts_an_icon_whose_add_reported_failure_but_happened()
    {
        // At sign-in the taskbar can be too busy to answer in time: the add returns false, the icon appears.
        var shell = new FakeShell { LoseNextAddReply = true };
        var icon = new NotifyIconLifetime(shell.Send);

        Assert.True(icon.Show());

        Assert.True(icon.IsShown);
        Assert.Equal(1, shell.VersionsSet);
    }

    [Fact]
    public void Picks_the_icon_up_again_after_the_taskbar_stops_answering()
    {
        var shell = new FakeShell { LoseNextAddReply = true, Busy = true };
        var icon = new NotifyIconLifetime(shell.Send);
        Assert.False(icon.Show());

        shell.Busy = false;

        Assert.True(icon.Show());
        Assert.Equal(1, shell.VersionsSet);
    }

    [Fact]
    public void Removes_an_icon_it_never_saw_confirmed()
    {
        var shell = new FakeShell { LoseNextAddReply = true, Busy = true };
        var icon = new NotifyIconLifetime(shell.Send);
        icon.Show();
        shell.Busy = false;

        icon.Remove();

        Assert.False(shell.HasIcon);
    }

    [Fact]
    public void Adds_the_icon_again_after_the_taskbar_restarts()
    {
        var shell = new FakeShell();
        var icon = new NotifyIconLifetime(shell.Send);
        icon.Show();

        shell.HasIcon = false;
        icon.Forget();

        Assert.True(icon.Show());
        Assert.True(shell.HasIcon);
        Assert.Equal(2, shell.VersionsSet);
    }

    [Fact]
    public void Is_not_ready_until_the_taskbar_takes_the_version()
    {
        var shell = new FakeShell { RefuseVersion = true };
        var icon = new NotifyIconLifetime(shell.Send);
        icon.Show();
        Assert.True(icon.IsShown);
        Assert.False(icon.IsReady);

        shell.RefuseVersion = false;
        icon.Show();

        Assert.True(icon.IsReady);
    }

    [Fact]
    public void Logs_an_icon_it_found_after_a_failed_add()
    {
        var log = new RecordingLog();
        var icon = new NotifyIconLifetime(new FakeShell { LoseNextAddReply = true }.Send, log);

        icon.Show();

        Assert.Contains(log.Lines, line => line.Contains("although the add reported a failure"));
    }

    [Fact]
    public void Logs_an_unconfirmed_icon_once_and_then_the_recovery()
    {
        var log = new RecordingLog();
        var shell = new FakeShell { LoseNextAddReply = true, Busy = true };
        var icon = new NotifyIconLifetime(shell.Send, log);
        icon.Show();
        icon.Show();
        Assert.Single(log.Lines, line => line.Contains("not confirmed"));

        shell.Busy = false;
        icon.Show();

        Assert.Contains(log.Lines, line => line.Contains("after not being confirmed"));
    }

    /// <summary>Behaves as Shell_NotifyIcon does: one icon per owner, and a second add is refused.</summary>
    private sealed class FakeShell
    {
        public bool HasIcon { get; set; }

        public int VersionsSet { get; private set; }

        /// <summary>The next add happens, but the caller is told it failed.</summary>
        public bool LoseNextAddReply { get; set; }

        /// <summary>Every call except the add times out and does nothing.</summary>
        public bool Busy { get; set; }

        public bool RefuseVersion { get; set; }

        public bool Send(NotifyIconRequest request)
        {
            if (request == NotifyIconRequest.Add)
            {
                if (HasIcon)
                {
                    return false;
                }

                HasIcon = true;
                var lost = LoseNextAddReply;
                LoseNextAddReply = false;
                return !lost;
            }

            if (Busy || !HasIcon || (RefuseVersion && request == NotifyIconRequest.SetVersion))
            {
                return false;
            }

            if (request == NotifyIconRequest.SetVersion)
            {
                VersionsSet++;
            }
            else if (request == NotifyIconRequest.Delete)
            {
                HasIcon = false;
            }

            return true;
        }
    }
}
