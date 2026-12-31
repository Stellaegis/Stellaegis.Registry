-- ============================================================================
-- Stellaegis.Registry — the registry schema, script 0005 (Registry 8.2.0)
-- ============================================================================
-- Applied after 0004 by the installation, replayed as it was the first time: a database installed
-- by an earlier version takes it by running the installation again. It only adds: a host still on
-- the earlier version runs on, and writes no word for what it creates meanwhile — run the
-- installation and the new version together.

-- ── Users: the list by e-mail ────────────────────────────────────────────────
-- Read a page at a time after the last row of the previous one, in the order of the characters, which
-- is the same in every database, rather than in the one of its collation. An e-mail is not unique
-- here: the subject orders two rows of the same.

create index ix_users_email_list on reg.users (email collate "C", subject);

-- ── Compartments: those of an owner ──────────────────────────────────────────
-- Asked at each gesture on a person: the owner of a compartment is reached by nobody.

create index ix_compartments_owner on reg.compartments (owner_subject) where owner_subject is not null;

-- ── The words of the search ──────────────────────────────────────────────────
-- The words a user, or a compartment, is found by, each a row, so that the last name of a display
-- name is found by its beginning through an index: a "contains" reads every row. Lowercase and
-- without accents; the module writes them with the row and replaces them when it changes
-- (RegistrySearchTerms). The rules are those of ident.user_search_terms of Stellaegis.Identity.
-- The order of the characters, collation "C": what an index needs to serve the beginning of a word.

create table reg.user_search_terms (
  term     varchar(320) collate "C" not null,
  subject  varchar(32)              not null
);

comment on table  reg.user_search_terms      is 'The words a user is found by, from their e-mail and their display name. Deleted with the user.';
comment on column reg.user_search_terms.term is 'A word, lowercase and without accents.';

create table reg.compartment_search_terms (
  term         varchar(320) collate "C" not null,
  compartment  varchar(63)              not null
);

comment on table  reg.compartment_search_terms      is 'The words a compartment is found by, from its name and its display name.';
comment on column reg.compartment_search_terms.term is 'A word, lowercase and without accents.';

-- The rows present, folded as the module folds the ones to come: decomposed, without the combining
-- accents U+0300 to U+036F, lowercase, recomposed — what plain ASCII, as many bytes as characters,
-- does not need. translate() turns the punctuation into spaces. Filled before their keys are built.
with folded as materialized (
  select subject,
         case when octet_length(email) = char_length(email) then lower(email)
              else normalize(lower(regexp_replace(normalize(email, NFD), U&'[\0300-\036F]', '', 'g')), NFC) end as email,
         case when octet_length(display_name) = char_length(display_name) then lower(display_name)
              else replace(normalize(lower(regexp_replace(normalize(display_name, NFD), U&'[\0300-\036F]', '', 'g')), NFC), U&'\2019', '''') end as display_name
  from reg.users
)
insert into reg.user_search_terms (term, subject)
select distinct words.term collate "C", folded.subject
from folded
cross join lateral unnest(
  array[folded.email, split_part(folded.email, '@', 2)]
  || string_to_array(translate(split_part(folded.email, '@', 1), '.-_+''', '     '), ' ')
  || string_to_array(translate(folded.display_name, E'.,;()"\t', '       '), ' ')
  || string_to_array(translate(folded.display_name, E'.-_+'',;()"/&\t', '             '), ' ')
) as words (term)
where words.term <> '';

with folded as materialized (
  select compartment,
         case when octet_length(display_name) = char_length(display_name) then lower(display_name)
              else replace(normalize(lower(regexp_replace(normalize(display_name, NFD), U&'[\0300-\036F]', '', 'g')), NFC), U&'\2019', '''') end as display_name
  from reg.compartments
)
insert into reg.compartment_search_terms (term, compartment)
select distinct words.term collate "C", folded.compartment
from folded
cross join lateral unnest(
  array[folded.compartment::text]
  || string_to_array(folded.compartment, '-')
  || string_to_array(translate(folded.display_name, E'.,;()"\t', '       '), ' ')
  || string_to_array(translate(folded.display_name, E'.-_+'',;()"/&\t', '             '), ' ')
) as words (term)
where words.term <> '';

alter table reg.user_search_terms
  add constraint pk_user_search_terms primary key (term, subject),
  add constraint fk_user_search_terms_user foreign key (subject) references reg.users (subject) on delete cascade,
  add constraint ck_user_search_terms_term check (char_length(term) >= 1);

alter table reg.compartment_search_terms
  add constraint pk_compartment_search_terms primary key (term, compartment),
  add constraint fk_compartment_search_terms_compartment foreign key (compartment) references reg.compartments (compartment) on delete cascade,
  add constraint ck_compartment_search_terms_term check (char_length(term) >= 1);

-- The words of one row: its other words, for a search of several, and their replacement.
create index ix_user_search_terms_subject on reg.user_search_terms (subject, term);
create index ix_compartment_search_terms_compartment on reg.compartment_search_terms (compartment, term);

-- What the planner knows of tables just filled, without waiting for the automatic analysis.
analyze reg.user_search_terms;
analyze reg.compartment_search_terms;
