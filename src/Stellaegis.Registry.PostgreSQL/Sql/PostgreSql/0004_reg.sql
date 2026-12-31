-- ============================================================================
-- Stellaegis.Registry — the registry schema, script 0004 (Registry 8.1.0)
-- ============================================================================
-- Applied after 0003 by the installation, replayed as it was the first time: a database installed
-- by an earlier version takes it by running the installation again, and the application refuses to
-- start until it has.

-- ── Roles: every platform role but those that assign them all ────────────────
-- Between every platform role and none: whoever holds such a role assigns, and so may block, every
-- operator but a super administrator and their equals. No role there assigns so yet: the installation
-- of the base gives it to its security manager.

alter table reg.roles add column assigns_lesser_platform boolean;
update reg.roles set assigns_lesser_platform = false;
alter table reg.roles alter column assigns_lesser_platform set not null;
alter table reg.roles add constraint ck_roles_assigns_lesser_platform check (scope = 'platform' or assigns_lesser_platform = false);

comment on column reg.roles.assigns_lesser_platform is 'Whether its holder may assign every platform role but those that assign them all, those created later included; a platform role only.';
