using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Bindings.Tests;

/// <summary>
/// Test class for ViewModelGenerator.
/// Verifies that generated code matches the specification for each scenario.
/// </summary>
public class ViewModelGeneratorTests
{
    [Theory]
    [InlineData("public partial int Count { get; set; }")]
    [InlineData("public partial int Count { get; private set; }")]
    [InlineData("public partial int Count { get; init; }")]
    [InlineData("public partial int Count { get; private init; }")]
    [InlineData("public partial int Count { get; }")]
    [InlineData("public virtual partial int Count { get; protected set; }")]
    [InlineData("public partial int Count { get; set; } = 7;")]
    [InlineData("public partial int @event { get; set; }")]
    [InlineData("public partial int lowerCase { get; set; }")]
    [InlineData("public partial int _value { get; set; }")]
    [InlineData("public /* property */ partial int Count { get; private /* accessor */ set; }")]
    [InlineData("public partial int Count { private set; get; }")]
    public void PartialPropertySignaturesCompile(string property)
    {
        var (vm, view) = RunGenerator(
            "[Bindings.ViewModel] public partial class TestViewModel { [Bindings.Schema(\"TMPro.TMP_Text.text\")] " + property + " }",
            out var result, out var output);
        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(output.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("get => field;", vm!);
        var definition = output.SyntaxTrees.SelectMany(static tree => tree.GetRoot().DescendantNodes())
            .OfType<PropertyDeclarationSyntax>().First(static syntax => syntax.Modifiers.Any(SyntaxKind.PartialKeyword));
        Assert.Contains("_viewModel." + definition.Identifier.Text, view!);
    }

    [Theory]
    [InlineData("class", "get;")]
    [InlineData("struct", "get;")]
    [InlineData("struct", "get; set;")]
    [InlineData("struct", "get; init;")]
    [InlineData("readonly struct", "get;")]
    public void RequiredPartialPropertiesCompileInClassesAndStructs(string kind, string accessors)
    {
        _ = RunGenerator($$"""
            [Bindings.ViewModel] public partial {{kind}} TestViewModel
            {
                [Bindings.Required, Bindings.Schema("TMPro.TMP_Text.text")]
                public partial int Count { {{accessors}} }
            }
            """.Replace("partial readonly struct", "readonly partial struct"),
            out var result, out var output);
        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(output.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialPropertiesAcrossFilesDoNotDependOnInputOrder(bool reverse)
    {
        var sources = new[]
        {
            "[Bindings.ViewModel] public partial class TestViewModel { }",
            "public partial class TestViewModel { [Bindings.Schema(\"TMPro.TMP_Text.text\")] public partial int Count { get; set; } }",
            "public partial class TestViewModel { public void Increment() { Count++; } }",
        };
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation("")
            .AddSyntaxTrees((reverse ? sources.Reverse() : sources).Select(static source => CSharpSyntaxTree.ParseText(source)));
        var driver = CSharpGeneratorDriver.Create(new ViewModelGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal(2, driver.GetRunResult().GeneratedTrees.Length);
        Assert.DoesNotContain(output.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public int Count { get; set; }")]
    [InlineData("private partial int Count { get; set; }")]
    [InlineData("public static partial int Count { get; set; }")]
    [InlineData("public partial int Count { private get; set; }")]
    [InlineData("public partial int Count { set; }")]
    [InlineData("public partial int Count => 1;")]
    [InlineData("public partial int Count { get => 1; set { } }")]
    [InlineData("public partial int Count { get { return 1; } set; }")]
    [InlineData("public abstract partial int Count { get; set; }")]
    [InlineData("public extern partial int Count { get; set; }")]
    [InlineData("public partial ref int Count { get; }")]
    [InlineData("public partial ref readonly int Count { get; }")]
    [InlineData("public partial int this[int index] { get; set; }")]
    public void InvalidSchemaPropertiesStopOnlyTheirViewModel(string property)
    {
        var compilation = CSharpCompilation.Create("Invalid",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs + RuntimeStubs),
                CSharpSyntaxTree.ParseText("[Bindings.ViewModel] public partial class BadViewModel { [Bindings.Schema(\"TMPro.TMP_Text.text\")] " + property + " }"),
                CSharpSyntaxTree.ParseText("[Bindings.ViewModel] public partial class GoodViewModel { }"),
            }, new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = CSharpGeneratorDriver.Create(new ViewModelGenerator()).RunGenerators(compilation).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("BND008", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("public instance partial property definition", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("No source will be generated", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(2, result.GeneratedTrees.Length);
        Assert.All(result.GeneratedTrees, static tree => Assert.Contains("GoodView", tree.FilePath));
    }

    [Fact]
    public void SchemaOnFieldsIsRejectedByAttributeUsage()
    {
        var (vm, _) = RunGenerator("""
            [Bindings.ViewModel] public partial class TestViewModel
            {
                [Bindings.Schema("TMPro.TMP_Text.text")] private int _count;
            }
            """, out var result, out var output);
        Assert.Empty(result.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), static diagnostic => diagnostic.Id == "CS0592");
        Assert.DoesNotContain("partial int Count", vm!);
    }

    [Fact]
    public void PartialPropertiesStoreValuesAndNotifyForRequiredSetAndInitAssignments()
    {
        _ = RunGenerator("""
            [Bindings.ViewModel] public partial class TestViewModel
            {
                [Bindings.Required, Bindings.Schema("TMPro.TMP_Text.text")]
                public partial int Count { get; set; }
                [Bindings.Schema("TMPro.TMP_Text.text")]
                public partial int Initial { get; init; } = 3;
            }
            public class Publisher : Bindings.IMvvmPublisher
            {
                public int Calls;
                public System.Threading.Tasks.ValueTask PublishRebindMessageAsync<T>(System.Threading.CancellationToken cancellationToken = default) where T : Bindings.IViewModel
                {
                    Calls++;
                    return default;
                }
                public System.Threading.Tasks.ValueTask PublishAsync<T>(T message, System.Threading.CancellationToken cancellationToken = default) => default;
            }
            public static class Entry
            {
                public static bool Verify()
                {
                    var publisher = new Publisher();
                    var initial = new TestViewModel(0, publisher).Initial;
                    var model = new TestViewModel(5, publisher) { Initial = 7 };
                    model.Count = 5;
                    model.Count++;
                    return initial == 3 && model.Count == 6 && model.Initial == 7 && publisher.Calls == 5;
                }
            }
            """, out var result, out var output);
        Assert.Empty(result.Diagnostics);
        using var stream = new System.IO.MemoryStream();
        var emit = output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        Assert.Equal(true, assembly.GetType("Entry")!.GetMethod("Verify")!.Invoke(null, null));
        var field = assembly.GetType("TestViewModel")!.GetField("<Initial>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.DoesNotContain(field.GetCustomAttributesData(), static attribute => attribute.AttributeType.FullName == "UnityEngine.SerializeField");
    }

    [Theory]
    [InlineData(false, "get; set;")]
    [InlineData(true, "get; set;")]
    [InlineData(true, "get; private set;")]
    [InlineData(true, "get; init;")]
    [InlineData(true, "get;")]
    public void SchemaBackingFieldSerializationIsNotGenerated(bool editor, string accessors)
    {
        var (source, _) = RunGenerator($$"""
            [Bindings.ViewModel] public partial class TestViewModel
            {
                [Bindings.Schema("TMPro.TMP_Text.text")]
                [Bindings.Schema("TMPro.TMP_Text.text")]
                public partial int Count { {{accessors}} }
            }
            """, out var result, out var output);
        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain("[field: global::UnityEngine.SerializeField]", source);
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols(editor ? ["UNITY_EDITOR"] : System.Array.Empty<string>());
        output = output.RemoveAllSyntaxTrees().AddSyntaxTrees(output.SyntaxTrees.Select(tree =>
            CSharpSyntaxTree.ParseText(tree.GetText(), options, tree.FilePath)));
        Assert.DoesNotContain(output.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var field = Assert.Single(output.GetTypeByMetadataName("TestViewModel")!.GetMembers().OfType<IFieldSymbol>(),
            static field => field.AssociatedSymbol is IPropertySymbol);
        Assert.Equal(0, field.GetAttributes().Count(static attribute =>
            attribute.AttributeClass?.ToDisplayString() == "UnityEngine.SerializeField"));
    }

    [Theory]
    [InlineData("[field: UnityEngine.SerializeField]")]
    [InlineData("[UnityEngine.SerializeField]")]
    [InlineData("[property: UnityEngine.SerializeField]")]
    [InlineData("[field: Serialized]")]
    public void UserSchemaSerializationDoesNotSuppressGeneration(string attribute)
    {
        var compilation = BindingsUsageAnalyzerTests.CreateCompilation("")
            .AddSyntaxTrees(
                CSharpSyntaxTree.ParseText("[Bindings.ViewModel] public partial class BadViewModel { }"),
                CSharpSyntaxTree.ParseText($$"""
                    using Serialized = UnityEngine.SerializeField;
                    public partial class BadViewModel
                    {
                        {{attribute}}
                        [Bindings.Schema("TMPro.TMP_Text.text")]
                        public partial int Count { get; set; }
                    }
                    [Bindings.ViewModel] public partial class GoodViewModel { }
                    """));
        var result = CSharpGeneratorDriver.Create(new ViewModelGenerator()).RunGenerators(compilation).GetRunResult();
        Assert.Empty(result.Diagnostics);
        Assert.Equal(4, result.GeneratedTrees.Length);
    }

    [Fact]
    public void OtherAttributesAndNonSchemaSerializationRemainAllowed()
    {
        _ = RunGenerator("""
            [Bindings.ViewModel] public partial class TestViewModel
            {
                [field: UnityEngine.SerializeField] public int Other { get; set; }
                [field: System.Obsolete]
                [Bindings.Schema("TMPro.TMP_Text.text")]
                public partial int Count { get; set; }
            }
            """, out var result);
        Assert.Empty(result.Diagnostics);
    }

    // -------------------------------------------------------------------------
    // Stub definitions for testing (substitutes for Unity-dependent types)
    // -------------------------------------------------------------------------

    internal const string AttributeStubs = @"
using System;
using System.Runtime.CompilerServices;

namespace Bindings
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
    public sealed class ViewModelAttribute : Attribute
    {
        public ViewModelAttribute(bool requireBindImplementation = false) { }
    }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class RequiredAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
    public sealed class SchemaAttribute : Attribute
    {
        public readonly string BindingPath;
        public readonly int Id;
        public readonly string Format;
        public readonly string Tooltip;

        public SchemaAttribute(string bindingPath, int id = -1, string format = """", string tooltip = """")
        {
            BindingPath = bindingPath;
            Id = id;
            Format = format;
            Tooltip = tooltip;
        }

        public SchemaAttribute(object bindingPath, int id = -1, string format = """", string tooltip = """", [CallerArgumentExpression(""bindingPath"")]string path = """")
        {
            BindingPath = path;
            Id = id;
            Format = format;
            Tooltip = tooltip;
        }
    }

    public interface IViewModel { }

    public interface IView
    {
        System.Threading.Tasks.ValueTask BindAsync(System.Threading.CancellationToken cancellationToken);
    }

    public interface IView<in T> : IView where T : IViewModel
    {
        void Initialize(T viewModel);
    }

    public interface IMvvmPublisher
    {
        System.Threading.Tasks.ValueTask PublishRebindMessageAsync<T>(System.Threading.CancellationToken cancellationToken = default) where T : IViewModel;
        System.Threading.Tasks.ValueTask PublishAsync<T>(T message, System.Threading.CancellationToken cancellationToken = default);
    }

    public static class ValueTaskAwaiterExtensions
    {
        public static void CompleteSynchronously(ValueTaskAwaiter awaiter) { }
        public static void UnsafeOnFaulted(ValueTaskAwaiter awaiter, Action<Exception> callback) { }
    }

    public interface IMvvmSubscriber<in T>
    {
        void OnReceivedMessage(T message);
    }

#if DEBUG || UNITY_ENABLE_CHECKS
    public sealed class DebugBindMessage { public void BindTo(object view) { } }
#endif
}

namespace Bindings
{
    public static class TextMeshProExtensions
    {
        public static void SetValue(object text, object value) { }
        public static void SetValue(object text, object value, string format) { }
    }
}
";

    // Stubs for Unity and third-party types referenced in the generated View code.
    internal const string RuntimeStubs = @"
namespace UnityEngine
{
    public static class Debug
    {
        public static bool isDebugBuild => true;
        public static void LogException(System.Exception exception) { }
    }
    public sealed class SerializeField : System.Attribute { }
    public sealed class SerializeReference : System.Attribute { }
    public sealed class NonSerialized : System.Attribute { }
    public sealed class Tooltip : System.Attribute { public Tooltip(string tip) { } }
    public class GameObject { public bool activeSelf { get; private set; } public void SetActive(bool value) => activeSelf = value; }
    public class Behaviour { public bool enabled { get; set; } }
    public struct Vector2
    {
        public float x;
        public float y;
    }
    public class RectTransform
    {
        public enum Axis { Horizontal, Vertical }
        public Vector2 sizeDelta { get; set; }
        public void SetSizeWithCurrentAnchors(Axis axis, float size) { }
    }
}
namespace TMPro
{
    public class TMP_Text { public string text { get; set; } = string.Empty; }
}
namespace UnityEngine.UI
{
    public class Button { public ButtonClickedEvent onClick { get; } = new(); }
    public class ButtonClickedEvent
    {
        public void RemoveAllListeners() { }
        public void AddListener(UnityEngine.Events.UnityAction call) { }
    }
    public class Image { public float fillAmount { get; set; } }
}
namespace UnityEngine.Events
{
    public delegate void UnityAction();
    public delegate void UnityAction<T>(T value);
}
";

    private static (string? ViewModelSource, string? ViewSource) RunGenerator(string userCode) =>
        RunGenerator(userCode, out _);

    private static (string? ViewModelSource, string? ViewSource) RunGenerator(
        string userCode,
        out GeneratorDriverRunResult runResult) => RunGenerator(userCode, out runResult, out _);

    private static (string? ViewModelSource, string? ViewSource) RunGenerator(
        string userCode,
        out GeneratorDriverRunResult runResult,
        out Compilation outputCompilation,
        CSharpParseOptions? parseOptions = null)
    {
        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs, parseOptions),
                CSharpSyntaxTree.ParseText(RuntimeStubs, parseOptions),
                CSharpSyntaxTree.ParseText(userCode, parseOptions),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(ValueTask).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        runResult = driver.RunGeneratorsAndUpdateCompilation(compilation, out outputCompilation, out _).GetRunResult();

        var vmSource = runResult.GeneratedTrees
            .FirstOrDefault(IsGeneratedViewModelSource)
            ?.GetText().ToString();

        var viewSource = runResult.GeneratedTrees
            .FirstOrDefault(IsGeneratedViewSource)
            ?.GetText().ToString();

        return (vmSource, viewSource);
    }

    [Fact]
    public void GeneratedViewCannotBeConstructedByCaller()
    {
        const string code = """
            [Bindings.ViewModel] public partial class CounterViewModel { }
            public class Caller { public CounterView Create() => new CounterView(); }
            """;
        _ = RunGenerator(code, out _, out var compilation);
        var constructor = Assert.Single(compilation.GetTypeByMetadataName("CounterView")!.InstanceConstructors);
        Assert.Empty(constructor.Parameters);
        Assert.Equal(Accessibility.Private, constructor.DeclaredAccessibility);
        var error = Assert.Single(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal("CS0122", error.Id);
    }

    [Theory]
    [InlineData("partial class")]
    [InlineData("partial struct")]
    [InlineData("readonly partial struct")]
    public void PublishHelpersConsumeEachOperationAndShareANamedFaultCallback(string declaration)
    {
        var (source, _) = RunGenerator($$"""
            namespace Example
            {
                [Bindings.ViewModel] public {{declaration}} CounterViewModel
                {
                    public void Send() => Publish<object>("hello");
                    public void Refresh() => PublishRebindMessage();
                }
            }
            """, out _, out var compilation);
        Assert.DoesNotContain(compilation.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("s_logPublishException = LogPublishException;", source);
        Assert.Contains("_publisher.PublishRebindMessageAsync<global::Example.CounterViewModel>().GetAwaiter()", source);
        Assert.Contains("_publisher.PublishAsync<T>(message).GetAwaiter()", source);
        Assert.Contains("global::UnityEngine.Debug.LogException(exception);", source);
        var methods = CSharpSyntaxTree.ParseText(source!).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>();
        foreach (var name in new[] { "PublishRebindMessage", "Publish" })
        {
            var helper = Assert.Single(methods, method => method.Identifier.ValueText == name);
            var branch = Assert.Single(helper.DescendantNodes().OfType<IfStatementSyntax>());
            Assert.Equal("awaiter.IsCompleted", branch.Condition.ToString());
            Assert.Contains("global::Bindings.ValueTaskAwaiterExtensions.CompleteSynchronously(awaiter);", branch.Statement.ToString());
            Assert.Contains("global::Bindings.ValueTaskAwaiterExtensions.UnsafeOnFaulted(awaiter, s_logPublishException);", branch.Else!.Statement.ToString());
        }
    }

    private static bool IsGeneratedViewModelSource(SyntaxTree tree) =>
        tree.GetText().ToString().Contains(": global::Bindings.IViewModel");

    private const string VContainerStubs = @"
namespace VContainer
{
    public sealed class PreserveAttribute : System.Attribute { }
    public sealed class InjectAttribute : System.Attribute { }
    public sealed class InjectIgnoreAttribute : System.Attribute { }
    public interface IObjectResolver { }
    public interface IInjectParameter { }
    public interface IInjector
    {
        object CreateInstance(IObjectResolver resolver, System.Collections.Generic.IReadOnlyList<IInjectParameter> parameters);
        void Inject(object instance, IObjectResolver resolver, System.Collections.Generic.IReadOnlyList<IInjectParameter> parameters);
    }
    public static class IObjectResolverExtensions
    {
        public static object ResolveOrParameter(IObjectResolver resolver, System.Type type, string name,
            System.Collections.Generic.IReadOnlyList<IInjectParameter> parameters) => null!;
    }
}
";

    [Theory]
    [InlineData("", "public partial class TestViewModel { }", true)]
    [InlineData("", "[VContainer.InjectIgnore] public partial class TestViewModel { }", true)]
    [InlineData("namespace Example;", "internal partial class TestViewModel { [Bindings.Required] private string? _text; [Bindings.Required] public int? Number { get; } }", true)]
    [InlineData("", "public partial struct TestViewModel { }", false)]
    [InlineData("", "public abstract partial class TestViewModel { }", false)]
    [InlineData("", "public partial class TestViewModel { [VContainer.Inject] public void Initialize() { } }", false)]
    [InlineData("", "public partial class TestViewModel { [VContainer.Inject] public int Value; }", false)]
    [InlineData("", "public partial class TestViewModel { [VContainer.Inject] public int Value { get; set; } }", false)]
    [InlineData("", "public partial class TestViewModel { [VContainer.Inject] public TestViewModel() { } }", false)]
    [InlineData("", "public partial class TestViewModel { public TestViewModel(int value) { } }", false)]
    [InlineData("", "public class Base { } public partial class TestViewModel : Base { }", false)]
    [InlineData("", "public class TestViewModelGeneratedInjector { } public partial class TestViewModel { }", true)]
    [InlineData("", "public partial class TestViewModel { private class __BindingsInjector { } }", false)]
    public void VContainerInjectorGenerationIsConditional(string ns, string declaration, bool expected)
    {
        // Put the attribute immediately before the target declaration, even when helper types precede it.
        var code = ns + "\n" + declaration.Replace("public partial class TestViewModel", "[Bindings.ViewModel] public partial class TestViewModel")
            .Replace("internal partial class TestViewModel", "[Bindings.ViewModel] internal partial class TestViewModel")
            .Replace("public partial struct TestViewModel", "[Bindings.ViewModel] public partial struct TestViewModel")
            .Replace("public abstract partial class TestViewModel", "[Bindings.ViewModel] public abstract partial class TestViewModel");
        var (source, _) = RunGenerator(code + VContainerStubs, out var result);
        Assert.Empty(result.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error));
        Assert.NotNull(source);
        // Namespace declarations in the user source must not enclose the VContainer stubs.
        if (ns.Length > 0)
        {
            code = "namespace Example { " + code[ns.Length..] + " }";
            (source, _) = RunGenerator(code + VContainerStubs);
        }
        Assert.Equal(expected, source!.Contains("private sealed class __BindingsInjector : global::VContainer.IInjector"));
        Assert.DoesNotContain("class TestViewModelGeneratedInjector", source);
        if (expected)
        {
            var tree = CSharpSyntaxTree.ParseText(source);
            var injector = tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Single(static c => c.Identifier.ValueText == "__BindingsInjector");
            Assert.Equal("TestViewModel", Assert.IsType<ClassDeclarationSyntax>(injector.Parent).Identifier.ValueText);
            Assert.Contains("[global::VContainer.Preserve]", source);
            Assert.Contains("\"publisher\", parameters)", source);
            if (ns.Length > 0)
            {
                Assert.Contains("typeof(string), \"text\", parameters)", source);
                Assert.Contains("typeof(int?), \"number\", parameters)", source);
            }
            Assert.Empty(RunGeneratorAndCompile(code + VContainerStubs));
        }
    }

    [Fact]
    public void VContainerRequiredMemberMetadataKeepsDeclarationAndRuntimeTypesTogether()
    {
        const string code = """
            #nullable enable
            namespace Example
            {
                [Bindings.ViewModel]
                public partial class MixedViewModel
                {
                    [Bindings.Required] private readonly string? _text;
                    [Bindings.Required] public int? Amount { get; }
                    [Bindings.Required] private readonly System.Collections.Generic.List<string?>? _items;
                    [Bindings.Required] public System.DateTime? Created { get; }
                    [Bindings.Required] private readonly string?[]? _names;
                }
            }
            """;
        var (source, _) = RunGenerator(code + VContainerStubs);
        Assert.Contains("string? text, int? amount, global::System.Collections.Generic.List<string?>? items, global::System.DateTime? created, string?[]? names", source!);
        Assert.Contains("typeof(string), \"text\", parameters)", source);
        Assert.Contains("typeof(int?), \"amount\", parameters)", source);
        Assert.Contains("typeof(global::System.Collections.Generic.List<string>), \"items\", parameters)", source);
        Assert.Contains("typeof(global::System.DateTime?), \"created\", parameters)", source);
        Assert.Contains("typeof(string[]), \"names\", parameters)", source);
        Assert.Empty(RunGeneratorAndCompile(code + VContainerStubs));
    }

    [Fact]
    public void NoVContainerReferenceDoesNotGenerateInjector()
    {
        var (source, _) = RunGenerator("[Bindings.ViewModel] public partial class TestViewModel { }");
        Assert.DoesNotContain("VContainer", source!);
    }

    [Fact]
    public void NestedViewModelDoesNotGenerateVContainerInjector()
    {
        var (source, _) = RunGenerator(VContainerStubs + "public partial class Outer { [Bindings.ViewModel] public partial class NestedViewModel { } }");
        Assert.DoesNotContain("__BindingsInjector", source!);
    }

    [Fact]
    public void IncompleteVContainerApiDoesNotGenerateInjector()
    {
        var (source, _) = RunGenerator("namespace VContainer { public interface IInjector { } } [Bindings.ViewModel] public partial class TestViewModel { }");
        Assert.DoesNotContain("__BindingsInjector", source!);
    }

    private static bool IsGeneratedViewSource(SyntaxTree tree) =>
        tree.GetText().ToString().Contains(": global::Bindings.IView<");

    /// <summary>
    /// Runs the generator on <paramref name="userCode"/> and then compiles the user code +
    /// all generated files together. Returns any error-level diagnostics from the final
    /// compilation so tests can assert there are no compiler errors.
    /// </summary>
    private static Diagnostic[] RunGeneratorAndCompile(string userCode)
    {
        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);

        var seedCompilation = CSharpCompilation.Create(
            "SeedAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(RuntimeStubs),
                CSharpSyntaxTree.ParseText(userCode),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(ValueTask).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var runResult = driver.RunGenerators(seedCompilation).GetRunResult();

        // Compile user code + generated code together
        var allTrees = new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(RuntimeStubs),
                CSharpSyntaxTree.ParseText(userCode),
            }
            .Concat(runResult.GeneratedTrees)
            .ToArray();

        var finalCompilation = CSharpCompilation.Create(
            "FinalAssembly",
            allTrees,
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(ValueTask).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        return [.. finalCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error)];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(false, "UNITY_INCLUDE_INSTRUMENTATION")]
    [InlineData(true, "DEBUG")]
    [InlineData(true, "UNITY_ENABLE_CHECKS")]
    [InlineData(true, "DEBUG", "UNITY_ENABLE_CHECKS")]
    public void DebugBindSubscriberFollowsDebugAndChecksSymbols(bool expected, params string[] symbols)
    {
        var (_, viewSource) = RunGenerator("[Bindings.ViewModel] public partial class CounterViewModel { }",
            out _, out var compilation, new CSharpParseOptions(preprocessorSymbols: symbols));
        Assert.Contains("#if DEBUG || UNITY_ENABLE_CHECKS", viewSource);
        Assert.DoesNotContain(compilation.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var hasSubscriber = compilation.GetTypeByMetadataName("CounterView")!.Interfaces
            .Any(static type => type.ToDisplayString() == "Bindings.IMvvmSubscriber<Bindings.DebugBindMessage>");
        Assert.Equal(expected, hasSubscriber);
    }

    [Fact]
    public void BND004UnsupportedAccessibilityProducesDiagnosticData()
    {
        const string source = "class Container { MissingType Value; }";
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var missingTypeSyntax = syntaxTree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>().Single().Declaration.Type;
        var missingType = Assert.IsAssignableFrom<INamedTypeSymbol>(compilation.GetSemanticModel(syntaxTree).GetTypeInfo(missingTypeSyntax).Type);
        Assert.Equal(TypeKind.Error, missingType.TypeKind);
        Assert.Equal(Accessibility.NotApplicable, missingType.DeclaredAccessibility);

        // Valid C# type declarations cannot have NotApplicable accessibility, so use an error
        // type symbol to exercise the generator's defensive diagnostic path directly.
        var method = typeof(ViewModelGenerator)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(static candidate =>
                candidate.Name == "GetAccessibilityKeyword"
                && candidate.GetParameters().Length == 4
                && candidate.GetParameters()[0].ParameterType == typeof(INamedTypeSymbol));
        var diagnostics = new List<Diagnostic>();
        var (keyword, isSupported) = Assert.IsType<(string, bool)>(method.Invoke(
            null,
            [missingType, missingTypeSyntax.GetLocation(), "MissingViewModel", diagnostics]));

        Assert.Equal(string.Empty, keyword);
        Assert.False(isSupported);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("BND004", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("NotApplicable", diagnostic.GetMessage());
        Assert.Contains("MissingViewModel", diagnostic.GetMessage());
    }

    // -------------------------------------------------------------------------
    // Multiple same-type methods use their ViewModel member names
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("partial class")]
    [InlineData("partial struct")]
    [InlineData("readonly partial struct")]
    public void PrivateOverloadsExposeOneTypedActionPerMethod(string kind)
    {
        var (model, view) = RunGenerator($$"""
            public class Control
            {
                public Event changed = new();
                public class Event
                {
                    public void RemoveAllListeners() { }
                    public void AddListener(UnityEngine.Events.UnityAction<float> listener) { }
                }
            }
            [Bindings.ViewModel]
            public {{kind}} InputViewModel
            {
                [Bindings.Schema("UnityEngine.UI.Button.onClick")]
                private void Handle() { }
                [Bindings.Schema("Control.changed", id: 1)]
                [Bindings.Schema("Control.changed", id: 2)]
                private static void Handle(float value) { }
            }
            """, out _, out var compilation);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Contains(kind == "partial class"
            ? "internal readonly global::UnityEngine.Events.UnityAction _handleAction;"
            : "internal global::UnityEngine.Events.UnityAction _handleAction => this.@Handle;", model);
        Assert.Contains("internal readonly global::UnityEngine.Events.UnityAction<float> _handleAction_;", model);
        Assert.Contains("this._handleAction_ = global::InputViewModel.@Handle;", model);
        Assert.Equal(2, view!.Split("AddListener(_viewModel._handleAction_);").Length - 1);
    }

    [Fact]
    public void Count1ViewModelMultipleDefaultIdMethodsProduceSeparateFields()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class Count1ViewModel
    {
        [Bindings.Required]
        private readonly object _model;

        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Increment() { }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Decrement() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("_incrementButton", viewSource);
        Assert.Contains("_decrementButton", viewSource);
        Assert.Contains("_countText ", viewSource);
        // Increment / Decrement each AddListener on their respective button
        Assert.Contains("_incrementButton.onClick.RemoveAllListeners", viewSource);
        Assert.Contains("_incrementButton.onClick.AddListener(_viewModel._incrementAction)", viewSource);
        Assert.Contains("_decrementButton.onClick.RemoveAllListeners", viewSource);
        Assert.Contains("_decrementButton.onClick.AddListener(_viewModel._decrementAction)", viewSource);
    }

    // -------------------------------------------------------------------------
    // Scenario 6: field and method with the same explicit id≥0 share one View field
    // -------------------------------------------------------------------------

    [Fact]
    public void Count6ViewModelSameExplicitIdMethodsShareField()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class Count6ViewModel
    {
        [Bindings.Required]
        private readonly object _model;

        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1)]
        public void Increment() { }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1)]
        public void Decrement() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        // The first ViewModel member names the component shared by id=1.
        Assert.Contains("_incrementButton", viewSource);
        Assert.DoesNotContain("_decrementButton", viewSource);
        // Both methods AddListener on the same field
        Assert.Contains("_incrementButton.onClick.RemoveAllListeners", viewSource);
        Assert.Contains("_incrementButton.onClick.AddListener(_viewModel._incrementAction)", viewSource);
        Assert.Contains("_incrementButton.onClick.AddListener(_viewModel._decrementAction)", viewSource);
    }

    // -------------------------------------------------------------------------
    // Scenario: readonly struct does not generate a set accessor
    // -------------------------------------------------------------------------

    [Fact]
    public void ReadOnlyStructDoesNotGenerateSetAccessor()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public readonly partial struct CountReadOnlyViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; }
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        // get accessor is generated
        Assert.Contains("get => field;", vmSource);
        // set accessor is NOT generated (readonly struct)
        Assert.DoesNotContain("set", vmSource);
    }

    [Fact]
    public void NullableReferenceSchemaPropertyPreservesNullableType()
    {
        const string userCode = @"
#nullable enable
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountNullableTextViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial string? RightButtonText { get; set; }
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.Contains("public partial string? RightButtonText", vmSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // A single component binding does not need a numeric suffix
    // -------------------------------------------------------------------------

    [Fact]
    public void SingleDefaultIdEntryProducesFieldWithoutSuffix()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountSingleViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Increment() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("_countText ", viewSource);
        Assert.Contains("_incrementButton ", viewSource);
        Assert.DoesNotContain("_countText1", viewSource);
        Assert.DoesNotContain("_incrementButton1", viewSource);
    }

    [Fact]
    public void RepeatedComponentBindingsOnSameMemberUseNumericSuffix()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountRepeatedMemberViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Submit() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("private global::UnityEngine.UI.Button _submitButton1 = null!;", viewSource);
        Assert.Contains("private global::UnityEngine.UI.Button _submitButton2 = null!;", viewSource);
        Assert.DoesNotContain("private global::UnityEngine.UI.Button _submitButton = null!;", viewSource);
    }

    [Fact]
    public void MultipleSchemasOnSamePropertyGenerateOneImplementationAndAllViewBindings()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountMultipleSchemasViewModel
    {
        [Bindings.Schema(""UnityEngine.GameObject.activeSelf"")]
        [Bindings.Schema(""UnityEngine.Behaviour.enabled"")]
        public partial bool Active { get; set; }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);

        const string propertyDeclaration = "public partial bool Active";
        Assert.Contains(propertyDeclaration, vmSource);
        Assert.Equal(
            vmSource.IndexOf(propertyDeclaration, System.StringComparison.Ordinal),
            vmSource.LastIndexOf(propertyDeclaration, System.StringComparison.Ordinal));

        Assert.Contains("private global::UnityEngine.GameObject _activeGameObject = null!;", viewSource);
        Assert.Contains("private global::UnityEngine.Behaviour _activeBehaviour = null!;", viewSource);
        Assert.Contains("_activeGameObject.SetActive(_viewModel.Active);", viewSource);
        Assert.Contains("_activeBehaviour.enabled = _viewModel.Active;", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // Tooltip: single [Schema] with tooltip → [Tooltip] attribute on View field
    // -------------------------------------------------------------------------

    [Fact]
    public void TooltipSingleSchemaEmitsTooltipAttribute()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountTooltipViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", tooltip: ""Increment the count"")]
        public void Increment() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("[global::UnityEngine.Tooltip(\"Increment the count\")]", viewSource);
        Assert.Contains("[global::UnityEngine.SerializeField]", viewSource);
    }

    // -------------------------------------------------------------------------
    // Tooltip: no tooltip specified → no [Tooltip] attribute on View field
    // -------------------------------------------------------------------------

    [Fact]
    public void TooltipNoTooltipDoesNotEmitTooltipAttribute()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountNoTooltipViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Increment() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.DoesNotContain("UnityEngine.Tooltip", viewSource);
    }

    // -------------------------------------------------------------------------
    // Tooltip BND003: same View field with conflicting tooltips → diagnostic error
    // -------------------------------------------------------------------------

    [Fact]
    public void TooltipConflictingTooltipsReportsBND003()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountConflictTooltipViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1, tooltip: ""Increment"")]
        public void Increment() { }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1, tooltip: ""Decrement"")]
        public void Decrement() { }
    }
}";

        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(userCode),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        // BND003 should be reported
        var bnd003 = runResult.Diagnostics.FirstOrDefault(static d => d.Id == "BND003");
        Assert.NotNull(bnd003);
        Assert.Equal(DiagnosticSeverity.Error, bnd003.Severity);
        Assert.Contains("_incrementButton", bnd003.GetMessage());

        // View field should still be generated with the first tooltip
        var viewSource = runResult.GeneratedTrees
            .FirstOrDefault(IsGeneratedViewSource)
            ?.GetText().ToString();
        Assert.NotNull(viewSource);
        Assert.Contains("[global::UnityEngine.Tooltip(\"Increment\")]", viewSource);
    }

    [Theory]
    [InlineData("", "Later", "Later", false)]
    [InlineData("Same", "Same", "Same", false)]
    [InlineData("First", "Second", "First", true)]
    [InlineData("First", "", "First", false)]
    [InlineData("", "", "", false)]
    public void SharedFieldAndMethodResolveTooltipInFieldFirstOrder(
        string fieldTooltip, string methodTooltip, string expectedTooltip, bool hasConflict)
    {
        var userCode = $$"""
            namespace Bindings.Sample
            {
                [Bindings.ViewModel]
                public partial class SharedTooltipViewModel
                {
                    [Bindings.Schema("UnityEngine.UI.Button.onClick", id: 1, tooltip: "{{methodTooltip}}")]
                    public void Click() { }

                    [Bindings.Schema("UnityEngine.UI.Button.interactable", id: 1, tooltip: "{{fieldTooltip}}")]
                    public partial bool Enabled { get; set; }
                }
            }
            """;

        var (_, viewSource) = RunGenerator(userCode, out var runResult);

        Assert.NotNull(viewSource);
        Assert.DoesNotContain(runResult.Diagnostics, static diagnostic => diagnostic.Id == "CS8785");
        var conflicts = runResult.Diagnostics.Where(static diagnostic => diagnostic.Id == "BND003").ToArray();
        if (hasConflict)
        {
            var conflict = Assert.Single(conflicts);
            Assert.Equal(DiagnosticSeverity.Error, conflict.Severity);
            Assert.Contains("_enabledButton", conflict.GetMessage());
        }
        else
        {
            Assert.Empty(conflicts);
        }

        Assert.Equal(1, viewSource.Split("private global::UnityEngine.UI.Button ").Length - 1);
        Assert.Contains("_enabledButton.onClick.AddListener(_viewModel._clickAction);", viewSource);
        if (expectedTooltip.Length == 0)
        {
            Assert.DoesNotContain("[global::UnityEngine.Tooltip(", viewSource);
        }
        else
        {
            Assert.Contains($"[global::UnityEngine.Tooltip(\"{expectedTooltip}\")]", viewSource);
            Assert.Equal(1, viewSource.Split("[global::UnityEngine.Tooltip(").Length - 1);
        }
    }

    // -------------------------------------------------------------------------
    // Only the generated View requires [System.Serializable].
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("[System.Serializable]")]
    public void SerializableIsOnlyEmittedOnTheView(string attribute)
    {
        var userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    " + attribute + @"
    public partial class CountSerializableViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode, out var runResult);

        Assert.NotNull(vmSource);
        Assert.DoesNotContain("[global::System.Serializable]", vmSource);
        Assert.Contains("[global::System.Serializable]", viewSource);
        Assert.Empty(runResult.Diagnostics);
    }

    // -------------------------------------------------------------------------
    // BND001: the type name must end with ViewModel and optional ASCII digits.
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("class", "CountModel")]
    [InlineData("class", "ViewModelCounter")]
    [InlineData("class", "CountViewModelExtra")]
    [InlineData("class", "CountViewmodel")]
    [InlineData("class", "CountViewModel2Extra")]
    [InlineData("class", "CountViewModel２")]
    [InlineData("class", "CountViewModel١")]
    [InlineData("class", "CountViewModel_2")]
    [InlineData("class", "CountViewmodel2")]
    [InlineData("struct", "CountModel")]
    [InlineData("struct", "ViewModelCounter")]
    [InlineData("struct", "CountViewModelExtra")]
    [InlineData("struct", "CountViewmodel")]
    [InlineData("struct", "CountViewModel2Extra")]
    [InlineData("struct", "CountViewModel２")]
    [InlineData("struct", "CountViewModel١")]
    [InlineData("struct", "CountViewModel_2")]
    [InlineData("struct", "CountViewmodel2")]
    public void BND001TypeNameWithoutViewModelSuffixReportsErrorAndSkipsAllGeneration(string kind, string name)
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(userCode.Replace("class CountModel", $"{kind} {name}")),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        // BND001 must be reported as an Error
        var bnd001 = runResult.Diagnostics.FirstOrDefault(static d => d.Id == "BND001");
        Assert.NotNull(bnd001);
        Assert.Equal(DiagnosticSeverity.Error, bnd001.Severity);
        Assert.Contains(name, bnd001.GetMessage());
        Assert.Contains("does not end with \"ViewModel\"", bnd001.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("optionally followed by ASCII digits (0-9)", bnd001.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("No source will be generated for this ViewModel", bnd001.GetMessage(CultureInfo.InvariantCulture));

        // No View should be generated for this type
        var viewSource = runResult.GeneratedTrees
            .FirstOrDefault(IsGeneratedViewSource);
        Assert.Null(viewSource);

        // No ViewModel partial should be generated for this type
        var vmSource = runResult.GeneratedTrees
            .FirstOrDefault(IsGeneratedViewModelSource);
        Assert.Null(vmSource);
    }

    [Theory]
    [InlineData("class", "ViewModel", "View")]
    [InlineData("struct", "ViewModel", "View")]
    [InlineData("class", "CounterViewModel", "CounterView")]
    [InlineData("struct", "CounterViewModel", "CounterView")]
    [InlineData("class", "ViewModelFactoryViewModel", "ViewModelFactoryView")]
    [InlineData("struct", "ViewModelFactoryViewModel", "ViewModelFactoryView")]
    [InlineData("class", "CounterViewModel2", "CounterView2")]
    [InlineData("struct", "CounterViewModel2", "CounterView2")]
    [InlineData("class", "CounterViewModel12", "CounterView12")]
    [InlineData("struct", "CounterViewModel12", "CounterView12")]
    [InlineData("class", "CounterViewModel0123456789", "CounterView0123456789")]
    [InlineData("struct", "CounterViewModel0123456789", "CounterView0123456789")]
    [InlineData("class", "ViewModelFactoryViewModel2", "ViewModelFactoryView2")]
    [InlineData("struct", "ViewModelFactoryViewModel2", "ViewModelFactoryView2")]
    [InlineData("class", "ViewModel2", "View2")]
    [InlineData("struct", "ViewModel2", "View2")]
    public void ViewNameReplacesOnlyTheTrailingViewModel(string kind, string name, string viewName)
    {
        var (vmSource, viewSource) = RunGenerator(
            $"namespace Sample {{ [Bindings.ViewModel] public partial {kind} {name} {{ }} }}",
            out var result, out var compilation);

        Assert.Empty(result.Diagnostics);
        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        Assert.Contains($"public sealed partial class {viewName} :", viewSource);
        Assert.Contains($"global::Sample.{name}", viewSource);
        Assert.Contains(result.Results.Single().GeneratedSources, source => source.HintName == $"Sample.{viewName}.g.cs");
        Assert.DoesNotContain(compilation.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("class", "ViewModelFactory")]
    [InlineData("struct", "ViewModelFactory")]
    [InlineData("class", "CountViewModelExtra")]
    [InlineData("struct", "CountViewModelExtra")]
    public void TypesWithoutViewModelAttributeDoNotRequireSuffix(string kind, string name)
    {
        _ = RunGenerator($"public {kind} {name} {{ }}", out var result);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.Results.Single().GeneratedSources);
    }

    [Fact]
    public void BND001InvalidSuffixDoesNotStopOtherViewModels()
    {
        _ = RunGenerator("""
            [Bindings.ViewModel] public partial class CounterViewModelExtra { }
            [Bindings.ViewModel] public partial class CounterViewModel { }
            """, out var result);

        Assert.Equal("BND001", Assert.Single(result.Diagnostics).Id);
        var sources = result.Results.Single().GeneratedSources;
        Assert.Equal(2, sources.Length);
        Assert.Contains(sources, static source => source.HintName == "CounterViewModel.g.cs");
        Assert.Contains(sources, static source => source.HintName == "CounterView.g.cs");
    }

    // -------------------------------------------------------------------------
    // BND002: [Schema] id < -1 → error diagnostic, id treated as -1 (auto-number)
    // -------------------------------------------------------------------------

    [Fact]
    public void BND002NegativeSchemaIdReportsError()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"", id: -2)]
        public partial int Count { get; set; }
    }
}";

        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(userCode),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        // BND002 must be reported as an Error
        var bnd002 = runResult.Diagnostics.FirstOrDefault(static d => d.Id == "BND002");
        Assert.NotNull(bnd002);
        Assert.Equal(DiagnosticSeverity.Error, bnd002.Severity);
        Assert.Contains("-2", bnd002.GetMessage());
    }

    // -------------------------------------------------------------------------
    // RequireBindImplementation=true → no BindAsync emitted in View
    // -------------------------------------------------------------------------

    [Fact]
    public void RequireBindImplementationTrueOmitsBindAsync()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel(requireBindImplementation: true)]
    public partial class CountRequireBindViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.DoesNotContain("BindAsync", viewSource);
        // BindAll is still emitted
        Assert.Contains("BindAll", viewSource);
    }

    // -------------------------------------------------------------------------
    // RequireBindImplementation=false (default) → BindAsync IS emitted
    // -------------------------------------------------------------------------

    [Fact]
    public void RequireBindImplementationFalseEmitsBindAsync()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountDefaultBindViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("BindAsync", viewSource);
    }

    // -------------------------------------------------------------------------
    // Non-readonly struct generates set accessor
    // -------------------------------------------------------------------------

    [Fact]
    public void RegularStructGeneratesSetAccessor()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial struct CountStructViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.Contains("get => field;", vmSource);
        Assert.Contains("set", vmSource);
        // Generated as struct, not class
        Assert.Contains("public partial struct CountStructViewModel", vmSource);
    }

    // -------------------------------------------------------------------------
    // Non-TMPro field binding uses direct assignment (_field.member = _viewModel.Prop)
    // -------------------------------------------------------------------------

    [Fact]
    public void NonTmproFieldBindingUsesDirectAssignment()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountDirectViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Image.fillAmount"")]
        public partial float Progress { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        // Direct assignment, not SetValue
        Assert.Contains("_progressImage.fillAmount = _viewModel.Progress;", viewSource);
        Assert.DoesNotContain("SetValue", viewSource);
    }

    // -------------------------------------------------------------------------
    // RectTransform.rect.size field binding uses SetSizeWithCurrentAnchors
    // -------------------------------------------------------------------------

    [Fact]
    public void RectTransformRectSizeBindingUsesSetSizeWithCurrentAnchors()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class RectSizeViewModel
    {
        [Bindings.Schema(""UnityEngine.RectTransform.rect.size"")]
        public partial UnityEngine.Vector2 Size { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("private global::UnityEngine.RectTransform _sizeRectTransform = null!;", viewSource);
        Assert.Contains("_sizeRectTransform.SetSizeWithCurrentAnchors(global::UnityEngine.RectTransform.Axis.Horizontal, _viewModel.Size.x);", viewSource);
        Assert.Contains("_sizeRectTransform.SetSizeWithCurrentAnchors(global::UnityEngine.RectTransform.Axis.Vertical, _viewModel.Size.y);", viewSource);
        Assert.DoesNotContain("global::UnityEngine.RectTransform.rect", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    [Fact]
    public void RectTransformRectSizeAndSizeDeltaWithSameIdShareComponentField()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class RectSizeViewModel
    {
        [Bindings.Schema(""UnityEngine.RectTransform.rect.size"", id: 1)]
        public partial UnityEngine.Vector2 Size { get; set; }

        [Bindings.Schema(""UnityEngine.RectTransform.sizeDelta"", id: 1)]
        public partial UnityEngine.Vector2 SizeDelta { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        const string fieldDeclaration = "private global::UnityEngine.RectTransform _sizeRectTransform = null!;";
        Assert.Contains(fieldDeclaration, viewSource);
        Assert.Equal(viewSource.IndexOf(fieldDeclaration, System.StringComparison.Ordinal), viewSource.LastIndexOf(fieldDeclaration, System.StringComparison.Ordinal));
        Assert.Contains("_sizeRectTransform.SetSizeWithCurrentAnchors(global::UnityEngine.RectTransform.Axis.Horizontal, _viewModel.Size.x);", viewSource);
        Assert.Contains("_sizeRectTransform.SetSizeWithCurrentAnchors(global::UnityEngine.RectTransform.Axis.Vertical, _viewModel.Size.y);", viewSource);
        Assert.Contains("_sizeRectTransform.sizeDelta = _viewModel.SizeDelta;", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // TMPro field binding with format → SetValue with format argument
    // -------------------------------------------------------------------------

    [Fact]
    public void TmproFieldBindingWithFormatUsesSetValueWithFormat()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountFormatViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"", format: ""N0"")]
        public partial int Count { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("SetValue(_countText, _viewModel.Count, \"N0\");", viewSource);
    }

    // -------------------------------------------------------------------------
    // Type-part field naming: a trailing underscore falls back to the class name
    // -------------------------------------------------------------------------

    [Fact]
    public void TypePartEndingWithUnderscoreGeneratesStableFieldName()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public sealed class Widget_
    {
        public int value { get; set; }
    }

    [Bindings.ViewModel]
    public partial class CountTrailingUnderscoreViewModel
    {
        [Bindings.Schema(""Bindings.Sample.Widget_.value"")]
        public partial int Count { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("private global::Bindings.Sample.Widget_ _countWidget_", viewSource);
        Assert.Contains("_countWidget_.value = _viewModel.Count;", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // Mixed explicit and default ids still use ViewModel member-based names
    // -------------------------------------------------------------------------

    [Fact]
    public void MixedExplicitAndDefaultIdsProduceMemberBasedFieldNames()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountMixedIdsViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 2)]
        public void Submit() { }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Cancel() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("_submitButton", viewSource);
        Assert.Contains("_cancelButton", viewSource);
    }

    [Fact]
    public void MixedExplicitAndDefaultIdsBindUsingMemberBasedFieldNames()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountMixedIdsBindingViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1)]
        public void Submit() { }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"")]
        public void Cancel() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        Assert.Contains("_submitButton.onClick.AddListener(_viewModel._submitAction)", viewSource);
        Assert.Contains("_cancelButton.onClick.AddListener(_viewModel._cancelAction)", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    [Fact]
    public void SameSimpleNameInDifferentNamespacesGeneratesUniqueHintNames()
    {
        const string userCode = @"
namespace First
{
    [Bindings.ViewModel]
    public partial class SharedViewModel { }
}

namespace Second
{
    [Bindings.ViewModel]
    public partial class SharedViewModel { }
}";

        _ = RunGenerator(userCode, out var runResult);

        Assert.DoesNotContain(runResult.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var hintNames = runResult.GeneratedTrees
            .Select(static tree => System.IO.Path.GetFileName(tree.FilePath))
            .ToArray();

        Assert.Equal(4, hintNames.Length);
        Assert.Contains("First.SharedViewModel.g.cs", hintNames);
        Assert.Contains("First.SharedView.g.cs", hintNames);
        Assert.Contains("Second.SharedViewModel.g.cs", hintNames);
        Assert.Contains("Second.SharedView.g.cs", hintNames);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    [Fact]
    public void SameSimpleNameInDifferentContainingTypesGeneratesUniqueHintNames()
    {
        const string userCode = @"
namespace Common
{
    public partial class OuterA
    {
        [Bindings.ViewModel]
        public partial class SharedViewModel { }
    }

    public partial class OuterB
    {
        [Bindings.ViewModel]
        public partial class SharedViewModel { }
    }
}";

        _ = RunGenerator(userCode, out var runResult);

        Assert.DoesNotContain(runResult.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var hintNames = runResult.GeneratedTrees
            .Select(static tree => System.IO.Path.GetFileName(tree.FilePath))
            .ToArray();

        Assert.Equal(4, hintNames.Length);
        Assert.Contains("Common.OuterA.SharedViewModel.g.cs", hintNames);
        Assert.Contains("Common.OuterA.SharedView.g.cs", hintNames);
        Assert.Contains("Common.OuterB.SharedViewModel.g.cs", hintNames);
        Assert.Contains("Common.OuterB.SharedView.g.cs", hintNames);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // Global namespace (no namespace declaration)
    // -------------------------------------------------------------------------

    [Fact]
    public void GlobalNamespaceViewModelGeneratesWithoutNamespace()
    {
        const string userCode = @"
[Bindings.ViewModel]
public partial class GlobalViewModel
{
    [Bindings.Schema(""TMPro.TMP_Text.text"")]
    public partial int Count { get; set; }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        // No namespace block — type appears at the top level
        Assert.DoesNotContain("namespace", vmSource);
        Assert.DoesNotContain("namespace", viewSource);
        // But the fully-qualified IViewModel reference must still have global:: prefix
        Assert.Contains("global::Bindings.IViewModel", vmSource);
    }

    // -------------------------------------------------------------------------
    // [Required] on property (not field) is collected for the constructor
    // -------------------------------------------------------------------------

    [Fact]
    public void ModelOnPropertyIsIncludedInConstructor()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountPropModelViewModel
    {
        [Bindings.Required]
        public object Model { get; }

        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        // [Required] on property → constructor param named after the property
        Assert.Contains("model,", vmSource);
    }

    [Fact]
    public void ClassGeneratesOnPostConstructHook()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public sealed class CounterModel
    {
        public int Count { get; } = 1;
    }

    [Bindings.ViewModel]
    public partial class CountPostConstructViewModel
    {
        [Bindings.Required]
        private readonly CounterModel _model;

        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }

        partial void OnPostConstruct()
        {
            Count = _model.Count;
        }
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.Contains("_publisher = publisher;", vmSource);
        Assert.Contains("OnPostConstruct();", vmSource);
        Assert.Contains("partial void OnPostConstruct();", vmSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    [Fact]
    public void StructDoesNotGenerateOnPostConstructHook()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial struct CountStructAfterConstructViewModel
    {
        [Bindings.Required]
        private readonly object _model;
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.DoesNotContain("OnPostConstruct", vmSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // BND002 on a method schema with id < -1
    // -------------------------------------------------------------------------

    [Fact]
    public void BND002NegativeSchemaIdOnMethodReportsError()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountMethodBnd002ViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: -3)]
        public void Increment() { }
    }
}";

        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(userCode),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        var bnd002 = runResult.Diagnostics.FirstOrDefault(static d => d.Id == "BND002");
        Assert.NotNull(bnd002);
        Assert.Equal(DiagnosticSeverity.Error, bnd002.Severity);
        Assert.Contains("-3", bnd002.GetMessage());
    }

    // -------------------------------------------------------------------------
    // Field and method with same explicit id share one View field (Case B combined)
    // -------------------------------------------------------------------------

    [Fact]
    public void InterleavedComponentTypesPreserveNamingDeclarationAndBindingOrder()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class InterleavedViewModel
    {
        [Bindings.Schema(""First.Widget.Value"", tooltip: ""First binding"")]
        [Bindings.Schema(""Second.Widget.Value"", tooltip: ""Second binding"")]
        [Bindings.Schema(""First.Widget.Value"", tooltip: ""Third binding"")]
        public partial int Value { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        // Names are assigned by type group, while declarations and bindings retain schema order.
        var firstDeclaration = viewSource.IndexOf("private global::First.Widget _valueWidget1");
        var secondDeclaration = viewSource.IndexOf("private global::Second.Widget _valueWidget3");
        var thirdDeclaration = viewSource.IndexOf("private global::First.Widget _valueWidget2");
        Assert.True(firstDeclaration >= 0);
        Assert.True(secondDeclaration > firstDeclaration);
        Assert.True(thirdDeclaration > secondDeclaration);

        var firstBinding = viewSource.IndexOf("_valueWidget1.Value = _viewModel.Value;");
        var secondBinding = viewSource.IndexOf("_valueWidget3.Value = _viewModel.Value;");
        var thirdBinding = viewSource.IndexOf("_valueWidget2.Value = _viewModel.Value;");
        Assert.True(firstBinding >= 0);
        Assert.True(secondBinding > firstBinding);
        Assert.True(thirdBinding > secondBinding);
    }

    [Fact]
    public void FieldAndMethodWithSameExplicitIdShareViewField()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountFieldMethodSharedViewModel
    {
        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1)]
        public partial bool Interactable { get; set; }

        [Bindings.Schema(""UnityEngine.UI.Button.onClick"", id: 1)]
        public void OnClick() { }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        // The field is encountered first and names the shared component.
        Assert.Contains("_interactableButton", viewSource);
        Assert.DoesNotContain("_onClickButton", viewSource);
        Assert.Contains("_interactableButton.onClick.AddListener(_viewModel._onClickAction)", viewSource);
    }

    // -------------------------------------------------------------------------
    // Inner class: [ViewModel] nested in one outer class
    // -------------------------------------------------------------------------

    [Fact]
    public void InnerViewModelWrapsInContainingClass()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public partial class Outer
    {
        [Bindings.ViewModel]
        public partial class Count1ViewModel
        {
            [Bindings.Schema(""TMPro.TMP_Text.text"")]
            public partial int Count { get; set; }
        }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);

        // ViewModel: wrapped in namespace + outer class + ViewModel class (all unindented)
        Assert.Contains("namespace Bindings.Sample", vmSource);
        Assert.Contains("public partial class Outer", vmSource);
        Assert.Contains("public partial class Count1ViewModel : global::Bindings.IViewModel", vmSource);

        // ViewModel body uses fixed 4-space indent
        Assert.Contains("    private readonly global::Bindings.IMvvmPublisher _publisher;", vmSource);
        Assert.Contains("    public partial int Count", vmSource);

        // Fully-qualified name includes the containing type
        Assert.Contains("global::Bindings.Sample.Outer.Count1ViewModel", vmSource);

        // View: also wrapped in outer class
        Assert.Contains("public partial class Outer", viewSource);
        Assert.Contains("public sealed partial class Count1View", viewSource);
        Assert.Contains("global::Bindings.Sample.Outer.Count1ViewModel", viewSource);
    }

    // -------------------------------------------------------------------------
    // Inner class: [ViewModel] nested in two outer classes
    // -------------------------------------------------------------------------

    [Fact]
    public void DoublyNestedViewModelWrapsInBothContainingClasses()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public partial class Outer
    {
        public partial class Middle
        {
            [Bindings.ViewModel]
            public partial class Count1ViewModel
            {
                [Bindings.Schema(""TMPro.TMP_Text.text"")]
                public partial int Count { get; set; }
            }
        }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);

        // Both containing classes are present (unindented)
        Assert.Contains("public partial class Outer", vmSource);
        Assert.Contains("public partial class Middle", vmSource);
        Assert.Contains("public partial class Count1ViewModel : global::Bindings.IViewModel", vmSource);

        // Fully-qualified name includes both containing types
        Assert.Contains("global::Bindings.Sample.Outer.Middle.Count1ViewModel", vmSource);

        // View also wraps both containing classes
        Assert.Contains("public partial class Outer", viewSource);
        Assert.Contains("public partial class Middle", viewSource);
        Assert.Contains("global::Bindings.Sample.Outer.Middle.Count1ViewModel", viewSource);
    }

    // -------------------------------------------------------------------------
    // Inner class without namespace
    // -------------------------------------------------------------------------

    [Fact]
    public void InnerViewModelInGlobalNamespaceWrapsInContainingClass()
    {
        const string userCode = @"
public partial class Outer
{
    [Bindings.ViewModel]
    public partial class Count1ViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);

        // No namespace block
        Assert.DoesNotContain("namespace", vmSource);

        // Outer class wrapping present
        Assert.Contains("public partial class Outer", vmSource);
        Assert.Contains("public partial class Count1ViewModel : global::Bindings.IViewModel", vmSource);

        // Fully-qualified name with global:: but no namespace
        Assert.Contains("global::Outer.Count1ViewModel", vmSource);
    }

    // -------------------------------------------------------------------------
    // Fixed indentation: namespace-present types use the same indent as no-namespace types
    // -------------------------------------------------------------------------

    [Fact]
    public void FixedIndentationClassBodyAlwaysUsesFourSpaces()
    {
        // With namespace
        const string withNs = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class CountIndentViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        // Without namespace
        const string withoutNs = @"
[Bindings.ViewModel]
public partial class CountIndentGlobalViewModel
{
    [Bindings.Schema(""TMPro.TMP_Text.text"")]
    public partial int Count { get; set; }
}";

        var (vmSourceWithNs, _) = RunGenerator(withNs);
        var (vmSourceNoNs, _) = RunGenerator(withoutNs);

        Assert.NotNull(vmSourceWithNs);
        Assert.NotNull(vmSourceNoNs);

        // With namespace: class at column 0 (no leading spaces)
        Assert.Contains("public partial class CountIndentViewModel : global::Bindings.IViewModel", vmSourceWithNs);
        Assert.DoesNotContain("    public partial class CountIndentViewModel", vmSourceWithNs);

        // Without namespace: class also at column 0
        Assert.Contains("public partial class CountIndentGlobalViewModel : global::Bindings.IViewModel", vmSourceNoNs);

        // Both have 4-space indented members
        Assert.Contains("    private readonly global::Bindings.IMvvmPublisher _publisher;", vmSourceWithNs);
        Assert.Contains("    private readonly global::Bindings.IMvvmPublisher _publisher;", vmSourceNoNs);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: inner class ViewModel generates compilable code
    // -------------------------------------------------------------------------

    [Fact]
    public void InnerViewModelGeneratedCodeCompiles()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public partial class Outer
    {
        [Bindings.ViewModel]
        public partial class Count1ViewModel
        {
            [Bindings.Schema(""TMPro.TMP_Text.text"")]
            public partial int Count { get; set; }
        }
    }
}";

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    [Fact]
    public void ViewModelNestedInStructGeneratesStructContainingDeclaration()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public partial struct Outer
    {
        [Bindings.ViewModel]
        public partial class CountInStructViewModel
        {
            [Bindings.Schema(""TMPro.TMP_Text.text"")]
            public partial int Count { get; set; }
        }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        Assert.Contains("public partial struct Outer", vmSource);
        Assert.Contains("public partial struct Outer", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: doubly-nested inner class ViewModel
    // -------------------------------------------------------------------------

    [Fact]
    public void DoublyNestedViewModelGeneratedCodeCompiles()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public partial class Outer
    {
        public partial class Middle
        {
            [Bindings.ViewModel]
            public partial class Count1ViewModel
            {
                [Bindings.Schema(""TMPro.TMP_Text.text"")]
                public partial int Count { get; set; }
            }
        }
    }
}";

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: internal top-level ViewModel
    // -------------------------------------------------------------------------

    [Fact]
    public void InternalTopLevelViewModelGeneratedCodeCompiles()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    internal partial class CountInternalViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        Assert.Contains("internal partial class CountInternalViewModel : global::Bindings.IViewModel", vmSource);
        Assert.Contains("internal sealed partial class CountInternalView", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: internal accessibility at mixed nesting levels
    // -------------------------------------------------------------------------

    [Fact]
    public void InternalTypesAtMixedNestingLevelsGenerateCompilableCode()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    internal partial class InternalOuter
    {
        public partial class PublicMiddle
        {
            [Bindings.ViewModel]
            internal partial class CountInternalViewModel
            {
                [Bindings.Schema(""TMPro.TMP_Text.text"")]
                public partial int Count { get; set; }
            }
        }
    }

    public partial class PublicOuter
    {
        internal partial class InternalMiddle
        {
            [Bindings.ViewModel]
            public partial class CountPublicViewModel
            {
                [Bindings.Schema(""TMPro.TMP_Text.text"")]
                public partial int Count { get; set; }
            }
        }
    }
}";

        var generator = new ViewModelGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);
        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[]
            {
                CSharpSyntaxTree.ParseText(AttributeStubs),
                CSharpSyntaxTree.ParseText(userCode),
            },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var generatedSources = driver.RunGenerators(compilation).GetRunResult().GeneratedTrees
            .Select(static tree => tree.GetText().ToString())
            .ToArray();

        Assert.Contains(generatedSources, static source =>
            source.Contains("internal partial class InternalOuter")
            && source.Contains("public partial class PublicMiddle")
            && source.Contains("internal partial class CountInternalViewModel : global::Bindings.IViewModel"));
        Assert.Contains(generatedSources, static source =>
            source.Contains("public partial class PublicOuter")
            && source.Contains("internal partial class InternalMiddle")
            && source.Contains("public partial class CountPublicViewModel : global::Bindings.IViewModel"));

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: all supported target accessibility values
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("private")]
    [InlineData("private protected")]
    [InlineData("protected")]
    [InlineData("internal")]
    [InlineData("protected internal")]
    [InlineData("public")]
    public void NestedViewModelPreservesDeclaredAccessibility(string accessibility)
    {
        var userCode = $@"
namespace Bindings.Sample
{{
    public partial class Outer
    {{
        [Bindings.ViewModel]
        {accessibility} partial class CountAccessibilityViewModel
        {{
            [Bindings.Schema(""TMPro.TMP_Text.text"")]
            public partial int Count {{ get; set; }}
        }}
    }}
}}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        Assert.Contains($"{accessibility} partial class CountAccessibilityViewModel : global::Bindings.IViewModel", vmSource);
        Assert.Contains($"{accessibility} sealed partial class CountAccessibilityView", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: all supported containing-type accessibility values
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("private")]
    [InlineData("private protected")]
    [InlineData("protected")]
    [InlineData("internal")]
    [InlineData("protected internal")]
    [InlineData("public")]
    public void ContainingTypePreservesDeclaredAccessibility(string accessibility)
    {
        var userCode = $@"
namespace Bindings.Sample
{{
    public partial class Outer
    {{
        {accessibility} partial class Middle
        {{
            [Bindings.ViewModel]
            public partial class CountAccessibilityViewModel
            {{
                [Bindings.Schema(""TMPro.TMP_Text.text"")]
                public partial int Count {{ get; set; }}
            }}
        }}
    }}
}}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        Assert.Contains($"{accessibility} partial class Middle", vmSource);
        Assert.Contains($"{accessibility} partial class Middle", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: omitted nested accessibility is implicitly private
    // -------------------------------------------------------------------------

    [Fact]
    public void ImplicitlyPrivateNestedTypesGeneratePrivateDeclarations()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    public partial class Outer
    {
        partial class Middle
        {
            [Bindings.ViewModel]
            partial class CountImplicitPrivateViewModel
            {
                [Bindings.Schema(""TMPro.TMP_Text.text"")]
                public partial int Count { get; set; }
            }
        }
    }
}";

        var (vmSource, viewSource) = RunGenerator(userCode);

        Assert.NotNull(vmSource);
        Assert.NotNull(viewSource);
        Assert.Contains("private partial class Middle", vmSource);
        Assert.Contains("private partial class CountImplicitPrivateViewModel : global::Bindings.IViewModel", vmSource);
        Assert.Contains("private partial class Middle", viewSource);
        Assert.Contains("private sealed partial class CountImplicitPrivateView", viewSource);

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // End-to-end compilation: top-level (non-nested) ViewModel still compiles
    // -------------------------------------------------------------------------

    [Fact]
    public void TopLevelViewModelGeneratedCodeCompiles()
    {
        const string userCode = @"
namespace Bindings.Sample
{
    [Bindings.ViewModel]
    public partial class Count1ViewModel
    {
        [Bindings.Schema(""TMPro.TMP_Text.text"")]
        public partial int Count { get; set; }
    }
}";

        var errors = RunGeneratorAndCompile(userCode);
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // GetBindingPath: object overload — expression contains "Resolver." prefix
    // -------------------------------------------------------------------------

    [Fact]
    public void GetBindingPath_ObjectOverloadWithResolverPrefix_ExtractsPath()
    {
        // Using a static readonly (non-const) field forces the object overload.
        // CallerArgumentExpression captures "Resolver.TMPro_TMP_Text_text", so
        // GetBindingPath strips the "Resolver." prefix and returns "TMPro_TMP_Text_text".
        const string userCode = @"
namespace Bindings.Sample
{
    public static class Resolver
    {
        public static readonly int TMPro_TMP_Text_text = 0;
    }

    [Bindings.ViewModel]
    public partial class CountObjectPath1ViewModel
    {
        [Bindings.Schema(Resolver.TMPro_TMP_Text_text)]
        public partial int Count { get; set; }
    }
}";

        var (_, viewSource) = RunGenerator(userCode);

        Assert.NotNull(viewSource);
        // Binding path is extracted as "TMPro_TMP_Text_text" → type part "TMPro_TMP_Text", member "text"
        Assert.Contains("_countText", viewSource);
    }

    // -------------------------------------------------------------------------
    // GetBindingPath: object overload — expression has no "Resolver." prefix
    // -------------------------------------------------------------------------

    [Fact]
    public void GetBindingPath_ObjectOverloadWithoutResolverPrefix_UsesExpressionAsPath()
    {
        // A static readonly field whose name has no "Resolver." → path = rawExpr directly.
        const string userCode = @"
namespace Bindings.Sample
{
    public static class MyPaths
    {
        public static readonly int SomeValue = 0;
    }

    [Bindings.ViewModel]
    public partial class CountObjectRaw1ViewModel
    {
        [Bindings.Schema(MyPaths.SomeValue)]
        public partial int Count { get; set; }
    }
}";

        var (vmSource, _) = RunGenerator(userCode);

        // Generator runs without crashing; ViewModel source is produced
        Assert.NotNull(vmSource);
    }
}