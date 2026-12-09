using System;
using System.Collections.Generic;
using FluentAssertions;
using Stow.Server.Auth;
using Xunit;

namespace Stow.Server.Tests;

public class AuthorizerTests
{
    private readonly Authorizer _authorizer = new();

    [Fact]
    public void AdminPrincipal_CanPerformAllOperations()
    {
        var admin = new Principal("root", PrincipalKind.User, new Dictionary<string, StowRole> { ["*"] = StowRole.Admin });

        _authorizer.Authorize(admin, "mydb", StowOperation.PointRead).Should().BeTrue();
        _authorizer.Authorize(admin, "mydb", StowOperation.Query).Should().BeTrue();
        _authorizer.Authorize(admin, "mydb", StowOperation.SchemaRead).Should().BeTrue();
        _authorizer.Authorize(admin, "mydb", StowOperation.Write).Should().BeTrue();
        _authorizer.Authorize(admin, "mydb", StowOperation.Delete).Should().BeTrue();
        _authorizer.Authorize(admin, "mydb", StowOperation.SchemaWrite).Should().BeTrue();
        _authorizer.Authorize(admin, "mydb", StowOperation.SystemAdmin).Should().BeTrue();
    }

    [Fact]
    public void OwnerRole_CanPerformDdlAndDml()
    {
        var owner = new Principal("app-owner", PrincipalKind.User, new Dictionary<string, StowRole> { ["crm"] = StowRole.Owner });

        _authorizer.Authorize(owner, "crm", StowOperation.PointRead).Should().BeTrue();
        _authorizer.Authorize(owner, "crm", StowOperation.Query).Should().BeTrue();
        _authorizer.Authorize(owner, "crm", StowOperation.SchemaRead).Should().BeTrue();
        _authorizer.Authorize(owner, "crm", StowOperation.Write).Should().BeTrue();
        _authorizer.Authorize(owner, "crm", StowOperation.Delete).Should().BeTrue();
        _authorizer.Authorize(owner, "crm", StowOperation.SchemaWrite).Should().BeTrue();

        // SystemAdmin is not permitted for database owner
        _authorizer.Authorize(owner, "crm", StowOperation.SystemAdmin).Should().BeFalse();
    }

    [Fact]
    public void WriterRole_CannotPerformDdl_R4_3_C2()
    {
        var writer = new Principal("app-writer", PrincipalKind.User, new Dictionary<string, StowRole> { ["crm"] = StowRole.Writer });

        // DML allowed
        _authorizer.Authorize(writer, "crm", StowOperation.PointRead).Should().BeTrue();
        _authorizer.Authorize(writer, "crm", StowOperation.Query).Should().BeTrue();
        _authorizer.Authorize(writer, "crm", StowOperation.SchemaRead).Should().BeTrue();
        _authorizer.Authorize(writer, "crm", StowOperation.Write).Should().BeTrue();
        _authorizer.Authorize(writer, "crm", StowOperation.Delete).Should().BeTrue();

        // R4.3, C2: DDL (create/drop boxes/indexes) strictly forbidden for Writer
        _authorizer.Authorize(writer, "crm", StowOperation.SchemaWrite).Should().BeFalse();
    }

    [Fact]
    public void ReaderRole_CannotWriteOrDdl_R4_2_C2()
    {
        var reader = new Principal("app-reader", PrincipalKind.User, new Dictionary<string, StowRole> { ["crm"] = StowRole.Reader });

        // Read operations allowed
        _authorizer.Authorize(reader, "crm", StowOperation.PointRead).Should().BeTrue();
        _authorizer.Authorize(reader, "crm", StowOperation.Query).Should().BeTrue();
        _authorizer.Authorize(reader, "crm", StowOperation.SchemaRead).Should().BeTrue(); // R4.6

        // Writes and DDL forbidden
        _authorizer.Authorize(reader, "crm", StowOperation.Write).Should().BeFalse();
        _authorizer.Authorize(reader, "crm", StowOperation.Delete).Should().BeFalse();
        _authorizer.Authorize(reader, "crm", StowOperation.SchemaWrite).Should().BeFalse();
    }

    [Fact]
    public void Queryable_RequiresReaderPermission_R4_6_C5()
    {
        var reader = new Principal("app-reader", PrincipalKind.User, new Dictionary<string, StowRole> { ["crm"] = StowRole.Reader });
        var unauthenticatedUser = new Principal("anon", PrincipalKind.User, new Dictionary<string, StowRole>());

        _authorizer.Authorize(reader, "crm", StowOperation.SchemaRead).Should().BeTrue();
        _authorizer.Authorize(unauthenticatedUser, "crm", StowOperation.SchemaRead).Should().BeFalse();
    }

    [Fact]
    public void UnclassifiedOperation_IsDeniedByDefault_R4_4_C3_C4()
    {
        var owner = new Principal("app-owner", PrincipalKind.User, new Dictionary<string, StowRole> { ["crm"] = StowRole.Owner });

        // C4: An unclassified route/operation defaults to DENIED
        _authorizer.Authorize(owner, "crm", StowOperation.Unclassified).Should().BeFalse();

        var act = () => _authorizer.EnsureAuthorized(owner, "crm", StowOperation.Unclassified);
        act.Should().Throw<UnauthorizedException>()
            .WithMessage("*not authorized for operation 'Unclassified'*");
    }

    [Fact]
    public void CrossDatabaseIsolation_DatabaseScopedGrants_R4_1_C1()
    {
        var user = new Principal("crm-user", PrincipalKind.User, new Dictionary<string, StowRole> { ["crm"] = StowRole.Owner });

        // Allowed on CRM
        _authorizer.Authorize(user, "crm", StowOperation.PointRead).Should().BeTrue();

        // Denied on billing database (R4.1, C1)
        _authorizer.Authorize(user, "billing", StowOperation.PointRead).Should().BeFalse();
    }
}
