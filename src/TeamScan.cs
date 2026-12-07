// 全量扫描：从 prosettings 的战队页拿「CS2 Player Roster」，得到所有有战队的 CS2 选手
// 战队页里每个队员都是 /players/<slug>/ + 国旗 + 战队名，一次请求能拿到一整个队
using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CS2Opt
{
    static class TeamScan
    {
        const string Base = "https://prosettings.net";

        public sealed class Member
        {
            public string Slug;
            public string Name;
            public string Country;
            public string Team;

            public override string ToString()
            {
                return Slug + " · " + (Team ?? "-") + " · " + (Country ?? "--");
            }
        }

        // team-sitemap.xml + team-sitemap2..8.xml
        public static List<string> TeamSlugs(Action<string> log, out string err)
        {
            err = null;
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 1; i <= 8; i++)
            {
                string url = Base + "/team-sitemap" + (i == 1 ? "" : i.ToString()) + ".xml";
                string xml;
                try { xml = ProSettings.Get(url); }
                catch (Exception ex)
                {
                    if (i == 1) { err = "抓 " + url + " 失败：" + ex.Message; return null; }
                    break;      // 后面的不存在是正常的
                }

                foreach (Match m in Regex.Matches(xml, "<loc>https://prosettings\\.net/teams/([a-z0-9\\-\\.]+)/</loc>"))
                {
                    var s = m.Groups[1].Value;
                    if (seen.Add(s)) list.Add(s);
                }
                if (log != null) log("战队 sitemap " + i + " → 累计 " + list.Count);
                Thread.Sleep(250);
            }

            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        // 抓一个战队页，只取 <h2> 里带 CS2 的那一块
        public static List<Member> ScanTeam(string teamSlug, out string err)
        {
            err = null;
            var res = new List<Member>();
            string html;
            try { html = ProSettings.Get(Base + "/teams/" + teamSlug + "/"); }
            catch (Exception ex) { err = ex.Message; return null; }

            var secs = Regex.Matches(html, "(?s)<section class=\"teammates[^\"]*\"[^>]*>(.*?)</section>");
            foreach (Match sec in secs)
            {
                var inner = sec.Groups[1].Value;
                var h2 = Regex.Match(inner, "<h2>([^<]+)</h2>");
                if (!h2.Success) continue;
                if (h2.Groups[1].Value.IndexOf("CS2", StringComparison.OrdinalIgnoreCase) < 0) continue;

                var blocks = Regex.Matches(inner,
                    "(?s)<div class=\"[^\"]*cta-box player[^\"]*\">(.*?)(?=<div class=\"[^\"]*cta-box player|</section>|$)");
                foreach (Match b in blocks)
                {
                    var t = b.Groups[1].Value;
                    var sm = Regex.Match(t, "/players/([a-z0-9_\\-\\.]+)/");
                    if (!sm.Success) continue;

                    var m = new Member { Slug = sm.Groups[1].Value };

                    var nm = Regex.Match(t, "<h4><a[^>]*>([^<]+)</a>");
                    if (nm.Success) m.Name = WebUtility.HtmlDecode(nm.Groups[1].Value).Trim();

                    var cc = Regex.Match(t, "flags/[a-z\\-]+/([a-z]{2})\\.(?:svg|png)");
                    if (cc.Success) m.Country = cc.Groups[1].Value.ToUpperInvariant();

                    var tm = Regex.Match(t, "/teams/[^\"]*/\"[^>]*>([^<]+)</a>");
                    if (tm.Success) m.Team = WebUtility.HtmlDecode(tm.Groups[1].Value).Trim();
                    if (string.IsNullOrEmpty(m.Team)) m.Team = PrettyTeam(teamSlug);

                    res.Add(m);
                }
            }
            return res;
        }

        // 扫全部战队，返回去重后的队员表（同一选手出现在多个队时以后扫到的为准）
        public static List<Member> ScanAll(Action<string> log, out string err)
        {
            err = null;
            var teams = TeamSlugs(log, out err);
            if (teams == null) return null;

            var map = new Dictionary<string, Member>(StringComparer.OrdinalIgnoreCase);
            int done = 0, failed = 0, withCs2 = 0;

            foreach (var t in teams)
            {
                var list = ScanTeam(t, out err);
                done++;
                if (list == null) failed++;
                else if (list.Count > 0) withCs2++;

                if (list != null)
                    foreach (var m in list) map[m.Slug] = m;

                if (done % 20 == 0 && log != null)
                    log(string.Format("战队 {0}/{1}  有CS2阵容的 {2} 支  队员 {3} 人  失败 {4}",
                        done, teams.Count, withCs2, map.Count, failed));

                Thread.Sleep(200);
            }

            if (log != null)
                log(string.Format("扫描完成：{0} 支战队，有 CS2 阵容 {1} 支，去重后 {2} 位选手，失败 {3}",
                    teams.Count, withCs2, map.Count, failed));

            var members = new List<Member>(map.Values);
            members.Sort((a, b) => string.Compare(a.Slug, b.Slug, StringComparison.OrdinalIgnoreCase));
            return members;
        }

        static string PrettyTeam(string slug)
        {
            var parts = (slug ?? "").Split('-');
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length > 0)
                    parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1);
            return string.Join(" ", parts);
        }
    }
}
