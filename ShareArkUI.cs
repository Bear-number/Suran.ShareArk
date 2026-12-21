using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Alife.Framework;
using AntDesign;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace Suran.ShareArk;

/// <summary>
/// 分享卡的设置页。
///
/// 原来是一份 1666 行的 razor 生成代码：23 个配置项逐个手写 FormItem，
/// 加一个字段就得再插一段，而且每次都得对着一堆 #line 指令改。
/// 现在配置部分交给 SuranUiKit 按 `分组·名称` 自动生成，
/// 这里只留真正属于本插件的两件事——探测接口通不通，以及把报告显示出来。
/// </summary>
public sealed class ShareArkUI : ModuleUIBase<ShareArkModule, ShareArkConfig>
{
    [Inject]
    public IMessageService MessageService { get; set; } = default!;

    bool probingBase;
    bool probingAll;
    string report;
    bool promptPreview;
    string promptNote = "";
    bool[,]? qrModules;
    string qrKey = "";
    string qrNote = "";
    bool qrBusy;

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        if (Configuration == null)
        {
            b.AddContent(0, "配置未加载");
            return;
        }

        SuranUiKit.Render(this, StateHasChanged, b, Configuration,
            "QQ 分享卡片",
            "自己完成音乐卡与分享卡签名并直塞协议端，不依赖协议端的签名地址配置",
            actions:
            [
                new SuranUiKit.UiAction(probingBase ? "探测中…" : "探测基地址", async () => { await RunProbeBase(); return ""; }),
                new SuranUiKit.UiAction(probingAll ? "列举中…" : "全部探测", async () => { await RunProbeAll(); return ""; }),
            ],
            notice: report,
            rowTail: BuildPromptRowTail,
            quickActions: QuickActions(),
            extra: BuildQrPanel);
    }

    // ==================== 快捷操作 ====================

    IReadOnlyList<SuranUiKit.QuickAction> QuickActions() =>
    [
        new("音乐与卡片", "搜歌", "返回 ID | 歌名 - 歌手，拿去发卡",
            [
                new("keyword", "关键词", "歌名/关键词"),
                new("platform", "平台", "163/qq/kugou", "163"),
            ],
            v => Run(() => Module!.SearchMusic(v[0], Blank(v[1])))),

        new("音乐与卡片", "发音乐/视频卡", "id 为歌曲ID或BV号，直接发到QQ",
            [
                new("platform", "平台", "163/qq/bilibili/kugou", "163"),
                new("id", "ID", "歌曲ID或BV号"),
                new("targetId", "目标", "群号/QQ号"),
                new("type", "类型", "group/private", "group"),
                new("title", "标题", "可留空"),
            ],
            v => Run(() => Module!.SendArkCard(v[0], v[1], Long(v[2]), Blank(v[3]), Blank(v[4])))),

        new("音乐与卡片", "发通用分享卡", "任意网页链接，拼成分享卡发到QQ",
            [
                new("url", "链接", "https://…"),
                new("title", "标题", "可留空自动抓"),
                new("desc", "描述", "可留空自动抓"),
                new("preview", "预览图", "可留空"),
                new("prompt", "提示文本", "可留空"),
                new("targetId", "目标", "群号/QQ号"),
                new("type", "类型", "group/private", "group"),
            ],
            v => Run(() => Module!.SendShareCard(v[0], Blank(v[1]), Blank(v[2]), Blank(v[3]), Blank(v[4]), Long(v[5]), Blank(v[6])))),

        new("B站", "B站链接解析", "视频/短链/专栏/番剧/直播间",
            [
                new("url", "链接", "B站链接"),
                new("action", "动作", "detail/play", "detail"),
                new("qn", "清晰度", "80/64/32/16", "80"),
            ],
            v => Run(() => Module!.BiliParse(v[0], Blank(v[1]), Int(v[2])))),

        new("B站", "UP主更新查询", "填 mid，可翻页",
            [
                new("uid", "UP主mid", "数字 mid"),
                new("type", "过滤", "all/video/article", "all"),
                new("offset", "翻页", "上次结果里的 next_offset"),
            ],
            v => Run(() => Module!.BiliUpdates(NeedLong(v[0], "UP主mid"), Blank(v[1]), Blank(v[2])))),

        new("B站", "B站热门推荐", "popular/index/related",
            [
                new("action", "动作", "popular/index/related", "popular"),
                new("bvid", "BV号", "related 时必填"),
                new("page", "页码", "默认1", "1"),
            ],
            v => Run(() => Module!.BiliHotRecommend(Blank(v[0]), Blank(v[1]), Int(v[2]) ?? 1))),

        new("B站", "B站用户信息", "填 UID，返回等级/粉丝/认证",
            [
                new("uid", "UID", "用户 mid"),
            ],
            v => Run(() => Module!.BiliUserInfo(NeedLong(v[0], "UID")))),

        new("B站", "Cookie刷新", "用本机 Cookie 走 B站官方续期",
            [
                new("action", "动作", "refresh/check", "refresh"),
            ],
            v => Run(() => Module!.BiliCookieRefresh(Blank(v[0])))),

        new("B站", "Cookie管理", "操作本机 cookies.json",
            [
                new("action", "动作", "list/check/parse/delete/save", "list"),
                new("cookieString", "Cookie串", "save 时填 k1=v1; k2=v2"),
            ],
            v => Run(() => Module!.BiliCookie(Blank(v[0]), Blank(v[1])))),

        new("数据查询", "IP查询", "留空查本机出口 IP",
            [
                new("ip", "IP", "可留空"),
            ],
            v => Run(() => Module!.IpLookup(Blank(v[0])))),

        new("数据查询", "豆瓣影视图书", "作品名或豆瓣条目链接",
            [
                new("query", "作品", "作品名/豆瓣链接"),
                new("kind", "类型", "movie/tv/book/music", "movie"),
                new("targetId", "目标", "群号/QQ号，留空不发卡"),
                new("type", "类型", "group/private", "group"),
            ],
            v => Run(() => Module!.ArkDouban(v[0], Blank(v[1]), Long(v[2]), Blank(v[3])))),

        new("数据查询", "热榜", "douyin/baidu/bili/all",
            [
                new("platform", "平台", "douyin/baidu/bili/all", "douyin"),
                new("limit", "条数", "1-30", "10"),
            ],
            v => Run(() => Module!.ArkHotList(Blank(v[0]), Int(v[1]) ?? 10))),

        new("数据查询", "快递查询", "留空公司自动识别",
            [
                new("number", "单号", "快递单号"),
                new("company", "公司", "可留空"),
            ],
            v => Run(() => Module!.ArkExpress(v[0], Blank(v[1])))),

        new("数据查询", "天气", "留空用配置里的默认城市",
            [
                new("city", "城市", "如 上海"),
                new("targetId", "目标", "群号/QQ号，留空不发卡"),
                new("type", "类型", "group/private", "group"),
            ],
            v => Run(() => Module!.ArkWeather(Blank(v[0]), Long(v[1]), Blank(v[2])))),

        new("图片", "网页截图", "把网页截成图片发到QQ",
            [
                new("url", "链接", "https://…"),
                new("fullPage", "整页", "true/false", "true"),
                new("width", "宽度", "默认1920"),
                new("format", "格式", "png/jpeg", "png"),
                new("targetId", "目标", "群号/QQ号"),
                new("type", "类型", "group/private", "group"),
            ],
            v => Run(() => Module!.ArkWebShot(v[0], Long(v[4]), Blank(v[5]), Bool(v[1], true), Int(v[2]) ?? 0, Blank(v[3])))),

        new("图片", "文本转图片", "Markdown/HTML 渲染成图片发到QQ",
            [
                new("text", "内容", "要渲染的文本/Markdown/HTML"),
                new("mode", "模式", "md/html", "md"),
                new("format", "格式", "png/jpeg", "png"),
                new("targetId", "目标", "群号/QQ号"),
                new("type", "类型", "group/private", "group"),
            ],
            v => Run(() => Module!.ArkText2Img(v[0], Long(v[3]), Blank(v[4]), Blank(v[1]), Blank(v[2])))),
    ];

    // ==================== B站扫码登录（本地画码） ====================

    void BuildQrPanel(RenderTreeBuilder b, SuranUiKit.RenderSlot slot)
    {
        int i = slot.Index;
        b.OpenElement(i++, "div");
        b.AddAttribute(i++, "class", "br-panel");
        b.OpenElement(i++, "div");
        b.AddAttribute(i++, "class", "br-panel-header");
        b.OpenElement(i++, "h3");
        b.AddAttribute(i++, "class", "br-panel-title");
        b.AddContent(i++, "B站扫码登录");
        b.CloseElement();
        b.CloseElement();
        b.OpenElement(i++, "p");
        b.AddAttribute(i++, "class", "br-note");
        b.AddContent(i++, "本地画二维码：点「显示二维码」，手机 B站 App 扫完点「检查扫码」自动收 Cookie。");
        b.CloseElement();

        b.OpenElement(i++, "div");
        b.AddAttribute(i++, "style", "display:flex;gap:8px;flex-wrap:wrap;margin:2px 0 8px;");

        b.OpenElement(i++, "button");
        b.AddAttribute(i++, "type", "button");
        b.AddAttribute(i++, "class", "br-button br-small br-primary");
        b.AddAttribute(i++, "disabled", qrBusy);
        b.AddAttribute(i++, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, async _ =>
        {
            ShareArkModule module = Module;
            if (module == null)
            {
                qrNote = "角色未激活：先在对话里启动角色，再回来扫码";
                StateHasChanged();
                return;
            }
            qrBusy = true;
            StateHasChanged();
            try
            {
                (string url, string key) = await module.CreateQrLoginAsync();
                qrModules = ArkQrCode.Encode(url);
                qrKey = key;
                qrNote = "二维码已生成，用手机 B站 App 扫一下；扫完点「检查扫码」。";
            }
            catch (Exception ex)
            {
                qrModules = null;
                qrKey = "";
                qrNote = "生成二维码失败：" + ex.Message;
            }
            finally
            {
                qrBusy = false;
                StateHasChanged();
            }
        }));
        b.AddContent(i++, "显示二维码");
        b.CloseElement();

        b.OpenElement(i++, "button");
        b.AddAttribute(i++, "type", "button");
        b.AddAttribute(i++, "class", "br-button br-small br-ghost");
        b.AddAttribute(i++, "disabled", qrBusy || qrKey.Length == 0);
        b.AddAttribute(i++, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, async _ =>
        {
            ShareArkModule module = Module;
            if (module == null || qrKey.Length == 0)
                return;
            qrBusy = true;
            StateHasChanged();
            try
            {
                string text = await module.PollQrLoginAsync(qrKey);
                qrNote = text;
                if (text.StartsWith("登录成功", StringComparison.Ordinal))
                {
                    qrModules = null;
                    qrKey = "";
                }
            }
            catch (Exception ex)
            {
                qrNote = "检查扫码失败：" + ex.Message;
            }
            finally
            {
                qrBusy = false;
                StateHasChanged();
            }
        }));
        b.AddContent(i++, "检查扫码");
        b.CloseElement();
        b.CloseElement();   // 按钮行

        if (qrModules != null)
        {
            int size = qrModules.GetLength(0);
            b.OpenElement(i++, "div");
            b.AddAttribute(i++, "style", "display:flex;justify-content:center;padding:6px 0 2px;");
            b.OpenElement(i++, "svg");
            b.AddAttribute(i++, "viewBox", "0 0 " + (size + 8).ToString(CultureInfo.InvariantCulture)
                + " " + (size + 8).ToString(CultureInfo.InvariantCulture));
            b.AddAttribute(i++, "width", "220");
            b.AddAttribute(i++, "height", "220");
            b.AddAttribute(i++, "shape-rendering", "crispEdges");
            b.AddAttribute(i++, "style", "background:#fff;border-radius:14px;padding:8px;");
            b.OpenElement(i++, "rect");
            b.AddAttribute(i++, "width", (size + 8).ToString(CultureInfo.InvariantCulture));
            b.AddAttribute(i++, "height", (size + 8).ToString(CultureInfo.InvariantCulture));
            b.AddAttribute(i++, "fill", "#fff");
            b.CloseElement();
            b.OpenElement(i++, "path");
            b.AddAttribute(i++, "d", QrPath(qrModules));
            b.AddAttribute(i++, "fill", "#000");
            b.CloseElement();
            b.CloseElement();
            b.CloseElement();
        }

        if (qrNote.Length > 0)
        {
            b.OpenElement(i++, "pre");
            b.AddAttribute(i++, "class", "su-result");
            b.AddContent(i++, qrNote);
            b.CloseElement();
        }

        b.CloseElement();
        slot.Index = i;
    }

    /// <summary>每个深色格画成 1×1 方块，合成一条 path（四周留 4 格白边）</summary>
    static string QrPath(bool[,] modules)
    {
        StringBuilder path = new();
        int size = modules.GetLength(0);
        for (int row = 0; row < size; row++)
        {
            for (int col = 0; col < size; col++)
            {
                if (modules[row, col])
                {
                    path.Append('M').Append(col + 4).Append(' ').Append(row + 4).Append("h1v1h-1z");
                }
            }
        }
        return path.ToString();
    }

    Task<string> Run(Func<Task> action) => Module == null
        ? Task.FromResult("角色未激活：先在对话里启动角色，再回来操作")
        : Module.QuickRunAsync(action);

    static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null! : value.Trim();

    static long? Long(string? value) => long.TryParse((value ?? "").Trim(), out long parsed) ? parsed : null;

    static int? Int(string? value) => int.TryParse((value ?? "").Trim(), out int parsed) ? parsed : null;

    static bool Bool(string? value, bool fallback) => bool.TryParse((value ?? "").Trim(), out bool parsed) ? parsed : fallback;

    static long NeedLong(string? value, string label) => long.TryParse((value ?? "").Trim(), out long parsed)
        ? parsed
        : throw new Exception(label + "要填数字");

    /// <summary>主提示词字段下面挂四个按钮：填入默认模板、恢复默认提示词、查看提示词、重新注入。</summary>
    void BuildPromptRowTail(RenderTreeBuilder b, int seq, string fieldName)
    {
        if (fieldName != nameof(ShareArkConfig.MainPrompt))
            return;

        int k = seq;
        string current = (Configuration.MainPrompt ?? "").Trim().Length > 0
            ? Configuration.MainPrompt
            : ShareArkModule.DefaultMainPrompt;

        b.OpenElement(k++, "div");
        b.AddAttribute(k++, "style", "display:flex;gap:8px;flex-wrap:wrap;margin-top:8px;");

        b.OpenElement(k++, "button");
        b.AddAttribute(k++, "type", "button");
        b.AddAttribute(k++, "class", "br-button br-small br-ghost");
        b.AddAttribute(k++, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, _ =>
        {
            Configuration.MainPrompt = ShareArkModule.DefaultMainPrompt;
            promptNote = "已填入默认模板，点「重新注入」生效。";
            StateHasChanged();
        }));
        b.AddContent(k++, "填入默认模板");
        b.CloseElement();

        b.OpenElement(k++, "button");
        b.AddAttribute(k++, "type", "button");
        b.AddAttribute(k++, "class", "br-button br-small br-ghost");
        b.AddAttribute(k++, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, _ =>
        {
            Configuration.MainPrompt = "";
            promptNote = "已恢复默认提示词，点「重新注入」生效。";
            StateHasChanged();
        }));
        b.AddContent(k++, "恢复默认提示词");
        b.CloseElement();

        b.OpenElement(k++, "button");
        b.AddAttribute(k++, "type", "button");
        b.AddAttribute(k++, "class", "br-button br-small br-ghost");
        b.AddAttribute(k++, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, _ =>
        {
            promptPreview = !promptPreview;
            StateHasChanged();
        }));
        b.AddContent(k++, promptPreview ? "收起提示词" : "查看提示词");
        b.CloseElement();

        b.OpenElement(k++, "button");
        b.AddAttribute(k++, "type", "button");
        b.AddAttribute(k++, "class", "br-button br-small br-ghost");
        b.AddAttribute(k++, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, _ =>
        {
            ShareArkModule module = Module;
            if (module == null)
                promptNote = "模块还没激活，激活角色后再注入";
            else
            {
                module.ReinjectPrompt(Configuration.MainPrompt);
                promptNote = "已按编辑框里的内容重新注入；要让下次启动也生效，点「保存并生效」。";
            }
            StateHasChanged();
        }));
        b.AddContent(k++, "重新注入");
        b.CloseElement();

        b.CloseElement();   // 按钮行

        if (promptPreview)
        {
            b.OpenElement(k++, "pre");
            b.AddAttribute(k++, "class", "br-textarea");
            b.AddAttribute(k++, "style", "white-space:pre-wrap;overflow:auto;max-height:340px;margin:8px 0 0;");
            b.AddContent(k++, current);
            b.CloseElement();
            b.OpenElement(k++, "p");
            b.AddAttribute(k++, "class", "br-note");
            b.AddContent(k++, (Configuration.MainPrompt ?? "").Trim().Length > 0
                ? "上面是编辑框里的提示词，会整份注入系统提示词。"
                : "还没自定义，上面就是内置模板；点「填入默认模板」可以改进编辑框再调。");
            b.CloseElement();
        }

        if (promptNote.Length > 0)
        {
            b.OpenElement(k++, "p");
            b.AddAttribute(k++, "class", "br-note");
            b.AddContent(k++, promptNote);
            b.CloseElement();
        }
    }

    /// <summary>没填任何接口地址就探测，只会得到一堆"连不上"，先挡住</summary>
    bool HasAnyApiConfig() =>
        !string.IsNullOrWhiteSpace(Configuration.BaseUrl)
        || !string.IsNullOrWhiteSpace(Configuration.MusicArkUrl)
        || !string.IsNullOrWhiteSpace(Configuration.ShareArkUrl)
        || !string.IsNullOrWhiteSpace(Configuration.SearchUrl)
        || !string.IsNullOrWhiteSpace(Configuration.BackupBaseUrls)
        || !string.IsNullOrWhiteSpace(Configuration.ExtraMusicSignUrls)
        || !string.IsNullOrWhiteSpace(Configuration.ExtraShareSignUrls)
        || Configuration.EnablePublicMusicApis
        || (Configuration.EnableBuiltinMusicSign && !string.IsNullOrWhiteSpace(Configuration.BuiltinMusicArkUrl));

    async Task RunProbeBase()
    {
        if (Module == null)
        {
            await MessageService.WarningAsync("角色激活后才能探测喵！");
            return;
        }
        if (!HasAnyApiConfig())
        {
            await MessageService.WarningAsync("请先填写第三方接口基地址或手动接口地址喵！");
            return;
        }

        probingBase = true;
        try
        {
            report = await Module.ProbeBaseReportAsync();
            await MessageService.SuccessAsync("探测完成喵！");
        }
        catch (Exception ex)
        {
            report = ex.Message;
            await MessageService.ErrorAsync("探测失败: " + ex.Message);
        }
        finally
        {
            probingBase = false;
            StateHasChanged();
        }
    }

    async Task RunProbeAll()
    {
        if (Module == null)
        {
            await MessageService.WarningAsync("角色激活后才能探测喵！");
            return;
        }
        if (string.IsNullOrWhiteSpace(Configuration.BaseUrl))
        {
            await MessageService.WarningAsync("列出全部接口需要先填写第三方接口基地址喵！");
            return;
        }

        probingAll = true;
        try
        {
            report = await Module.ProbeAllReportAsync();
            await MessageService.SuccessAsync("列举完成喵！");
        }
        catch (Exception ex)
        {
            report = ex.Message;
            await MessageService.ErrorAsync("列举失败: " + ex.Message);
        }
        finally
        {
            probingAll = false;
            StateHasChanged();
        }
    }
}
