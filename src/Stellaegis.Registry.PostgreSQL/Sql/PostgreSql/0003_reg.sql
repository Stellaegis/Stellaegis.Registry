-- ============================================================================
-- Stellaegis.Registry — the registry schema, script 0003 (Registry 8.0.0)
-- ============================================================================
-- Applied after 0002 by the installation, replayed as it was the first time: a database installed
-- by an earlier version takes it by running the installation again, and the application refuses to
-- start until it has.
--
-- Several applications share the base, and a right is an operation in one of them. The operations
-- already here are given to stellaegis, the base, with every role that holds one: nothing anybody
-- holds is lost. The installation of the base then retires those it does not declare, and each
-- application records its own with its manifest.

-- ── Applications ─────────────────────────────────────────────────────────────
-- An application code is 3 to 63 lowercase letters and digits, starting with a letter; it never
-- changes, since it is in every right. The version orders the manifests: an older one is refused.

create table reg.applications (
  application  varchar(63)  not null,
  names        jsonb        not null,
  version      varchar(64)  not null,
  created_at   timestamptz  not null,
  created_by   varchar(128) not null,
  modified_at  timestamptz  not null,
  modified_by  varchar(128) not null,

  constraint pk_applications primary key (application),
  constraint ck_applications_application check (application ~ '^[a-z][a-z0-9]{2,62}$'),
  constraint ck_applications_names check (jsonb_typeof(names) = 'object' and names <> '{}'::jsonb),
  constraint ck_applications_version check (version ~ '^[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}(-[0-9A-Za-z.-]+)?$'),
  constraint ck_applications_created_by check (created_by ~ '^[^[:space:][:cntrl:]]([^[:cntrl:]]{0,126}[^[:space:][:cntrl:]])?$'),
  constraint ck_applications_modified_by check (modified_by ~ '^[^[:space:][:cntrl:]]([^[:cntrl:]]{0,126}[^[:space:][:cntrl:]])?$')
);

comment on table  reg.applications             is 'The applications that share the base, the base itself included. One row per application, written by the installation of its manifest.';
comment on column reg.applications.application is 'The code of the application, in every right it gives.';
comment on column reg.applications.names       is 'What people call it, by language: {"en": "Invoicing"}.';
comment on column reg.applications.version     is 'The version of the manifest installed.';

-- A new database holds none yet.
insert into reg.applications (application, names, version, created_at, created_by, modified_at, modified_by)
select 'stellaegis', '{"en": "Stellaegis"}'::jsonb, '0.0.0', now(), 'job:install', now(), 'job:install'
where exists (select 1 from reg.operations) or exists (select 1 from reg.roles);

-- ── Catalogue, and what the roles hold ───────────────────────────────────────

alter table reg.role_operations drop constraint fk_role_operations_operation;
alter table reg.role_operations drop constraint pk_role_operations;
drop index reg.ix_role_operations_operation;
alter table reg.operations drop constraint pk_operations;

alter table reg.operations add column application varchar(63);
update reg.operations set application = 'stellaegis';
alter table reg.operations alter column application set not null;
alter table reg.operations add constraint pk_operations primary key (application, operation);
alter table reg.operations add constraint fk_operations_application foreign key (application) references reg.applications (application);

alter table reg.role_operations add column application varchar(63);
update reg.role_operations set application = 'stellaegis';
alter table reg.role_operations alter column application set not null;
alter table reg.role_operations add constraint pk_role_operations primary key (role, application, operation);
alter table reg.role_operations add constraint fk_role_operations_operation
  foreign key (application, operation) references reg.operations (application, operation);
create index ix_role_operations_operation on reg.role_operations (application, operation);

comment on table  reg.operations                  is 'The catalogue of the operations the applications declare, by the modules they mount. One row per (application, operation).';
comment on column reg.operations.application      is 'The application that mounts the module: two that mount the same one hold its operations apart.';
comment on table  reg.role_operations             is 'The operations of each role, each in its application and in the catalogue. One row per (role, application, operation).';

-- ── Roles ────────────────────────────────────────────────────────────────────
-- A role declared belongs to the application that declares it. No longer declared, it keeps the
-- application and its holders, and may be deleted. The role of the owner is every application's.

alter table reg.roles add column application varchar(63);
update reg.roles set application = 'stellaegis' where declared and role <> 'owner';
alter table reg.roles add constraint fk_roles_application foreign key (application) references reg.applications (application);
alter table reg.roles add constraint ck_roles_application check (not declared or application is not null or role = 'owner');

comment on column reg.roles.application is 'The application that declares the role, or declared it; null for a role made by hand and for the role of the owner.';

-- ── Invitations ──────────────────────────────────────────────────────────────
-- Without a compartment, the invitation of an operator: its roles are platform roles, and a second
-- person validated it before its link existed, unless the installation issued it.

alter table reg.invitations alter column compartment drop not null;
alter table reg.invitations add column validated_at timestamptz;
alter table reg.invitations add column validated_by varchar(128);
alter table reg.invitations add constraint ck_invitations_validated check ((validated_at is null) = (validated_by is null));
alter table reg.invitations add constraint ck_invitations_validated_by check (validated_by ~ '^[^[:space:][:cntrl:]]([^[:cntrl:]]{0,126}[^[:space:][:cntrl:]])?$');
alter table reg.invitations add constraint ck_invitations_platform check (
  compartment is not null or (not designates_owner and (validated_at is not null or issued_by like 'job:%')));

comment on column reg.invitations.compartment  is 'The compartment it admits to; null for the platform, the invitation of an operator.';
comment on column reg.invitations.validated_by is 'Who validated the invitation of an operator, before it was issued; null otherwise.';

-- ── Acts that wait: the invitation of an operator ────────────────────────────
-- What it proposes is JSON: the address, the platform roles, how the link reaches the person. It
-- holds an address: the purge deletes it once lapsed for the retention of the invitations.

alter table reg.pending_acts drop constraint ck_pending_acts_kind;
alter table reg.pending_acts drop constraint ck_pending_acts_target;
alter table reg.pending_acts drop constraint ck_pending_acts_consumed;
alter table reg.pending_acts alter column kind type varchar(32);
alter table reg.pending_acts add column invitation jsonb;

alter table reg.pending_acts add constraint ck_pending_acts_kind
  check (kind in ('platform_role', 'role_definition', 'ownership_rescue', 'hand_delivery', 'operator_invitation'));

alter table reg.pending_acts add constraint ck_pending_acts_target check (
  (kind = 'platform_role' and subject is not null and role is not null and compartment is null and definition is null and invitation is null)
  or (kind = 'role_definition' and subject is null and role is not null and compartment is null and definition is not null and invitation is null)
  or (kind = 'ownership_rescue' and subject is not null and role is null and compartment is not null and definition is null and invitation is null)
  or (kind = 'hand_delivery' and subject is not null and role is null and compartment is null and definition is null and invitation is null)
  or (kind = 'operator_invitation' and subject is null and role is null and compartment is null and definition is null and invitation is not null));

-- Spent once, and only once validated: the reset link handed over, the link of an invitation collected.
alter table reg.pending_acts add constraint ck_pending_acts_consumed
  check (consumed_at is null or (kind in ('hand_delivery', 'operator_invitation') and validated_at is not null));
