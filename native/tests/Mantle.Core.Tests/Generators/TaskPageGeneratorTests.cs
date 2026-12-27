using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Mantle.Core.Tests.Generators;

// A page of the task manager is found by its mark: the catalog is built from the marked classes, and a bad mark stops the build.
public class TaskPageGeneratorTests
{
    static (ImmutableArray<Diagnostic> Diags, string Catalog) Run(string source)
    {
        var tpa = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var refs = tpa.Where(p => !p.EndsWith("Mantle.Core.dll", StringComparison.OrdinalIgnoreCase))
            .Select(p => MetadataReference.CreateFromFile(p)).Cast<MetadataReference>()
            .Append(MetadataReference.CreateFromFile(typeof(TaskPageAttribute).Assembly.Location));
        var comp = CSharpCompilation.Create("PageProbe", new[] { CSharpSyntaxTree.ParseText(Usings + source) }, refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(new TaskPageGenerator()).RunGeneratorsAndUpdateCompilation(comp, out var output, out var diags);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("MANTLE", StringComparison.Ordinal)).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => d.ToString())));
        return (diags, driver.GetRunResult().GeneratedTrees.FirstOrDefault(t => t.FilePath.EndsWith("Mantle.TaskPageCatalog.g.cs", StringComparison.Ordinal))?.ToString() ?? "");
    }

    const string Usings = "using Mantle.Core.Features.TaskManager.Kit;\n";
    static string Page(string id, string name, string more = "") =>
        $"[TaskPage(\"{id}\")] public sealed class {name} : TaskPage {{ {more} public override string Title => \"T\"; public override string Icon => \"M0 0h1\"; public override int Order => 1; }}\n";

    static string One(ImmutableArray<Diagnostic> d, string id)
    {
        var hit = d.Where(x => x.Id == id).ToArray();
        Assert.True(hit.Length == 1, $"expected one {id}, got: [{string.Join(" | ", d.Select(x => x.Id + " " + x.GetMessage()))}]");
        Assert.Equal(DiagnosticSeverity.Error, hit[0].Severity);
        return hit[0].GetMessage();
    }

    [Fact]
    public void Every_marked_page_is_in_the_catalog_and_an_unmarked_one_is_not()
    {
        var (d, catalog) = Run(Page("one", "A") + Page("two", "B") + Page("x", "C").Replace("[TaskPage(\"x\")]", ""));
        Assert.Empty(d);
        Assert.Contains("\"one\"", catalog); Assert.Contains("\"two\"", catalog);
        Assert.DoesNotContain("global::C", catalog);
    }

    [Fact]
    public void A_bad_id_an_id_used_twice_and_a_page_that_cannot_be_made_stop_the_build_in_words()
    {
        Assert.Contains("Bad Id", One(Run(Page("Bad Id", "A")).Diags, "MANTLE001"));
        var twice = One(Run(Page("one", "A") + Page("one", "B")).Diags, "MANTLE002");
        Assert.Contains("A", twice); Assert.Contains("B", twice);
        Assert.Contains("A", One(Run(Page("one", "A", "public A(int x) { }")).Diags, "MANTLE004"));
        Assert.Contains("does not derive from", One(Run("[TaskPage(\"one\")] public sealed class A { }").Diags, "MANTLE004"));
    }
}
