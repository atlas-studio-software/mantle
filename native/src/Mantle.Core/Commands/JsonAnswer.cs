using System.Text.Json;

namespace Mantle.Core.Commands;

/// <summary>
/// Reading an answer that may be empty. A command or a helper call that has nothing to say answers yes with no result
/// (<see cref="CommandResult.Success"/>), and <see cref="JsonElement"/>'s own Clone and TryGetProperty both throw on that.
/// Mantle Settings did not open for anyone whose window place was not saved yet because of one such Clone.
/// </summary>
public static class JsonAnswer
{
    /// The answer, safe to keep; an empty one stays empty.
    public static JsonElement Copied(this JsonElement answer) => answer.ValueKind == JsonValueKind.Undefined ? default : answer.Clone();

    /// One member of the answer; false when the answer is no object or has no such member.
    public static bool Has(this JsonElement answer, string name, out JsonElement value)
    {
        value = default;
        return answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty(name, out value);
    }
}
