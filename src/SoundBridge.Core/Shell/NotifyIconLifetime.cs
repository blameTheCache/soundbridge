using SoundBridge.Core.Diagnostics;

namespace SoundBridge.Core.Shell;

/// <summary>What can be asked of the notification area about one icon.</summary>
public enum NotifyIconRequest
{
    Add,
    Modify,
    Delete,
    SetVersion,
}

/// <summary>
/// Keeps one notification-area icon added, up to date and removed.
/// <para>
/// A refused request does not prove anything about the icon. The taskbar can be too busy to answer in time,
/// above all at sign-in, and an add reported as failed may still have happened; adding it a second time is
/// then refused for good. So the icon is always updated first, checked after a failed add, and removed
/// whether or not it was ever seen.
/// </para>
/// </summary>
public sealed class NotifyIconLifetime(Func<NotifyIconRequest, bool> send, ILog? log = null)
{
    private const string Category = "Tray";

    private readonly ILog _log = log ?? NullLog.Instance;
    private bool _versionSet;
    private bool _unconfirmed;

    public bool IsShown { get; private set; }

    /// <summary>The icon is there and reports clicks the way the app reads them. Until then, call <see cref="Show"/> again.</summary>
    public bool IsReady => IsShown && _versionSet;

    /// <summary>Updates the icon, adding it first if needed. False when the notification area did not confirm it.</summary>
    public bool Show()
    {
        var wasShown = IsShown;
        if (send(NotifyIconRequest.Modify))
        {
            if (!wasShown)
            {
                _log.Info(Category, _unconfirmed ? "The tray icon is there after not being confirmed." : "The tray icon was already there.");
            }
        }
        else if (send(NotifyIconRequest.Add))
        {
            _log.Info(Category, wasShown ? "The tray icon had disappeared and was added again." : "The tray icon was added.");
        }
        else if (send(NotifyIconRequest.Modify))
        {
            _log.Warn(Category, "The tray icon is there although the add reported a failure.");
        }
        else
        {
            if (!_unconfirmed)
            {
                _log.Warn(Category, "The tray icon was not confirmed by the taskbar; trying again.");
            }

            _unconfirmed = true;
            IsShown = false;
            return false;
        }

        IsShown = true;
        _unconfirmed = false;
        if (!_versionSet)
        {
            _versionSet = send(NotifyIconRequest.SetVersion);
        }

        return true;
    }

    /// <summary>The taskbar restarted and no longer has the icon.</summary>
    public void Forget()
    {
        IsShown = false;
        _versionSet = false;
    }

    public void Remove()
    {
        var removed = send(NotifyIconRequest.Delete);
        _log.Info(Category, removed ? "The tray icon was removed." : "There was no tray icon to remove, or the taskbar did not answer.");
        Forget();
    }
}
