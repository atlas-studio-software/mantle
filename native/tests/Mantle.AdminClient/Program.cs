using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager.Helper;

// MantleNative <checkout> setup | remove | end <pid> <created> [yes]
// One line of JSON on stdout: {ok, reason, ...the helper's own answer}. See Mantle.AdminClient.csproj.

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
{
    Console.Error.WriteLine("only on GitHub's own runner: this one sets up a real administrator helper");
    return 3;
}
if (args.Length < 2) { Console.Error.WriteLine("usage: MantleNative <checkout> setup | remove | end <pid> <created> [yes]"); return 2; }

var helper = AdminHelper.ForWindows(HostClock.Inline(), Console.Error.WriteLine, args[0]);
JsonObject said;
if (args[1] == "end")
{
    var ask = new JsonObject { ["pid"] = int.Parse(args[2], CultureInfo.InvariantCulture), ["created"] = args[3], ["force"] = true };
    if (args.Length > 4) ask["confirmed"] = true;
    var r = await helper.RunAsync("taskmgr.endpid", ask, TimeSpan.FromSeconds(30));
    said = r.Ok ? JsonNode.Parse(r.Result.GetRawText())!.AsObject() : new JsonObject { ["ok"] = false, ["reason"] = r.Error };
    helper.Disconnect();
}
else
{
    var a = args[1] == "setup" ? await helper.SetUpAsync() : await helper.RemoveAsync();
    said = new JsonObject { ["ok"] = a.Ok, ["reason"] = a.Reason };
}
Console.WriteLine(said.ToJsonString());
return 0;
