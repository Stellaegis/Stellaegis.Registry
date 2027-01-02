# Stellaegis.Registry

Stellaegis.Registry is the registry of a .NET application assembled on
[Stellaegis.Primitives](https://github.com/Stellaegis/Stellaegis.Primitives): what gives a right its meaning. It
holds the applications that share the base and the operations each declares, the compartments and their owners, the
users, the roles that group the operations, the memberships of the people in the compartments, the roles of the operators of the platform, the
invitations, and the sensitive acts waiting for a second channel. From those it computes the effective rights of a
person in a space, and hands them — synchronously, after every change — to the decision point,
[Stellaegis.Access](https://github.com/Stellaegis/Stellaegis.Access), through a port the host implements in five
lines.

It knows neither accounts (`Stellaegis.Identity`, whose registered users it records), nor tokens
(`Stellaegis.Issuer`), nor decisions (`Stellaegis.Access`). It is the enterprise subset of a registry: one
compartment or several, no onboarding, no provisioning, no tenant portal — those belong to the package of the SaaS,
to come. It depends on Primitives alone; a host composes it with the three others.

The library targets .NET 10 and is released under the MIT license.

## Packages

| Package | Contents | Depends on |
| --- | --- | --- |
| `Stellaegis.Registry` | The applications and their manifests, the platform roles of the base; the compartments and their owners, the users, the catalogue, the roles, the memberships, the operators, the invitations, the validations; the effective rights and the `IRightsSink` port; the module and its operations; the in-memory stores | `Stellaegis.Primitives`, `Stellaegis.Primitives.Hosting` |
| `Stellaegis.Registry.PostgreSQL` | The stores on PostgreSQL, and the `reg` schema declared as a module database for the installation and the verification | `Stellaegis.Primitives.Data`, Npgsql |
| `Stellaegis.Registry.SqlServer` | The same stores and the same `reg` schema on SQL Server | `Stellaegis.Primitives.Data`, Microsoft.Data.SqlClient |
| `Stellaegis.Registry.AspNetCore` | The administration routes, each under its operation, decided in the shared space; the invitation routes; the rule on a person, the authorization of a `Subject` | `Stellaegis.Primitives.AspNetCore`, ASP.NET Core |
| `Stellaegis.Registry.Identity` | The registry and `Stellaegis.Identity` composed: the ports of the accounts answered by the registry — the second person who approves a reset link handed over, the invitation an account accepts | `Stellaegis.Registry`, `Stellaegis.Identity` |

The packages share one version. They started at the major version of Stellaegis.Primitives, 5; 8.3.1 runs on
Primitives 6.2.0, and hands its rights to Access 7, 7.1.0 for a sink that suspends or takes several persons at once.
`Stellaegis.Registry.Identity` is the one package that depends on another module of the family: a package of composition,
the one place the registry and the accounts meet, so that no host copies the bridge.

## A host, in full

An enterprise application — one compartment, the company, and the shared space of the platform — holding its
accounts, issuing its tokens, deciding its rights and giving them their meaning, in one process, with a module of
its own. This is `samples/Stellaegis.Registry.Sample`, the first assembly of the whole base of the family: it runs
as is on a PostgreSQL server and its `README` plays the chain from end to end. The registry's part of it:

```csharp
// The registry on PostgreSQL (Stellaegis:Registry:PostgreSQL), its administration routes, and where the effective
// rights it computes go: the projection of Access, in process, through one adapter.
builder.Services.AddStellaegisRegistryPostgreSQL(builder.Configuration);
builder.Services.AddStellaegisRegistryAdministration();
builder.Services.AddStellaegisRightsSink<AccessRightsSink>();

// The bus of the host records a registered account in the registry's directory, by the person themselves, copies there
// a name or an address changed since, and deactivates a blocked one — which withdraws its rights from Access through
// the sink.
builder.Services.AddSingleton<IEventPublisher, SampleEventPublisher>();

var app = builder.Build();
await app.Services.VerifyStellaegisDatabasesAsync();   // the four schemas, under the application's role
...
app.MapGroup("/api/admin").OfApplication(BaseApplication.Code).MapRegistryAdminEndpoints()
    .RequireAuthorizationPerPermission();   // stellaegis:roles.read, stellaegis:memberships.grant: Access answers each
```

The adapter, the two ports having the same shape on purpose. Each grant says whether its operation requires a
second factor, and Access, reading the `amr` of the session, refuses it without one:

```csharp
public sealed class AccessRightsSink(IAccessProjection projection) : IBatchRightsSink, ISuspendingRightsSink
{
    public Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken ct = default)
        => projection.ReplaceMembershipsAsync(subject, compartments, ct);
    public Task ReplaceMembershipsAsync(IReadOnlyCollection<PersonMemberships> snapshots, CancellationToken ct = default)
        => projection.ReplaceMembershipsAsync([.. snapshots.Select(person => new MembershipSnapshot(person.Subject, person.Compartments))], ct);
    public Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken ct = default)
        => projection.ReplaceUserGrantsAsync(subject, compartment, Granted(grants), ct);
    public Task ReplaceUserGrantsAsync(IReadOnlyCollection<PersonGrants> snapshots, CancellationToken ct = default)
        => projection.ReplaceUserGrantsAsync([.. snapshots.Select(person => new UserGrantSnapshot(person.Subject, person.Compartment, Granted(person.Grants)))], ct);
    public Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken ct = default)
        => projection.ReplaceAdminGrantsAsync(subject, Granted(grants), ct);
    public Task SuspendCompartmentAsync(Compartment compartment, CancellationToken ct = default)
        => projection.SuspendCompartmentAsync(compartment, ct);
    public Task ResumeCompartmentAsync(Compartment compartment, CancellationToken ct = default)
        => projection.ResumeCompartmentAsync(compartment, ct);
    public Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken ct = default)
        => projection.IsCompartmentSuspendedAsync(compartment, ct);
    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken ct = default)
        => projection.RemoveCompartmentAsync(compartment, ct);
    public Task RemoveSubjectAsync(string subject, CancellationToken ct = default)
        => projection.RemoveSubjectAsync(AccessSubject.Person(subject), ct);

    private static List<AccessGrant> Granted(IReadOnlyCollection<PermissionGrant> grants)
        => [.. grants.Select(grant => new AccessGrant(grant.Permission, grant.RequiresSecondFactor))];
}
```

A host whose decision point runs in another process implements the same methods on the projection routes of
Access. Without a sink registered, the snapshots go nowhere and a warning says so once.

## Declare, install, grant, project, decide

The registry is one link of a chain, and not the first:

1. **Declare**, in code. Every module declares its operations on its `ModuleDeclaration` — `items.read`,
   `items.add`, and whether one requires a second factor —, and each application declares itself by its manifest,
   `ApplicationManifest`: the modules it mounts, its roles, what it gives the owner of a compartment.
2. **Install**, apart from serving. The installation records each manifest, the base's then those of the
   applications, `IApplications.InstallAsync` — nothing is seeded by hand —, and the first administrator with their
   roles.
3. **Grant**, by the routes: roles created or changed, memberships, assignments, invitations — each bounded by the
   roles of whoever grants, the sensitive ones waiting for a second channel.
4. **Project**: after every change that touches rights, the registry recomputes the snapshot of the subject in the
   space and hands it to `IRightsSink`, in the same operation — deterministically, rather than through an event
   whose delivery would have to be made reliable. The events the registry publishes say that something changed;
   they carry no snapshot.
5. **Decide**: Access, on the actor, the space and the operation of each request.

A sink that implements `ISuspendingRightsSink` too suspends a compartment by the three methods of the projection of
`Stellaegis.Access` 7.1.0 that do. Take it with an installation, which ends with `ProjectAllAsync()`: the compartments suspended
until then are suspended in Access as well.

A sink that implements `IBatchRightsSink` receives several persons at once, 500 at most: a role changed or a compartment
resumed is then read and written by hundreds rather than one by one. Its two methods call those of the projection of
`Stellaegis.Access` 7.1.0 that take several snapshots, and the host declares two more events on its bus, the
`PersonsChangedEvent` of Access, to everyone, and `PersonsRightsChangedEvent`: undeclared, they fail the gesture once its rights are
written. A sink that implements `IRightsSink` alone receives them one by one, as before.

```csharp
// The inventory of the company, an application of this host beside the base.
var inventory = ApplicationManifest.Of("inventory", "Inventory", "1.0.0", [InventoryModule.Declaration]) with
{
    Roles =
    [
        new("shop_manager", RoleScope.Compartment, RoleCategory.Business, "Chef d'atelier",
            [InventoryOperations.Read, InventoryOperations.Add], AssignableRoles.Of("operator")),
        new("operator", RoleScope.Compartment, RoleCategory.Business, "Opérateur", [InventoryOperations.Read]),
        new("platform_manager", RoleScope.Platform, RoleCategory.Administration, "Gestionnaire de l'inventaire", [InventoryOperations.Purge]),
    ],
    Owner = [InventoryOperations.Read, InventoryOperations.Add],
};

// At installation, under the actor of the installation — an enterprise host, its one compartment owned by its
// first administrator:
var installer = Actor.Job("install");
var modules = provider.GetStellaegisModules().Where(module => module.Name != InventoryModule.Name);   // those of the base
await applications.InstallAsync(BaseApplication.Manifest("1.0.0", modules), installer);
await applications.InstallAsync(inventory, installer);
await rights.ProjectAllAsync();   // IRightsProjection: everyone's rights, for an Access that starts empty
await directory.RecordAsync(subject, email, displayName, installer);
await compartments.CreateAsync(Compartment.Parse("acme"), "Acme SA", subject, installer);   // created, its owner seated
await operators.AssignAsync(subject, PlatformRoles.SuperAdmin, installer);
await operators.AssignAsync(subject, "inventory_platform_manager", installer);
```

The compartment created with its owner is the gesture of a host whose owner is known at installation. A host of
several compartments installs its operators only; each compartment is created later without an owner,
`ICompartments.CreateAsync(compartment, displayName, actor)`, and its owner is seated by a designation — an
invitation that designates the owner, or `IOwnership.SeatAsync`.

## The applications

Several applications may share one base — one set of accounts, one sign-in, one Access, one registry — and mount the
same module without sharing its rights: `documents.read` in invoicing is not `documents.read` in payroll. **A right is
an operation in an application**, a `Permission` of Primitives, written `invoicing:documents.read` in the messages and
the names of the policies, and kept as two columns in the tables and two members over HTTP. The base is an application
like the others, `stellaegis`, a code no other takes. A host that serves one application of its own has two: the base
and its own.

An application declares itself by its **manifest**:

| Part | What it says |
| --- | --- |
| `Code` | 3 to 63 lowercase letters and digits, starting with a letter. It never changes: it is in every right |
| `Names`, `Version` | what people call it, by language; three numbers and an optional suffix, `2.0.0-preview.1` |
| `Modules` | the modules it mounts, with their operations, from their declarations |
| `Roles` | the roles it ships with. They hold its own operations, and let their holder assign its own roles, by name |
| `Owner` | the operations it gives the owner of every compartment, whose role is one for all the applications |
| `Clients` | the programs people sign in through, `public` or `native`, whose identifier starts with the code: `invoicing_desktop` |
| `Services` | the services of the base it calls, `access`, `backplane` |

The registry keeps the first five. The clients and the services are for the installation, which declares them to the
issuer with the addresses of its own configuration: the manifest holds no address, no secret and nobody's rights.

**In one process**, the installation takes the manifest as it is, from the code. **From another**, the application writes
it to a file, `manifest.ToJson()`, delivered with it, and the installation of the base reads it, `ApplicationManifest.Parse(json)`.
A member the format does not know, or a fault, refuses it whole and says why: a role that holds an operation of nobody,
an operation declared twice, a client under another's prefix.

```json
{
  "manifest": 1,
  "application": { "code": "invoicing", "name": { "en": "Invoicing", "fr": "Facturation" }, "version": "2.0.0" },
  "modules": [{ "name": "billing", "operations": [
    { "operation": "invoices.read", "kind": "read", "secondFactor": false },
    { "operation": "invoices.issue", "kind": "write", "secondFactor": true } ] }],
  "roles": [{ "name": "clerk", "scope": "compartment", "category": "business", "displayName": "Clerk",
    "operations": ["invoices.read"], "assigns": [] }],
  "owner": ["invoices.read"],
  "clients": [{ "id": "invoicing_desktop", "name": "Invoicing for desktop", "kind": "native" }],
  "services": ["access"]
}
```

**What a version changes is known before it is applied.** `IApplications.CompareAsync(manifest)` answers an
`ApplicationChange` and writes nothing: the operations added, removed and changed, the roles added, changed and
released, how many people see their rights change. It says what is taken, too: `LostPermissions`, what each role loses,
and `Holders`, how many people hold it. `TakesRights` is true when a role someone holds loses an operation, the case an
installation stops on until it is told to go on. `InstallAsync` applies the manifest and answers the same, without
stopping; the same manifest again changes nothing. A version older than the one in place is refused,
`Application.ManifestOlder`, unless asked for.

What the installation of an application reaches is its own, and nothing else:

- **Its operations.** One it no longer declares leaves the catalogue and every role that held it, those made by hand
  included, whose holders are projected again: a permission is never left behind, granting nothing and shown on every
  screen.
- **Its roles**, recorded under its code — `clerk` becomes `invoicing_clerk`, so that another application may have its own
  clerk; the roles of the base keep their name. One edited by hand is put back. One no longer declared is *released*: it
  keeps its operations and its holders, whom an update never strips, and an administrator may delete it once nobody holds
  it. A name taken by a role made by hand refuses the manifest.
- **What it gives the owner**, its part of the role `owner`; the part of each other application stays.

A role made by hand, `IRoles.CreateAsync`, may hold operations of several applications.

`IRightsProjection.ProjectAllAsync()` hands the rights of everyone to the sink once more. It is for an Access that starts
empty, was restored, or was emptied by its own update, and closes an installation: the writes of an installation are not
one transaction, and one interrupted is run again.

### The platform roles of the base

`BaseApplication.Manifest(version, modules)` declares the base over the modules of the base the host mounts, with five
platform roles. Each lists its operations one by one, `PlatformRoles.OperationsOf(role)`: one added to the catalogue
enters none by itself.

| Role | What it is for |
| --- | --- |
| `super_admin` | what the four others do, what cannot be undone — deleting an account, terminating a compartment, rescuing an ownership, writing the clients of the issuer —, and every role to assign |
| `security_manager` | the accounts, the sessions, the operators, the acts to validate, with the roles and the catalogue read; assigns every compartment role, and every platform role, those of the applications included, but the ones that assign them all: `super_admin`, and its equals made by hand |
| `compartment_manager` | the compartments, their owner, their members, their invitations; assigns every compartment role |
| `application_manager` | the roles and what they hold, the catalogue; reads the clients of the issuer |
| `support` | reads |

⚠ **None holds an operation meant for a machine** — `grants.read`, `grants.write`, `decisions.read`, `secrets.*`, `events.*`.
`grants.write` writes rights into Access past the registry, and so past every validation: a role made of "every operation
of the catalogue" gives it to a person. None holds what an application does either: whoever administers an application on
the platform is given a platform role of that application. A host that wants others replaces them, `with { Roles = … }`.

## What the registry holds

Two parallel models, never mixed — the people in the compartments, and the operators of the platform —, the
registry's own invariant since its first version:

| Table of `reg` | Key | What it is |
| --- | --- | --- |
| `compartments` | `compartment` | the compartments and their owner; `active`, `suspended` or `terminated` — never deleted, a name is never reused |
| `users` | `subject` | the projection of the accounts of Identity: the `sub`, the e-mail, the display name; `active` or `deactivated` |
| `applications` | `application` | the applications that share the base, the base included: their code, their names, the version installed |
| `operations` | `(application, operation)` | the catalogue: the application, the identity `target.name`, the module, the kind, whether a second factor is declared or hardened |
| `roles`, `role_operations`, `role_assignable_roles` | `role` | a name, a scope (`compartment` or `platform`), a category (`administration` or `business`), a display name, the application that declares it and whether it still does, its operations — each in the catalogue —, the roles it lets its holder assign |
| `memberships` | `(subject, compartment)` | the compartments each person is a member of |
| `member_roles` | `(subject, compartment, role)` | the compartment roles of each member; gone with the membership |
| `operator_roles` | `(subject, role)` | the platform roles of each operator |
| `ownership_transfers`, `ownership_transfer_kept_roles` | `compartment` | a transfer of ownership waiting for its recipient, and the roles the outgoing owner keeps |
| `invitations`, `invitation_roles` | `invitation_id` | the invitations, to a compartment or, without one, to the platform, their token kept as a SHA-256 hash, the roles they give |
| `pending_acts` | `act_id` | the sensitive acts waiting for their validation, validated, rejected or lapsed |

No surrogate key — nothing joins these tables on anything but their natural keys, the invitation and the act being
the two things that have no other name than the identifier drawn for them —, no row-level security — the module has
no compartment, it acts on them —, foreign keys where they protect: a role still held is not deleted, a role names
operations of the catalogue, a member role names a membership. The grammars are repeated as `CHECK`s, so that a row
written past the module cannot hold what the registry would never produce. The SQL Server schema has the same
tables, names and rules; its identifiers carry a binary collation, so that it compares them exactly whatever the
collation of the database.

A subject is the `sub` of an account of Identity, a GUID written as 32 hex digits. A role name is an identifier,
`super_admin`, `invoicing_clerk`. An operation is unique in its application, whatever module declares it — which is why
the registry names its own operations on the directory of users `directory.read` and `directory.deactivate`, `users.read`
being Identity's, in the base they share.

**An operation names a gesture, never a verb of the wire.** Each says what it does to whom it reaches — `memberships.add`
and `memberships.grant`, `roles.create` and `roles.define`, `compartments.suspend` and `compartments.terminate` —, so that
what a role grants reads as what its holder may do: one `write` for creating a compartment and terminating it would
hide the second behind the first.

### The effective rights

A person holds, in a compartment, the union of the operations of their compartment roles there — if they are a
member, the compartment is active and they are; on the platform, the union of the operations of their platform
roles — if they are active. A deactivated user and a suspended compartment keep their rows and lose their rights at
the sink; reactivating and resuming give them back. A sink that implements `ISuspendingRightsSink` keeps the rights of a
compartment suspended and closes it: suspending and resuming cost the same whatever the number of members, and the rights of
its clients, which the registry does not hold, stay. Another removes the compartment, and its members are projected again when
it resumes — not its clients. Terminating a compartment removes its memberships
from the registry as well, and its name stays taken. A role changed recomputes every holder.

### The second factor goes with the operation

Whether an operation requires a second factor is the operation's, never the role's: `items.purge` is sensitive
whichever role grants it, `items.read` is not because a powerful role also grants it. The module declares it on its
`Operation` (`requiresSecondFactor: true`), the catalogue records it, and the installation may harden an operation
the module left open — `ICatalog.RequireSecondFactorAsync`, under a job — and never weaken one: whoever holds it is
projected again at once. Each grant the sink receives carries the requirement, `PermissionGrant(Permission, RequiresSecondFactor)`; in the shared space every
operation requires one.

### Who assigns what

A role says which roles its holder may assign: `AssignableRoles` — the compartment roles of a category (`none`,
`business` or `all`), every platform role, every one but those that assign them all (`LesserPlatform`), or none, and
roles by name. A person assigns, and removes, only the roles
the lists of the roles they hold cover — in the compartment for a compartment role, on the platform for a platform
role —, never to themselves, and never changes the definition of a role they hold. The installation, a job, is
bounded by none of this.

### Who reaches whom

A gesture can reach a person without touching a role: blocking their account, removing their second factor,
deactivating them in the directory. Bounding the roles alone would leave the person who holds them open — who may
manage the colleagues would block the administrator, or take their account. So the same lists bound the person: an
actor reaches a person only if they could have assigned them every role they hold — their platform roles on the
platform, their compartment roles in each compartment —, never themselves, never the owner of a compartment, the
platform included. A person who holds no role is reached: there is nothing to protect.

`IUserDirectory.ReachesAsync(subject, actor)` answers it. `AddStellaegisRegistryAdministration()` registers it as the
resource-based authorization of a `Subject` of `Stellaegis.Primitives`: the deactivation of the directory asks it, and
so do the routes of `Stellaegis.Identity` that act on an account, in the same host. A refusal fails the requirement:
another handler of the host that would let every person through does not outweigh it.

### The owner

A compartment has at most one owner, its legal holder, carried by the compartment. The owner is its first member
and holds the role the registry reserves, `owner`: an administration role whose list covers every compartment role,
whose operations the applications declare, each its own. Nobody else touches the owner's membership or roles there, the operators
included; the owner gives the ownership by a transfer — proposed, accepted by its recipient within seven days,
everything checked again at the acceptance, applied at once, the outgoing owner keeping the roles they chose. A
compartment whose owner is unreachable is rescued by the platform, `ownership.rescue`, an act that waits for a
validation.

### The invitations

An invitation gives a membership and roles to an address that has no account yet, or that is not a member: issued
under the lists of its author — never `owner`, never to the author's own address, never to a member —, its token
drawn at random and kept as a hash, sent by the host's `IInvitationSender` or handed over when the host declares it.
A newer invitation to the same address and compartment revokes those waiting. Accepted all or nothing, everything
checked again, by an account whose address is the one invited and verified; the rights are granted by the author.
An operator whose roles cover every compartment role may invite the owner of a compartment that has none. The
acceptance is no route of the administration: the pages of the accounts call `IInvitations` in process
(`Stellaegis.Identity` 6.1.0). The invitations never accepted are purged after their retention,
`IInvitations.PurgeAsync(RegistryJobs.Purge)`, from the host's scheduler.

**An operator is invited the same way, but for one thing: the invitation is validated before its link exists.**
`IInvitations.InviteOperatorAsync(email, roles, delivery, actor)` proposes platform roles for an address, an act of the
kind `operator_invitation`. Nothing leaves until it is validated; whoever validates it reads the address and the roles. Then
it is sent, or its author collects the link to hand over, once, `CollectOperatorLinkAsync`. The person who accepts holds the
roles at once, everything checked again; an address that is already an operator's is refused. The installation, which waits
for nobody, invites the first operator directly. The act holds an address: the purge deletes it as it does an invitation.

⚠ An act takes effect in the process that validates it: a `validate` verb reads the same options of the invitations as
the application, and registers the same `IInvitationSender`.

### The acts that wait for a validation

Some acts grant too much for one stolen session: assigning a platform role — whoever holds the platform holds every
compartment —, inviting an operator, creating a role or changing what it grants (not its display name), rescuing a
compartment. Proposed
by a person, they wait seven days in `reg.pending_acts` with no effect anywhere, and the route answers 202 with the
act. Two channels validate one:

- **the screen**: another person holding `validations.decide`, whose lists cover the platform role and who does not
  hold the role redefined. The author validates it only when nobody else could, as described below;
- **the console**: the `validate` verb of the host, the same executable in a process apart, under the
  administration connection of the database, the actor the system account that runs it,
  `IValidations.ValidateAsync(actId, actor, ValidationChannel.Console)`. Whoever stole a web access asks, and the act
  waits; the console validates any act.

**An administrator alone validates their own acts on screen, after signing in again.** The first administrator of an
installation has nobody to validate the invitation of the second. The registry accepts their validation under three
conditions:

- nobody else could validate this act. The registry looks for another active person who holds `validations.decide` and whose
  roles cover the act. A security manager cannot validate a `super_admin`: the only `super_admin` of a platform may therefore
  validate the second one, even with a security manager beside them;
- they signed in again after proposing the act, less than five minutes ago. The route reads `auth_time` in the token. A stolen
  session is not enough, since it cannot sign in again;
- that sign-in proved a second factor, `mfa` in the `amr` of the token.

Until they sign in again, the route answers 403 with the code `Act.SignInRequired`. An application sends the person to the
issuer with `prompt=login`, then validates. `GET validations` says for each act, in `mayValidateAlone`, whether its caller is in
this situation. In process, `MayValidateAloneAsync(act, actor)` answers the same, and `ValidateAsync` takes a `SessionProof`. The
act keeps the trace: `proposed_by` and `validated_by` name the same person.

As soon as another person can validate the act, its author no longer can, and the route answers `Act.Own`. This person counts
from the moment they hold the role, even if their account is not activated yet: the console remains for that interval.

⚠ The rule protects against a stolen session. It does not protect against an administrator who holds every platform role, or
against someone who has both their password and a valid code: removing a role takes effect at once, so they can remove the
other administrators, then validate alone. Each of these acts is recorded under their name.

The act is checked again when validated, and applied as if its author had done it then. Removing a platform role is
immediate. The installation's acts wait for nothing.

**A reset link handed over for an active account is such an act**, `hand_delivery`: in hand, the link gives its
holder the account. `IValidations.ProposeHandDeliveryAsync(subject, actor)` proposes it — the actor must reach the
person —; on screen, the validator must reach the person too, and is never the author, even alone: the link would let them
sign in as somebody else; validated, it changes nothing here, and
`TryConsumeHandDeliveryAsync(actId, subject, actor)` spends it once, for its person and its author, before it lapses.
`Stellaegis.Identity` asks it through its port `IHandDeliveryApprovals`, which `Stellaegis.Registry.Identity`
implements.

## Installing, then verifying

`Stellaegis.Registry.PostgreSQL` and `Stellaegis.Registry.SqlServer` declare their database,
`RegistryDatabase.Value`: the schema `reg` and its scripts, embedded in the package. An installer installs it under
an administration role, which owns the schema and grants the application's role its rights; a host verifies it at
startup under the application's role, and refuses to start on a schema missing or a script changed:

```csharp
// The installation, apart from the application.
await DatabaseLifecycle.InstallAsync([RegistryDatabase.Value], frame, openAsAdministrator, applicationRole, Actor.Job("install"));

// The host.
builder.Services.AddStellaegisRegistryPostgreSQL(builder.Configuration);   // Stellaegis:Registry:PostgreSQL:ConnectionString
// or AddStellaegisRegistrySqlServer(builder.Configuration);               // Stellaegis:Registry:SqlServer:ConnectionString
builder.Services.AddStellaegisDatabaseVerification();                        // a generic host; a web host calls
await app.Services.VerifyStellaegisDatabasesAsync();                         // this one before serving
```

## The routes

`MapRegistryAdminEndpoints()` maps the administration routes under `registry`, each labelled with its operation;
the host says that they belong to the base, `OfApplication(BaseApplication.Code)`, and who may call them —
`RequireAuthorizationPerPermission()`, answered by Access in the shared space.
The module has no compartments: its routes read no request context, and an operator of the platform who is also a
member of a compartment is, in that compartment, in the situation of any member.

| Routes | Operation |
| --- | --- |
| `GET compartments`, `GET compartments/{compartment}`, `GET compartments/{compartment}/owner/transfer` | `compartments.read` |
| `POST compartments` (201) | `compartments.create` |
| `PUT compartments/{compartment}` (the display name) | `compartments.rename` |
| `POST compartments/{compartment}/suspend`, `…/resume` | `compartments.suspend` |
| `POST compartments/{compartment}/terminate` | `compartments.terminate` |
| `PUT compartments/{compartment}/owner/{subject}` (seats the owner of a compartment that has none) | `ownership.designate` |
| `PUT compartments/{compartment}/owner/transfer`, `POST …/owner/transfer/accept`, `DELETE …/owner/transfer` | `ownership.transfer` |
| `PUT compartments/{compartment}/owner/rescue/{subject}` (202) | `ownership.rescue` |
| `GET users`, `GET users/{subject}` — no creation: a user is the projection of an account of Identity | `directory.read` |
| `POST users/{subject}/deactivate`, `…/reactivate` | `directory.deactivate` |
| `GET applications` — no installation: a manifest is installed by the installation of the base | `catalog.read` |
| `GET catalog`, `GET catalog/{module}` | `catalog.read` |
| `GET roles?scope=`, `GET roles/{role}` | `roles.read` |
| `POST roles` (202, the act waiting) | `roles.create` |
| `PUT roles/{role}` (200 for the display name alone, 202 otherwise) | `roles.define` |
| `DELETE roles/{role}` — a declared role is changed, never deleted | `roles.delete` |
| `GET memberships/compartments/{compartment}`, `GET memberships/users/{subject}` | `memberships.read` |
| `PUT memberships/{compartment}/{subject}` | `memberships.add` |
| `DELETE memberships/{compartment}/{subject}` | `memberships.remove` |
| `PUT memberships/{compartment}/{subject}/roles/{role}` | `memberships.grant` |
| `DELETE memberships/{compartment}/{subject}/roles/{role}` | `memberships.revoke` |
| `GET search/compartments`, `POST search/compartments/lookup` (the compartments with those names) | `compartments.read` |
| `GET search/users` | `directory.read` |
| `GET search/members/{compartment}` — with the name and the e-mail of each | `memberships.read` |
| `GET operators`, `GET operators/{subject}`, `GET validations` | `operators.read` |
| `PUT operators/{subject}/roles/{role}` (202) | `operators.grant` |
| `DELETE operators/{subject}/roles/{role}` | `operators.revoke` |
| `POST validations/{id}/validate`, `POST validations/{id}/reject` | `validations.decide` |

`GET compartments`, `GET users` and `GET memberships/compartments/{compartment}` answer everything at once. A screen reads
`search/…` instead, which takes `search`, `continuationToken` and `take` (50 by default, 500 at most) and answers a page,
the count of all the rows, and the token of the next page. The text finds what has, for each of its words, a word that
begins with it, whatever the case and the accents: `dupont hel` finds Hélène Dupont, by her name or by her address. In
process, `IRegistrySearch`.

The operations of a role travel with their application, `[{ "application": "invoicing", "operation": "invoices.read" }]`, in
the answers and in the bodies of `POST roles` and `PUT roles/{role}`. `GET validations` answers what each act would do: the
definition of the role, the address and the roles of the operator invited. It also says whether the caller, its author, may
validate it alone, `mayValidateAlone`.

`MapRegistryInvitationEndpoints()` maps the invitations apart, and refuses a host that could deliver none — no
`IInvitationSender`, no `HandDelivery` declared — at startup:

| Routes | Operation |
| --- | --- |
| `POST compartments/{compartment}/invitations` (201; the token in the answer when handed over) | `invitations.send` |
| `GET compartments/{compartment}/invitations` | `memberships.read` |
| `DELETE invitations/{id}` — its author, the owner of its compartment, or anyone who could issue it | `invitations.cancel` |
| `POST operators/invitations` (202, the act waiting) | `operators.grant` |
| `POST operators/invitations/{act}/link` (the token, this once, for the author of the act validated) | `operators.grant` |
| `GET operators/invitations` | `operators.read` |
| `DELETE operators/invitations/{id}` — its author, or anyone who could issue it | `operators.revoke` |

A refusal of a service is answered as problem details with its code:

| Status | Codes |
| --- | --- |
| 400 | `Role.ScopeMismatch`, `Role.NameInvalid`, `Role.AssignsPlatform`, `Role.NotHeld`, `Transfer.ToSelf`, `Invitation.EmailInvalid`, `Invitation.WithoutRole`, `Catalog.UnknownOperation`; a malformed name, `Registry.Invalid` |
| 403 | `Role.HeldByAuthor`, `Role.NotAssignable`, `Role.OwnRoles`, `Role.Reserved`, `Owner.Untouchable`, `Owner.NotOwner`, `Transfer.NotRecipient`, `Invitation.HandDeliveryClosed`, `Act.Own`, `Act.SignInRequired`, `Act.NotValidator`, `Catalog.InstallationOnly` |
| 404 | `Compartment.NotFound`, `User.NotFound`, `Role.NotFound`, `Transfer.NotFound`, `Invitation.NotFound`, `Invitation.Invalid`, `Act.NotFound` |
| 409 | `Compartment.Exists`, `Role.Exists`, `Role.NotDeclared`, `Owner.Seated`, `Invitation.AlreadyMember`, `Invitation.AlreadyOperator`, `Act.Pending` |
| 412 | `Compartment.Terminated`, `Compartment.NotActive`, `User.Deactivated`, `Role.Declared`, `Role.InUse`, `Role.NamedAssignable`, `Membership.NotMember`, `Transfer.Expired`, `Transfer.Stale`, `Invitation.NoSender`, `Invitation.NotPending`, `Invitation.Stale`, `Act.NotValidated`, `Act.Closed`, `Act.Expired` |

The states, the scopes and the kinds travel as words, `active`, `suspended`, `terminated`, `deactivated`,
`compartment`, `platform`, `administration`, `business`, `platform_role`, `role_definition`,
`ownership_rescue`, `hand_delivery`, `operator_invitation`. `Application.ManifestInvalid` and `Application.ManifestOlder` are
the installation's, which no route runs.

## The users, from Identity

The registry records who exists, to give a membership or a role to; it authenticates nothing. The host wires its
bus to the directory: a registered account is recorded, by the person themselves; a blocked one is deactivated,
which withdraws its rights everywhere; an unblocked one is reactivated. A module subscribes to nothing — the host
calls the explicit operations from its subscriptions:

```csharp
case UserRegisteredEvent registered:
    var subject = registered.UserUniqueId.ToString("N");
    await directory.RecordAsync(subject, registered.Email, registered.DisplayName, Actor.Parse(subject), ct);
    break;
case UserBlockedEvent blocked:
    await directory.DeactivateAsync(blocked.UserUniqueId.ToString("N"), Actor.Job("identity"), ct);
    break;
```

### The ports of the accounts

`Stellaegis.Identity` declares what it asks of a rights system, and `Stellaegis.Registry.Identity` answers it, by one
call after both are registered:

```csharp
builder.Services.AddStellaegisRegistryAdministration();   // the rule on a person: Identity's gestures on an account ask it
builder.Services.AddStellaegisRegistryIdentity();         // IHandDeliveryApprovals and IInvitationAcceptance
```

- `IHandDeliveryApprovals`: a reset link handed over for an active account is the act `hand_delivery`, which a second
  person validates — on screen, one who reaches the person too —, and its author spends once.
- `IInvitationAcceptance`: the page `/invitation` of the accounts previews and accepts the registry's invitations;
  the account that accepts is recorded in the directory first, by its person.

## Every write names its actor

Every write of the registry carries who made it and when: `created_by` and `modified_by` on the compartments, the
users and the roles, `granted_by` on the memberships, the member roles and the operator roles, `proposed_by`,
`validated_by` and `rejected_by` on the acts, `issued_by` and `revoked_by` on the invitations — never defaulted, an
actor forgotten being an error rather than "system". The services take the `Actor` on every write, the rows keep
it, the summaries of the routes answer it, the events carry it (`By`). The routes pass the principal the host
authenticated, its actor read by `Actor.TryParseClaim` — a token naming a job fails the request, since the registry
lifts its bounds for a job and only the code names one —; the installation names itself, `job:install`; a user recorded from their registration is recorded
by themselves; a right applied after a validation or an acceptance is granted by whoever proposed or invited.

## Events

`ApplicationInstalledEvent`, `CompartmentChangedEvent`, `OwnershipChangedEvent`, `UserChangedEvent`, `RoleChangedEvent`,
`MembershipChangedEvent`, `InvitationAcceptedEvent`, `ActProposedEvent`, `PendingActClosedEvent` — each with who
made the change —, and `RightsChangedEvent` after the effective rights of a subject in a space were recomputed and
handed to the sink. It carries no snapshot: the rights went through the port, deterministically; the event only
says that they changed, for a cache of decisions apart to invalidate. A host whose sink takes several persons at once,
`IBatchRightsSink`, receives `PersonsRightsChangedEvent` instead when a gesture touches the holders of a role or the members of a
compartment, up to 200 persons each, and declares it on its bus. Published through the `IEventPublisher` the
host registers, or nowhere.

## Options

| Section | Options |
| --- | --- |
| `Stellaegis:Registry:PostgreSQL` or `Stellaegis:Registry:SqlServer` | `ConnectionString`, under the application's role |
| `Stellaegis:Registry:Invitations` | `Lifetime` (7 days), `HandDelivery` (`false`: an invitation is sent, never handed over), `Retention` (30 days, never less) |

Validated when the host starts.

## Tests

`tests/Stellaegis.Registry.Tests`: the manifests, written, read and refused; two applications that mount the same module,
each reaching its own; the declared roles re-applied without touching a role made by hand; who assigns what, the owner and the transfer, the
invitations, those of the operators, the acts that wait and their two channels; every change that touches rights read at a recording
sink, in memory and replayed on each engine under the application's role; the lists read by page and their search, on the three
adapters; the stores against PostgreSQL and SQL
Server, the `CHECK`s and the keys of each schema, a role written whole or not at all, the actor kept on the rows,
the installation and the verification; the routes on the test server under their operations.

The database tests take the servers named by `STELLAEGIS_TEST_POSTGRESQL` and `STELLAEGIS_TEST_SQLSERVER`, and are
skipped without them. On SQL Server they create their database and drop it, and run as a user without login, by
`EXECUTE AS USER`, so that an instance accepting integrated security only runs them. On GitHub, every commit on
`main`, every pull request and every publication runs them against two containers, and fails on any test skipped.
`STELLAEGIS_TEST_PART` ends the name of the SQL Server database: the
classes of that engine may then run in several processes at once, each with a database of its own.

## Security

Report a vulnerability in private, as [the security policy](https://github.com/Stellaegis/Stellaegis.Registry/security/policy) says,
and not in a public issue.

## License

MIT — see [LICENSE](LICENSE). Third-party notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
