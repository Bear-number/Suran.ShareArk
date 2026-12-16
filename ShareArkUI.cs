using System;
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
            rowTail: BuildPromptRowTail);
    }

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
