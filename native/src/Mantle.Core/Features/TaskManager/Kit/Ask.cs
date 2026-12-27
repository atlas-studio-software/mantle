using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>A question over the page: words, one yes, one no. Cancel has the keys until the person moves them.</summary>
public sealed record Question(string Title, string? Text = null)
{
    public string Ok { get; init; } = "OK";
    public string Cancel { get; init; } = "Cancel";
    /// The yes button is red.
    public bool Danger { get; init; }
    /// A tick that has to be set before yes works: "Abandon unsaved data and shut down."
    public string? Check { get; init; }
    /// A tick that is only told back: "Don't ask me again".
    public string? Option { get; init; }
    public double Width { get; init; } = 460;
    /// Something of its own between the words and the buttons.
    public AskBody? Body { get; init; }
}

/// <summary>What the person said. <paramref name="Button"/> is the one pressed: "ok", "cancel" or the body's own.</summary>
public sealed record AskAnswer(bool Yes, bool Option = false, string Button = "ok");

public sealed record AskButton(string Id, string Label)
{
    /// Enter presses it.
    public bool Primary { get; init; }
    public bool Danger { get; init; }
    public bool Off { get; init; }
}

/// <summary>A question with more in it than words: a list to tick, a tree, a box to type in.</summary>
public abstract class AskBody
{
    /// The buttons, or what they can do, changed.
    public event Action? Changed;
    protected void Redraw() => Changed?.Invoke();
    /// The buttons, left to right. Null = the question's yes and no.
    public virtual IReadOnlyList<AskButton>? Buttons => null;
    /// False = yes is greyed.
    public virtual bool Ready => true;
    /// What has the keys at first: a button's id, or "body".
    public virtual string Focus => "cancel";
    /// A button other than cancel was pressed. True = close.
    public virtual ValueTask<bool> PressAsync(string button) => new(true);
    /// The heading and the words while it is at work, in place of the question's own. Null = the question's.
    public virtual string? Title => null;
    public virtual string? Text => null;
    /// The question is over, whichever way.
    public virtual void Closed() { }
}

/// <summary>The question on screen.</summary>
public sealed class OpenAsk
{
    private readonly AskQueue _queue;
    internal readonly TaskCompletionSource<AskAnswer> Said = new();

    internal OpenAsk(AskQueue queue, Question question)
    {
        _queue = queue;
        Question = question;
        if (question.Body is { } b) b.Changed += _queue.Tell;
    }

    public Question Question { get; }
    public bool Ticked { get; private set; }
    public bool OptionOn { get; private set; }
    /// A button is at work: the others wait.
    public bool Busy { get; private set; }

    public string Focus => Question.Body?.Focus ?? "cancel";
    public string Title => Question.Body?.Title ?? Question.Title;
    public string Text => Question.Body?.Text ?? Question.Text;

    public IReadOnlyList<AskButton> Buttons => Question.Body?.Buttons ?? new[]
    {
        new AskButton("ok", Question.Ok)
        {
            Primary = true, Danger = Question.Danger,
            Off = Busy || (Question.Check is not null && !Ticked) || Question.Body?.Ready == false,
        },
        new AskButton("cancel", Question.Cancel),
    };

    public void Tick(bool on) { Ticked = on; _queue.Tell(); }
    public void SetOption(bool on) { OptionOn = on; _queue.Tell(); }

    /// Enter: the button that has the keys, else the one it stands for.
    public ValueTask EnterAsync(string? focused = null)
    {
        if (focused is { Length: > 0 }) return PressAsync(focused);
        foreach (var b in Buttons) if (b.Primary) return PressAsync(b.Id);
        return default;
    }

    public async ValueTask PressAsync(string button)
    {
        if (button == "cancel") { Cancel(); return; }
        AskButton? hit = null;
        foreach (var b in Buttons) if (b.Id == button) hit = b;
        if (hit is null || hit.Off || Busy || Said.Task.IsCompleted) return;
        if (Question.Body is { } body)
        {
            Busy = true;
            _queue.Tell();
            bool close;
            try { close = await body.PressAsync(button).ConfigureAwait(true); }
            finally { Busy = false; }
            if (!close) { _queue.Tell(); return; }
        }
        End(new AskAnswer(true, OptionOn, button));
    }

    /// Esc, the X, the Cancel button.
    public void Cancel() => End(new AskAnswer(false, OptionOn, "cancel"));

    internal void End(AskAnswer a)
    {
        if (Said.Task.IsCompleted) return;
        if (Question.Body is { } b) { b.Changed -= _queue.Tell; b.Closed(); }
        _queue.Done(this);
        Said.TrySetResult(a);
    }
}

/// <summary>One question at a time; the next one waits its turn.</summary>
public sealed class AskQueue
{
    private readonly Queue<OpenAsk> _waiting = new();

    public OpenAsk? Now { get; private set; }
    public event Action? Changed;
    internal void Tell() => Changed?.Invoke();

    public Task<AskAnswer> AskAsync(Question question)
    {
        var ask = new OpenAsk(this, question);
        if (Now is null) { Now = ask; Tell(); } else _waiting.Enqueue(ask);
        return ask.Said.Task;
    }

    internal void Done(OpenAsk ask)
    {
        if (Now != ask) return;
        Now = _waiting.Count > 0 ? _waiting.Dequeue() : null;
        Tell();
    }

    /// The window went away: every question is answered with no.
    public void CancelAll()
    {
        while (_waiting.Count > 0)
        {
            var w = _waiting.Dequeue();
            w.End(new AskAnswer(false, false, "cancel"));
        }
        Now?.Cancel();
    }
}

/// <summary>"Select columns": a tick per column. Nothing changes until OK.</summary>
public sealed class ColumnsBody : AskBody
{
    private readonly HashSet<string> _on = new(StringComparer.Ordinal);

    public ColumnsBody(IReadOnlyList<(string Id, string Title, bool Shown)> columns)
    {
        Columns = columns;
        foreach (var c in columns) if (c.Shown) _on.Add(c.Id);
    }

    public IReadOnlyList<(string Id, string Title, bool Shown)> Columns { get; }
    public IReadOnlySet<string> On => _on;
    public bool IsOn(string id) => _on.Contains(id);
    public void Set(string id, bool on) { if (on ? _on.Add(id) : _on.Remove(id)) Redraw(); }
    public override string Focus => "body";
}
