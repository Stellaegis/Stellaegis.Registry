using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Stellaegis.Primitives;

namespace Stellaegis.Registry.SqlServer;

/// <summary>The statuses and kinds as the schema stores them: lowercase names, constrained by a check.</summary>
internal static class Names
{
    public static string Of(CompartmentStatus status) => status switch
    {
        CompartmentStatus.Active => "active",
        CompartmentStatus.Suspended => "suspended",
        CompartmentStatus.Terminated => "terminated",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown compartment status."),
    };

    public static CompartmentStatus CompartmentStatusOf(string name) => name switch
    {
        "active" => CompartmentStatus.Active,
        "suspended" => CompartmentStatus.Suspended,
        "terminated" => CompartmentStatus.Terminated,
        _ => throw new InvalidOperationException($"reg.compartments holds the status '{name}', which this package does not know."),
    };

    public static string Of(UserStatus status) => status switch
    {
        UserStatus.Active => "active",
        UserStatus.Deactivated => "deactivated",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown user status."),
    };

    public static UserStatus UserStatusOf(string name) => name switch
    {
        "active" => UserStatus.Active,
        "deactivated" => UserStatus.Deactivated,
        _ => throw new InvalidOperationException($"reg.users holds the status '{name}', which this package does not know."),
    };

    public static string Of(RoleCategory category) => category switch
    {
        RoleCategory.Administration => "administration",
        RoleCategory.Business => "business",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown role category."),
    };

    public static RoleCategory CategoryOf(string name) => name switch
    {
        "administration" => RoleCategory.Administration,
        "business" => RoleCategory.Business,
        _ => throw new InvalidOperationException($"reg.roles holds the category '{name}', which this package does not know."),
    };

    public static string Of(CompartmentRoleSelector selector) => selector switch
    {
        CompartmentRoleSelector.None => "none",
        CompartmentRoleSelector.Business => "business",
        CompartmentRoleSelector.All => "all",
        _ => throw new ArgumentOutOfRangeException(nameof(selector), selector, "Unknown compartment role selector."),
    };

    public static CompartmentRoleSelector SelectorOf(string name) => name switch
    {
        "none" => CompartmentRoleSelector.None,
        "business" => CompartmentRoleSelector.Business,
        "all" => CompartmentRoleSelector.All,
        _ => throw new InvalidOperationException($"reg.roles holds the selector '{name}', which this package does not know."),
    };

    public static string Of(OperationKind kind) => kind switch
    {
        OperationKind.Read => "read",
        OperationKind.Write => "write",
        OperationKind.Delete => "delete",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown operation kind."),
    };

    public static OperationKind KindOf(string name) => name switch
    {
        "read" => OperationKind.Read,
        "write" => OperationKind.Write,
        "delete" => OperationKind.Delete,
        _ => throw new InvalidOperationException($"reg.operations holds the kind '{name}', which this package does not know."),
    };

    public static string Of(RoleScope scope) => scope switch
    {
        RoleScope.Compartment => "compartment",
        RoleScope.Platform => "platform",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown role scope."),
    };

    public static RoleScope ScopeOf(string name) => name switch
    {
        "compartment" => RoleScope.Compartment,
        "platform" => RoleScope.Platform,
        _ => throw new InvalidOperationException($"reg.roles holds the scope '{name}', which this package does not know."),
    };

    /// <summary>A timestamp as the column holds it, <c>datetimeoffset(3)</c>, in UTC.</summary>
    public static DateTimeOffset Utc(DateTimeOffset at) => at.ToUniversalTime();

    /// <summary>A timestamp as the record carries it.</summary>
    public static DateTimeOffset At(DateTimeOffset at) => at;

    /// <summary>The trace of a row, from its four audit columns.</summary>
    public static Audit AuditOf(SqlDataReader row) => new(
        new Stamp(At(row.GetFieldValue<DateTimeOffset>("created_at")), Actor.Parse(row.GetString("created_by"))),
        new Stamp(At(row.GetFieldValue<DateTimeOffset>("modified_at")), Actor.Parse(row.GetString("modified_by"))));
}

/// <summary>The sizes the parameters of the statements are declared with.</summary>
internal static class Sizes
{
    /// <summary>
    /// The size of a string parameter for a column <c>nvarchar(n)</c> or <c>nchar(n)</c>: the largest n there is. A
    /// size taken from the column would cut a longer value without an error, and the statement would then compare
    /// or store what is left of it; a size taken from each value gives SQL Server one plan per length.
    /// </summary>
    public const int Text = 4000;

    /// <summary>
    /// The size of a parameter that may hold more than <see cref="Text"/> allows: the definition of a role, a list
    /// of operations. Under <see cref="Text"/>, the driver would cut it.
    /// </summary>
    public const int Max = -1;
}


/// <summary>The rows of <c>reg.compartments</c>, read and written on the connection of a unit of work.</summary>
internal sealed class CompartmentRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    private const string Columns = "compartment, display_name, status, created_at, created_by, modified_at, modified_by";

    public async Task<CompartmentRecord?> GetAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {Columns}, owner_subject from reg.compartments where compartment = @compartment",
            connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<CompartmentRecord>> ListAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {Columns}, owner_subject from reg.compartments order by compartment",
            connection, transaction());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var compartments = new List<CompartmentRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            compartments.Add(Read(reader));
        return compartments;
    }

    public async Task<IReadOnlyList<CompartmentRecord>> ListAsync(IReadOnlyCollection<Compartment> among, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {Columns}, owner_subject from reg.compartments where compartment in (select cast(value as nvarchar(63)) collate Latin1_General_100_BIN2 from openjson(@compartments))",
            connection, transaction());
        command.Parameters.Add("@compartments", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(among.Select(compartment => compartment.Value));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var compartments = new List<CompartmentRecord>(among.Count);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            compartments.Add(Read(reader));
        return compartments;
    }

    public async Task<CompartmentRecord?> FindOwnedAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select top (1) {Columns}, owner_subject from reg.compartments where owner_subject = @subject order by compartment",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task UpsertAsync(CompartmentRecord compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"""
            begin try
                update reg.compartments set display_name = @displayName, status = @status, modified_at = @modifiedAt, modified_by = @modifiedBy where compartment = @compartment;
                if @@rowcount = 0
                    insert into reg.compartments ({Columns}) values (@compartment, @displayName, @status, @createdAt, @createdBy, @modifiedAt, @modifiedBy);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
                update reg.compartments set display_name = @displayName, status = @status, modified_at = @modifiedAt, modified_by = @modifiedBy where compartment = @compartment;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment.Compartment.Value;
        command.Parameters.Add("@displayName", SqlDbType.NVarChar, Sizes.Text).Value = compartment.DisplayName;
        command.Parameters.Add("@status", SqlDbType.NVarChar, Sizes.Text).Value = Names.Of(compartment.Status);
        command.Parameters.Add("@createdAt", SqlDbType.DateTimeOffset).Value = Names.Utc(compartment.Audit.Created.At);
        command.Parameters.Add("@createdBy", SqlDbType.NVarChar, Sizes.Text).Value = compartment.Audit.Created.By.Value;
        command.Parameters.Add("@modifiedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(compartment.Audit.Modified.At);
        command.Parameters.Add("@modifiedBy", SqlDbType.NVarChar, Sizes.Text).Value = compartment.Audit.Modified.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Seats the owner when there is none; whether it was seated.</summary>
    public async Task<bool> SetOwnerIfNoneAsync(string compartment, string owner, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "update reg.compartments set owner_subject = @owner where compartment = @compartment and owner_subject is null",
            connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        command.Parameters.Add("@owner", SqlDbType.NVarChar, Sizes.Text).Value = owner;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>Replaces the owner when it is still <paramref name="from"/>; whether it was replaced.</summary>
    public async Task<bool> ReplaceOwnerAsync(string compartment, string from, string to, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "update reg.compartments set owner_subject = @to where compartment = @compartment and owner_subject = @from",
            connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        command.Parameters.Add("@from", SqlDbType.NVarChar, Sizes.Text).Value = from;
        command.Parameters.Add("@to", SqlDbType.NVarChar, Sizes.Text).Value = to;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    // One row per role kept, or one row without a role: the transfer is read from the first, the roles from each.
    public async Task<OwnershipTransfer?> GetTransferAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            select t.compartment, t.from_subject, t.to_subject, t.proposed_at, t.proposed_by, t.expires_at, k.role
            from reg.ownership_transfers t
            left join reg.ownership_transfer_kept_roles k on k.compartment = t.compartment
            where t.compartment = @compartment
            order by k.role
            """,
            connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        (string Compartment, string From, string To, DateTimeOffset ProposedAt, string ProposedBy, DateTimeOffset ExpiresAt)? transfer = null;
        var kept = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            transfer ??= (reader.GetString("compartment"), reader.GetString("from_subject"), reader.GetString("to_subject"),
                reader.GetFieldValue<DateTimeOffset>("proposed_at"), reader.GetString("proposed_by"), reader.GetFieldValue<DateTimeOffset>("expires_at"));
            if (!reader.IsDBNull("role"))
                kept.Add(reader.GetString("role"));
        }
        return transfer is { } first
            ? new OwnershipTransfer(Compartment.Parse(first.Compartment), first.From, first.To, kept,
                new Stamp(first.ProposedAt, Actor.Parse(first.ProposedBy)), first.ExpiresAt)
            : null;
    }

    public async Task SaveTransferAsync(OwnershipTransfer transfer, CancellationToken cancellationToken)
    {
        await DeleteTransferAsync(transfer.Compartment.Value, cancellationToken).ConfigureAwait(false);
        await using (var command = new SqlCommand(
            """
            insert into reg.ownership_transfers (compartment, from_subject, to_subject, proposed_at, proposed_by, expires_at)
            values (@compartment, @from, @to, @proposedAt, @proposedBy, @expiresAt)
            """,
            connection, transaction()))
        {
            command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = transfer.Compartment.Value;
            command.Parameters.Add("@from", SqlDbType.NVarChar, Sizes.Text).Value = transfer.From;
            command.Parameters.Add("@to", SqlDbType.NVarChar, Sizes.Text).Value = transfer.To;
            command.Parameters.Add("@proposedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(transfer.Proposed.At);
            command.Parameters.Add("@proposedBy", SqlDbType.NVarChar, Sizes.Text).Value = transfer.Proposed.By.Value;
            command.Parameters.Add("@expiresAt", SqlDbType.DateTimeOffset).Value = Names.Utc(transfer.ExpiresAt);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (transfer.Kept.Count == 0)
            return;
        await using var kept = new SqlCommand(
            "insert into reg.ownership_transfer_kept_roles (compartment, role) values (@compartment, @role)",
            connection, transaction());
        kept.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = transfer.Compartment.Value;
        var role = kept.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text);
        foreach (var value in transfer.Kept.Distinct(StringComparer.Ordinal))
        {
            role.Value = value;
            await kept.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Seats <paramref name="owner"/> whoever owns the compartment now, in the transaction of the caller; the former owner, or <see langword="null"/>.</summary>
    public async Task<string?> ReplaceOwnerAnyAsync(string compartment, string owner, CancellationToken cancellationToken)
    {
        string? previous = null;
        await using (var select = new SqlCommand(
            "select owner_subject from reg.compartments with (updlock, rowlock) where compartment = @compartment",
            connection, transaction()))
        {
            select.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && !reader.IsDBNull("owner_subject"))
                previous = reader.GetString("owner_subject");
        }

        await using var update = new SqlCommand(
            "update reg.compartments set owner_subject = @owner where compartment = @compartment",
            connection, transaction());
        update.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        update.Parameters.Add("@owner", SqlDbType.NVarChar, Sizes.Text).Value = owner;
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return previous;
    }

    public async Task<bool> ExistsAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select case when exists (select 1 from reg.compartments where compartment = @compartment) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task DeleteTransferAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.ownership_transfers where compartment = @compartment", connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static CompartmentRecord Read(SqlDataReader row)
        => new(Compartment.Parse(row.GetString("compartment")), row.GetString("display_name"), Names.CompartmentStatusOf(row.GetString("status")),
            Names.AuditOf(row), row.IsDBNull("owner_subject") ? null : row.GetString("owner_subject"));
}

/// <summary>The rows of <c>reg.users</c>: the projection of the accounts of Identity.</summary>
internal sealed class UserRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    private const string Columns = "subject, email, display_name, status, created_at, created_by, modified_at, modified_by";

    public async Task<UserRecord?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select top (1) {Columns} from reg.users where email = @email order by subject",
            connection, transaction());
        command.Parameters.Add("@email", SqlDbType.NVarChar, Sizes.Text).Value = email;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<UserRecord?> GetAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {Columns} from reg.users where subject = @subject",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<UserRecord>> ListAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {Columns} from reg.users order by subject",
            connection, transaction());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var users = new List<UserRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            users.Add(Read(reader));
        return users;
    }

    public async Task<IReadOnlyList<UserRecord>> ListAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {Columns} from reg.users where subject in (select cast(value as nvarchar(128)) collate Latin1_General_100_BIN2 from openjson(@subjects))",
            connection, transaction());
        command.Parameters.Add("@subjects", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(subjects);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var users = new List<UserRecord>(subjects.Count);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            users.Add(Read(reader));
        return users;
    }

    public async Task UpsertAsync(UserRecord user, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"""
            begin try
                update reg.users set email = @email, display_name = @displayName, status = @status, modified_at = @modifiedAt, modified_by = @modifiedBy where subject = @subject;
                if @@rowcount = 0
                    insert into reg.users ({Columns}) values (@subject, @email, @displayName, @status, @createdAt, @createdBy, @modifiedAt, @modifiedBy);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
                update reg.users set email = @email, display_name = @displayName, status = @status, modified_at = @modifiedAt, modified_by = @modifiedBy where subject = @subject;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = user.Subject;
        command.Parameters.Add("@email", SqlDbType.NVarChar, Sizes.Text).Value = user.Email;
        command.Parameters.Add("@displayName", SqlDbType.NVarChar, Sizes.Text).Value = user.DisplayName;
        command.Parameters.Add("@status", SqlDbType.NVarChar, Sizes.Text).Value = Names.Of(user.Status);
        command.Parameters.Add("@createdAt", SqlDbType.DateTimeOffset).Value = Names.Utc(user.Audit.Created.At);
        command.Parameters.Add("@createdBy", SqlDbType.NVarChar, Sizes.Text).Value = user.Audit.Created.By.Value;
        command.Parameters.Add("@modifiedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(user.Audit.Modified.At);
        command.Parameters.Add("@modifiedBy", SqlDbType.NVarChar, Sizes.Text).Value = user.Audit.Modified.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static UserRecord Read(SqlDataReader row)
        => new(row.GetString("subject"), row.GetString("email"), row.GetString("display_name"), Names.UserStatusOf(row.GetString("status")),
            Names.AuditOf(row));
}

/// <summary>The rows of <c>reg.applications</c>.</summary>
internal sealed class ApplicationRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select application, names, version, created_at, created_by, modified_at, modified_by from reg.applications order by application",
            connection, transaction());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var applications = new List<ApplicationRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            applications.Add(new ApplicationRecord(reader.GetString("application"),
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString("names"))!, reader.GetString("version"), Names.AuditOf(reader)));
        }
        return applications;
    }

    public async Task UpsertAsync(ApplicationRecord application, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            begin try
                update reg.applications set names = @names, version = @version, modified_at = @modifiedAt, modified_by = @modifiedBy where application = @application;
                if @@rowcount = 0
                    insert into reg.applications (application, names, version, created_at, created_by, modified_at, modified_by) values (@application, @names, @version, @createdAt, @createdBy, @modifiedAt, @modifiedBy);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
                update reg.applications set names = @names, version = @version, modified_at = @modifiedAt, modified_by = @modifiedBy where application = @application;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text).Value = application.Code;
        command.Parameters.Add("@names", SqlDbType.NVarChar, Sizes.Max).Value = JsonSerializer.Serialize(new Dictionary<string, string>(application.Names));
        command.Parameters.Add("@version", SqlDbType.NVarChar, Sizes.Text).Value = application.Version;
        command.Parameters.Add("@createdAt", SqlDbType.DateTimeOffset).Value = Names.Utc(application.Audit.Created.At);
        command.Parameters.Add("@createdBy", SqlDbType.NVarChar, Sizes.Text).Value = application.Audit.Created.By.Value;
        command.Parameters.Add("@modifiedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(application.Audit.Modified.At);
        command.Parameters.Add("@modifiedBy", SqlDbType.NVarChar, Sizes.Text).Value = application.Audit.Modified.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>reg.operations</c>: the catalogue of what can be granted.</summary>
internal sealed class CatalogRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    // The rows of the permissions given, each in its text: the colon is in neither part.
    private const string Any = "application + N':' + operation in (select value from string_split(@permissions, N','))";

    public async Task<IReadOnlyList<CatalogEntry>> ListAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select application, module, operation, kind, declared_second_factor, hardened_second_factor from reg.operations order by application, module, operation",
            connection, transaction());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<CatalogEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            entries.Add(new CatalogEntry(reader.GetString("application"), reader.GetString("module"), reader.GetString("operation"), Names.KindOf(reader.GetString("kind")),
                reader.GetBoolean("declared_second_factor"), reader.GetBoolean("hardened_second_factor")));
        }
        return entries;
    }

    /// <summary>Inserts each entry, or replaces its module, kind and declared second factor — one statement per entry, on one command, in the transaction of the store.</summary>
    public async Task UpsertAsync(IReadOnlyList<CatalogEntry> entries, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            begin try
                update reg.operations set module = @module, kind = @kind, declared_second_factor = @declared where application = @application and operation = @operation;
                if @@rowcount = 0
                    insert into reg.operations (application, operation, module, kind, declared_second_factor, hardened_second_factor) values (@application, @operation, @module, @kind, @declared, 0);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
                update reg.operations set module = @module, kind = @kind, declared_second_factor = @declared where application = @application and operation = @operation;
            end catch
            """,
            connection, transaction());
        var application = command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text);
        var operation = command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text);
        var module = command.Parameters.Add("@module", SqlDbType.NVarChar, Sizes.Text);
        var kind = command.Parameters.Add("@kind", SqlDbType.NVarChar, Sizes.Text);
        var declared = command.Parameters.Add("@declared", SqlDbType.Bit);
        foreach (var entry in entries)
        {
            application.Value = entry.Application;
            operation.Value = entry.Operation;
            module.Value = entry.Module;
            kind.Value = Names.Of(entry.Kind);
            declared.Value = entry.DeclaredSecondFactor;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task HardenAsync(IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken)
    {
        // string_split gives one empty value for an empty list, which is no operation.
        if (permissions.Count == 0)
            return;

        await using var command = new SqlCommand(
            $"update reg.operations set hardened_second_factor = 1 where {Any}",
            connection, transaction());
        command.Parameters.Add("@permissions", SqlDbType.NVarChar, Sizes.Max).Value = string.Join(',', permissions);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // The roles that hold any of the operations, before they lose them.
    public async Task<IReadOnlyList<string>> RolesHoldingAsync(IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken)
    {
        if (permissions.Count == 0)
            return [];

        await using var command = new SqlCommand(
            $"select distinct role from reg.role_operations where {Any} order by role",
            connection, transaction());
        command.Parameters.Add("@permissions", SqlDbType.NVarChar, Sizes.Max).Value = string.Join(',', permissions);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var roles = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            roles.Add(reader.GetString("role"));
        return roles;
    }

    // From the roles first: the catalogue is what their rows reference.
    public async Task RetireAsync(IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken)
    {
        if (permissions.Count == 0)
            return;

        await using (var roles = new SqlCommand(
            $"delete from reg.role_operations where {Any}",
            connection, transaction()))
        {
            roles.Parameters.Add("@permissions", SqlDbType.NVarChar, Sizes.Max).Value = string.Join(',', permissions);
            await roles.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var catalogue = new SqlCommand(
            $"delete from reg.operations where {Any}",
            connection, transaction());
        catalogue.Parameters.Add("@permissions", SqlDbType.NVarChar, Sizes.Max).Value = string.Join(',', permissions);
        await catalogue.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>reg.roles</c> and <c>reg.role_operations</c>.</summary>
internal sealed class RoleRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    private const string Filter = "(@name is null or r.role = @name) and (@scope is null or r.scope = @scope)";

    /// <summary>The roles with their operations and their assignable roles: one, those of a scope, or all, by name.</summary>
    public async Task<IReadOnlyList<Role>> ListAsync(string? name, RoleScope? scope, CancellationToken cancellationToken)
    {
        // Three reads rather than one join: a role's operations and its assignable roles would multiply each other.
        var rows = new List<(string Name, RoleScope Scope, RoleCategory Category, string DisplayName, bool Declared, CompartmentRoleSelector AssignsCompartment, bool AssignsPlatform, bool AssignsLesserPlatform, Audit Audit, string? Application)>();
        await using (var command = new SqlCommand(
            $"""
            select r.role, r.scope, r.category, r.display_name, r.declared, r.assigns_compartment, r.assigns_platform, r.assigns_lesser_platform,
                   r.created_at, r.created_by, r.modified_at, r.modified_by, r.application
            from reg.roles r
            where {Filter}
            order by r.role
            """,
            connection, transaction()))
        {
            AddFilter(command, name, scope);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((reader.GetString("role"), Names.ScopeOf(reader.GetString("scope")), Names.CategoryOf(reader.GetString("category")),
                    reader.GetString("display_name"), reader.GetBoolean("declared"), Names.SelectorOf(reader.GetString("assigns_compartment")),
                    reader.GetBoolean("assigns_platform"), reader.GetBoolean("assigns_lesser_platform"), Names.AuditOf(reader),
                    reader.IsDBNull("application") ? null : reader.GetString("application")));
            }
        }

        var operations = await ListValuesAsync(
            $"select o.role, o.application + N':' + o.operation as value from reg.role_operations o join reg.roles r on r.role = o.role where {Filter} order by o.application, o.operation",
            name, scope, cancellationToken).ConfigureAwait(false);
        var assignable = await ListValuesAsync(
            $"select a.role, a.assignable_role as value from reg.role_assignable_roles a join reg.roles r on r.role = a.role where {Filter} order by a.assignable_role",
            name, scope, cancellationToken).ConfigureAwait(false);
        return rows
            .Select(row => new Role(row.Name, row.Scope, row.Category, row.DisplayName, row.Declared,
                operations.GetValueOrDefault(row.Name, []).Order(StringComparer.Ordinal).Select(Permission.Parse).ToList(),
                new AssignableRoles(row.AssignsCompartment, row.AssignsPlatform, assignable.GetValueOrDefault(row.Name, [])) { LesserPlatform = row.AssignsLesserPlatform },
                row.Audit, row.Application))
            .ToList();
    }

    public async Task UpsertAsync(Role role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            begin try
                update reg.roles set application = @application, scope = @scope, category = @category, display_name = @displayName, declared = @declared, assigns_compartment = @assignsCompartment, assigns_platform = @assignsPlatform, assigns_lesser_platform = @assignsLesserPlatform, modified_at = @modifiedAt, modified_by = @modifiedBy where role = @role;
                if @@rowcount = 0
                    insert into reg.roles (role, application, scope, category, display_name, declared, assigns_compartment, assigns_platform, assigns_lesser_platform, created_at, created_by, modified_at, modified_by) values (@role, @application, @scope, @category, @displayName, @declared, @assignsCompartment, @assignsPlatform, @assignsLesserPlatform, @createdAt, @createdBy, @modifiedAt, @modifiedBy);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
                update reg.roles set application = @application, scope = @scope, category = @category, display_name = @displayName, declared = @declared, assigns_compartment = @assignsCompartment, assigns_platform = @assignsPlatform, assigns_lesser_platform = @assignsLesserPlatform, modified_at = @modifiedAt, modified_by = @modifiedBy where role = @role;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role.Name;
        command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text).Value = (object?)role.Application ?? DBNull.Value;
        command.Parameters.Add("@scope", SqlDbType.NVarChar, Sizes.Text).Value = Names.Of(role.Scope);
        command.Parameters.Add("@category", SqlDbType.NVarChar, Sizes.Text).Value = Names.Of(role.Category);
        command.Parameters.Add("@displayName", SqlDbType.NVarChar, Sizes.Text).Value = role.DisplayName;
        command.Parameters.Add("@declared", SqlDbType.Bit).Value = role.Declared;
        command.Parameters.Add("@assignsCompartment", SqlDbType.NVarChar, Sizes.Text).Value = Names.Of(role.Assignable.Compartment);
        command.Parameters.Add("@assignsPlatform", SqlDbType.Bit).Value = role.Assignable.AllPlatform;
        command.Parameters.Add("@assignsLesserPlatform", SqlDbType.Bit).Value = role.Assignable.LesserPlatform;
        command.Parameters.Add("@createdAt", SqlDbType.DateTimeOffset).Value = Names.Utc(role.Audit.Created.At);
        command.Parameters.Add("@createdBy", SqlDbType.NVarChar, Sizes.Text).Value = role.Audit.Created.By.Value;
        command.Parameters.Add("@modifiedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(role.Audit.Modified.At);
        command.Parameters.Add("@modifiedBy", SqlDbType.NVarChar, Sizes.Text).Value = role.Audit.Modified.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteOperationsAsync(string role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.role_operations where role = @role", connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task InsertOperationsAsync(string role, Permission[] permissions, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "insert into reg.role_operations (role, application, operation) values (@role, @application, @operation)",
            connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        var application = command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text);
        var operation = command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text);
        foreach (var permission in permissions)
        {
            application.Value = permission.Application;
            operation.Value = permission.Operation;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteAssignableAsync(string role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.role_assignable_roles where role = @role", connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task InsertAssignableAsync(string role, string[] roles, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "insert into reg.role_assignable_roles (role, assignable_role) values (@role, @assignable)",
            connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        var assignable = command.Parameters.Add("@assignable", SqlDbType.NVarChar, Sizes.Text);
        foreach (var value in roles)
        {
            assignable.Value = value;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes the role; its operations go with it, and a role still held is refused by the schema.</summary>
    public async Task DeleteAsync(string role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.roles where role = @role", connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddFilter(SqlCommand command, string? name, RoleScope? scope)
    {
        command.Parameters.Add("@name", SqlDbType.NVarChar, Sizes.Text).Value = (object?)name ?? DBNull.Value;
        command.Parameters.Add("@scope", SqlDbType.NVarChar, Sizes.Text).Value = scope is { } s ? Names.Of(s) : DBNull.Value;
    }

    // The values of the roles the filter keeps, by role, in the order the statement gives them.
    private async Task<Dictionary<string, List<string>>> ListValuesAsync(string sql, string? name, RoleScope? scope, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection, transaction());
        AddFilter(command, name, scope);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var role = reader.GetString("role");
            if (!values.TryGetValue(role, out var list))
                values[role] = list = [];
            list.Add(reader.GetString("value"));
        }
        return values;
    }
}

/// <summary>The rows of <c>reg.memberships</c> and <c>reg.member_roles</c>.</summary>
internal sealed class MembershipRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<bool> ExistsAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select case when exists (select 1 from reg.memberships where subject = @subject and compartment = @compartment) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>
    /// The memberships with their roles: those of a user, those of a compartment, or those holding a role — in
    /// which case every role of the membership comes back, not only the one asked.
    /// </summary>
    public async Task<IReadOnlyList<Membership>> ListAsync(string? subject, string? compartment, string? role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            select m.subject, m.compartment, m.granted_at, m.granted_by, r.role
            from reg.memberships m
            left join reg.member_roles r on r.subject = m.subject and r.compartment = m.compartment
            where (@subject is null or m.subject = @subject)
              and (@compartment is null or m.compartment = @compartment)
              and (@role is null or exists (
                    select 1 from reg.member_roles h
                    where h.subject = m.subject and h.compartment = m.compartment and h.role = @role))
            order by m.subject, m.compartment, r.role
            """,
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = (object?)subject ?? DBNull.Value;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = (object?)compartment ?? DBNull.Value;
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = (object?)role ?? DBNull.Value;
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The memberships of the users, with their roles.</summary>
    public async Task<IReadOnlyList<Membership>> ListAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            select m.subject, m.compartment, m.granted_at, m.granted_by, r.role
            from reg.memberships m
            left join reg.member_roles r on r.subject = m.subject and r.compartment = m.compartment
            where m.subject in (select cast(value as nvarchar(128)) collate Latin1_General_100_BIN2 from openjson(@subjects))
            order by m.subject, m.compartment, r.role
            """,
            connection, transaction());
        command.Parameters.Add("@subjects", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(subjects);
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<Membership>> ReadAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<(string Subject, string Compartment, DateTimeOffset GrantedAt, string GrantedBy, string? Role)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetString("subject"), reader.GetString("compartment"), reader.GetFieldValue<DateTimeOffset>("granted_at"),
                reader.GetString("granted_by"), reader.IsDBNull("role") ? null : reader.GetString("role")));
        }
        return rows
            .GroupBy(row => (row.Subject, row.Compartment))
            .Select(group =>
            {
                var first = group.First();
                return new Membership(group.Key.Subject, Compartment.Parse(group.Key.Compartment),
                    group.Where(row => row.Role is not null).Select(row => row.Role!).ToList(),
                    new Stamp(Names.At(first.GrantedAt), Actor.Parse(first.GrantedBy)));
            })
            .ToList();
    }

    public async Task InsertAsync(string subject, string compartment, Stamp granted, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            begin try
                insert into reg.memberships (subject, compartment, granted_at, granted_by) select @subject, @compartment, @grantedAt, @grantedBy where not exists (select 1 from reg.memberships where subject = @subject and compartment = @compartment);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        command.Parameters.Add("@grantedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(granted.At);
        command.Parameters.Add("@grantedBy", SqlDbType.NVarChar, Sizes.Text).Value = granted.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the membership; its roles go with it.</summary>
    public async Task DeleteAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.memberships where subject = @subject and compartment = @compartment", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task InsertRoleAsync(string subject, string compartment, string role, Stamp granted, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            begin try
                insert into reg.member_roles (subject, compartment, role, granted_at, granted_by) select @subject, @compartment, @role, @grantedAt, @grantedBy where not exists (select 1 from reg.member_roles where subject = @subject and compartment = @compartment and role = @role);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        command.Parameters.Add("@grantedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(granted.At);
        command.Parameters.Add("@grantedBy", SqlDbType.NVarChar, Sizes.Text).Value = granted.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteRoleAsync(string subject, string compartment, string role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.member_roles where subject = @subject and compartment = @compartment and role = @role", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes every membership of the compartment; their roles go with them.</summary>
    public async Task DeleteByCompartmentAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.memberships where compartment = @compartment", connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>reg.operator_roles</c>: the platform roles of the users.</summary>
internal sealed class OperatorRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<IReadOnlyList<string>> ListRolesAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("select role from reg.operator_roles where subject = @subject order by role", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var roles = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            roles.Add(reader.GetString("role"));
        return roles;
    }

    public async Task<IReadOnlyList<(string Subject, IReadOnlyCollection<string> Roles)>> ListAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("select subject, role from reg.operator_roles order by subject, role", connection, transaction());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<(string Subject, string Role)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add((reader.GetString("subject"), reader.GetString("role")));
        return rows
            .GroupBy(row => row.Subject, StringComparer.Ordinal)
            .Select(group => (group.Key, (IReadOnlyCollection<string>)group.Select(row => row.Role).ToList()))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> ListByRoleAsync(string role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("select subject from reg.operator_roles where role = @role order by subject", connection, transaction());
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var subjects = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            subjects.Add(reader.GetString("subject"));
        return subjects;
    }

    public async Task InsertAsync(string subject, string role, Stamp granted, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            begin try
                insert into reg.operator_roles (subject, role, granted_at, granted_by) select @subject, @role, @grantedAt, @grantedBy where not exists (select 1 from reg.operator_roles where subject = @subject and role = @role);
            end try
            begin catch
                if error_number() not in (2601, 2627) throw;
            end catch
            """,
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        command.Parameters.Add("@grantedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(granted.At);
        command.Parameters.Add("@grantedBy", SqlDbType.NVarChar, Sizes.Text).Value = granted.By.Value;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string subject, string role, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from reg.operator_roles where subject = @subject and role = @role", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = role;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>reg.invitations</c> and <c>reg.invitation_roles</c>.</summary>
internal sealed class InvitationRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    private const string Select = """
        select i.invitation_id, i.token_hash, i.compartment, i.email, i.designates_owner, i.delivery, i.issued_at, i.issued_by,
               i.expires_at, i.accepted_at, i.accepted_by, i.revoked_at, i.revoked_by, i.validated_at, i.validated_by, r.role
        from reg.invitations i
        left join reg.invitation_roles r on r.invitation_id = i.invitation_id
        """;

    private const string Order = "order by i.issued_at desc, i.invitation_id, r.role";

    public async Task<Invitation?> FindAsync(Guid invitationId, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand($"{Select} where i.invitation_id = @invitationId {Order}", connection, transaction());
        command.Parameters.Add("@invitationId", SqlDbType.UniqueIdentifier).Value = invitationId;
        return (await ReadAsync(command, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
    }

    public async Task<Invitation?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand($"{Select} where i.token_hash = @tokenHash {Order}", connection, transaction());
        command.Parameters.Add("@tokenHash", SqlDbType.NVarChar, Sizes.Text).Value = tokenHash;
        return (await ReadAsync(command, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
    }

    public async Task<IReadOnlyList<Invitation>> ListByCompartmentAsync(string? compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand($"{Select} where i.compartment = @compartment or (@compartment is null and i.compartment is null) {Order}", connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = (object?)compartment ?? DBNull.Value;
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task InsertAsync(Invitation invitation, CancellationToken cancellationToken)
    {
        await using (var command = new SqlCommand(
            """
            insert into reg.invitations (invitation_id, token_hash, compartment, email, designates_owner, delivery, issued_at, issued_by, expires_at, validated_at, validated_by)
            values (@id, @hash, @compartment, @email, @designatesOwner, @delivery, @issuedAt, @issuedBy, @expiresAt, @validatedAt, @validatedBy)
            """,
            connection, transaction()))
        {
            command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = invitation.InvitationId;
            command.Parameters.Add("@hash", SqlDbType.NVarChar, Sizes.Text).Value = invitation.TokenHash;
            command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = (object?)invitation.Compartment?.Value ?? DBNull.Value;
            command.Parameters.Add("@email", SqlDbType.NVarChar, Sizes.Text).Value = invitation.Email;
            command.Parameters.Add("@designatesOwner", SqlDbType.Bit).Value = invitation.DesignatesOwner;
            command.Parameters.Add("@delivery", SqlDbType.NVarChar, Sizes.Text).Value = invitation.Delivery == InvitationDelivery.Hand ? "hand" : "email";
            command.Parameters.Add("@issuedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(invitation.Issued.At);
            command.Parameters.Add("@issuedBy", SqlDbType.NVarChar, Sizes.Text).Value = invitation.Issued.By.Value;
            command.Parameters.Add("@expiresAt", SqlDbType.DateTimeOffset).Value = Names.Utc(invitation.ExpiresAt);
            command.Parameters.Add("@validatedAt", SqlDbType.DateTimeOffset).Value = invitation.Validated is { } validated ? Names.Utc(validated.At) : DBNull.Value;
            command.Parameters.Add("@validatedBy", SqlDbType.NVarChar, Sizes.Text).Value = (object?)invitation.Validated?.By.Value ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (invitation.Roles.Count == 0)
            return;
        await using var roles = new SqlCommand(
            "insert into reg.invitation_roles (invitation_id, role) values (@id, @role)",
            connection, transaction());
        roles.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = invitation.InvitationId;
        var role = roles.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text);
        foreach (var value in invitation.Roles.Distinct(StringComparer.Ordinal))
        {
            role.Value = value;
            await roles.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> RevokeAsync(Guid id, Stamp revoked, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "update reg.invitations set revoked_at = @at, revoked_by = @by where invitation_id = @id and accepted_at is null and revoked_at is null",
            connection, transaction());
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = Names.Utc(revoked.At);
        command.Parameters.Add("@by", SqlDbType.NVarChar, Sizes.Text).Value = revoked.By.Value;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    // The token is spent atomically: of two acceptances at once, one updates the row.
    public async Task<bool> TryAcceptAsync(string hash, string subject, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            update reg.invitations set accepted_at = @at, accepted_by = @subject
            where token_hash = @hash and accepted_at is null and revoked_at is null and expires_at > @at
            """,
            connection, transaction());
        command.Parameters.Add("@hash", SqlDbType.NVarChar, Sizes.Text).Value = hash;
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = Names.Utc(at);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<int> DeleteDeadBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "delete from reg.invitations where accepted_at is null and (expires_at < @before or revoked_at < @before)",
            connection, transaction());
        command.Parameters.Add("@before", SqlDbType.DateTimeOffset).Value = Names.Utc(before);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // One row per role of an invitation, or one row without a role.
    private static async Task<IReadOnlyList<Invitation>> ReadAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<(Guid InvitationId, string TokenHash, string? Compartment, string Email, bool DesignatesOwner, string Delivery,
            DateTimeOffset IssuedAt, string IssuedBy, DateTimeOffset ExpiresAt, DateTimeOffset? AcceptedAt, string? AcceptedBy,
            DateTimeOffset? RevokedAt, string? RevokedBy, DateTimeOffset? ValidatedAt, string? ValidatedBy, string? Role)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetGuid("invitation_id"), reader.GetString("token_hash"), reader.IsDBNull("compartment") ? null : reader.GetString("compartment"), reader.GetString("email"),
                reader.GetBoolean("designates_owner"), reader.GetString("delivery"),
                reader.GetFieldValue<DateTimeOffset>("issued_at"), reader.GetString("issued_by"), reader.GetFieldValue<DateTimeOffset>("expires_at"),
                reader.IsDBNull("accepted_at") ? null : reader.GetFieldValue<DateTimeOffset>("accepted_at"),
                reader.IsDBNull("accepted_by") ? null : reader.GetString("accepted_by"),
                reader.IsDBNull("revoked_at") ? null : reader.GetFieldValue<DateTimeOffset>("revoked_at"),
                reader.IsDBNull("revoked_by") ? null : reader.GetString("revoked_by"),
                reader.IsDBNull("validated_at") ? null : reader.GetFieldValue<DateTimeOffset>("validated_at"),
                reader.IsDBNull("validated_by") ? null : reader.GetString("validated_by"),
                reader.IsDBNull("role") ? null : reader.GetString("role")));
        }
        return rows.GroupBy(row => row.InvitationId).Select(group =>
        {
            var first = group.First();
            return new Invitation(first.InvitationId, first.TokenHash, first.Compartment is null ? null : Compartment.Parse(first.Compartment), first.Email,
                group.Where(row => row.Role is not null).Select(row => row.Role!).ToList(), first.DesignatesOwner,
                first.Delivery == "hand" ? InvitationDelivery.Hand : InvitationDelivery.Email,
                new Stamp(Utc(first.IssuedAt), Actor.Parse(first.IssuedBy)), Utc(first.ExpiresAt),
                first.AcceptedAt is { } accepted ? Utc(accepted) : null, first.AcceptedBy,
                first.RevokedAt is { } revoked ? new Stamp(Utc(revoked), Actor.Parse(first.RevokedBy!)) : null,
                first.ValidatedAt is { } validated ? new Stamp(Utc(validated), Actor.Parse(first.ValidatedBy!)) : null);
        }).ToList();
    }

    private static DateTimeOffset Utc(DateTimeOffset value) => value;
}

/// <summary>The rows of <c>reg.pending_acts</c>.</summary>
internal sealed class PendingActRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    private sealed record InvitationJson(string Email, string[] Roles, string Delivery);

    // The definition as JSON, in the names of the routes. An act of before Registry 8 names its operations without an
    // application: they are the base's, as its script gave it those of the catalogue. One of before 8.1 says nothing of
    // the lesser platform roles: it covers none as a whole.
    private sealed record DefinitionJson(string Scope, string Category, string DisplayName, string[] Operations, string AssignsCompartment, bool AssignsPlatform, string[] AssignableRoles, bool AssignsLesserPlatform = false);

    public async Task<IReadOnlyList<PendingAct>> ListAsync(Guid? actId, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            select act_id, kind, subject, role, compartment, definition, proposed_at, proposed_by, expires_at, validated_at,
                   validated_by, rejected_at, rejected_by, consumed_at, invitation
            from reg.pending_acts
            where (@actId is null or act_id = @actId) order by proposed_at desc, act_id
            """,
            connection, transaction());
        command.Parameters.Add("@actId", SqlDbType.UniqueIdentifier).Value = (object?)actId ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var acts = new List<PendingAct>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            acts.Add(Read(reader));
        return acts;
    }

    public async Task InsertAsync(PendingAct act, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            insert into reg.pending_acts (act_id, kind, subject, role, compartment, definition, invitation, proposed_at, proposed_by, expires_at)
            values (@id, @kind, @subject, @role, @compartment, @definition, @invitation, @proposedAt, @proposedBy, @expiresAt)
            """,
            connection, transaction());
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = act.ActId;
        command.Parameters.Add("@kind", SqlDbType.NVarChar, Sizes.Text).Value = KindOf(act.Kind);
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = (object?)act.Subject ?? DBNull.Value;
        command.Parameters.Add("@role", SqlDbType.NVarChar, Sizes.Text).Value = (object?)act.Role ?? DBNull.Value;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = (object?)act.Compartment?.Value ?? DBNull.Value;
        command.Parameters.Add("@definition", SqlDbType.NVarChar, Sizes.Max).Value = act.Definition is { } definition
            ? JsonSerializer.Serialize(ToJson(act.Scope!.Value, definition))
            : DBNull.Value;
        command.Parameters.Add("@invitation", SqlDbType.NVarChar, Sizes.Max).Value = act.Invitation is { } invitation
            ? JsonSerializer.Serialize(new InvitationJson(invitation.Email, invitation.Roles.ToArray(), invitation.Delivery == InvitationDelivery.Hand ? "hand" : "email"))
            : DBNull.Value;
        command.Parameters.Add("@proposedAt", SqlDbType.DateTimeOffset).Value = Names.Utc(act.Proposed.At);
        command.Parameters.Add("@proposedBy", SqlDbType.NVarChar, Sizes.Text).Value = act.Proposed.By.Value;
        command.Parameters.Add("@expiresAt", SqlDbType.DateTimeOffset).Value = Names.Utc(act.ExpiresAt);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> CloseAsync(Guid id, bool validated, Stamp closed, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            validated
                ? "update reg.pending_acts set validated_at = @at, validated_by = @by where act_id = @id and validated_at is null and rejected_at is null"
                : "update reg.pending_acts set rejected_at = @at, rejected_by = @by where act_id = @id and validated_at is null and rejected_at is null",
            connection, transaction());
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = Names.Utc(closed.At);
        command.Parameters.Add("@by", SqlDbType.NVarChar, Sizes.Text).Value = closed.By.Value;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    // One statement: the act is validated, for this person or for nobody named, and this author, open and not spent — then spent.
    public async Task<bool> ConsumeAsync(Guid id, PendingActKind kind, string? subject, string proposedBy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            update reg.pending_acts set consumed_at = @now
            where act_id = @id and kind = @kind and (subject = @subject or (@subject is null and subject is null)) and proposed_by = @proposedBy
              and validated_at is not null and consumed_at is null and expires_at > @now
            """,
            connection, transaction());
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@kind", SqlDbType.NVarChar, Sizes.Text).Value = KindOf(kind);
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = (object?)subject ?? DBNull.Value;
        command.Parameters.Add("@proposedBy", SqlDbType.NVarChar, Sizes.Text).Value = proposedBy;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = Names.Utc(now);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<int> DeleteInvitationsBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "delete from reg.pending_acts where kind = 'operator_invitation' and expires_at < @before",
            connection, transaction());
        command.Parameters.Add("@before", SqlDbType.DateTimeOffset).Value = Names.Utc(before);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string KindOf(PendingActKind kind) => kind switch
    {
        PendingActKind.PlatformRole => "platform_role",
        PendingActKind.RoleDefinition => "role_definition",
        PendingActKind.OwnershipRescue => "ownership_rescue",
        PendingActKind.HandDelivery => "hand_delivery",
        PendingActKind.OperatorInvitation => "operator_invitation",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown act."),
    };

    private static PendingAct Read(SqlDataReader row)
    {
        var name = row.GetString("kind");
        var kind = name switch
        {
            "platform_role" => PendingActKind.PlatformRole,
            "role_definition" => PendingActKind.RoleDefinition,
            "ownership_rescue" => PendingActKind.OwnershipRescue,
            "hand_delivery" => PendingActKind.HandDelivery,
            "operator_invitation" => PendingActKind.OperatorInvitation,
            _ => throw new InvalidOperationException($"reg.pending_acts holds the kind '{name}', which this package does not know."),
        };
        var json = row.IsDBNull("definition") ? null : JsonSerializer.Deserialize<DefinitionJson>(row.GetString("definition"));
        var invitation = row.IsDBNull("invitation") ? null : JsonSerializer.Deserialize<InvitationJson>(row.GetString("invitation"));
        return new PendingAct(row.GetGuid("act_id"), kind,
            row.IsDBNull("subject") ? null : row.GetString("subject"),
            row.IsDBNull("role") ? null : row.GetString("role"),
            row.IsDBNull("compartment") ? null : Compartment.Parse(row.GetString("compartment")),
            json is null ? null : Names.ScopeOf(json.Scope),
            json is null ? null : new RoleDefinition(Names.CategoryOf(json.Category), json.DisplayName,
                json.Operations.Select(text => Permission.Parse(text.Contains(':', StringComparison.Ordinal) ? text : $"{BaseApplication.Code}:{text}")).ToList(),
                new AssignableRoles(Names.SelectorOf(json.AssignsCompartment), json.AssignsPlatform, json.AssignableRoles) { LesserPlatform = json.AssignsLesserPlatform }),
            new Stamp(Utc(row.GetFieldValue<DateTimeOffset>("proposed_at")), Actor.Parse(row.GetString("proposed_by"))),
            Utc(row.GetFieldValue<DateTimeOffset>("expires_at")),
            row.IsDBNull("validated_at") ? null : new Stamp(Utc(row.GetFieldValue<DateTimeOffset>("validated_at")), Actor.Parse(row.GetString("validated_by"))),
            row.IsDBNull("rejected_at") ? null : new Stamp(Utc(row.GetFieldValue<DateTimeOffset>("rejected_at")), Actor.Parse(row.GetString("rejected_by"))),
            row.IsDBNull("consumed_at") ? null : Utc(row.GetFieldValue<DateTimeOffset>("consumed_at")),
            invitation is null ? null : new OperatorInvitation(invitation.Email, invitation.Roles, invitation.Delivery == "hand" ? InvitationDelivery.Hand : InvitationDelivery.Email));
    }

    private static DefinitionJson ToJson(RoleScope scope, RoleDefinition definition)
    {
        var assignable = definition.Assignable ?? Stellaegis.Registry.AssignableRoles.None;
        return new DefinitionJson(Names.Of(scope), Names.Of(definition.Category), definition.DisplayName,
            definition.Permissions.Select(permission => permission.ToString()).ToArray(),
            Names.Of(assignable.Compartment), assignable.AllPlatform, assignable.Roles.ToArray(), assignable.LesserPlatform);
    }

    private static DateTimeOffset Utc(DateTimeOffset value) => value;
}
