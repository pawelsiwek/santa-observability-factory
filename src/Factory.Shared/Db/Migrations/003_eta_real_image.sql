set search_path to factory;

alter table sleigh_runs add column if not exists eta_at timestamptz;
-- elf-writer marks a small share of synthetic letters to be painted by the real model (REAL_IMAGE_RATIO).
alter table letters add column if not exists real_image boolean not null default false;
create index if not exists ix_letters_received_at on letters (received_at desc);
