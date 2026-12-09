using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Xunit;

// Tests here capture the console and change the working directory, both process-wide; they run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Stow.Server.Host.Tests;

/// <summary>A port nothing listens on, found by asking the system for one and releasing it.</summary>
internal static class FreePort
{
    public static int Find()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>A temporary folder, deleted when the test ends.</summary>
internal sealed class Scratch : IDisposable
{
    public Scratch(string name)
    {
        Root = Path.Combine(Path.GetTempPath(), $"stowdbs-{name}-{Guid.NewGuid():N}"[..40]);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Sub(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public string File(string name, string content)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Runs <c>stowdbs</c>'s own entry point in this process with the console captured.</summary>
internal static class Stowdbs
{
    /// <summary>An environment with no variable in it, so the machine's own can never change an assertion.</summary>
    public static Hashtable NoEnvironment => [];

    public static async Task<(int Exit, string Out, string Error)> RunAsync(IDictionary environment, params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            return (await Program.RunAsync(args, environment), output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    public static Task<(int Exit, string Out, string Error)> RunAsync(params string[] args) => RunAsync(NoEnvironment, args);
}
