using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Suran.ShareArk;

/// <summary>
/// 友链免费源（御坂 / 鼬神 / 月下独酌 / 芒果）接入现有容灾链：
/// 每站一个开关 + 基地址，失败只记日志并换下一个，不往外抛。
/// </summary>
public partial class ShareArkModule
{
    string YuBanBase => Configuration.EnableYuBanApi ? (Configuration.YuBanApiBaseUrl ?? "").Trim().TrimEnd('/') : "";
    string YouShenBase => Configuration.EnableYouShenApi ? (Configuration.YouShenApiBaseUrl ?? "").Trim().TrimEnd('/') : "";
    string YueXiaBase => Configuration.EnableYueXiaApi ? (Configuration.YueXiaApiBaseUrl ?? "").Trim().TrimEnd('/') : "";
    string MangoBase => Configuration.EnableMangoApi ? (Configuration.MangoApiBaseUrl ?? "").Trim().TrimEnd('/') : "";

    /// <summary>音乐详情兜底：御坂（网易云）→ 鼬神（咪咕）→ 月下独酌（酷我），返回第一条拿到的。</summary>
    async Task<Dictionary<string, string>> ExtraSongAsync(string keyword, string format)
    {
        string word = (keyword ?? "").Trim();
        if (word.Length == 0)
        {
            return null;
        }
        Dictionary<string, string> yuBan = await YuBanSongAsync(word, format);
        if (yuBan != null)
        {
            return yuBan;
        }
        Dictionary<string, string> youShen = await YouShenSongAsync(word, format);
        if (youShen != null)
        {
            return youShen;
        }
        return await YueXiaSongAsync(word, format);
    }

    async Task<Dictionary<string, string>> YuBanSongAsync(string keyword, string format)
    {
        string baseUrl = YuBanBase;
        if (baseUrl.Length == 0)
        {
            return null;
        }
        try
        {
            string body = await GetStringAsync(ArkExtraSources.YuBanNeteaseUrl(baseUrl, keyword, 1), HostOf(baseUrl));
            using JsonDocument doc = JsonDocument.Parse(body);
            Dictionary<string, string> info = ArkExtraSources.ParseYuBanNetease(doc.RootElement.Clone());
            if (info == null)
            {
                return null;
            }
            info["format"] = format;
            logger.LogInformation("音乐详情已用御坂API兜底（{Keyword}）", keyword);
            return info;
        }
        catch (Exception error)
        {
            logger.LogWarning("御坂API 点歌失败（{Keyword}）：{Msg}", keyword, error.Message);
            return null;
        }
    }

    async Task<Dictionary<string, string>> YouShenSongAsync(string keyword, string format)
    {
        string baseUrl = YouShenBase;
        if (baseUrl.Length == 0)
        {
            return null;
        }
        try
        {
            string body = await GetStringAsync(ArkExtraSources.YouShenMiguUrl(baseUrl, keyword, 1), HostOf(baseUrl));
            using JsonDocument doc = JsonDocument.Parse(body);
            Dictionary<string, string> info = ArkExtraSources.ParseYouShenMigu(doc.RootElement.Clone());
            if (info == null)
            {
                return null;
            }
            info["format"] = format;
            // 鼬神不给播放页，卡片点开就落到直链
            if (info.GetValueOrDefault("jump", "").Length == 0)
            {
                info["jump"] = info["url"];
            }
            logger.LogInformation("音乐详情已用鼬神API兜底（{Keyword}）", keyword);
            return info;
        }
        catch (Exception error)
        {
            logger.LogWarning("鼬神API 点歌失败（{Keyword}）：{Msg}", keyword, error.Message);
            return null;
        }
    }

    async Task<Dictionary<string, string>> YueXiaSongAsync(string keyword, string format)
    {
        string baseUrl = YueXiaBase;
        if (baseUrl.Length == 0)
        {
            return null;
        }
        try
        {
            string body = await GetStringAsync(ArkExtraSources.YueXiaKuwoUrl(baseUrl, keyword, 1), HostOf(baseUrl));
            using JsonDocument doc = JsonDocument.Parse(body);
            Dictionary<string, string> info = ArkExtraSources.ParseYueXiaKuwo(doc.RootElement.Clone(), format);
            if (info == null)
            {
                return null;
            }
            logger.LogInformation("音乐详情已用月下独酌API兜底（{Keyword}）", keyword);
            return info;
        }
        catch (Exception error)
        {
            logger.LogWarning("月下独酌API 点歌失败（{Keyword}）：{Msg}", keyword, error.Message);
            return null;
        }
    }

    /// <summary>天气兜底：鼬神（实况+三天预报）→ 芒果（实况）→ 月下独酌（墨迹数据）。</summary>
    async Task<(WeatherReport Report, string Url)?> WeatherFallbackAsync(string place)
    {
        string youShenBase = YouShenBase;
        if (youShenBase.Length > 0)
        {
            try
            {
                string body = await GetStringAsync(ArkExtraSources.YouShenWeatherUrl(youShenBase, place), HostOf(youShenBase));
                using JsonDocument doc = JsonDocument.Parse(body);
                (string Text, string CardTitle, string CardDesc)? parsed = ArkExtraSources.ParseYouShenWeather(doc.RootElement.Clone(), place);
                if (parsed != null)
                {
                    logger.LogInformation("天气已用鼬神API兜底（{City}）", place);
                    return (new WeatherReport(parsed.Value.Text, parsed.Value.CardTitle, parsed.Value.CardDesc, ""), youShenBase + "/");
                }
            }
            catch (Exception error)
            {
                logger.LogWarning("鼬神API 查天气失败（{City}）：{Msg}", place, error.Message);
            }
        }

        string mangoBase = MangoBase;
        if (mangoBase.Length > 0)
        {
            try
            {
                string body = await GetStringAsync(ArkExtraSources.MangoWeatherUrl(mangoBase, place), HostOf(mangoBase));
                using JsonDocument doc = JsonDocument.Parse(body);
                (string Text, string CardTitle, string CardDesc)? parsed = ArkExtraSources.ParseMangoWeather(doc.RootElement.Clone(), place);
                if (parsed != null)
                {
                    logger.LogInformation("天气已用芒果API兜底（{City}）", place);
                    return (new WeatherReport(parsed.Value.Text, parsed.Value.CardTitle, parsed.Value.CardDesc, ""), mangoBase + "/");
                }
            }
            catch (Exception error)
            {
                logger.LogWarning("芒果API 查天气失败（{City}）：{Msg}", place, error.Message);
            }
        }

        string yueXiaBase = YueXiaBase;
        if (yueXiaBase.Length == 0)
        {
            return null;
        }
        try
        {
            string body = await GetStringAsync(ArkExtraSources.YueXiaWeatherUrl(yueXiaBase, place), HostOf(yueXiaBase));
            using JsonDocument doc = JsonDocument.Parse(body);
            (string Text, string CardTitle, string CardDesc)? parsed = ArkExtraSources.ParseYueXiaWeather(doc.RootElement.Clone(), place);
            if (parsed != null)
            {
                logger.LogInformation("天气已用月下独酌API兜底（{City}）", place);
                return (new WeatherReport(parsed.Value.Text, parsed.Value.CardTitle, parsed.Value.CardDesc, ""), yueXiaBase + "/");
            }
        }
        catch (Exception error)
        {
            logger.LogWarning("月下独酌API 查天气失败（{City}）：{Msg}", place, error.Message);
        }
        return null;
    }

    /// <summary>抖音热榜兜底：芒果API；拿不到返回 null。</summary>
    async Task<string> MangoDouyinHotAsync(int limit)
    {
        string baseUrl = MangoBase;
        if (baseUrl.Length == 0)
        {
            return null;
        }
        try
        {
            string body = await GetStringAsync(ArkExtraSources.MangoDouyinHotUrl(baseUrl), HostOf(baseUrl));
            using JsonDocument doc = JsonDocument.Parse(body);
            string text = ArkExtraSources.ParseMangoDouyinHot(doc.RootElement.Clone(), limit);
            if (text.Length == 0)
            {
                return null;
            }
            logger.LogInformation("抖音热榜已用芒果API兜底");
            return text;
        }
        catch (Exception error)
        {
            logger.LogWarning("芒果API 取抖音热榜失败：{Msg}", error.Message);
            return null;
        }
    }

    /// <summary>IP 查询兜底：芒果 → 鼬神；都拿不到返回 null。</summary>
    async Task<string> IpFallbackAsync(string ip)
    {
        string mangoBase = MangoBase;
        if (mangoBase.Length > 0)
        {
            try
            {
                string body = await GetStringAsync(ArkExtraSources.MangoIpUrl(mangoBase, ip), HostOf(mangoBase));
                using JsonDocument doc = JsonDocument.Parse(body);
                string text = ArkExtraSources.ParseMangoIp(doc.RootElement.Clone());
                if (text.Length > 0)
                {
                    logger.LogInformation("IP 查询已用芒果API兜底");
                    return text;
                }
            }
            catch (Exception error)
            {
                logger.LogWarning("芒果API 查IP失败：{Msg}", error.Message);
            }
        }

        string youShenBase = YouShenBase;
        if (youShenBase.Length == 0)
        {
            return null;
        }
        try
        {
            string body = await GetStringAsync(ArkExtraSources.YouShenIpUrl(youShenBase, ip), HostOf(youShenBase));
            using JsonDocument doc = JsonDocument.Parse(body);
            string text = ArkExtraSources.ParseYouShenIp(doc.RootElement.Clone());
            if (text.Length > 0)
            {
                logger.LogInformation("IP 查询已用鼬神API兜底");
                return text;
            }
        }
        catch (Exception error)
        {
            logger.LogWarning("鼬神API 查IP失败：{Msg}", error.Message);
        }
        return null;
    }

    static string HostOf(string url)
    {
        // [静默] 配置里填了非法地址就按无 Referer 处理，交给请求本身报错
        try { return new Uri(url).Host; } catch { return ""; }
    }
}
