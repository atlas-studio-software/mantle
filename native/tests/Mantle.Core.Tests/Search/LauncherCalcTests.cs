using System;
using System.Diagnostics;
using System.Linq;
using Mantle.Core.Features.Search;
using Xunit;

namespace Mantle.Core.Tests.Search;

/// <summary>The calculator row against Electron's own answers (CalcGolden.g.cs) and the cases of lib/launcher-search.test.js.</summary>
public sealed class LauncherCalcTests
{
    static string Same(CalcGolden.Case c)
    {
        var r = LauncherCalc.Evaluate(c.Query);
        CalcResult? want = c.Row ? new CalcResult(c.Expr, c.Text, c.Plain, c.Error, c.Trig) : null;
        return Equals(want, r) ? "" : "\"" + c.Query + "\": Electron " + (want?.ToString() ?? "null") + ", native " + (r?.ToString() ?? "null");
    }
    static void All(Func<CalcGolden.Case, bool> which, int atLeast)
    {
        var cases = CalcGolden.Cases.Where(which).ToArray();
        Assert.True(cases.Length >= atLeast, "only " + cases.Length + " cases");
        Assert.Equal("", string.Join("\n", cases.Select(Same).Where(x => x.Length > 0)));
    }

    /// LAU-087: every operator, symbol, function and constant gives Electron's answer, digit for digit.
    [Fact] public void AnswersMatchElectron() => All(c => c.Row && c.Error == null, 100);

    /// LAU-088: a bare number, half-typed input, dates, words and code give no row.
    [Fact] public void NotACalculationIsNoRow() => All(c => !c.Row, 80);

    /// LAU-089: a calculation with no answer keeps its expression and says why.
    [Fact] public void NoAnswerSaysWhy()
    {
        All(c => c.Error != null, 20);
        Assert.Equal(new CalcResult("1/0", null, null, "cannot divide by zero", false), LauncherCalc.Evaluate("1/0"));
        Assert.Equal("cannot take a remainder by zero", LauncherCalc.Evaluate("5 mod 0")!.Error);
        Assert.Equal("that has no real-number answer", LauncherCalc.Evaluate("sqrt(-1)")!.Error);
        Assert.Equal("the answer is too large to show", LauncherCalc.Evaluate("171!")!.Error);
        Assert.Equal("factorial needs a whole number that is not negative", LauncherCalc.Evaluate("2.5!")!.Error);
        Assert.Equal("pow() takes 2 numbers, not 1", LauncherCalc.Evaluate("pow(2)")!.Error);
        Assert.Equal("sqrt() takes 1 number, not 2", LauncherCalc.Evaluate("sqrt(1,2)")!.Error);
    }

    /// LAU-086: what is shown is grouped, what is copied is not; 12 digits; exponent form; a real minus; radians are flagged.
    [Fact] public void ShownAndCopiedForms()
    {
        Assert.Equal(new CalcResult("1234567*10", "12,345,670", "12345670", null, false), LauncherCalc.Evaluate("1234567*10"));
        Assert.Equal("0.3", LauncherCalc.Evaluate("0.1+0.2")!.Plain);
        Assert.Equal("0", LauncherCalc.Evaluate("-1*0")!.Plain);
        Assert.Equal("1 × 10^20", LauncherCalc.Evaluate("10^20*1")!.Text);
        Assert.Equal("1 × 10^-7", LauncherCalc.Evaluate("1/10^7")!.Text);
        Assert.Equal("−1 × 10^20", LauncherCalc.Evaluate("-10^20")!.Text);
        Assert.Equal("−15", LauncherCalc.Evaluate("-5*3")!.Text);
        Assert.Equal("-15", LauncherCalc.Evaluate("-5*3")!.Plain);
        Assert.Equal("0.333333333333", LauncherCalc.Evaluate("1/3")!.Text);
        Assert.True(LauncherCalc.Evaluate("sin(1)+0")!.Trig);
        Assert.False(LauncherCalc.Evaluate("1+1")!.Trig);
        Assert.Null(LauncherCalc.Evaluate(null));
    }

    /// The calculator's half of "is this a file name?": sums, failed ones included, never go to the file index; names do.
    [Theory]
    [InlineData("2+2", true)]
    [InlineData("5/0", true)]
    [InlineData("12 * (3 + 4)", true)]
    [InlineData("50% of 80", true)]
    [InlineData("2024", false)]
    [InlineData("budget 2026", false)]
    [InlineData("notes.txt", false)]
    [InlineData("", false)]
    public void OnlyArithmeticCountsAsACalculation(string typed, bool isCalc)      // LAU-091
        => Assert.Equal(isCalc, LauncherCalc.Evaluate(typed) != null);

    /// It runs on every keystroke: Electron's own bound, 0.2 ms each.
    [Fact] public void FastEnoughForEveryKeystroke()
    {
        LauncherCalc.Evaluate("1+1");
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 2000; i++) LauncherCalc.Evaluate("(12.5*4 + sqrt(81)) / 3 - 2^5 % 7");
        Assert.True(sw.Elapsed.TotalMilliseconds / 2000 < 0.2, sw.Elapsed.TotalMilliseconds / 2000 + " ms each");
    }
}
