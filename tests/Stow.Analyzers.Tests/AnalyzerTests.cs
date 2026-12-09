using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Stow.Client;
using Stow.Analyzers;
using Stow.Client;
using Xunit;

namespace Stow.Analyzers.Tests;

public class AnalyzerTests
{
    internal static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(string source, DiagnosticAnalyzer analyzer)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);

        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Collections.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Linq.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Linq.Expressions.dll")),
            MetadataReference.CreateFromFile(typeof(Stow.Client.BoxAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Stow.Client.StowClient).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute).Assembly.Location)
        };

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilerDiags = compilation.GetDiagnostics();
        var errors = compilerDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Compilation errors: " + string.Join("\n", errors.Select(e => e.ToString())));
        }

        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer));
        return await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Fact]
    public async Task QueryAnalyzer_Flags_UnindexedPropertyInWhere()
    {
        var code = @"
using System;
using Stow.Client;
using Stow.Client;

public class Order
{
    public Guid Id { get; set; }
    public string Status { get; set; }
}

public class TestClass
{
    public void Test(IStowQuery<Order> query)
    {
        query.Where(o => o.Status == ""open"");
    }
}";

        var diagnostics = await GetDiagnosticsAsync(code, new QueryAnalyzer());

        diagnostics.Should().ContainSingle(d => d.Id == "STOW001" && d.GetMessage().Contains("Status"));
    }

    [Fact]
    public async Task QueryAnalyzer_Allows_IndexedPropertyInWhere()
    {
        var code = @"
using System;
using Stow.Client;
using Stow.Client;

public class Order
{
    public Guid Id { get; set; }
    [Indexed]
    public string Status { get; set; }
}

public class TestClass
{
    public void Test(IStowQuery<Order> query)
    {
        query.Where(o => o.Status == ""open"");
    }
}";

        var diagnostics = await GetDiagnosticsAsync(code, new QueryAnalyzer());

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task QueryAnalyzer_Flags_UnboundedNegation()
    {
        var code = @"
using System;
using Stow.Client;
using Stow.Client;

public class Order
{
    public Guid Id { get; set; }
    [Indexed]
    public bool IsActive { get; set; }
}

public class TestClass
{
    public void Test(IStowQuery<Order> query)
    {
        query.Where(o => !o.IsActive);
    }
}";

        var diagnostics = await GetDiagnosticsAsync(code, new QueryAnalyzer());

        diagnostics.Should().ContainSingle(d => d.Id == "STOW002");
    }

    [Fact]
    public async Task QueryAnalyzer_Flags_OrderBy_OnNonRangeIndexedProperty()
    {
        var code = @"
using System;
using Stow.Client;
using Stow.Client;

public class Order
{
    public Guid Id { get; set; }
    [Indexed]
    public string Status { get; set; }
}

public class TestClass
{
    public void Test(IStowQuery<Order> query)
    {
        query.OrderBy(o => o.Status);
    }
}";

        var diagnostics = await GetDiagnosticsAsync(code, new QueryAnalyzer());

        diagnostics.Should().ContainSingle(d => d.Id == "STOW003" && d.GetMessage().Contains("Status"));
    }

    // ---- STOW004: the id rules of spec 010 R2 ----

    private const string Usings = "using System;\nusing System.Text.Json.Serialization;\nusing Stow.Client;\n";

    private static Task<ImmutableArray<Diagnostic>> IdDiagnostics(string type) =>
        GetDiagnosticsAsync(Usings + "[Box(\"items\")]\n" + type, new DocumentIdAnalyzer());

    [Fact]
    public async Task DocumentIdAnalyzer_Allows_ClassWithGuidOrStringId()
    {
        (await IdDiagnostics("public class Item { public Guid Id { get; set; } public string Title { get; set; } }")).Should().BeEmpty();
        (await IdDiagnostics("public class Item { public string Id { get; set; } }")).Should().BeEmpty();
        (await IdDiagnostics("public class Item { [StowId] public Guid Key { get; set; } }")).Should().BeEmpty();
    }

    [Fact]
    public async Task DocumentIdAnalyzer_Allows_ClassWithoutAnId()
    {
        (await IdDiagnostics("public class Item { public string Title { get; set; } }")).Should().BeEmpty(
            "a type may have no id property; the server makes its id (spec 010 R2.5)");
    }

    [Fact]
    public async Task DocumentIdAnalyzer_Flags_AnIdOfTheWrongType()
    {
        (await IdDiagnostics("public class Item { public long Id { get; set; } }"))
            .Should().ContainSingle(d => d.Id == "STOW004" && d.GetMessage().Contains("Guid or a string"));
    }

    [Fact]
    public async Task DocumentIdAnalyzer_Flags_TwoIdProperties()
    {
        (await IdDiagnostics("public class Item { [StowId] public Guid A { get; set; } [StowId] public Guid B { get; set; } }"))
            .Should().ContainSingle(d => d.Id == "STOW004" && d.GetMessage().Contains("one id property"));
    }

    [Fact]
    public async Task DocumentIdAnalyzer_Flags_StowFieldOnTheId()
    {
        (await IdDiagnostics("public class Item { [StowId, StowField(\"key\")] public Guid Key { get; set; } }"))
            .Should().ContainSingle(d => d.Id == "STOW004" && d.GetMessage().Contains("always stored as 'id'"));
    }

    [Fact]
    public async Task DocumentIdAnalyzer_Flags_ATypeNameIdThatIsNotTheId()
    {
        (await IdDiagnostics("public class Item { public Guid ItemId { get; set; } }"))
            .Should().ContainSingle(d => d.Id == "STOW004" && d.GetMessage().Contains("[StowId]"),
                "before spec 010 the client guessed ItemId was the id; now it is an ordinary field unless marked");
    }

    // ---- STOW006: [StowField] and [JsonPropertyName] disagree ----

    [Fact]
    public async Task FieldNameAnalyzer_Flags_DisagreeingNames_OnlyWhenTheyDiffer()
    {
        var differ = await GetDiagnosticsAsync(
            Usings + "public class C { [StowField(\"ref_no\")] [JsonPropertyName(\"reference\")] public string R { get; set; } }",
            new FieldNameAnalyzer());
        differ.Should().ContainSingle(d => d.Id == "STOW006" && d.GetMessage().Contains("ref_no") && d.GetMessage().Contains("reference"));

        var agree = await GetDiagnosticsAsync(
            Usings + "public class C { [StowField(\"r\")] [JsonPropertyName(\"r\")] public string R { get; set; } }",
            new FieldNameAnalyzer());
        agree.Should().BeEmpty();
    }
}
