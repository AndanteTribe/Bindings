using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Bindings.Tests;

public class BindingsPracticesAnalyzerTests
{
    [Fact]
    public void PracticeRulesAreEnabledErrorsInTheirOwnCategory()
    {
        var descriptors = new BindingsPracticesAnalyzer().SupportedDiagnostics;
        Assert.Equal(new[] { "BNDP002", "BNDP003", "BNDP004", "BNDP005", "BNDP006" }, descriptors.Select(static descriptor => descriptor.Id));
        Assert.All(descriptors, static descriptor =>
        {
            Assert.Equal("Bindings.Practices", descriptor.Category);
            Assert.Equal(DiagnosticSeverity.Error, descriptor.DefaultSeverity);
            Assert.True(descriptor.IsEnabledByDefault);
        });
    }

    [Fact]
    public async Task MissingTypesAndIncompleteCodeDoNotCrashAnalyzer()
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation("public class Test { public void Update() { Missing.Call(); } }", stubs: "");
        Assert.Empty(await compilation.WithAnalyzers([new BindingsPracticesAnalyzer()]).GetAnalyzerDiagnosticsAsync());
    }

    [Fact]
    public async Task AnalyzerInstanceDoesNotShareStateAcrossConcurrentCompilations()
    {
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new BindingsPracticesAnalyzer());
        const string child = "public class Child : Bindings.IViewModel { public void Update() { } } ";
        var unused = BindingsUsageAnalyzerTests.CreateCompilation(child + "public class Parent : Bindings.IViewModel { public Child Child { get; set; } }");
        var used = BindingsUsageAnalyzerTests.CreateCompilation(child + "public class Parent : Bindings.IViewModel { public Child Child { get; set; } public void Update() => Child.Update(); }");
        var tasks = Enumerable.Range(0, 12).Select(index => (index % 2 == 0 ? unused : used)
            .WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync());
        var results = await Task.WhenAll(tasks);
        for (var index = 0; index < results.Length; index++)
        {
            if (index % 2 == 0)
            {
                Assert.Equal("BNDP003", Assert.Single(results[index]).Id);
            }
            else
            {
                Assert.Empty(results[index]);
            }
        }
    }
}