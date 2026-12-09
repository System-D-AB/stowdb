using System.Reflection;
using Stow.Examples;

// Runs one example by name, or every example, against the server at STOWDB_URL with STOWDB_TOKEN
// (default http://127.0.0.1:5500 and the development token):
//
//   dotnet run --project examples/dotnet/Stow.Examples -- queries/range-on-a-number
//   dotnet run --project examples/dotnet/Stow.Examples

var examples = Examples.All();
var chosen = args.Length == 0 ? examples : examples.Where(e => args.Contains(e.Name)).ToList();
if (chosen.Count == 0)
{
    Console.Error.WriteLine($"No example is named {string.Join(", ", args)}. The examples are:");
    foreach (var e in examples) Console.Error.WriteLine($"  {e.Name}");
    return 2;
}

var failed = 0;
foreach (var (name, type) in chosen)
{
    Console.WriteLine($"--- {name}");
    try
    {
        await Examples.RunAsync(name, type, Console.Out, CancellationToken.None);
    }
    catch (Exception e)
    {
        failed++;
        Console.WriteLine($"FAILED: {e.GetType().Name}: {e.Message}");
    }
}

Console.WriteLine(failed == 0 ? $"All {chosen.Count} examples answered as expected." : $"{failed} of {chosen.Count} examples failed.");
return failed == 0 ? 0 : 1;

namespace Stow.Examples
{
    /// <summary>The examples in this assembly, by name.</summary>
    public static class Examples
    {
        public static List<(string Name, Type Type)> All() =>
            typeof(Examples).Assembly.GetTypes()
                .Select(t => (Type: t, Attribute: t.GetCustomAttribute<ExampleAttribute>()))
                .Where(x => x.Attribute is not null && typeof(IExample).IsAssignableFrom(x.Type))
                .Select(x => (x.Attribute!.Name, x.Type))
                .OrderBy(x => x.Name, StringComparer.Ordinal)
                .ToList();

        /// <summary>Runs one example in a scene of its own; the scene is dropped whatever the outcome.</summary>
        public static async Task RunAsync(string name, Type type, TextWriter output, CancellationToken ct)
        {
            // Numbers print the same on every machine, so the expected answers can be written once.
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            var example = (IExample)Activator.CreateInstance(type)!;
            await using var scene = await Scene.CreateAsync(name, output, ct: ct);
            await example.RunAsync(scene, ct);
        }
    }
}
