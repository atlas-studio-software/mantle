using System;

namespace Mantle.Core.Features.Launcher;

/// <summary>
/// What an open starts with (launcher.js onVisible, onOpen, hideAfterAction; LAU-007, 009, 010, 058..060). Times are a
/// monotonic clock in ms. Closed without doing anything, the text comes back for <see cref="KeepMs"/>, selected; after an
/// action, or later than that, the box is empty. An open that brings its own mode and text wins over both.
/// </summary>
public sealed class LauncherMemory
{
    public const long KeepMs = 90_000, PendingMs = 2_000;
    public const string Apps = "apps", Search = "search", Run = "run", Quick = "quick";

    public sealed record Start(string Mode, string Query, bool Kept);

    long? _closedAt;
    bool _clearNext;
    string _closedMode = Apps, _closedQuery = "";
    (string Mode, string? Query, long At)? _pending;

    /// An action went through: the next open starts clean.
    public void Acted() => _clearNext = true;
    /// Typing again after an action (it failed, or was a dry run) makes the text worth keeping again.
    public void Typed() => _clearNext = false;

    public void Closed(string mode, string query, long now) { _closedAt = now; _closedMode = mode; _closedQuery = query; }

    /// The mode and text the next open is to start in. Dropped when that open does not come within two seconds (LAU-010).
    public void Pend(string mode, string? query, long now) => _pending = (mode, query, now);

    public Start Open(long now)
    {
        var p = _pending is { } q && now - q.At <= PendingMs ? _pending : null;
        _pending = null;
        bool own = _closedMode is Apps or Search;                           // Run and Quick links keep nothing (LAU-059)
        bool keep = _closedAt is { } at && now - at < KeepMs && !_clearNext && own && _closedQuery.Length > 0;   // no text, no mode to keep either
        _clearNext = false;
        if (p is { } o) return new(o.Mode, o.Query ?? "", false);
        return keep ? new(_closedMode, _closedQuery, true) : new(Apps, "", false);
    }
}
