set search_path to factory;

-- Purge job (HANDOFF §4): letters older than 30 days. Called by logistics once an hour.
create or replace function purge_old_letters() returns int language sql as $$
  with gone as (delete from factory.letters where received_at < now() - interval '30 days' returning 1)
  select count(*)::int from gone;
$$;

create table if not exists factory_meta (
  key   text primary key,
  value text not null,
  at    timestamptz not null default now()
);
