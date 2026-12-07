// CS2Opt 云端客户端：配置读取 + 认证 + 选手/收藏/配置组合的读写
// 依赖：System.Net.Http / System.Web.Extensions / System.Security（.NET Framework 4.6.2+ 自带）
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CS2Opt
{
    // ── cs2opt-cloud.ini ───────────────────────────────
    static class CloudCfg
    {
        public static string Url = "";
        public static string AnonKey = "";
        public static string ServiceKey = "";   // 只给 --sync-to-cloud 用，绝不进客户端界面
        public static string UserEmail = "";    // 只给 --pack-* 自动登录用，只在本机 ini 里
        public static string UserPassword = "";

        public static bool Load(string exeDir)
        {
            Parse(Path.Combine(exeDir, "cs2opt-cloud.ini"));
            // 开发机：.supabase\cs2opt-cloud.ini 补充凭据（分发包里不会有这个目录）
            string dev = Path.Combine(exeDir, ".supabase", "cs2opt-cloud.ini");
            if (File.Exists(dev)) Parse(dev);

            // service_role 不进分发包：优先同目录 service.txt，开发机退到 .supabase\service.txt
            if (ServiceKey.Length == 0)
                foreach (var f in new[] { Path.Combine(exeDir, "service.txt"),
                                          Path.Combine(exeDir, ".supabase", "service.txt") })
                    if (File.Exists(f))
                    {
                        try { ServiceKey = File.ReadAllText(f).Trim(); } catch { }
                        if (ServiceKey.Length > 0) break;
                    }
            return Url.Length > 0 && AnonKey.Length > 0;
        }

        static void Parse(string p)
        {
            if (!File.Exists(p)) return;
            foreach (var raw in File.ReadAllLines(p))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim().ToUpperInvariant();
                string v = line.Substring(i + 1).Trim();
                if (k == "SUPABASE_URL") Url = v.TrimEnd('/');
                else if (k == "SUPABASE_ANON_KEY") AnonKey = v;
                else if (k == "SUPABASE_SERVICE_KEY") ServiceKey = v;
                else if (k == "SUPABASE_EMAIL") UserEmail = v;
                else if (k == "SUPABASE_PASSWORD") UserPassword = v;
                else if (k == "SUPABASE_ADMIN_UID") Cloud.AdminUid = v;
            }
        }
    }

    // ── PostgREST 行模型（字段名与接口一致）────────────
    sealed class PlayerRow
    {
        public string slug { get; set; }
        public string name { get; set; }
        public string team { get; set; }
        public string country { get; set; }
        public string avatar_url { get; set; }
        public string real_name { get; set; }
        public List<string> video_skipped { get; set; }
        public Dictionary<string, object> convars_json { get; set; }
        public Dictionary<string, object> typed_json { get; set; }
        public Dictionary<string, object> video_json { get; set; }

        public Dictionary<string, string> Convars()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (convars_json == null) return d;
            foreach (var kv in convars_json) d[kv.Key] = Convert.ToString(kv.Value);
            return d;
        }

        // typed_json 形如 {"cl_crosshair_t":"bool","cl_crosshair_length":"num"}
        public Dictionary<string, string> Typed()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (typed_json == null) return d;
            foreach (var kv in typed_json) d[kv.Key] = Convert.ToString(kv.Value);
            return d;
        }

        public Dictionary<string, string> Video()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (video_json == null) return d;
            foreach (var kv in video_json) d[kv.Key] = Convert.ToString(kv.Value);
            return d;
        }
    }

    sealed class PresetRow
    {
        public string id { get; set; }
        public string name { get; set; }
        public string kind { get; set; }
        public Dictionary<string, object> payload_json { get; set; }
        public bool is_public { get; set; }
    }

    // ── Supabase 客户端 ────────────────────────────────
    static class Cloud
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

        public static string AccessToken = "";
        public static string RefreshToken = "";
        public static string Email = "";
        public static string UserId = "";      // 登录后从 JWT 的 sub 取，Storage 路径和 packs.user_id 要用
        static DateTime _expiry = DateTime.MinValue;
        static Dictionary<string, string> _mailMap;        // uid → email，管理员看「谁上传的」用
        static DateTime _mailAt = DateTime.MinValue;

        static Cloud()
        {
            // .NET Framework 默认可能只协商到 TLS1.0，必须显式打开 1.2
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
        }

        public static bool HasToken
        {
            get { return AccessToken.Length > 0 && DateTime.UtcNow < _expiry; }
        }

        // ── HTTP 基座 ──
        internal static HttpResponseMessage Send(HttpMethod m, string url, string json, bool auth, string apikey = null)
        {
            var req = new HttpRequestMessage(m, url);
            req.Headers.Add("apikey", apikey ?? CloudCfg.AnonKey);
            if (auth && HasToken)
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
            if (json != null)
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return Http.SendAsync(req).GetAwaiter().GetResult();
        }

        static string ReadText(HttpResponseMessage r)
        {
            return r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }

        // 把服务端错误压成一行可读文本（沿用现有 DescribeNetError 的粒度）
        internal static string ErrorText(HttpResponseMessage r)
        {
            string body = ReadText(r);
            string msg = null;
            try
            {
                var o = Json.Deserialize<Dictionary<string, object>>(body);
                object v;
                if (o != null)
                {
                    if (o.TryGetValue("msg", out v)) msg = Convert.ToString(v);
                    else if (o.TryGetValue("message", out v)) msg = Convert.ToString(v);
                    else if (o.TryGetValue("error_description", out v)) msg = Convert.ToString(v);
                    else if (o.TryGetValue("error", out v)) msg = Convert.ToString(v);
                }
            }
            catch { }
            if (string.IsNullOrEmpty(msg)) msg = body.Length > 180 ? body.Substring(0, 180) : body;
            int code = (int)r.StatusCode;
            if (code == 401) return "HTTP 401 登录已过期或凭据无效（" + msg + "）";
            if (code == 403) return "HTTP 403 没有权限（" + msg + "）";
            if (code == 429) return "HTTP 429 请求过于频繁，稍后再试";
            return "HTTP " + code + " " + msg;
        }

        // ── 认证 ──
        static void ApplyToken(string body)
        {
            var o = Json.Deserialize<Dictionary<string, object>>(body);
            object v;
            if (o == null) return;
            if (o.TryGetValue("access_token", out v)) AccessToken = Convert.ToString(v);
            if (o.TryGetValue("refresh_token", out v)) RefreshToken = Convert.ToString(v);
            int sec = 3600;
            if (o.TryGetValue("expires_in", out v))
            {
                try { sec = Convert.ToInt32(v); } catch { }
            }
            _expiry = DateTime.UtcNow.AddSeconds(sec);
            UserId = JwtSubject(AccessToken) ?? UserId;
        }

        // JWT 的 sub = auth.users.id
        static string JwtSubject(string token)
        {
            try
            {
                var parts = token.Split('.');
                if (parts.Length < 2) return null;
                string p = parts[1].Replace('-', '+').Replace('_', '/');
                while (p.Length % 4 != 0) p += "=";
                var o = Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(p)));
                object v;
                return (o != null && o.TryGetValue("sub", out v)) ? Convert.ToString(v) : null;
            }
            catch { return null; }
        }

        public static bool Login(string email, string password, out string err)
        {
            err = null;
            var body = Json.Serialize(new Dictionary<string, object> { { "email", email }, { "password", password } });
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/auth/v1/token?grant_type=password", body, false, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return false; }
            ApplyToken(ReadText(r));
            Email = email;
            return AccessToken.Length > 0;
        }

        // 注册：项目开了 mailer_autoconfirm，signup 直接返回 session，等于注册即登录
        public static bool Signup(string email, string password, out string err)
        {
            return Signup(email, password, null, out err);
        }

        // 注册要求邀请码：码放进 user_metadata，auth.users 上的触发器会校验并消耗
        public static bool Signup(string email, string password, string invite, out string err)
        {
            err = null;
            var body = new Dictionary<string, object> { { "email", email }, { "password", password } };
            if (!string.IsNullOrEmpty(invite))
                body["data"] = new Dictionary<string, object> { { "invite", invite.Trim() } };
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/auth/v1/signup", Json.Serialize(body), false, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return false; }

            string text = ReadText(r);
            ApplyToken(text);
            Email = email;
            if (AccessToken.Length == 0)
            {
                err = "账号已创建，但这个项目还需要邮箱确认，去邮箱点链接后再登录";
                return false;
            }
            return true;
        }

        // 注册前预检邀请码：返回 null = 可用，left = 剩余次数
        public static string CheckInvite(string code, out int left)
        {
            left = 0;
            if (string.IsNullOrEmpty(code) || code.Trim().Length == 0) return "请填写邀请码";
            var body = Json.Serialize(new Dictionary<string, object> { { "p_code", code.Trim() } });
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/rest/v1/rpc/check_invite", body, false, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) return ErrorText(r);
            try
            {
                var o = Json.Deserialize<Dictionary<string, object>>(ReadText(r));
                object v;
                bool good = o != null && o.TryGetValue("ok", out v) && Convert.ToBoolean(v);
                if (!good)
                {
                    string msg = "邀请码无效";
                    if (o != null && o.TryGetValue("msg", out v)) msg = Convert.ToString(v);
                    return string.IsNullOrEmpty(msg) ? "邀请码无效" : msg;
                }
                if (o.TryGetValue("left", out v)) { try { left = Convert.ToInt32(v); } catch { } }
                return null;
            }
            catch (Exception ex) { return "邀请码检查失败：" + ex.Message; }
        }

        // 管理员：看当前有效邀请码（没有可用码时返回 null）
        public static Dictionary<string, object> AdminCurrentInvite(out string err)
        {
            return CallRpc("admin_current_invite", null, out err);
        }

        // 管理员：作废旧码并生成新的 CS2OPT-XXXX-XXXX
        public static Dictionary<string, object> AdminRotateInvite(int maxUses, out string err)
        {
            return CallRpc("admin_rotate_invite",
                new Dictionary<string, object> { { "p_max_uses", maxUses } }, out err);
        }

        static Dictionary<string, object> CallRpc(string fn, Dictionary<string, object> args, out string err)
        {
            err = null;
            if (!IsAdmin) { err = "当前账号不是管理员"; return null; }
            if (!EnsureAuth(out err)) return null;
            var body = Json.Serialize(args ?? new Dictionary<string, object>());
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/rest/v1/rpc/" + fn, body, true);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            string text = ReadText(r).Trim();
            if (text.Length == 0 || text == "null") return null;
            try { return Json.Deserialize<Dictionary<string, object>>(text); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // 删自己的配置包：表行 + Storage 对象都走用户 token，RLS 保证动不了别人的
        public static bool DeletePack(string id, string storagePath, out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return false;
            if (string.IsNullOrEmpty(id)) { err = "缺少 id"; return false; }

            if (!string.IsNullOrEmpty(storagePath))
            {
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Delete,
                        CloudCfg.Url + "/storage/v1/object/packs/" + storagePath);
                    req.Headers.Add("apikey", CloudCfg.AnonKey);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
                    Http.SendAsync(req).GetAwaiter().GetResult();
                }
                catch { }   // 对象可能是孤儿，删不掉也不影响表行
            }

            string url = CloudCfg.Url + "/rest/v1/packs?id=eq." + Uri.EscapeDataString(id);
            var r = Send(HttpMethod.Delete, url, null, true);
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        // 改密码：Supabase 的 PUT /auth/v1/user 只要用户 token，不需要旧密码
        public static bool ChangePassword(string newPw, out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return false;
            if (string.IsNullOrEmpty(newPw) || newPw.Length < 6) { err = "密码至少 6 位"; return false; }

            var body = Json.Serialize(new Dictionary<string, object> { { "password", newPw } });
            var r = Send(HttpMethod.Put, CloudCfg.Url + "/auth/v1/user", body, true);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return false; }
            ReadText(r);

            // 本地记住的密码要跟着换，否则下次自动登录还在用旧密码
            string em, old;
            if (LoadRemember(out em, out old) && string.Equals(em, Email, StringComparison.OrdinalIgnoreCase))
                SaveRemember(em, newPw);
            return true;
        }

        public static bool Refresh(out string err)
        {
            err = null;
            if (RefreshToken.Length == 0) { err = "没有 refresh_token，需要重新登录"; return false; }
            var body = Json.Serialize(new Dictionary<string, object> { { "refresh_token", RefreshToken } });
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/auth/v1/token?grant_type=refresh_token", body, false, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return false; }
            ApplyToken(ReadText(r));
            return true;
        }

        // 到期前自动续一次
        public static bool EnsureAuth(out string err)
        {
            err = null;
            if (HasToken) return true;
            if (RefreshToken.Length > 0) return Refresh(out err);
            err = "未登录";
            return false;
        }

        // ── Token 本地持久化（DPAPI，按当前用户加密）──
        public static void SaveToken(string path)
        {
            try
            {
                string plain = Email + "\n" + AccessToken + "\n" + RefreshToken + "\n" + _expiry.ToString("o");
                byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path, enc);
            }
            catch { }
        }

        public static bool LoadToken(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                byte[] dec = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                var parts = Encoding.UTF8.GetString(dec).Split('\n');
                if (parts.Length < 4) return false;
                Email = parts[0];
                AccessToken = parts[1];
                RefreshToken = parts[2];
                DateTime e;
                if (DateTime.TryParse(parts[3], null, System.Globalization.DateTimeStyles.RoundtripKind, out e))
                    _expiry = e;
                UserId = JwtSubject(AccessToken) ?? "";
                return AccessToken.Length > 0 || RefreshToken.Length > 0;
            }
            catch { return false; }
        }

        public static void Logout(string path)
        {
            AccessToken = ""; RefreshToken = ""; Email = ""; UserId = ""; _expiry = DateTime.MinValue;
            _mailMap = null; _mailAt = DateTime.MinValue;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        // ── 选手（公共读，匿名也能取）──
        public static List<PlayerRow> Players(out string err)
        {
            err = null;
            string url = CloudCfg.Url + "/rest/v1/players"
                       + "?select=slug,name,team,country,avatar_url,convars_json,typed_json,video_json"
                       + "&order=name.asc";
            var r = Send(HttpMethod.Get, url, null, true, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            try { return Json.Deserialize<List<PlayerRow>>(ReadText(r)) ?? new List<PlayerRow>(); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        public static PlayerRow Player(string slug, out string err)
        {
            err = null;
            string url = CloudCfg.Url + "/rest/v1/players?select=*&slug=eq." + Uri.EscapeDataString(slug) + "&limit=1";
            var r = Send(HttpMethod.Get, url, null, true, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            try
            {
                var list = Json.Deserialize<List<PlayerRow>>(ReadText(r));
                if (list == null || list.Count == 0) { err = "云端没有选手：" + slug; return null; }
                return list[0];
            }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // ── 收藏 ──
        public static List<string> Favorites(out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return null;
            string url = CloudCfg.Url + "/rest/v1/favorites?select=slug&order=created_at.desc";
            var r = Send(HttpMethod.Get, url, null, true, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            try
            {
                var rows = Json.Deserialize<List<Dictionary<string, object>>>(ReadText(r));
                var list = new List<string>();
                if (rows != null) foreach (var row in rows)
                {
                    object v;
                    if (row.TryGetValue("slug", out v) && v != null) list.Add(Convert.ToString(v));
                }
                return list;
            }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        public static bool AddFavorite(string slug, out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return false;
            var body = Json.Serialize(new Dictionary<string, object> { { "slug", slug } });
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/rest/v1/favorites", body, true, CloudCfg.AnonKey);
            if (r.IsSuccessStatusCode) return true;
            if ((int)r.StatusCode == 409) return true;   // 已收藏，幂等
            err = ErrorText(r);
            return false;
        }

        public static bool RemoveFavorite(string slug, out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return false;
            string url = CloudCfg.Url + "/rest/v1/favorites?slug=eq." + Uri.EscapeDataString(slug);
            var r = Send(HttpMethod.Delete, url, null, true, CloudCfg.AnonKey);
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        // ── 自定义配置组合 ──
        public static List<PresetRow> Presets(out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return null;
            string url = CloudCfg.Url + "/rest/v1/presets?select=id,name,kind,payload_json,is_public&order=created_at.desc";
            var r = Send(HttpMethod.Get, url, null, true, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            try { return Json.Deserialize<List<PresetRow>>(ReadText(r)) ?? new List<PresetRow>(); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        public static string SavePreset(string name, string kind, Dictionary<string, string> payload, out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return null;
            var body = Json.Serialize(new Dictionary<string, object>
            {
                { "name", name },
                { "kind", kind },
                { "payload_json", payload }
            });
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/rest/v1/presets", body, true, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            return Convert.ToString(ReadText(r));
        }

        // ── 服务端写入（service_role，只给 --sync-to-cloud）──
        internal static bool UpsertRow(string table, string conflictCol, Dictionary<string, object> row, out string err)
        {
            return UpsertRow(table, conflictCol, row, false, out err);
        }

        // asUser = true：用当前登录账号的 token 写（players 表只给管理员开了写策略，客户端没有 service_role）
        internal static bool UpsertRow(string table, string conflictCol, Dictionary<string, object> row, bool asUser, out string err)
        {
            err = null;
            string apikey, bearer;
            if (asUser)
            {
                // 登录账号就能写：players 已开 authenticated 写策略（INSERT/UPDATE）
                if (!EnsureAuth(out err)) return false;
                apikey = CloudCfg.AnonKey;
                bearer = AccessToken;
            }
            else
            {
                if (CloudCfg.ServiceKey.Length == 0)
                {
                    err = "缺少 service_role（放到 exe 同目录的 service.txt，或 ini 里 SUPABASE_SERVICE_KEY）";
                    return false;
                }
                apikey = CloudCfg.ServiceKey;
                bearer = CloudCfg.ServiceKey;
            }
            string url = CloudCfg.Url + "/rest/v1/" + table + "?on_conflict=" + conflictCol;
            var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("apikey", apikey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            req.Headers.Add("Prefer", "resolution=merge-duplicates");   // upsert
            req.Content = new StringContent(Json.Serialize(row), Encoding.UTF8, "application/json");
            var r = Http.SendAsync(req).GetAwaiter().GetResult();
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        public static bool SyncPlayer(ProSettings.CloudPayload p, int teamRank, int playerRank, out string err)
        {
            return SyncPlayer(p, teamRank, playerRank, false, out err);
        }

        public static bool SyncPlayer(ProSettings.CloudPayload p, int teamRank, int playerRank, bool asUser, out string err)
        {
            var row = new Dictionary<string, object>
            {
                { "slug",          p.Slug },
                { "name",          p.Name },
                { "team",          p.Team },
                { "country",       p.Country },
                { "avatar_url",    p.Avatar },
                { "real_name",     p.RealName },
                { "convars_json",  p.Convars },
                { "typed_json",    p.Types },
                { "video_json",    p.Video },
                { "video_skipped", p.VideoSkipped },
                { "team_rank",     teamRank },
                { "player_rank",   playerRank },
                { "updated_at",    DateTime.UtcNow.ToString("o") },
            };
            return UpsertRow("players", "slug", row, asUser, out err);
        }

        // 按 slug 批量取（收藏筛选用，数量小就不分页了）
        public static List<PlayerRow> PlayersBySlugs(IEnumerable<string> slugs, out string err)
        {
            err = null;
            var list = new List<string>();
            foreach (var s in slugs)
                if (!string.IsNullOrEmpty(s) && s.Trim().Length > 0) list.Add(s.Trim());
            if (list.Count == 0) return new List<PlayerRow>();

            string url = CloudCfg.Url + "/rest/v1/players"
                       + "?select=slug,name,team,country,avatar_url,real_name"
                       + "&slug=in.(" + string.Join(",", list.ToArray()) + ")"
                       + "&order=team_rank.asc,player_rank.asc,name.asc";
            var r = Send(HttpMethod.Get, url, null, true);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            try { return Json.Deserialize<List<PlayerRow>>(r.Content.ReadAsStringAsync().GetAwaiter().GetResult()) ?? new List<PlayerRow>(); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // 分页查选手：按「战队名气 → 选手名气 → 名字」排序，只取一页
        public static List<PlayerRow> PagePlayers(int offset, int limit, string q, out int total, out string err)
        {
            total = 0;
            err = null;
            if (offset < 0) offset = 0;
            if (limit <= 0 || limit > 200) limit = 20;

            string url = CloudCfg.Url + "/rest/v1/players"
                       + "?select=slug,name,team,country,avatar_url,real_name"
                       + "&order=team_rank.asc,player_rank.asc,name.asc"
                       + "&limit=" + limit + "&offset=" + offset;

            if (!string.IsNullOrEmpty(q))
            {
                string k = Uri.EscapeDataString(q.Trim());
                url += "&or=(name.ilike.*" + k + "*,team.ilike.*" + k + "*,slug.ilike.*" + k + "*)";
            }

            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("apikey", CloudCfg.AnonKey);
            req.Headers.Add("Prefer", "count=exact");
            if (HasToken) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);

            var r = Http.SendAsync(req).GetAwaiter().GetResult();
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }

            // 总数在响应头 Content-Range: 0-19/766（.NET 有时放在 content headers 里）
            try
            {
                string cr = null;
                System.Collections.Generic.IEnumerable<string> vals;
                if (r.Headers.TryGetValues("Content-Range", out vals))
                    foreach (var v in vals) { cr = v; break; }
                if (cr == null && r.Content != null &&
                    r.Content.Headers.TryGetValues("Content-Range", out vals))
                    foreach (var v in vals) { cr = v; break; }

                if (cr != null)
                {
                    int slash = cr.LastIndexOf('/');
                    if (slash >= 0) int.TryParse(cr.Substring(slash + 1), out total);
                }
            }
            catch { }

            try { return Json.Deserialize<List<PlayerRow>>(r.Content.ReadAsStringAsync().GetAwaiter().GetResult()) ?? new List<PlayerRow>(); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // 云端数据是否还在有效期内（给 --if-stale 用，避免每天无谓地全量抓 104 个页面）
        public static bool IsFresh(int days, out string err)
        {
            err = null;
            string url = CloudCfg.Url + "/rest/v1/players?select=updated_at&order=updated_at.desc&limit=1";
            var r = Send(HttpMethod.Get, url, null, true, CloudCfg.AnonKey);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return false; }
            try
            {
                var rows = Json.Deserialize<List<Dictionary<string, object>>>(ReadText(r));
                if (rows == null || rows.Count == 0) return false;
                object v;
                if (!rows[0].TryGetValue("updated_at", out v) || v == null) return false;
                DateTime t;
                if (!DateTime.TryParse(Convert.ToString(v),
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out t)) return false;
                if (t.Kind == DateTimeKind.Local) t = t.ToUniversalTime();
                return (DateTime.UtcNow - t).TotalDays < days;
            }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return false; }
        }

        // ── 管理员 ──
        // 管理员的判定跟数据库里的 public.is_admin() 保持一致：
        // 需要在 cs2opt-cloud.ini 里配 SUPABASE_ADMIN_UID（填你自己的 auth.users.id）。
        // 源码里**不写死任何 uid**，否则仓库会泄漏部署者的账号标识。
        public static string AdminUid = "";

        public static bool IsAdmin
        {
            get
            {
                if (AdminUid.Length == 0) return false;
                return string.Equals(UserId, AdminUid, StringComparison.OrdinalIgnoreCase);
            }
        }

        public sealed class AdminUser
        {
            public string id { get; set; }
            public string email { get; set; }
            public string created_at { get; set; }
        }

        public static List<AdminUser> AdminListUsers(out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return null;
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/rest/v1/rpc/admin_list_users", "{}", true);
            if (!r.IsSuccessStatusCode) { err = ErrorText(r); return null; }
            try { return Json.Deserialize<List<AdminUser>>(ReadText(r)) ?? new List<AdminUser>(); }
            catch (Exception ex) { err = "解析失败：" + ex.Message; return null; }
        }

        // 管理员用：uid → email 映射，缓存 5 分钟（列表每刷新一次都查 auth.users 太浪费）
        public static Dictionary<string, string> AdminUserEmails()
        {
            if (_mailMap != null && (DateTime.UtcNow - _mailAt).TotalMinutes < 5) return _mailMap;
            string err;
            var users = AdminListUsers(out err);
            if (users == null) return _mailMap;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in users)
                if (u != null && !string.IsNullOrEmpty(u.id)) map[u.id] = u.email ?? "";
            _mailMap = map; _mailAt = DateTime.UtcNow;
            return map;
        }

        public static bool AdminDeleteUser(string uid, out string err)
        {
            err = null;
            if (!EnsureAuth(out err)) return false;
            if (string.IsNullOrEmpty(uid)) { err = "缺少 uid"; return false; }
            var body = Json.Serialize(new Dictionary<string, object> { { "target", uid } });
            var r = Send(HttpMethod.Post, CloudCfg.Url + "/rest/v1/rpc/admin_delete_user", body, true);
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        // ── 记住密码（DPAPI，只在本机当前用户可解）──
        static string CredPath { get { return Path.Combine(Util.ExeDir, "cred.dat"); } }

        public static void SaveRemember(string email, string password)
        {
            try
            {
                string plain = email + "\n" + password;
                byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(CredPath, enc);
            }
            catch { }
        }

        public static bool LoadRemember(out string email, out string password)
        {
            email = null;
            password = null;
            try
            {
                if (!File.Exists(CredPath)) return false;
                byte[] dec = ProtectedData.Unprotect(File.ReadAllBytes(CredPath), null, DataProtectionScope.CurrentUser);
                var parts = Encoding.UTF8.GetString(dec).Split('\n');
                if (parts.Length < 2) return false;
                email = parts[0].Trim();
                password = parts[1];
                return email.Length > 0 && password.Length > 0;
            }
            catch { return false; }
        }

        public static void ClearRemember()
        {
            try { if (File.Exists(CredPath)) File.Delete(CredPath); } catch { }
        }

        // 只补字段（战队 / 国籍），不重抓选手页
        public static bool PatchPlayer(string slug, string team, string country, out string err)
        {
            err = null;
            string key = CloudCfg.ServiceKey;
            if (key.Length == 0) { err = "缺少 service_role"; return false; }

            var body = new Dictionary<string, object>();
            if (!string.IsNullOrEmpty(team)) body["team"] = team;
            if (!string.IsNullOrEmpty(country)) body["country"] = country;
            if (body.Count == 0) return true;

            string url = CloudCfg.Url + "/rest/v1/players?slug=eq." + Uri.EscapeDataString(slug);
            var req = new HttpRequestMessage(new HttpMethod("PATCH"), url);
            req.Headers.Add("apikey", key);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            req.Content = new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json");
            var r = Http.SendAsync(req).GetAwaiter().GetResult();
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        // 用用户 token 插一行（走 RLS，不需要 service_role；朋友的客户端就靠这个）
        public static bool InsertRow(string table, Dictionary<string, object> fields, out string err)
        {
            err = null;
            string url = CloudCfg.Url + "/rest/v1/" + table;
            var r = Send(HttpMethod.Post, url, Json.Serialize(fields), true);
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        // 按 id 更新一行（走用户 token，RLS 保证只能改自己的）
        public static bool UpdateRow(string table, string id, Dictionary<string, object> fields, out string err)
        {
            err = null;
            if (string.IsNullOrEmpty(id)) { err = "缺少 id"; return false; }
            string url = CloudCfg.Url + "/rest/v1/" + table + "?id=eq." + Uri.EscapeDataString(id);
            var r = Send(new HttpMethod("PATCH"), url, Json.Serialize(fields), true);
            if (r.IsSuccessStatusCode) return true;
            err = ErrorText(r);
            return false;
        }

        // ── 配置包：Storage 上传/下载，下一版接（需 multipart + 验签）──
    }
}
