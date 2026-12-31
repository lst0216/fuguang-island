using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AuraIsland.Services;

public static class WeatherService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions JsonOpt = new() { WriteIndented = true };

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "AuraIsland/1.0 (personal desktop widget)");
        return c;
    }

    public static (string Text, string Glyph) Describe(int code, bool isDay)
    {
        return code switch
        {
            0 => ("晴", isDay ? "sunny" : "night"),
            1 => ("晴间多云", isDay ? "sunny" : "night"),
            2 => ("多云", "partly"),
            3 => ("阴", "cloudy"),
            45 or 48 => ("有雾", "fog"),
            51 or 53 or 55 => ("毛毛雨", "rain"),
            56 or 57 => ("冻毛毛雨", "rain"),
            61 => ("小雨", "rain"),
            63 => ("中雨", "rain"),
            65 => ("大雨", "rain"),
            66 or 67 => ("冻雨", "rain"),
            71 or 73 or 75 or 77 => ("雪", "snow"),
            80 => ("阵雨", "rain"),
            81 or 82 => ("强阵雨", "rain"),
            85 or 86 => ("阵雪", "snow"),
            95 => ("雷阵雨", "thunder"),
            96 or 99 => ("雷阵雨伴冰雹", "thunder"),
            _ => ("多云", "cloudy")
        };
    }

    public static string GlyphFor(int code, bool isDay) => Describe(code, isDay).Glyph;

    public static async Task<WeatherData?> FetchAsync(double lat, double lon, CancellationToken ct = default)
    {
        try
        {
            var url = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}" +
                      "&current=temperature_2m,apparent_temperature,is_day,precipitation,weather_code,relative_humidity_2m" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=Asia%2FShanghai&forecast_days=1";
            var json = await Http.GetStringAsync(url, ct);
            var root = JsonNode.Parse(json);
            var cur = root?["current"];
            var daily = root?["daily"];
            if (cur == null) return null;
            var w = new WeatherData
            {
                Temp = cur["temperature_2m"]?.GetValue<double>() ?? 0,
                FeelsLike = cur["apparent_temperature"]?.GetValue<double>() ?? 0,
                IsDay = cur["is_day"]?.GetValue<int>() ?? 1,
                Precipitation = cur["precipitation"]?.GetValue<double>() ?? 0,
                Humidity = cur["relative_humidity_2m"]?.GetValue<double>() ?? 0,
                WeatherCode = cur["weather_code"]?.GetValue<int>() ?? 0,
                MaxTemp = FirstDouble(daily?["temperature_2m_max"]),
                MinTemp = FirstDouble(daily?["temperature_2m_min"]),
                RainProbability = (int)Math.Round(FirstDouble(daily?["precipitation_probability_max"])),
                UpdatedAt = DateTime.Now
            };
            ApplyDerived(w);
            return w;
        }
        catch (Exception ex)
        {
            Log.Write("天气获取失败: " + ex.Message);
            return null;
        }
    }

    private static double FirstDouble(JsonNode? node)
    {
        if (node is JsonArray arr && arr.Count > 0)
            return arr[0]?.GetValue<double>() ?? 0;
        return 0;
    }

    public static void ApplyDerived(WeatherData w)
    {
        var (text, _) = Describe(w.WeatherCode, w.IsDay == 1);
        w.Condition = text;
        bool rainCode = (w.WeatherCode >= 51 && w.WeatherCode <= 67) || (w.WeatherCode >= 80 && w.WeatherCode <= 82) || w.WeatherCode >= 95;
        w.IsRainy = rainCode || w.Precipitation > 0.15;

        if (w.WeatherCode >= 95)
        {
            w.AdviceShort = "雷雨提醒";
            w.Advice = "今天有雷阵雨，出门带伞，尽量避开空旷地带";
        }
        else if (w.IsRainy)
        {
            string level = w.WeatherCode is 65 or 82 ? "大雨" : w.WeatherCode is 63 or 81 ? "中雨" : "小雨";
            w.AdviceShort = "带伞提醒";
            w.Advice = $"今天有{level}，出门记得带伞，路面湿滑慢行";
        }
        else if (w.WeatherCode is 71 or 73 or 75 or 77 or 85 or 86)
        {
            w.AdviceShort = "雨雪提醒";
            w.Advice = "今天有雪，注意保暖，出门小心路滑";
        }
        else if (w.WeatherCode is 45 or 48)
        {
            w.AdviceShort = "出行提醒";
            w.Advice = "今天有雾，能见度较低，出行注意安全";
        }
        else if (w.Temp >= 32)
        {
            w.AdviceShort = "防晒提醒";
            w.Advice = "天气炎热，注意防晒补水，避开正午暴晒";
        }
        else if (w.Temp <= 6)
        {
            w.AdviceShort = "添衣提醒";
            w.Advice = "气温偏低，出门记得加件外套，注意保暖";
        }
        else if (w.WeatherCode is 0 or 1)
        {
            w.AdviceShort = "天气不错";
            w.Advice = "天气晴好，体感舒适，适合出门走走";
        }
        else
        {
            w.AdviceShort = "今日天气";
            w.Advice = "云层偏多，体感舒适，出门注意早晚温差";
        }
    }

    public static void SaveCache(WeatherData w)
    {
        try { File.WriteAllText(AppPaths.WeatherCachePath, JsonSerializer.Serialize(w, JsonOpt)); } catch { }
    }

    public static WeatherData? LoadCache()
    {
        try
        {
            if (!File.Exists(AppPaths.WeatherCachePath)) return null;
            var w = JsonSerializer.Deserialize<WeatherData>(File.ReadAllText(AppPaths.WeatherCachePath));
            if (w != null) w.FromCache = true;
            return w;
        }
        catch { return null; }
    }
}