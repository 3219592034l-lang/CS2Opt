// WebView2 宿主：本地 ui\ 目录映射成 https://app.local/，前端只发命令、所有网络和本地动作都在 C# 里做
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CS2Opt
{
    static class WebUi
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

        public static void Log(string msg)
        {
            try
            {
                File.AppendAllText(Path.Combine(Util.ExeDir, "webui.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        // 系统装了 Runtime（Evergreen），或者随包带了 WebView2Runtime\（Fixed）
        public static bool RuntimePresent()
        {
            if (Directory.Exists(Path.Combine(Util.ExeDir, "WebView2Runtime"))) return true;
            const string k1 = @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            const string k2 = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            foreach (var k in new[] { k1, k2 })
            {
                try
                {
                    using (var rk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(k))
                        if (rk != null && rk.GetValue("pv") != null) return true;
                }
                catch { }
            }
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                try
                {
                    var d = Path.Combine(root, "Microsoft", "EdgeWebView", "Application");
                    if (Directory.Exists(d) && Directory.GetDirectories(d).Length > 0) return true;
                }
                catch { }
            }
            return false;
        }

        public static WebView2 Attach(Form host, string openSlug, int startTab)
        {
            var wv = new WebView2 { Dock = DockStyle.Fill };
            _openSlug = openSlug;
            _startView = startTab;

            // 先恢复上次的登录态（过期的话下一次请求会自动 refresh）
            try
            {
                CloudCfg.Load(Util.ExeDir);
                if (Cloud.LoadToken(TokenPath))
                    Log("token  loaded  " + Cloud.Email + "  alive=" + Cloud.HasToken);
            }
            catch (Exception ex) { Log("token  load failed: " + ex.Message); }

            host.Shown += async (s, e) =>
            {
                try
                {
                    string fixedDir = Path.Combine(Util.ExeDir, "WebView2Runtime");
                    string browserExe = Directory.Exists(fixedDir) ? fixedDir : null;

                    // 管理员进程里 Chromium 沙箱起不来，必须关掉
                    var opts = new CoreWebView2EnvironmentOptions(
                        "--no-sandbox --disable-gpu-compositing --disable-features=RendererCodeIntegrity");

                    var env = await CoreWebView2Environment.CreateAsync(
                        browserExe, Path.Combine(Util.ExeDir, "webview-data"), opts);
                    Log("env ok  runtime=" + env.BrowserVersionString + "  source=" + (browserExe ?? "(evergreen)"));

                    await wv.EnsureCoreWebView2Async(env);
                    Configure(wv);
                }
                catch (Exception ex)
                {
                    Log("FAIL init  " + ex.GetType().Name + ": " + ex.Message);
                    try { wv.Visible = false; } catch { }
                }
            };

            return wv;
        }

        static string _openSlug;
        static int _startView;          // 0 = 一键优化，1 = 职业选手
        static CoreWebView2 _core;

        // 登录 token 用 DPAPI 加密后放在 exe 目录；网吧还原卡重启会丢，重登一次即可
        static readonly string TokenPath = Path.Combine(Util.ExeDir, "auth.dat");

        static void Configure(WebView2 wv)
        {
            var core = wv.CoreWebView2;
            _core = core;
            string ui = Path.Combine(Util.ExeDir, "ui");
            Directory.CreateDirectory(ui);

            core.SetVirtualHostNameToFolderMapping("app.local", ui, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            core.WebMessageReceived += (s, e) => OnMessage(core, e);

            // 只允许本站点和云端域名，任何其它导航直接取消
            string cloudHost = HostOf(CloudCfg.Url);
            core.NavigationStarting += (s, e) =>
            {
                string u = e.Uri ?? "";
                bool ok = u.StartsWith("https://app.local/", StringComparison.OrdinalIgnoreCase)
                       || u.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)
                       || (cloudHost != null && u.StartsWith(cloudHost, StringComparison.OrdinalIgnoreCase));
                if (!ok)
                {
                    e.Cancel = true;
                    Log("blocked nav  " + u);
                }
            };

            string url = "https://app.local/index.html";
            if (!string.IsNullOrEmpty(_openSlug))
                url += "?open=" + Uri.EscapeDataString(_openSlug);
            // 开发/回归：CS2OPT_SHOT=<毫秒> 让页面渲染完自己存一张 ui-shot.png
            string shotMs = Environment.GetEnvironmentVariable("CS2OPT_SHOT");
            if (!string.IsNullOrEmpty(shotMs))
                url += (url.IndexOf('?') >= 0 ? "&" : "?") + "shot=" + shotMs;
            // 本地 ui 也要绕过 WebView2 的磁盘缓存，否则改了 html 看不到效果
            url += (url.IndexOf('?') >= 0 ? "&" : "?") + "t=" + DateTime.Now.Ticks;
            core.Navigate(url);
            Log("navigate  " + url);
        }

        static string HostOf(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            try { return new Uri(url).GetLeftPart(UriPartial.Authority); } catch { return null; }
        }

        // ── JS → C# ────────────────────────────────────────
        static void OnMessage(CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs e)
        {
            Dictionary<string, object> req = null;
            try
            {
                // JS 传对象时 WebMessageAsJson 就是对象 JSON；传字符串时会被多包一层引号
                object parsed = Json.DeserializeObject(e.WebMessageAsJson);
                req = parsed as Dictionary<string, object>;
                if (req == null && parsed is string)
                    req = Json.Deserialize<Dictionary<string, object>>((string)parsed);
            }
            catch (Exception ex) { Log("bad msg: " + ex.Message); return; }
            if (req == null) { Log("bad msg: not an object"); return; }

            object idv, cmdv, argsv;
            req.TryGetValue("id", out idv);
            req.TryGetValue("cmd", out cmdv);
            req.TryGetValue("args", out argsv);
            var args = argsv as Dictionary<string, object>;
            string cmd = Convert.ToString(cmdv);

            var resp = new Dictionary<string, object> { { "id", idv }, { "cmd", cmd } };
            try
            {
                bool ok;
                var data = Handle(cmd, args, out ok);
                resp["ok"] = ok;
                if (ok) resp["data"] = data;
                else resp["error"] = data as string ?? "操作失败";
            }
            catch (Exception ex)
            {
                Log("cmd error  " + cmd + ": " + ex.Message);
                resp["ok"] = false;
                resp["error"] = ex.Message;
            }

            try
            {
                core.PostWebMessageAsJson(Json.Serialize(resp));
                if (cmd != "hello") Log("reply " + cmd + " ok=" + resp["ok"]);
            }
            catch (Exception ex) { Log("post fail: " + ex.Message); }
        }

        static string Str(Dictionary<string, object> a, string k)
        {
            object v;
            return (a != null && a.TryGetValue(k, out v) && v != null) ? Convert.ToString(v) : null;
        }

        static bool Bool(Dictionary<string, object> a, string k)
        {
            object v;
            if (a == null || !a.TryGetValue(k, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            bool r;
            return bool.TryParse(Convert.ToString(v), out r) && r;
        }

        static object Handle(string cmd, Dictionary<string, object> args, out bool ok)
        {
            ok = true;
            switch ((cmd ?? "").ToLowerInvariant())
            {
                case "hello":
                    return new Dictionary<string, object>
                    {
                        { "version", typeof(WebUi).Assembly.GetName().Version.ToString() },
                        { "exe", Util.ExeDir },
                        { "cloud", CloudCfg.Load(Util.ExeDir) ? CloudCfg.Url : "(no ini)" },
                        { "admin", Util.IsAdmin() },
                        { "steam", Ops.AccountText() },
                        { "email", Cloud.Email ?? "" },
                        { "userId", Cloud.UserId ?? "" },
                        { "authed", Cloud.HasToken },
                        { "isAdmin", Cloud.IsAdmin },
                    };

                case "login":
                {
                    string email = Str(args, "email");
                    string pw = Str(args, "password");
                    if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(pw))
                    { ok = false; return "邮箱和密码都要填"; }
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }

                    string err;
                    if (!Cloud.Login(email.Trim(), pw, out err)) { ok = false; return err; }
                    Cloud.SaveToken(TokenPath);
                    Log("login  " + Cloud.Email + "  id=" + Cloud.UserId);
                    return new Dictionary<string, object>
                    {
                        { "email", Cloud.Email }, { "userId", Cloud.UserId },
                        { "isAdmin", Cloud.IsAdmin },
                    };
                }

                case "signup":
                {
                    string email = Str(args, "email");
                    string pw = Str(args, "password");
                    string inv = Str(args, "invite");
                    if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(pw))
                    { ok = false; return "邮箱和密码都要填"; }
                    if (pw.Length < 6) { ok = false; return "密码至少 6 位"; }
                    if (string.IsNullOrEmpty(inv) || inv.Trim().Length == 0)
                    { ok = false; return "请填写邀请码"; }
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }

                    int left;
                    string invErr = Cloud.CheckInvite(inv, out left);
                    if (invErr != null) { ok = false; return invErr; }

                    string err;
                    if (!Cloud.Signup(email.Trim(), pw, inv, out err)) { ok = false; return err; }
                    Cloud.SaveToken(TokenPath);
                    Log("signup  " + Cloud.Email + "  id=" + Cloud.UserId + "  invite=" + inv.Trim());
                    return new Dictionary<string, object>
                    {
                        { "email", Cloud.Email }, { "userId", Cloud.UserId },
                        { "isAdmin", Cloud.IsAdmin },
                    };
                }

                case "savecred":
                {
                    string em = Str(args, "email");
                    string pw = Str(args, "password");
                    if (!string.IsNullOrEmpty(em) && !string.IsNullOrEmpty(pw))
                    {
                        Cloud.SaveRemember(em.Trim(), pw);
                        Log("savecred  " + em.Trim());
                    }
                    return true;
                }

                case "changepw":
                {
                    string pw = Str(args, "password");
                    if (string.IsNullOrEmpty(pw) || pw.Length < 6) { ok = false; return "密码至少 6 位"; }
                    string err;
                    if (!Cloud.ChangePassword(pw, out err)) { ok = false; return err ?? "改密码失败"; }
                    Log("changepw  " + Cloud.Email);
                    return true;
                }

                case "loadcred":
                {
                    string em, pw;
                    if (!Cloud.LoadRemember(out em, out pw)) return null;
                    return new Dictionary<string, object> { { "email", em }, { "password", pw } };
                }

                case "clearcred":
                    Cloud.ClearRemember();
                    return true;

                case "invite":
                {
                    if (!Cloud.IsAdmin) { ok = false; return "当前账号不是管理员"; }
                    string err;
                    var o = Cloud.AdminCurrentInvite(out err);
                    if (o == null && !string.IsNullOrEmpty(err)) { ok = false; return err; }
                    return o;
                }

                case "rotateinvite":
                {
                    if (!Cloud.IsAdmin) { ok = false; return "当前账号不是管理员"; }
                    string err;
                    var o = Cloud.AdminRotateInvite(500, out err);
                    if (o == null) { ok = false; return err ?? "生成邀请码失败"; }
                    object v;
                    Log("rotate invite  " + (o.TryGetValue("code", out v) ? Convert.ToString(v) : "?"));
                    return o;
                }

                case "adminusers":
                {
                    if (!Cloud.IsAdmin) { ok = false; return "当前账号不是管理员"; }
                    string err;
                    var users = Cloud.AdminListUsers(out err);
                    if (users == null) { ok = false; return err ?? "取账号失败"; }
                    var list = new List<Dictionary<string, object>>();
                    foreach (var u in users)
                        list.Add(new Dictionary<string, object>
                        {
                            { "id", u.id }, { "email", u.email }, { "created", u.created_at },
                            { "self", string.Equals(u.id, Cloud.UserId, StringComparison.OrdinalIgnoreCase) },
                        });
                    Log("adminusers  " + list.Count + " 个账号");
                    return list;
                }

                case "admindeluser":
                {
                    if (!Cloud.IsAdmin) { ok = false; return "当前账号不是管理员"; }
                    string uid = Str(args, "uid");
                    string err;
                    if (!Cloud.AdminDeleteUser(uid, out err)) { ok = false; return err ?? "删除失败"; }
                    Log("admin del user  " + uid);
                    return true;
                }

                case "logout":
                    Cloud.Logout(TokenPath);
                    Log("logout");
                    return true;

                case "favorites":
                {
                    string err;
                    var list = Cloud.Favorites(out err);
                    if (list == null) { ok = false; return err ?? "取收藏失败"; }
                    return list;
                }

                case "togglefavorite":
                {
                    string slug = Str(args, "slug");
                    if (string.IsNullOrEmpty(slug)) { ok = false; return "缺少 slug"; }
                    bool on = Bool(args, "on");
                    string err;
                    bool r = on ? Cloud.AddFavorite(slug, out err) : Cloud.RemoveFavorite(slug, out err);
                    if (!r) { ok = false; return err ?? "收藏失败"; }
                    Log("fav    " + slug + " → " + on);
                    return on;
                }

                case "sysinfo":
                    return new Dictionary<string, object>
                    {
                        { "admin", Util.IsAdmin() },
                        { "exe", Util.ExeDir },
                        { "steam", Ops.AccountText() },
                        { "defaultSrc", Ops.DefaultCfgSrc() },
                        { "view", _startView },
                    };

                case "p730info":
                    return Ops.Describe730();

                case "p730upload":
                {
                    string note = Str(args, "note");
                    Log("730 upload 开始" + (string.IsNullOrEmpty(note) ? "" : "  note=" + note));
                    string info, err;
                    if (!Ops.Upload730(note, out info, out err)) { ok = false; return err; }
                    Log("730 upload  ok");
                    return new Dictionary<string, object> { { "text", info } };
                }

                case "p730download":
                {
                    bool clean = Bool(args, "clean");
                    string note = Str(args, "note");
                    string ver = Str(args, "version");
                    Log("730 download  note=" + (string.IsNullOrEmpty(note) ? "(latest)" : note) + " clean=" + clean);
                    string info, err;
                    if (!Ops.Download730(note, ver, clean, out info, out err)) { ok = false; return err; }
                    Log("730 download  ok");
                    return new Dictionary<string, object> { { "text", info } };
                }

                case "pickfolder":
                {
                    string cur = Str(args, "current");
                    using (var d = new FolderBrowserDialog())
                    {
                        d.Description = "选择配置来源文件夹（带 local\\ 的包会覆盖整个 730）";
                        if (!string.IsNullOrEmpty(cur) && Directory.Exists(cur)) d.SelectedPath = cur;
                        if (d.ShowDialog() != DialogResult.OK) return null;
                        return d.SelectedPath;
                    }
                }

                case "run":
                {
                    string kind = Str(args, "kind");
                    var res = new Dictionary<string, object>();
                    bool rok = true;

                    switch ((kind ?? "").ToLowerInvariant())
                    {
                        case "cfg":
                        {
                            string src = Str(args, "src");
                            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
                            { ok = false; return "配置来源目录不存在：" + src; }
                            int scope = 0;
                            int.TryParse(Str(args, "scope"), out scope);
                            int changed;
                            var t = Ops.RunCfg(src, scope, Bool(args, "all"), out rok, out changed);
                            res["text"] = t; res["changed"] = changed;
                            Log(string.Format("run cfg  {0} scope={1} all={2} → {3} 个文件", src, scope, Bool(args, "all"), changed));
                            break;
                        }
                        case "mouse":
                        {
                            var t = Ops.RunMouse(out rok);
                            res["text"] = t;
                            Log("run mouse  ok=" + rok);
                            break;
                        }
                        case "shader":
                        {
                            var t = Ops.RunShader(Str(args, "size"), out rok);
                            res["text"] = t;
                            Log("run shader  ok=" + rok);
                            break;
                        }
                        case "probe":
                        {
                            res["text"] = Ops.ProbeNv();
                            break;
                        }
                        case "preview":
                        {
                            string src = Str(args, "src");
                            int scope = 0;
                            int.TryParse(Str(args, "scope"), out scope);
                            res["text"] = Ops.PreviewCfg(src, scope, Bool(args, "all"));
                            break;
                        }
                        default:
                            ok = false;
                            return "未知任务：" + kind;
                    }

                    res["ok"] = rok;
                    return res;
                }

                case "packlist":
                {
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }
                    string err;
                    bool all = Bool(args, "all") && Cloud.IsAdmin;
                    var list = Pack.List(all, out err);
                    if (list == null) { ok = false; return err ?? "取列表失败"; }
                    var rows = new List<Dictionary<string, object>>();
                    var mails = all ? Cloud.AdminUserEmails() : null;   // 管理员：uid → 邮箱，标明谁传的
                    foreach (var m in list)
                    {
                        string mail = "";
                        if (mails != null && !string.IsNullOrEmpty(m.user_id)) mails.TryGetValue(m.user_id, out mail);
                        rows.Add(new Dictionary<string, object>
                        {
                            { "id", m.id }, { "user", m.user_id ?? "" }, { "email", mail ?? "" },
                            { "name", m.name }, { "version", m.version },
                            { "note", m.note ?? "" },
                            { "size", m.size_bytes }, { "created", m.created_at },
                            { "sha", m.sha256 }, { "path", m.storage_path },
                        });
                    }
                    Log("packlist  " + rows.Count + " 个");
                    return rows;
                }

                case "packpull":
                {
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }
                    string name = Str(args, "name");
                    string ver = Str(args, "version");
                    if (string.IsNullOrEmpty(name)) { ok = false; return "缺少 name"; }

                    // 不在程序目录留副本：解压到临时目录，用完 temp 自己会清
                    string outDir = Str(args, "out");
                    if (string.IsNullOrEmpty(outDir))
                        outDir = Path.Combine(Path.GetTempPath(), "cs2opt-packs",
                                              name + "-" + (ver ?? "v1"));

                    string err, info;
                    if (!Pack.Pull(name, Str(args, "note"), ver, outDir, out info, out err))
                    { ok = false; return err ?? "拉取失败"; }

                    Log("packpull  " + info);
                    return new Dictionary<string, object> { { "text", info }, { "dir", outDir } };
                }

                case "packdelete":
                {
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }
                    string id = Str(args, "id");
                    string path = Str(args, "path");
                    if (string.IsNullOrEmpty(id)) { ok = false; return "缺少 id"; }

                    string err;
                    if (!Cloud.DeletePack(id, path, out err)) { ok = false; return err ?? "删除失败"; }
                    Log("packdelete  " + id);
                    return true;
                }

                case "packpush":
                {
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }
                    string src = Str(args, "src");
                    if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
                    { ok = false; return "源目录不存在：" + src; }

                    string name = Str(args, "name");
                    if (string.IsNullOrEmpty(name))
                        name = new DirectoryInfo(src.TrimEnd('\\')).Name;
                    string ver = Str(args, "version");
                    if (string.IsNullOrEmpty(ver)) ver = "v1";

                    string priv = Ops.ReadPrivateKey();

                    string note2 = Str(args, "note");
                    string err, info;
                    if (!Pack.Push(src, name, ver, note2, priv, 64L * 1024 * 1024, out info, out err))
                    { ok = false; return err ?? "推送失败"; }

                    Log("packpush  " + info);
                    return new Dictionary<string, object> { { "text", info } };
                }

                case "players":
                {
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }

                    string err;
                    string favs = Str(args, "favs");
                    List<PlayerRow> rows;

                    if (!string.IsNullOrEmpty(favs))
                    {
                        // 收藏筛选：按 slug 批量取，数量小不分页
                        rows = Cloud.PlayersBySlugs(favs.Split(','), out err);
                        if (rows == null) { ok = false; return err ?? "取收藏失败"; }
                        int ftot = rows.Count;
                        Log("players  favs=" + ftot + " 位");
                        var flist = new List<Dictionary<string, object>>();
                        foreach (var r in rows)
                            flist.Add(new Dictionary<string, object>
                            {
                                { "slug", r.slug }, { "name", r.name }, { "team", r.team },
                                { "country", r.country }, { "avatar", r.avatar_url }, { "real", r.real_name },
                            });
                        return new Dictionary<string, object>
                        { { "total", ftot }, { "offset", 0 }, { "rows", flist } };
                    }

                    int offset = 0, limit = 20;
                    int.TryParse(Str(args, "offset"), out offset);
                    int.TryParse(Str(args, "limit"), out limit);
                    string q = Str(args, "q");

                    int total;
                    rows = Ops.Page(offset, limit, q, out total, out err);
                    if (rows == null) { ok = false; return err ?? "取选手失败"; }

                    var page = new List<Dictionary<string, object>>();
                    foreach (var r in rows)
                        page.Add(new Dictionary<string, object>
                        {
                            { "slug", r.slug }, { "name", r.name }, { "team", r.team },
                            { "country", r.country }, { "avatar", r.avatar_url }, { "real", r.real_name },
                        });

                    Log("players  offset=" + offset + " limit=" + limit
                        + (string.IsNullOrEmpty(q) ? "" : " q=" + q) + " → " + page.Count + "/" + total);
                    return new Dictionary<string, object>
                    { { "total", total }, { "offset", offset }, { "rows", page } };
                }

                case "fetchplayer":
                {
                    string name = Str(args, "name");
                    if (string.IsNullOrEmpty(name)) { ok = false; return "缺少 name"; }
                    name = name.Trim();
                    if (System.Text.RegularExpressions.Regex.IsMatch(name, @"[\s/\\]"))
                    { ok = false; return "选手名里有空格或斜杠，换个写法（例：rain）"; }

                    Log("fetch  " + name + " 开始");
                    string err;
                    bool pushed;
                    var row = Ops.FetchAndCache(name, out err, out pushed);
                    if (row == null) { ok = false; return err; }

                    Log("fetch  " + row.slug + " 成功  pushed=" + pushed);
                    return new Dictionary<string, object>
                    {
                        { "slug", row.slug }, { "name", row.name }, { "team", row.team },
                        { "country", row.country }, { "avatar", row.avatar_url }, { "real", row.real_name },
                        { "pushed", pushed },
                    };
                }

                case "player":
                {
                    string slug = Str(args, "slug");
                    if (string.IsNullOrEmpty(slug)) { ok = false; return "缺少 slug"; }
                    if (!CloudCfg.Load(Util.ExeDir)) { ok = false; return "读不到 cs2opt-cloud.ini"; }
                    string err;
                    var row = Ops.LoadPlayerRow(slug, out err);
                    if (row == null) { ok = false; return err; }
                    var p = ProSettings.FromRow(row);

                    // 按 prosettings 页面的顺序和叫法排版
                    var cx = new List<Dictionary<string, object>>();
                    AddRow(cx, p.Crosshair, "cl_crosshairstyle", "Style");
                    AddRow(cx, p.Crosshair, "cl_crosshair_recoil", "Follow Recoil", true);
                    AddRow(cx, p.Crosshair, "cl_crosshairdot", "Dot", true);
                    AddRow(cx, p.Crosshair, "cl_crosshair_length", "Length (px)");
                    AddRow(cx, p.Crosshair, "cl_crosshair_thickness", "Thickness (px)");
                    AddRow(cx, p.Crosshair, "cl_crosshair_gap", "Gap (px)");
                    AddRow(cx, p.Crosshair, "cl_crosshair_drawoutline", "Outline", true);
                    AddRow(cx, p.Crosshair, "cl_crosshaircolor_r", "Red");
                    AddRow(cx, p.Crosshair, "cl_crosshaircolor_g", "Green");
                    AddRow(cx, p.Crosshair, "cl_crosshaircolor_b", "Blue");
                    AddRow(cx, p.Crosshair, "cl_crosshaircolor_a", "Opacity");
                    AddRow(cx, p.Crosshair, "cl_crosshair_t", "T Style", true);
                    AddRow(cx, p.Crosshair, "cl_crosshair_sniper_width", "Sniper Width");
                    AddRow(cx, p.Crosshair, "cl_ironsight_usecrosshaircolor", "Use Crosshair Color for Scope Dot", true);
                    AddRow(cx, p.Crosshair, "cl_ironsight_dot_scale", "Scope Dot Scale");

                    var vm = new List<Dictionary<string, object>>();
                    AddRow(vm, p.Viewmodel, "viewmodel_fov", "FOV");
                    AddRow(vm, p.Viewmodel, "viewmodel_offset_x", "Offset X");
                    AddRow(vm, p.Viewmodel, "viewmodel_offset_y", "Offset Y");
                    AddRow(vm, p.Viewmodel, "viewmodel_offset_z", "Offset Z");

                    var all = new List<Dictionary<string, object>>();
                    foreach (var kv in Sorted(p.Crosshair))
                        all.Add(new Dictionary<string, object> { { "k", kv.Key }, { "v", kv.Value } });
                    foreach (var kv in Sorted(p.Viewmodel))
                        all.Add(new Dictionary<string, object> { { "k", kv.Key }, { "v", kv.Value }, { "g", "vm" } });
                    foreach (var kv in Sorted(p.Bob))
                        all.Add(new Dictionary<string, object> { { "k", kv.Key }, { "v", kv.Value }, { "g", "bob" } });

                    var video = new List<Dictionary<string, object>>();
                    if (p.VideoKv != null)
                        foreach (var kv in Sorted(p.VideoKv))
                            video.Add(new Dictionary<string, object> { { "k", kv.Key }, { "v", kv.Value } });

                    return new Dictionary<string, object>
                    {
                        { "slug", row.slug }, { "name", row.name }, { "team", row.team },
                        { "country", row.country }, { "avatar", row.avatar_url }, { "real", row.real_name },
                        { "crosshair", cx }, { "viewmodel", vm },
                        { "code", CrosshairCode.Encode(p.Crosshair) },
                        { "vmcmd", CrosshairCode.ViewmodelCommand(p.Viewmodel) ?? "" },
                        { "convars", all }, { "video", video },
                        { "skipped", p.VideoSkipped ?? new List<string>() },
                    };
                }

                case "apply":
                {
                    string slug = Str(args, "slug");
                    if (string.IsNullOrEmpty(slug)) { ok = false; return "缺少 slug"; }
                    var r = Ops.ApplyProfile(slug, Bool(args, "cross"), Bool(args, "vm"), Bool(args, "video"));
                    if (!r.Ok) { ok = false; return r.Error; }
                    Log("apply  " + slug + "  changes=" + r.Changes);
                    return new Dictionary<string, object> { { "text", r.Text }, { "changes", r.Changes } };
                }

                case "copy":
                {
                    string text = Str(args, "text");
                    if (string.IsNullOrEmpty(text)) { ok = false; return "没有要复制的内容"; }
                    try { Clipboard.SetText(text); }
                    catch (Exception ex) { ok = false; return "复制到剪贴板失败：" + ex.Message; }
                    Log("copy  " + text.Length + " chars");
                    return new Dictionary<string, object> { { "chars", text.Length } };
                }

                case "capture":
                {
                    // 用 WebView2 自己的能力截内容图，不依赖窗口是否在前台
                    string path = Path.Combine(Util.ExeDir, Str(args, "out") ?? "ui-shot.png");
                    var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
                    _core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs)
                        .ContinueWith(t =>
                        {
                            try { fs.Close(); } catch { }
                            Log("capture  " + (t.Exception == null ? "ok " + path : t.Exception.Message));
                        });
                    return true;
                }

                case "diag":
                    Log("diag  " + Json.Serialize(args ?? new Dictionary<string, object>()));
                    return true;

                case "steam":
                    return Ops.AccountText();

                default:
                    ok = false;
                    return "未知命令：" + cmd;
            }
        }

        static void AddRow(List<Dictionary<string, object>> dst, IDictionary<string, string> src,
                           string key, string label, bool asBool = false)
        {
            string v;
            if (!src.TryGetValue(key, out v) || v == null) return;
            dst.Add(new Dictionary<string, object>
            {
                { "label", label }, { "key", key }, { "value", asBool ? YesNo(v) : v },
            });
        }

        static string YesNo(string v)
        {
            var s = (v ?? "").Trim().ToLowerInvariant();
            if (s == "yes" || s == "true" || s == "1") return "Yes";
            if (s == "no" || s == "false" || s == "0") return "No";
            return v;
        }

        static List<KeyValuePair<string, string>> Sorted(IDictionary<string, string> d)
        {
            var l = new List<KeyValuePair<string, string>>(d);
            l.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return l;
        }
    }
}
