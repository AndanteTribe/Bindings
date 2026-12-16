using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Bindings.Tests;

public class ViewModelBinderAnalyzerTests
{
    private const string Stubs = ViewModelGeneratorTests.AttributeStubs + ViewModelGeneratorTests.RuntimeStubs + """
        namespace Bindings {
            public sealed class Binder : IMvvmPublisher {
                public System.Threading.Tasks.ValueTask RunAsync() => default;
                public System.Threading.Tasks.ValueTask PublishRebindMessageAsync<T>(System.Threading.CancellationToken cancellationToken = default) where T : IViewModel => default;
                public System.Threading.Tasks.ValueTask PublishAsync<T>(T message, System.Threading.CancellationToken cancellationToken = default) => default;
            }
        }
        public class Host {
            public static Bindings.Binder Get() => null;
            public Bindings.Binder this[int index] => null;
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(Compilation compilation) =>
        compilation.WithAnalyzers([new BindingsPracticesAnalyzer()]).GetAnalyzerDiagnosticsAsync();

    [Theory]
    [InlineData("public global::Bindings.Binder Value;", "global::Bindings.Binder")]
    [InlineData("public System.Collections.Generic.List<Alias[]> Items;", "Alias")]
    [InlineData("public System.Threading.Tasks.ValueTask RestartAsync(IMvvmPublisher p) => ((Binder)p).RunAsync();", "Binder")]
    [InlineData("public bool Check(IMvvmPublisher p) => p is Binder;", "Binder")]
    [InlineData("public string Name => nameof(Bindings.Binder);", "Binder")]
    [InlineData("public System.Threading.Tasks.ValueTask RestartAsync() => Host.Get().RunAsync();", "Host.Get()")]
    [InlineData("public System.Threading.Tasks.ValueTask RestartAsync(Host host) => host[0].RunAsync();", "host[0]")]
    [InlineData("public class Helper { public Alias Value; }", "Alias")]
    public async Task ReportsDirectReferences(string member, string location)
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation(
            $"using Bindings; using Alias = Bindings.Binder; [ViewModel] partial class CounterViewModel {{ {member} }}", Stubs);
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var diagnostic = Assert.Single(await AnalyzeAsync(compilation));
        Assert.Equal("BNDP006", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("ViewModel 'CounterViewModel' directly references Bindings.Binder. Use IMvvmPublisher", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(location, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public async Task AllowsPublisherViewsAndUnrelatedTypes()
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation("""
            using Bindings;
            namespace Other { public class Binder { } }
            class CounterViewModel : IViewModel {
                public CounterViewModel(IMvvmPublisher publisher) => _publisher = publisher;
                private readonly IMvvmPublisher _publisher;
                public System.Threading.Tasks.ValueTask SendAsync() => _publisher.PublishAsync(1);
                public Other.Binder Unrelated;
                public abstract class ItemView : IView { public Bindings.Binder Child; public abstract System.Threading.Tasks.ValueTask BindAsync(System.Threading.CancellationToken token); }
            }
            class EntryPoint { public CounterViewModel Create(Binder binder) => new CounterViewModel(binder); }
            """, Stubs);
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Empty(await AnalyzeAsync(compilation));
    }

    [Fact]
    public async Task AnalyzesGeneratedPartialOfInheritedViewModel()
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation("""
            abstract class Base : Bindings.IViewModel { }
            partial class CounterViewModel : Base { }
            partial class CounterViewModel { System.Threading.Tasks.ValueTask RestartAsync() { var binder = Host.Get(); return binder.RunAsync(); } }
            """, Stubs, "Counter.g.cs");
        var diagnostics = await AnalyzeAsync(compilation);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan) == "binder");
        Assert.All(diagnostics, diagnostic => Assert.Equal("BNDP006", diagnostic.Id));
    }

    [Fact]
    public async Task MissingBinderDoesNotMatchErrorSymbol()
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation(
            "class CounterViewModel : Bindings.IViewModel { public Bindings.Binder Missing; }",
            ViewModelGeneratorTests.AttributeStubs + "namespace UnityEngine.EventSystems { public class UIBehaviour { } }");
        Assert.Empty(await AnalyzeAsync(compilation));
    }

    [Fact]
    public async Task RequiredBinderIsDiagnosedWithoutStoppingGeneration()
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation("""
            using Bindings;
            [ViewModel] public partial class CounterViewModel { [Required] private readonly Binder _binder; }
            public sealed partial class CounterView { private Binder _itemPrefab; }
            """, Stubs);
        _ = CSharpGeneratorDriver.Create(new ViewModelGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        Assert.Empty(generatorDiagnostics);
        Assert.Equal(2, output.SyntaxTrees.Count() - compilation.SyntaxTrees.Count());
        Assert.DoesNotContain(output.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var diagnostics = await AnalyzeAsync(output);
        var handwritten = Assert.Single(diagnostics, diagnostic => diagnostic.Location.SourceTree!.FilePath == "User.cs");
        Assert.Equal("Binder", handwritten.Location.SourceTree!.GetText().ToString(handwritten.Location.SourceSpan));
        Assert.All(diagnostics, diagnostic => Assert.Equal("BNDP006", diagnostic.Id));
    }
}