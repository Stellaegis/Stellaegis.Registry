using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Stellaegis.Primitives;

namespace Stellaegis.Registry.SqlServer;

/// <summary>
/// The lists of the compartments, of the users and of the members read a page at a time, and the words they are found
/// by, in <c>reg.compartment_search_terms</c> and <c>reg.user_search_terms</c>.
/// </summary>
/// <remarks>
/// The index of the words is walked in its order from the first prefix, so a page of a search of one word costs what it
/// returns, however many rows match; with several, it may walk every row the first one finds. A row whose several words begin with it is returned at the first of them only, on this page or on
/// another. A further word is looked up for each row walked, one at most: written as an "exists", the planner gathers
/// every row of both words, and sorts them, to return one page. The two conditions on a cursor say one thing twice: the
/// first is what the index seeks by, the second is exact.
/// </remarks>
internal sealed class SearchRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    private const string CompartmentColumns = "c.compartment, c.display_name, c.status, c.created_at, c.created_by, c.modified_at, c.modified_by, c.owner_subject";
    private const string UserColumns = "u.subject, u.email, u.display_name, u.status, u.created_at, u.created_by, u.modified_at, u.modified_by";

    public Task<int> CountCompartmentsAsync(CancellationToken cancellationToken)
        => CountAsync("select count(*) from reg.compartments", null, cancellationToken);

    public Task<int> CountUsersAsync(CancellationToken cancellationToken)
        => CountAsync("select count(*) from reg.users", null, cancellationToken);

    public Task<int> CountMembersAsync(string compartment, CancellationToken cancellationToken)
        => CountAsync("select count(*) from reg.memberships where compartment = @memberOf", compartment, cancellationToken);

    public Task<IReadOnlyList<SearchMatch<CompartmentRecord>>> ReadCompartmentsAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken)
        => ReadAsync(
            prefixes.Count == 0
                ? $"""
                   select top (@limit) c.compartment as search_key, {CompartmentColumns}
                   from reg.compartments as c
                   {(after is null ? "" : "where c.compartment > @afterId")}
                   order by c.compartment
                   """
                : $"""
                   select top (@limit) w.term as search_key, {CompartmentColumns}
                   from reg.compartment_search_terms as w
                   join reg.compartments as c on c.compartment = w.compartment
                   {OtherWords("reg.compartment_search_terms", "compartment", prefixes)}
                   where {FirstWord("reg.compartment_search_terms", "compartment", after)}
                   order by w.term, w.compartment
                   """,
            null, prefixes, after, limit,
            row => (CompartmentRepository.Read(row), row.GetString("compartment")), cancellationToken);

    public Task<IReadOnlyList<SearchMatch<UserRecord>>> ReadUsersAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken)
        => ReadAsync(
            prefixes.Count == 0
                ? $"""
                   select top (@limit) u.email as search_key, {UserColumns}
                   from reg.users as u
                   {(after is null ? "" : "where u.email >= @afterKey and (u.email > @afterKey or u.subject > @afterId)")}
                   order by u.email, u.subject
                   """
                : $"""
                   select top (@limit) w.term as search_key, {UserColumns}
                   from reg.user_search_terms as w
                   join reg.users as u on u.subject = w.subject
                   {OtherWords("reg.user_search_terms", "subject", prefixes)}
                   where {FirstWord("reg.user_search_terms", "subject", after)}
                   order by w.term, w.subject
                   """,
            null, prefixes, after, limit,
            row => (UserRepository.Read(row), row.GetString("subject")), cancellationToken);

    // From the members, the "loop" join and the "apply" keeping it so, never from the index of the words or of the
    // e-mails: the optimizer supposes the members spread evenly along it, and walks the whole base when they are not. A
    // page costs the size of the compartment, however many people the base holds. Who they are and their roles are read
    // for the page only. A role is an identifier: a space parts two.
    public Task<IReadOnlyList<SearchMatch<MemberRecord>>> ReadMembersAsync(Compartment compartment, IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken)
        => ReadAsync(
            $"""
            select p.search_key, {UserColumns}, p.granted_at, p.granted_by,
                   (select string_agg(cast(r.role as nvarchar(max)), N' ') within group (order by r.role) from reg.member_roles as r where r.subject = p.subject and r.compartment = @memberOf) as roles
            from (
              {(prefixes.Count == 0
                ? $"""
                   select top (@limit) e.email as search_key, w.subject, w.granted_at, w.granted_by
                   from reg.memberships as w
                   inner loop join reg.users as e on e.subject = w.subject
                   where w.compartment = @memberOf
                     {(after is null ? "" : "and (e.email > @afterKey or (e.email = @afterKey and w.subject > @afterId))")}
                   order by e.email, w.subject
                   """
                : $"""
                   select top (@limit) f.term as search_key, w.subject, w.granted_at, w.granted_by
                   from reg.memberships as w
                   cross apply (select top (1) t.term from reg.user_search_terms as t with (forceseek, index(ix_user_search_terms_subject)) where t.subject = w.subject and t.term like @prefix escape N'\' order by t.term) as f
                   {OtherWords("reg.user_search_terms", "subject", prefixes)}
                   where w.compartment = @memberOf
                     {(after is null ? "" : "and (f.term > @afterKey or (f.term = @afterKey and w.subject > @afterId))")}
                   order by f.term, w.subject
                   """)}
            ) as p
            join reg.users as u on u.subject = p.subject
            order by p.search_key, p.subject
            """,
            compartment.Value, prefixes, after, limit,
            row =>
            {
                var user = UserRepository.Read(row);
                var roles = row.IsDBNull("roles") ? [] : row.GetString("roles").Split(' ');
                var granted = new Stamp(Names.At(row.GetFieldValue<DateTimeOffset>("granted_at")), Actor.Parse(row.GetString("granted_by")));
                return (new MemberRecord(user, new Membership(user.Subject, compartment, roles, granted)), user.Subject);
            }, cancellationToken);

    public async Task<IReadOnlyList<CompartmentRecord>> LookupCompartmentsAsync(IReadOnlyCollection<string> compartments, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"""
            select {CompartmentColumns} from reg.compartments as c
            where c.compartment in (select cast(value as nvarchar(63)) collate Latin1_General_100_BIN2 from openjson(@compartments))
            order by c.compartment
            """,
            connection, transaction());
        command.Parameters.Add("@compartments", SqlDbType.NVarChar, Sizes.Max).Value = JsonSerializer.Serialize(compartments);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var records = new List<CompartmentRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            records.Add(CompartmentRepository.Read(reader));
        return records;
    }

    /// <summary>Replaces the words of a user, in the transaction that wrote them: the row it holds keeps two writers apart.</summary>
    public Task ReplaceUserTermsAsync(UserRecord user, CancellationToken cancellationToken)
        => ReplaceTermsAsync("reg.user_search_terms", "subject", user.Subject, RegistrySearchTerms.OfUser(user.Email, user.DisplayName), cancellationToken);

    /// <summary>Replaces the words of a compartment, in the transaction that wrote it.</summary>
    public Task ReplaceCompartmentTermsAsync(CompartmentRecord compartment, CancellationToken cancellationToken)
        => ReplaceTermsAsync("reg.compartment_search_terms", "compartment", compartment.Compartment.Value,
            RegistrySearchTerms.OfCompartment(compartment.Compartment, compartment.DisplayName), cancellationToken);

    // The words of one row, by their own index, whatever the optimizer thinks of the prefix, which it does not know: by the
    // index of the words, it reads every row of the prefix again for each row walked.
    private static string FirstWord(string table, string id, SearchCursor? after)
        => $"""
           w.term like @prefix escape N'\'
             and not exists (select 1 from {table} as o with (forceseek, index({ByRow(id)})) where o.{id} = w.{id} and o.term like @prefix escape N'\' and o.term < w.term)
             {(after is null ? "" : $"and w.term >= @afterKey and (w.term > @afterKey or w.{id} > @afterId)")}
           """;

    private static string OtherWords(string table, string id, IReadOnlyList<string> prefixes)
        => string.Concat(prefixes.Skip(1).Select((_, i) =>
            $"cross apply (select top (1) 1 as found from {table} as e with (forceseek, index({ByRow(id)})) where e.{id} = w.{id} and e.term like @other{i} escape N'\\') as e{i} "));

    private static string ByRow(string id) => id == "subject" ? "ix_user_search_terms_subject" : "ix_compartment_search_terms_compartment";

    // The pattern of "begins with", what the person typed taken literally.
    private static string BeginningWith(string prefix)
        => prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[") + "%";

    private async Task<IReadOnlyList<SearchMatch<T>>> ReadAsync<T>(
        string sql, string? memberOf, IReadOnlyList<string> prefixes, SearchCursor? after, int limit, Func<SqlDataReader, (T Item, string Id)> read, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection, transaction());
        if (memberOf is not null)
            command.Parameters.Add("@memberOf", SqlDbType.NVarChar, Sizes.Text).Value = memberOf;
        if (prefixes.Count > 0)
            command.Parameters.Add("@prefix", SqlDbType.NVarChar, Sizes.Text).Value = BeginningWith(prefixes[0]);
        for (var i = 1; i < prefixes.Count; i++)
            command.Parameters.Add($"@other{i - 1}", SqlDbType.NVarChar, Sizes.Text).Value = BeginningWith(prefixes[i]);
        if (after is not null)
        {
            command.Parameters.Add("@afterKey", SqlDbType.NVarChar, Sizes.Text).Value = after.Key;
            command.Parameters.Add("@afterId", SqlDbType.NVarChar, Sizes.Text).Value = after.Id;
        }
        command.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var matches = new List<SearchMatch<T>>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var (item, id) = read(reader);
            matches.Add(new SearchMatch<T>(reader.GetString("search_key"), id, item));
        }
        return matches;
    }

    private async Task<int> CountAsync(string sql, string? memberOf, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection, transaction());
        if (memberOf is not null)
            command.Parameters.Add("@memberOf", SqlDbType.NVarChar, Sizes.Text).Value = memberOf;
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    // The words already there are left alone: a change of status, or the same name recorded again, writes none. Two words
    // the module holds for two may be one under the collation of the column: compared, and made distinct, under it.
    private async Task ReplaceTermsAsync(string table, string id, string value, IReadOnlyCollection<string> terms, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"""
            declare @words table (term nvarchar(320) collate Latin1_General_100_CI_AI not null primary key);
            insert into @words (term) select distinct cast(value as nvarchar(320)) collate Latin1_General_100_CI_AI from openjson(@terms);
            delete t from {table} as t where t.{id} = @id and not exists (select 1 from @words as w where w.term = t.term);
            insert into {table} (term, {id}) select w.term, @id from @words as w where not exists (select 1 from {table} as t where t.{id} = @id and t.term = w.term);
            """,
            connection, transaction());
        command.Parameters.Add("@id", SqlDbType.NVarChar, Sizes.Text).Value = value;
        command.Parameters.Add("@terms", SqlDbType.NVarChar, Sizes.Max).Value = JsonSerializer.Serialize(terms);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
