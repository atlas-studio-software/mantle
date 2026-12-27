using System;
using System.IO;

namespace Mantle.Core.Platform;

/// <summary>
/// An exception whose words Mantle wrote itself: plain, and made of nothing but our own text, counts and states.
/// Only these may be shown or logged as they are (<see cref="PlatformWords.Why"/>, <see cref="PlatformWords.Kind"/>);
/// every other exception's text comes from .NET or Windows and may hold a path, a title or a name.
/// </summary>
public interface ISaid
{
    /// The words name something of the user's (an app, a chord): fine on screen, never in the log.
    bool Named => false;

    /// What the log gets instead of the words; null: the words themselves, or only the kind when they are <see cref="Named"/>.
    string? LogWords => null;
}

/// Mantle's own reason where .NET would throw an InvalidOperationException.
public sealed class SaidException : InvalidOperationException, ISaid
{
    public SaidException(string words, Exception? inner = null) : base(words, inner) { }
    public bool Named { get; init; }
}

/// Mantle's own reason for a file that could not be read or written.
public sealed class SaidIOException : IOException, ISaid
{
    public SaidIOException(string words, Exception? inner = null) : base(words, inner) { }
    public bool Named { get; init; }
}

/// Mantle's own reason for refusing what it was sent.
public sealed class SaidArgumentException : ArgumentException, ISaid
{
    public SaidArgumentException(string words) : base(words) { }
    public bool Named { get; init; }
}
