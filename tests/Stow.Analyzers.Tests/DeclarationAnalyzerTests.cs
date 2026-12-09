using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stow.Client;
using Stow.Client.Mapping;
using Stow.Client.Serialization;
using Xunit;

namespace Stow.Analyzers.Tests;

/// <summary>Spec 013 R9: the analyzers read the declarations the client declares.</summary>
public class DeclarationAnalyzerTests
{
    private const string Usings = "using System; using System.Collections.Generic; using Stow.Client;\n";

    [Fact]
    public async Task A_member_leading_a_compound_index_is_indexed_and_a_compound_covers_a_sort()
    {
        var code = Usings + @"
[Box(""orders"")]
[Index(""ix_status_placed"", nameof(Order.Status), nameof(Order.PlacedAt))]
public class Order
{
    public Guid Id { get; set; }
    public string Status { get; set; } = """";
    public DateTime PlacedAt { get; set; }
    [Indexed(Kind = IndexKind.Range)] public decimal Total { get; set; }
}

public class TestClass
{
    public void Test(IStowQuery<Order> query)
    {
        query.Where(o => o.Status == ""open"").OrderByDescending(o => o.PlacedAt);
        query.OrderBy(o => o.Total);
    }
}";
        (await AnalyzerTests.GetDiagnosticsAsync(code, new QueryAnalyzer())).Should().BeEmpty();
    }

    [Fact]
    public async Task An_unindexable_member_a_folded_number_and_a_wrong_kind_are_STOW007()
    {
        var code = Usings + @"
[Box(""bad"")]
public class Bad
{
    public Guid Id { get; set; }
    [Indexed] public Dictionary<string, int> Map { get; set; } = new();
    [Indexed(IgnoreCase = true)] public int Count { get; set; }
    [Indexed(Kind = IndexKind.Unique)] public string Email { get; set; } = """";
    [Indexed] public List<string> Tags { get; set; } = new();
}";
        var diagnostics = await AnalyzerTests.GetDiagnosticsAsync(code, new DeclarationAnalyzer());

        diagnostics.Where(d => d.Id == "STOW007").Select(d => d.GetMessage()).Should().SatisfyRespectively(
            m => m.Should().Contain("Map"),
            m => m.Should().Contain("IgnoreCase"),
            m => m.Should().Contain("Unique = true"));
    }

    [Fact]
    public async Task An_unknown_member_and_a_name_used_twice_are_STOW008()
    {
        var code = Usings + @"
public class Line { public string Sku { get; set; } = """"; }

[Box(""bad"")]
[Index(""ix_lines"", ""Tier"", ""Lines[].Sku"")]
[Index(""ix_nope"", ""Tier"", ""Nope"")]
[Index(""ix_tier"", ""Tier"", ""Lines[].Sku"")]
[Index(""ix_single"", ""Tier"")]
public class Bad
{
    public Guid Id { get; set; }
    public List<Line> Lines { get; set; } = new();
    [Indexed] public string Tier { get; set; } = """";
}";
        var diagnostics = await AnalyzerTests.GetDiagnosticsAsync(code, new DeclarationAnalyzer());

        diagnostics.Where(d => d.Id == "STOW008").Select(d => d.GetMessage()).Should().SatisfyRespectively(
            m => m.Should().Contain("Nope"),
            m => m.Should().Contain("one member"),
            m => m.Should().Contain("ix_tier"));
    }

    [Fact]
    public async Task Indexed_inside_an_embedded_class_is_checked_and_named_by_its_path()
    {
        var code = Usings + @"
public class Place
{
    [Indexed] public string City { get; set; } = """";
    [Indexed] public Dictionary<string, int> Bad { get; set; } = new();
}

public class Tag { [Indexed(Name = ""ix_tag"")] public string Value { get; set; } = """"; }

[Box(""orders"")]
public class Order
{
    public Guid Id { get; set; }
    public Place ShipTo { get; set; } = new();
    public Place BillTo { get; set; } = new();
    public Tag A { get; set; } = new();
    public Tag B { get; set; } = new();
}";
        var diagnostics = await AnalyzerTests.GetDiagnosticsAsync(code, new DeclarationAnalyzer());

        diagnostics.Where(d => d.Id == "STOW007").Should().ContainSingle().Which.GetMessage().Should().Contain("Place.Bad");
        diagnostics.Where(d => d.Id == "STOW008").Select(d => d.GetMessage()).Should().ContainSingle()
            .Which.Should().Contain("ix_tag", "ShipTo and BillTo get ix_shipTo_city and ix_billTo_city; one explicit name embedded twice repeats");
    }

    public enum Shade { Red }

    private static readonly (string Property, string CSharp, Type Clr)[] Table =
    [
        ("A", "string", typeof(string)), ("B", "char", typeof(char)), ("C", "byte", typeof(byte)), ("D", "int", typeof(int)),
        ("E", "long", typeof(long)), ("F", "uint", typeof(uint)), ("G", "float", typeof(float)), ("H", "double", typeof(double)),
        ("I", "decimal", typeof(decimal)), ("J", "bool", typeof(bool)), ("K", "DateTime", typeof(DateTime)),
        ("L", "DateTimeOffset", typeof(DateTimeOffset)), ("M", "Guid", typeof(Guid)), ("N", "Shade", typeof(Shade)),
        ("O", "int?", typeof(int?)), ("P", "List<string>", typeof(List<string>)), ("Q", "int[]", typeof(int[])),
        ("R", "IEnumerable<Guid>", typeof(IEnumerable<Guid>)), ("S", "Dictionary<string, int>", typeof(Dictionary<string, int>)),
        ("T", "object", typeof(object)), ("U", "int[][]", typeof(int[][])), ("V", "Uri", typeof(Uri)),
    ];

    /// <summary>D3: the analyzer's copy of R2.2 and R1.5 agrees with the client's, row by row.</summary>
    [Fact]
    public void The_analyzers_rules_agree_with_the_clients()
    {
        var source = Usings + "public enum Shade { Red }\npublic class All {\n"
            + string.Join("\n", Table.Select(r => $"    public {r.CSharp} {r.Property} {{ get; set; }}")) + "\n}";
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var compilation = CSharpCompilation.Create("Agreement", [CSharpSyntaxTree.ParseText(source)],
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Collections.dll")),
            MetadataReference.CreateFromFile(typeof(Uri).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(BoxAttribute).Assembly.Location),
        ], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        var type = compilation.GetTypeByMetadataName("All")!;
        var serializer = new StowSerializer(new StowClientOptions());

        foreach (var (property, _, clr) in Table)
        {
            var symbol = type.GetMembers(property).OfType<IPropertySymbol>().Single();
            var analyzer = DeclarationRules.DeclaredTypeOf(symbol.Type);
            (string, bool)? client;
            try
            {
                client = DeclaredTypes.Of(clr, serializer, property);
            }
            catch (StowMappingException)
            {
                client = null;
            }

            analyzer.Should().Be(client, $"{clr.Name} is declared alike by the analyzer and the client");
        }

        foreach (var path in new[] { "customerId", "shipTo.city", "lines[].sku", "a__b", "x[]" })
        {
            DeclarationRules.IndexName(path).Should().Be(IndexNames.For(path));
        }
    }
}
