using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Stellaegis.Primitives;

namespace Stellaegis.Registry;

/// <summary>A module an application mounts, with the operations it declares.</summary>
/// <param name="Name">Its name, <c>documents</c>.</param>
/// <param name="Operations">Its operations.</param>
public sealed record DeclaredModule(string Name, IReadOnlyList<Operation> Operations)
{
    /// <summary>The module as its declaration says it.</summary>
    public static DeclaredModule Of(ModuleDeclaration declaration) => new(Guard.NotNull(declaration).Name, [.. declaration.Operations]);
}

/// <summary>
/// A program a person signs in through, as the application declares it. The registry checks it and keeps nothing of it:
/// the installation of the base declares it to the issuer, with the redirect addresses of its own configuration.
/// </summary>
/// <param name="Id">Its <c>client_id</c>, which starts with the code of the application: <c>invoicing_desktop</c>.</param>
/// <param name="Name">What people call it.</param>
/// <param name="Kind"><c>public</c>, a browser application, or <c>native</c>, a desktop or mobile one.</param>
public sealed record DeclaredClient(string Id, string Name, string Kind);

/// <summary>
/// What an application declares to the base it runs on: its operations, its roles, what the owner of a compartment does
/// in it, the programs people sign in through, the services of the base it calls. The installation of the base records it
/// (<see cref="IApplications"/>). An application apart writes it to a file, which holds no secret, no address and nobody's
/// rights, so that the same file serves every installation; in one process, the installation takes it as it is.
/// <code>
/// var manifest = ApplicationManifest.Of("invoicing", "Invoicing", "2.0.0", app.Services.GetStellaegisModules()) with
/// {
///     Roles = [new("clerk", RoleScope.Compartment, RoleCategory.Business, "Clerk", [InvoiceOperations.Read])],
/// };
/// await File.WriteAllTextAsync("invoicing.json", manifest.ToJson());
/// </code>
/// </summary>
/// <param name="Code">The code of the application, <see cref="NameRules.ApplicationCodeRule"/>. It never changes: it is in every right.</param>
/// <param name="Names">What people call it, by language: <c>en</c>, <c>fr</c>.</param>
/// <param name="Version">Its version, <c>2.0.0</c> or <c>2.0.0-preview.1</c>.</param>
public sealed partial record ApplicationManifest(string Code, IReadOnlyDictionary<string, string> Names, string Version)
{
    /// <summary>The format this package writes and reads, the member <c>manifest</c> of the file.</summary>
    public const int Format = 1;

    /// <summary>The services of the base an application may declare it calls: the decisions of Access, the events of the backplane.</summary>
    public static IReadOnlyList<string> KnownServices { get; } = ["access", "backplane"];

    /// <summary>The modules it mounts, with their operations.</summary>
    public IReadOnlyList<DeclaredModule> Modules { get; init; } = [];

    /// <summary>
    /// The roles it declares, by the name they have in the application. They hold its own operations and let their holder
    /// assign its own roles, by name. The registry records them under <see cref="RoleNameOf"/>.
    /// </summary>
    public IReadOnlyList<RoleDeclaration> Roles { get; init; } = [];

    /// <summary>The operations it gives to the owner of every compartment, whose role is one for all the applications.</summary>
    public IReadOnlyList<Operation> Owner { get; init; } = [];

    /// <summary>The programs people sign in through.</summary>
    public IReadOnlyList<DeclaredClient> Clients { get; init; } = [];

    /// <summary>The services of the base it calls, of <see cref="KnownServices"/>.</summary>
    public IReadOnlyList<string> Services { get; init; } = [];

    /// <summary>The manifest of an application from the modules its host declares.</summary>
    public static ApplicationManifest Of(string code, string name, string version, IEnumerable<ModuleDeclaration> modules)
        => new(code, new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = name }, version) { Modules = [.. Guard.NotNull(modules).Select(DeclaredModule.Of)] };

    /// <summary>
    /// The name the registry records a role of the application under: <c>invoicing_clerk</c> for <c>clerk</c>, so that two
    /// applications may each declare a <c>clerk</c>. The roles of the base keep their name.
    /// </summary>
    public string RoleNameOf(string role) => Code == BaseApplication.Code ? role : $"{Code}_{role}";

    /// <summary>What is wrong with the manifest, or <see langword="null"/>: one fault refuses it whole.</summary>
    public string? FindError()
    {
        if (!NameRules.IsApplicationCode(Code))
            return $"'{Code}' is not an application code: {NameRules.ApplicationCodeRule}";
        if (Names is null || Names.Count == 0 || Names.Any(name => !Language().IsMatch(name.Key) || string.IsNullOrWhiteSpace(name.Value) || name.Value.Length > 200))
            return "the application has a name of 1 to 200 characters in at least one language, such as en or fr";
        if (!ApplicationVersion.TryParse(Version, out _))
            return $"'{Version}' is not a version: {ApplicationVersion.Rule}";

        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        var modules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in Modules)
        {
            if (!NameRules.IsModuleName(module.Name))
                return $"'{module.Name}' is not a module name: {NameRules.ModuleNameRule}";
            if (!modules.Add(module.Name))
                return $"module '{module.Name}' is declared twice";
            foreach (var operation in module.Operations)
                if (!operations.TryAdd(operation.Identity, module.Name))
                    return $"operation '{operation.Identity}' is declared twice, by '{operations[operation.Identity]}' and '{module.Name}'";
        }
        return RolesError(operations) ?? ClientsError();
    }

    private string? RolesError(Dictionary<string, string> operations)
    {
        var isBase = Code == BaseApplication.Code;
        var names = Roles.Select(role => role.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count != Roles.Count)
            return $"role '{Roles.GroupBy(role => role.Name, StringComparer.Ordinal).First(group => group.Count() > 1).Key}' is declared twice";
        foreach (var role in Roles)
        {
            if (role.Name == RegistryRoles.Owner)
                return "the role of the owner is one for all the applications: declare the operations it gives in 'owner'";
            if (!RegistryRules.IsRoleName(role.Name) || !RegistryRules.IsRoleName(RoleNameOf(role.Name)))
                return $"'{role.Name}' is not a role name, or makes one too long with the code: {NameRules.IdentifierRule}";
            if (string.IsNullOrWhiteSpace(role.DisplayName) || role.DisplayName.Length > 200)
                return $"role '{role.Name}' has a display name of 1 to 200 characters";
            if (role.Operations.FirstOrDefault(operation => !operations.ContainsKey(operation.Identity)) is { } foreign)
                return $"role '{role.Name}' holds '{foreign.Identity}', which no module of '{Code}' declares";
            // An application lets its roles assign its own roles only: a selector would reach those of every other.
            if (!isBase && role.Assignable is { } assignable
                && (assignable.AllPlatform || assignable.LesserPlatform || assignable.Compartment != CompartmentRoleSelector.None || assignable.Roles.Any(name => !names.Contains(name))))
                return $"role '{role.Name}' lets its holder assign a role that '{Code}' does not declare";
        }
        return Owner.FirstOrDefault(operation => !operations.ContainsKey(operation.Identity)) is { } unknown
            ? $"the owner is given '{unknown.Identity}', which no module of '{Code}' declares"
            : null;
    }

    private string? ClientsError()
    {
        foreach (var client in Clients)
        {
            // The bare code is the application's own service; a program that took another prefix would be another's.
            if (client.Id is null || !client.Id.StartsWith(Code + "_", StringComparison.Ordinal) || !NameRules.IsIdentifier(client.Id))
                return $"client '{client.Id}' does not start with '{Code}_', or is not an identifier: {NameRules.IdentifierRule}";
            if (string.IsNullOrWhiteSpace(client.Name) || client.Name.Length > 200)
                return $"client '{client.Id}' has a name of 1 to 200 characters";
            if (client.Kind is not ("public" or "native"))
                return $"client '{client.Id}' is public or native; the application's own service is declared by 'services'";
        }
        if (Clients.Select(client => client.Id).Distinct(StringComparer.Ordinal).Count() != Clients.Count)
            return "a client is declared twice";
        return Services.FirstOrDefault(service => !KnownServices.Contains(service, StringComparer.Ordinal)) is { } unknown
            ? $"'{unknown}' is not a service of the base: {string.Join(", ", KnownServices)}"
            : null;
    }

    /// <summary>Writes the manifest, indented, as <see cref="Parse"/> reads it.</summary>
    /// <exception cref="InvalidOperationException">The manifest does not hold: <see cref="FindError"/> says why.</exception>
    public string ToJson()
    {
        if (FindError() is { } error)
            throw new InvalidOperationException($"The manifest of '{Code}' does not hold: {error}.");
        return JsonSerializer.Serialize(new Document(Format, new ApplicationPart(Code, new Dictionary<string, string>(Names), Version),
            [.. Modules.Select(module => new ModulePart(module.Name,
                [.. module.Operations.Select(operation => new OperationPart(operation.Identity, Word(operation.Kind), operation.RequiresSecondFactor))]))],
            [.. Roles.Select(role => new RolePart(role.Name, Word(role.Scope), Word(role.Category), role.DisplayName,
                [.. role.OperationIdentities], [.. role.Assignable?.Roles ?? []]))],
            [.. Owner.Select(operation => operation.Identity)],
            [.. Clients.Select(client => new ClientPart(client.Id, client.Name, client.Kind))],
            [.. Services]), Options) + "\n";
    }

    /// <summary>
    /// Reads the manifest of an application from its file. A member the format does not know refuses it, rather than
    /// being passed over; so does the code of the base, whose declaration no file gives.
    /// </summary>
    public static Result<ApplicationManifest> Parse(string json)
    {
        Guard.NotNull(json);
        Document document;
        try
        {
            using var parsed = JsonDocument.Parse(json);
            // The format first: a file of a later one is refused as such, not for the members it adds.
            if (parsed.RootElement.ValueKind != JsonValueKind.Object
                || !parsed.RootElement.TryGetProperty("manifest", out var format) || !format.TryGetInt32Safe(out var number) || number != Format)
                return Refused($"it is not in format {Format}, said by its member 'manifest'");
            document = parsed.RootElement.Deserialize<Document>(Options)!;
        }
        catch (JsonException e)
        {
            return Refused(e.Message.TrimEnd('.'));
        }
        if (document.Application.Code == BaseApplication.Code)
            return Refused($"'{BaseApplication.Code}' is the code of the base, which no manifest takes");

        var declared = new Dictionary<string, Operation>(StringComparer.Ordinal);
        var modules = new List<DeclaredModule>();
        foreach (var module in document.Modules)
        {
            var operations = new List<Operation>();
            foreach (var part in module?.Operations ?? [])
            {
                var dot = part?.Operation.IndexOf('.', StringComparison.Ordinal) ?? -1;
                if (part is null || dot < 0 || !NameRules.IsIdentifier(part.Operation[..dot]) || !NameRules.IsIdentifier(part.Operation[(dot + 1)..]))
                    return Refused($"'{part?.Operation}' is not an operation, target.name: each {NameRules.IdentifierRule}");
                if (!TryWord(part.Kind, out OperationKind kind))
                    return Refused($"the kind of '{part.Operation}' is read, write or delete");
                var operation = new Operation(part.Operation[..dot], part.Operation[(dot + 1)..], kind, part.SecondFactor);
                declared[operation.Identity] = operation;
                operations.Add(operation);
            }
            modules.Add(new DeclaredModule(module?.Name!, operations));
        }

        var roles = new List<RoleDeclaration>();
        foreach (var part in document.Roles ?? [])
        {
            if (part is null || !TryWord(part.Scope, out RoleScope scope) || !TryWord(part.Category, out RoleCategory category))
                return Refused($"role '{part?.Name}' has a scope, compartment or platform, and a category, administration or business");
            // A null in a list is read as an empty name, so that it is refused as any name nothing declares.
            if (part.Operations.Select(operation => operation ?? "").FirstOrDefault(operation => !declared.ContainsKey(operation)) is { } foreign)
                return Refused($"role '{part.Name}' holds '{foreign}', which no module of '{document.Application.Code}' declares");
            roles.Add(new RoleDeclaration(part.Name, scope, category, part.DisplayName, [.. part.Operations.Select(operation => declared[operation])],
                part.Assigns is { Length: > 0 } assigns ? AssignableRoles.Of(assigns) : null));
        }
        if ((document.Owner ?? []).Select(operation => operation ?? "").FirstOrDefault(operation => !declared.ContainsKey(operation)) is { } unknown)
            return Refused($"the owner is given '{unknown}', which no module of '{document.Application.Code}' declares");
        if ((document.Clients ?? []).Any(client => client is null))
            return Refused("a client is null");

        var manifest = new ApplicationManifest(document.Application.Code, document.Application.Name, document.Application.Version)
        {
            Modules = modules,
            Roles = roles,
            Owner = [.. (document.Owner ?? []).Select(operation => declared[operation])],
            Clients = [.. (document.Clients ?? []).Select(client => new DeclaredClient(client.Id, client.Name, client.Kind))],
            Services = [.. (document.Services ?? []).Select(service => service ?? "")],
        };
        return manifest.FindError() is { } error ? Refused(error) : Result.Success(manifest);
    }

    private static Result<ApplicationManifest> Refused(string why) => Result.Failure<ApplicationManifest>(RegistryErrors.ManifestInvalid(why));

    private static string Word<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    // A name only, never a number, which Enum.TryParse would take.
    private static bool TryWord<T>(string? word, out T value) where T : struct, Enum
    {
        value = default;
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (Word(candidate) != word)
                continue;
            value = candidate;
            return true;
        }
        return false;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // The file is read by people: an accent stays one.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n",
    };

    private sealed record Document(
        int Manifest, ApplicationPart Application, ModulePart[] Modules, RolePart[]? Roles = null, string[]? Owner = null,
        ClientPart[]? Clients = null, string[]? Services = null);

    private sealed record ApplicationPart(string Code, Dictionary<string, string> Name, string Version);

    private sealed record ModulePart(string Name, OperationPart[] Operations);

    private sealed record OperationPart(string Operation, string Kind, bool SecondFactor = false);

    private sealed record RolePart(string Name, string Scope, string Category, string DisplayName, string[] Operations, string[]? Assigns = null);

    private sealed record ClientPart(string Id, string Name, string Kind);

    [GeneratedRegex(@"^[a-z]{2}(?:-[A-Z]{2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Language();
}

/// <summary>The versions of the applications, ordered as Semantic Versioning orders them.</summary>
internal sealed partial record ApplicationVersion : IComparable<ApplicationVersion>
{
    public const string Rule = "three numbers and an optional suffix, 2.0.0 or 2.0.0-preview.1, 64 characters at most";

    private readonly int[] _numbers;
    private readonly string[] _suffix;

    private ApplicationVersion(int[] numbers, string[] suffix) => (_numbers, _suffix) = (numbers, suffix);

    public static bool TryParse(string? value, out ApplicationVersion version)
    {
        version = null!;
        if (value is null || value.Length > 64 || Grammar().Match(value) is not { Success: true } match)
            return false;
        version = new ApplicationVersion([.. Enumerable.Range(1, 3).Select(i => int.Parse(match.Groups[i].ValueSpan, System.Globalization.CultureInfo.InvariantCulture))],
            match.Groups[4].Success ? match.Groups[4].Value.Split('.') : []);
        return true;
    }

    public int CompareTo(ApplicationVersion? other)
    {
        if (other is null)
            return 1;
        for (var i = 0; i < 3; i++)
            if (_numbers[i] != other._numbers[i])
                return _numbers[i].CompareTo(other._numbers[i]);
        // A version without a suffix comes after those that have one; a number before a word.
        if (_suffix.Length == 0 || other._suffix.Length == 0)
            return other._suffix.Length.CompareTo(_suffix.Length);
        for (var i = 0; i < Math.Min(_suffix.Length, other._suffix.Length); i++)
        {
            var (left, right) = (_suffix[i], other._suffix[i]);
            var (leftIsNumber, rightIsNumber) = (long.TryParse(left, out var a), long.TryParse(right, out var b));
            var compared = leftIsNumber && rightIsNumber ? a.CompareTo(b)
                : leftIsNumber != rightIsNumber ? (leftIsNumber ? -1 : 1)
                : string.CompareOrdinal(left, right);
            if (compared != 0)
                return compared;
        }
        return _suffix.Length.CompareTo(other._suffix.Length);
    }

    [GeneratedRegex(@"^(\d{1,9})\.(\d{1,9})\.(\d{1,9})(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Grammar();
}

internal static class JsonElementExtensions
{
    public static bool TryGetInt32Safe(this JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}
