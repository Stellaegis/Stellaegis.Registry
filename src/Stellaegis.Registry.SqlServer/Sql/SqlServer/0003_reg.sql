-- ============================================================================
-- Stellaegis.Registry — the registry schema on SQL Server, script 0003 (Registry 8.0.0)
-- ============================================================================
-- Applied after 0002 by the installation, replayed as it was the first time: a database installed
-- by an earlier version takes it by running the installation again, and the application refuses to
-- start until it has. The same change as the PostgreSQL script 0003 of Stellaegis.Registry.PostgreSQL.
--
-- Several applications share the base, and a right is an operation in one of them. The operations
-- already here are given to stellaegis, the base, with every role that holds one: nothing anybody
-- holds is lost. The installation of the base then retires those it does not declare, and each
-- application records its own with its manifest.

-- ── Applications ─────────────────────────────────────────────────────────────
-- An application code is 3 to 63 lowercase letters and digits, starting with a letter; it never
-- changes, since it is in every right. The version orders the manifests: an older one is refused.

create table reg.applications (
  application  nvarchar(63)  collate Latin1_General_100_BIN2 not null,
  names        nvarchar(max)     not null,
  version      nvarchar(64)  collate Latin1_General_100_BIN2 not null,
  created_at   datetimeoffset(3) not null,
  created_by   nvarchar(128)     not null,
  modified_at  datetimeoffset(3) not null,
  modified_by  nvarchar(128)     not null,

  constraint pk_applications primary key clustered (application),
  constraint ck_applications_application check (len(application) between 3 and 63 and application like N'[a-z]%' and application not like N'%[^a-z0-9]%'),
  constraint ck_applications_names check (isjson(names) = 1 and names like N'{%:%}'),
  constraint ck_applications_version check (version like N'[0-9]%.[0-9]%.[0-9]%' and version not like N'%[^-0-9A-Za-z.]%'),
  constraint ck_applications_created_by check (len(created_by) between 1 and 128 and datalength(created_by) = 2 * len(created_by) and created_by not like N' %' and created_by collate Latin1_General_100_BIN2 not like N'%[' + nchar(1) + N'-' + nchar(31) + nchar(127) + N']%'),
  constraint ck_applications_modified_by check (len(modified_by) between 1 and 128 and datalength(modified_by) = 2 * len(modified_by) and modified_by not like N' %' and modified_by collate Latin1_General_100_BIN2 not like N'%[' + nchar(1) + N'-' + nchar(31) + nchar(127) + N']%')
);
go

-- A new database holds none yet.
insert into reg.applications (application, names, version, created_at, created_by, modified_at, modified_by)
select N'stellaegis', N'{"en":"Stellaegis"}', N'0.0.0', sysdatetimeoffset(), N'job:install', sysdatetimeoffset(), N'job:install'
where exists (select 1 from reg.operations) or exists (select 1 from reg.roles);
go

-- ── Catalogue, and what the roles hold ───────────────────────────────────────

alter table reg.role_operations drop constraint fk_role_operations_operation;
alter table reg.role_operations drop constraint pk_role_operations;
drop index ix_role_operations_operation on reg.role_operations;
alter table reg.operations drop constraint pk_operations;
go

alter table reg.operations add application nvarchar(63) collate Latin1_General_100_BIN2 null;
alter table reg.role_operations add application nvarchar(63) collate Latin1_General_100_BIN2 null;
go

update reg.operations set application = N'stellaegis';
update reg.role_operations set application = N'stellaegis';
go

alter table reg.operations alter column application nvarchar(63) collate Latin1_General_100_BIN2 not null;
alter table reg.role_operations alter column application nvarchar(63) collate Latin1_General_100_BIN2 not null;
go

alter table reg.operations add constraint pk_operations primary key clustered (application, operation);
alter table reg.operations add constraint fk_operations_application foreign key (application) references reg.applications (application);
go

alter table reg.role_operations add constraint pk_role_operations primary key clustered (role, application, operation);
alter table reg.role_operations add constraint fk_role_operations_operation
  foreign key (application, operation) references reg.operations (application, operation);
create index ix_role_operations_operation on reg.role_operations (application, operation);
go

-- ── Roles ────────────────────────────────────────────────────────────────────
-- A role declared belongs to the application that declares it. No longer declared, it keeps the
-- application and its holders, and may be deleted. The role of the owner is every application's.

alter table reg.roles add application nvarchar(63) collate Latin1_General_100_BIN2 null;
go

update reg.roles set application = N'stellaegis' where declared = 1 and role <> N'owner';
go

alter table reg.roles add constraint fk_roles_application foreign key (application) references reg.applications (application);
alter table reg.roles add constraint ck_roles_application check (declared = 0 or application is not null or role = N'owner');
go

-- ── Invitations ──────────────────────────────────────────────────────────────
-- Without a compartment, the invitation of an operator: its roles are platform roles, and a second
-- person validated it before its link existed, unless the installation issued it.

drop index ix_invitations_compartment_email on reg.invitations;
alter table reg.invitations drop constraint fk_invitations_compartment;
go

alter table reg.invitations alter column compartment nvarchar(63) collate Latin1_General_100_BIN2 null;
alter table reg.invitations add validated_at datetimeoffset(3) null, validated_by nvarchar(128) null;
go

alter table reg.invitations add constraint fk_invitations_compartment foreign key (compartment) references reg.compartments (compartment);
create index ix_invitations_compartment_email on reg.invitations (compartment, email);
alter table reg.invitations add constraint ck_invitations_validated check ((validated_at is null and validated_by is null) or (validated_at is not null and validated_by is not null));
alter table reg.invitations add constraint ck_invitations_validated_by check (len(validated_by) between 1 and 128 and datalength(validated_by) = 2 * len(validated_by) and validated_by not like N' %' and validated_by collate Latin1_General_100_BIN2 not like N'%[' + nchar(1) + N'-' + nchar(31) + nchar(127) + N']%');
alter table reg.invitations add constraint ck_invitations_platform check (
  compartment is not null or (designates_owner = 0 and (validated_at is not null or issued_by collate Latin1_General_100_BIN2 like N'job:%')));
go

-- ── Acts that wait: the invitation of an operator ────────────────────────────
-- What it proposes is JSON: the address, the platform roles, how the link reaches the person. It
-- holds an address: the purge deletes it once lapsed for the retention of the invitations.

alter table reg.pending_acts drop constraint ck_pending_acts_kind;
alter table reg.pending_acts drop constraint ck_pending_acts_target;
alter table reg.pending_acts drop constraint ck_pending_acts_consumed;
go

alter table reg.pending_acts alter column kind nvarchar(32) not null;
alter table reg.pending_acts add invitation nvarchar(max) null;
go

alter table reg.pending_acts add constraint ck_pending_acts_kind
  check (kind collate Latin1_General_100_BIN2 in (N'platform_role', N'role_definition', N'ownership_rescue', N'hand_delivery', N'operator_invitation'));
alter table reg.pending_acts add constraint ck_pending_acts_invitation check (isjson(invitation) = 1);
alter table reg.pending_acts add constraint ck_pending_acts_target check (
  (kind collate Latin1_General_100_BIN2 = N'platform_role' and subject is not null and role is not null and compartment is null and definition is null and invitation is null)
  or (kind collate Latin1_General_100_BIN2 = N'role_definition' and subject is null and role is not null and compartment is null and definition is not null and invitation is null)
  or (kind collate Latin1_General_100_BIN2 = N'ownership_rescue' and subject is not null and role is null and compartment is not null and definition is null and invitation is null)
  or (kind collate Latin1_General_100_BIN2 = N'hand_delivery' and subject is not null and role is null and compartment is null and definition is null and invitation is null)
  or (kind collate Latin1_General_100_BIN2 = N'operator_invitation' and subject is null and role is null and compartment is null and definition is null and invitation is not null));

-- Spent once, and only once validated: the reset link handed over, the link of an invitation collected.
alter table reg.pending_acts add constraint ck_pending_acts_consumed
  check (consumed_at is null or (kind collate Latin1_General_100_BIN2 in (N'hand_delivery', N'operator_invitation') and validated_at is not null));
go
