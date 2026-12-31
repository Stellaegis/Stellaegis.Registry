-- ============================================================================
-- Stellaegis.Registry — the registry schema on SQL Server, script 0004 (Registry 8.1.0)
-- ============================================================================
-- Applied after 0003 by the installation, replayed as it was the first time: a database installed
-- by an earlier version takes it by running the installation again, and the application refuses to
-- start until it has. The same change as the PostgreSQL script 0004 of Stellaegis.Registry.PostgreSQL.

-- ── Roles: every platform role but those that assign them all ────────────────
-- Between every platform role and none: whoever holds such a role assigns, and so may block, every
-- operator but a super administrator and their equals. No role there assigns so yet: the installation
-- of the base gives it to its security manager.

alter table reg.roles add assigns_lesser_platform bit null;
go

update reg.roles set assigns_lesser_platform = 0;
go

alter table reg.roles alter column assigns_lesser_platform bit not null;
go

alter table reg.roles add constraint ck_roles_assigns_lesser_platform
  check (scope collate Latin1_General_100_BIN2 = N'platform' or assigns_lesser_platform = 0);
go
