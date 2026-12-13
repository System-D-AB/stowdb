using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace Stow.Examples.Tests;

/// <summary>
/// Spec 020 R5: StowDB.Client works as a user gets it. The client is packed from this build, at a version no other run
/// uses, into a folder feed; a new project outside the repository installs it from there (and its dependencies from
/// nuget.org), builds, and runs against a real server; a second project, with a query StowDB cannot answer, does not
/// build, because the analyzer came with the package.
/// </summary>
[Collection("examples")]
public sealed class PackageTests(ExampleServer server) : IDisposable
{
    private readonly string _work = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "stowdb-package-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static readonly string Version = $"2.0.0-test.{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(100, 999)}";

    /// <summary>The configuration this test assembly was built in; the client is packed from the same build.</summary>
    private static string Configuration =>
        AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";

    private const string Model = """
        [Box("notes")]
        public sealed class Note
        {
            public Guid Id { get; set; }

            [Indexed] public string Author { get; set; } = "";
            public string Text { get; set; } = "";
            [Indexed] public bool Done { get; set; }
        }
        """;

    private const string Program = """
        using Stow.Client;

        var url = Environment.GetEnvironmentVariable("STOWDB_URL")!;
        var token = Environment.GetEnvironmentVariable("STOWDB_TOKEN")!;
        var database = "pkg-" + Guid.NewGuid().ToString("N")[..8];

        await using var stow = StowClient.FromConnectionString($"Server={url};Token={token}");
        (await stow.Admin.CreateDatabaseAsync(database)).ValueOrThrow();
        try
        {
            var db = stow.GetDatabase(database);
            await db.DeclareAsync([typeof(Note)]);

            var notes = db.Box<Note>();
            (await notes.InsertAsync(new Note { Author = "Ada", Text = "from the package" })).ValueOrThrow();

            var found = await notes.Query().Where(n => n.Author == "Ada").ToListAsync();
            Console.WriteLine($"found {found.Count}: {found[0].Text}");
        }
        finally
        {
            await stow.Admin.DropDatabaseAsync(database);
        }

        """ + Model;

    private const string Refused = """
        using Stow.Client;

        await using var stow = StowClient.FromConnectionString("Server=http://127.0.0.1:5500;Token=stow_admin_admin");
        var open = await stow.GetDatabase("shop").Box<Note>().Query().Where(n => !n.Done).ToListAsync();

        """ + Model;

    [Fact]
    public async Task The_package_holds_the_client_its_documentation_and_the_analyzer()
    {
        var package = await PackAsync();

        using var zip = ZipFile.OpenRead(package);
        zip.Entries.Select(e => e.FullName)
            .Where(name => !name.StartsWith("_rels/", StringComparison.Ordinal) && !name.StartsWith("package/", StringComparison.Ordinal)
                           && name != "[Content_Types].xml")
            .Order(StringComparer.Ordinal)
            .Should().Equal(
                "README.md",
                "StowDB.Client.nuspec",
                "analyzers/dotnet/cs/Stow.Analyzers.dll",
                "icon.png",
                "lib/net10.0/Stow.Client.dll",
                "lib/net10.0/Stow.Client.xml");

        // R2.2: the packed package depends on the four abstractions and nothing else: no StowDB project, no Roslyn.
        using var nuspec = zip.GetEntry("StowDB.Client.nuspec")!.Open();
        var metadata = XDocument.Load(nuspec).Root!.Elements().Single(e => e.Name.LocalName == "metadata");
        metadata.Descendants().Where(e => e.Name.LocalName == "dependency").Select(e => (string)e.Attribute("id")!)
            .Order(StringComparer.Ordinal)
            .Should().Equal(
                "Microsoft.Extensions.DependencyInjection.Abstractions", "Microsoft.Extensions.Hosting.Abstractions",
                "Microsoft.Extensions.Http", "Microsoft.Extensions.Options");
        metadata.Elements().Single(e => e.Name.LocalName == "authors").Value.Should().Be("System D AB");
        metadata.Elements().Single(e => e.Name.LocalName == "license").Value.Should().Be("Apache-2.0");
    }

    [Fact]
    public async Task A_new_project_installs_the_package_and_runs_against_a_server()
    {
        var feed = Path.GetDirectoryName(await PackAsync())!;
        var project = CreateProject("app", feed, Program);

        var built = await DotnetAsync(project, "build", "-c", "Release", "--nologo", "--disable-build-servers");
        built.Exit.Should().Be(0, $"a project that references StowDB.Client builds\n{built}");

        var ran = await DotnetAsync(project, "run", "-c", "Release", "--no-build");
        ran.Exit.Should().Be(0, $"the program runs against the server\n{ran}");
        ran.Output.Should().Contain("found 1: from the package");
    }

    [Fact]
    public async Task The_analyzer_arrives_with_the_package()
    {
        var feed = Path.GetDirectoryName(await PackAsync())!;
        var project = CreateProject("refused", feed, Refused);

        var built = await DotnetAsync(project, "build", "-c", "Release", "--nologo", "--disable-build-servers");
        built.Exit.Should().NotBe(0, $"a negated query does not build\n{built}");
        (built.Output + built.Error).Should().Contain("STOW002", "the analyzer in the package refuses it");
    }

    /// <summary>Packs this build's client into a feed of its own and returns the package's path.</summary>
    private async Task<string> PackAsync()
    {
        var feed = Directory.CreateDirectory(Path.Combine(_work, "feed")).FullName;
        var packed = await Ran.RunAsync("dotnet",
            ["pack", Path.Combine(Repo.Root, "src", "Stow.Client", "Stow.Client.csproj"), "-c", Configuration, "--no-build",
             "-o", feed, "--nologo", $"/p:Version={Version}"],
            Repo.Root, timeout: TimeSpan.FromMinutes(3));
        packed.Exit.Should().Be(0, $"the client packs\n{packed}");
        return Path.Combine(feed, $"StowDB.Client.{Version}.nupkg");
    }

    /// <summary>
    /// A console project outside the repository, so none of its build settings apply. Packages are restored into a
    /// folder of this run's own, so a package of the same id cached by another run is never used.
    /// </summary>
    private string CreateProject(string name, string feed, string program)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_work, name)).FullName;
        var userPackages = System.Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                           ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".nuget", "packages");

        File.WriteAllText(Path.Combine(dir, name + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="StowDB.Client" Version="{Version}" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(dir, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{Path.Combine(_work, "packages")}" />
              </config>
              <fallbackPackageFolders>
                <add key="user" value="{userPackages}" />
              </fallbackPackageFolders>
              <packageSources>
                <clear />
                <add key="local" value="{feed}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """);
        File.WriteAllText(Path.Combine(dir, "Program.cs"), program);
        return dir;
    }

    private Task<Ran> DotnetAsync(string project, params string[] args) =>
        Ran.RunAsync("dotnet", args, project, server.Environment, TimeSpan.FromMinutes(4));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file; the folder is in the temporary directory.
        }
    }
}
