-- ============================================================================
-- Stellaegis.Registry — the registry schema on SQL Server, script 0005 (Registry 8.2.0)
-- ============================================================================
-- Applied after 0004 by the installation, replayed as it was the first time: a database installed
-- by an earlier version takes it by running the installation again. The same change as the
-- PostgreSQL script 0005 of Stellaegis.Registry.PostgreSQL. It only adds: a host still on the
-- earlier version runs on, and writes no word for what it creates meanwhile — run the installation
-- and the new version together.
-- The list of the users by e-mail needs no index of its own: ix_users_email serves it, in the order
-- of the collation of the database, then by subject, the key of the table.

-- ── Compartments: those of an owner ──────────────────────────────────────────
-- Asked at each gesture on a person: the owner of a compartment is reached by nobody.

create index ix_compartments_owner on reg.compartments (owner_subject);
go

-- ── The words of the search ──────────────────────────────────────────────────
-- The words a user, or a compartment, is found by, each a row, so that the last name of a display
-- name is found by its beginning through an index: a "contains" reads every row. The module writes
-- them with the row and replaces them when it changes (RegistrySearchTerms). The rules are those of
-- ident.user_search_terms of Stellaegis.Identity.
-- The collation ignores the case and the accents, whatever the database's: the words of the rows
-- already there are taken as they are written, the module folds the ones to come, and both are found
-- the same way. Two words it holds for one are one: they are made distinct under it.

create table reg.user_search_terms (
  term     nvarchar(320) collate Latin1_General_100_CI_AI not null,
  subject  nvarchar(32)  collate Latin1_General_100_BIN2  not null
);

create table reg.compartment_search_terms (
  term         nvarchar(320) collate Latin1_General_100_CI_AI not null,
  compartment  nvarchar(63)  collate Latin1_General_100_BIN2  not null
);
go

-- The rows present. translate() turns the punctuation of a name or of an address into spaces. Filled
-- before their keys are built.
insert into reg.user_search_terms with (tablock) (term, subject)
select distinct words.term collate Latin1_General_100_CI_AI, u.subject
from reg.users as u
cross apply (values (charindex(N'@', u.email + N'@'), replace(u.display_name, nchar(8217), N''''))) as a (at_sign, display_name)
cross apply (
  select u.email as term
  union all select substring(u.email, a.at_sign + 1, 320)
  union all select value from string_split(translate(left(u.email, a.at_sign - 1), N'.-_+''', N'     '), N' ')
  union all select value from string_split(lower(translate(a.display_name, N'.,;()"', N'      ')), N' ')
  union all select value from string_split(lower(translate(a.display_name, N'.-_+'',;()"/&', N'            ')), N' ')
) as words
where words.term <> N'';

insert into reg.compartment_search_terms with (tablock) (term, compartment)
select distinct words.term collate Latin1_General_100_CI_AI, c.compartment
from reg.compartments as c
cross apply (values (replace(c.display_name, nchar(8217), N''''))) as a (display_name)
cross apply (
  select c.compartment collate Latin1_General_100_CI_AI as term
  union all select value collate Latin1_General_100_CI_AI from string_split(c.compartment, N'-')
  union all select value collate Latin1_General_100_CI_AI from string_split(lower(translate(a.display_name, N'.,;()"', N'      ')), N' ')
  union all select value collate Latin1_General_100_CI_AI from string_split(lower(translate(a.display_name, N'.-_+'',;()"/&', N'            ')), N' ')
) as words
where words.term <> N'';
go

alter table reg.user_search_terms
  add constraint pk_user_search_terms primary key clustered (term, subject),
      constraint fk_user_search_terms_user foreign key (subject) references reg.users (subject) on delete cascade,
      constraint ck_user_search_terms_term check (len(term) >= 1);

alter table reg.compartment_search_terms
  add constraint pk_compartment_search_terms primary key clustered (term, compartment),
      constraint fk_compartment_search_terms_compartment foreign key (compartment) references reg.compartments (compartment) on delete cascade,
      constraint ck_compartment_search_terms_term check (len(term) >= 1);

-- The words of one row: its other words, for a search of several, and their replacement.
create index ix_user_search_terms_subject on reg.user_search_terms (subject, term);
create index ix_compartment_search_terms_compartment on reg.compartment_search_terms (compartment, term);
go
