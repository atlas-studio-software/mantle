using System;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>Between the window (UI thread) and its model (host thread). The model is made at the first open and kept, so the
/// next open draws what it last knew at once, until the feature stops (a game, a restart): its road ends with it (<see cref="Drop"/>); every call goes to the host thread, every new view comes back as one draw.</summary>
internal static class SettingsDesk
{
    static Func<SettingsWindowModel?>? _make;
    static Action<Action>? _post;
    static SettingsWindowModel? _model;
    static volatile WindowView? _view;

    /// App wiring: how the model is made (host thread, at the first open) and how work gets to the host thread.
    public static void Configure(Func<SettingsWindowModel?> make, Action<Action> post) { _make = make; _post = post; }

    /// Raised on the host thread with a new <see cref="View"/>.
    public static event Action? Changed;
    /// The newest finished view; null until the first open.
    public static WindowView? View => _view;

    /// Host thread. Null = the App has not wired it.
    public static SettingsWindowModel? Model()
    {
        if (_model != null || _make?.Invoke() is not { } m) return _model;
        _model = m;
        _view = m.View;
        m.Changed += () => { _view = m.View; Changed?.Invoke(); };
        return m;
    }

    /// Host thread: the feature stops. The page that shows is left (a search or a microphone test ends) and the next open makes
    /// a new model over the new run's road.
    public static void Drop()
    {
        var m = _model;
        (_model, _view) = (null, null);
        m?.Dispose();
        _view = null;   // leaving drew once more
    }

    /// From the UI thread: done on the host thread, in order.
    public static void Do(Action<SettingsWindowModel> act) => _post?.Invoke(() => { if (_model is { } m) act(m); });
}
