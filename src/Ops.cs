// 业务层：把「定位账号 / 应用配置 / 生成命令」从 WinForms 里剥出来，
// 老界面和 WebView2 界面都调这一层，保证两条 UI 走的是同一套逻辑
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CS2Opt
{
    static class Ops
    {
        // 当前登录账号的 730\local\cfg
        public static string CfgDir(out string why)
        {
            why = null;
            var si = Steam.Locate();
            if (si.Root == null) { why = "未找到 Steam 路径，请先运行 Steam 并登录。"; return null; }

            List<string> all;
            var hits = Steam.ResolveUserdataDirs(si, out all);
            string target = hits.Count > 0 ? hits[0] : (all.Count == 1 ? all[0] : null);
            if (target == null) { why = "未定位到当前登录账号的 userdata 目录。"; return null; }

            var cfg = Path.Combine(si.Root, "userdata", target, "730", "local", "cfg");
            if (!Directory.Exists(cfg))
            {
                why = "账号 " + target + " 没有 730\\local\\cfg 目录（先用该账号进一次 CS2）。";
                return null;
            }
            return cfg;
        }

        public static string AccountText()
        {
            var si = Steam.Locate();
            if (si.Root == null) return "未检测到 Steam";
            List<string> all;
            var hits = Steam.ResolveUserdataDirs(si, out all);
            string target = hits.Count > 0 ? hits[0] : (all.Count == 1 ? all[0] : null);
            return "Steam " + si.Root + " · 账号 " + (si.AutoLoginUser ?? "?") + " · userdata " + (target ?? "?");
        }

        // 云端优先；云端不可用时回退到本地抓 prosettings（断网也能用）
        public static ProSettings.Player LoadPlayer(string slug, out string err)
        {
            err = null;
            if (CloudCfg.Load(Util.ExeDir))
            {
                var row = Cloud.Player(slug, out err);
                if (row != null) return ProSettings.FromRow(row);
                Log.W("云端取 " + slug + " 失败，回退本地抓取：" + err);
            }
            return ProSettings.FetchPlayer(slug, out err);
        }

        public sealed class ApplyOut
        {
            public bool Ok;
            public string Text = "";
            public int Changes;
            public string Error;
        }

        public static ApplyOut ApplyProfile(string slug, bool cross, bool vm, bool video)
        {
            var o = new ApplyOut();
            if (!cross && !vm && !video) { o.Error = "至少勾选一项（准心 / 持枪视角 / 视频设置）"; return o; }

            string err;
            var p = LoadPlayer(slug, out err);
            if (p == null) { o.Error = err; return o; }

            string why;
            var dir = CfgDir(out why);
            if (dir == null) { o.Error = why; return o; }

            var res = ProSettings.Apply(p, cross, vm, video, dir, slug);
            o.Ok = true;
            o.Text = res.Text.ToString();
            o.Changes = res.Changes;
            return o;
        }

        public static string Commands(string slug, bool cross, bool vm, out string err)
        {
            var p = LoadPlayer(slug, out err);
            if (p == null) return null;
            return ProSettings.BuildCfg(p, cross, vm);
        }

        // ─────────── 名气排序（战队 / 选手）───────────
        // 数字越小越靠前；team_rank 先比，再比 player_rank，最后按名字
        static readonly string[] TeamTier0 =
        {
            "Team Spirit", "Team Vitality", "FaZe Clan", "Natus Vincere", "MOUZ",
            "G2 Esports", "Falcons Esports", "Astralis", "Team Liquid", "FURIA",
        };

        static readonly string[] TeamTier1 =
        {
            "Virtus.pro", "HEROIC", "GamerLegion", "Complexity", "ENCE", "BIG",
            "Fnatic", "Ninjas in Pyjamas", "The Mongolz", "Aurora", "Eternal Fire",
            "9INE", "Cloud9", "BetBoom Team", "PARIVISION", "MIBR", "paiN Gaming",
            "Imperial Esports", "NRG", "Wildcard Gaming", "M80", "Legacy",
        };

        static readonly string[] PlayerStar =
        {
            "donk", "zywoo", "m0nesy", "s1mple", "niko", "device", "ropz", "sh1ro",
            "zont1x", "magixx", "elige", "twistzz", "b1t", "jame", "torzsi",
            "xertion", "spinx", "broky", "frozen", "karrigan", "stavn", "hunter",
            "im", "w0nderful", "aleksib", "malbsmd", "yekindar", "kscerato",
            "yuurih", "fallen", "910", "techno4k", "blitz",
        };

        public static int TeamRankOf(string team)
        {
            if (string.IsNullOrEmpty(team)) return 9;
            var t = team.Trim();
            foreach (var x in TeamTier0) if (string.Equals(x, t, StringComparison.OrdinalIgnoreCase)) return 0;
            foreach (var x in TeamTier1) if (string.Equals(x, t, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        public static int PlayerRankOf(string slug)
        {
            if (string.IsNullOrEmpty(slug)) return 999;
            var s = slug.Trim();
            for (int i = 0; i < PlayerStar.Length; i++)
                if (string.Equals(PlayerStar[i], s, StringComparison.OrdinalIgnoreCase)) return i;
            return 999;
        }

        // 分页：返回这一页的选手，total 是匹配总数
        public static List<PlayerRow> Page(int offset, int limit, string q, out int total, out string err)
        {
            total = 0;
            if (CloudCfg.Load(Util.ExeDir) && Cloud.UserId.Length == 0)
            {
                // 没登录也能读公共表，UserId 只是给 packs 用的
            }
            return Cloud.PagePlayers(offset, limit, q, out total, out err);
        }

        // ─────────── 一键优化那三步（供网页界面调用）───────────

        // 当前登录账号的 730 根目录（不是 local\cfg，是整个 730）
        public static string GameRoot730(out string why, out string account)
        {
            why = null;
            account = null;
            var si = Steam.Locate();
            if (si.Root == null) { why = "未找到 Steam 路径，请先运行 Steam 并登录。"; return null; }

            List<string> all;
            var hits = Steam.ResolveUserdataDirs(si, out all);
            string target = hits.Count > 0 ? hits[0] : (all.Count == 1 ? all[0] : null);
            if (target == null) { why = "未定位到当前登录账号的 userdata 目录。"; return null; }
            account = target;

            var root = Path.Combine(si.Root, "userdata", target, "730");
            if (!Directory.Exists(root)) { why = "账号 " + target + " 没有 730 目录（先用该账号进一次 CS2）。"; return null; }
            return root;
        }

        // 路径里任意一层叫 name（730 的工坊缓存是 local\ugc\...，不是顶层 ugc）
        static bool InDir(string rel, string name)
        {
            foreach (var p in (rel ?? "").Split('\\'))
                if (p.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string Describe730()
        {
            string why, acc;
            var root = GameRoot730(out why, out acc);
            if (root == null) return "没定位到 730：" + why;

            int n = 0;
            long bytes = 0, ugc = 0;
            try
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(root.Length).TrimStart('\\');
                    long len = 0;
                    try { len = new FileInfo(f).Length; } catch { }
                    if (InDir(rel, "ugc")) { ugc += len; continue; }
                    n++; bytes += len;
                }
            }
            catch { }

            return string.Format("账号 {0} · {1}{2}配置 {3} 个文件 {4:0.0} KB（不含 ugc 工坊缓存 {5:0.0} MB）",
                acc, root, Environment.NewLine, n, bytes / 1024.0, ugc / 1048576.0);
        }

        // 签名私钥：开发机放 .supabase\，分发包直接放 exe 同目录
        public static string ReadPrivateKey()
        {
            foreach (var p in new[]
            {
                Path.Combine(Util.ExeDir, ".supabase", "pack-private.xml"),
                Path.Combine(Util.ExeDir, "pack-private.xml"),
            })
            {
                if (!File.Exists(p)) continue;
                try { return File.ReadAllText(p).Trim(); } catch { }
            }
            return null;
        }

        // 把当前 730 打包上传（排除 ugc），版本号用时间戳，可回滚；note 是给自己看的备注
        public static bool Upload730(string note, out string info, out string err)
        {
            info = null;
            err = null;

            string why, acc;
            var root = GameRoot730(out why, out acc);
            if (root == null) { err = why; return false; }

            string priv = ReadPrivateKey();

            string ver = DateTime.Now.ToString("yyyyMMdd-HHmm");
            string tmp = Path.Combine(Path.GetTempPath(), "cs2opt-730-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                int sf; long sb;
                string sha = Pack.Build(root, tmp, new[] { "ugc" }, 64L * 1024 * 1024, out sf, out sb);

                long size = new FileInfo(tmp).Length;
                if (size > 48L * 1024 * 1024)
                {
                    err = string.Format("打包后 {0:0.0} MB，超过 Supabase 免费层单文件 50 MB 上限", size / 1048576.0);
                    return false;
                }

                string pinfo, perr;
                if (!Pack.PushZip(tmp, sha, "730", ver, note, priv, sf, sb, out pinfo, out perr))
                { err = perr; return false; }

                info = string.Format("账号 {0} 的 730 已上传{1}\r\n{2}{3}",
                    acc, string.IsNullOrEmpty(note) ? "" : "（备注：" + note + "）", pinfo,
                    priv == null ? "\r\n（这台机器没有私钥，包未签名，下载时只校验 sha256）" : "");
                return true;
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        public static bool Upload730(out string info, out string err)
        {
            return Upload730(null, out info, out err);
        }

        // 用云端 730 覆盖本地（note 为空则取最新；cleanFirst 时先清空但保留 ugc）
        public static bool Download730(string note, string version, bool cleanFirst, out string info, out string err)
        {
            info = null;
            err = null;

            try
            {
                var procs = System.Diagnostics.Process.GetProcessesByName("cs2");
                if (procs.Length > 0)
                {
                    err = "CS2 正在运行。请完全退出后再下载，否则游戏退出时会把内存里的配置写回存档。";
                    return false;
                }
            }
            catch { }

            string why, acc;
            var root = GameRoot730(out why, out acc);
            if (root == null) { err = why; return false; }

            PackMeta meta;
            byte[] bytes;
            if (!Pack.Fetch("730", note, version, out bytes, out meta, out err)) return false;

            string bk, berr;
            Backup730(root, out bk, out berr);

            try
            {
                int files; long total;
                Pack.ExtractSafe(bytes, root, cleanFirst, new[] { "ugc" }, out files, out total);

                info = string.Format("云端「{0}」{1} → 账号 {2} 的 730：{3} 个文件 {4:0.0} KB{5}",
                    string.IsNullOrEmpty(meta.note) ? meta.version : meta.note, meta.version, acc,
                    files, total / 1024.0,
                    cleanFirst ? "（已先清空，ugc 缓存保留）" : "（合并覆盖，云端没有的文件不会删）");
                if (bk != null) info += "\r\n原文件已备份到 " + bk;
                if (!string.IsNullOrEmpty(berr)) info += "\r\n（备份有告警：" + berr + "）";
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        public static bool Download730(string version, bool cleanFirst, out string info, out string err)
        {
            return Download730(null, version, cleanFirst, out info, out err);
        }

        // 备份 730（跳过 ugc），放 exe 目录的 backup\730_<时间戳>\
        static void Backup730(string root, out string bkDir, out string err)
        {
            bkDir = null;
            err = null;
            try
            {
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                bkDir = Path.Combine(Util.ExeDir, "backup", "730_" + stamp);
                Directory.CreateDirectory(bkDir);

                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(root.Length).TrimStart('\\');
                    if (InDir(rel, "ugc")) continue;

                    string dst = Path.Combine(bkDir, rel);
                    string pdir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(pdir)) Directory.CreateDirectory(pdir);
                    File.Copy(f, dst, true);
                }
            }
            catch (Exception ex) { err = ex.Message; }
        }

        public static string DefaultCfgSrc()
        {
            var p1 = Path.Combine(Util.ExeDir, "pack");
            var p2 = Path.Combine(Util.ExeDir, "cfg");
            if (Directory.Exists(p1)) return p1;
            if (Directory.Exists(p2)) return p2;
            return "";
        }

        public static string PreviewCfg(string srcDir, int scope, bool all)
        {
            return CfgTask.Preview(srcDir, all, scope);
        }

        public static string RunCfg(string srcDir, int scope, bool all, out bool ok, out int changed)
        {
            int okCount, failCount;
            var text = CfgTask.Run(srcDir, all, scope, out okCount, out failCount);
            changed = okCount;
            ok = failCount == 0 && okCount > 0;
            return (text ?? "完成") + Environment.NewLine
                 + "写入 " + okCount + " 个文件，失败 " + failCount + " 个";
        }

        public static string RunMouse(out bool ok)
        {
            var t = MouseTask.Run();
            ok = t != null && t.IndexOf("失败", StringComparison.Ordinal) < 0;
            return t;
        }

        public static string RunShader(string size, out bool ok)
        {
            uint v;
            if (string.IsNullOrEmpty(size) || size.Trim().Equals("unlimited", StringComparison.OrdinalIgnoreCase))
                v = NvTask.CACHE_UNLIMITED;
            else if (!uint.TryParse(size.Trim(), System.Globalization.NumberStyles.HexNumber,
                                    System.Globalization.CultureInfo.InvariantCulture, out v))
            {
                ok = false;
                return "无效的缓存大小：" + size + "（用 unlimited 或十六进制数，如 1000）";
            }

            bool applied;
            var t = NvTask.Run(v, out applied);
            ok = applied;
            return t + Environment.NewLine + "写入后回读一致 = " + applied;
        }

        public static string ProbeNv()
        {
            return NvTask.Probe();
        }

        // ─────────── 列表页之外的选手 ───────────
        // prosettings 的列表只收录约 100 位主力。搜不到的人可以现场抓，抓完存本地；
        // 如果这台机器配了 service_role，再顺手写进云端，别的机器也就能直接搜到。
        static readonly System.Web.Script.Serialization.JavaScriptSerializer Json =
            new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

        public static string ExtraDir
        {
            get
            {
                var d = Path.Combine(Util.ExeDir, "cache", "extra");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static PlayerRow LoadExtra(string slug)
        {
            try
            {
                var f = Path.Combine(ExtraDir, (slug ?? "").ToLowerInvariant() + ".json");
                if (!File.Exists(f)) return null;
                return Json.Deserialize<PlayerRow>(File.ReadAllText(f, Encoding.UTF8));
            }
            catch { return null; }
        }

        public static void SaveExtra(PlayerRow row)
        {
            try
            {
                var f = Path.Combine(ExtraDir, row.slug.ToLowerInvariant() + ".json");
                File.WriteAllText(f, Json.Serialize(row), Encoding.UTF8);
            }
            catch (Exception ex) { Log.W("缓存选手失败：" + ex.Message); }
        }

        public static List<PlayerRow> AllExtras()
        {
            var list = new List<PlayerRow>();
            try
            {
                foreach (var f in Directory.GetFiles(ExtraDir, "*.json"))
                {
                    try
                    {
                        var r = Json.Deserialize<PlayerRow>(File.ReadAllText(f, Encoding.UTF8));
                        if (r != null && !string.IsNullOrEmpty(r.slug)) list.Add(r);
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        // 云端 + 本地，本地同名覆盖云端（刚抓的更新）
        public static List<PlayerRow> Players(out string err)
        {
            err = null;
            List<PlayerRow> cloud = null;
            if (CloudCfg.Load(Util.ExeDir)) cloud = Cloud.Players(out err);
            if (cloud == null) { cloud = new List<PlayerRow>(); if (err == null) err = "云端不可用"; }

            var map = new Dictionary<string, PlayerRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in cloud) map[r.slug] = r;
            foreach (var r in AllExtras()) map[r.slug] = r;

            var list = new List<PlayerRow>(map.Values);
            list.Sort((a, b) => string.Compare(
                (a.name ?? a.slug) ?? "", (b.name ?? b.slug) ?? "", StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static PlayerRow LoadPlayerRow(string slug, out string err)
        {
            err = null;
            if (CloudCfg.Load(Util.ExeDir))
            {
                var r = Cloud.Player(slug, out err);
                if (r != null) return r;
            }
            var local = LoadExtra(slug);
            if (local != null) { err = null; return local; }
            if (string.IsNullOrEmpty(err)) err = "云端和本地缓存都没有这位选手：" + slug;
            return null;
        }

        public static PlayerRow ToRow(ProSettings.CloudPayload c)
        {
            var row = new PlayerRow
            {
                slug = c.Slug, name = c.Name, team = c.Team, country = c.Country,
                real_name = c.RealName, avatar_url = c.Avatar,
                video_skipped = new List<string>(c.VideoSkipped),
                convars_json = new Dictionary<string, object>(),
                typed_json = new Dictionary<string, object>(),
                video_json = new Dictionary<string, object>(),
            };
            foreach (var kv in c.Convars) row.convars_json[kv.Key] = kv.Value;
            foreach (var kv in c.Types) row.typed_json[kv.Key] = kv.Value;
            foreach (var kv in c.Video) row.video_json[kv.Key] = kv.Value;
            return row;
        }

        // 现场抓一位列表外的选手：抓 → 归一化 → 存本地 →（有 service_role 时）写云端
        // fbTeam / fbCountry：选手页没写战队时，用战队页扫出来的信息兜底
        public static PlayerRow FetchAndCache(string name, string fbTeam, string fbCountry,
                                              out string err, out bool pushed)
        {
            err = null;
            pushed = false;
            var p = ProSettings.FetchPlayer(name, out err);
            if (p == null) return null;

            var payload = ProSettings.ToCloudPayload(p);
            if (string.IsNullOrEmpty(payload.Team) && !string.IsNullOrEmpty(fbTeam)) payload.Team = fbTeam;
            if (string.IsNullOrEmpty(payload.Country) && !string.IsNullOrEmpty(fbCountry)) payload.Country = fbCountry;

            var row = ToRow(payload);
            SaveExtra(row);

            if (CloudCfg.Load(Util.ExeDir))
            {
                string e2;
                int tr = TeamRankOf(payload.Team), pr = PlayerRankOf(payload.Slug);
                if (CloudCfg.ServiceKey.Length > 0)
                {
                    if (Cloud.SyncPlayer(payload, tr, pr, out e2)) pushed = true;
                    else Log.W("抓到的 " + row.slug + " 写云端失败（已存本地）：" + e2);
                }
                else if (Cloud.HasToken || Cloud.RefreshToken.Length > 0)
                {
                    // 客户端没有 service_role：登录账号用自己 token 覆盖云端
                    if (Cloud.SyncPlayer(payload, tr, pr, true, out e2)) pushed = true;
                    else Log.W("抓到的 " + row.slug + " 推送云端失败（已存本地）：" + e2);
                }
            }
            return row;
        }

        public static PlayerRow FetchAndCache(string name, out string err, out bool pushed)
        {
            return FetchAndCache(name, null, null, out err, out pushed);
        }
    }
}
