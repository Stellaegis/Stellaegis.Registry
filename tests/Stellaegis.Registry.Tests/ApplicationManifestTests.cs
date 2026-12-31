using Stellaegis.Primitives;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>What an application declares, the file it travels in, and the platform roles the base declares for itself.</summary>
public sealed class ApplicationManifestTests
{
    private static readonly ApplicationManifest Invoicing = new("invoicing", new Dictionary<string, string> { ["en"] = "Invoicing", ["fr"] = "Facturation à l'unité" }, "2.0.0-preview.1")
    {
        Modules = [DeclaredModule.Of(Billing), new("payroll", [new Operation("payroll", "pay", OperationKind.Write, requiresSecondFactor: true)])],
        Roles =
        [
            new("clerk", RoleScope.Compartment, RoleCategory.Business, "Clerk", [InvoicesRead]),
            new("manager", RoleScope.Compartment, RoleCategory.Administration, "Manager", [InvoicesRead, InvoicesIssue], AssignableRoles.Of("clerk", "manager")),
        ],
        Owner = [InvoicesRead],
        Clients = [new("invoicing_desktop", "Invoicing for desktop", "native")],
        Services = ["access", "backplane"],
    };

    [Fact]
    public void A_manifest_is_written_to_its_file_and_read_back_the_same()
    {
        var json = Invoicing.ToJson();

        Assert.Contains("\"manifest\": 1", json);
        Assert.Contains("Facturation à l'unité", json);
        Assert.DoesNotContain('\r', json);
        var read = ApplicationManifest.Parse(json);
        Assert.True(read.IsSuccess, read.Error?.ToString());
        Assert.Equal(json, read.Value.ToJson());
        Assert.True(read.Value.Modules[1].Operations[0].RequiresSecondFactor);
        Assert.Equal(["clerk", "manager"], read.Value.Roles[1].Assignable!.Roles);
        Assert.Equal("invoicing_clerk", read.Value.RoleNameOf("clerk"));
        Assert.Equal("clerk", Installed.RoleNameOf("clerk"));   // the base keeps its names
    }

    [Theory]
    [InlineData("\"manifest\": 1", "\"manifest\": 2", "format 1")]
    [InlineData("\"manifest\": 1,", "", "format 1")]
    [InlineData("\"code\": \"invoicing\"", "\"code\": \"stellaegis\"", "the code of the base")]
    [InlineData("\"code\": \"invoicing\"", "\"code\": \"Invoicing\"", "not an application code")]
    [InlineData("\"version\": \"2.0.0-preview.1\"", "\"version\": \"2\"", "not a version")]
    [InlineData("\"secondFactor\": true", "\"secondfactor\": true", "secondfactor")]
    [InlineData("\"kind\": \"read\"", "\"kind\": \"1\"", "read, write or delete")]
    [InlineData("\"scope\": \"compartment\"", "\"scope\": \"tenant\"", "compartment or platform")]
    [InlineData("\"operation\": \"payroll.pay\"", "\"operation\": \"payroll:pay\"", "is not an operation")]
    [InlineData("\"operation\": \"payroll.pay\"", "\"operation\": \"invoices.read\"", "declared twice")]
    [InlineData("\"name\": \"billing\"", "\"name\": \"billing\", \"name\": \"billing\"", "name")]
    [InlineData("\"invoicing_desktop\"", "\"desktop\"", "invoicing_")]
    [InlineData("\"native\"", "\"confidential\"", "public or native")]
    [InlineData("\"backplane\"", "\"secrets\"", "not a service of the base")]
    public void A_file_that_does_not_hold_is_refused_whole_and_says_why(string part, string replacement, string why)
    {
        var json = Invoicing.ToJson();
        var at = json.IndexOf(part, StringComparison.Ordinal);
        Assert.True(at >= 0, part);

        var read = ApplicationManifest.Parse(json[..at] + replacement + json[(at + part.Length)..]);

        Assert.True(read.IsFailure);
        Assert.Equal(RegistryErrors.ManifestInvalidCode, read.Error!.Code);
        Assert.Contains(why, read.Error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ \"manifest\": 1 }")]
    [InlineData("{ \"manifest\": 1, \"application\": null, \"modules\": [] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [null] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [], \"roles\": [null] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": null }, \"version\": \"1.0.0\" }, \"modules\": [] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [], \"clients\": [null] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [], \"services\": [null] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [], \"owner\": [null] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [], \"roles\": [{ \"name\": \"clerk\", \"scope\": \"compartment\", \"category\": \"business\", \"displayName\": \"Clerk\", \"operations\": [null], \"assigns\": [] }] }")]
    [InlineData("{ \"manifest\": 1, \"application\": { \"code\": \"shop\", \"name\": { \"en\": \"Shop\" }, \"version\": \"1.0.0\" }, \"modules\": [], \"roles\": [{ \"name\": \"clerk\", \"scope\": \"compartment\", \"category\": \"business\", \"displayName\": \"Clerk\", \"operations\": [], \"assigns\": [null] }] }")]
    public void What_is_not_a_manifest_is_refused_and_never_thrown(string json)
        => Assert.Equal(RegistryErrors.ManifestInvalidCode, ApplicationManifest.Parse(json).Error!.Code);

    [Fact]
    public void An_application_gives_its_own_operations_and_lets_its_roles_assign_its_own_roles()
    {
        ApplicationManifest With(RoleDeclaration role) => Invoicing with { Roles = [Invoicing.Roles[0], role] };
        RoleDeclaration Assigning(AssignableRoles assignable) => new("lead", RoleScope.Compartment, RoleCategory.Administration, "Lead", [], assignable);

        Assert.Null(Invoicing.FindError());
        Assert.Null(With(Assigning(AssignableRoles.Of("clerk"))).FindError());
        Assert.Contains("items.read", With(new("lead", RoleScope.Compartment, RoleCategory.Business, "Lead", [ItemsRead])).FindError());
        Assert.Contains("items.read", (Invoicing with { Owner = [ItemsRead] }).FindError());
        Assert.Contains("does not declare", With(Assigning(AssignableRoles.Of("super_admin"))).FindError());
        Assert.Contains("does not declare", With(Assigning(AssignableRoles.Every(CompartmentRoleSelector.Business))).FindError());
        Assert.Contains("does not declare", With(Assigning(AssignableRoles.Every(CompartmentRoleSelector.None, allPlatform: true))).FindError());
        Assert.Contains("does not declare", With(Assigning(AssignableRoles.None with { LesserPlatform = true })).FindError());
        Assert.Contains("'owner'", With(new(RegistryRoles.Owner, RoleScope.Compartment, RoleCategory.Administration, "Owner", [])).FindError());
        Assert.Contains("twice", With(Invoicing.Roles[0]).FindError());
        Assert.Contains("invoicing", Assert.Throws<InvalidOperationException>(() => (Invoicing with { Services = ["mail"] }).ToJson()).Message);
    }

    [Theory]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("1.9.0", "1.10.0")]
    [InlineData("2.0.0-preview.1", "2.0.0")]
    [InlineData("2.0.0-preview.2", "2.0.0-preview.10")]
    [InlineData("2.0.0-preview", "2.0.0-preview.1")]
    [InlineData("2.0.0-1", "2.0.0-alpha")]
    public void Versions_are_ordered_as_semantic_versions(string older, string newer)
    {
        Assert.True(ApplicationVersion.TryParse(older, out var first) && ApplicationVersion.TryParse(newer, out var second) && first.CompareTo(second) < 0 && second.CompareTo(first) > 0);
        Assert.False(ApplicationVersion.TryParse("1.0", out _) || ApplicationVersion.TryParse("1.0.0-", out _) || ApplicationVersion.TryParse("1.0.0\n", out _) || ApplicationVersion.TryParse(null, out _));
    }

    [Fact]
    public void None_of_the_five_platform_roles_holds_what_is_meant_for_a_machine_or_what_an_application_does()
    {
        string[] names = [PlatformRoles.SuperAdmin, PlatformRoles.SecurityManager, PlatformRoles.CompartmentManager, PlatformRoles.ApplicationManager, PlatformRoles.Support];
        var manifest = BaseApplication.Manifest("8.0.0", [RegistryModule.Declaration], new Dictionary<string, string> { ["support"] = "Assistance" });
        Assert.Null(manifest.FindError());
        Assert.Equal(names, manifest.Roles.Select(role => role.Name));
        Assert.Equal("Assistance", manifest.Roles[4].DisplayName);

        foreach (var name in names)
            Assert.DoesNotContain(PlatformRoles.OperationsOf(name), operation => operation.StartsWith("grants.", StringComparison.Ordinal)
                || operation.StartsWith("secrets.", StringComparison.Ordinal) || operation.StartsWith("events.", StringComparison.Ordinal) || operation == "decisions.read");
        Assert.All(PlatformRoles.OperationsOf(PlatformRoles.Support), operation => Assert.EndsWith(".read", operation));
        Assert.All(names, name => Assert.Subset(PlatformRoles.OperationsOf(PlatformRoles.SuperAdmin).ToHashSet(), PlatformRoles.OperationsOf(name).ToHashSet()));

        // Every operation of the registry is somebody's, but those of the owner of a compartment.
        var held = PlatformRoles.OperationsOf(PlatformRoles.SuperAdmin);
        Assert.Equal(["ownership.transfer"], RegistryOperations.All.Select(operation => operation.Identity).Except(held));
        // Two people can always validate for one another: the security manager decides, and is not the super administrator's to replace.
        Assert.Contains("validations.decide", PlatformRoles.OperationsOf(PlatformRoles.SecurityManager));
        // Who decides on a role reads what it holds, and the names of the applications it holds it in.
        Assert.Subset(PlatformRoles.OperationsOf(PlatformRoles.SecurityManager).ToHashSet(), new HashSet<string> { "roles.read", "catalog.read" });
        Assert.True(manifest.Roles[1].Assignable is { LesserPlatform: true, AllPlatform: false, Roles.Count: 0 });
        Assert.Throws<ArgumentException>(() => PlatformRoles.OperationsOf("root"));
    }
}
