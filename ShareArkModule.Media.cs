using System;
using System.ComponentModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Alife.Function.FunctionCaller;

namespace Suran.ShareArk;

/// <summary>
/// 咸鱼免费图片接口：网页截图（url2img）与文本转图片（text2img）。
/// 两个接口都是 POST JSON，成功时直接回图片二进制，失败回 {code,msg} JSON。
/// </summary>
public partial class ShareArkModule
{
    const string XianyuDefaultBase = "https://apii.xianyuw.cn/api/v1";

    [XmlFunction(FunctionMode.OneShot)]
    [Description("网页截图：把指定网页截成图片发到QQ。给网页链接和目标，支持整页截图、视口宽度、png/jpeg")]
    public async Task ArkWebShot(
        [Description("要截图的网页链接，http/https")] string url,
        [Description("目标群号或QQ号")] long? targetId = null,
        [Description("group或private，默认group")] string type = null,
        [Description("是否截整页，默认true")] bool fullPage = true,
        [Description("视口宽度，默认1920")] int width = 0,
        [Description("图片格式 png/jpeg，默认png")] string format = null)
    {
        if (Gate(Configuration.EnableArkWebShot, "网页截图")) return;
        string targetUrl = (url ?? "").Trim();
        if (targetUrl.Length == 0)
            throw new Exception("要给网页链接");
        await VerifyPublicUriAsync(targetUrl);

        JsonObject payload = new()
        {
            ["url"] = targetUrl,
            ["fullPage"] = fullPage,
            ["format"] = ImageFormatOf(format),
            // 客户端超时 20 秒，让服务端在 18 秒前收手并回 JSON 错误
            ["timeout"] = 18000,
        };
        if (width > 0)
            payload["width"] = width;

        (byte[] bytes, string mime) = await PostImageApiAsync("url2img", payload);
        await SendImageAsync("网页截图", bytes, mime, targetId, type);
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("文本转图片：把文本、Markdown 或 HTML 渲染成图片发到QQ")]
    public async Task ArkText2Img(
        [Description("要渲染的文本内容")] string text,
        [Description("目标群号或QQ号")] long? targetId = null,
        [Description("group或private，默认group")] string type = null,
        [Description("渲染模式：md(Markdown)/html，默认md")] string mode = null,
        [Description("图片格式 png/jpeg，默认png")] string format = null)
    {
        if (Gate(Configuration.EnableArkText2Img, "文本转图片")) return;
        string content = text ?? "";
        if (content.Trim().Length == 0)
            throw new Exception("要给要渲染的文本");

        string renderMode = (mode ?? "").Trim().ToLowerInvariant();
        JsonObject payload = new()
        {
            ["text"] = content,
            ["mode"] = renderMode == "html" ? "html" : "md",
            ["format"] = ImageFormatOf(format),
        };

        (byte[] bytes, string mime) = await PostImageApiAsync("text2img", payload);
        await SendImageAsync("图片", bytes, mime, targetId, type);
    }

    static string ImageFormatOf(string format)
    {
        string f = (format ?? "").Trim().ToLowerInvariant();
        return f is "jpeg" or "jpg" ? "jpeg" : "png";
    }

    async Task<(byte[] Bytes, string Mime)> PostImageApiAsync(string path, JsonObject payload)
    {
        string baseUrl = BaseOrEmpty();
        if (baseUrl.Length == 0)
            baseUrl = XianyuDefaultBase;
        string url = baseUrl.TrimEnd('/') + "/" + path;
        string keyQuery = KeyQ();
        if (keyQuery.Length > 0)
            url = WithQuery(url, keyQuery.TrimEnd('&'));

        using StringContent content = new(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = await Http.PostAsync(url, content, cts.Token);
        string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        byte[] body = await response.Content.ReadAsByteArrayAsync(cts.Token);

        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && body.Length > 0)
            return (body, contentType.ToLowerInvariant());

        string message = "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            message = ReadMsg(doc.RootElement);
            if (message.Length == 0)
                message = GetStringField(doc.RootElement, "message");
        }
        catch (JsonException)
        {
            // 不是 JSON 就按 HTTP 状态报
        }
        if (message.Length == 0)
            message = "HTTP " + (int)response.StatusCode + "，返回的不是图片（" + (contentType.Length > 0 ? contentType : "未知类型") + "）";
        throw new Exception(path + " 接口失败：" + Brief(message));
    }

    async Task SendImageAsync(string label, byte[] bytes, string mime, long? targetId, string type)
    {
        if (targetId == null)
            throw new Exception("没给目标，发群里还是私聊得说一个");
        long target = targetId.Value;
        bool isGroup = !string.Equals(type, "private", StringComparison.OrdinalIgnoreCase);

        JsonArray segments = new()
        {
            new JsonObject
            {
                ["type"] = "image",
                ["data"] = new JsonObject
                {
                    ["file"] = "base64://" + Convert.ToBase64String(bytes)
                }
            }
        };
        (bool success, string message, _) = await SendSegmentsDetailedAsync(target, isGroup, segments);
        if (!success)
            throw new Exception(label + "发送失败：" + Brief(message));
        Say(label + "已发出（" + bytes.Length / 1024 + " KB，格式 " + mime + "）");
    }
}
