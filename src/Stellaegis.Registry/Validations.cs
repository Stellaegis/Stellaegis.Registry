using Stellaegis.Primitives;

namespace Stellaegis.Registry;

/// <summary>The acts that take effect only once a second channel validated them.</summary>
public enum PendingActKind
{
    /// <summary>The assignment of a platform role: whoever holds the platform holds every compartment.</summary>
    PlatformRole,

    /// <summary>The creation of a role, or a change of its operations, its assignable list or its category.</summary>
    RoleDefinition,

    /// <summary>The rescue of a compartment whose owner is unreachable, gone or dead: another owner seated by the platform.</summary>
    OwnershipRescue,

    /// <summary>
    /// A reset link of an active account handed over to an administrator — the way back for a person who lost both their
    /// mailbox and their password, and the way in for an administrator who would take an account. Validated, it
    /// changes nothing here: its author spends it once, for that person, through the accounts.
    /// </summary>
    HandDelivery,

    /// <summary>
    /// The invitation of an operator: platform roles given to an address. Validated before its link exists, so that
    /// accepting it needs nobody else; validated, it is sent, or its author collects its link, once.
    /// </summary>
    OperatorInvitation,
}

/// <summary>The invitation of an operator, as it was proposed.</summary>
/// <param name="Email">The address invited, lowercase.</param>
/// <param name="Roles">The platform roles it gives.</param>
/// <param name="Delivery">How its link reaches the person, once validated.</param>
public sealed record OperatorInvitation(string Email, IReadOnlyCollection<string> Roles, InvitationDelivery Delivery);

/// <summary>Where a validation comes from.</summary>
public enum ValidationChannel
{
    /// <summary>
    /// The administration routes: a person other than the author, holding <c>validations.decide</c> — or the author, signed
    /// in again (<see cref="SessionProof"/>), while nobody else could validate the act.
    /// </summary>
    Screen,

    /// <summary>
    /// The <c>validate</c> verb of the host: the same executable, a process apart, under the administration connection of
    /// the database, the actor the system account that ran it. The frontier is the system access that guards the
    /// connection: whoever stole a web access asks, and the act waits. It may validate the act of the only operator.
    /// </summary>
    Console,
}

/// <summary>
/// What the session of a person proves, read from their token: when they signed in, its <c>auth_time</c>, and whether with a
/// second factor, its <c>amr</c> holding <c>mfa</c>. An author alone validates their own act on it, and only on a sign-in
/// made for that: whoever holds a stolen session cannot sign in again.
/// </summary>
/// <param name="AuthenticatedAt">When the person signed in, or <see langword="null"/> when the session does not say.</param>
/// <param name="SecondFactor">Whether the sign-in proved a second factor.</param>
public sealed record SessionProof(DateTimeOffset? AuthenticatedAt, bool SecondFactor)
{
    /// <summary>How long after signing in again an author alone validates their own act: five minutes.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>Whether the person signed in again for <paramref name="act"/>: since it was proposed, with a second factor, less than <see cref="Window"/> before <paramref name="now"/>.</summary>
    public bool Covers(PendingAct act, DateTimeOffset now)
        => SecondFactor && AuthenticatedAt is { } at && at > Guard.NotNull(act).Proposed.At && now - at <= Window;
}

/// <summary>
/// An act waiting for its validation: until then it exists nowhere else — a platform role waiting is in no snapshot of
/// rights, a role definition waiting changes no role. The row stays once closed, the trace of who proposed and who
/// validated or rejected.
/// </summary>
/// <param name="ActId">Its identity.</param>
/// <param name="Kind">What it does.</param>
/// <param name="Subject">The user it concerns: given the platform role, or seated as owner; <see langword="null"/> for a role definition and for an invitation.</param>
/// <param name="Role">The platform role assigned, or the role defined; <see langword="null"/> for a rescue.</param>
/// <param name="Compartment">The compartment rescued; <see langword="null"/> otherwise.</param>
/// <param name="Scope">The scope of the role defined, for a creation or a change; <see langword="null"/> otherwise.</param>
/// <param name="Definition">The definition proposed; <see langword="null"/> but for a role definition.</param>
/// <param name="Proposed">When and by whom it was proposed: its author, who answers for it.</param>
/// <param name="ExpiresAt">When it lapses, unvalidated.</param>
/// <param name="Validated">When and by whom it was validated, or <see langword="null"/>.</param>
/// <param name="Rejected">When and by whom it was rejected or withdrawn, or <see langword="null"/>.</param>
/// <param name="ConsumedAt">When its author spent it, validated — the reset link handed over, the link of an invitation collected —, or <see langword="null"/>.</param>
/// <param name="Invitation">The invitation proposed; <see langword="null"/> but for the invitation of an operator.</param>
public sealed record PendingAct(
    Guid ActId, PendingActKind Kind, string? Subject, string? Role, Compartment? Compartment, RoleScope? Scope, RoleDefinition? Definition,
    Stamp Proposed, DateTimeOffset ExpiresAt, Stamp? Validated = null, Stamp? Rejected = null, DateTimeOffset? ConsumedAt = null,
    OperatorInvitation? Invitation = null)
{
    /// <summary>How long an act waits for its validation: seven days.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>Whether it can still be validated at <paramref name="now"/>: neither closed nor lapsed.</summary>
    public bool IsPendingAt(DateTimeOffset now) => Validated is null && Rejected is null && now < ExpiresAt;
}

/// <summary>What a sensitive act became: applied at once — by the installation —, or waiting for its validation.</summary>
/// <typeparam name="T">What it produces once applied.</typeparam>
/// <param name="Value">What it produced, when applied; <see langword="null"/> while it waits.</param>
/// <param name="Pending">The act waiting, or <see langword="null"/> when it was applied.</param>
public sealed record ActOutcome<T>(T? Value, PendingAct? Pending) where T : class
{
    /// <summary>Whether it waits for its validation.</summary>
    public bool IsPending => Pending is not null;
}

/// <summary>The acts waiting for a validation. An adapter implements it; <c>Stellaegis.Registry.PostgreSQL</c> on <c>reg.pending_acts</c>.</summary>
public interface IPendingActStore
{
    /// <summary>Inserts the act.</summary>
    Task InsertAsync(PendingAct act, CancellationToken cancellationToken = default);

    /// <summary>The act, or <see langword="null"/>.</summary>
    Task<PendingAct?> GetAsync(Guid actId, CancellationToken cancellationToken = default);

    /// <summary>Every act, closed ones included, the newest first.</summary>
    Task<IReadOnlyList<PendingAct>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Spends an act of <paramref name="kind"/> validated, for <paramref name="subject"/> — <see langword="null"/> when the
    /// kind names nobody — and the author <paramref name="proposedBy"/>, before it lapses at <paramref name="now"/>:
    /// whether it did — the check and the spending are one, of two at once, one passes.
    /// </summary>
    Task<bool> TryConsumeAsync(Guid actId, PendingActKind kind, string? subject, Actor proposedBy, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Closes the act as validated when it is still open; whether it was — of two validations at once, one passes.</summary>
    Task<bool> MarkValidatedAsync(Guid actId, Stamp validated, CancellationToken cancellationToken = default);

    /// <summary>Closes the act as rejected when it is still open; whether it was.</summary>
    Task<bool> MarkRejectedAsync(Guid actId, Stamp rejected, CancellationToken cancellationToken = default);

    /// <summary>Deletes the invitations of operators that lapsed before <paramref name="before"/>, whatever became of them; how many. They hold an address.</summary>
    Task<int> DeleteInvitationsBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken = default);
}

/// <summary>
/// The validation of the sensitive acts (<see cref="PendingActKind"/>) by a second channel. On screen, a person other
/// than the author, holding <c>validations.decide</c>, whose lists cover the platform roles validated, who does not hold the role redefined. At the
/// console, the <c>validate</c> verb of the host, which may validate any act, the only operator's included. Validating
/// applies the act, checked again; the act keeps its author and its validator.
/// </summary>
/// <remarks>
/// An author whose act nobody else could validate validates it themselves on screen, signed in again since they proposed it
/// (<see cref="SessionProof"/>): an administrator alone brings in the second one without the console. The act then names them
/// twice. A reset link handed over is never validated so: it would let an administrator alone sign in as somebody else.
/// </remarks>
public interface IValidations
{
    /// <summary>The acts, closed ones included, the newest first.</summary>
    Task<IReadOnlyList<PendingAct>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Validates the act and applies it; on screen, never one's own, the session saying nothing.</summary>
    Task<Result> ValidateAsync(Guid actId, Actor actor, ValidationChannel channel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the act and applies it, <paramref name="session"/> saying how the person signed in: on screen, an author
    /// whose act nobody else could validate is asked to have signed in again for it (<see cref="RegistryErrors.SignInRequired"/>).
    /// </summary>
    Task<Result> ValidateAsync(Guid actId, Actor actor, ValidationChannel channel, SessionProof? session, CancellationToken cancellationToken = default)
        => ValidateAsync(actId, actor, channel, cancellationToken);

    /// <summary>
    /// Whether <paramref name="actor"/>, its author, may validate <paramref name="act"/> themselves once signed in again: it
    /// is open, they could validate it were it another's, and nobody else could. True at this moment only: the validation
    /// checks it again.
    /// </summary>
    Task<bool> MayValidateAloneAsync(PendingAct act, Actor actor, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>Rejects the act: its author withdraws it, or whoever could validate it refuses it.</summary>
    Task<Result> RejectAsync(Guid actId, Actor actor, ValidationChannel channel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Proposes to hand a reset link of the account of <paramref name="subject"/> over to <paramref name="actor"/>: an act
    /// that waits for a second person — on screen, one who also reaches the person (<see cref="IUserDirectory.ReachesAsync"/>),
    /// never its author — or for the console. The actor must reach the person. Validated, the act changes nothing here;
    /// <see cref="TryConsumeHandDeliveryAsync"/> spends it.
    /// </summary>
    Task<Result<PendingAct>> ProposeHandDeliveryAsync(string subject, Actor actor, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether <paramref name="actId"/> is a hand delivery validated, for <paramref name="subject"/>, proposed by
    /// <paramref name="actor"/>, not lapsed nor spent: <see langword="true"/> spends it, once.
    /// </summary>
    Task<bool> TryConsumeHandDeliveryAsync(Guid actId, string subject, Actor actor, CancellationToken cancellationToken = default);
}

internal sealed class Validations(
    IPendingActStore store,
    ActProposals proposals,
    IUserStore users,
    IRoleStore roles,
    IOperatorStore operators,
    AssignmentRules rules,
    Roles roleService,
    Operators operatorService,
    Ownership ownership,
    Invitations invitations,
    IEventPublisher publisher,
    TimeProvider time) : IValidations
{
    public Task<IReadOnlyList<PendingAct>> ListAsync(CancellationToken cancellationToken = default) => store.ListAsync(cancellationToken);

    public Task<Result> ValidateAsync(Guid actId, Actor actor, ValidationChannel channel, CancellationToken cancellationToken = default)
        => ValidateAsync(actId, actor, channel, session: null, cancellationToken);

    public async Task<Result> ValidateAsync(Guid actId, Actor actor, ValidationChannel channel, SessionProof? session, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        var act = await store.GetAsync(actId, cancellationToken).ConfigureAwait(false);
        var open = Open(act);
        if (open.IsFailure)
            return open;
        if (channel == ValidationChannel.Screen && await WhyNotOnScreenAsync(act!, actor, session, cancellationToken).ConfigureAwait(false) is { } refused)
            return Result.Failure(refused);

        // Checked again, as an acceptance is: what the act assumed may have changed since it was proposed.
        var applied = act!.Kind switch
        {
            PendingActKind.PlatformRole => await operatorService.ApplyAsync(act.Subject!, act.Role!, act.Proposed.By, cancellationToken).ConfigureAwait(false),
            PendingActKind.RoleDefinition => await roleService.ApplyAsync(act.Role!, act.Scope!.Value, act.Definition!, act.Proposed.By, cancellationToken).ConfigureAwait(false),
            PendingActKind.OwnershipRescue => await ownership.ApplyRescueAsync(act.Compartment!, act.Subject!, act.Proposed.By, cancellationToken).ConfigureAwait(false),
            PendingActKind.OperatorInvitation => await invitations.ApplyOperatorAsync(act, new Stamp(time.GetUtcNow(), actor), cancellationToken).ConfigureAwait(false),
            // Nothing to apply here: its author spends it, through the accounts.
            _ => await rules.ReachesAsync(act.Proposed.By, act.Subject!, cancellationToken).ConfigureAwait(false) is { } beyond
                ? Result.Failure(beyond)
                : Result.Success(),
        };
        if (applied.IsFailure)
            return applied;
        var now = time.GetUtcNow();
        if (!await store.MarkValidatedAsync(actId, new Stamp(now, actor), cancellationToken).ConfigureAwait(false))
            return Result.Failure(RegistryErrors.ActClosed());
        await publisher.PublishAsync(new PendingActClosedEvent { OccurredAt = now, ActId = actId, Kind = act.Kind, Validated = true, ProposedBy = act.Proposed.By, By = actor }, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<bool> MayValidateAloneAsync(PendingAct act, Actor actor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(act);
        Guard.NotNull(actor);
        return IsAuthor(act, actor) && act.IsPendingAt(time.GetUtcNow())
            && await IsAloneAsync(act, cancellationToken).ConfigureAwait(false)
            && await WhyNotValidatorAsync(act, actor, cancellationToken).ConfigureAwait(false) is null;
    }

    public async Task<Result> RejectAsync(Guid actId, Actor actor, ValidationChannel channel, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        var act = await store.GetAsync(actId, cancellationToken).ConfigureAwait(false);
        var open = Open(act);
        if (open.IsFailure)
            return open;
        // Its author withdraws it; anyone who could validate it refuses it.
        if (channel == ValidationChannel.Screen && actor != act!.Proposed.By
            && await WhyNotValidatorAsync(act, actor, cancellationToken).ConfigureAwait(false) is { } refused)
            return Result.Failure(refused);
        var now = time.GetUtcNow();
        if (!await store.MarkRejectedAsync(actId, new Stamp(now, actor), cancellationToken).ConfigureAwait(false))
            return Result.Failure(RegistryErrors.ActClosed());
        await publisher.PublishAsync(new PendingActClosedEvent { OccurredAt = now, ActId = actId, Kind = act!.Kind, Validated = false, ProposedBy = act.Proposed.By, By = actor }, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<PendingAct>> ProposeHandDeliveryAsync(string subject, Actor actor, CancellationToken cancellationToken = default)
    {
        subject = RegistryRules.NormalizeSubject(subject);
        Guard.NotNull(actor);
        if (await users.GetAsync(subject, cancellationToken).ConfigureAwait(false) is null)
            return Result.Failure<PendingAct>(RegistryErrors.UserNotFound(subject));
        if (await rules.ReachesAsync(actor, subject, cancellationToken).ConfigureAwait(false) is { } beyond)
            return Result.Failure<PendingAct>(beyond);
        return await proposals.ProposeAsync(new ProposedAct(PendingActKind.HandDelivery) { Subject = subject }, actor, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TryConsumeHandDeliveryAsync(Guid actId, string subject, Actor actor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        return RegistryRules.IsSubject(subject)
            && await store.TryConsumeAsync(actId, PendingActKind.HandDelivery, RegistryRules.NormalizeSubject(subject), actor, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    private Result Open(PendingAct? act)
    {
        if (act is null)
            return Result.Failure(RegistryErrors.ActNotFound());
        if (act.Validated is not null || act.Rejected is not null)
            return Result.Failure(RegistryErrors.ActClosed());
        return time.GetUtcNow() >= act.ExpiresAt ? Result.Failure(RegistryErrors.ActExpired()) : Result.Success();
    }

    // A person is their subject, whatever format a token writes its GUID in.
    private static bool IsAuthor(PendingAct act, Actor actor)
        => actor == act.Proposed.By
            || RegistryRules.IsSubject(actor.Value) && AssignmentRules.Own(RegistryRules.NormalizeSubject(actor.Value), act.Proposed.By) is not null;

    // On screen: a person other than the author; the author alone, signed in again since they proposed the act.
    private async Task<Error?> WhyNotOnScreenAsync(PendingAct act, Actor actor, SessionProof? session, CancellationToken cancellationToken)
    {
        var own = IsAuthor(act, actor);
        if (own && RegistryRules.IsSubject(actor.Value) && !await IsAloneAsync(act, cancellationToken).ConfigureAwait(false))
            return RegistryErrors.OwnAct();
        if (await WhyNotValidatorAsync(act, actor, cancellationToken).ConfigureAwait(false) is { } refused)
            return refused;
        return own && session?.Covers(act, time.GetUtcNow()) != true ? RegistryErrors.SignInRequired() : null;
    }

    // Whether nobody but its author could validate the act on screen. Decided act by act: a security manager validates many
    // acts and never a super administrator. A reset link in hand lets its holder sign in as somebody else: it always waits
    // for another person, or for the console.
    private async Task<bool> IsAloneAsync(PendingAct act, CancellationToken cancellationToken)
    {
        if (act.Kind == PendingActKind.HandDelivery)
            return false;
        var decide = BaseApplication.Permission(RegistryOperations.ValidationsDecide);
        var deciding = (await roles.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            .Where(role => role.Permissions.Contains(decide)).Select(role => role.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (subject, held) in await operators.ListAsync(cancellationToken).ConfigureAwait(false))
        {
            var other = Actor.Parse(subject);
            if (!IsAuthor(act, other) && held.Any(deciding.Contains) && await WhyNotValidatorAsync(act, other, cancellationToken).ConfigureAwait(false) is null)
                return false;
        }
        return true;
    }

    // Whoever validates: a person active, holding validations.decide by a platform role, and, for a platform role, whose
    // lists cover it; for a role redefined, who does not hold it.
    private async Task<Error?> WhyNotValidatorAsync(PendingAct act, Actor actor, CancellationToken cancellationToken)
    {
        if (!RegistryRules.IsSubject(actor.Value))
            return RegistryErrors.NotValidator();
        var validator = RegistryRules.NormalizeSubject(actor.Value);
        if ((await users.GetAsync(validator, cancellationToken).ConfigureAwait(false))?.Status != UserStatus.Active)
            return RegistryErrors.NotValidator();
        var all = (await roles.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).ToDictionary(role => role.Name, StringComparer.Ordinal);
        var held = await operators.ListRolesAsync(validator, cancellationToken).ConfigureAwait(false);
        var decide = BaseApplication.Permission(RegistryOperations.ValidationsDecide);
        if (!held.Any(name => all.TryGetValue(name, out var role) && role.Permissions.Contains(decide)))
            return RegistryErrors.NotValidator();
        switch (act.Kind)
        {
            case PendingActKind.PlatformRole:
                return await rules.CheckAsync(actor, act.Subject!, compartment: null, [act.Role!], cancellationToken).ConfigureAwait(false);
            case PendingActKind.OperatorInvitation:
                return await rules.CoversAsync(actor, compartment: null, act.Invitation!.Roles, cancellationToken).ConfigureAwait(false);
            case PendingActKind.RoleDefinition when all.TryGetValue(act.Role!, out var defined):
                return await roleService.HeldByAsync(defined, actor, cancellationToken).ConfigureAwait(false) ? RegistryErrors.RoleHeldByAuthor(defined.Name) : null;
            case PendingActKind.HandDelivery:
                return await rules.ReachesAsync(actor, act.Subject!, cancellationToken).ConfigureAwait(false);
            default:
                return null;
        }
    }
}

/// <summary>What an act proposed names, by its kind.</summary>
internal sealed record ProposedAct(PendingActKind Kind)
{
    public string? Subject { get; init; }

    public string? Role { get; init; }

    public Compartment? Compartment { get; init; }

    public RoleScope? Scope { get; init; }

    public RoleDefinition? Definition { get; init; }

    public OperatorInvitation? Invitation { get; init; }
}

/// <summary>Proposes the sensitive acts: one open act per target, waiting <see cref="PendingAct.Lifetime"/>.</summary>
internal sealed class ActProposals(IPendingActStore store, IEventPublisher publisher, TimeProvider time)
{
    public async Task<Result<PendingAct>> ProposeAsync(ProposedAct proposed, Actor actor, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        // One open act per target: a second proposal waits for the first to be validated, rejected or lapsed.
        var open = (await store.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(act =>
            act.IsPendingAt(now) && act.Kind == proposed.Kind && act.Subject == proposed.Subject && act.Role == proposed.Role
            && act.Compartment == proposed.Compartment && act.Invitation?.Email == proposed.Invitation?.Email);
        if (open is not null)
            return Result.Failure<PendingAct>(RegistryErrors.ActPending(open.ActId));
        var act = new PendingAct(Guid.NewGuid(), proposed.Kind, proposed.Subject, proposed.Role, proposed.Compartment, proposed.Scope, proposed.Definition,
            new Stamp(now, actor), now + PendingAct.Lifetime, Invitation: proposed.Invitation);
        await store.InsertAsync(act, cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new ActProposedEvent { OccurredAt = now, ActId = act.ActId, Kind = act.Kind, By = actor }, cancellationToken).ConfigureAwait(false);
        return Result.Success(act);
    }
}
