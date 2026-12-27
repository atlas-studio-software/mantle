using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Mantle.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Mantle.Core.Tests.Generators;

// The drawing of a task manager page is found by its mark too. The app is not referenced here: its three types stand in the probe.
public class TaskPageViewGeneratorTests
{
    const string App = """
        namespace Mantle.App.Surfaces.TaskManagerWindow
        {
            [System.AttributeUsage(System.AttributeTargets.Class)] internal sealed class TaskPageViewAttribute : System.Attribute { public TaskPageViewAttribute(string id) { } }
            internal sealed record TaskPageViewSource(string Id, System.Func<TaskPageView> Make);
            internal abstract class TaskPageView { }
        }
        namespace Views
        {
            using Mantle.App.Surfaces.TaskManagerWindow;

        """;

    static (ImmutableArray<Diagnostic> Diags, string Catalog) Run(string views)
    {
        var tpa = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var comp = CSharpCompilation.Create("ViewProbe", new[] { CSharpSyntaxTree.ParseText(App + views + "\n}") }, tpa.Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(new TaskPageViewGenerator()).RunGeneratorsAndUpdateCompilation(comp, out var output, out var diags);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("MANTLE", StringComparison.Ordinal)).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => d.ToString())));
        return (diags, driver.GetRunResult().GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void Every_marked_drawing_is_in_the_catalog_and_with_none_the_catalog_is_empty()
    {
        var (d, catalog) = Run("[TaskPageView(\"one\")] internal sealed class A : TaskPageView { } internal sealed class B : TaskPageView { }");
        Assert.Empty(d);
        Assert.Contains("\"one\"", catalog); Assert.Contains("global::Views.A", catalog); Assert.DoesNotContain("global::Views.B", catalog);
        Assert.Contains("TaskPageViewCatalog", Run("").Catalog);
    }

    [Fact]
    public void An_id_drawn_twice_and_a_class_that_is_no_drawing_stop_the_build()
    {
        Assert.Contains(Run("[TaskPageView(\"one\")] sealed class A : TaskPageView { } [TaskPageView(\"one\")] sealed class B : TaskPageView { }").Diags, x => x.Id == "MANTLE002");
        Assert.Contains(Run("[TaskPageView(\"one\")] sealed class A { }").Diags, x => x.Id == "MANTLE004");
    }
}
