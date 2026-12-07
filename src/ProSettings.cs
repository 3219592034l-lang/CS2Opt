// 职业选手设置：从 prosettings.net 抓取 crosshair / viewmodel / video，并应用到本机 CS2
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CS2Opt
{
    static class ProSettings
    {
        const string Base = "https://prosettings.net";
        const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

        public static string CacheDir
        {
            get
            {
                var d = Path.Combine(Util.ExeDir, "cache");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        // ─────────── HTTP ───────────
        // 先直连（网吧/家用直通最稳），失败再走系统代理；两者都失败才报错
        internal static string Get(string url)
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls;
            }
            catch { }

            Exception last = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    if (attempt == 0) req.Proxy = null;   // 直连
                    req.UserAgent = Ua;
                    req.Accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
                    req.Headers.Add("Accept-Language", "en-US,en;q=0.9");
                    req.Timeout = 16000;
                    req.ReadWriteTimeout = 16000;
                    req.AllowAutoRedirect = true;
                    req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var st = resp.GetResponseStream())
                    using (var sr = new StreamReader(st, Encoding.UTF8))
                        return sr.ReadToEnd();
                }
                catch (Exception ex)
                {
                    last = ex;
                    Log.W(string.Format("{0}（{1}）：{2}", attempt == 0 ? "直连失败，改用系统代理" : "代理也失败", url, ex.Message));
                }
            }
            throw last;
        }

        // ─────────── 选手列表（带缓存） ───────────
        // prosettings 自己的菜单/页面里存在错误拼写的 slug，这里统一纠正到真实选手页
        static readonly Dictionary<string, string> SlugAlias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "dev1ce", "device" },   // 菜单里写成了 dev1ce，实际只有 device
        };

        static string CanonicalSlug(string slug)
        {
            if (string.IsNullOrWhiteSpace(slug)) return slug;
            string v;
            return SlugAlias.TryGetValue(slug.Trim(), out v) ? v : slug.Trim();
        }

        public sealed class PlayerEntry
        {
            public string Slug;
            public string Team;
            public bool IsDirect;   // 不在列表里，选中后按 slug 直接抓选手页

            public override string ToString()
            {
                if (IsDirect) return "＋ 抓取 " + Slug + "（不在列表，点此直接获取）";
                return string.IsNullOrEmpty(Team) ? Slug : Slug + "  ·  " + Team;
            }
        }

        // 从缓存里删掉一条（页面根本没有 CS2 数据的条目，多半是别的项目的选手）
        public static void RemoveFromCache(string slug)
        {
            slug = CanonicalSlug(slug);
            try
            {
                var f = Path.Combine(CacheDir, "players_cs2.txt");
                if (!File.Exists(f)) return;
                var lines = new List<string>();
                bool removed = false;
                foreach (var line in File.ReadAllLines(f, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length > 0 && p[0].Trim().Equals(slug, StringComparison.OrdinalIgnoreCase)) { removed = true; continue; }
                    lines.Add(line);
                }
                if (removed)
                {
                    File.WriteAllLines(f, lines.ToArray(), Encoding.UTF8);
                    Log.INFO("从列表移除无 CS2 数据的条目：" + slug);
                }
            }
            catch { }
        }

        // 抓到列表里没有的选手后写回缓存，下次就在列表里了；已有但战队为空也会补上
        public static void AddToCache(string slug, string team)
        {
            slug = CanonicalSlug(slug);
            try
            {
                var f = Path.Combine(CacheDir, "players_cs2.txt");
                var lines = File.Exists(f) ? new List<string>(File.ReadAllLines(f, Encoding.UTF8)) : new List<string>();
                int idx = -1;
                for (int i = 0; i < lines.Count; i++)
                {
                    var p = lines[i].Split('\t');
                    if (p.Length > 0 && p[0].Trim().Equals(slug, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                }
                if (idx >= 0)
                {
                    var parts = lines[idx].Split('\t');
                    var old = parts.Length > 1 ? parts[1].Trim() : "";
                    if (string.IsNullOrEmpty(team) || old == team) return;
                    lines[idx] = slug + "\t" + team;
                    Log.OK("缓存补全战队：" + slug + " → " + team);
                }
                else
                {
                    lines.Add(slug + "\t" + (team ?? ""));
                    Log.OK("已把 " + slug + "（" + (team ?? "未知战队") + "）写入选手列表缓存");
                }
                File.WriteAllLines(f, lines.ToArray(), Encoding.UTF8);
            }
            catch (Exception ex) { Log.W("写选手缓存失败：" + ex.Message); }
        }

        public static List<PlayerEntry> GetPlayerList(out string source)
        {
            var cache = Path.Combine(CacheDir, "players_cs2.txt");
            List<PlayerEntry> list = null;
            source = "缓存";
            try
            {
                var html = Get(Base + "/lists/cs2/");
                list = ExtractPlayers(html);
                if (list.Count > 0)
                {
                    var lines = new List<string>();
                    foreach (var e in list)
                        lines.Add(e.Slug + "\t" + (e.Team ?? ""));
                    File.WriteAllLines(cache, lines.ToArray(), Encoding.UTF8);
                    source = "在线（prosettings.net）";
                }
            }
            catch (Exception ex)
            {
                Log.W("抓取选手列表失败：" + ex.Message);
            }
            if (list == null || list.Count == 0)
            {
                if (!File.Exists(cache))
                {
                    source = "无";
                    return new List<PlayerEntry>();
                }
                var merged = new Dictionary<string, PlayerEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(cache, Encoding.UTF8))
                {
                    if (line.Trim().Length == 0) continue;
                    var parts = line.Split('\t');
                    var slug = CanonicalSlug(parts[0]);
                    if (string.IsNullOrEmpty(slug)) continue;
                    var team = parts.Length > 1 ? parts[1].Trim() : "";
                    PlayerEntry cur;
                    if (merged.TryGetValue(slug, out cur))
                    {
                        if (string.IsNullOrEmpty(cur.Team) && !string.IsNullOrEmpty(team)) cur.Team = team;
                    }
                    else merged[slug] = new PlayerEntry { Slug = slug, Team = team };
                }
                list = new List<PlayerEntry>(merged.Values);
                source = "本地缓存（网络不可用）";
            }
            list.Sort((a, b) => string.Compare(a.Slug, b.Slug, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        // 列表页正文是表格：一行 = 战队链接 + 选手链接，一次请求拿到 slug↔战队 映射
        static List<PlayerEntry> ExtractPlayers(string html)
        {
            var list = new List<PlayerEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var seg in Regex.Split(html, "<tr[ >]"))
            {
                if (seg.IndexOf("<td", StringComparison.OrdinalIgnoreCase) < 0) continue;   // 排除菜单等非表格块
                var ms = Regex.Match(seg, "prosettings\\.net/players/([A-Za-z0-9_\\.\\-]+)/");
                if (!ms.Success) continue;
                var slug = CanonicalSlug(ms.Groups[1].Value);
                if (slug.Equals("page", StringComparison.OrdinalIgnoreCase) || !seen.Add(slug)) continue;

                var team = "";
                var mt = Regex.Match(seg, "prosettings\\.net/teams/([A-Za-z0-9_\\.\\-]+)/");
                if (mt.Success)
                {
                    var alt = Regex.Match(seg, "alt=\"([^\"]+)\"");
                    team = alt.Success ? WebUtility.HtmlDecode(alt.Groups[1].Value).Trim() : PrettyTeam(mt.Groups[1].Value);
                }
                list.Add(new PlayerEntry { Slug = slug, Team = team });
            }

            // 兜底：页面结构变了就退回全局扫描（只有 slug，没有战队）
            if (list.Count == 0)
            {
                foreach (Match m in Regex.Matches(html, "prosettings\\.net/players/([A-Za-z0-9_\\.\\-]+)/"))
                {
                    var s = CanonicalSlug(m.Groups[1].Value);
                    if (!s.Equals("page", StringComparison.OrdinalIgnoreCase) && seen.Add(s))
                        list.Add(new PlayerEntry { Slug = s, Team = "" });
                }
            }
            else
            {
                // 补齐只在菜单/推荐位出现的选手（表格里没有，所以没有战队），避免搜不到
                foreach (Match m in Regex.Matches(html, "prosettings\\.net/players/([A-Za-z0-9_\\.\\-]+)/"))
                {
                    var s = CanonicalSlug(m.Groups[1].Value);
                    if (!s.Equals("page", StringComparison.OrdinalIgnoreCase) && seen.Add(s))
                        list.Add(new PlayerEntry { Slug = s, Team = "" });
                }
            }
            return list;
        }

        static string PrettyTeam(string slug)
        {
            var parts = slug.Split('-');
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length > 0)
                    parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1);
            return string.Join(" ", parts);
        }

        // ─────────── 选手数据 ───────────
        public sealed class Player
        {
            public string Slug;
            public string Team;
            public string Updated;
            public string Html;   // 原始页面，上云时用来提取头像 / 国旗 / 真名
            public Dictionary<string, string> VideoKv;        // 云端已映射好的 cs2_video.txt 键值
            public List<string> VideoSkipped;                 // 云端记录的未映射项
            public readonly Dictionary<string, string> Crosshair = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Viewmodel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Bob = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Video = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public static Player FetchPlayer(string slug, out string err)
        {
            err = null;
            slug = (slug ?? "").Trim().Trim('/');
            if (slug.Length == 0) { err = "选手名不能为空"; return null; }
            if (!Regex.IsMatch(slug, "^[A-Za-z0-9_\\-\\.]+$")) { err = "选手名含非法字符：" + slug; return null; }
            slug = CanonicalSlug(slug);

            var cacheFile = Path.Combine(CacheDir, "player_" + slug.ToLowerInvariant() + ".html");
            string html = null;
            try
            {
                html = Get(Base + "/players/" + slug + "/");
                File.WriteAllText(cacheFile, html, Encoding.UTF8);
                Log.OK("已从 prosettings.net 获取 " + slug);
            }
            catch (Exception ex)
            {
                Log.W("抓取 " + slug + " 失败：" + ex.Message);
                if (File.Exists(cacheFile))
                {
                    html = File.ReadAllText(cacheFile, Encoding.UTF8);
                    Log.INFO("使用本地缓存页：" + cacheFile);
                }
                else
                {
                    err = DescribeNetError(ex);
                    return null;
                }
            }

            var p = new Player { Slug = slug, Html = html };
            Merge(p.Crosshair, SectionFields(html, "cs2_crosshair"));
            Merge(p.Viewmodel, SectionFields(html, "cs2_viewmodel"));
            Merge(p.Bob, SectionFields(html, "cs2_bob"));
            Merge(p.Video, SectionFields(html, "cs2_video_settings"));
            Merge(p.Video, SectionFields(html, "advanced_video"));
            NormalizeCrosshair(p.Crosshair, slug);

            var tm = Regex.Match(html, "<meta name=\"description\" content=\"([^\"]{0,200}?)\\s+" + Regex.Escape(slug) + "\\s");
            if (tm.Success) p.Team = WebUtility.HtmlDecode(tm.Groups[1].Value).Trim();
            if (string.IsNullOrEmpty(p.Team))
            {
                var t2 = Regex.Match(html, "class=\"player-team[^\"]*\"[^>]*>\\s*([^<]{2,40})<");
                if (t2.Success) p.Team = WebUtility.HtmlDecode(t2.Groups[1].Value).Trim();
            }
            var um = Regex.Match(html, "Last updated[:\\s]*<[^>]*>?\\s*([A-Za-z]{3,9}\\s+\\d{1,2},\\s+\\d{4})");
            if (um.Success) p.Updated = um.Groups[1].Value;

            if (p.Crosshair.Count == 0 && p.Viewmodel.Count == 0 && p.Video.Count == 0)
            {
                err = "页面里没解析到设置数据（选手不存在，或页面结构已变）。";
                return null;
            }
            return p;
        }

        static void Merge(Dictionary<string, string> dst, Dictionary<string, string> src)
        {
            foreach (var kv in src) dst[kv.Key] = kv.Value;
        }

        // 把 HTTP 层错误翻译成人话：限流和断网的处理方式完全不同
        static string DescribeNetError(Exception ex)
        {
            var we = ex as WebException;
            if (we != null)
            {
                var resp = we.Response as HttpWebResponse;
                if (resp != null)
                {
                    int code = (int)resp.StatusCode;
                    if (code == 403 || code == 429)
                        return "prosettings.net 返回 " + code + "，请求过于频繁被限流。\r\n" +
                               "等 1~2 分钟再试，或直接刷新列表（列表有缓存，不会丢）。";
                    return "prosettings.net 返回 " + code + " " + resp.StatusDescription + "。";
                }
                if (we.Status == WebExceptionStatus.Timeout)
                    return "访问 prosettings.net 超时。\r\n网吧多机共用出口 IP 时容易触发，稍后重试或改用缓存页。";
                if (we.Status == WebExceptionStatus.NameResolutionFailure || we.Status == WebExceptionStatus.ConnectFailure)
                    return "连不上 prosettings.net（DNS 或网络不通）。\r\n请检查这台机器的外网访问。";
            }
            return "无法访问 prosettings.net（" + ex.Message + "）。\r\n请检查网络，或先在有网的机器上抓取后拷贝 cache 目录。";
        }

        // ── CS2 更新后废弃的准星 convar 归一化 ──
        // prosettings 上部分选手（如 broky）的页面仍是 CS:GO 旧键名，直接写进存档等于没改
        static readonly Dictionary<string, string> CrosshairAlias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "cl_crosshairsize",       "cl_crosshair_length" },
            { "cl_crosshairthickness",  "cl_crosshair_thickness" },
            { "cl_crosshairgap",        "cl_crosshair_gap" },
            { "cl_crosshairalpha",      "cl_crosshaircolor_a" },
        };

        // 没有 CS2 对应项的旧键，直接丢弃
        static readonly HashSet<string> CrosshairDrop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cl_crosshairusealpha", "cl_crosshairgap_useweaponvalue", "cl_fixedcrosshairgap",
        };

        // 旧页面的索引色（cl_crosshaircolor = Red/Green/…），仅在缺 RGB 时兜底
        static readonly Dictionary<string, int[]> CrosshairColorTable = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Red", new[]{255,0,0} }, { "Green", new[]{0,255,0} }, { "Blue", new[]{0,0,255} },
            { "Yellow", new[]{255,255,0} }, { "Cyan", new[]{0,255,255} },
            { "Purple", new[]{128,0,255} }, { "Pink", new[]{255,0,255} }, { "White", new[]{255,255,255} },
        };

        static void NormalizeCrosshair(Dictionary<string, string> c, string slug)
        {
            // 1) 索引色 → RGB（页面同时给了 RGB 就以 RGB 为准）
            string col;
            if (c.TryGetValue("cl_crosshaircolor", out col))
            {
                int[] rgb;
                if (!c.ContainsKey("cl_crosshaircolor_r") && CrosshairColorTable.TryGetValue((col ?? "").Trim(), out rgb))
                {
                    c["cl_crosshaircolor_r"] = rgb[0].ToString();
                    c["cl_crosshaircolor_g"] = rgb[1].ToString();
                    c["cl_crosshaircolor_b"] = rgb[2].ToString();
                    Log.INFO(slug + "：旧索引色 " + col + " → RGB " + rgb[0] + "," + rgb[1] + "," + rgb[2]);
                }
                c.Remove("cl_crosshaircolor");
            }

            // 2) 旧键改名（新键已存在则丢弃旧值）
            foreach (var kv in CrosshairAlias)
            {
                string v;
                if (!c.TryGetValue(kv.Key, out v)) continue;
                if (!c.ContainsKey(kv.Value))
                {
                    c[kv.Value] = v;
                    Log.INFO(slug + "：旧键 " + kv.Key + " → 新键 " + kv.Value + "（CS2 已废弃旧名）");
                }
                c.Remove(kv.Key);
            }

            // 3) 无对应项的旧键丢弃
            foreach (var k in CrosshairDrop)
                if (c.Remove(k)) Log.INFO(slug + "：丢弃无 CS2 对应项的旧 convar " + k);
        }

        // 从指定 <section id="..."> 里抽 data-field="convar" ... <td>值</td>
        static Dictionary<string, string> SectionFields(string html, string id)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tag = "<section id=\"" + id + "\"";
            int s = html.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
            if (s < 0)
            {
                tag = "<section id='" + id + "'";
                s = html.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
            }
            if (s < 0) return d;
            int e = html.IndexOf("</section>", s, StringComparison.OrdinalIgnoreCase);
            if (e < 0) e = html.Length;
            var seg = html.Substring(s, e - s);
            foreach (Match m in Regex.Matches(seg, "data-field=\"([^\"]+)\"[^>]*>\\s*<th>[^<]*</th>\\s*<td>([^<]*)</td>"))
            {
                var k = m.Groups[1].Value.Trim();
                var v = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
                if (k.Length > 0) d[k] = v;
            }
            return d;
        }

        // ─────────── 值归一化 ───────────
        // 文字档位 → 数字（CS2 的 cl_crosshairstyle：0 Default / 1 Default static / 2 Classic
        // / 3 Classic dynamic / 4 Classic static；"Static Cross"=4 已用 donk 官方 config zip 交叉验证）
        static readonly Dictionary<string, string> StyleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Default", "0" }, { "Default Dynamic", "0" },
            { "Default Static", "1" },
            { "Classic", "2" },
            { "Classic Dynamic", "3" }, { "Dynamic Cross", "3" },
            { "Classic Static", "4" }, { "Static Cross", "4" },
        };

        // convar 命令里用 0/1；vcfg 文件里布尔用 true/false
        static string CmdVal(string key, string raw)
        {
            var s = (raw ?? "").Trim();
            string m;
            if (key.Equals("cl_crosshairstyle", StringComparison.OrdinalIgnoreCase) && StyleMap.TryGetValue(s, out m)) return m;
            if (IsTrue(s)) return "1";
            if (IsFalse(s)) return "0";
            return s;
        }

        static string VcfgVal(string key, string raw, bool forceNumeric)
        {
            var s = (raw ?? "").Trim();
            string m;
            if (key.Equals("cl_crosshairstyle", StringComparison.OrdinalIgnoreCase) && StyleMap.TryGetValue(s, out m)) return m;
            // 该 convar 在原存档里是数字（如 cl_crosshair_drawoutline=2）就写数字，
            // 写成 "true" 会被数值型 convar 解析成 0，类型必须跟存档一致
            if (IsTrue(s)) return forceNumeric ? "1" : "true";
            if (IsFalse(s)) return forceNumeric ? "0" : "false";
            return s;
        }

        static string VcfgVal(string key, string raw)
        {
            return VcfgVal(key, raw, false);
        }

        // 读现有 KV 文件的键值（用来判断某个 convar 原本是数字还是布尔）
        static Dictionary<string, string> ParseKv(string path)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var m = Regex.Match(line, "^[ \\t]*\"([^\"]+)\"[ \\t]+\"([^\"]*)\"[ \\t]*$");
                    if (m.Success) d[m.Groups[1].Value] = m.Groups[2].Value;
                }
            }
            catch { }
            return d;
        }

        static bool IsNumeric(string s)
        {
            return s != null && Regex.IsMatch(s.Trim(), "^-?\\d+(\\.\\d+)?$");
        }

        static bool IsTrue(string s)
        {
            return s.Equals("Yes", StringComparison.OrdinalIgnoreCase) || s.Equals("true", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Enabled", StringComparison.OrdinalIgnoreCase) || s.Equals("On", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsFalse(string s)
        {
            return s.Equals("No", StringComparison.OrdinalIgnoreCase) || s.Equals("false", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Disabled", StringComparison.OrdinalIgnoreCase) || s.Equals("Off", StringComparison.OrdinalIgnoreCase);
        }

        // ─────────── cfg 文本（游戏内 exec 立即生效） ───────────
        public static string BuildCfg(Player p, bool crosshair, bool viewmodel)
        {
            var sb = new StringBuilder();
            sb.AppendLine("// CS2Opt 一键优化 — 来源 prosettings.net/players/" + p.Slug + "/");
            sb.AppendLine("// 生成时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();
            if (crosshair && p.Crosshair.Count > 0)
            {
                sb.AppendLine("// ── Crosshair ──");
                foreach (var kv in Sorted(p.Crosshair))
                    sb.AppendLine(kv.Key + " \"" + CmdVal(kv.Key, kv.Value) + "\"");
                sb.AppendLine();
            }
            if (viewmodel)
            {
                if (p.Viewmodel.Count > 0)
                {
                    sb.AppendLine("// ── Viewmodel ──");
                    foreach (var kv in Sorted(p.Viewmodel))
                        sb.AppendLine(kv.Key + " \"" + CmdVal(kv.Key, kv.Value) + "\"");
                    sb.AppendLine();
                }
                if (p.Bob.Count > 0)
                {
                    sb.AppendLine("// ── Bob ──");
                    foreach (var kv in Sorted(p.Bob))
                        sb.AppendLine(kv.Key + " \"" + CmdVal(kv.Key, kv.Value) + "\"");
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        static List<KeyValuePair<string, string>> Sorted(Dictionary<string, string> d)
        {
            var l = new List<KeyValuePair<string, string>>(d);
            l.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return l;
        }

        // ─────────── 预览文本 ───────────
        public static string Preview(Player p)
        {
            var sb = new StringBuilder();
            sb.AppendLine("选手：" + p.Slug + (string.IsNullOrEmpty(p.Team) ? "" : "   队伍：" + p.Team));
            sb.AppendLine("来源：https://prosettings.net/players/" + p.Slug + "/");
            sb.AppendLine();
            sb.AppendLine("── Crosshair（" + p.Crosshair.Count + " 项）──");
            foreach (var kv in Sorted(p.Crosshair)) sb.AppendLine("  " + kv.Key + " = " + kv.Value);
            sb.AppendLine();
            sb.AppendLine("── Viewmodel（" + p.Viewmodel.Count + " 项）──");
            foreach (var kv in Sorted(p.Viewmodel)) sb.AppendLine("  " + kv.Key + " = " + kv.Value);
            sb.AppendLine();
            sb.AppendLine("── Bob（" + p.Bob.Count + " 项）──");
            foreach (var kv in Sorted(p.Bob)) sb.AppendLine("  " + kv.Key + " = " + kv.Value);
            sb.AppendLine();
            if (p.VideoKv != null && p.VideoKv.Count > 0)
            {
                sb.AppendLine("── Video 映射（" + p.VideoKv.Count + " 项，来自云端）──");
                foreach (var kv in Sorted(p.VideoKv)) sb.AppendLine("  " + kv.Key + " = " + kv.Value);
                if (p.VideoSkipped != null)
                    foreach (var s in p.VideoSkipped) sb.AppendLine("  未写入：" + s);
            }
            else
            {
                sb.AppendLine("── Video（" + p.Video.Count + " 项）──");
                foreach (var kv in Sorted(p.Video)) sb.AppendLine("  " + kv.Key + " = " + kv.Value);
            }
            return sb.ToString();
        }

        // ─────────── 视频设置映射（prosettings 字段 → cs2_video.txt 键 + 值） ───────────
        // 档位数字对应 CS2 菜单下拉顺序（0 起）；阴影 0=Low 1=Medium 2=High 3=VeryHigh 有社区佐证
        static readonly Dictionary<string, string> VideoKeyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "wait_for_vertical_sync",            "setting.mat_vsync" },
            { "nvidia_reflex_low_latency",         "setting.r_low_latency" },
            { "multisampling_anti-aliasing_mode",  "setting.msaa_samples" },
            { "global_shadow_quality",             "setting.videocfg_shadow_quality" },
            { "dynamic_shadows",                   "setting.videocfg_dynamic_shadows" },
            { "model_texture_detail",              "setting.videocfg_texture_detail" },
            { "shader_detail",                     "setting.shaderquality" },
            { "particle_detail",                   "setting.videocfg_particle_detail" },
            { "ambient_occlusion",                 "setting.videocfg_ao_detail" },
            { "high_dynamic_range",                "setting.videocfg_hdr_detail" },
            { "fidelityfx_super_resolution",       "setting.videocfg_fsr_detail" },
            { "texture_filtering_mode",            "setting.r_texturefilteringquality" },
        };

        static string Tier(string val, string csv)
        {
            var tiers = csv.Split('|');
            for (int i = 0; i < tiers.Length; i++)
                if (string.Equals(val.Trim(), tiers[i].Trim(), StringComparison.OrdinalIgnoreCase))
                    return i.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        static readonly Dictionary<string, string> ReflexMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        { { "Disabled", "0" }, { "Enabled", "1" }, { "Enabled + Boost", "2" }, { "Enabled+Boost", "2" } };

        static readonly Dictionary<string, string> AspectMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        { { "4:3", "0" }, { "16:9", "1" }, { "16:10", "2" }, { "16:10 ", "2" } };

        // 把选手的视频设置翻译成 cs2_video.txt 的键值（只包含能确定的项）
        public static Dictionary<string, string> BuildVideoKv(Player p, out List<string> skipped)
        {
            skipped = new List<string>();
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string v;
            // 分辨率
            if (p.Video.TryGetValue("resolution", out v))
            {
                var m = Regex.Match(v ?? "", "^(\\d{3,5})\\s*[x×]\\s*(\\d{3,5})$");
                if (m.Success)
                {
                    kv["setting.defaultres"] = m.Groups[1].Value;
                    kv["setting.defaultresheight"] = m.Groups[2].Value;
                }
                else skipped.Add("resolution=" + v);
            }
            // 宽高比
            if (p.Video.TryGetValue("aspect_ratio", out v) && AspectMap.ContainsKey(v.Trim()))
                kv["setting.aspectratiomode"] = AspectMap[v.Trim()];
            else if (v != null) skipped.Add("aspect_ratio=" + v);

            // 显示模式
            if (p.Video.TryGetValue("display_mode", out v))
            {
                var d = v.Trim();
                if (d.Equals("Fullscreen", StringComparison.OrdinalIgnoreCase))
                { kv["setting.fullscreen"] = "1"; kv["setting.nowindowborder"] = "1"; }
                else if (d.IndexOf("Windowed", StringComparison.OrdinalIgnoreCase) >= 0 && d.IndexOf("Fullscreen", StringComparison.OrdinalIgnoreCase) >= 0)
                { kv["setting.fullscreen"] = "0"; kv["setting.nowindowborder"] = "1"; }
                else if (d.Equals("Windowed", StringComparison.OrdinalIgnoreCase))
                { kv["setting.fullscreen"] = "0"; kv["setting.nowindowborder"] = "0"; }
                else skipped.Add("display_mode=" + d);
            }

            // 其余有固定映射的项
            if (p.Video.TryGetValue("wait_for_vertical_sync", out v)) kv["setting.mat_vsync"] = IsTrue(v) ? "1" : "0";
            if (p.Video.TryGetValue("nvidia_reflex_low_latency", out v))
            {
                string r;
                if (ReflexMap.TryGetValue(v.Trim(), out r)) kv["setting.r_low_latency"] = r;
                else skipped.Add("nvidia_reflex_low_latency=" + v);
            }
            if (p.Video.TryGetValue("multisampling_anti-aliasing_mode", out v))
            {
                var t = v.Trim();
                var mms = Regex.Match(t, "^(\\d+)x\\s*MSAA", RegexOptions.IgnoreCase);
                if (mms.Success) kv["setting.msaa_samples"] = mms.Groups[1].Value;
                else if (t.IndexOf("CMAA", StringComparison.OrdinalIgnoreCase) >= 0)
                { kv["setting.msaa_samples"] = "0"; kv["setting.r_csgo_cmaa_enable"] = "1"; }
                else if (t.Equals("None", StringComparison.OrdinalIgnoreCase) || t.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
                    kv["setting.msaa_samples"] = "0";
                else skipped.Add("multisampling_anti-aliasing_mode=" + t);
            }

            // 画质档位
            AddTier(p, kv, skipped, "global_shadow_quality", "setting.videocfg_shadow_quality", "Low|Medium|High|Very High");
            AddTier(p, kv, skipped, "dynamic_shadows", "setting.videocfg_dynamic_shadows", "Sun only|All");
            AddTier(p, kv, skipped, "model_texture_detail", "setting.videocfg_texture_detail", "Low|Medium|High");
            AddTier(p, kv, skipped, "shader_detail", "setting.shaderquality", "Low|Medium|High");
            AddTier(p, kv, skipped, "particle_detail", "setting.videocfg_particle_detail", "Low|Medium|High");
            AddTier(p, kv, skipped, "ambient_occlusion", "setting.videocfg_ao_detail", "Disabled|Low|Medium|High");
            AddTier(p, kv, skipped, "texture_filtering_mode", "setting.r_texturefilteringquality",
                "Bilinear|Trilinear|Anisotropic 2X|Anisotropic 4X|Anisotropic 8X|Anisotropic 16X");
            // HDR 与显示器能力/系统 HDR 开关绑定：选手开了不代表你的屏支持，
            // 写错会让整片画面灰白发亮且游戏内亮度压不下去，所以不自动套用
            if (p.Video.ContainsKey("high_dynamic_range"))
                skipped.Add("high_dynamic_range=" + p.Video["high_dynamic_range"] + "（HDR 跟显示器能力绑定，请在游戏内手动确认）");

            // FSR 的显示值是 "Disabled (Highest Quality)" 这类带括号的长串，按前缀处理
            if (p.Video.TryGetValue("fidelityfx_super_resolution", out v))
            {
                var t = v.Trim();
                if (t.StartsWith("Disabled", StringComparison.OrdinalIgnoreCase)) kv["setting.videocfg_fsr_detail"] = "0";
                else
                {
                    var x = Tier(t, "Quality|Balanced|Performance|Ultra Performance");
                    if (x != null) kv["setting.videocfg_fsr_detail"] = x;
                    else skipped.Add("fidelityfx_super_resolution=" + t);
                }
            }

            return kv;
        }

        static void AddTier(Player p, Dictionary<string, string> kv, List<string> skipped, string field, string key, string tiers)
        {
            string v;
            if (!p.Video.TryGetValue(field, out v)) return;
            var t = Tier(v.ToString(), tiers);
            if (t != null) kv[key] = t;
            else skipped.Add(field + "=" + v);
        }

        // ─────────── 上云负载 ───────────
        // 云端只存「与目标机无关」的部分：原始值 + 语义类型 + 已映射的视频键。
        // 至于写成 "true" 还是 "1"，取决于目标机存档里该键原本是布尔还是数字 —— 这个决定必须留在客户端。
        public sealed class CloudPayload
        {
            public string Slug, Name, Team, Country, RealName, Avatar, Updated;
            public readonly Dictionary<string, string> Convars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Video = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> VideoSkipped = new List<string>();
        }

        static string TypeOf(string raw)
        {
            var s = (raw ?? "").Trim();
            if (IsTrue(s) || IsFalse(s)) return "bool";
            if (IsNumeric(s)) return "num";
            return "text";
        }

        public static CloudPayload ToCloudPayload(Player p)
        {
            var c = new CloudPayload { Slug = p.Slug, Name = p.Slug, Team = p.Team, Updated = p.Updated };

            foreach (var d in new[] { p.Crosshair, p.Viewmodel, p.Bob })
                foreach (var kv in d) c.Convars[kv.Key] = kv.Value;

            foreach (var kv in c.Convars) c.Types[kv.Key] = TypeOf(kv.Value);

            List<string> skipped;
            var vk = BuildVideoKv(p, out skipped);
            foreach (var kv in vk) c.Video[kv.Key] = kv.Value;
            c.VideoSkipped.AddRange(skipped);

            if (!string.IsNullOrEmpty(p.Html))
            {
                c.Country = ExtractCountry(p.Html);
                c.Avatar = ExtractAvatar(p.Html);
                c.RealName = ExtractRealName(p.Html);
                // alt 形如 "Danil donk Kryshkovets"：中间那段是页面显示名，保留原大小写（m0NESY）
                if (!string.IsNullOrEmpty(c.RealName))
                {
                    var t = c.RealName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (t.Length >= 3) c.Name = t[1];
                }
            }
            return c;
        }

        // 云端负载 → 本地 Player（供 Apply 复用，写入逻辑一行不改）
        public static Player FromCloud(CloudPayload c)
        {
            var p = new Player { Slug = c.Slug, Team = c.Team };

            foreach (var kv in c.Convars)
            {
                var k = kv.Key;
                if (k.StartsWith("viewmodel_", StringComparison.OrdinalIgnoreCase))
                    p.Viewmodel[k] = kv.Value;
                else if (k.StartsWith("cl_bob", StringComparison.OrdinalIgnoreCase) ||
                         k.StartsWith("cl_usenewbob", StringComparison.OrdinalIgnoreCase))
                    p.Bob[k] = kv.Value;
                else
                    p.Crosshair[k] = kv.Value;
            }

            p.VideoKv = new Dictionary<string, string>(c.Video, StringComparer.OrdinalIgnoreCase);
            p.VideoSkipped = new List<string>(c.VideoSkipped);
            return p;
        }

        // 云端 PostgREST 行 → 本地 Player
        public static Player FromRow(PlayerRow row)
        {
            var c = new CloudPayload
            {
                Slug = row.slug, Name = row.name, Team = row.team,
                Country = row.country, RealName = row.real_name, Avatar = row.avatar_url,
            };
            foreach (var kv in row.Convars()) c.Convars[kv.Key] = kv.Value;
            foreach (var kv in row.Typed()) c.Types[kv.Key] = kv.Value;
            foreach (var kv in row.Video()) c.Video[kv.Key] = kv.Value;
            if (row.video_skipped != null) c.VideoSkipped.AddRange(row.video_skipped);
            return FromCloud(c);
        }

        static string ExtractCountry(string html)
        {
            var m = Regex.Match(html, "/flags/[a-z0-9\\-]+/([a-z]{2})\\.(?:svg|png)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
        }

        static string ExtractAvatar(string html)
        {
            var m = Regex.Match(html, "<img[^>]*?src=\"([^\"]+)\"[^>]*?container-class=\"avatar_player-img\"");
            if (!m.Success) m = Regex.Match(html, "container-class=\"avatar_player-img\"[^>]*?src=\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        static string ExtractRealName(string html)
        {
            var m = Regex.Match(html, "alt=\"([^\"]+)\"[^>]*?container-class=\"avatar_player-img\"");
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        }

        // ─────────── KV 文件原地更新 ───────────
        // 目标：cs2_user_convars_0_slot0.vcfg / cs2_video.txt，两者都是 "key"\t\t"value" 单行结构
        // blockName：新增键要插进哪个块（vcfg 必须指定 "convars"，否则会插到 config 块里，游戏读不到）
        public static int UpsertKv(string path, IDictionary<string, string> values, out List<string> inserted)
        {
            return UpsertKv(path, values, out inserted, null);
        }

        public static int UpsertKv(string path, IDictionary<string, string> values, out List<string> inserted, string blockName)
        {
            inserted = new List<string>();
            var lines = new List<string>(File.ReadAllLines(path, Encoding.UTF8));
            var pending = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
            int changed = 0;

            for (int i = 0; i < lines.Count; i++)
            {
                var m = Regex.Match(lines[i], "^[ \\t]*\"([^\"]+)\"[ \\t]+\"([^\"]*)\"[ \\t]*$");
                if (!m.Success) continue;
                var k = m.Groups[1].Value;
                if (pending.ContainsKey(k))
                {
                    var nv = pending[k];
                    if (m.Groups[2].Value != nv)
                    {
                        lines[i] = "\t\"" + k + "\"\t\t\"" + nv + "\"";
                        changed++;
                    }
                    pending.Remove(k);
                }
            }

            if (pending.Count > 0)
            {
                int close = blockName != null ? FindBlockClose(lines, blockName) : -1;
                if (close < 0)
                {
                    for (int i = lines.Count - 1; i >= 0; i--)
                        if (lines[i].Trim() == "}") { close = i; break; }
                }
                if (close < 0) close = lines.Count;
                var add = new List<string>();
                foreach (var kv in pending)
                {
                    add.Add("\t\"" + kv.Key + "\"\t\t\"" + kv.Value + "\"");
                    inserted.Add(kv.Key);
                }
                lines.InsertRange(close, add);
                changed += add.Count;
            }

            File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
            return changed;
        }

        // 删掉指定键的整行（用于清理 CS2 已废弃的旧 convar，避免新旧两套值并存）
        public static int RemoveKeys(string path, IEnumerable<string> keys)
        {
            var set = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            var lines = new List<string>(File.ReadAllLines(path, Encoding.UTF8));
            int n = 0;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var m = Regex.Match(lines[i], "^[ \\t]*\"([^\"]+)\"[ \\t]+\"[^\"]*\"[ \\t]*$");
                if (m.Success && set.Contains(m.Groups[1].Value)) { lines.RemoveAt(i); n++; }
            }
            if (n > 0) File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
            return n;
        }

        // 找 "name" { ... } 这对花括号里右括号所在行
        static int FindBlockClose(List<string> lines, string blockName)
        {
            int ci = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                if (Regex.IsMatch(lines[i], "^\\s*\"" + Regex.Escape(blockName) + "\"\\s*\\{?\\s*$")) { ci = i; break; }
            }
            if (ci < 0) return -1;
            int depth = 0;
            bool opened = false;
            for (int i = ci; i < lines.Count; i++)
            {
                foreach (char c in lines[i])
                {
                    if (c == '{') { depth++; opened = true; }
                    else if (c == '}')
                    {
                        depth--;
                        if (opened && depth == 0) return i;
                    }
                }
            }
            return -1;
        }

        // ─────────── 应用 ───────────
        public sealed class ApplyResult
        {
            public readonly StringBuilder Text = new StringBuilder();
            public int Changes;
        }

        public static ApplyResult Apply(Player p, bool crosshair, bool viewmodel, bool video, string cfgDir, string tag)
        {
            var r = new ApplyResult();
            if (cfgDir == null || !Directory.Exists(cfgDir))
            {
                r.Text.AppendLine("目标目录不存在：" + cfgDir);
                return r;
            }

            // CS2 运行时会在退出时把内存里的 convar 写回存档，此时覆盖等于白改
            try
            {
                var procs = System.Diagnostics.Process.GetProcessesByName("cs2");
                if (procs.Length > 0)
                {
                    r.Text.AppendLine("检测到 CS2 正在运行，已中止写入。");
                    r.Text.AppendLine("请完全退出 CS2 后重试，否则游戏退出时会把设置写回旧值。");
                    Log.FAIL("CS2 正在运行，中止写入");
                    return r;
                }
            }
            catch { }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string bkDir = Path.Combine(Util.ExeDir, "backup", "pro_" + stamp);

            // 1) 生成 cfg（游戏内 exec 立即生效 + 备份留档）
            var cfgBody = BuildCfg(p, crosshair, viewmodel);
            bool hasCfg = cfgBody.Trim().Length > 0 && (crosshair || viewmodel);
            string cfgPath = Path.Combine(cfgDir, "cs2opt_" + Safe(tag) + ".cfg");
            if (hasCfg)
            {
                File.WriteAllText(cfgPath, cfgBody, new UTF8Encoding(false));
                r.Text.AppendLine("已生成 " + cfgPath);
                Log.OK("生成 cfg：" + cfgPath);
            }

            // 2) convar 存档（重启游戏后自动生效）
            var vcfg = Path.Combine(cfgDir, "cs2_user_convars_0_slot0.vcfg");
            if ((crosshair || viewmodel) && File.Exists(vcfg))
            {
                var orig = ParseKv(vcfg);   // 原存档类型，决定布尔值写成数字还是 true/false
                var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (crosshair)
                    foreach (var e in p.Crosshair)
                    {
                        string ov;
                        kv[e.Key] = VcfgVal(e.Key, e.Value, orig.TryGetValue(e.Key, out ov) && IsNumeric(ov));
                    }
                if (viewmodel)
                {
                    foreach (var e in p.Viewmodel)
                    {
                        string ov;
                        kv[e.Key] = VcfgVal(e.Key, e.Value, orig.TryGetValue(e.Key, out ov) && IsNumeric(ov));
                    }
                    foreach (var e in p.Bob)
                    {
                        string ov;
                        kv[e.Key] = VcfgVal(e.Key, e.Value, orig.TryGetValue(e.Key, out ov) && IsNumeric(ov));
                    }
                }
                string b = Path.Combine(bkDir, "cs2_user_convars_0_slot0.vcfg");
                Directory.CreateDirectory(bkDir);
                File.Copy(vcfg, b, true);
                List<string> ins;
                int n = UpsertKv(vcfg, kv, out ins, "convars");
                r.Changes += n;
                r.Text.AppendLine(string.Format("convars 存档更新 {0} 项（重启 CS2 后自动生效）", n));
                Log.OK(string.Format("vcfg 更新 {0} 项，备份 {1}", n, b));
                // 旧键不动：实测真实存档里游戏仍在派生它们
                // （cl_crosshairsize = cl_crosshair_length x 0.2，cl_crosshairthickness = cl_crosshair_thickness x 0.1），
                // 删掉反而可能让游戏用默认值回填，所以只写新键，旧键交给游戏自己维护
            }
            else if (crosshair || viewmodel)
            {
                r.Text.AppendLine("未找到 cs2_user_convars_0_slot0.vcfg（该账号未运行过 CS2），跳过自动写入。");
                Log.W("vcfg 不存在，跳过自动写入");
            }

            // 3) 视频设置
            if (video)
            {
                var vid = Path.Combine(cfgDir, "cs2_video.txt");
                if (!File.Exists(vid))
                {
                    r.Text.AppendLine("未找到 cs2_video.txt，视频设置未应用（先用该账号进一次游戏）。");
                    Log.W("cs2_video.txt 不存在，跳过视频设置");
                }
                else
                {
                    List<string> skipped;
                    Dictionary<string, string> kv;
                    if (p.VideoKv != null && p.VideoKv.Count > 0)
                    {
                        // 来自云端：档位映射已在服务端做完，这里直接用
                        kv = p.VideoKv;
                        skipped = p.VideoSkipped ?? new List<string>();
                    }
                    else kv = BuildVideoKv(p, out skipped);
                    string b = Path.Combine(bkDir, "cs2_video.txt");
                    Directory.CreateDirectory(bkDir);
                    File.Copy(vid, b, true);
                    List<string> ins;
                    int n = UpsertKv(vid, kv, out ins, "video.cfg");
                    r.Changes += n;
                    r.Text.AppendLine(string.Format("视频设置更新 {0} 项（备份原文件到 {1}）", n, b));
                    Log.OK(string.Format("cs2_video.txt 更新 {0} 项，备份 {1}", n, b));
                    if (skipped.Count > 0)
                    {
                        r.Text.AppendLine("以下项无确定映射，未写入，需游戏内手动设置：");
                        foreach (var s in skipped) r.Text.AppendLine("  " + s);
                        Log.INFO("视频项跳过：" + string.Join(", ", skipped.ToArray()));
                    }
                }
            }

            // 4) autoexec 挂载（幂等标记块）
            if (hasCfg)
            {
                var auto = Path.Combine(cfgDir, "autoexec.cfg");
                var name = "cs2opt_" + Safe(tag);
                string old = File.Exists(auto) ? File.ReadAllText(auto, Encoding.UTF8) : "";
                var clean = Regex.Replace(old, "\\r?\\n?// >>> CS2Opt[\\s\\S]*?// <<< CS2Opt[^\\r\\n]*", "");
                clean = clean.TrimEnd() + Environment.NewLine;
                clean += "// >>> CS2Opt pro settings >>>" + Environment.NewLine
                       + "exec " + name + Environment.NewLine
                       + "// <<< CS2Opt pro settings <<<" + Environment.NewLine;
                if (old.Length > 0)
                {
                    Directory.CreateDirectory(bkDir);
                    File.Copy(auto, Path.Combine(bkDir, "autoexec.cfg"), true);
                }
                File.WriteAllText(auto, clean, new UTF8Encoding(false));
                r.Text.AppendLine("autoexec.cfg 已挂载 exec " + name);
                Log.OK("autoexec 挂载 " + name);
            }

            r.Text.AppendLine();
            r.Text.AppendLine("生效方式：");
            r.Text.AppendLine("  1) 重启 CS2 → convar 存档已被改写，进游戏即生效（主通道）");
            r.Text.AppendLine("  2) 想立刻看效果 → 游戏控制台输入 exec cs2opt_" + Safe(tag));
            r.Text.AppendLine("注意：改动必须在 CS2 关闭状态下进行，游戏运行中退出会覆盖回去。");
            r.Text.AppendLine("备份目录：" + bkDir);
            return r;
        }

        static string Safe(string s)
        {
            if (string.IsNullOrEmpty(s)) return "player";
            return Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9_\\-]", "_");
        }
    }
}
