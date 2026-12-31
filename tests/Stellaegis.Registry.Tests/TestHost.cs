using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using Stellaegis.Registry.InMemory;

namespace Stellaegis.Registry.Tests;

/// <summary>Keeps every event published, for the tests to read.</summary>
internal sealed class CapturingEventPublisher : IEventPublisher
{
    public ConcurrentQueue<IEvent> Events { get; } = new();

    public Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default) where TEvent : IEvent
    {
        Events.Enqueue(@event);
        return Task.CompletedTask;
    }
}

/// <summary>A sink that takes several persons at once, and keeps what each person holds after every call.</summary>
internal sealed class BatchSink : IBatchRightsSink
{
    /// <summary>The number of snapshots of each call that handed several.</summary>
    public List<int> Batches { get; } = [];

    public Dictionary<string, string> Memberships { get; } = new(StringComparer.Ordinal);

    public Dictionary<(string Subject, Compartment Compartment), string> Rights { get; } = [];

    public Task ReplaceMembershipsAsync(IReadOnlyCollection<PersonMemberships> snapshots, CancellationToken cancellationToken = default)
    {
        Assert.Equal(snapshots.Count, snapshots.DistinctBy(snapshot => snapshot.Subject).Count());
        Batches.Add(snapshots.Count);
        return Task.WhenAll(snapshots.Select(snapshot => ReplaceMembershipsAsync(snapshot.Subject, snapshot.Compartments, cancellationToken)));
    }

    public Task ReplaceUserGrantsAsync(IReadOnlyCollection<PersonGrants> snapshots, CancellationToken cancellationToken = default)
    {
        Assert.Equal(snapshots.Count, snapshots.DistinctBy(snapshot => (snapshot.Subject, snapshot.Compartment)).Count());
        Batches.Add(snapshots.Count);
        return Task.WhenAll(snapshots.Select(snapshot => ReplaceUserGrantsAsync(snapshot.Subject, snapshot.Compartment, snapshot.Grants, cancellationToken)));
    }

    public Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
    {
        Memberships[subject] = string.Join(' ', compartments);
        return Task.CompletedTask;
    }

    public Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
    {
        Rights[(subject, compartment)] = string.Join(' ', grants);
        return Task.CompletedTask;
    }

    public Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>A sink that suspends a compartment and keeps what it holds, as Access does.</summary>
internal sealed class SuspendingSink : ISuspendingRightsSink
{
    private readonly RecordingRightsSink _recording = new();

    public HashSet<Compartment> Suspended { get; } = [];

    public Dictionary<string, string> Memberships { get; } = new(StringComparer.Ordinal);

    /// <summary>What was handed since the last <see cref="Clear"/>, suspensions aside.</summary>
    public IReadOnlyList<RightsSinkCall> Calls => _recording.Calls;

    public void Clear() => _recording.Clear();

    /// <summary>The compartments the person enters: those projected but the suspended ones.</summary>
    public IEnumerable<string> Enters(string subject)
        => Memberships.GetValueOrDefault(subject, string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Except(Suspended.Select(compartment => compartment.Value));

    public Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        Suspended.Add(compartment);
        return Task.CompletedTask;
    }

    public Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        Suspended.Remove(compartment);
        return Task.CompletedTask;
    }

    public Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default) => Task.FromResult(Suspended.Contains(compartment));

    public Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
    {
        Memberships[subject] = string.Join(' ', compartments);
        return _recording.ReplaceMembershipsAsync(subject, compartments, cancellationToken);
    }

    public Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
        => _recording.ReplaceUserGrantsAsync(subject, compartment, grants, cancellationToken);

    public Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
        => _recording.ReplaceAdminGrantsAsync(subject, grants, cancellationToken);

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        Suspended.Remove(compartment);
        return _recording.RemoveCompartmentAsync(compartment, cancellationToken);
    }

    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default) => _recording.RemoveSubjectAsync(subject, cancellationToken);
}

/// <summary>The registry on its stores — in memory unless the caller registers others —, a recording sink and a capturing publisher.</summary>
internal sealed class TestHost : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;

    public TestHost(bool withSink = true, Action<IServiceCollection>? stores = null, Action<IServiceCollection>? configure = null, IRightsSink? sink = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IEventPublisher>(Events);
        services.AddSingleton<TimeProvider>(Clock);
        if (stores is null)
            services.AddStellaegisRegistryInMemory();
        else
            stores(services);
        if (withSink)
            services.AddStellaegisRightsSink(sink ?? Sink);
        configure?.Invoke(services);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        _scope = _provider.CreateScope();
    }

    public CapturingEventPublisher Events { get; } = new();

    public RecordingRightsSink Sink { get; } = new();

    /// <summary>The clock of the registry, at the real time until a test moves it.</summary>
    public TestClock Clock { get; } = new();

    public IServiceProvider Services => _scope.ServiceProvider;

    public ICatalog Catalog => Services.GetRequiredService<ICatalog>();

    public IApplications Applications => Services.GetRequiredService<IApplications>();

    public IRoles Roles => Services.GetRequiredService<IRoles>();

    public ICompartments Compartments => Services.GetRequiredService<ICompartments>();

    public IUserDirectory Users => Services.GetRequiredService<IUserDirectory>();

    public IMemberships Memberships => Services.GetRequiredService<IMemberships>();

    public IOperators Operators => Services.GetRequiredService<IOperators>();

    public InMemoryRegistryData Data => Services.GetRequiredService<InMemoryRegistryData>();

    /// <summary>The base with the two test modules, the declared roles, the compartment, two users: the state most tests start from.</summary>
    public async Task<TestHost> InstalledAsync(CancellationToken ct)
    {
        Assert.True((await InstallAsync(Fixtures.Installed, ct)).IsSuccess);
        Assert.True((await Compartments.CreateAsync(Fixtures.Acme, "Acme SA", Fixtures.By, ct)).IsSuccess);
        Assert.True((await Users.RecordAsync(Fixtures.Jane, "jane@acme.test", "Jane Admin", Fixtures.By, ct)).IsSuccess);
        Assert.True((await Users.RecordAsync(Fixtures.John, "john@acme.test", "John Doe", Fixtures.By, ct)).IsSuccess);
        Sink.Clear();
        Events.Events.Clear();
        return this;
    }

    /// <summary>Installs <paramref name="manifest"/> as an installation does.</summary>
    public Task<Result<ApplicationChange>> InstallAsync(ApplicationManifest manifest, CancellationToken ct)
        => Applications.InstallAsync(manifest, Fixtures.By, cancellationToken: ct);

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }
}

/// <summary>Two modules of a test application, their operations, the roles it declares, a compartment, two users.</summary>
internal static class Fixtures
{
    private sealed class InventoryModule : IStellaegisModule
    {
        public static string Name => "inventory";
    }

    private sealed class BillingModule : IStellaegisModule
    {
        public static string Name => "billing";
    }

    /// <summary>The inventory module declared a second time, for the test that records the catalogue again.</summary>
    public sealed class InventoryModuleAgain : IStellaegisModule
    {
        public static string Name => "inventory";
    }

    public static readonly Operation ItemsRead = new("items", "read", OperationKind.Read);
    public static readonly Operation ItemsWrite = new("items", "write", OperationKind.Write);
    public static readonly Operation ItemsPurge = new("items", "purge", OperationKind.Delete);
    public static readonly Operation InvoicesRead = new("invoices", "read", OperationKind.Read);
    public static readonly Operation InvoicesIssue = new("invoices", "issue", OperationKind.Write);

    public static readonly ModuleDeclaration Inventory = ModuleDeclaration.Compartmented<InventoryModule>().WithOperations(ItemsRead, ItemsWrite, ItemsPurge);
    public static readonly ModuleDeclaration Billing = ModuleDeclaration.Compartmented<BillingModule>().WithOperations(InvoicesRead, InvoicesIssue);

    public static readonly RoleDeclaration Reader = new("reader", RoleScope.Compartment, RoleCategory.Business, "Reader", [ItemsRead, InvoicesRead]);
    public static readonly RoleDeclaration Accountant = new("accountant", RoleScope.Compartment, RoleCategory.Business, "Accountant", [InvoicesRead, InvoicesIssue]);
    public static readonly RoleDeclaration SuperAdmin = new("super_admin", RoleScope.Platform, RoleCategory.Administration, "Platform administrator", [ItemsPurge, RegistryOperations.CompartmentsCreate],
        AssignableRoles.Every(CompartmentRoleSelector.All, allPlatform: true));
    public static readonly IReadOnlyList<RoleDeclaration> DeclaredRoles = [Reader, Accountant, SuperAdmin];

    /// <summary>
    /// What most tests install: the base alone, carrying the two test modules with its own, so that its roles keep their
    /// names. <see cref="ApplicationsTests"/> installs applications beside it.
    /// </summary>
    public static readonly ApplicationManifest Installed = OfBase([Inventory, Billing, RegistryModule.Declaration], DeclaredRoles);

    /// <summary>The manifest of the base over <paramref name="modules"/>, with <paramref name="roles"/> in place of the five it provides.</summary>
    public static ApplicationManifest OfBase(IEnumerable<ModuleDeclaration> modules, params IReadOnlyList<RoleDeclaration> roles)
        => BaseApplication.Manifest("1.0.0", modules) with { Roles = roles };

    /// <summary>The operation, as the base gives it.</summary>
    public static Permission On(Operation operation) => Permission.Of(BaseApplication.Code, operation);

    /// <summary>The operation, as the base gives it.</summary>
    public static Permission On(string operation) => Permission.Parse($"{BaseApplication.Code}:{operation}");

    /// <summary>The operations of the base, as the decision point receives them.</summary>
    public static IReadOnlyList<string> Base(params string[] operations) => [.. operations.Select(operation => On(operation).ToString())];

    /// <summary>The operations of the role, whatever their application.</summary>
    public static IEnumerable<string> Operations(this Role role) => role.Permissions.Select(permission => permission.Operation).Order(StringComparer.Ordinal);

    /// <summary>The actor of the writes of the tests: the installation of a test, as an installation names itself.</summary>
    public static readonly Actor By = Actor.Job("tests");

    /// <summary>The frame the databases of the tests are installed for: the one of an enterprise host.</summary>
    public static readonly ApplicationFrame Frame = ApplicationFrame.SingleCompartment("acme");

    public static readonly Compartment Acme = Compartment.Parse("acme");
    public static readonly Compartment Globex = Compartment.Parse("globex");
    public static readonly string Jane = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301").ToString("N");
    public static readonly string John = Guid.Parse("8d1e3b2a-6c4f-4a8e-9b1d-2f3e4a5b6c7d").ToString("N");
}

/// <summary>A clock a test moves forward.</summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Keeps the invitations sent, so that a test reads their token as the person would from the message.</summary>
public sealed class CapturingInvitationSender : IInvitationSender
{
    public List<InvitationMessage> Sent { get; } = [];

    public Task SendAsync(InvitationMessage message, CancellationToken cancellationToken = default)
    {
        lock (Sent)
            Sent.Add(message);
        return Task.CompletedTask;
    }
}
