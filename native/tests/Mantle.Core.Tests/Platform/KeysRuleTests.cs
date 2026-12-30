using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

public class KeysRuleTests
{
    // 1 the window > 2 the site > 3 the input window > 4 a window inside it;  1 > 5 a child of its own;  9 another window
    static bool Inside(nint outer, nint inner) => (outer, inner) is (1, 2) or (1, 3) or (1, 4) or (1, 5) or (2, 3) or (2, 4) or (3, 4);
    static KeysAt At(nint front, nint input, nint had) => KeysRule.Where(1, front, input, had, Inside);

    [Theory]
    [InlineData(0)]     // no window has the focus
    [InlineData(1)]     // the frame has it
    [InlineData(2)]     // the site round the input window has it
    [InlineData(9)]     // a window that is not in front has it
    public void In_front_with_the_focus_anywhere_XAML_does_not_hear_it_the_keys_are_astray(int had) => Assert.Equal(KeysAt.Astray, At(1, 3, had));

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void On_the_input_window_or_inside_it_they_are_home(int had) => Assert.Equal(KeysAt.Home, At(1, 3, had));

    [Fact]
    public void A_child_that_was_given_them_on_purpose_keeps_them() => Assert.Equal(KeysAt.AnotherChild, At(1, 3, 5));

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Not_in_front_nothing_is_ever_moved(int front)
    {
        foreach (int had in new[] { 0, 1, 2, 3, 5, 9 }) Assert.Equal(KeysAt.AnotherWindow, At(front, 3, had));
    }

    [Fact]
    public void Without_an_input_window_there_is_nowhere_to_send_them() => Assert.Equal(KeysAt.NoInput, At(1, 0, 1));
}
