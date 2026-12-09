using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Stow.Http.Conformance.Suites;

public sealed class AuthAbsenceGuardTests
{
    [Fact]
    public void TestSuiteSource_ContainsNoAuthReferences_OutsideFixture()
    {
        // R0.1 / Task A3: Test bodies must not construct or reference auth tokens or credentials.
        var baseDir = AppContext.BaseDirectory;
        // Find project root for Stow.Http.Conformance
        var dir = new DirectoryInfo(baseDir);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.Http.Conformance.csproj")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("Project directory for Stow.Http.Conformance should be discoverable");

        // R0.1 / Task A3: Test bodies must not construct or reference auth tokens or credentials.
        var forbiddenPattern = new Regex(@"\b(bearer|token|authorization|credential)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        var csFiles = Directory.GetFiles(dir!.FullName, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Replace('\\', '/').Contains("/bin/") &&
                        !f.Replace('\\', '/').Contains("/obj/") &&
                        !f.Replace('\\', '/').Contains("/Fixture/") &&
                        !Path.GetFileName(f).Equals(nameof(AuthAbsenceGuardTests) + ".cs", StringComparison.OrdinalIgnoreCase))
            .ToList();

        csFiles.Should().NotBeEmpty("There should be C# test files to guard");

        var violations = (from file in csFiles
            let rawContent = File.ReadAllText(file)
            let sanitized = Regex.Replace(rawContent, @"\bcontinuation[_\s]*token\w*", "", RegexOptions.IgnoreCase)
            where forbiddenPattern.IsMatch(sanitized)
            select Path.GetRelativePath(dir.FullName, file)).ToList();

        violations.Should().BeEmpty("No test file outside Fixture/ may contain authentication references (R0.1)");
    }
}
