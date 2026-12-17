using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Suran.ShareArk;

/// <summary>
/// 本机 B 站登录 Cookie（Storage/ShareArk/cookies.json）：字段 + refresh_token + savedAt。
/// 只用于本机官方接口请求，不会主动发到对话；第三方接口要用的凭据另走 bili-user-cookie 导入。
/// </summary>
public sealed class ArkBiliAuth
{
    /// <summary>扫完码后 B站会换发新键名，收的时候按字段名收；这些是风控指纹，不落盘</summary>
    static readonly string[] IgnoreNames = ["buvid3", "buvid4", "b_nut", "fingerprint", "_uuid", "sid"];

    readonly string path;
    readonly Dictionary<string, string> cookies = new(StringComparer.Ordinal);

    ArkBiliAuth(string folder)
    {
        path = Path.Combine(folder, "cookies.json");
        if (File.Exists(path) == false)
        {
            return;
        }
        string raw = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
        JsonNode? root = raw.StartsWith("{") ? JsonNode.Parse(raw) : null;
        foreach (KeyValuePair<string, JsonNode?> entry in (root?.AsObject() ?? new JsonObject()))
        {
            if (entry.Key == "savedAt")
            {
                SavedAt = DateTime.TryParse(entry.Value?.ToString(), CultureInfo.InvariantCulture, out DateTime at) ? at : default;
                continue;
            }
            if (entry.Key == "refresh_token")
            {
                RefreshToken = entry.Value?.ToString() ?? "";
                continue;
            }
            cookies[entry.Key] = entry.Value?.ToString() ?? "";
        }
    }

    public static ArkBiliAuth Open(string storageFolder) => new(Path.Combine(storageFolder, "ShareArk"));

    public DateTime SavedAt { get; private set; }
    public bool IsLoaded => cookies.Count > 0;
    /// <summary>续期要用；扫码成功时一起存，不属于 Cookie 头</summary>
    public string RefreshToken { get; private set; } = "";
    public string FilePath => path;
    public string Header => string.Join("; ", cookies.Where(pair => pair.Value.Length > 0).Select(pair => pair.Key + "=" + pair.Value));
    public IEnumerable<string> Names => cookies.Keys;

    public void SetRefreshToken(string token) => RefreshToken = (token ?? "").Trim();

    public void Clear()
    {
        cookies.Clear();
        RefreshToken = "";
        SavedAt = default;
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void Merge(IEnumerable<KeyValuePair<string, string>> incoming)
    {
        foreach (KeyValuePair<string, string> pair in incoming)
        {
            if (pair.Value.Length > 0 && IgnoreNames.Contains(pair.Key) == false)
            {
                cookies[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>把 "k1=v1; k2=v2" 这类 Cookie 头拆成键值对再合并</summary>
    public void MergeHeader(string header)
    {
        foreach (string piece in (header ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string pair = piece.Trim();
            int eq = pair.IndexOf('=');
            if (eq > 0)
            {
                string name = pair[..eq].Trim();
                string value = pair[(eq + 1)..].Trim();
                if (value.Length > 0 && IgnoreNames.Contains(name) == false)
                {
                    cookies[name] = value;
                }
            }
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        JsonObject root = new();
        foreach ((string key, string value) in cookies)
        {
            root[key] = value;
        }
        if (RefreshToken.Length > 0)
        {
            root["refresh_token"] = RefreshToken;
        }
        root["savedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        SavedAt = DateTime.Now;
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
    }

    /// <summary>Set-Cookie 头逐条取值：别按逗号切，Expires 里就有逗号</summary>
    public static Dictionary<string, string> ParseSetCookie(IEnumerable<string> headers)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (string header in headers ?? [])
        {
            string pair = (header ?? "").Split(';')[0].Trim();
            int eq = pair.IndexOf('=');
            if (eq > 0)
            {
                result[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
            }
        }
        return result;
    }

    /// <summary>登录成功时 B站还会把 Cookie 放在跳转地址的 query 里，两条路都要收</summary>
    public static Dictionary<string, string> ParseUrlQuery(string url)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        if (url == null || Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) == false || string.IsNullOrEmpty(parsed.Query))
        {
            return result;
        }
        foreach (string pair in parsed.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0)
            {
                result[pair[..eq]] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }
        return result;
    }

    public static string StateText(int code) => code switch
    {
        0 => "已确认，正在收 cookie",
        86101 => "还没人扫码",
        86090 => "扫了，等用户在手机上点确认",
        86038 => "二维码已失效，重新生成一个",
        _ => "未知状态 code=" + code.ToString(CultureInfo.InvariantCulture),
    };
}
