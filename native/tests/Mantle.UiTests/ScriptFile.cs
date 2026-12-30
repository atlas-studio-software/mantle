using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>The file a visible test run takes its orders from, and the app's answer beside it (<c>.out</c>). Both sides open them
/// whenever they like, so neither may stop the other: an order is put again until Windows takes it, and an answer is read
/// without keeping the app from writing it (an answer it could not write was lost, and the test waited for nothing).</summary>
internal static class ScriptFile
{
    public static void Put(string file, string text, bool forgetAnswer = true)
    {
        string tmp = file + ".tmp";
        Exception? last = null;
        Assert.IsTrue(Host.Until(() =>
        {
            try { if (forgetAnswer) File.Delete(file + ".out"); File.WriteAllText(tmp, text); File.Move(tmp, file, true); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { last = e; return false; }
        }, 10000, 20), "the script file could not be written: " + last?.GetType().Name);
    }

    /// The answer as it stands, or null: none yet, or half written.
    public static JsonObject? Answer(string file)
    {
        try
        {
            using var s = new FileStream(file + ".out", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s);
            return JsonNode.Parse(r.ReadToEnd()) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
