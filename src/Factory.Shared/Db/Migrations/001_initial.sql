create schema if not exists factory;
set search_path to factory;

create table if not exists letters (
  id              text primary key,
  child_name      text,
  country         text not null,
  region          text not null,
  letter_text     text not null,
  language        text,
  nice            boolean,
  gift_title      text,
  gift_prompt     text,
  image_url       text,
  status          text not null,
  synthetic       boolean not null default false,
  received_at     timestamptz not null,
  deadline_at     timestamptz not null,
  read_at         timestamptz,
  painted_at      timestamptz,
  packed_at       timestamptz,
  shipped_at      timestamptz,
  delivered_at    timestamptz,
  sleigh_run_id   text,
  on_time         boolean
);
create index if not exists ix_letters_status_received on letters (status, received_at desc);
create index if not exists ix_letters_delivered on letters (delivered_at desc) where delivered_at is not null;
create index if not exists ix_letters_shelf on letters (region, status) where status = 'packed';

create table if not exists letter_events (
  id          bigserial primary key,
  letter_id   text not null references letters(id) on delete cascade,
  stage       text not null,
  detail      text,
  at          timestamptz not null default now()
);
create index if not exists ix_letter_events_letter on letter_events (letter_id, at);
create index if not exists ix_letter_events_stage_at on letter_events (stage, at desc);

create table if not exists sleigh_runs (
  id             text primary key,
  region         text not null,
  scheduled_at   timestamptz not null,
  departed_at    timestamptz,
  landed_at      timestamptz,
  capacity       int not null,
  gifts          int not null default 0,
  status         text not null
);
create index if not exists ix_sleigh_runs_scheduled on sleigh_runs (scheduled_at desc);
create sequence if not exists sleigh_run_seq;

create table if not exists daily_budget (
  day     date primary key,
  images  int not null default 0,
  cap     int not null
);
