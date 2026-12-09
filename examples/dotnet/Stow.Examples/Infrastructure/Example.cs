namespace Stow.Examples;

/// <summary>One task the guide shows, and the check of its answer (spec 018 design § 2).</summary>
public interface IExample
{
    Task RunAsync(Scene scene, CancellationToken ct);
}

/// <summary>The example's name: the guide's marker, the TypeScript twin's path, and the runner's argument.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ExampleAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>An example's answer was not the one it expected.</summary>
public sealed class ExpectationFailed(string message) : Exception(message);
