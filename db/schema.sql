-- ════════════════════════════════════════════════════════════════
-- CS2Opt 云端数据库 schema（Supabase / PostgreSQL）
-- 可重复执行：建表、行级安全策略、函数、触发器、存储桶
--
-- 用法：Supabase 控制台 → SQL Editor → 粘贴全文 → Run
-- 执行前请把本文件里的 <YOUR_ADMIN_UID> 换成你自己的账号 UUID
-- （注册一个账号后从 Authentication → Users 里复制 User UID）
-- ════════════════════════════════════════════════════════════════

-- ── 1. 公共数据：职业选手 ───────────────────────────────────────
-- 所有人可读；登录用户可覆盖（客户端抓取后直接回写）；只有管理员能删
create table if not exists players (
  slug          text primary key,
  name          text not null,
  team          text,
  country       text,
  avatar_url    text,
  real_name     text,
  convars_json  jsonb not null default '{}'::jsonb,
  typed_json    jsonb not null default '{}'::jsonb,
  video_json    jsonb,
  video_skipped jsonb default '[]'::jsonb,
  team_rank     int default 0,
  player_rank   int default 0,
  updated_at    timestamptz not null default now()
);
alter table players enable row level security;

drop policy if exists "players public read" on players;
create policy "players public read" on players for select using (true);

drop policy if exists "players auth insert" on players;
create policy "players auth insert" on players for insert to authenticated with check (true);

drop policy if exists "players auth update" on players;
create policy "players auth update" on players for update to authenticated using (true) with check (true);

drop policy if exists "players admin write" on players;
drop policy if exists "players admin delete" on players;
create policy "players admin delete" on players for delete to authenticated
  using (public.is_admin());

-- ── 2. 收藏 ────────────────────────────────────────────────────
create table if not exists favorites (
  user_id    uuid not null default auth.uid() references auth.users(id) on delete cascade,
  slug       text not null references players(slug) on delete cascade,
  created_at timestamptz not null default now(),
  primary key (user_id, slug)
);
alter table favorites enable row level security;
drop policy if exists "favorites own" on favorites;
create policy "favorites own" on favorites
  for all using (auth.uid() = user_id) with check (auth.uid() = user_id);

-- ── 3. 自定义配置组合（预留） ──────────────────────────────────
create table if not exists presets (
  id           uuid primary key default gen_random_uuid(),
  user_id      uuid not null default auth.uid() references auth.users(id) on delete cascade,
  name         text not null,
  kind         text not null,
  payload_json jsonb not null,
  is_public    boolean not null default false,
  created_at   timestamptz not null default now(),
  updated_at   timestamptz not null default now()
);
alter table presets enable row level security;
drop policy if exists "presets read" on presets;
create policy "presets read" on presets
  for select using (auth.uid() = user_id or is_public);
drop policy if exists "presets write" on presets;
create policy "presets write" on presets
  for all using (auth.uid() = user_id) with check (auth.uid() = user_id);

-- ── 4. 配置包（730 整包） ──────────────────────────────────────
create table if not exists packs (
  id           uuid primary key default gen_random_uuid(),
  user_id      uuid not null default auth.uid() references auth.users(id) on delete cascade,
  name         text not null,
  version      text,
  size_bytes   bigint,
  sha256       text not null,
  sig          text,
  note         text,
  storage_path text not null,
  is_public    boolean not null default false,
  created_at   timestamptz not null default now()
);
alter table packs enable row level security;
drop policy if exists "packs read" on packs;
create policy "packs read" on packs
  for select using (auth.uid() = user_id or is_public);
drop policy if exists "packs write" on packs;
create policy "packs write" on packs
  for all using (auth.uid() = user_id) with check (auth.uid() = user_id);

-- 管理员能看所有人的包（客户端「上传者」列要用）
drop policy if exists "packs admin read" on packs;
create policy "packs admin read" on packs
  for select to authenticated using (public.is_admin());

drop policy if exists "packs admin delete" on packs;
create policy "packs admin delete" on packs
  for delete to authenticated using (public.is_admin());

-- 同名同版本按「覆盖更新」处理（push 走 upsert）
do $$ begin
  if not exists (select 1 from pg_constraint where conname = 'packs_owner_name_version_key') then
    alter table packs add constraint packs_owner_name_version_key unique (user_id, name, version);
  end if;
end $$;

-- ── 5. 邀请码 ──────────────────────────────────────────────────
create table if not exists invite_codes (
  code       text primary key,
  note       text,
  max_uses   int  not null default 1,
  used       int  not null default 0,
  disabled   boolean not null default false,
  expires_at timestamptz,
  created_at timestamptz not null default now()
);
alter table invite_codes enable row level security;   -- 不开任何策略：只有 SECURITY DEFINER 函数能读写

-- ── 6. 管理员判定 ──────────────────────────────────────────────
-- 把 <YOUR_ADMIN_UID> 换成你自己的 auth.users.id
create or replace function public.is_admin()
returns boolean
language sql stable
as $$
  select coalesce(auth.uid() = '<YOUR_ADMIN_UID>'::uuid, false)
$$;

-- 管理员：列出全部账号（客户端「⑤ 账号管理」卡片用）
create or replace function public.admin_list_users()
returns table(id uuid, email text, created_at timestamptz)
language sql security definer
as $$
  select u.id, u.email::text, u.created_at
  from auth.users u
  where public.is_admin()
  order by u.created_at
$$;

-- 管理员：删除账号（级联删除它的收藏 / 配置包）
create or replace function public.admin_delete_user(target uuid)
returns boolean
language plpgsql security definer
set search_path = public, pg_temp
as $$
begin
  if not public.is_admin() then raise exception '只有管理员能删账号' using errcode = '42501'; end if;
  if target = auth.uid() then raise exception '不能删除当前登录的账号'; end if;
  delete from auth.users where id = target;
  return true;
end $$;

-- 注册前预检邀请码（客户端用来给友好提示）
create or replace function public.check_invite(p_code text)
returns jsonb
language plpgsql security definer
set search_path = public, pg_temp
as $$
declare c invite_codes%rowtype;
begin
  select * into c from invite_codes where code = upper(trim(coalesce(p_code, '')));
  if not found then return jsonb_build_object('ok', false, 'msg', '邀请码无效'); end if;
  if c.disabled then return jsonb_build_object('ok', false, 'msg', '邀请码已停用'); end if;
  if c.expires_at is not null and c.expires_at < now() then
    return jsonb_build_object('ok', false, 'msg', '邀请码已过期'); end if;
  if c.used >= c.max_uses then return jsonb_build_object('ok', false, 'msg', '邀请码已用完'); end if;
  return jsonb_build_object('ok', true, 'left', c.max_uses - c.used);
end $$;

grant execute on function public.check_invite(text) to anon, authenticated;

-- 注册兜底：auth.users 插入时校验邀请码并消耗一次
-- （绕过客户端直接调 Auth API 也建不了号）
create or replace function public.check_invite_on_signup()
returns trigger
language plpgsql security definer
set search_path = public, pg_temp
as $$
declare c invite_codes%rowtype; v_code text;
begin
  v_code := upper(trim(coalesce(new.raw_user_meta_data->>'invite', '')));
  if v_code = '' then raise exception '需要邀请码才能注册'; end if;
  select * into c from invite_codes where code = v_code for update;
  if not found then raise exception '邀请码无效'; end if;
  if c.disabled then raise exception '邀请码已停用'; end if;
  if c.expires_at is not null and c.expires_at < now() then raise exception '邀请码已过期'; end if;
  if c.used >= c.max_uses then raise exception '邀请码已用完'; end if;
  update invite_codes set used = used + 1 where code = c.code;
  return new;
end $$;

drop trigger if exists trg_check_invite on auth.users;
create trigger trg_check_invite before insert on auth.users
for each row execute function public.check_invite_on_signup();

-- 管理员：看当前有效邀请码（UI「⑥ 邀请码」卡片）
create or replace function public.admin_current_invite()
returns jsonb
language plpgsql security definer
set search_path = public, pg_temp
as $$
declare c invite_codes%rowtype;
begin
  if not public.is_admin() then raise exception '没有权限' using errcode = '42501'; end if;
  select * into c from invite_codes
   where not disabled and (expires_at is null or expires_at > now()) and used < max_uses
   order by created_at desc limit 1;
  if not found then return null; end if;
  return jsonb_build_object('code', c.code, 'note', coalesce(c.note, ''),
                            'used', c.used, 'max_uses', c.max_uses, 'created_at', c.created_at);
end $$;
grant execute on function public.admin_current_invite() to authenticated;

-- 管理员：作废旧码并生成新码 CS2OPT-XXXX-XXXX
create or replace function public.admin_rotate_invite(p_max_uses int default 500)
returns jsonb
language plpgsql security definer
set search_path = public, pg_temp
as $$
declare
  v_alpha text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
  v_code  text;
  v_seg   text;
  v_old   record;
  i int; j int; k int;
begin
  if not public.is_admin() then raise exception '没有权限' using errcode = '42501'; end if;

  select * into v_old from invite_codes
   where not disabled and (expires_at is null or expires_at > now()) and used < max_uses
   order by created_at desc limit 1;
  if found then
    update invite_codes set disabled = true where code = v_old.code;
  end if;

  for k in 1..20 loop
    v_code := 'CS2OPT';
    for i in 1..2 loop
      v_seg := '';
      for j in 1..4 loop
        v_seg := v_seg || substr(v_alpha, 1 + floor(random() * length(v_alpha))::int, 1);
      end loop;
      v_code := v_code || '-' || v_seg;
    end loop;
    exit when not exists (select 1 from invite_codes where code = v_code);
    v_code := null;
  end loop;
  if v_code is null then raise exception '生成邀请码失败，请重试'; end if;

  insert into invite_codes(code, note, max_uses)
  values (v_code, '自动生成', greatest(coalesce(p_max_uses, 500), 1));
  return jsonb_build_object('code', v_code, 'note', '自动生成', 'used', 0,
                            'max_uses', greatest(coalesce(p_max_uses, 500), 1), 'created_at', now());
end $$;
grant execute on function public.admin_rotate_invite(int) to authenticated;

-- ── 7. 配置包存储桶（私有） ────────────────────────────────────
insert into storage.buckets (id, name, public)
values ('packs', 'packs', false)
on conflict (id) do nothing;

drop policy if exists "packs bucket read" on storage.objects;
create policy "packs bucket read" on storage.objects
  for select to authenticated using (bucket_id = 'packs');

drop policy if exists "packs bucket write" on storage.objects;
create policy "packs bucket write" on storage.objects
  for insert to authenticated
  with check (bucket_id = 'packs' and (storage.foldername(name))[1] = auth.uid()::text);

-- 同备注覆盖会走 x-upsert，对象已存在时是 UPDATE，没这条策略会 400
drop policy if exists "packs bucket update" on storage.objects;
create policy "packs bucket update" on storage.objects
  for update to authenticated
  using (bucket_id = 'packs' and (storage.foldername(name))[1] = auth.uid()::text)
  with check (bucket_id = 'packs' and (storage.foldername(name))[1] = auth.uid()::text);

drop policy if exists "packs bucket delete" on storage.objects;
create policy "packs bucket delete" on storage.objects
  for delete to authenticated
  using (bucket_id = 'packs' and (storage.foldername(name))[1] = auth.uid()::text);

-- ── 8. 索引 ────────────────────────────────────────────────────
create index if not exists idx_favorites_user on favorites(user_id);
create index if not exists idx_presets_user   on presets(user_id);
create index if not exists idx_packs_user     on packs(user_id);
create index if not exists idx_players_team   on players(team_rank, player_rank);

-- ── 9. 首条邀请码 ──────────────────────────────────────────────
-- 换成你想要的第一条邀请码；之后可以在客户端的「⑥ 邀请码」卡片里重新生成
insert into invite_codes (code, note, max_uses)
values ('CS2OPT-2026', '初始通用码', 500)
on conflict (code) do nothing;
