using System.Text.RegularExpressions;

namespace AuraIsland.Services;

public static class DeviceClassifier
{
    public static string AccentFor(string brand, string category = "") => brand switch
    {
        "apple" => "#D9DEE8",
        "sony" => "#F0C36A",
        "honor" => "#4DA3FF",
        "huawei" => "#E84A5F",
        "redmi" or "xiaomi" => "#FF7A45",
        "xbox" => "#5DC96A",
        "playstation" => "#4E9BFF",
        "rog" => "#FF4D6D",
        "logitech" => "#35D0E8",
        "keychron" or "keyboard" => "#B48CFF",
        _ => "#9AA7BD"
    };

    public static string BrandDisplay(string brand) => brand switch
    {
        "apple" => "Apple",
        "sony" => "Sony",
        "honor" => "HONOR",
        "huawei" => "HUAWEI",
        "redmi" => "Redmi",
        "xiaomi" => "Xiaomi",
        "xbox" => "Xbox",
        "playstation" => "PlayStation",
        "rog" => "ROG",
        "logitech" => "Logitech",
        "keychron" => "Keychron",
        _ => "蓝牙"
    };

    public static string CategoryDisplay(string category) => category switch
    {
        "earbuds" => "真无线耳机",
        "headphones" => "头戴式耳机",
        "controller" => "游戏手柄",
        "mouse" => "鼠标",
        "keyboard" => "键盘",
        _ => "蓝牙设备"
    };

    public static string CategoryGlyphName(string category) => category switch
    {
        "earbuds" => "earbuds",
        "headphones" => "headphones",
        "controller" => "controller",
        "mouse" => "mouse",
        "keyboard" => "keyboard",
        _ => "generic"
    };

    public static (string Brand, string Category, bool Supported) Classify(string rawName, string? pnpClass = null, string? serviceUuids = null)
    {
        var name = (rawName ?? "").Trim();
        var n = name.ToLowerInvariant();

        // 先排除手机 / 平板 / 电视等非外设
        bool looksPhone = Regex.IsMatch(n, @"\b(iphone|ipad|ipod|galaxy|pixel|redmi\s*\d|honor\s*\d{2,4}|huawei\s*(p|mate|nova)|xiaomi\s*\d|oppo|vivo|oneplus|macbook|thinkpad|surface)\b")
                         && !Regex.IsMatch(n, @"(buds|freebuds|freeclip|earbuds|headphone|clip|watch|band)");
        bool looksTv = Regex.IsMatch(n, @"\b(tv|television|speaker|soundbar)\b") && !n.Contains("buds");

        string brand = "generic";
        if (Regex.IsMatch(n, @"airpods|apple|beats")) brand = "apple";
        else if (Regex.IsMatch(n, @"wh-1000|wf-1000|linkbuds|sony|mdr-|inzone|srs-")) brand = "sony";
        else if (Regex.IsMatch(n, @"\bhonor\b|earbuds|choice")) brand = "honor";
        else if (Regex.IsMatch(n, @"\bhuawei\b|freebuds|freeclip|freelace")) brand = "huawei";
        else if (Regex.IsMatch(n, @"redmi|xiaomi|\bbuds\b")) brand = "redmi";
        else if (Regex.IsMatch(n, @"xbox")) brand = "xbox";
        else if (Regex.IsMatch(n, @"dualsense|dualshock|playstation|\bps5\b|\bps4\b")) brand = "playstation";
        else if (Regex.IsMatch(n, @"\brog\b|republic of gamers|gladius|chakram|spatha|harpe|keris|azoth|falchion")) brand = "rog";
        else if (Regex.IsMatch(n, @"logitech|\blogi\b|mx master|mx anywhere|mx keys|g502|g304|g pro x|superlight")) brand = "logitech";
        else if (Regex.IsMatch(n, @"keychron|\bk\d+\b|nuphy|air75|air96|keyboard|机械键盘|rk\d+")) brand = "keychron";

        string category = "other";
        if (looksPhone || looksTv)
        {
            return ("generic", "other", false);
        }

        // 手柄
        if (Regex.IsMatch(n, @"xbox wireless controller|dualsense|dualshock|gamepad|controller|手柄"))
            category = "controller";
        // 耳机优先
        else if (Regex.IsMatch(n, @"airpods max|wh-1000|headphone|头戴|xm[3-6]|inzone|sony wh|beats studio"))
            category = "headphones";
        else if (Regex.IsMatch(n, @"airpods|earbuds|freebuds|freeclip|freelace|buds|linkbuds|wf-1000|clip|tws|耳机"))
            category = "earbuds";
        // 鼠标 / 键盘
        else if (Regex.IsMatch(n, @"mouse|superlight|mx master|mx anywhere|g502|g304|g pro x|gladius|chakram|spatha|harpe|keris|imouse|鼠标"))
            category = "mouse";
        else if (Regex.IsMatch(n, @"keyboard|k75|keychron|nuphy|air75|air96|azoth|falchion|机械键盘|键盘"))
            category = "keyboard";

        // 用 PnP 类兜底
        if (category == "other" && !string.IsNullOrEmpty(pnpClass))
        {
            var pc = pnpClass.ToLowerInvariant();
            if (pc.Contains("mouse")) category = "mouse";
            else if (pc.Contains("keyboard")) category = "keyboard";
            else if (pc.Contains("audio") || pc.Contains("headset") || pc.Contains("headphone")) category = "earbuds";
        }

        // 名称太弱时用服务 UUID 兜底
        if (category == "other" && !string.IsNullOrEmpty(serviceUuids))
        {
            if (serviceUuids.Contains("0000110b")) category = "headphones"; // A2DP sink
            else if (serviceUuids.Contains("00001108")) category = "headphones"; // Headset
        }

        bool supported = category != "other";
        return (brand, category, supported);
    }

    public static bool IsHuaweiFamily(string brand) => brand is "honor" or "huawei";
}