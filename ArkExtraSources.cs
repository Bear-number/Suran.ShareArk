using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Suran.ShareArk;

/// <summary>
/// 友链免费源（御坂 / 鼬神 / 月下独酌 / 芒果）的 URL 拼装与解析。
/// 全部免注册、免 key；外部站随时可能改结构，解析失败一律返回 null 或空，不往外抛。
/// </summary>
public static class ArkExtraSources
{
    // ---- 音乐 ----

    /// <summary>御坂网易云点歌：n 是第几条结果，1 开始</summary>
    public static string YuBanNeteaseUrl(string baseUrl, string keyword, int index)
    {
        return baseUrl.TrimEnd('/') + "/API/wyy_music.php?name=" + Uri.EscapeDataString(keyword)
            + "&n=" + Math.Max(1, index).ToString(CultureInfo.InvariantCulture);
    }

    public static Dictionary<string, string> ParseYuBanNetease(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Number(root, "code") != 0
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string url = Str(data, "url");
        string song = Str(data, "name");
        if (url.Length == 0 || song.Length == 0)
        {
            return null;
        }
        string singer = data.TryGetProperty("singers", out JsonElement singers) && singers.ValueKind == JsonValueKind.Array
            ? string.Join("/", singers.EnumerateArray().Select(item => Str(item, "name")).Where(name => name.Length > 0))
            : "";
        string jump = Str(data, "jumpurl");
        return new Dictionary<string, string>
        {
            ["song"] = song,
            ["singer"] = singer.Length > 0 ? singer : "未知歌手",
            ["cover"] = Str(data, "picurl"),
            ["url"] = url,
            ["jump"] = jump.Length > 0 ? jump : "https://music.163.com/song?id=" + Str(data, "id"),
        };
    }

    /// <summary>鼬神咪咕点歌：一次给一条，n 从 1 开始</summary>
    public static string YouShenMiguUrl(string baseUrl, string keyword, int index)
    {
        return baseUrl.TrimEnd('/') + "/api/music.php?kw=" + Uri.EscapeDataString(keyword)
            + "&n=" + Math.Max(1, index).ToString(CultureInfo.InvariantCulture);
    }

    public static Dictionary<string, string> ParseYouShenMigu(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Number(root, "code") != 200
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object
            || data.TryGetProperty("play", out JsonElement play) == false || play.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string url = Str(play, "url");
        string song = Str(play, "name");
        if (url.Length == 0 || song.Length == 0)
        {
            return null;
        }
        return new Dictionary<string, string>
        {
            ["song"] = song,
            ["singer"] = Str(play, "singer") is { Length: > 0 } singer ? singer : "未知歌手",
            ["cover"] = Str(play, "cover"),
            ["url"] = url,
            ["jump"] = "",
        };
    }

    /// <summary>月下独酌酷我：n 选第几条，省略 n 会回列表文本</summary>
    public static string YueXiaKuwoUrl(string baseUrl, string keyword, int index)
    {
        return baseUrl.TrimEnd('/') + "/api/kuwo_music.php?msg=" + Uri.EscapeDataString(keyword)
            + "&n=" + Math.Max(1, index).ToString(CultureInfo.InvariantCulture);
    }

    public static Dictionary<string, string> ParseYueXiaKuwo(JsonElement root, string format)
    {
        if (root.ValueKind != JsonValueKind.Object || Str(root, "status") != "success")
        {
            return null;
        }
        string song = Str(root, "song");
        string url = Str(root, "url");
        if (song.Length == 0 || url.Length == 0)
        {
            return null;
        }
        string link = Str(root, "link");
        return new Dictionary<string, string>
        {
            ["song"] = song,
            ["singer"] = Str(root, "singer") is { Length: > 0 } singer ? singer : "未知歌手",
            ["cover"] = Str(root, "img"),
            ["format"] = format,
            ["url"] = url,
            ["jump"] = link,
        };
    }

    // ---- 天气 ----

    public static string YouShenWeatherUrl(string baseUrl, string city)
        => baseUrl.TrimEnd('/') + "/ys.php?city=" + Uri.EscapeDataString(city);

    public static (string Text, string CardTitle, string CardDesc)? ParseYouShenWeather(JsonElement root, string place)
    {
        if (root.ValueKind != JsonValueKind.Object
            || root.TryGetProperty("current", out JsonElement current) == false || current.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string temp = Str(current, "temp");
        if (temp.Length == 0)
        {
            return null;
        }
        string city = root.TryGetProperty("basic", out JsonElement basic) ? Str(basic, "city") : "";
        if (city.Length == 0)
        {
            city = place;
        }
        string condition = Str(current, "condition");
        string humidity = Str(current, "humidity");
        string wind = Str(current, "windDir");
        string air = Str(current, "airQuality");
        string aqi = Str(current, "aqi");

        List<string> lines = new()
        {
            city + " · " + temp + "°C " + condition
                + "（湿度 " + humidity + "%" + (wind.Length > 0 ? "，" + wind : "")
                + (air.Length > 0 ? "，空气质量 " + air + (aqi.Length > 0 ? " AQI " + aqi : "") : "") + "）"
        };
        if (root.TryGetProperty("forecast", out JsonElement forecast) && forecast.ValueKind == JsonValueKind.Array)
        {
            string[] labels = ["今天", "明天", "后天"];
            int index = 0;
            foreach (JsonElement day in forecast.EnumerateArray())
            {
                if (index >= labels.Length)
                {
                    break;
                }
                string date = Str(day, "date");
                lines.Add(labels[index] + " " + (date.Length >= 10 ? date[5..] : date) + "："
                    + Str(day, "minTemp") + "~" + Str(day, "maxTemp") + "°C，白天 " + Str(day, "dayCondition")
                    + "，夜间 " + Str(day, "nightCondition"));
                index++;
            }
        }
        string desc = "湿度 " + humidity + "%" + (wind.Length > 0 ? " · " + wind : "")
            + (air.Length > 0 ? " · 空气质量 " + air : "");
        return (string.Join("\n", lines), city + " " + temp + "°C " + condition, desc);
    }

    public static string MangoWeatherUrl(string baseUrl, string city)
        => baseUrl.TrimEnd('/') + "/api/tq.php?city=" + Uri.EscapeDataString(city);

    public static (string Text, string CardTitle, string CardDesc)? ParseMangoWeather(JsonElement root, string place)
    {
        if (root.ValueKind != JsonValueKind.Object || Number(root, "code") != 200
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object
            || data.TryGetProperty("now", out JsonElement now) == false || now.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string temp = Str(now, "temperature");
        if (temp.Length == 0)
        {
            return null;
        }
        string city = Str(data, "city") is { Length: > 0 } cityName ? cityName : place;
        string condition = Str(now, "weather");
        string humidity = Str(now, "humidity");
        string windDir = Str(now, "windDirection");
        string windPower = Str(now, "windPower");
        string reportTime = Str(now, "reportTime");

        string text = city + " · " + temp + "°C " + condition
            + "（湿度 " + humidity + "%" + (windDir.Length > 0 ? "，" + windDir + "风 " + windPower + "级" : "") + "）"
            + (reportTime.Length > 0 ? "\n" + reportTime + " 更新" : "");
        string desc = "湿度 " + humidity + "%" + (windDir.Length > 0 ? " · " + windDir + "风 " + windPower + "级" : "");
        return (text, city + " " + temp + "°C " + condition, desc);
    }

    public static string YueXiaWeatherUrl(string baseUrl, string city)
        => baseUrl.TrimEnd('/') + "/api/tq.php?city=" + Uri.EscapeDataString(city);

    public static (string Text, string CardTitle, string CardDesc)? ParseYueXiaWeather(JsonElement root, string place)
    {
        if (root.ValueKind != JsonValueKind.Object
            || root.TryGetProperty("success", out JsonElement ok) == false || ok.ValueKind != JsonValueKind.True
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string temp = Str(data, "temperature");
        if (temp.Length == 0)
        {
            return null;
        }
        string condition = Str(data, "condition");
        string humidity = Str(data, "humidity");
        string wind = Str(data, "wind");
        string aqiText = "";
        if (data.TryGetProperty("aqi", out JsonElement aqi) && aqi.ValueKind == JsonValueKind.Object)
        {
            string level = Str(aqi, "level");
            string value = Str(aqi, "value");
            aqiText = level.Length > 0 ? "空气质量 " + level + (value.Length > 0 ? " AQI " + value : "") : "";
        }

        List<string> lines = new()
        {
            place + " · " + temp + "°C " + condition
                + "（湿度 " + humidity + (wind.Length > 0 ? "，" + wind : "")
                + (aqiText.Length > 0 ? "，" + aqiText : "") + "）"
        };
        if (data.TryGetProperty("forecast", out JsonElement forecast) && forecast.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement day in forecast.EnumerateArray())
            {
                if (index >= 3)
                {
                    break;
                }
                lines.Add(Str(day, "day") + "：" + Str(day, "temp_range") + "，" + Str(day, "condition"));
                index++;
            }
        }
        string desc = "湿度 " + humidity + (wind.Length > 0 ? " · " + wind : "") + (aqiText.Length > 0 ? " · " + aqiText : "");
        return (string.Join("\n", lines), place + " " + temp + "°C " + condition, desc);
    }

    // ---- 热榜 ----

    public static string MangoDouyinHotUrl(string baseUrl) => baseUrl.TrimEnd('/') + "/api/dyrs.php";

    public static string ParseMangoDouyinHot(JsonElement root, int limit)
    {
        if (root.ValueKind != JsonValueKind.Object || Number(root, "code") != 200
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object
            || data.TryGetProperty("hot_list", out JsonElement list) == false || list.ValueKind != JsonValueKind.Array)
        {
            return "";
        }
        List<string> lines = new() { "抖音热榜" };
        int index = 1;
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (index > limit)
            {
                break;
            }
            string word = Str(item, "keyword");
            if (word.Length == 0)
            {
                continue;
            }
            long hot = item.TryGetProperty("hot_value", out JsonElement hotNode) && hotNode.ValueKind == JsonValueKind.Number
                ? hotNode.GetInt64() : 0;
            lines.Add(index + ". " + word + (hot > 0 ? " · " + HotText(hot) : ""));
            index++;
        }
        return lines.Count > 1 ? string.Join("\n", lines) : "";
    }

    // ---- IP ----

    public static string MangoIpUrl(string baseUrl, string ip)
    {
        string root = baseUrl.TrimEnd('/') + "/api/ip.php";
        return ip.Trim().Length > 0 ? root + "?ip=" + Uri.EscapeDataString(ip.Trim()) : root;
    }

    public static string ParseMangoIp(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || root.TryGetProperty("success", out JsonElement ok) == false || ok.ValueKind != JsonValueKind.True
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object)
        {
            return "";
        }
        string ip = Str(data, "ip");
        if (ip.Length == 0)
        {
            return "";
        }
        string place = string.Join(" ", new[] { Str(data, "country"), Str(data, "region"), Str(data, "city") }
            .Where(part => part.Length > 0));
        List<string> lines = new() { ip, place };
        string isp = Str(data, "isp");
        string asn = Str(data, "as");
        if (isp.Length > 0 || asn.Length > 0)
        {
            lines.Add("运营商 " + isp + (asn.Length > 0 ? "，ASN " + asn : ""));
        }
        string timezone = Str(data, "timezone");
        string latitude = Str(data, "latitude");
        string longitude = Str(data, "longitude");
        if (timezone.Length > 0 || (latitude.Length > 0 && longitude.Length > 0))
        {
            lines.Add((timezone.Length > 0 ? "时区 " + timezone : "")
                + (latitude.Length > 0 && longitude.Length > 0 ? "，坐标 " + latitude + "," + longitude : ""));
        }
        return string.Join("\n", lines.Where(line => line.Trim().Length > 0));
    }

    public static string YouShenIpUrl(string baseUrl, string ip)
        => baseUrl.TrimEnd('/') + "/cs.php?ip=" + Uri.EscapeDataString((ip ?? "").Trim());

    public static string ParseYouShenIp(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Number(root, "ret") != 200
            || root.TryGetProperty("data", out JsonElement data) == false || data.ValueKind != JsonValueKind.Object)
        {
            return "";
        }
        string ip = Str(data, "ip");
        if (ip.Length == 0)
        {
            return "";
        }
        string place = string.Join(" ", new[] { Str(data, "country"), Str(data, "prov"), Str(data, "city"), Str(data, "area") }
            .Where(part => part.Length > 0));
        List<string> lines = new() { ip, place };
        string isp = Str(data, "isp");
        if (isp.Length > 0)
        {
            lines.Add("运营商 " + isp);
        }
        return string.Join("\n", lines.Where(line => line.Trim().Length > 0));
    }

    // ---- 通用 ----

    static string HotText(long value) => value >= 10000
        ? (value / 10000.0).ToString("0.0", CultureInfo.InvariantCulture) + " 万"
        : value.ToString(CultureInfo.InvariantCulture);

    static string Str(JsonElement node, string name)
    {
        if (node.ValueKind != JsonValueKind.Object || node.TryGetProperty(name, out JsonElement value) == false)
        {
            return "";
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => (value.GetString() ?? "").Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        };
    }

    static double Number(JsonElement node, string name)
    {
        return node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double parsed) ? parsed : 0;
    }
}
