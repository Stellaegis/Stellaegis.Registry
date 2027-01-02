# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [8.3.1] — 2027-01-02

The accounts it meets are those of Identity 10.

### Changed

- **`Stellaegis.Registry.Identity` on `Stellaegis.Identity` 10.0.0**, which every host takes: what a stolen password could go past
  is closed there.
- **The example on Identity 10.0.0 and on `Stellaegis.Issuer` 5.8.1**, whose resource servers refuse an identity token.

### Updating from 8.3.0

Nothing changes in the code of a host, nor in the schema. A host takes `Stellaegis.Identity` 10.0.0 and `Stellaegis.Issuer`
5.8.1 at the same time.

## [8.3.0] — 2027-01-01

An administrator alone brings in the second one from the screens, without the console.

### Added

- **An author validates their own act on screen when nobody else could**, within five minutes of signing in again with a second
  factor, after proposing it. Decided act by act, on who holds `validations.decide` and covers the act. The act then names the
  same person in `proposed_by` and `validated_by`. A reset link handed over is excepted: it always waits for another person, or
  for the console.
- **`SessionProof`**, what the session of a person proves, and `IValidations.ValidateAsync(actId, actor, channel, session)`. The
  route reads it from `auth_time` and `amr`.
- **`Act.SignInRequired`**, 403: nobody else could validate the act, and its author has not signed in again for it.
- **`mayValidateAlone`** on each act of `GET validations`, and `IValidations.MayValidateAloneAsync(act, actor)` in process.

### Changed

- ⚠ Until now, validating the act of the only administrator took access to the server. The password of that administrator and a
  valid code are now enough. An administrator who holds every platform role can also remove the others, which takes effect at
  once, then validate alone.

### Fixed

- **The author of an act is recognized whatever the format of their subject**, with or without hyphens. Only the exact text was
  compared: an author whose token changed format could validate their own act.

### Updating from 8.2.0

Nothing changes in the code of a host, nor in the schema. The issuer puts `auth_time` and `amr` in the access token:
`Stellaegis.Issuer` does so since 5.4.0. Without them, the author is refused as before, and the console remains.

## [8.2.0] — 2026-12-31

The compartments, the users and the members of a compartment are read a page at a time, and searched.

### Added

- **`IRegistrySearch`**: a page of the compartments, of the users, or of the members of a compartment, each member with who
  they are and their roles. All of them, or those whose words begin with the words of a text, whatever the case and the
  accents, by the rules of the accounts of `Stellaegis.Identity`. The next page starts after the last row of this one.
  Over HTTP, `GET search/compartments`, `GET search/users` and `GET search/members/{compartment}`, each with `search`,
  `continuationToken` and `take`.
- **The compartments by their names**, for a screen that shows what people call them: `LookupCompartmentsAsync`,
  `POST search/compartments/lookup`.
- **`IRegistrySearchStore`**, the port of these readings, which the three adapters implement. A host with stores of its own
  implements it to search; the rest runs without.
- **`ISuspendingRightsSink`, a sink that suspends a compartment without removing its rights**, on `Stellaegis.Access` 7.1.0.
  Suspending and resuming take a tenth of a second for 10,000 members, where every right was removed, then computed and written
  again. ⚠ With a sink that does not implement it, a compartment that resumes still loses the rights of its clients: the
  registry projects those of persons only.
- **`IBatchRightsSink`, a sink that takes several persons at once**, 500 at most, for the holders of a role changed. A host
  that implements it, on `Stellaegis.Access` 7.1.0, declares two events on its bus: `PersonsChangedEvent` of Access, and
  `PersonsRightsChangedEvent`, which it receives in place of a `RightsChangedEvent` a person. A sink that does not is
  called one person at a time, and publishes as before.

### Changed

- **The schema**: `user_search_terms` and `compartment_search_terms`, the words each is found by, kept up to date with the
  row; an index of the users by e-mail on PostgreSQL, an index of the compartments by owner. Script `0005_reg.sql`, on both
  engines, which writes the words of what is there: about twenty seconds for a hundred thousand users.
- **A gesture on a person no longer reads every compartment** to know whether they own one: `ICompartmentStore.FindOwnedAsync`,
  answered from an index. A store of the host's own that does not implement it reads them all, as before.
- **`ProjectAllAsync()` suspends at the sink the compartments suspended**, and lifts the suspension of the active ones, when the
  sink takes it: the compartments an earlier version removed are found again without anything to do.
- **The holders of a role and the members of a compartment are read by hundreds** before their rights are computed, rather
  than one by one: `IUserStore.ListAsync(subjects)`, `ICompartmentStore.ListAsync(compartments)`,
  `IMembershipStore.ListByUsersAsync(subjects)`, which a store of the host's own may leave out.
- ⚠ `GET search/members/{compartment}` answers the name and the e-mail of the members under `memberships.read` alone, as the
  invitations of the compartment did already: a role that holds it without `directory.read` — `application_manager` — reads
  who the members are.

### Fixed

- **A name or an address changed in Identity reaches the registry**, in the example host: no host copied them, and a person
  was shown, and is now searched, by what they were when they registered. The bus reads the account again on
  `UserProfileChangedEvent` and on `UserSecurityStampRenewedEvent`, and records it when it differs.

### Updating from 8.1.0

1. Run the installation again, the hosts stopped: a host still on 8.1.0 writes no word for what it records meanwhile.
2. Copy the names and the addresses from Identity, as the bus of the example does. What changed before is copied at the next
   change of the account.
3. To suspend a compartment without removing its rights, and to project several persons at once, take `Stellaegis.Access` 7.1.0
   and implement `ISuspendingRightsSink` and `IBatchRightsSink`, as the sink of the example does. Nothing else changes in the code
   of a host.

## [8.1.0] — 2026-12-31

The security manager reaches the operators of the applications, and an installation can say what a manifest takes from
people before it applies it.

### Added

- **`AssignableRoles.LesserPlatform`**: every platform role but those that assign them all, whoever declares them and those
  to come included. Over HTTP, `lesserPlatform` in the `assignable` of a role, false when absent. ⚠ A client that reads
  a role and writes it back sends it too: left out, the role no longer assigns them.
- **`ApplicationChange` says what a manifest takes**: `LostPermissions`, what each role loses, `Holders`, how many people hold
  each role changed or released, and `TakesRights`, whether a role someone holds loses an operation. An installation may
  compare first, and stop there.

### Changed

- **The schema**: `assigns_lesser_platform`, a column of `roles`. Script `0004_reg.sql`, on both engines.

### Fixed

- **The security manager reaches the operators of the applications.** `security_manager` named the four platform roles of the
  base it assigns, and a gesture on a person takes being able to assign each of their roles: whoever held a platform role of
  an application, or one made by hand, could be blocked by a super administrator only. It assigns every platform role now
  but those that assign them all, `super_admin` and its equals. The assignment of a platform role still waits for a second
  person.

### Updating from 8.0.0

Run the installation again, the hosts stopped: the script, then the manifest of the base, which gives `security_manager` its
new list, at the same version too. Nothing changes in the code of a host.

## [8.0.0] — 2026-12-30

Several applications share one base, and a right is an operation in one of them. Each application declares itself by a
manifest the installation records; the base is one, with five platform roles ready. An operator is invited like anyone,
once a second person has decided. Runs on `Stellaegis.Primitives` 6.2.0; hands its rights to `Stellaegis.Access` 7.0.0.

### Added

- **The applications.** `ApplicationManifest`: a code, a name, a version, the modules, the roles, what the owner of a
  compartment is given, the clients, the services. Taken from the code in one process, or from the file an application
  apart delivers, `ToJson()` and `Parse(json)`. `IApplications.CompareAsync` says what a version changes and how many
  people it reaches; `InstallAsync` applies it. An older version is refused unless asked for.
- **Five platform roles of the base**, `BaseApplication.Manifest(version, modules)`: `super_admin`, `security_manager`,
  `compartment_manager`, `application_manager`, `support`, each listing its operations.
- **The invitation of an operator**: `IInvitations.InviteOperatorAsync`, an act `operator_invitation` a second person
  validates before the link exists; `CollectOperatorLinkAsync` for a link handed over; `ListOperatorsAsync`. Routes under
  `registry/operators/invitations`.
- **`IRightsProjection.ProjectAllAsync()`**: the rights of everyone, handed to the sink once more, for an Access that starts
  empty, was restored, or was emptied by its own update.
- **`GET registry/applications`**, and what an act would do in `GET registry/validations`: the definition of the role, the
  address and the roles of the operator invited.

### Changed

- **A role holds permissions**, `Permission` of Primitives, `invoicing:invoices.read`: `Role.Permissions`,
  `RoleDefinition.Permissions`, `PermissionGrant` in place of `OperationGrant`. `CatalogEntry`, `Role` and the summaries of the
  routes carry the application.
- **Over HTTP**, the operations of a role are objects, `[{ "application": …, "operation": … }]`, in the answers and in the
  bodies of `POST roles` and `PUT roles/{role}`. The catalogue answers `application`.
- **A declared role no longer declared is released**, `declared` false: it keeps its operations and its holders, and may be
  deleted. It stayed declared for ever, and could not be.
- **Hardening an operation projects its holders again at once**: the second factor was asked of them at the next change of
  their rights only.
- **The schema**: the table `applications`; `application`, a column of `operations`, `role_operations` and `roles`; an invitation
  without a compartment, and who validated it; the acts `operator_invitation`. Script `0003_reg.sql`, on both engines.
- `Invitation.Compartment`, `InvitationMessage.Compartment`, `InvitationMessage.CompartmentName` and
  `InvitationAcceptedEvent.Compartment` may be null: the invitation of an operator has none. An `IInvitationSender` writes
  another message then.
- **The example host revokes on `UserSecurityStampRenewed`** of `Stellaegis.Identity` 9.2.0, rather than on
  `UserPasswordChanged`: published at every renewal of the stamp, it covers the password, the address and the second
  factor, and cuts the access tokens already issued at once.
- **`Stellaegis.Primitives` 6.2.0 and `Stellaegis.Identity` 9.2.0**, which this version depends on. With them, the
  example host refuses a refresh once the security stamp of the account changed — a password, an address, a second
  factor —, without waiting for an event: replayed on the example, the subscription to the password cut, the former
  refresh token is refused and the former access token lives to its expiration; a refresh token issued before is
  refused once, and the application goes back through the authorization without a page.
- **The example host on `Stellaegis.Issuer` 5.6.0**, on OpenIddict 7.10.1, whose security fixes it takes, and with
  it `Microsoft.Bcl.Cryptography` 10.0.16 in place of the vulnerable 10.0.2 (GHSA-jhxf-6qff-p2jg). **Npgsql 10.0.4**,
  which that version asks for: this version depends on it, and on **Microsoft.Extensions 10.0.16**.

### Removed

- `ICatalog.RecordAsync` and `IRoles.DeclareAsync`: `IApplications.InstallAsync` does both, for one application.
  `RoleDeclaration.Definition`.

### Fixed

- **The options of the invitations are read from the configuration.** `Stellaegis:Registry:Invitations`, documented since
  they exist, was bound by neither adapter: `HandDelivery`, `Lifetime` and `Retention` kept their defaults unless set in code.
  They are validated at startup too.
- **The example host revokes a person's tokens when their password changes**, as it does when their account is
  blocked. It subscribed to `UserBlocked` alone: a refresh token obtained with a stolen password kept issuing tokens
  after the reset. A host composed like the example adds the same subscription to its bus; the CHANGELOG of
  `Stellaegis.Issuer`, 5.4.3, gives it.

### Updating from 7.1.2

1. **Take `Stellaegis.Access` 7.0.0 with it**, and name your application, a lowercase code of 3 to 63 letters and digits.
2. **Mark the routes**: `.OfApplication(BaseApplication.Code)` on the groups of the base, those of this package included,
   `.OfApplication("invoicing")` on yours; `.RequireAuthorizationPerPermission()` in place of
   `.RequireAuthorizationPerOperation(operation => operation.ToString())`. In the rights sink, `PermissionGrant` and its `Permission`.
3. **Replace `RecordAsync` and `DeclareAsync` by two manifests**: `BaseApplication.Manifest(version, modules)` with the modules
   of the base only, then yours with your modules and your roles. A role of an application assigns its own roles, by name:
   a selector — every business role — belongs to the roles of the base and to those made by hand.
   ⚠ A `super_admin` of 7.x declared over "every operation of the catalogue" held `grants.write`, which writes rights into
   Access past the registry. The one of the manifest does not. It holds no operation of your application either: give
   whoever needs them a platform role of your application.
4. **Install, the hosts stopped**: the schemas, the manifest of the base, yours, then `ProjectAllAsync()` — Access 7.0.0
   starts without a right. The script gives what is there to `stellaegis`, and nobody loses anything by it; the manifest of
   the base then takes away what is not the base's:
   - your operations leave it, and the roles that held them, those made by hand included: give those their operations
     again, under your application;
   - the roles your application declared are released, emptied of your operations. Your manifest records them as
     `invoicing_clerk`: assign them to the holders of `clerk`, then delete it.
5. **Update what reads the routes**: the operations of a role are objects.

## [7.1.2] — 2026-11-16

On `Stellaegis.Primitives` 6.0.0, whose `Stellaegis.Primitives.Data` no longer references Dapper: an application
that takes the adapters of this package no longer receives Dapper through them. What the packages do is unchanged.

### Changed

- **`Stellaegis.Primitives` 6.0.0, Microsoft.Extensions 10.0.15 and `Microsoft.Data.SqlClient` 7.1.2.** Nothing
  changes in this package's code. The adapters stopped using Dapper in 7.1.1; until this version it still came with
  `Stellaegis.Primitives.Data` 5.x, which both adapters reference.
- **`Stellaegis.Registry.Identity` on `Stellaegis.Identity` 9.0.3**, the version of the accounts that stands on
  Primitives 6.0.0. The example runs on it, on `Stellaegis.Issuer` 5.4.2 and on `Stellaegis.Access` 6.1.2.

### Updating from 7.1.1

Take the version: a host has nothing to change in what it asks of this package. The version brings Primitives 6.0.0
to the host, and two things follow from that, both described in the CHANGELOG of Primitives, § *Updating from 5.6.0*:

1. **The other packages of the family the host references take a version that runs without what
   `Stellaegis.Primitives.Data` 6.0.0 removed.** That section lists the least version of each. An older PostgreSQL
   or SQL Server adapter restores on Primitives 6 and fails at its first query.
2. **Code of the host that used Dapper without referencing it now references it itself**: Dapper came through
   these packages, and no longer does.

## [7.1.1] — 2026-11-11

The stores talk to their engine through its provider, and the adapters no longer reference Dapper. What the packages
do is unchanged.

### Changed

- **`Stellaegis.Registry.PostgreSQL` and `Stellaegis.Registry.SqlServer` no longer reference Dapper.** Their
  repositories run `NpgsqlCommand` and `SqlCommand`, each parameter under its declared type, each row read by the
  names of its columns. Dapper still comes with `Stellaegis.Primitives.Data` 5.x, which both adapters reference.
- **On SQL Server, a list of operations is one parameter, read by `string_split`**, where Dapper wrote one parameter
  per operation: the statement keeps one plan whatever the length of the list. `string_split` asks for a database at
  compatibility level 130 or above.
- **`Stellaegis.Registry.Identity` on `Stellaegis.Identity` 9.0.2.** The example runs on it and on
  `Stellaegis.Access` 6.1.1.

### Updating from 7.1.0

Take the version: a host has nothing to change.

## [7.1.0] — 2026-11-09

On `Stellaegis.Primitives` 5.6.0, and a token naming a job is never the installation.

### Fixed

- **A token naming a job is never the installation.** The routes read the actor of a request from its claims with
  `Actor.TryParse`, which takes `job:…`: a token whose `sub` was `job:install`, let through by the host's policy, was
  the installation — a platform role assigned at once, without the act a second person validates, and no bound on
  the roles assigned. The actor is read with `Actor.TryParseClaim`: a token naming a job, or the anonymous actor of
  the frame, fails the request; the rule on a person refuses it.

### Changed

- **`Stellaegis.Primitives` 5.6.0**, and `Stellaegis.Registry.Identity` on `Stellaegis.Identity` 9.0.1. The example
  host takes Issuer 5.4.1 and Access 6.1.0.

### Updating from 7.0.0

Take the version. A host meets what the startup of Primitives 5.6.0 now refuses, listed with its way out in the
CHANGELOG of Primitives, § *Updating from 5.5.0*. A host whose services act as a job call the services in code, as the
installation does: a token never carries a job.

## [7.0.0] — 2026-11-09

The gestures on a person, reviewed after a host had to open the administration of the accounts wide to let a manager
invite a colleague. An operation names a gesture, never a write; a gesture on a person is decided on that person — by
the rule A13 to A15 already applied to the roles, extended to whom holds them —; a reset link handed over for an
active account waits for a second person; and the registry answers the ports of `Stellaegis.Identity` 9 through a
package of composition, so that a manager invites without holding anything over the accounts.

### Updating from 6.0.0

1. **Install again.** The script `0002_reg.sql` adds `reg.pending_acts.consumed_at` and the constraints of the kinds
   of acts, on both engines: the installation applies it, nothing is reinstalled. The verification at startup refuses
   the application until it has. The same run records the catalogue, which retires the former `*.write` operations
   of the modules it records, from the catalogue and from the roles that held them.
2. **Give the roles the gestures.** A declared role names the new operations in its `RoleDeclaration`, and the
   installation applies it again; a role created at runtime that held a `*.write` grants nothing by it any more, and
   is defined again — `roles.define`, an act that waits for its validation. A policy, a test or a client that names
   an operation by its string follows the renaming listed below.
3. **Compose with Identity 9**, when the host holds the accounts: reference `Stellaegis.Registry.Identity` and call
   `AddStellaegisRegistryIdentity()` after the accounts and the registry. Without it, Identity refuses a reset link
   handed over for an active account and keeps the page `/invitation` closed. `AddStellaegisRegistryAdministration()`
   registers the rule on a person: the routes of Identity that act on an account ask it, and refuse who cannot reach
   the account.
4. **Grant the managers the gestures they make**, not the administration of the accounts: inviting a colleague is
   `invitations.send`, blocking one `users.block` of Identity, decided on the person.
5. **A store of your own** implements `IPendingActStore.TryConsumeAsync` and `ICatalogStore.RetireAsync`, and keeps
   `PendingAct.ConsumedAt` and the kind `hand_delivery`.

### Changed

- **The operations name the gestures, and the `write` operations are gone.** `compartments.write` becomes
  `compartments.create`, `.rename`, `.suspend` — suspending and resuming — and `.terminate`, the seating of an owner
  `ownership.designate`; `directory.write` becomes `directory.deactivate`; `roles.write` `roles.create`, `.define`,
  `.delete`; `memberships.write` `memberships.add`, `.remove`, `.grant`, `.revoke`; `operators.write`
  `operators.grant`, `.revoke`; `invitations.write` `invitations.send`, `.cancel`; `ownership.write`, the transfer,
  `ownership.transfer`; `validations.write` `validations.decide`. A role that held one of the former grants nothing by it any more: the installation retires
  them.
- **Recording the catalogue retires what a module recorded no longer declares**, from the catalogue and from the
  roles that held it, whose holders are projected again. It removed nothing: an operation renamed stayed, granting
  nothing. Only the modules recorded are read, another host's left alone. `ICatalogStore.RetireAsync`.
- **A gesture on a person reaches whom the actor could have assigned every role**, never oneself, never the owner of a
  compartment: `IUserDirectory.ReachesAsync`, which `AddStellaegisRegistryAdministration()` registers as the
  resource-based authorization of a `Subject` — the deactivation of the directory asks it, and the routes of
  `Stellaegis.Identity` 9 that act on an account. A refusal fails the requirement, whatever another handler says.
  `POST users/{subject}/deactivate` and `…/reactivate` load the person; who may deactivate a colleague no longer
  deactivates the administrator.
- **A reset link handed over for an active account waits for a second person**: the act `hand_delivery`,
  `IValidations.ProposeHandDeliveryAsync` and `TryConsumeHandDeliveryAsync` — the author and the validator on screen
  must both reach the person, the act spent once. By the script `0002`, `reg.pending_acts.consumed_at` and the
  constraints of its kinds, on both engines: an installation takes it by running again. `PendingAct.ConsumedAt`,
  `IPendingActStore.TryConsumeAsync`.
- **Stellaegis.Primitives 5.5.0**, for `Subject`; Microsoft.Extensions 10.0.14; Stellaegis.Identity 9.0.0 for the
  example and the composition.

### Added

- **`Stellaegis.Registry.Identity`, a package of composition**: the ports `Stellaegis.Identity` 9 declares, answered
  by the registry — `IHandDeliveryApprovals` by the act `hand_delivery`, `IInvitationAcceptance` by the invitations,
  the account recorded in the directory before it accepts. `AddStellaegisRegistryIdentity()`.
  The example composes them; its own operation `items.write` is `items.add`.


## [6.0.0] — 2026-10-23

Who may grant what, reviewed for its security, and the stores on SQL Server. A role now says what its holder may
assign, and nobody grants beyond it nor to themselves; a compartment has an owner nobody else touches; an invitation
gives a membership to someone who has no account yet; the acts that grant too much for one stolen session wait for a
second channel; and whether an operation requires a second factor is the operation's, carried to the decision point
with each grant.

### Migrating from 5.x

1. **Reinstall the schema.** `0001_reg.sql` is corrected in place — no database held real data yet: drop the schema
   `reg` (`drop schema reg cascade`) and run the installation again. The verification at startup refuses a schema
   installed from the 5.x script, and says so.
2. **Adapt the sink.** `IRightsSink.ReplaceUserGrantsAsync` and `ReplaceAdminGrantsAsync` take
   `IReadOnlyCollection<OperationGrant>`, the operation and whether it requires a second factor; Access 6.0.0 takes
   them as `AccessGrant`s, `grants.Select(grant => new AccessGrant(grant.Operation, grant.RequiresSecondFactor))`.
   Every operation of the shared space requires one: an operator signs in with a second factor.
3. **Give the declared roles a category**, and the roles their holder assigns: `RoleDeclaration(name, scope,
   category, displayName, operations, assignable)`. A role whose list is empty lets its holder assign nothing — an
   administration role that assigned in 5.x needs its `AssignableRoles`. Declare the operations of `owner`, the role
   the registry reserves, if the owner is to hold any.
4. **Seat the owner at installation**, when the host knows it: `ICompartments.CreateAsync(compartment, displayName,
   owner, actor)` creates the compartment and seats its owner at once; otherwise the compartment waits for a
   designation. The owner holds `owner`; a host that gave its first administrator an administration role of the
   compartment gives them the ownership instead.
5. **Expect a sensitive act to wait.** `IRoles.CreateAsync` and `UpdateAsync` take a `RoleDefinition` and answer an
   `ActOutcome<Role>`; `IOperators.AssignAsync` answers the `PendingAct` when it waits. Their routes answer 202 with
   the act. Give the host a `validate` verb that calls `IValidations.ValidateAsync(actId, actor,
   ValidationChannel.Console)` under the administration connection, the actor the system account that runs it, or
   let a second person holding `validations.write` validate on screen. The installation's acts wait for nothing.
6. **Declare the sensitive operations** on their `Operation` (`requiresSecondFactor: true`, Primitives 5.3.0); harden
   one a module left open with `ICatalog.RequireSecondFactorAsync`, under a job.
7. **If the invitations are mapped** (`MapRegistryInvitationEndpoints`), register an `IInvitationSender` or declare
   `Stellaegis:Registry:Invitations:HandDelivery`, and schedule `IInvitations.PurgeAsync(RegistryJobs.Purge)`.
8. **A store of your own** implements the new members of the store interfaces — the ownership and its transfer on
   `ICompartmentStore`, `IUserStore.FindByEmailAsync`, `ICatalogStore.HardenAsync` —, `IInvitationStore` and
   `IPendingActStore`, and keeps what `Role`, `CompartmentRecord` and `CatalogEntry` now carry: the category and the
   assignable roles, the owner, the second factor.

### Added

- `Stellaegis.Registry.SqlServer`: the stores and the schema `reg` on SQL Server, the same tables and rules as on
  PostgreSQL, registered by `AddStellaegisRegistrySqlServer` from `Stellaegis:Registry:SqlServer`.
- The category of a role, `administration` or `business`, and `AssignableRoles`: the compartment roles of a category,
  every platform role, roles by name.
- The owner: `IOwnership` — seat, transfer proposed and accepted within seven days, cancel, rescue —, the role
  `owner`, the operations `ownership.write` and `ownership.rescue`, the routes under `compartments/{compartment}/owner`,
  `OwnershipChangedEvent`.
- The invitations: `IInvitations`, `IInvitationSender`, the options `Stellaegis:Registry:Invitations`,
  `MapRegistryInvitationEndpoints`, the operation `invitations.write`, `InvitationAcceptedEvent`.
- The validations: `IValidations`, `ValidationChannel`, `PendingAct`, the routes under `validations`, the operation
  `validations.write`, `ActProposedEvent` and `PendingActClosedEvent`.
- The second factor in the catalogue, `CatalogEntry.DeclaredSecondFactor` and `HardenedSecondFactor`, and on each
  grant, `OperationGrant`.

### Changed

- A person assigns and removes only the roles the lists of the roles they hold cover, never to themselves, and never
  changes the definition of a role they hold — refused with `Role.NotAssignable`, `Role.OwnRoles`,
  `Role.HeldByAuthor`. The installation, a job, is bounded by none of this.
- In the shared space every operation requires a second factor.
- The packages take `Stellaegis.Primitives` 5.3.0.

## [5.0.1] — 2026-10-21

### Fixed

- The readme the packages embed: the 5.0.0 packages carry the draft readme of the repository — "being extracted,
  nothing is published yet" —, the tag having been pushed before the readme was written. Nothing else changes;
  5.0.0 is to be unlisted.

## [5.0.0] — 2026-10-21

First release of the packages: the enterprise subset of the registry of the Stellaegis framework, extracted and
rewritten on `Stellaegis.Primitives` 5.1. They start at the major version of the family. The registry gives a right
its meaning — compartments, users, the catalogue of operations, roles, memberships, operators — and computes the
effective rights it hands to the decision point, `Stellaegis.Access`, through a port the host implements. It knows
neither accounts, nor tokens, nor decisions, and depends on Primitives alone.

### What it keeps from the framework

The two parallel models — the people in the compartments, the operators of the platform —, never mixed; the roles
as named sets of operations, declared by the application for the defaults and administered by the routes; the
projection of flat effective rights to the decision point, which never computes them; a compartment never deleted,
its name never reused; the users as a projection of the accounts.

### What changes for who comes from `Stellaegis.Registry` of the framework

- **The catalogue comes from the declarations.** `ICatalog.RecordAsync(GetStellaegisModules())` at installation
  replaces every permission seeder; an operation is what Primitives calls one, `target.name`, with its kind, and
  has no scope in the catalogue — the scope is where it is granted. The registry's own operations on the directory
  of users are `directory.read` and `directory.write`: an operation's identity is global in a host, and
  `users.read` is Identity's.
- **The projection is a port, `IRightsSink`**, called synchronously after every change, with the five methods of
  the projection of Access; no `PermissionChangedEvent` with a snapshot. The events say that something changed.
- **Roles have two scopes and one table**: `compartment` roles, the role templates of the framework, applicable in
  every compartment; `platform` roles, its admin roles. A role name is an identifier: `tenant-administrator` is
  `tenant_administrator`. Declared roles are re-applied by the installation and never deleted.
- **Memberships and member roles replace `memberships`, `membership_roles` and `user_permissions`**; the effective
  rights are not stored here. `operator_roles` replaces `admin_user_roles` and `admin_user_permissions`.
- **Compartments replace tenants**: a name in the grammar of `Compartment`, a display name, a status; the contact
  and billing columns, `apps`, `plans`, `subscriptions`, `invitations`, `tenant_oidc_clients`, the system tenants
  and every seeder are gone — what is the SaaS's waits for `Stellaegis.Tenancy`.
- **Every write names its actor**, kept on the row and carried by the event, never defaulted.
- **No surrogate key**: the tables are keyed on their natural keys; a subject is the `sub` of an account.
- **The routes act from the shared space**, each under an operation of the module, decided by the host's rights
  system; no policy `admin:*`, no `apiCode`; the states travel as words.
- **The provisioning of the client of an API is not the registry's**: the installation calls the port of the
  issuer.

### Fixed, from the framework

- A role assigned to someone who is not a member is refused, by the service and by the schema.
- A role still held cannot be deleted, by the service and by the schema.
