using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

/// Made-up errors only: what the screen says, what the log gets, and that neither holds .NET's own text.
public class PlatformWordsTests
{
    const string Secret = @"C:\Made\Up\secret.txt";

    public static TheoryData<Exception, string> Screen => new() {
        { new IOException(Secret, unchecked((int)0x80070020)), "another program is using it" },
        { new IOException(Secret, unchecked((int)0x80070070)), "the disk is full" },
        { new IOException(Secret), "the file could not be read or written" },
        { new FileNotFoundException(Secret), "it is not there" },
        { new UnauthorizedAccessException(Secret), "Windows refused access" },
        { new Win32Exception(5, Secret), "Windows refused access" },
        { new COMException(Secret, unchecked((int)0x80070005)), "Windows refused access" },
        { new TimeoutException(Secret), "it took too long" },
        { new TaskCanceledException(Secret), "it was stopped before it finished" },
        { new JsonException(Secret), "it is damaged or not in the form Mantle expects" },
        { new InvalidOperationException(Secret), "something went wrong in Mantle" },
        { new AggregateException(Secret, new FileNotFoundException(Secret)), "it is not there" },
        { new SaidException("the bar is closing"), "the bar is closing" },
        { new AggregateException(new SaidException("the bar is closing")), "the bar is closing" },
    };

    [Theory]
    [MemberData(nameof(Screen))]
    public void The_screen_gets_plain_words_and_never_the_errors_own_text(Exception e, string words)
    {
        Assert.Equal(words, PlatformWords.Why(e));
        Assert.DoesNotContain("Made", PlatformWords.Kind(e) + PlatformWords.Trace(e));
    }

    [Fact]
    public void The_log_gets_the_type_and_the_codes_inner_ones_too()
    {
        Assert.Equal("Win32Exception 0x80004005 (Windows error 5)", PlatformWords.Kind(new Win32Exception(5, Secret)));
        Assert.Equal("InvalidOperationException 0x80131509 < TimeoutException 0x80131505", PlatformWords.Kind(new InvalidOperationException(Secret, new TimeoutException(Secret))));
        Assert.Equal("SaidException: the bar is closing", PlatformWords.Kind(new AggregateException(new SaidException("the bar is closing"))));
        Assert.Equal("no error was given", PlatformWords.Kind(null));
    }

    [Fact]
    public void Words_that_name_something_of_the_users_are_shown_but_not_logged()
    {
        var e = new SaidException("Made Up App is already open") { Named = true };
        Assert.Equal("Made Up App is already open", PlatformWords.Why(e));
        Assert.Equal("SaidException 0x80131509", PlatformWords.Kind(e));
        Assert.Null(PlatformWords.Own(e));
    }

    [Fact]
    public void A_trace_names_the_methods_and_no_file()
    {
        try { throw new InvalidOperationException(Secret); }
        catch (Exception e) {
            string t = PlatformWords.Trace(e);
            Assert.StartsWith("InvalidOperationException 0x80131509 at ", t);
            Assert.Contains(nameof(A_trace_names_the_methods_and_no_file), t);
            Assert.DoesNotContain(".cs", t);
        }
    }

    [Theory]
    [InlineData("An item with the same key\r\n has already been added.", "it says: An item with the same key has already been added.")]
    [InlineData("Exception from HRESULT: 0x800F0902", "it says: Exception from HRESULT: 0x800F0902")]
    [InlineData("", "it gave no text")]
    [InlineData(Secret, "its text may hold a name and was left out")]
    [InlineData("Could not find 'Holiday plans'", "its text may hold a name and was left out")]
    [InlineData("The pc MADEUP-PC did not answer", "its text may hold a name and was left out")]
    public void A_faults_own_text_is_logged_only_when_it_can_name_nothing(string text, string said)
        => Assert.Equal(said, PlatformWords.Harmless(new COMException(text, unchecked((int)0x800F0902)), "Madeup-Pc", "x"));

    [Fact]
    public void A_faults_long_text_is_cut()
        => Assert.Equal("it says: " + new string('a', 200) + "...", PlatformWords.Harmless(new InvalidOperationException(new string('a', 500))));

    [Fact]
    public void A_json_fault_says_its_line_and_never_quotes_the_text()
    {
        var e = Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse("{\n \"a\": Zebra }"));
        Assert.Equal("the fault is on line 2", PlatformWords.JsonAt(e));
    }

    [Fact]
    public void What_the_screen_does_not_say_goes_to_the_log_once_and_our_own_words_do_not()
    {
        var before = PlatformWords.Unsaid;
        var got = new List<string>();
        try {
            PlatformWords.Unsaid = l => { lock (got) if (l.Contains("made-up-place")) got.Add(l); };
            for (int i = 0; i < 3; i++) PlatformWords.Why(new TimeoutException(Secret), "made-up-place");
            PlatformWords.Why(new SaidException("ours"), "made-up-place");
        } finally { PlatformWords.Unsaid = before; }
        Assert.Equal(new[] { "a reason shown in plain words was made-up-place: TimeoutException 0x80131505" }, got);
    }
}
