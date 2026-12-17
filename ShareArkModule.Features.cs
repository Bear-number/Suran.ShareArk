using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Alife.Foundation;
using Alife.Function.FunctionCaller;
using Alife.Framework;
using Microsoft.Extensions.Logging;

namespace Suran.ShareArk;

public partial class ShareArkModule
{
    public async Task ProbeBase()
    {
        if (Gate(Configuration.EnableProbeBase, "探测接口")) return;
        try { Say(await ProbeBaseReportAsync()); }
        catch (Exception ex) { Say("探测失败：" + ex.Message); }
    }

    // 探测三个接口，返回报告文本（UI 按钮与 AI 函数共用）
    public async Task<string> ProbeBaseReportAsync()
    {
        var rep = new List<string> {
            string.IsNullOrWhiteSpace(Configuration.BaseUrl)
                ? (SplitConfigList(Configuration.BackupBaseUrls).Any() ? "基地址未填，使用备用节点" : "基地址未填，只用手动地址")
                : "基地址 " + Base()
        };
        async Task Probe(string name, string url)
        {
            try
            {
                using var r = await Http.GetAsync(url);
                string b = await r.Content.ReadAsStringAsync();
                // 以前只要返回体带 code 就算"通"——服务端回 code:500 也是带 code 的，
                // 结果探测报告一片绿，实际一个也签不出来。
                bool ok = false;
                int code = -1;
                string msg = "";
                try
                {
                    using var d = JsonDocument.Parse(b);
                    if (d.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        ok = Ok(d.RootElement);
                        if (d.RootElement.TryGetProperty("code", out var c0) && c0.ValueKind == JsonValueKind.Number)
                            code = c0.GetInt32();
                        if (d.RootElement.TryGetProperty("msg", out var m0) && m0.ValueKind == JsonValueKind.String)
                            msg = m0.GetString() ?? "";
                    }
                }
                // [静默] 失败时按默认值继续，不打断当前流程
                catch { }
                rep.Add(name + "：" + (ok
                    ? "通"
                    : "不通（HTTP " + (int)r.StatusCode
                      + (code >= 0 ? "，code=" + code : "")
                      + (msg.Length > 0 ? "，" + msg : "")
                      + "）"));
            }
            catch (Exception ex) { rep.Add(name + "：不通（" + ex.Message + "）"); }
        }
        string keyQ = KeyQ();
        await EnsureFit();
        rep.Add(UrlLine("音乐卡", Configuration.MusicArkUrl, "ark"));
        rep.Add(UrlLine("分享卡", Configuration.ShareArkUrl, "share"));
        rep.Add(UrlLine("歌曲搜索", Configuration.SearchUrl, "s-163"));
        string searchUrl = SearchUrl("163");
        if (searchUrl.Length > 0)
        {
            await Probe("歌曲搜索", WithQuery(searchUrl, keyQ + "msg=" + Uri.EscapeDataString("test")));
        }
        else
        {
            rep.Add("歌曲搜索：未配置地址");
        }
        string musicUrl = MusicArkUrl();
        if (musicUrl.Length > 0)
        {
            await Probe("音乐卡", WithQuery(musicUrl, keyQ + ProbeOf("ark")));
        }
        else
        {
            rep.Add("音乐卡：未配置地址");
        }
        string shareUrl = ShareArkUrl();
        if (shareUrl.Length > 0)
        {
            await Probe("分享卡", WithQuery(shareUrl, keyQ + ProbeOf("share")));
        }
        else
        {
            rep.Add("分享卡：未配置地址");
        }
        if (!string.IsNullOrWhiteSpace(Configuration.BiliSearchUrl))
            await Probe("B站搜索", WithQuery(Configuration.BiliSearchUrl.Trim(), keyQ + "msg=" + Uri.EscapeDataString("test")));

        // 多节点容灾：按实际调用顺序把每个节点都打一次，主站挂了能一眼看出备用站是否可用
        rep.Add("容灾节点（按调用顺序）：");
        foreach (SignNode node in await MusicNodesAsync())
        {
            rep.Add("  " + await ProbeNodeAsync(node, ProbeOf("ark"), node.Builtin));
        }
        foreach (SignNode node in await ShareNodesAsync())
        {
            rep.Add("  " + await ProbeNodeAsync(node, ProbeOf("share"), false));
        }
        foreach (SignNode node in await SearchNodesAsync("163"))
        {
            rep.Add("  " + await ProbeNodeAsync(node, "msg=test", false));
        }
        foreach (SignNode node in await SearchNodesAsync("qq"))
        {
            rep.Add("  " + await ProbeNodeAsync(node, "msg=test", false));
        }
        foreach (SignNode node in await SearchNodesAsync("kugou"))
        {
            rep.Add("  " + await ProbeNodeAsync(node, "msg=test", false));
        }
        rep.Add("公共音乐平台：" + await ProbePublicMusicAsync());
        return string.Join("\n", rep);
    }

    // 单个容灾节点的体检：成功码规则和签名节点保持一致（OIAPI 认 1）
    async Task<string> ProbeNodeAsync(SignNode node, string probe, bool builtin)
    {
        string cooling = NodeBlocked(node.Url);
        if (cooling != null)
        {
            return node.Name + "：" + cooling;
        }
        try
        {
            string effectiveProbe = builtin ? probe.Replace("format=netease", "format=163") : probe;
            using HttpResponseMessage response = await Http.GetAsync(WithQuery(node.Url, KeyQ(node.ApiKey) + effectiveProbe));
            string body = await response.Content.ReadAsStringAsync();
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            bool ok = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out JsonElement code)
                && code.ValueKind == JsonValueKind.Number
                && (builtin ? code.GetInt32() is 1 or 200 or 0 : code.GetInt32() is 200 or 0);
            return node.Name + "：" + (ok
                ? "通"
                : "不通（HTTP " + (int)response.StatusCode
                  + (ReadCode(root) >= 0 ? "，code=" + ReadCode(root) : "")
                  + (ReadMsg(root).Length > 0 ? "，" + ReadMsg(root) : "") + "）")
                + " · " + MaskKey(node.Url);
        }
        catch (Exception probeError)
        {
            return node.Name + "：不通（" + probeError.Message + "）· " + MaskKey(node.Url);
        }
    }

    // 公共音乐平台接口体检：洛苏（网易云/QQ/酷狗点歌）与糖豆子（QQ 搜索）
    async Task<string> ProbePublicMusicAsync()
    {
        List<string> parts = new();
        if (Configuration.EnablePublicMusicApis == false)
        {
            return "未启用（容灾·启用公共音乐平台接口 是关的）";
        }
        string luoSuBase = (Configuration.LuoSuBaseUrl ?? "").Trim().TrimEnd('/');
        // 三个平台各打一次：洛苏 QQ 的 cookie 池常失效，只报 QQ 会让人以为整个洛苏都挂了
        foreach (string pf in new[] { "163", "kugou", "qq" })
        {
            string path = LuoSuPath(pf);
            try
            {
                string url = WithQuery(luoSuBase + path,
                    "ss=" + Uri.EscapeDataString("晴天") + "&n=1&format=json");
                string body = await Http.GetStringAsync(url);
                using JsonDocument doc = JsonDocument.Parse(body);
                bool ok = doc.RootElement.ValueKind == JsonValueKind.Object && ReadCode(doc.RootElement) == 200;
                parts.Add("洛苏 " + pf + " " + (ok ? "通" : "不通（code=" + ReadCode(doc.RootElement) + "）"));
            }
            catch (Exception error)
            {
                parts.Add("洛苏 " + pf + " 不通（" + error.Message + "）");
            }
        }
        try
        {
            string url = WithQuery((Configuration.TangDouZiBaseUrl ?? "").Trim().TrimEnd('/') + "/a/qqmusic.php",
                "nr=" + Uri.EscapeDataString("晴天") + "&return=json");
            string body = await Http.GetStringAsync(url);
            using JsonDocument doc = JsonDocument.Parse(body);
            parts.Add("糖豆子 QQ " + (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                ? "通" : "回空"));
        }
        catch (Exception error)
        {
            parts.Add("糖豆子 QQ 不通（" + error.Message + "）");
        }
        // GD Studio：搜索 + 直链条都打一遍，只有直链能播才算真能用
        if (Configuration.EnableGdStudioMusic)
        {
            List<ArkPublicSong> gd = await GdStudioSearchAsync("晴天", 1);
            if (gd.Count == 0)
            {
                parts.Add("GD Studio 不通");
            }
            else
            {
                try
                {
                    string body = await Http.GetStringAsync(ArkPublicMusic.GdUrlUrl(GdApi, ArkPublicMusic.GdSourceNetease, gd[0].Id));
                    using JsonDocument doc = JsonDocument.Parse(body);
                    string play = ArkPublicMusic.ParseGdUrl(doc.RootElement);
                    parts.Add("GD Studio " + (play.Length > 0 ? "通（搜到 " + gd[0].Name + "，有直链）" : "搜索通但没给直链"));
                }
                catch (Exception error)
                {
                    parts.Add("GD Studio 直链不通（" + error.Message + "）");
                }
            }
        }
        else
        {
            parts.Add("GD Studio 未启用");
        }
        if (Configuration.EnableVKeysMusic)
        {
            List<ArkPublicSong> vk163 = await VKeysSearchAsync(ArkPublicMusic.VKeysNetease, "晴天");
            List<ArkPublicSong> vkQq = await VKeysSearchAsync(ArkPublicMusic.VKeysTencent, "晴天");
            parts.Add("VKeys " + (vk163.Count > 0 || vkQq.Count > 0
                ? "通（网易云 " + vk163.Count + " 条，QQ " + vkQq.Count + " 条）"
                : "不通或回空"));
        }
        else
        {
            parts.Add("VKeys 未启用");
        }
        if (Configuration.EnableKuwoMusic)
        {
            // 酷我按「晴天」搜出来的第一条是无关音频，用歌名+歌手走严格匹配才问得准
            (ArkPublicSong kuwoHit, string kuwoPlay) = await KuwoPickAsync("晴天", "周杰伦", 5);
            if (kuwoHit == null)
            {
                parts.Add("酷我 不通");
            }
            else
            {
                parts.Add("酷我 " + (kuwoPlay.Length > 0 ? "通（搜到 " + kuwoHit.Name + "，有直链）" : "搜索通但没给直链"));
            }
        }
        else
        {
            parts.Add("酷我 未启用");
        }
        return string.Join("；", parts);
    }

    // 报告每个接口最终用的地址来源：手动填的报地址，自动的报试通的后缀
    string UrlLine(string name, string manual, string key)
    {
        if (!string.IsNullOrWhiteSpace(manual)) return name + "地址 -> 手动 " + manual.Trim();
        if (_sfx.TryGetValue(key, out var v)) return v.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? name + "地址 -> 自动发现 " + v : name + "后缀 -> " + v;
        return name + "后缀 -> 未识别，回落默认（可手动填完整地址）";
    }

    // 猜接口用途，纯展示用
    static string TagOf(string url)
    {
        string l = url.ToLowerInvariant();
        if (l.Contains("bili")) return "［B站］";
        if (l.Contains("musicark")) return "［音乐卡］";
        if (l.Contains("shareark")) return "［分享卡］";
        if (l.Contains("search")) return "［搜索］";
        return "";
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("列出第三方基地址下发现的所有接口（来自openapi/swagger文档和站点首页的接口链接，只列举不调用，不消耗接口次数），并标注插件当前在用哪些")]
    public async Task ProbeAll()
    {
        if (Gate(Configuration.EnableProbeAll, "列出全部接口")) return;
        try { Say(await ProbeAllReportAsync()); }
        catch (Exception ex) { Say("列举失败：" + ex.Message); }
    }

    // 列出基地址下发现的全部接口，返回报告文本（UI 按钮与 AI 函数共用）
    public async Task<string> ProbeAllReportAsync()
    {
        string root = Base();
            string domainRoot = "";
            try { var u = new Uri(root); domainRoot = u.Scheme + "://" + u.Authority + "/"; } catch { }

            var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            // openapi/swagger 文档：基地址和域名根都试
            foreach (var b in new[] { root, domainRoot.TrimEnd('/') }.Distinct())
            {
                if (b.Length == 0) continue;
                foreach (var docPath in new[] { "openapi.json", "swagger.json", "swagger/v1/swagger.json" })
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        string body = await Http.GetStringAsync(b + "/" + docPath, cts.Token);
                        using var d = JsonDocument.Parse(body);
                        if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("paths", out var ps))
                            foreach (var p in ps.EnumerateObject())
                                paths.Add(b + "/" + p.Name.Trim('/'));
                    }
                    // [静默] 失败时按默认值继续，不打断当前流程
                    catch { }
                }
            }

            // 首页链接：同域且路径含 /api/ 或 /series/ 的视为接口线索
            async Task Crawl(string pageUrl)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    string html = await Http.GetStringAsync(pageUrl, cts.Token);
                    foreach (Match m in Regex.Matches(html, @"href=[""']([^""']+?)[""']"))
                    {
                        string h = m.Groups[1].Value.Split('?')[0];
                        if (h.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            try { var u = new Uri(h); if (u.Host != new Uri(root).Host) continue; h = u.AbsolutePath; }
                            catch { continue; }
                        }
                        if (h.Length == 0 || !h.StartsWith("/")) continue;
                        if (h.Contains("/api/") || h.StartsWith("/api/") || h.Contains("/series/") || h.StartsWith("/series/"))
                            paths.Add(domainRoot.TrimEnd('/') + h);
                    }
                }
                // [静默] 失败时按默认值继续，不打断当前流程
                catch { }
            }
            await Crawl(root + "/");
            if (domainRoot.Length > 0 && domainRoot.TrimEnd('/') != root.TrimEnd('/')) await Crawl(domainRoot);

            var rep = new List<string>();
            if (paths.Count == 0)
                rep.Add("基地址 " + root + " 下没有发现接口清单（没有openapi文档，首页也没有接口链接），只能靠 ProbeBase 探测已知路径");
            else
            {
                rep.Add("基地址 " + root + "，发现 " + paths.Count + " 个接口：");
                foreach (var p in paths) rep.Add("  " + TagOf(p) + p);
            }
            var used = new List<string>();
            if (!string.IsNullOrWhiteSpace(Configuration.MusicArkUrl)) used.Add("音乐卡（手动）");
            else if (_sfx.TryGetValue("ark", out var ua)) used.Add("音乐卡 -> " + ua);
            if (!string.IsNullOrWhiteSpace(Configuration.ShareArkUrl)) used.Add("分享卡（手动）");
            else if (_sfx.TryGetValue("share", out var us)) used.Add("分享卡 -> " + us);
            if (!string.IsNullOrWhiteSpace(Configuration.SearchUrl)) used.Add("歌曲搜索（手动）");
            else if (_sfx.TryGetValue("s-163", out var uq)) used.Add("歌曲搜索 -> " + uq);
            if (!string.IsNullOrWhiteSpace(Configuration.BiliSearchUrl)) used.Add("B站搜索（手动）");
            used.Add("B站系列 -> " + Base() + "/bili-*");
            rep.Add("插件在用：" + string.Join("；", used));
            return string.Join("\n", rep);
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("搜索歌曲拿ID，再发卡片。platform取163(网易云)/qq(QQ音乐)/kugou(酷狗)，默认163，不填就搜网易云")]
    public async Task SearchMusic(
        [Description("歌名或关键词")] string keyword,
        [Description("平台：163(网易云)/qq(QQ音乐)/kugou(酷狗)，默认163")] string platform = null)
    {
        if (Gate(Configuration.EnableSearchMusic, "搜歌")) return;
        string pf = (platform ?? "163").Trim().ToLowerInvariant();
        if (pf == "netease") pf = "163";
        try
        {
            if (pf != "163" && pf != "qq" && pf != "kugou")
                throw new Exception("搜索只支持 163/qq/kugou");
            JsonElement arr = await SearchRawAsync(pf, keyword);
            List<string> lines = new();
            int n = 0;
            foreach (var s0 in arr.EnumerateArray())
            {
                if (n >= 5) break;
                string t = s0.TryGetProperty("title", out var tv) ? tv.GetString() ?? "" : "";
                string a = s0.TryGetProperty("author", out var av) ? av.GetString() ?? "" : "";
                string q = s0.TryGetProperty("quality", out var qv) ? qv.GetString() ?? "" : "";
                string idv = s0.TryGetProperty("id", out var iv) ? iv.GetString() ?? "" : "";
                if (q.Length > 0) lines.Add(idv + " | " + t + " - " + a + " [" + q + "]");
                else lines.Add(idv + " | " + t + " - " + a);
                n++;
            }
            if (lines.Count == 0) lines.Add("没搜到");
            Say(string.Join("\n", lines));
        }
        catch (Exception thirdPartyError)
        {
            // 顺序固定：签名主站 → 公共免费接口（洛苏/糖豆子）→ 官方
            string publicLines = await PublicMusicSearchLinesAsync(pf, keyword);
            if (publicLines != null)
            {
                Say("ℹ️ 第三方接口不可用（" + thirdPartyError.Message + "），已用公共音乐接口。\n" + publicLines);
                return;
            }
            if (Configuration.EnableOfficialFallback == false)
            {
                Say("搜索失败：" + thirdPartyError.Message);
                return;
            }
            try
            {
                List<(string Id, string Name, string Singer)> results = await OfficialSearchAsync(pf, keyword);
                List<string> lines = results.Select(r => r.Id + " | " + r.Name + (r.Singer.Length > 0 ? " - " + r.Singer : "")).ToList();
                if (lines.Count == 0) lines.Add("没搜到");
                Say("ℹ️ 第三方与公共音乐接口都不可用，已切换官方接口。\n" + string.Join("\n", lines));
            }
            catch (Exception officialError)
            {
                Say("❌ 搜索：第三方（" + thirdPartyError.Message + "）；官方容灾（" + officialError.Message + "）");
            }
        }
    }


    // 搜歌多节点：主站 → 备用站；返回签名端 data 数组
    async Task<JsonElement> SearchRawAsync(string pf, string keyword)
        => await SearchDataAsync(pf, "msg=" + Uri.EscapeDataString(keyword));

    // 搜索类接口共用：queryPart 可以是 msg=...（搜索）或 id=...（酷狗详情）
    async Task<JsonElement> SearchDataAsync(string pf, string queryPart)
    {
        List<SignNode> nodes = await SearchNodesAsync(pf);
        if (nodes.Count == 0)
        {
            throw new Exception("搜索节点一个都没配置：先填第三方接口基地址，或填备用签名基地址");
        }
        List<string> errors = new();
        foreach (SignNode node in nodes)
        {
            string cooling = NodeBlocked(node.Url);
            if (cooling != null)
            {
                errors.Add(node.Name + "：" + cooling);
                continue;
            }
            try
            {
                string u = WithQuery(node.Url, KeyQ(node.ApiKey) + queryPart);
                string body = await Http.GetStringAsync(u);
                using JsonDocument doc = JsonDocument.Parse(body);
                if (Ok(doc.RootElement) == false)
                {
                    throw new Exception("接口回 code=" + ReadCode(doc.RootElement) + "：" + ReadMsg(doc.RootElement));
                }
                JsonElement data = doc.RootElement.GetProperty("data").Clone();
                MarkSignOk(node.Url);
                return data;
            }
            catch (Exception nodeError)
            {
                MarkSignFailed(node.Url, nodeError.Message);
                errors.Add(node.Name + "：" + nodeError.Message);
                logger.LogWarning("搜索节点 {Node} 失败：{Msg}", node.Name, nodeError.Message);
            }
        }
        throw new Exception("所有搜索节点都失败（" + string.Join("；", errors) + "）");
    }

    // B站视频搜索统一入口：配置了第三方接口优先走第三方（失败按容灾配置转官方），否则走B站官方，都归一成 (BV号, 标题) 列表
    async Task<List<(string bv, string title)>> BiliSearchAsync(string keyword)
    {
        var list = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(Configuration.BiliSearchUrl))
        {
            try
            {
                string u = WithQuery(Configuration.BiliSearchUrl.Trim(), KeyQ() + "msg=" + Uri.EscapeDataString(keyword));
                string body = await Http.GetStringAsync(u);
                using var doc = JsonDocument.Parse(body);
                if (!Ok(doc.RootElement))
                    throw new Exception(doc.RootElement.TryGetProperty("msg", out var mm) ? mm.GetString() ?? "" : "搜索失败");
                foreach (var v in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    string bv = v.TryGetProperty("id", out var iv) ? iv.GetString() ?? "" : "";
                    string t = v.TryGetProperty("title", out var tv) ? Regex.Replace(tv.GetString() ?? "", "<[^>]*>", "") : "";
                    if (bv.Length > 0) list.Add((bv, t));
                }
                if (list.Count > 0)
                    return list;
                // 第三方回 200 但一条没有：继续走官方再搜一次。
                // 否则"这家没搜到"会变成"全都没有"，而官方那边往往能搜着
                if (Configuration.EnableOfficialFallback == false)
                    throw new Exception("第三方 B站搜索没结果，官方回退又是关着的");
                logger.LogInformation("B站第三方搜索没结果，转官方再试：" + keyword);
            }
            catch (Exception thirdPartyError)
            {
                if (Configuration.EnableOfficialFallback == false)
                {
                    throw;
                }
                // 容灾：第三方失败转B站官方搜索，失败原因得留个痕，不然排查时两头都查不到
                logger.LogWarning("B站第三方搜索失败，转官方搜索：" + thirdPartyError.Message);
            }
        }
        return await OfficialBiliSearchAsync(keyword);
    }

    /// <summary>官方搜索两个端点互备：all/v2 一次给全部分区，被风控（-412）时换 search/type 再试</summary>
    async Task<List<(string bv, string title)>> OfficialBiliSearchAsync(string keyword)
    {
        string[] endpoints =
        [
            "https://api.bilibili.com/x/web-interface/search/all/v2?keyword=" + Uri.EscapeDataString(keyword),
            "https://api.bilibili.com/x/web-interface/wbi/search/type?search_type=video&page=1&keyword=" + Uri.EscapeDataString(keyword),
        ];
        string lastError = "B站官方搜索没有可用端点";
        foreach (string endpoint in endpoints)
        {
            try
            {
                using HttpRequestMessage req = new(HttpMethod.Get, endpoint);
                req.Headers.Referrer = new Uri("https://www.bilibili.com/");
                req.Headers.TryAddWithoutValidation("Cookie", "buvid3=1; b_nut=1");
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
                string body = await (await Http.SendAsync(req)).Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(body);
                // B站成功码是 0，被风控时回 -412 且没有 data.result
                bool hasCode = doc.RootElement.TryGetProperty("code", out JsonElement code)
                    && code.ValueKind == JsonValueKind.Number;
                if (!hasCode || code.GetInt32() != 0
                    || !doc.RootElement.TryGetProperty("data", out JsonElement data))
                {
                    string msg = doc.RootElement.TryGetProperty("message", out JsonElement m) ? m.GetString() ?? "" : "";
                    throw new Exception("回 code=" + (hasCode ? code.GetInt32().ToString(CultureInfo.InvariantCulture) : "?")
                        + (msg.Length > 0 ? "，" + msg : ""));
                }
                List<(string, string)> hits = ParseBiliSearchData(data);
                if (hits.Count > 0)
                {
                    return hits;
                }
                lastError = "搜索没结果";
            }
            catch (Exception error)
            {
                lastError = error.Message;
                logger.LogWarning("B站官方搜索端点失败（{Endpoint}）：{Msg}", endpoint.Split('?')[0], error.Message);
            }
        }
        throw new Exception("B站官方搜索失败（" + lastError + "）"
            + (string.IsNullOrWhiteSpace(Configuration.BiliSearchUrl)
                ? "，可以在配置里填 BiliSearchUrl 走第三方搜索"
                : "（第三方搜索这次也没成功）"));
    }

    // all/v2 的结果按分区包一层（result_type=video 里才是视频），search/type 直接就是视频数组
    static List<(string, string)> ParseBiliSearchData(JsonElement data)
    {
        List<(string, string)> list = new();
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("result", out JsonElement result)
            || result.ValueKind != JsonValueKind.Array)
        {
            return list;
        }
        foreach (JsonElement node in result.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            if (node.TryGetProperty("result_type", out JsonElement type))
            {
                if (type.GetString() != "video"
                    || !node.TryGetProperty("data", out JsonElement inner) || inner.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (JsonElement video in inner.EnumerateArray())
                {
                    AddBiliHit(list, video);
                }
                continue;
            }
            AddBiliHit(list, node);
        }
        return list;
    }

    static void AddBiliHit(List<(string, string)> list, JsonElement video)
    {
        if (video.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        string bv = video.TryGetProperty("bvid", out JsonElement b) ? b.GetString() ?? "" : "";
        string title = video.TryGetProperty("title", out JsonElement t) ? Regex.Replace(t.GetString() ?? "", "<[^>]*>", "") : "";
        if (bv.Length > 0)
        {
            list.Add((bv, title));
        }
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("发送音乐/视频卡片到QQ（自签名版，不依赖协议端签名，比QQ增强的点歌更通用）。platform取163(网易云)/qq(QQ音乐)/bilibili(BV号)/kugou；id为歌曲ID或BV号；type不填默认group")]
    public async Task SendArkCard(
        [Description("平台：163/qq/bilibili/kugou")] string platform,
        [Description("歌曲ID或BV号")] string id,
        [Description("目标群号或QQ号")] long? targetId = null,
        [Description("group或private，默认group")] string type = null,
        [Description("卡片标题，可留空")] string title = null)
    {
        if (Gate(Configuration.EnableSendArkCard, "发音乐/视频卡片")) return;
        if (targetId == null)
            throw new Exception("没给目标，发群里还是私聊得说一个");
        long target = targetId.Value;
        bool isGroup = !string.Equals(type, "private", StringComparison.OrdinalIgnoreCase);
        string thirdPartyError;
        try
        {
            await EnsureFit();
            string card = await SignAsync(platform, id, title);
            (bool Success, string Message) sent = await SendJsonAsync(target, isGroup, card);
            if (sent.Success)
            {
                logger.LogInformation("卡片已发出");
                Say("卡片已发出");
                return;
            }
            thirdPartyError = sent.Message;
        }
        catch (Exception signError)
        {
            thirdPartyError = signError.Message;
        }

        if (Configuration.EnableOfficialFallback == false)
        {
            logger.LogWarning("发卡片失败：" + thirdPartyError);
            Say("❌ 发卡片失败：" + Brief(thirdPartyError));
            return;
        }
        // 签名成功但协议端不吃 json 卡片时，退到 OneBot 标准音乐段
        try
        {
            JsonObject musicSegment = await BuildOfficialMusicSegmentAsync(platform, id, title);
            JsonArray segments = new();
            segments.Add(musicSegment);
            (bool Success, string Message) official = await SendSegmentsAsync(target, isGroup, segments);
            if (official.Success)
            {
                logger.LogInformation("卡片已发出（OneBot 音乐段兜底；json 卡片失败：{Third}）", Brief(thirdPartyError, 300));
                Say("卡片已发出（官方音乐段）");
                return;
            }
            Say("❌ 发卡片失败：json 卡片（" + Brief(thirdPartyError) + "）；官方音乐段（" + Brief(official.Message) + "）");
        }
        catch (Exception officialError)
        {
            logger.LogWarning("发卡片失败：第三方 {Third}；官方容灾 {Official}", thirdPartyError, officialError.Message);
            Say("❌ 发卡片：第三方（" + Brief(thirdPartyError) + "）；官方容灾（" + Brief(officialError.Message) + "）");
        }
    }

    [XmlFunction(FunctionMode.OneShot, order: -1)]
    [Description("把任意网页链接拼成QQ分享卡发出（通用链接卡，走分享卡签名接口）。title标题，desc描述，url跳转链接，preview预览图可留空，prompt提示文本可留空，type不填默认group。B站主页/动态/专栏也能发；B站视频和番剧有专用卡，用 SendArkCard 或 SendPlatformCard")]
    public async Task SendShareCard(
        [Description("跳转链接")] string url,
        [Description("卡片标题，可留空，留空自动抓")] string title = null,
        [Description("卡片描述，可留空，留空自动抓")] string desc = null,
        [Description("预览图URL，可留空")] string preview = null,
        [Description("提示文本，可留空")] string prompt = null,
        [Description("目标群号或QQ号")] long? targetId = null,
        [Description("group或private，默认group")] string type = null)
    {
        await SendShareCardCoreAsync(url, title, desc, preview, prompt, targetId, type, allowBili: false);
    }

    /// <summary>分享卡核心：allowBili=true 时放行B站非视频页（平台卡内部用），直接调用的工具仍挡住B站。</summary>
    async Task SendShareCardCoreAsync(string url, string title, string desc, string preview, string prompt,
        long? targetId, string type, bool allowBili)
    {
        if (Gate(Configuration.EnableSendShareCard, "发通用分享卡")) return;
        if (targetId == null)
            throw new Exception("没给目标，发群里还是私聊得说一个");
        long target = targetId.Value;
        bool isGroup = !string.Equals(type, "private", StringComparison.OrdinalIgnoreCase);
        try
        {
            // 链接是用户给的：先确认是公网 http/https，再往下抓页面/发卡
            await VerifyPublicUriAsync(url);
            // B站只挡「链接里认得出视频/番剧 ID」的那种——它有专用 ark 卡，画面和集数信息比通用卡全。
            // 主页、动态、专栏、收藏夹、直播间没有专用卡，照走通用卡，否则这些页永远发不出去。
            string host = "";
            // [静默] 解析失败按无此项处理
            try { host = new Uri(url).Host.ToLowerInvariant(); } catch { }
            // [静默] 同上
            string biliId = "";
            try { biliId = BiliVideoId(url); } catch { }
            if (allowBili == false && IsBiliHost(host) && biliId.Length > 0)
                throw new Exception("这是 B站视频/番剧链接，有专用卡：" + biliId + " 用 SendArkCard platform=\"bilibili\" 发，或直接发 SendPlatformCard 传原链接；主页、动态、专栏照常用本卡");

            // 免费源开关关掉后，发卡就不能再偷偷抓页面：只用调用方给的标题/描述/预览
            var meta = Configuration.EnableFreeSources ? await FetchMetaAsync(url) : new PageMeta();
            if (preview != null && preview.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) preview = null; // data URI 不收，回落自动抓
            if (string.IsNullOrWhiteSpace(title)) title = meta.title;
            if (string.IsNullOrWhiteSpace(desc)) desc = meta.desc;
            if (string.IsNullOrWhiteSpace(preview)) preview = meta.image;
            if (string.IsNullOrWhiteSpace(title)) title = url;
            if (string.IsNullOrWhiteSpace(desc)) desc = title;
            if (string.IsNullOrWhiteSpace(prompt))
                prompt = "[分享]" + title;
            // 签名端把 preview 当必填且只认绝对地址：//cdn.x/a.jpg、/a.jpg 这类先补全，补不出来就退站点 favicon
            preview = ArkFreeSources.Absolute(preview, url);
            if (preview.Length == 0)
                preview = ArkFreeSources.Absolute("/favicon.ico", url);
            // 依次尝试主站 / 备用站；全失败才抛给下面的文本兜底
            string card = await SignShareCardAsync(title, desc, url, preview, prompt);
            (bool Success, string Message, bool Definite) sent = await SendJsonDetailedAsync(target, isGroup, card);
            if (sent.Success)
            {
                logger.LogInformation("分享卡已发出");
                Say("卡片已发出");
            }
            else if (sent.Definite && Configuration.EnableOfficialFallback)
            {
                // 卡片签好了但协议端明确拒收/静默丢弃：卡片没了，至少把「标题 + 链接」发出去
                logger.LogWarning("分享卡被协议端拒收（{Reason}），改发标题+链接文本", sent.Message);
                (bool Success, string Message) plain = await SendLinkFallbackAsync(target, isGroup, title, url);
                if (plain.Success)
                {
                    logger.LogInformation("分享卡已退成标题+链接文本发出");
                    Say("卡片被协议端拒收（" + Brief(sent.Message) + "），已退成「标题 + 链接」文本发出");
                    return;
                }
                Say("❌ 分享卡没发出去：" + Brief(sent.Message) + "；文本兜底（" + Brief(plain.Message) + "）");
            }
            else if (sent.Definite == false)
            {
                // 超时/断连：卡片可能已经送达，补发文本会让对方收到两条，这里只报状态
                Say("❌ 分享卡发送超时或断连（" + Brief(sent.Message) + "），消息可能已发出，请先确认再重试");
            }
            else
            {
                Say("❌ 分享卡没发出去：" + Brief(sent.Message));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("发分享卡失败：" + ex.Message);
            bool signProblem = ex.Message.Contains("签名", StringComparison.Ordinal);

            // 签名挂了的时候退成一条普通文本：卡片是没有了，但「标题 + 链接」还在，
            // 群里至少点得动，比一句"发卡片失败"有用。
            if (signProblem && Configuration.EnableOfficialFallback)
            {
                (bool Success, string Message) plain =
                    await SendLinkFallbackAsync(target, isGroup, title, url);
                if (plain.Success)
                {
                    logger.LogInformation("分享卡已发出（签名不可用，退成标题+链接文本）");
                    Say("卡片签名不可用，已退成「标题 + 链接」文本发出");
                    return;
                }
                Say("❌ 分享卡没发成：签名（" + Brief(ex.Message) + "）；文本兜底（" + Brief(plain.Message) + "）");
                return;
            }

            // B站链接被挡、网络抓取失败这类，不该假装发出去
            string hint = signProblem ? "。这次没发成卡片，退一步直接把链接当普通文本发出去" : "";
            Say("发分享卡失败：" + Brief(ex.Message) + hint);
        }
    }

    /// <summary>B站域名。直播（live.）不算——直播间本来就走通用卡。</summary>
    static bool IsBiliHost(string host)
    {
        if (host.Length == 0 || host.StartsWith("live.", StringComparison.Ordinal))
        {
            return false;
        }
        return host.Contains("bilibili.com") || host.Contains("b23.tv") || host.Contains("biligame.com");
    }

    /// <summary>链接里能认出视频/番剧 ID 就返回（BV 号、av 号、ep/ss 号），认不出（主页、动态、专栏）返回空串。</summary>
    static string BiliVideoId(string url)
    {
        Match bv = Regex.Match(url ?? "", "BV[0-9A-Za-z]{10}");
        if (bv.Success)
        {
            return bv.Value;
        }
        Match av = Regex.Match(url ?? "", @"/video/av(\d{6,})", RegexOptions.IgnoreCase);
        if (av.Success)
        {
            return "av" + av.Groups[1].Value;
        }
        Match season = Regex.Match(url ?? "", @"/bangumi/(?:play|media)/((?:ep|ss)\d+)", RegexOptions.IgnoreCase);
        return season.Success ? season.Groups[1].Value : "";
    }

    // 分享卡多节点签名：主站 → 备用站；某个节点失败只冷却自己，不影响后面的节点
    async Task<string> SignShareCardAsync(string title, string desc, string url, string preview, string prompt)
    {
        Dictionary<string, string> parameters = new()
        {
            ["title"] = title,
            ["desc"] = desc ?? "",
            ["preview"] = preview ?? "",
            ["url"] = url,
            ["prompt"] = prompt ?? "",
        };
        List<SignNode> nodes = await ShareNodesAsync();
        if (nodes.Count == 0)
        {
            throw new Exception("签名节点一个都没配置：先填第三方接口基地址，或填备用签名基地址");
        }
        List<string> errors = new();
        foreach (SignNode node in nodes)
        {
            string cooling = NodeBlocked(node.Url);
            if (cooling != null)
            {
                errors.Add(node.Name + "：" + cooling);
                continue;
            }
            try
            {
                string card = await SignShareOnNodeAsync(node, parameters);
                MarkSignOk(node.Url);
                return card;
            }
            catch (Exception nodeError)
            {
                MarkSignFailed(node.Url, nodeError.Message);
                errors.Add(node.Name + "：" + nodeError.Message);
                logger.LogWarning("分享卡节点 {Node} 失败：{Msg}", node.Name, nodeError.Message);
            }
        }
        throw new Exception("所有分享卡签名节点都失败（" + string.Join("；", errors) + "）");
    }

    async Task<string> SignShareOnNodeAsync(SignNode node, Dictionary<string, string> parameters)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Dictionary<string, string> q = new(parameters);
            if (!string.IsNullOrWhiteSpace(node.ApiKey))
            {
                q["key"] = node.ApiKey;
            }
            string query = string.Join("&", q.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value ?? "")));
            string full = WithQuery(node.Url, query);
            HttpResponseMessage response;
            try
            {
                response = await Http.GetAsync(full);
            }
            catch (Exception requestError)
            {
                if (attempt == 0 && IsTransientTransportError(requestError))
                {
                    logger.LogWarning("分享卡节点 {Node} 传输层失败，马上重试一次：{Msg}", node.Name, ErrorChain(requestError));
                    await Task.Delay(300);
                    continue;
                }
                throw new Exception("连不上：" + ErrorChain(requestError), requestError);
            }
            string body;
            using (response)
            {
                body = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode == false)
                {
                    // 非 2xx 时正文里才是服务端的原因（400 就是「缺少必要参数」），
                    // 丢掉正文字报成「连不上」只会把人往网络问题上带
                    logger.LogWarning("分享卡节点 {Node} HTTP {Code}：{Body} | {Url}",
                        node.Name, (int)response.StatusCode, Brief(body, 200), MaskKey(full));
                    throw new Exception("HTTP " + (int)response.StatusCode + "：" + Brief(body, 160));
                }
            }
            using JsonDocument doc = JsonDocument.Parse(body);
            if (Ok(doc.RootElement))
            {
                return CardJsonFrom(doc.RootElement.GetProperty("data"));
            }
            string msg = ReadMsg(doc.RootElement);
            // 缓存的接口后缀失效（服务端报 API 不存在）：清掉该节点缓存重探一次
            if (attempt == 0 && msg.Contains("不存在") && node.BaseUrl.Length > 0)
            {
                await RefitAsync(node.BaseUrl, "share", node.ApiKey);
                node = node with { Url = JoinUrl(node.BaseUrl, SfxOf(node.BaseUrl, "share")) };
                continue;
            }
            logger.LogWarning("分享卡节点 {Node} 签名失败：{Msg} | {Url}", node.Name, msg, MaskKey(full));
            throw new Exception("接口回 code=" + ReadCode(doc.RootElement) + (msg.Length > 0 ? "：" + msg : ""));
        }
        throw new Exception("重试后仍失败");
    }

    /// <summary>
    /// 签名不可用时的降级：只发「标题 + 链接」纯文本。
    /// 不带预览图、不带描述——协议端拉图失败或字段过长都会把整条消息拖死，
    /// 而这段兜底的全部意义是"至少把链接给出去"。
    /// </summary>
    async Task<(bool Success, string Message)> SendLinkFallbackAsync(
        long target, bool isGroup, string title, string link)
    {
        string head = (title ?? "").Trim();
        string url = (link ?? "").Trim();

        StringBuilder body = new();
        // 标题就是链接本身时别发两遍
        if (head.Length > 0 && string.Equals(head, url, StringComparison.Ordinal) == false)
            body.Append(head).Append('\n');
        body.Append(url);
        if (body.Length == 0)
            return (false, "没有可发的标题或链接");

        JsonArray textOnly = new()
        {
            new JsonObject { ["type"] = "text", ["data"] = new JsonObject { ["text"] = body.ToString() } }
        };
        return await SendSegmentsAsync(target, isGroup, textOnly);
    }

    // ---------- B站系列（{BaseUrl}/bili-*，均需 ApiKey，文档见咸鱼API /series/bili） ----------

    // 第三方接口统一调用（B站系列/IP查询等，均在 {BaseUrl} 下）：拼 key 参数，code!=200 时抛出 msg
    async Task<JsonElement> ApiCall(string path, params (string k, string v)[] ps)
    {
        List<SignProvider> providers = Providers().Where(provider => provider.BaseUrl.Length > 0).ToList();
        if (providers.Count == 0)
        {
            throw new Exception("B站系列接口需要第三方基地址，去模块配置里补上");
        }
        if (providers.All(provider => provider.ApiKey.Length == 0))
        {
            throw new Exception("B站系列接口需要 ApiKey，去模块配置里补上");
        }
        List<string> errors = new();
        foreach (SignProvider provider in providers)
        {
            string url = provider.BaseUrl + "/" + path;
            string cooling = NodeBlocked(url);
            if (cooling != null)
            {
                errors.Add(provider.Name + "：" + cooling);
                continue;
            }
            List<string> q = new();
            if (!string.IsNullOrWhiteSpace(provider.ApiKey))
            {
                q.Add("key=" + Uri.EscapeDataString(provider.ApiKey));
            }
            foreach (var (k, v) in ps)
            {
                if (!string.IsNullOrWhiteSpace(v))
                {
                    q.Add(Uri.EscapeDataString(k) + "=" + Uri.EscapeDataString(v));
                }
            }
            try
            {
                string body = await Http.GetStringAsync(WithQuery(url, string.Join("&", q)));
                using JsonDocument doc = JsonDocument.Parse(body);
                if (ReadCode(doc.RootElement) != 200)
                {
                    throw new Exception(ReadMsg(doc.RootElement) is string m && m.Length > 0 ? m : "调用失败");
                }
                JsonElement data = doc.RootElement.GetProperty("data").Clone();
                MarkSignOk(url);
                return data;
            }
            catch (Exception nodeError)
            {
                MarkSignFailed(url, nodeError.Message);
                errors.Add(provider.Name + "：" + nodeError.Message);
                logger.LogWarning("第三方接口 {Path} 在 {Node} 失败：{Msg}", path, provider.Name, nodeError.Message);
            }
        }
        throw new Exception("所有第三方节点都失败（" + string.Join("；", errors) + "）");
    }

    // 字段取值兼容字符串和数字
    static string S(JsonElement e, string k) => e.TryGetProperty(k, out var v)
        ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "")
        : "";

    static string GetStringField(JsonElement element, string fieldName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return "";
        }
        if (element.TryGetProperty(fieldName, out JsonElement field) == false)
        {
            return "";
        }
        return field.ValueKind switch
        {
            JsonValueKind.String => field.GetString() ?? "",
            JsonValueKind.Number => field.GetRawText(),
            _ => ""
        };
    }

    static long GetNumericField(JsonElement element, string fieldName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }
        if (element.TryGetProperty(fieldName, out JsonElement field) == false)
        {
            return 0;
        }
        return field.ValueKind switch
        {
            JsonValueKind.Number => field.GetInt64(),
            JsonValueKind.String => long.TryParse(field.GetString(), out long parsed) ? parsed : 0,
            _ => 0
        };
    }

    // 功能开关检查：关闭时向AI说明并返回 true（调用方据此直接返回）
    bool Gate(bool enabled, string name)
    {
        if (enabled) return false;
        Say(name + "功能已在插件配置中关闭");
        return true;
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("解析B站链接（视频/b23.tv短链/专栏/番剧/直播间），返回类型、ID、标题、UP主等详情；action=play 额外返回视频播放直链，短链、专栏、番剧、直播间的解析也只有这里支持")]
    public async Task BiliParse(
        [Description("B站链接")] string url,
        [Description("id=仅类型和ID；detail=详情（默认）；play=额外返回播放直链")] string action = null,
        [Description("清晰度80/64/32/16，仅action=play生效，默认80")] int? qn = null)
    {
        if (Gate(Configuration.EnableBiliParse, "B站链接解析")) return;
        try
        {
            Say(await BiliParseThirdPartyAsync(url, action, qn));
        }
        catch (Exception thirdPartyError)
        {
            await FallbackOrReportAsync("解析", thirdPartyError, () => OfficialBiliParseAsync(url, action, qn));
        }
    }

    async Task<string> BiliParseThirdPartyAsync(string url, string action, int? qn)
    {
        var d = await ApiCall("bili-url-parse", ("url", url), ("action", action), ("qn", qn?.ToString()));
        var rep = new List<string> { "类型 " + S(d, "type") + "，ID " + S(d, "id") };
        string title = S(d, "title");
        if (title.Length > 0) rep.Add(title);
        if (d.TryGetProperty("owner", out var ow) && ow.ValueKind == JsonValueKind.Object)
            rep.Add("UP主 " + S(ow, "name"));
        if (d.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.Object)
            rep.Add("作者 " + S(au, "name"));
        if (d.TryGetProperty("stat", out var st) && st.ValueKind == JsonValueKind.Object)
            rep.Add("播放 " + S(st, "view") + "，点赞 " + S(st, "like") + "，评论 " + S(st, "reply"));
        if (S(d, "duration_text").Length > 0) rep.Add("时长 " + S(d, "duration_text"));
        if (d.TryGetProperty("rating", out var rt) && rt.ValueKind == JsonValueKind.Number) rep.Add("评分 " + rt.GetDouble());
        if (d.TryGetProperty("ep_count", out var ec) && ec.ValueKind == JsonValueKind.Number) rep.Add("共 " + ec.GetInt32() + " 集");
        if (action == "play")
        {
            if (d.TryGetProperty("play", out var play))
            {
                if (play.TryGetProperty("quality_desc", out var qd)) rep.Add("清晰度 " + qd.GetString());
                string direct = null;
                if (play.TryGetProperty("no_referer_url", out var nru) && nru.ValueKind == JsonValueKind.String) direct = nru.GetString();
                else if (play.TryGetProperty("durl", out var dl) && dl.ValueKind == JsonValueKind.Array && dl.GetArrayLength() > 0) direct = dl[0].GetString();
                else if (play.TryGetProperty("dash", out var dash) && dash.TryGetProperty("video", out var vd) && vd.ValueKind == JsonValueKind.Array && vd.GetArrayLength() > 0)
                    direct = vd[0].TryGetProperty("base_url", out var bu) ? bu.GetString() : null;
                if (!string.IsNullOrEmpty(direct)) rep.Add("直链 " + direct);
            }
        }
        rep.Add("链接 " + S(d, "web_url"));
        return string.Join("\n", rep);
    }



    [XmlFunction(FunctionMode.OneShot)]
    [Description("查询B站UP主最新动态/视频/专栏更新，可翻页；视频更新带BV号，可直接拿去发卡片。优先走B站官方接口，第三方上游异常时自动切到第三方补充")]
    public async Task BiliUpdates(
        [Description("UP主mid")] long uid,
        [Description("类型过滤：all=全部（默认）/video=仅视频/article=仅专栏，仅第三方补充时生效")] string type = null,
        [Description("翻页游标，填上一次结果里的 next_offset，仅第三方补充时生效")] string offset = null)
    {
        if (Gate(Configuration.EnableBiliUpdates, "UP主更新查询")) return;
        try
        {
            Say(await OfficialBiliUpdatesAsync(uid));
        }
        catch (Exception officialError)
        {
            try
            {
                Say(await BiliUpdatesThirdPartyAsync(uid, type, offset));
            }
            catch (Exception thirdPartyError)
            {
                Say("❌ 更新查询失败：官方（" + officialError.Message + "）；第三方（" + thirdPartyError.Message + "）");
            }
        }
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("B站热门与推荐：action=popular 热门视频榜（默认，可翻页）/index 首页个性化推荐（自动带上本机登录态）/related 指定视频的相关推荐（需 bvid）；返回标题、UP主、播放量、BV号")]
    public async Task BiliHot(
        [Description("popular=热门榜（默认）/index=首页推荐/related=相关推荐")] string action = "popular",
        [Description("action=related 时必填，视频BV号")] string bvid = null,
        [Description("action=popular 时可选，页码，默认1，每页20")] int page = 1)
    {
        if (Gate(Configuration.EnableBiliHot, "B站热门推荐")) return;
        string kind = (action ?? "popular").Trim().ToLowerInvariant();
        ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
        JsonElement d = await ApiCall("bili-hot-recommend",
            ("action", kind),
            ("bvid", bvid),
            ("pn", kind == "popular" ? Math.Max(1, page).ToString(CultureInfo.InvariantCulture) : null),
            ("cookie", kind == "index" && auth.IsLoaded ? auth.Header : null));
        List<string> rep = new();
        if (d.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in items.EnumerateArray())
            {
                index++;
                string ranking = S(item, "ranking");
                string prefix = ranking.Length > 0 && ranking != "0" ? ranking + ". " : index + ". ";
                string line = prefix + S(item, "title");
                if (item.TryGetProperty("owner", out JsonElement owner) && owner.ValueKind == JsonValueKind.Object)
                {
                    line += " — " + S(owner, "name");
                }
                string viewText = S(item, "view_text");
                if (viewText.Length > 0)
                {
                    line += "，播放 " + viewText;
                }
                if (S(item, "bvid").Length > 0)
                {
                    line += "（" + S(item, "bvid") + "）";
                }
                rep.Add(line);
            }
        }
        if (rep.Count == 0)
        {
            rep.Add("没有拿到条目");
        }
        if (d.TryGetProperty("has_more", out JsonElement more) && more.ValueKind == JsonValueKind.True)
        {
            rep.Add("还有下一页，page=" + (Math.Max(1, page) + 1).ToString(CultureInfo.InvariantCulture));
        }
        Say(string.Join("\n", rep));
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("查询B站用户基本信息：昵称、性别、等级、粉丝数、关注数、获赞数、投稿数、签名、认证、直播间；提供登录态时用登录态请求")]
    public async Task BiliUserInfo([Description("用户mid")] long uid)
    {
        if (Gate(Configuration.EnableBiliUserInfo, "B站用户信息")) return;
        ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
        JsonElement d = await ApiCall("bili-user-info", ("uid", uid.ToString(CultureInfo.InvariantCulture)), ("cookie", auth.IsLoaded ? auth.Header : null));
        List<string> rep = new()
        {
            S(d, "name") + "（UID " + S(d, "mid") + "，" + S(d, "sex") + "，Lv" + S(d, "level") + "）",
            "粉丝 " + S(d, "fans_text") + "，关注 " + S(d, "following_text") + "，获赞 " + S(d, "likes_text"),
            "投稿 " + S(d, "archive_count") + " 个视频 / " + S(d, "article_count") + " 篇专栏",
        };
        if (S(d, "vip_label").Length > 0)
        {
            rep.Add("会员：" + S(d, "vip_label"));
        }
        if (d.TryGetProperty("official", out JsonElement official) && official.ValueKind == JsonValueKind.Object && S(official, "title").Length > 0)
        {
            rep.Add("认证：" + S(official, "title"));
        }
        if (S(d, "sign").Length > 0)
        {
            rep.Add("签名：" + S(d, "sign"));
        }
        if (d.TryGetProperty("live_room", out JsonElement live) && live.ValueKind == JsonValueKind.Object && S(live, "title").Length > 0)
        {
            rep.Add("直播间：" + S(live, "title") + "\n" + S(live, "url"));
        }
        rep.Add("主页：https://space.bilibili.com/" + S(d, "mid"));
        Say(string.Join("\n", rep));
    }

    async Task<string> BiliUpdatesThirdPartyAsync(long uid, string type, string offset)
    {
        var d = await ApiCall("bili-user-update", ("uid", uid.ToString()), ("type", type ?? "all"), ("offset", offset));
        var rep = new List<string>();
        foreach (var it in d.GetProperty("items").EnumerateArray())
        {
            string line = S(it, "pub_time_text") + " " + (S(it, "title").Length > 0 ? S(it, "title") : S(it, "summary"));
            if (S(it, "bvid").Length > 0) line += "（" + S(it, "bvid") + "）";
            rep.Add(line);
        }
        if (rep.Count == 0) rep.Add("没有更新");
        if (d.TryGetProperty("has_more", out var hm) && hm.ValueKind == JsonValueKind.True && S(d, "next_offset").Length > 0)
            rep.Add("还有更多，用 offset=" + S(d, "next_offset") + " 翻页");
        return string.Join("\n", rep);
    }



    [XmlFunction(FunctionMode.OneShot)]
    [Description("扫码登录B站，成功后把原始 Cookie 与 refresh_token 写入本机 cookies.json（Storage/ShareArk），本插件官方接口与第三方容灾共用这份登录态。action=generate 申请二维码（把二维码链接只发给用户本人），action=poll 用 qrcode_key 查状态并落盘")]
    public async Task BiliQrLogin(
        [Description("generate=申请二维码 / poll=轮询登录状态")] string action,
        [Description("action=poll时填 generate 返回的 qrcode_key")] string qrcodeKey = null)
    {
        if (Gate(Configuration.EnableBiliQrLogin, "B站扫码登录")) return;
        if ((action ?? "").Trim().ToLowerInvariant() == "poll")
        {
            try
            {
                Say(await PollQrLoginAsync(qrcodeKey));
            }
            catch (Exception pollError)
            {
                Say("扫码校验失败：" + pollError.Message);
            }
            return;
        }
        try
        {
            Say(await BiliQrLoginThirdPartyAsync(action));
        }
        catch (Exception thirdPartyError)
        {
            await FallbackOrReportAsync("扫码登录", thirdPartyError, () => OfficialBiliQrLoginAsync(action, qrcodeKey));
        }
    }

    async Task<string> BiliQrLoginThirdPartyAsync(string action)
    {
        var d = await ApiCall("bili-qrcode-login", ("action", action));
        return "qrcode_key " + S(d, "qrcode_key")
            + "\n二维码链接（180秒内有效，打开后扫码）：\n" + S(d, "qrcode_url")
            + "\n扫完后用 action=poll、qrcode_key 查结果";
    }

    /// <summary>设置页扫码登录用：只取待编码链接与轮询 key，不往对话里发。</summary>
    public async Task<(string Url, string Key)> CreateQrLoginAsync()
    {
        JsonElement d = await ApiCall("bili-qrcode-login", ("action", "generate"));
        string url = S(d, "qrcode_url");
        string key = S(d, "qrcode_key");
        if (url.Length == 0 || key.Length == 0)
        {
            throw new Exception("扫码接口没给登录链接或 qrcode_key");
        }
        return (url, key);
    }

    /// <summary>
    /// 扫码登录：官方轮询才能拿到 Set-Cookie 与 refresh_token，直接写本机 cookies.json；
    /// 第三方只做一次登录态校验，不再保存 Cookie 映射。
    /// </summary>
    public async Task<string> PollQrLoginAsync(string qrcodeKey)
    {
        string key = (qrcodeKey ?? "").Trim();
        if (key.Length == 0)
        {
            throw new Exception("先点「显示二维码」拿 qrcode_key");
        }
        using HttpRequestMessage request = new(HttpMethod.Get,
            "https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key=" + Uri.EscapeDataString(key));
        request.Headers.Referrer = new Uri("https://www.bilibili.com/");
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        List<string> setCookies = response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> values)
            ? values.ToList()
            : new List<string>();

        using JsonDocument doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object)
        {
            throw new Exception("B站轮询没回 data：" + body);
        }
        int state = data.TryGetProperty("code", out JsonElement codeNode) && codeNode.ValueKind == JsonValueKind.Number
            ? codeNode.GetInt32()
            : -1;
        if (state != 0)
        {
            return "扫码进度：" + ArkBiliAuth.StateText(state) + "（data.code=" + state.ToString(CultureInfo.InvariantCulture) + "）"
                + (state == 86038 ? "\n点「显示二维码」重新拿一条" : "");
        }

        ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
        auth.Merge(ArkBiliAuth.ParseSetCookie(setCookies));
        auth.Merge(ArkBiliAuth.ParseUrlQuery(S(data, "url")));
        string refreshToken = S(data, "refresh_token");
        if (refreshToken.Length > 0)
        {
            auth.SetRefreshToken(refreshToken);
        }
        auth.Save();

        string thirdParty;
        try
        {
            JsonElement d = await ApiCall("bili-user-cookie", ("action", "check"), ("cookie", auth.Header));
            bool valid = d.TryGetProperty("valid", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
            thirdParty = valid
                ? "第三方校验通过：" + S(d, "uname") + "（" + S(d, "uid") + "）"
                : "第三方校验未通过：" + (S(d, "message").Length > 0 ? S(d, "message") : "Cookie 可能不完整");
        }
        catch (Exception error)
        {
            thirdParty = "第三方校验失败：" + error.Message;
        }
        return "登录成功，本机 Cookie 已写入 " + auth.FilePath
            + "\n字段：" + string.Join(",", auth.Names.OrderBy(name => name))
            + "\nrefresh_token：" + (auth.RefreshToken.Length > 0 ? "已保存，可续期" : "未返回，过期后需重新扫码")
            + "\n" + thirdParty;
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("刷新或检查本机保存的B站Cookie，走B站官方续期流程；action=check 仅验证，refresh=执行刷新（默认）。需要扫码时保存过 refresh_token，没有就重新扫码")]
    public async Task BiliCookieRefresh(
        [Description("check=仅验证 / refresh=执行刷新（默认）")] string action = null)
    {
        if (Gate(Configuration.EnableBiliCookieRefresh, "Cookie刷新")) return;
        ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
        if (auth.IsLoaded == false)
        {
            Say("本机没有 Cookie，先扫码登录或 BiliCookie action=save 导入");
            return;
        }
        if (auth.RefreshToken.Length == 0)
        {
            Say("本机没有 refresh_token，无法续期；重新扫码登录一次即可（新版会把 refresh_token 一起保存）");
            return;
        }
        try
        {
            JsonElement d = await ApiCall("bili-cookie-refresh",
                ("cookie", auth.Header),
                ("refresh_token", auth.RefreshToken),
                ("action", (action ?? "refresh").Trim().ToLowerInvariant()));
            bool changed = MergeRefreshedCookies(auth, d);
            auth.Save();
            string expire = S(d, "expire_at");
            Say("Cookie " + (changed ? "已刷新并写回本机" : "校验完成，未返回新 Cookie")
                + "（字段 " + string.Join(",", auth.Names.OrderBy(name => name))
                + (expire.Length > 0 ? "，有效期至 " + expire : "") + "）");
        }
        catch (Exception error)
        {
            Say("刷新失败：" + error.Message + "\n本机 Cookie 未改动；确实过期就重新扫码");
        }
    }

    /// <summary>刷新接口可能回 cookies 对象、原始 cookie 串和新 refresh_token，收到的都并回本机</summary>
    bool MergeRefreshedCookies(ArkBiliAuth auth, JsonElement d)
    {
        bool changed = false;
        if (d.TryGetProperty("cookies", out JsonElement cookies) && cookies.ValueKind == JsonValueKind.Object)
        {
            Dictionary<string, string> incoming = new(StringComparer.Ordinal);
            foreach (JsonProperty item in cookies.EnumerateObject())
            {
                if (item.Value.ValueKind == JsonValueKind.String)
                {
                    incoming[item.Name] = item.Value.GetString() ?? "";
                    changed = true;
                }
            }
            auth.Merge(incoming);
        }
        string raw = S(d, "cookie");
        if (raw.Length > 0)
        {
            auth.MergeHeader(raw);
            changed = true;
        }
        string token = S(d, "refresh_token");
        if (token.Length > 0)
        {
            auth.SetRefreshToken(token);
        }
        return changed;
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("管理本机保存的B站Cookie（Storage/ShareArk/cookies.json）：list=列出字段（默认，不回显值）/check=验证登录态/parse=第三方脱敏解析/delete=删除本机/save=导入Cookie字符串 k1=v1; k2=v2")]
    public async Task BiliCookie(
        [Description("list=列出/check=验证/parse=脱敏解析/delete=删除/save=导入")] string action = null,
        [Description("action=save时必填，格式 k1=v1; k2=v2")] string cookieString = null)
    {
        if (Gate(Configuration.EnableBiliCookie, "Cookie管理")) return;
        string a = (action ?? "list").Trim().ToLowerInvariant();
        ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
        switch (a)
        {
            case "list":
                if (auth.IsLoaded == false)
                {
                    Say("本机没有 Cookie，先扫码登录或 save 导入");
                    return;
                }
                Say("本机 Cookie：" + auth.FilePath
                    + "\n字段：" + string.Join(",", auth.Names.OrderBy(name => name))
                    + "\nrefresh_token：" + (auth.RefreshToken.Length > 0 ? "有" : "无")
                    + "\n保存时间：" + auth.SavedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                return;
            case "save":
                if (string.IsNullOrWhiteSpace(cookieString))
                {
                    throw new Exception("save 要提供 cookieString，格式 k1=v1; k2=v2");
                }
                auth.MergeHeader(cookieString);
                auth.Save();
                Say("已保存到本机：" + auth.FilePath + "（字段：" + string.Join(",", auth.Names.OrderBy(name => name)) + "）");
                return;
            case "delete":
                auth.Clear();
                Say("本机 Cookie 与 refresh_token 已清除");
                return;
            case "check":
            case "parse":
                if (auth.IsLoaded == false)
                {
                    throw new Exception("本机没有 Cookie，先扫码登录或 save 导入");
                }
                try
                {
                    JsonElement d = await ApiCall("bili-user-cookie", ("action", a), ("cookie", auth.Header));
                    Say(a == "check" ? FormatCookieCheck(d) : FormatCookieParse(d));
                }
                catch (Exception thirdPartyError)
                {
                    if (a == "parse")
                    {
                        throw new Exception("第三方解析失败：" + thirdPartyError.Message);
                    }
                    Say(await OfficialBiliCookieCheckAsync());
                }
                return;
            default:
                throw new Exception("不支持的 action：" + a + "（可用 list/check/parse/delete/save）");
        }
    }

    string FormatCookieCheck(JsonElement d)
    {
        bool valid = d.TryGetProperty("valid", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
        return valid
            ? "登录态有效：" + S(d, "uname") + "（" + S(d, "uid") + "）"
            : "登录态无效：" + (S(d, "message").Length > 0 ? S(d, "message") : "Cookie 已过期");
    }

    string FormatCookieParse(JsonElement d)
    {
        List<string> names = new();
        if (d.TryGetProperty("cookies", out JsonElement cookies) && cookies.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty item in cookies.EnumerateObject())
            {
                names.Add(item.Name);
            }
        }
        bool hasRefresh = d.TryGetProperty("has_refresh_token", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
        return "字段：" + (names.Count > 0 ? string.Join(",", names) : "共 " + S(d, "field_count") + " 个")
            + "\nUID：" + S(d, "uid") + "，用户：" + S(d, "uname")
            + "\n有效期至：" + S(d, "expire_at")
            + "\nrefresh_token：" + (hasRefresh ? "有" : "无");
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("查询IP地址的地理位置、运营商、ASN、时区；不填ip则查询本机出口IP")]
    public async Task IpLookup([Description("要查询的IP地址，留空查本机出口IP")] string ip = null)
    {
        if (Gate(Configuration.EnableIpLookup, "IP查询")) return;
        try
        {
            var d = await ApiCall("ip-lookup", ("ip", ip));
            bool self = d.TryGetProperty("is_self", out var sf) && sf.ValueKind == JsonValueKind.True;
            var rep = new List<string>
            {
                S(d, "ip") + (self ? "（本机出口）" : ""),
                S(d, "country") + " " + S(d, "region") + " " + S(d, "city"),
                "运营商 " + S(d, "isp") + "，组织 " + S(d, "org") + "，ASN " + S(d, "asn"),
                "时区 " + S(d, "timezone") + "，坐标 " + S(d, "latitude") + "," + S(d, "longitude")
            };
            Say(string.Join("\n", rep));
        }
        catch (Exception ex)
        {
            // 第三方接口没配/挂了：换芒果或鼬神的免费 IP 接口，仍拿不到才报原错误
            string fallback = await IpFallbackAsync(ip);
            if (fallback != null)
            {
                Say(fallback + "\n（第三方接口不可用：" + ex.Message + "）");
                return;
            }
            Say("查询失败：" + ex.Message);
        }
    }

    // ============================================================
    // 官方容灾：第三方失败时自动切换官方公开接口
    // ============================================================

    // 统一容灾路由：未开启容灾时只报第三方错误；开启则执行官方实现，双失败报双原因
    async Task FallbackOrReportAsync(string name, Exception thirdPartyError, Func<Task<string>> officialFallback)
    {
        if (Configuration.EnableOfficialFallback == false)
        {
            Say("❌ " + name + "失败：" + thirdPartyError.Message);
            return;
        }
        try
        {
            Say("ℹ️ 第三方接口不可用（" + thirdPartyError.Message + "），已切换官方接口。\n" + await officialFallback());
        }
        catch (Exception officialError)
        {
            Say("❌ " + name + "：第三方（" + thirdPartyError.Message + "）；官方容灾（" + officialError.Message + "）");
        }
    }

    // ---- 本地B站Cookie（扫码登录成功后保存，供官方接口降低风控） ----
    string BiliCookieFilePath() => Path.Combine(AlifePath.StorageFolderPath, "ShareArk", "bili_cookie.txt");

    string LoadBiliCookie()
    {
        try
        {
            // 新版存 cookies.json；读到空再兼容旧的单行 bili_cookie.txt
            ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
            if (auth.IsLoaded)
            {
                return auth.Header;
            }
            string path = BiliCookieFilePath();
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    void SaveBiliCookie(string cookie)
    {
        ArkBiliAuth auth = ArkBiliAuth.Open(AlifePath.StorageFolderPath);
        auth.MergeHeader(cookie);
        auth.Save();
    }

    // ---- B站官方GET基座 ----
    const string BiliApiBase = "https://api.bilibili.com";
    const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    async Task<JsonElement> BiliOfficialGetAsync(string url)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Referrer = new Uri("https://www.bilibili.com/");
        string cookie = LoadBiliCookie();
        request.Headers.TryAddWithoutValidation("Cookie", (cookie.Length > 0 ? cookie + "; " : "") + "buvid3=1; b_nut=1");
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        string body = await (await Http.SendAsync(request)).Content.ReadAsStringAsync();
        using JsonDocument parsed = JsonDocument.Parse(body);
        JsonElement root = parsed.RootElement.Clone();
        int code = root.TryGetProperty("code", out JsonElement codeElement) && codeElement.ValueKind == JsonValueKind.Number
            ? codeElement.GetInt32()
            : -1;
        if (code != 0)
        {
            string detail = root.TryGetProperty("message", out JsonElement messageElement) && messageElement.ValueKind == JsonValueKind.String
                ? messageElement.GetString() ?? ""
                : "";
            throw new Exception("B站接口返回 " + code + (detail.Length > 0 ? "：" + detail : ""));
        }
        return root.TryGetProperty("data", out JsonElement dataElement) ? dataElement.Clone() : JsonDocument.Parse("null").RootElement.Clone();
    }

    // ---- BiliParse 官方实现：URL解析 + view 详情 + playurl 直链 ----
    async Task<string> OfficialBiliParseAsync(string url, string action, int? qn)
    {
        string workUrl = url.Trim();
        if (workUrl.Contains("b23.tv"))
        {
            try
            {
                using HttpResponseMessage redirectResponse = await Http.GetAsync(workUrl);
                string finalUrl = redirectResponse.RequestMessage?.RequestUri?.ToString();
                if (string.IsNullOrEmpty(finalUrl) == false)
                {
                    workUrl = finalUrl;
                }
            }
            catch
            {
                // 短链解析失败则按原文解析
            }
        }

        string bvid = Regex.Match(workUrl, "BV[0-9A-Za-z]{10}").Value;
        Match articleMatch = Regex.Match(workUrl, "cv([0-9]+)");
        Match seasonMatch = Regex.Match(workUrl, "ss([0-9]+)");
        Match liveMatch = Regex.Match(workUrl, @"live\.bilibili\.com/([0-9]+)");

        if (bvid.Length == 12)
        {
            var rep = new List<string> { "类型 video，ID " + bvid };
            if (action == "id")
            {
                rep.Add("链接 https://www.bilibili.com/video/" + bvid);
                return string.Join("\n", rep);
            }
            JsonElement view = await BiliOfficialGetAsync(BiliApiBase + "/x/web-interface/view?bvid=" + bvid);
            rep.Add(S(view, "title"));
            if (view.TryGetProperty("owner", out JsonElement owner) && owner.ValueKind == JsonValueKind.Object)
            {
                rep.Add("UP主 " + S(owner, "name"));
            }
            if (view.TryGetProperty("stat", out JsonElement stat) && stat.ValueKind == JsonValueKind.Object)
            {
                rep.Add("播放 " + S(stat, "view") + "，点赞 " + S(stat, "like") + "，评论 " + S(stat, "reply"));
            }
            rep.Add("时长 " + FormatSeconds(GetNumericField(view, "duration")));
            rep.Add("链接 https://www.bilibili.com/video/" + bvid);
            if (action == "play")
            {
                try
                {
                    long cid = GetNumericField(view, "cid");
                    JsonElement play = await BiliOfficialGetAsync(BiliApiBase + "/x/player/playurl?bvid=" + bvid
                        + "&cid=" + cid + "&qn=" + (qn ?? 80) + "&fnval=16");
                    string direct = null;
                    if (play.TryGetProperty("durl", out JsonElement durl) && durl.ValueKind == JsonValueKind.Array && durl.GetArrayLength() > 0)
                    {
                        direct = durl[0].TryGetProperty("url", out JsonElement durlUrl) ? durlUrl.GetString() : null;
                    }
                    else if (play.TryGetProperty("dash", out JsonElement dash)
                        && dash.TryGetProperty("video", out JsonElement dashVideo)
                        && dashVideo.ValueKind == JsonValueKind.Array && dashVideo.GetArrayLength() > 0)
                    {
                        direct = dashVideo[0].TryGetProperty("base_url", out JsonElement baseUrl) ? baseUrl.GetString() : null;
                    }
                    rep.Add(string.IsNullOrEmpty(direct) ? "直链获取失败（高清晰度可能需要登录态）" : "直链 " + direct);
                }
                catch (Exception playError)
                {
                    rep.Add("直链获取失败：" + playError.Message);
                }
            }
            return string.Join("\n", rep);
        }
        if (liveMatch.Success)
        {
            return "类型 live，ID " + liveMatch.Groups[1].Value + "\n链接 https://live.bilibili.com/" + liveMatch.Groups[1].Value;
        }
        if (seasonMatch.Success)
        {
            return "类型 bangumi，ID ss" + seasonMatch.Groups[1].Value + "\n链接 https://www.bilibili.com/bangumi/play/ss" + seasonMatch.Groups[1].Value;
        }
        if (articleMatch.Success)
        {
            return "类型 article，ID cv" + articleMatch.Groups[1].Value + "\n链接 https://www.bilibili.com/read/cv" + articleMatch.Groups[1].Value
                + "\n（官方容灾不提供专栏详情）";
        }
        throw new Exception("无法从链接中识别B站资源（支持视频/短链/专栏/番剧/直播间）");
    }

    // ---- BiliUpdates 官方实现：动态接口（视频投稿，无需WBI） ----
    async Task<string> OfficialBiliUpdatesAsync(long uid)
    {
        JsonElement data = await BiliOfficialGetAsync(BiliApiBase + "/x/polymer/web-dynamic/v1/feed/space?host_mid="
            + uid.ToString(CultureInfo.InvariantCulture));
        var rep = new List<string>();
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (GetStringField(item, "type") != "DYNAMIC_TYPE_AV")
                {
                    continue;
                }
                string authorName = "";
                long pubTs = 0;
                string title = "";
                string bvid = "";
                if (item.TryGetProperty("modules", out JsonElement modules) && modules.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement module in modules.EnumerateArray())
                    {
                        if (module.TryGetProperty("module_author", out JsonElement author) && author.ValueKind == JsonValueKind.Object)
                        {
                            authorName = S(author, "name");
                            pubTs = GetNumericField(author, "pub_ts");
                        }
                        if (module.TryGetProperty("module_dynamic", out JsonElement dynamicModule)
                            && dynamicModule.ValueKind == JsonValueKind.Object
                            && dynamicModule.TryGetProperty("major", out JsonElement major)
                            && major.ValueKind == JsonValueKind.Object
                            && major.TryGetProperty("archive", out JsonElement archive)
                            && archive.ValueKind == JsonValueKind.Object)
                        {
                            title = S(archive, "title");
                            bvid = S(archive, "bvid");
                        }
                    }
                }
                if (bvid.Length == 0)
                {
                    continue;
                }
                string timeText = pubTs > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(pubTs).LocalDateTime.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) + " "
                    : "";
                rep.Add(timeText + title + "（" + bvid + "）" + (authorName.Length > 0 ? " - " + authorName : ""));
            }
        }
        if (rep.Count == 0)
        {
            rep.Add("没有取到视频投稿（官方容灾仅支持视频投稿；动态/专栏请等第三方恢复后查询）");
        }
        return string.Join("\n", rep);
    }

    // ---- BiliQrLogin 官方实现：passport 扫码登录（官方网页原生接口） ----
    async Task<string> OfficialBiliQrLoginAsync(string action, string qrcodeKey)
    {
        string normalized = (action ?? "").Trim().ToLowerInvariant();
        if (normalized == "generate")
        {
            JsonElement data = await BiliOfficialGetAsync("https://passport.bilibili.com/x/passport-login/web/qrcode/generate");
            // passport 这里回的字段是 url（实测 data 只有 url 与 qrcode_key），写成 qrcode_url 会打出空链接
            return "qrcode_key " + S(data, "qrcode_key") + "\n二维码链接（180秒内有效，打开后扫码）：\n" + S(data, "url")
                + "\n扫完后用 action=poll、qrcode_key 查结果；登录成功后 Cookie 自动存本地";
        }
        if (normalized == "poll")
        {
            if (string.IsNullOrWhiteSpace(qrcodeKey))
            {
                throw new Exception("poll 需要 qrcode_key");
            }
            using HttpRequestMessage request = new(HttpMethod.Get,
                "https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key=" + Uri.EscapeDataString(qrcodeKey));
            using HttpResponseMessage response = await Http.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            using JsonDocument parsed = JsonDocument.Parse(body);
            JsonElement data = parsed.RootElement.GetProperty("data").Clone();
            long innerCode = GetNumericField(data, "code");
            if (innerCode == 0)
            {
                List<string> cookies = new();
                if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> setCookieHeaders))
                {
                    foreach (string cookieHeader in setCookieHeaders)
                    {
                        cookies.Add(cookieHeader.Split(';')[0].Trim());
                    }
                }
                // 成功时 Cookie 也可能只拼在 data.url 的查询串里，两种下发形态都收，
                // 只认一种就会出现「说登录成功了，其实本地存了个空 Cookie」
                foreach (string urlPair in LoginCookiePairsFromUrl(S(data, "url")))
                {
                    if (cookies.Contains(urlPair) == false)
                    {
                        cookies.Add(urlPair);
                    }
                }
                if (cookies.Count == 0)
                {
                    return "B站回扫码成功，但响应里既没有 Set-Cookie 也没带 Cookie 的跳转链接，Cookie 没有保存。"
                        + "把这行发给开发者，用来定位是接口改了哪个字段";
                }
                SaveBiliCookie(string.Join("; ", cookies));
                return "登录成功，Cookie 已保存到本地（官方接口将自动携带）。可用 BiliCookie check 验证。";
            }
            if (innerCode == 86090)
            {
                return "已扫描，等待确认";
            }
            if (innerCode == 86038)
            {
                return "二维码已过期，请重新 generate";
            }
            if (innerCode == 86101)
            {
                return "未扫描";
            }
            return S(data, "message").Length > 0 ? S(data, "message") : "状态码 " + innerCode;
        }
        throw new Exception("action 仅支持 generate/poll");
    }

    // 扫码成功时 B 站也可能把 Cookie 拼在 data.url 的查询串里下发，只取登录相关这几对
    static List<string> LoginCookiePairsFromUrl(string url)
    {
        List<string> pairs = new();
        int mark = url.IndexOf('?');
        if (mark < 0)
        {
            return pairs;
        }
        foreach (string item in url[(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = item.Split('=', 2);
            if (parts.Length == 2
                && parts[0] is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5" or "sid")
            {
                pairs.Add(parts[0] + "=" + Uri.UnescapeDataString(parts[1]));
            }
        }
        return pairs;
    }

    // ---- Cookie 官方校验：nav 接口（第三方校验不可用时的兜底） ----
    async Task<string> OfficialBiliCookieCheckAsync()
    {
        try
        {
            JsonElement nav = await BiliOfficialGetAsync(BiliApiBase + "/x/web-interface/nav");
            bool isLogin = nav.TryGetProperty("isLogin", out JsonElement loginElement) && loginElement.ValueKind == JsonValueKind.True;
            return isLogin ? "本机 Cookie 登录态有效：" + S(nav, "uname") : "本机 Cookie 已失效，请重新扫码登录";
        }
        catch (Exception error)
        {
            return "Cookie 有效性验证失败：" + error.Message;
        }
    }

    // ---- 搜索官方容灾：平台公开接口 ----
    async Task<List<(string Id, string Name, string Singer)>> OfficialSearchAsync(string platform, string keyword)
    {
        List<(string, string, string)> results = new();
        if (platform == "163")
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "https://music.163.com/api/search/get");
            request.Headers.Referrer = new Uri("https://music.163.com/");
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["s"] = keyword,
                ["type"] = "1",
                ["limit"] = "5"
            });
            string body = await (await Http.SendAsync(request)).Content.ReadAsStringAsync();
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement songs = doc.RootElement.GetProperty("result").GetProperty("songs").Clone();
            foreach (JsonElement song in songs.EnumerateArray())
            {
                string singer = "";
                if (song.TryGetProperty("artists", out JsonElement artists) && artists.ValueKind == JsonValueKind.Array && artists.GetArrayLength() > 0)
                {
                    singer = artists[0].GetProperty("name").GetString() ?? "";
                }
                results.Add((GetNumericField(song, "id").ToString(CultureInfo.InvariantCulture), GetStringField(song, "name"), singer));
            }
        }
        else if (platform == "qq")
        {
            using HttpRequestMessage request = new(HttpMethod.Get,
                "https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?format=json&key=" + Uri.EscapeDataString(keyword));
            request.Headers.Referrer = new Uri("https://y.qq.com/");
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            string body = await (await Http.SendAsync(request)).Content.ReadAsStringAsync();
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement items = doc.RootElement.GetProperty("data").GetProperty("song").GetProperty("itemlist").Clone();
            foreach (JsonElement item in items.EnumerateArray())
            {
                // 实测 smartbox 的 itemlist 字段是 mid/name（老写法 songmid/songname 在这接口上取不到，
                // 会静默给个空 id，后面详情与签名全废），两个名字都认一下
                string songMid = GetStringField(item, "mid");
                if (songMid.Length == 0)
                {
                    songMid = GetStringField(item, "songmid");
                }
                string songName = GetStringField(item, "name");
                if (songName.Length == 0)
                {
                    songName = GetStringField(item, "songname");
                }
                results.Add((songMid, songName, GetStringField(item, "singer")));
            }
        }
        else if (platform == "kugou")
        {
            // 有的网络对 mobilecdn.kugou.com 的证书链不认（日志里就是 SSL 信任失败），
            // 这条只查公开搜索结果、不带登录态，HTTPS 失败时退回 HTTP 再试一次
            string path = "api/v3/search/song?format=json&pagesize=5&page=1&keyword=" + Uri.EscapeDataString(keyword);
            string kugouBody = "";
            Exception kugouError = null;
            foreach (string scheme in new[] { "https", "http" })
            {
                try
                {
                    using HttpRequestMessage request = new(HttpMethod.Get, scheme + "://mobilecdn.kugou.com/" + path);
                    request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
                    using HttpResponseMessage kugou = await Http.SendAsync(request);
                    if (!kugou.IsSuccessStatusCode)
                    {
                        kugouError = new Exception("HTTP " + (int)kugou.StatusCode);
                        continue;
                    }
                    string body = await kugou.Content.ReadAsStringAsync();
                    using (JsonDocument probe = JsonDocument.Parse(body))
                    {
                        if (!probe.RootElement.TryGetProperty("data", out _))
                        {
                            kugouError = new Exception("返回里没有 data");
                            continue;
                        }
                    }
                    kugouBody = body;
                    kugouError = null;
                    break;
                }
                catch (Exception error)
                {
                    kugouError = error;
                }
            }
            if (kugouError != null && kugouBody.Length == 0)
            {
                throw new Exception("酷狗这个搜索接口在当前网络连不上（" + kugouError.Message.Split('\n')[0] + "），搜歌先换 163 或 qq");
            }
            using JsonDocument doc = JsonDocument.Parse(kugouBody);
            JsonElement infoList = doc.RootElement.GetProperty("data").GetProperty("info").Clone();
            foreach (JsonElement item in infoList.EnumerateArray())
            {
                results.Add((GetStringField(item, "hash"), GetStringField(item, "songname"), GetStringField(item, "singername")));
            }
        }
        else
        {
            throw new Exception("官方搜索不支持该平台：" + platform);
        }
        return results;
    }

    // ---- 音乐卡官方容灾：构造 OneBot 标准音乐消息段 ----
    async Task<JsonObject> BuildOfficialMusicSegmentAsync(string platform, string id, string title)
    {
        string normalized = (platform ?? "163").Trim().ToLowerInvariant();
        if (normalized == "netease")
        {
            normalized = "163";
        }
        if (normalized == "163" || normalized == "qq")
        {
            // 官方模板类型：协议端自己生成卡片
            string songKey = id.Trim();
            bool idValid = normalized == "163" ? songKey.All(char.IsDigit) : songKey.Length == 14;
            if (idValid == false)
            {
                List<(string Id, string Name, string Singer)> hits = await OfficialSearchAsync(normalized, id);
                if (hits.Count == 0)
                {
                    throw new Exception("官方搜索没找到歌曲：" + id);
                }
                songKey = hits[0].Id;
            }
            return new JsonObject
            {
                ["type"] = "music",
                ["data"] = new JsonObject
                {
                    ["type"] = normalized,
                    ["id"] = songKey
                }
            };
        }

        // bilibili / kugou：custom 音乐段（官方无模板类型）
        Dictionary<string, string> info = await ResolveInfoAsync(normalized, id, title);
        string audio = "";
        if (normalized == "bilibili")
        {
            try
            {
                Match bvidMatch = Regex.Match(info.GetValueOrDefault("jump") ?? "", "BV[0-9A-Za-z]{10}");
                if (bvidMatch.Success)
                {
                    JsonElement view = await BiliOfficialGetAsync(BiliApiBase + "/x/web-interface/view?bvid=" + bvidMatch.Value);
                    long cid = GetNumericField(view, "cid");
                    JsonElement play = await BiliOfficialGetAsync(BiliApiBase + "/x/player/playurl?bvid=" + bvidMatch.Value
                        + "&cid=" + cid + "&qn=64&fnval=16");
                    if (play.TryGetProperty("dash", out JsonElement dash)
                        && dash.TryGetProperty("audio", out JsonElement dashAudio)
                        && dashAudio.ValueKind == JsonValueKind.Array && dashAudio.GetArrayLength() > 0)
                    {
                        audio = dashAudio[0].TryGetProperty("base_url", out JsonElement audioUrl) ? audioUrl.GetString() ?? "" : "";
                    }
                    else if (play.TryGetProperty("durl", out JsonElement playDurl) && playDurl.ValueKind == JsonValueKind.Array && playDurl.GetArrayLength() > 0)
                    {
                        audio = playDurl[0].TryGetProperty("url", out JsonElement playUrl) ? playUrl.GetString() ?? "" : "";
                    }
                }
            }
            catch
            {
                // 直链失败则降级为不可播放卡片
            }
        }
        else
        {
            // kugou 官方无公开直链：降级为跳转卡（audio 指向页面）
            audio = info.GetValueOrDefault("url") ?? "";
        }
        // SnowLuma 校验 custom 音乐段必须有非空 url/audio/title，拿不到播放直链时退回跳转地址，
        // 否则整条消息会被 1400 原子拒绝（NapCat 与 LLOneBot 容忍空 audio）
        string jumpUrl = info.GetValueOrDefault("jump") ?? "";
        if (audio.Length == 0)
        {
            audio = jumpUrl;
        }
        return new JsonObject
        {
            ["type"] = "music",
            ["data"] = new JsonObject
            {
                ["type"] = "custom",
                ["url"] = jumpUrl,
                ["audio"] = audio,
                ["title"] = info.GetValueOrDefault("song") ?? "未知",
                ["content"] = info.GetValueOrDefault("singer") ?? "",
                ["image"] = info.GetValueOrDefault("cover") ?? ""
            }
        };
    }

    static string FormatSeconds(long totalSeconds)
    {
        if (totalSeconds <= 0)
        {
            return "N/A";
        }
        return (totalSeconds / 60).ToString(CultureInfo.InvariantCulture) + ":"
            + (totalSeconds % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    class PageMeta { public string title = ""; public string desc = ""; public string image = ""; }

    async Task<PageMeta> FetchMetaAsync(string url)
    {
        var m = new PageMeta();
        try
        {
            // 页面抓取只给8秒：国外站连不上时别拖满20秒全局超时。
            // 走 SafeFetchAsync：链接是用户给的，必须逐跳校验重定向和内网地址
            FetchResult page = await SafeFetchAsync(url, null, TimeSpan.FromSeconds(8), true);
            string html = DecodeBody(page.Bytes, page.ContentType);
            // 和 ArkLinkMeta 共用同一套 meta 解析，避免两处正则各写一份、修一处漏一处
            ArkLinkInfo meta = ArkFreeSources.ParseOpenGraph(html, url);
            m.title = meta.Title;
            m.desc = meta.Description;
            m.image = meta.Image;
            if (string.IsNullOrWhiteSpace(m.image))
            {
                Match lm = Regex.Match(html, "<link[^>]+rel=[\"'][^\"']*icon[^\"']*[\"'][^>]*?href=[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase);
                if (!lm.Success) lm = Regex.Match(html, "<link[^>]+href=[\"']([^\"']+)[\"'][^>]*?rel=[\"'][^\"']*icon[^\"']*[\"']", RegexOptions.IgnoreCase);
                if (lm.Success)
                {
                    // [静默] 解析失败按无此项处理
                    try { m.image = new Uri(new Uri(url), lm.Groups[1].Value).ToString(); } catch { }
                }
            }
        }
        catch (Exception ex) { logger.LogWarning("抓网页meta失败：" + ex.Message); }
        // 自抓没拿到标题：再用 OIAPI 的网页信息接口补一次（免 key、国内直连，只给文字）
        if (string.IsNullOrWhiteSpace(m.title) && Configuration.EnableOiApiMeta)
        {
            try
            {
                ArkLinkInfo viaOi = ArkFreeSources.ParseOiApiWebInfo(
                    await GetJsonAsync(ArkFreeSources.OiApiWebInfoUrl(url), "oiapi.net"), url);
                m.title = viaOi.Title;
                if (string.IsNullOrWhiteSpace(m.desc)) m.desc = viaOi.Description;
            }
            catch (Exception oiError) { logger.LogWarning("OIAPI 抓网页meta失败：" + oiError.Message); }
        }
        // 页面抓不到（超时/被墙）也必须给非空预览：签名端空值当缺参，直接用站点favicon
        if (string.IsNullOrWhiteSpace(m.image))
        {
            // [静默] 解析失败按无此项处理
            try { m.image = new Uri(new Uri(url), "/favicon.ico").ToString(); } catch { }
        }
        return m;
    }

    // 传歌名不是ID时统一走搜索接口拿第一条：第三方多节点 → 公共免费源 → 官方搜索
    async Task<(string id, string title, string author, string cover)> SearchFirstAsync(string pf, string kw)
    {
        try
        {
            JsonElement data = await SearchRawAsync(pf, kw);
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            {
                throw new Exception("搜索没结果：" + kw);
            }
            JsonElement d = data[0];
            string G(string k) => d.TryGetProperty(k, out var v) ? (v.GetString() ?? "") : "";
            return (G("id"), G("title"), G("author"), G("cover"));
        }
        catch (Exception thirdPartyError)
        {
            ArkPublicSong publicHit = await PublicFirstSongAsync(pf, kw);
            if (publicHit != null)
            {
                logger.LogInformation("按歌名找 id 用了公共免费源（{Source} {Keyword}）", publicHit.Source, kw);
                return (publicHit.Id, publicHit.Name, publicHit.Artist, publicHit.Cover);
            }
            // 公共源也没结果时才用官方搜索兜住；官方没有封面字段，后面详情接口会补
            List<(string Id, string Name, string Singer)> official = await OfficialSearchAsync(pf, kw);
            if (official.Count == 0)
            {
                throw new Exception("搜索没结果（第三方：" + thirdPartyError.Message + "；公共源、官方也没搜到）");
            }
            (string Id, string Name, string Singer) first = official[0];
            return (first.Id, first.Name, first.Singer, "");
        }
    }

    // 公共免费源的第一条：163 走 GD Studio → VKeys，qq 走 VKeys；酷狗没有可用的公共搜索源
    async Task<ArkPublicSong> PublicFirstSongAsync(string pf, string keyword)
    {
        if ((keyword ?? "").Trim().Length == 0)
        {
            return null;
        }
        if (pf == "163")
        {
            if (Configuration.EnableGdStudioMusic)
            {
                List<ArkPublicSong> gd = await GdStudioSearchAsync(keyword, 1);
                if (gd.Count > 0)
                {
                    return gd[0];
                }
            }
            if (Configuration.EnableVKeysMusic)
            {
                List<ArkPublicSong> vk = await VKeysSearchAsync(ArkPublicMusic.VKeysNetease, keyword);
                if (vk.Count > 0)
                {
                    return vk[0];
                }
            }
            return null;
        }
        if (pf == "qq" && Configuration.EnableVKeysMusic)
        {
            List<ArkPublicSong> vk = await VKeysSearchAsync(ArkPublicMusic.VKeysTencent, keyword);
            if (vk.Count > 0)
            {
                return vk[0];
            }
        }
        return null;
    }

    // 详情接口的第三方兜底：用第三方搜索端的 id= 参数再问一次（不同平台返回形状不一，做宽松映射）
    async Task<Dictionary<string, string>> SearchDetailFallbackAsync(string pf, string id, string format, string jump, string playUrl)
    {
        try
        {
            JsonElement data = await SearchDataAsync(pf, "id=" + Uri.EscapeDataString(id));
            JsonElement d = data;
            if (d.ValueKind == JsonValueKind.Array)
            {
                if (d.GetArrayLength() == 0)
                {
                    return null;
                }
                d = d[0];
            }
            if (d.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            string title = Field(d, "title", "song", "name");
            string singer = Field(d, "author", "singer", "artist");
            string cover = Field(d, "cover", "pic", "picUrl", "img");
            string url = Field(d, "url", "play_url", "music_url");
            string link = Field(d, "link", "jump", "jump_url");
            if (title.Length == 0 || singer.Length == 0)
            {
                return null;
            }
            // 节点忽略 id 参数时会按别的方式返回一条，链接里对不上 id 就不是这首歌，宁可不给
            if (id.Length >= 6 && link.Length > 0 && link.IndexOf(id, StringComparison.OrdinalIgnoreCase) < 0)
            {
                logger.LogWarning("详情返回的链接对不上 id（{Platform} {Id} -> {Link}），丢弃", pf, id, link);
                return null;
            }
            return new Dictionary<string, string>
            {
                ["song"] = title,
                ["singer"] = singer,
                ["cover"] = cover,
                ["format"] = format,
                ["url"] = url.Length > 0 ? url : playUrl,
                ["jump"] = link.Length > 0 ? link : jump,
            };
        }
        catch (Exception fallbackError)
        {
            logger.LogWarning("详情第三方兜底失败（{Platform} {Id}）：{Msg}", pf, id, fallbackError.Message);
            return null;
        }
    }

    static string Field(JsonElement element, params string[] names)
    {
        foreach (string name in names)
        {
            if (element.TryGetProperty(name, out JsonElement value))
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    string text = value.GetString() ?? "";
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }
                else if (value.ValueKind == JsonValueKind.Number)
                {
                    return value.GetRawText();
                }
            }
        }
        return "";
    }

    // ---- 公共音乐平台容灾：洛苏API（点歌详情）/ 糖豆子API（QQ 搜索） ----

    static string LuoSuPath(string platform)
    {
        return platform switch
        {
            "163" => "/api/wymusic/",
            "qq" => "/api/qqmusic/",
            "kugou" => "/api/kgmusic/",
            _ => "",
        };
    }

    // 洛苏点歌：一次请求就能拿到歌名/歌手/封面/播放直链，适合按歌名解析详情
    async Task<Dictionary<string, string>> LuoSuSongAsync(string platform, string keyword, int index = 1)
    {
        if (Configuration.EnablePublicMusicApis == false)
        {
            return null;
        }
        string path = LuoSuPath(platform);
        if (path.Length == 0 || (keyword ?? "").Trim().Length == 0)
        {
            return null;
        }
        try
        {
            string baseUrl = (Configuration.LuoSuBaseUrl ?? "").Trim().TrimEnd('/');
            if (baseUrl.Length == 0)
            {
                return null;
            }
            string url = WithQuery(baseUrl + path,
                "ss=" + Uri.EscapeDataString(keyword.Trim())
                + "&n=" + Math.Max(1, index).ToString(CultureInfo.InvariantCulture)
                + "&format=json");
            string body = await Http.GetStringAsync(url);
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || ReadCode(root) != 200)
            {
                return null;
            }
            JsonElement data = root.GetProperty("data");
            if (data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            string song = Field(data, "name");
            string singer = Field(data, "singer");
            string cover = Field(data, "cover_url");
            string play = Field(data, "play_url");
            string id = platform == "qq" ? Field(data, "songmid", "id")
                : platform == "kugou" ? Field(data, "songmid", "hash", "id")
                : Field(data, "id", "songmid");
            string jump;
            if (platform == "163")
            {
                jump = "https://music.163.com/song?id=" + id;
            }
            else if (platform == "qq")
            {
                jump = "https://y.qq.com/n/ryqq/songDetail/" + id;
            }
            else
            {
                jump = "https://www.kugou.com/song/#hash=" + id;
            }
            if (song.Length == 0 || singer.Length == 0)
            {
                return null;
            }
            return new Dictionary<string, string>
            {
                ["song"] = song,
                ["singer"] = singer,
                ["cover"] = cover,
                ["format"] = platform == "163" ? "netease" : platform,
                ["url"] = play.Length > 0 ? play : jump,
                ["jump"] = jump,
            };
        }
        catch (Exception luosuError)
        {
            logger.LogWarning("洛苏API 点歌失败（{Platform} {Keyword}）：{Msg}", platform, keyword, luosuError.Message);
            return null;
        }
    }

    // 搜歌兜底：洛苏列表 + 糖豆子（QQ），返回可直接展示的行
    async Task<string> PublicMusicSearchLinesAsync(string pf, string keyword)
    {
        if (Configuration.EnablePublicMusicApis == false)
        {
            return null;
        }
        try
        {
            string path = LuoSuPath(pf);
            string baseUrl = (Configuration.LuoSuBaseUrl ?? "").Trim().TrimEnd('/');
            if (path.Length > 0 && baseUrl.Length > 0)
            {
                string url = WithQuery(baseUrl + path,
                    "ss=" + Uri.EscapeDataString(keyword) + "&format=json&t=5");
                string body = await Http.GetStringAsync(url);
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && ReadCode(root) == 200)
                {
                    JsonElement songs = JsonValueOrDefault(root, "data", "songs");
                    if (songs.ValueKind == JsonValueKind.Array && songs.GetArrayLength() > 0)
                    {
                        List<string> lines = new() { "洛苏API：" };
                        foreach (JsonElement song in songs.EnumerateArray())
                        {
                            lines.Add(Field(song, "index") + " | " + Field(song, "name")
                                + " - " + Field(song, "artists"));
                        }
                        return string.Join("\n", lines);
                    }
                }
            }
        }
        catch (Exception luosuError)
        {
            logger.LogWarning("洛苏API 搜歌失败：{Msg}", luosuError.Message);
        }
        if (pf == "qq")
        {
            try
            {
                string baseUrl = (Configuration.TangDouZiBaseUrl ?? "").Trim().TrimEnd('/');
                if (baseUrl.Length > 0)
                {
                    string url = WithQuery(baseUrl + "/a/qqmusic.php",
                        "nr=" + Uri.EscapeDataString(keyword) + "&return=json");
                    string body = await Http.GetStringAsync(url);
                    using JsonDocument doc = JsonDocument.Parse(body);
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                    {
                        List<string> lines = new() { "糖豆子API：" };
                        int count = 0;
                        foreach (JsonElement song in root.EnumerateArray())
                        {
                            if (count++ >= 5)
                            {
                                break;
                            }
                            string share = Field(song, "share");
                            Match idMatch = Regex.Match(share, @"songid=(\d+)");
                            lines.Add((idMatch.Success ? idMatch.Groups[1].Value : "?")
                                + " | " + Field(song, "name") + " - " + Field(song, "singer"));
                        }
                        return string.Join("\n", lines);
                    }
                }
            }
            catch (Exception tangError)
            {
                logger.LogWarning("糖豆子API 搜歌失败：{Msg}", tangError.Message);
            }
        }
        return await ExtraPublicSearchLinesAsync(pf, keyword);
    }

    // 再加几家：GD Studio（网易云）与 VKeys（网易云/QQ），只补搜索、按各自平台给可用的 id
    async Task<string> ExtraPublicSearchLinesAsync(string pf, string keyword)
    {
        List<ArkPublicSong> hits = new();
        string name = "";
        if (pf == "163")
        {
            hits = await GdStudioSearchAsync(keyword, 5);
            name = "GD Studio";
            if (hits.Count == 0)
            {
                hits = await VKeysSearchAsync(ArkPublicMusic.VKeysNetease, keyword);
                name = "VKeys";
            }
        }
        else if (pf == "qq")
        {
            hits = await VKeysSearchAsync(ArkPublicMusic.VKeysTencent, keyword);
            name = "VKeys";
        }
        if (hits.Count > 0)
        {
            List<string> lines = new() { name + "：" };
            lines.AddRange(hits.Take(5).Select(hit => hit.Line()));
            return string.Join("\n", lines);
        }
        // 酷我的 id 不是网易云/QQ 的 id，当 id 发卡会串歌，所以只给歌名让人当关键词用
        List<ArkPublicSong> kuwo = await KuwoSearchAsync(keyword, 5);
        if (kuwo.Count == 0)
        {
            return null;
        }
        List<string> kuwoLines = new() { "酷我（曲库不同，用这些歌名当关键词发卡）：" };
        kuwoLines.AddRange(kuwo.Take(5).Select(hit => hit.Name + (hit.Artist.Length > 0 ? " - " + hit.Artist : "")));
        return string.Join("\n", kuwoLines);
    }

    static JsonElement JsonValueOrDefault(JsonElement root, params string[] path)
    {
        JsonElement current = root;
        foreach (string key in path)
        {
            if (current.ValueKind != JsonValueKind.Object || current.TryGetProperty(key, out JsonElement next) == false)
            {
                return JsonDocument.Parse("null").RootElement.Clone();
            }
            current = next;
        }
        return current;
    }

    async Task<Dictionary<string, string>> ResolveInfoAsync(string platform, string id, string title)
    {
        var info = new Dictionary<string, string>();
        string original = (id ?? "").Trim();
        platform = (platform ?? "163").Trim().ToLowerInvariant();
        if (platform == "163")
        {
            if (!id.All(char.IsDigit))
            {
                var r = await SearchFirstAsync("163", id);
                id = r.id;
                if (string.IsNullOrWhiteSpace(title)) title = r.title;
            }
            string jumpUrl = "https://music.163.com/song?id=" + id;
            string outerUrl = "https://music.163.com/song/media/outer/url?id=" + id + ".mp3";

            // 顺序固定：签名主站 → 公共免费接口（洛苏 / GD Studio）→ 官方详情
            Dictionary<string, string> sign = await SearchDetailFallbackAsync("163", id, "netease", jumpUrl, outerUrl);
            if (sign != null)
            {
                logger.LogInformation("网易云详情走签名站（id {Id}）", id);
                return sign;
            }
            Dictionary<string, string> luosu = await LuoSuSongAsync("163", original);
            if (luosu != null)
            {
                logger.LogInformation("网易云详情已用洛苏API兜底（{Keyword}）", original);
                return luosu;
            }
            Dictionary<string, string> gd = await GdStudioSongAsync(original);
            if (gd != null)
            {
                logger.LogInformation("网易云详情已用 GD Studio 兜底（{Keyword}）", original);
                return gd;
            }
            // 酷我不能按网易云 id 查，拿不到歌名就跳过（纯数字 id 又没给 title 时搜出来的是别的歌）
            string kuwoKeyword = original.All(char.IsDigit)
                ? (title ?? "").Trim()
                : original;
            if (kuwoKeyword.Length > 0)
            {
                Dictionary<string, string> kuwo = await KuwoSongAsync(kuwoKeyword, "netease");
                if (kuwo != null)
                {
                    logger.LogInformation("网易云详情已用酷我兜底（{Keyword}）", kuwoKeyword);
                    return kuwo;
                }
            }
            // 友链免费源：御坂（网易云）→ 鼬神（咪咕）→ 月下独酌（酷我）
            Dictionary<string, string> extra = await ExtraSongAsync(kuwoKeyword, "netease");
            if (extra != null)
            {
                return extra;
            }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://music.163.com/api/song/detail/?ids=[" + id + "]");
                req.Headers.Referrer = new Uri("https://music.163.com/");
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
                string body = await (await Http.SendAsync(req)).Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                JsonElement songs = doc.RootElement.GetProperty("songs");
                JsonElement s = songs[0];
                // 详情接口偶尔会回多条（同名/专辑），按请求的 id 精确挑，别拿第一条凑数
                if (long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long wantedId)
                    && songs.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement candidate in songs.EnumerateArray())
                    {
                        if (GetNumericField(candidate, "id") == wantedId)
                        {
                            s = candidate;
                            break;
                        }
                    }
                }
                info["song"] = s.GetProperty("name").GetString() ?? "未知歌曲";
                info["singer"] = string.Join("/", s.GetProperty("artists").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
                info["cover"] = s.TryGetProperty("album", out var alb) && alb.TryGetProperty("picUrl", out var pu) ? pu.GetString() ?? "" : "";
            }
            catch (Exception detailError)
            {
                logger.LogWarning("网易云详情失败（id {Id}）：{Msg}", id, detailError.Message);
                throw new Exception("拿不到网易云歌曲详情（id " + id + "）：签名站、洛苏、GD Studio、酷我、友链免费源、官方详情都没拿到——"
                    + detailError.Message + "\n换个 id 或改用歌名搜索；接口被风控时过一会儿再试");
            }
            info["format"] = "netease";
            info["url"] = outerUrl;
            info["jump"] = jumpUrl;
        }
        else if (platform == "bilibili")
        {
            try
            {
                if (!id.StartsWith("BV", StringComparison.OrdinalIgnoreCase))
                {
                    var hits = await BiliSearchAsync(id);
                    string pick = null;
                    var words = id.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var (bv, vt) in hits)
                    {
                        if (words.Length > 0 && words.All(w => vt.Contains(w))) { pick = bv; break; }
                    }
                    if (pick == null && hits.Count > 0) pick = hits[0].bv;
                    if (pick == null) throw new Exception("没搜到匹配的视频");
                    id = pick;
                }
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.bilibili.com/x/web-interface/view?bvid=" + id);
                req.Headers.Referrer = new Uri("https://www.bilibili.com/video/" + id);
                req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                req.Headers.TryAddWithoutValidation("Cookie", "buvid3=1; b_nut=1");
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
                string body = await (await Http.SendAsync(req)).Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                var dd = doc.RootElement.GetProperty("data");
                string pic = dd.GetProperty("pic").GetString() ?? "";
                if (pic.StartsWith("//")) pic = "https:" + pic;
                info["song"] = dd.GetProperty("title").GetString() ?? "未知视频";
                info["singer"] = dd.GetProperty("owner").GetProperty("name").GetString() ?? "bilibili";
                info["cover"] = pic;
            }
            catch (Exception detailError)
            {
                logger.LogWarning("B站视频详情失败（{Id}）：{Msg}", id, detailError.Message);
                throw new Exception("拿不到 B站视频详情（" + id + "）：" + detailError.Message
                    + "\n确认 BV 号没过期，或改用 BiliParse 先解析链接");
            }
            info["url"] = "https://www.bilibili.com/video/" + id;
            info["jump"] = "https://www.bilibili.com/video/" + id;
            info["format"] = "bilibili";
        }
        else if (platform == "qq")
        {
            if (id.Length != 14)
            {
                var r = await SearchFirstAsync("qq", id);
                if (!string.IsNullOrWhiteSpace(r.id)) id = r.id;
                if (string.IsNullOrWhiteSpace(title)) title = r.title;
            }
            string jumpUrl = "https://y.qq.com/n/ryqq/songDetail/" + id;

            // 顺序固定：签名主站 → 洛苏 → VKeys → 官方详情
            Dictionary<string, string> sign = await SearchDetailFallbackAsync("qq", id, "qq", jumpUrl, "");
            if (sign != null)
            {
                // 签名站不给播放地址时用详情页顶上，空值会被签名端当缺参
                if (string.IsNullOrWhiteSpace(sign.GetValueOrDefault("url"))) sign["url"] = jumpUrl;
                logger.LogInformation("QQ音乐详情走签名站（{Id}）", id);
                return sign;
            }
            Dictionary<string, string> luosu = await LuoSuSongAsync("qq", original);
            if (luosu != null)
            {
                logger.LogInformation("QQ音乐详情已用洛苏API兜底（{Keyword}）", original);
                return luosu;
            }
            // 酷我给 mp3 直链，比 VKeys 的纯元数据实用；songmid 查不了酷我，只能用歌名
            bool originalIsSongMid = original.Length == 14 && original.All(char.IsLetterOrDigit);
            string kuwoKeyword = originalIsSongMid ? (title ?? "").Trim() : original;
            if (kuwoKeyword.Length > 0)
            {
                Dictionary<string, string> kuwo = await KuwoSongAsync(kuwoKeyword, "qq");
                if (kuwo != null)
                {
                    logger.LogInformation("QQ音乐详情已用酷我兜底（{Keyword}）", kuwoKeyword);
                    return kuwo;
                }
            }
            // 洛苏 QQ 的 cookie 池常失效：再用 VKeys 拿元数据与封面，卡片按跳转处理
            Dictionary<string, string> vkeys = await VKeysSongAsync(original);
            if (vkeys != null)
            {
                logger.LogInformation("QQ音乐详情已用 VKeys 兜底（{Keyword}）", original);
                return vkeys;
            }
            // 友链免费源：御坂（网易云）→ 鼬神（咪咕）→ 月下独酌（酷我）
            Dictionary<string, string> extra = await ExtraSongAsync(kuwoKeyword, "qq");
            if (extra != null)
            {
                return extra;
            }
            try
            {
                string u = "https://c.y.qq.com/v8/fcg-bin/fcg_play_single_song.fcg?songmid=" + id + "&platform=yqq&format=json&inCharset=utf8&outCharset=utf-8";
                using var req = new HttpRequestMessage(HttpMethod.Get, u);
                req.Headers.Referrer = new Uri("https://y.qq.com/");
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
                string body = await (await Http.SendAsync(req)).Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                JsonElement dataArr = doc.RootElement.GetProperty("data");
                JsonElement dd = dataArr[0];
                if (dataArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement candidate in dataArr.EnumerateArray())
                    {
                        string mid = GetStringField(candidate, "mid");
                        if (mid.Length == 0)
                        {
                            mid = GetStringField(candidate, "songmid");
                        }
                        if (mid.Equals(id, StringComparison.OrdinalIgnoreCase))
                        {
                            dd = candidate;
                            break;
                        }
                    }
                }
                string albid = dd.GetProperty("album").GetProperty("mid").GetString() ?? "";
                info["song"] = dd.GetProperty("title").GetString() ?? "未知歌曲";
                info["singer"] = string.Join("/", dd.GetProperty("singer").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
                info["cover"] = "https://y.qq.com/music/photo_new/T002R300x300M000" + albid + ".jpg";
            }
            catch (Exception detailError)
            {
                logger.LogWarning("QQ音乐详情失败（{Id}）：{Msg}", id, detailError.Message);
                throw new Exception("拿不到 QQ音乐歌曲详情（" + id + "）：签名站、洛苏、VKeys、友链免费源、官方详情都没拿到——"
                    + detailError.Message + "\n确认 songmid 是否正确，或改用歌名搜索");
            }
            info["url"] = jumpUrl;
            info["jump"] = jumpUrl;
            info["format"] = "qq";
        }
        else if (platform == "kugou")
        {
            // 酷狗：列表模式搜索没有 cover，且签名端要求 url 为播放地址；
            // 统一先拿到 hash（传歌名先搜），再用 hash 走详情接口（id 参数）拿直链/封面/播放页
            if (Regex.IsMatch(id, "^[0-9A-Fa-f]{32}$") == false)
            {
                var r = await SearchFirstAsync("kugou", id);
                if (!string.IsNullOrWhiteSpace(r.id)) id = r.id;
            }
            string songName, singerName, kugouCover, playUrl;
            string pageUrl = "https://www.kugou.com/song/#hash=" + id;
            try
            {
                JsonElement dd = await SearchDataAsync("kugou", "id=" + Uri.EscapeDataString(id));
                string D(string k) => dd.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                songName = D("title");
                singerName = D("author");
                kugouCover = D("cover").Length > 0 ? D("cover").Replace("{size}", "480") : "";
                playUrl = D("url");
                if (D("link").Length > 0) pageUrl = D("link");
            }
            catch (Exception detailError)
            {
                logger.LogWarning("酷狗详情失败（hash {Id}）：{Msg}", id, detailError.Message);
                Dictionary<string, string> luosu = await LuoSuSongAsync("kugou", original);
                if (luosu != null)
                {
                    logger.LogInformation("酷狗详情已用洛苏API兜底（{Keyword}）", original);
                    return luosu;
                }
                // hash 查不了酷我，只能用歌名
                bool originalIsHash = Regex.IsMatch(original, "^[0-9A-Fa-f]{32}$");
                string kuwoKeyword = originalIsHash ? (title ?? "").Trim() : original;
                if (kuwoKeyword.Length > 0)
                {
                    Dictionary<string, string> kuwo = await KuwoSongAsync(kuwoKeyword, "kugou");
                    if (kuwo != null)
                    {
                        logger.LogInformation("酷狗详情已用酷我兜底（{Keyword}）", kuwoKeyword);
                        return kuwo;
                    }
                }
                // 友链免费源：御坂（网易云）→ 鼬神（咪咕）→ 月下独酌（酷我）
                Dictionary<string, string> extra = await ExtraSongAsync(kuwoKeyword, "kugou");
                if (extra != null)
                {
                    return extra;
                }
                throw new Exception("拿不到酷狗歌曲详情（hash " + id + "）：" + detailError.Message
                    + "\n没有播放地址和封面就没法发音乐卡，确认 hash 或改用歌名搜索");
            }
            if (songName.Length == 0) songName = "酷狗音乐";
            if (singerName.Length == 0) singerName = "酷狗音乐";
            if (playUrl.Length == 0) playUrl = pageUrl;
            if (!string.IsNullOrWhiteSpace(title)) songName = title;
            info["song"] = songName;
            info["singer"] = singerName;
            info["cover"] = kugouCover;
            info["url"] = playUrl.Length > 0 ? playUrl : pageUrl;
            info["jump"] = pageUrl;
            info["format"] = "kugou";
        }
        else throw new Exception("不支持的平台：" + platform);

        if (!string.IsNullOrEmpty(title) && platform != "kugou" && platform != "qq" && platform != "bilibili") info["song"] = title;
        return info;
    }

    async Task<string> SignAsync(string platform, string id, string title)
    {
        var info = await ResolveInfoAsync(platform, id, title);
        // 死链签出来的卡点开没声音：先探一次，播不了就换源（B站是视频页，不用探）
        if (!string.Equals(info.GetValueOrDefault("format"), "bilibili", StringComparison.OrdinalIgnoreCase))
        {
            info["url"] = await RepairPlayUrlAsync(info.GetValueOrDefault("url"), info.GetValueOrDefault("jump"),
                info.GetValueOrDefault("song"), info.GetValueOrDefault("singer"));
        }
        // 签名端所有参数必填且空值当缺失：封面为空时回落抓播放页的 og:image。
        // 免费源关掉就不抓页面，行为要跟开关一致
        if (string.IsNullOrWhiteSpace(info.GetValueOrDefault("cover")) && Configuration.EnableFreeSources)
        {
            var meta = await FetchMetaAsync(info.GetValueOrDefault("jump") ?? "");
            if (!string.IsNullOrWhiteSpace(meta.image)) info["cover"] = meta.image;
            // 抓页面也拿不到封面时，再用 iTunes 公开接口按「歌名 歌手」兜一次
            if (string.IsNullOrWhiteSpace(info.GetValueOrDefault("cover")))
            {
                try
                {
                    string keyword = ((info.GetValueOrDefault("song") ?? "") + " " + (info.GetValueOrDefault("singer") ?? "")).Trim();
                    if (keyword.Length > 0)
                    {
                        List<ArkTrackInfo> hits = ArkFreeSources.ParseItunes(
                            await GetJsonAsync(ArkFreeSources.ItunesSearchUrl(keyword), "itunes.apple.com"));
                        string cover = hits.FirstOrDefault(hit => hit.Cover.Length > 0)?.Cover ?? "";
                        if (cover.Length > 0)
                        {
                            info["cover"] = cover;
                            logger.LogInformation("封面已用 iTunes 兜底（{Keyword}）", keyword);
                        }
                    }
                }
                catch (Exception coverError)
                {
                    logger.LogWarning("iTunes 封面兜底失败：{Msg}", coverError.Message);
                }
            }
        }
        // 缺字段不再拿"未知"糊过去：签出来的是一张信息错的卡，不如明确报错让人换参数
        if (string.IsNullOrWhiteSpace(info.GetValueOrDefault("cover")))
        {
            throw new Exception("拿不到封面（详情接口没给，免费源抓页面又" +
                (Configuration.EnableFreeSources ? "失败" : "关着") + "），签名端会拒收；确认链接可访问后重试");
        }
        if (string.IsNullOrWhiteSpace(info.GetValueOrDefault("song")))
        {
            throw new Exception("详情里没有歌名，没法做卡片标题；确认 id 或直接用歌名搜索");
        }
        if (string.IsNullOrWhiteSpace(info.GetValueOrDefault("singer")))
        {
            throw new Exception("详情里没有歌手/作者，没法做卡片副标题；确认 id 或改用歌名搜索");
        }
        // 依次尝试：主站 → 备用站 → OIAPI 公共音乐卡签名。
        // 全失败才抛出去，SendArkCard 仍会接住并退到 OneBot 标准音乐段。
        List<SignNode> nodes = await MusicNodesAsync();
        if (nodes.Count == 0)
        {
            throw new Exception("音乐卡签名节点一个都没配置：先填第三方接口基地址，或填备用签名基地址");
        }
        List<string> errors = new();
        foreach (SignNode node in nodes)
        {
            string cooling = NodeBlocked(node.Url);
            if (cooling != null)
            {
                errors.Add(node.Name + "：" + cooling);
                continue;
            }
            try
            {
                string card = node.Builtin
                    ? await SignMusicOnBuiltinAsync(node, info)
                    : await SignMusicOnNodeAsync(node, info);
                MarkSignOk(node.Url);
                return card;
            }
            catch (Exception nodeError)
            {
                MarkSignFailed(node.Url, nodeError.Message);
                errors.Add(node.Name + "：" + nodeError.Message);
                logger.LogWarning("音乐卡节点 {Node} 失败：{Msg}", node.Name, nodeError.Message);
            }
        }
        throw new Exception("所有音乐卡签名节点都失败（" + string.Join("；", errors) + "）");
    }

    async Task<string> SignMusicOnNodeAsync(SignNode node, Dictionary<string, string> info)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Dictionary<string, string> q = new(info);
            // 每个节点用自己那份 key，避免主站 key 被带到备用站
            q.Remove("key");
            if (!string.IsNullOrWhiteSpace(node.ApiKey))
            {
                q["key"] = node.ApiKey;
            }
            string query = string.Join("&", q.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value ?? "")));
            string fullUrl = WithQuery(node.Url, query);
            string body;
            try
            {
                body = await Http.GetStringAsync(fullUrl);
            }
            catch (Exception requestError)
            {
                // TLS 握手失败/连接重置这类抖动，立刻补一次再说；还不行才判这个节点失败
                if (attempt == 0 && IsTransientTransportError(requestError))
                {
                    logger.LogWarning("音乐卡节点 {Node} 传输层失败，马上重试一次：{Msg}", node.Name, ErrorChain(requestError));
                    await Task.Delay(300);
                    continue;
                }
                throw new Exception("连不上：" + ErrorChain(requestError), requestError);
            }
            using JsonDocument doc = JsonDocument.Parse(body);
            if (Ok(doc.RootElement))
            {
                return NormalizeMusicCard(doc.RootElement.GetProperty("data"), info.GetValueOrDefault("song") ?? "");
            }
            string msg = ReadMsg(doc.RootElement);
            // 缓存的接口后缀失效（服务端报 API 不存在）：清掉该节点缓存重探一次
            if (attempt == 0 && msg.Contains("不存在") && node.BaseUrl.Length > 0)
            {
                await RefitAsync(node.BaseUrl, "ark", node.ApiKey);
                node = node with { Url = JoinUrl(node.BaseUrl, SfxOf(node.BaseUrl, "ark")) };
                continue;
            }
            logger.LogWarning("音乐卡节点 {Node} 签名失败：{Msg} | {Url}", node.Name, msg.Length > 0 ? msg : "（无说明）", MaskKey(fullUrl));
            throw new Exception("接口回 code=" + ReadCode(doc.RootElement) + (msg.Length > 0 ? "：" + msg : ""));
        }
        throw new Exception("重试后仍失败");
    }

    // OIAPI 公共签名：免 key，成功码是 1，data 直接是卡片对象；格式枚举要 163 而不是 netease
    async Task<string> SignMusicOnBuiltinAsync(SignNode node, Dictionary<string, string> info)
    {
        Dictionary<string, string> q = new()
        {
            ["url"] = info.GetValueOrDefault("url") ?? "",
            ["song"] = info.GetValueOrDefault("song") ?? "",
            ["singer"] = info.GetValueOrDefault("singer") ?? "",
            ["cover"] = info.GetValueOrDefault("cover") ?? "",
            ["jump"] = info.GetValueOrDefault("jump") ?? "",
            ["format"] = BuiltinFormat(info.GetValueOrDefault("format") ?? ""),
        };
        if (!string.IsNullOrWhiteSpace(node.ApiKey))
        {
            q["key"] = node.ApiKey;
        }
        string query = string.Join("&", q.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value ?? "")));
        string fullUrl = WithQuery(node.Url, query);
        string body;
        try
        {
            body = await Http.GetStringAsync(fullUrl);
        }
        catch (Exception requestError)
        {
            throw new Exception("连不上：" + ErrorChain(requestError), requestError);
        }
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        bool ok = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("code", out JsonElement code)
            && code.ValueKind == JsonValueKind.Number
            && code.GetInt32() is 1 or 200 or 0;
        if (!ok)
        {
            throw new Exception("接口回 code=" + ReadCode(root) + "：" + ReadMsg(root));
        }
        if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind == JsonValueKind.Null)
        {
            throw new Exception("公共签名没回 data");
        }
        return NormalizeMusicCard(data, info.GetValueOrDefault("song") ?? "");
    }

    static string BuiltinFormat(string format)
    {
        string normalized = (format ?? "").Trim().ToLowerInvariant();
        return normalized == "netease" ? "163" : normalized;
    }

    // 把各家的 data（对象 / JSON 字符串 / 数组）统一成一张可直塞的卡片
    static string NormalizeMusicCard(JsonElement data, string fallbackSong)
    {
        string raw = CardJsonFrom(data);
        JsonNode node = JsonNode.Parse(raw);
        if (node is not JsonObject)
        {
            throw new Exception("签名接口回的卡片不是 JSON 对象");
        }
        if (node["meta"] is JsonObject)
        {
            string songName = fallbackSong;
            try
            {
                string title = node["meta"]!["music"]!["title"]!.GetValue<string>();
                if (title.Length > 0)
                {
                    songName = title;
                }
            }
            catch
            {
                // 拿不到标题就用搜索/详情里的歌名
            }
            node["prompt"] = "[分享]" + songName;
            if (node["ver"] == null)
            {
                node["ver"] = "0.0.0.1";
            }
            if (node["view"] == null)
            {
                node["view"] = "music";
            }
        }
        return node.ToJsonString();
    }

    static string CardJsonFrom(JsonElement data)
    {
        return data.ValueKind switch
        {
            JsonValueKind.String => data.GetString() ?? "",
            JsonValueKind.Array when data.GetArrayLength() > 0 => CardJsonFrom(data[0]),
            JsonValueKind.Object => data.GetRawText(),
            _ => throw new Exception("签名接口回的数据不是卡片"),
        };
    }

    static int ReadCode(JsonElement root)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty("code", out JsonElement code)
           && code.ValueKind == JsonValueKind.Number ? code.GetInt32() : -1;

    static string ReadMsg(JsonElement root)
    {
        string msg = GetStringField(root, "msg");
        return msg.Length > 0 ? msg : GetStringField(root, "message");
    }

    // 某个节点的接口后缀被服务端判为不存在：只清这个节点的缓存并重新探测
    async Task RefitAsync(string baseUrl, string role, string apiKey)
    {
        string norm = NormBase(baseUrl);
        if (norm.Length == 0)
        {
            return;
        }
        _sfxBackup.Remove(norm + "|" + role);
        if (norm == NormBase(Configuration.BaseUrl))
        {
            _sfx.Remove(role);
        }
        string[] cands = _cands.TryGetValue(role, out string[] known) ? known : new[] { role };
        await Fit(role, cands, ProbeOf(role), norm, apiKey);
    }

    private static ClientWebSocket _sharedWs;
    private static readonly SemaphoreSlim _wsLock = new(1, 1);
    static string providerName = "";
    static bool providerResolved;

    async Task<(bool Success, string Message)> SendJsonAsync(long target, bool isGroup, string cardJson)
    {
        (bool success, string message, _) = await SendJsonDetailedAsync(target, isGroup, cardJson);
        return (success, message);
    }

    /// <summary>同上，但多回一个 Definite：true 表示协议端明确拒收/静默丢弃，消息肯定没发出去；
    /// false 表示连接异常或超时，消息可能已经送达，不能再用文本补发（会重复）。</summary>
    async Task<(bool Success, string Message, bool Definite)> SendJsonDetailedAsync(long target, bool isGroup, string cardJson)
    {
        JsonObject jsonSegment = new()
        {
            ["type"] = "json",
            ["data"] = new JsonObject { ["data"] = cardJson }
        };
        JsonArray segments = new();
        segments.Add(jsonSegment);
        return await SendSegmentsDetailedAsync(target, isGroup, segments);
    }

    string ProviderLabel() => providerName.Length > 0 ? providerName : "协议端";

    // 三端都回 app_name（NapCat.Onebot / LLOneBot / SnowLuma），报错风格不同所以失败信息要带署名
    async Task ResolveProviderAsync()
    {
        if (providerResolved)
        {
            return;
        }
        providerResolved = true;
        try
        {
            (int retcode, string message, JsonElement data) = await SendActionAsync("get_version_info", new JsonObject());
            if (retcode != 0)
            {
                throw new Exception(message);
            }
            providerName = (GetStringField(data, "app_name") + " " + GetStringField(data, "name")
                + " " + GetStringField(data, "vendor")).Trim();
            logger.LogInformation("[ShareArk] 协议端：{Provider} {Version}",
                providerName.Length > 0 ? providerName : "未识别", GetStringField(data, "app_version"));
        }
        catch (Exception versionError)
        {
            logger.LogInformation("[ShareArk] 未能识别协议端：{Message}", versionError.Message);
        }
    }

    // 发一段消息。三端对不认识的消息段处理方式完全不同：
    // NapCat 抛"未知的消息类型"回 1200、SnowLuma 整条原子拒绝回 1400、
    // LLOneBot 直接丢掉该段但照发其余内容并回 retcode 0——所以成功也必须验 message_id。
    async Task<(bool Success, string Message)> SendSegmentsAsync(long target, bool isGroup, JsonArray segments)
    {
        (bool success, string message, _) = await SendSegmentsDetailedAsync(target, isGroup, segments);
        return (success, message);
    }

    /// <summary>发送段消息并区分失败性质：协议端拒收 / 静默丢弃算 Definite（肯定没发出去），
    /// 连接异常与超时算不确定——后者不能补发，否则用户会收到两条。</summary>
    async Task<(bool Success, string Message, bool Definite)> SendSegmentsDetailedAsync(long target, bool isGroup, JsonArray segments)
    {
        await ResolveProviderAsync();
        string action = isGroup ? "send_group_msg" : "send_private_msg";
        string idKey = isGroup ? "group_id" : "user_id";
        JsonObject parameters = new()
        {
            [idKey] = target,
            ["message"] = segments
        };
        try
        {
            (int retcode, string message, JsonElement data) = await SendActionAsync(action, parameters);
            if (retcode != 0)
            {
                return (false, ProviderLabel() + " 返回 " + retcode + "：" + message + FailureHint(retcode), true);
            }
            // 三端成功都会带 message_id；回成功却没有它，说明这一段被静默丢弃了
            if (data.ValueKind != JsonValueKind.Object || data.TryGetProperty("message_id", out _) == false)
            {
                return (false, ProviderLabel() + " 回成功但没给 message_id，卡片段很可能被静默丢弃"
                    + "（LLOneBot 对不认识的消息段不报错直接丢；音乐卡片还需在 LLOneBot 里配置签名地址）", true);
            }
            return (true, "", true);
        }
        catch (Exception sendError)
        {
            // 超时/断连：消息可能已经到了，交给调用方决定，不能当"肯定没发"处理
            return (false, sendError.Message, false);
        }
    }

    string FailureHint(int retcode) => retcode switch
    {
        1404 => "（" + ProviderLabel() + " 未实现该接口）",
        // 1400=SnowLuma 的 UNKNOWN_TYPE/BAD_REQUEST，1200=NapCat 的未知消息类型：都是整条被拒
        1400 or 1200 => "（" + ProviderLabel() + " 不认识这个消息段类型，整条消息已退回；卡片段用 json 三端都认）",
        _ => ""
    };

    async Task<(int Retcode, string Message, JsonElement Data)> SendActionAsync(string action, JsonObject parameters)
    {
        await _wsLock.WaitAsync();
        try
        {
            Exception lastError = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return await SendActionOnceAsync(action, parameters);
                }
                catch (Exception attemptError)
                {
                    lastError = attemptError;
                    _sharedWs?.Dispose();
                    _sharedWs = null;
                }
            }
            throw new Exception(action + " 失败：" + lastError!.Message);
        }
        finally
        {
            _wsLock.Release();
        }
    }

    async Task<(int Retcode, string Message, JsonElement Data)> SendActionOnceAsync(string action, JsonObject parameters)
    {
        // 装了 Suran.QChat 就共用它的连接；没装/没启用才用下面的独立连接
        object? sharedClient = ChatActivity == null ? null : SharedQChatBridge.FindClient(ChatActivity);
        if (sharedClient != null)
            return ParseSharedResponse(await SharedQChatBridge.CallRawAsync(sharedClient, action, parameters));

        if (_sharedWs == null || _sharedWs.State != WebSocketState.Open)
        {
            _sharedWs?.Dispose();
            ClientWebSocket connection = new();
            using CancellationTokenSource connectTimeout = new(TimeSpan.FromSeconds(10));
            await ConnectOneBotAsync(connection, connectTimeout.Token);
            _sharedWs = connection;
        }

        string echo = Guid.NewGuid().ToString();
        JsonObject payload = new()
        {
            ["action"] = action,
            ["params"] = parameters,
            ["echo"] = echo
        };
        byte[] recvBuf = new byte[64 * 1024];
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(15));
        await _sharedWs.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(payload.ToJsonString())),
            WebSocketMessageType.Text, true, cts.Token);

        while (cts.IsCancellationRequested == false)
        {
            MemoryStream buffer = new();
            WebSocketReceiveResult received;
            do
            {
                received = await _sharedWs.ReceiveAsync(new ArraySegment<byte>(recvBuf), cts.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    throw new Exception("协议端关闭了连接");
                }
                buffer.Write(recvBuf, 0, received.Count);
            } while (received.EndOfMessage == false);

            using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
            // 事件推送与别的响应都会路过，只认自己 echo 的那一条
            if (doc.RootElement.TryGetProperty("echo", out JsonElement echoElement) == false
                || echoElement.GetString() != echo)
            {
                continue;
            }
            return ParseSharedResponse(Encoding.UTF8.GetString(buffer.ToArray()));
        }
        throw new Exception("等协议端响应超时");
    }

    /// <summary>解析协议端动作响应：共享连接和独立连接返回格式一致，都走这里。</summary>
    (int Retcode, string Message, JsonElement Data) ParseSharedResponse(string responseText)
    {
        using JsonDocument doc = JsonDocument.Parse(responseText);
        int retcode = doc.RootElement.TryGetProperty("retcode", out JsonElement retcodeElement)
            && retcodeElement.ValueKind == JsonValueKind.Number ? retcodeElement.GetInt32() : -1;
        string message = GetStringField(doc.RootElement, "message");
        // SnowLuma 的失败包只填 wording，LLOneBot/NapCat 两个键都填
        if (message.Length == 0)
            message = GetStringField(doc.RootElement, "wording");
        JsonElement data = doc.RootElement.TryGetProperty("data", out JsonElement dataElement)
            ? dataElement.Clone() : JsonDocument.Parse("null").RootElement.Clone();
        return (retcode, message, data);
    }
}