using System.Globalization;

namespace AuraIsland.Services;

public static class CalendarService
{
    private static readonly ChineseLunisolarCalendar Lunar = new();

    private static readonly (string Name, double C)[] SolarTerms =
    {
        ("小寒", 5.4055), ("大寒", 20.12), ("立春", 3.87), ("雨水", 18.73),
        ("惊蛰", 5.63), ("春分", 20.646), ("清明", 4.81), ("谷雨", 20.1),
        ("立夏", 5.52), ("小满", 21.04), ("芒种", 5.678), ("夏至", 21.37),
        ("小暑", 7.108), ("大暑", 22.83), ("立秋", 7.5), ("处暑", 23.13),
        ("白露", 7.646), ("秋分", 23.042), ("寒露", 8.318), ("霜降", 23.438),
        ("立冬", 7.438), ("小雪", 22.36), ("大雪", 7.18), ("冬至", 21.94)
    };

    private static readonly (int M, int D, string Name)[] SolarFestivals =
    {
        (1, 1, "元旦"), (2, 14, "情人节"), (3, 8, "妇女节"), (3, 12, "植树节"),
        (4, 1, "愚人节"), (5, 1, "劳动节"), (5, 4, "青年节"), (6, 1, "儿童节"),
        (7, 1, "建党节"), (8, 1, "建军节"), (9, 10, "教师节"), (10, 1, "国庆节"),
        (10, 31, "万圣夜"), (11, 11, "双十一"), (12, 24, "平安夜"), (12, 25, "圣诞节")
    };

    private static DateTime SolarTermDate(int year, int index)
    {
        var term = SolarTerms[index];
        int y = year % 100;
        int day = (int)(y * 0.2422 + term.C) - (int)((y - 1) / 4.0);
        // 少数年份修正
        if (term.Name == "小寒" && year == 2019) day = 6;
        if (term.Name == "大寒" && year == 2082) day = 21;
        if (term.Name == "立春" && year == 2026) day = 4;
        if (term.Name == "雨水" && year == 2026) day = 18;
        if (term.Name == "春分" && year == 2026) day = 20;
        if (term.Name == "清明" && year == 2026) day = 5;
        if (term.Name == "谷雨" && year == 2026) day = 20;
        int month = index / 2 + 1;
        int maxDay = DateTime.DaysInMonth(year, month);
        if (day < 1) day = 1; if (day > maxDay) day = maxDay;
        return new DateTime(year, month, day);
    }

    private static (DateTime Start, DateTime End) TermRange(int year, int index)
    {
        var start = SolarTermDate(year, index);
        DateTime end = index < 23 ? SolarTermDate(year, index + 1) : SolarTermDate(year + 1, 0);
        return (start, end);
    }

    private static string LunarMonthName(int m) => m switch
    {
        1 => "正月", 2 => "二月", 3 => "三月", 4 => "四月", 5 => "五月", 6 => "六月",
        7 => "七月", 8 => "八月", 9 => "九月", 10 => "十月", 11 => "冬月", 12 => "腊月", _ => m + "月"
    };

    private static string LunarDayName(int d)
    {
        string[] tens = { "初", "十", "廿", "三" };
        string[] nums = { "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };
        if (d == 10) return "初十";
        if (d == 20) return "二十";
        if (d == 30) return "三十";
        return tens[d / 10] + nums[d % 10 - 1];
    }

    public static (int Year, int Month, int Day, bool IsLeap) ToLunar(DateTime date)
    {
        int ly = Lunar.GetYear(date);
        int lm = Lunar.GetMonth(date);
        int ld = Lunar.GetDayOfMonth(date);
        int leap = Lunar.GetLeapMonth(ly);
        bool isLeap = leap > 0 && lm == leap;
        int realMonth = leap > 0 && lm >= leap ? lm - 1 : lm;
        return (ly, realMonth, ld, isLeap);
    }

    private static DateTime? LunarToSolar(int lunarYear, int lunarMonth, int lunarDay, bool allowLastDayFallback = false)
    {
        try
        {
            int leap = Lunar.GetLeapMonth(lunarYear);
            int m = lunarMonth;
            if (leap > 0 && lunarMonth >= leap) m = lunarMonth + 1;
            int days = Lunar.GetDaysInMonth(lunarYear, m);
            if (lunarDay > days)
            {
                if (!allowLastDayFallback) return null;
                lunarDay = days;
            }
            return Lunar.ToDateTime(lunarYear, m, lunarDay, 0, 0, 0, 0).Date;
        }
        catch { return null; }
    }

    private static DateTime? ChineseEveDate(int lunarYear)
    {
        try
        {
            int leap = Lunar.GetLeapMonth(lunarYear);
            int m = leap > 0 && 12 >= leap ? 13 : 12;
            int days = Lunar.GetDaysInMonth(lunarYear, m);
            return Lunar.ToDateTime(lunarYear, m, days, 0, 0, 0, 0).Date;
        }
        catch { return null; }
    }

    private static List<(DateTime Date, string Name)> CollectFestivals(DateTime today)
    {
        var list = new List<(DateTime, string)>();
        for (int y = today.Year - 1; y <= today.Year + 2; y++)
        {
            foreach (var f in SolarFestivals)
                list.Add((new DateTime(y, f.M, f.D), f.Name));

            // 农历节日
            var lunarFestivals = new (int M, int D, string Name)[]
            {
                (1, 1, "春节"), (1, 15, "元宵节"), (2, 2, "龙抬头"), (5, 5, "端午节"),
                (7, 7, "七夕"), (7, 15, "中元节"), (8, 15, "中秋节"), (9, 9, "重阳节"),
                (12, 8, "腊八节"), (12, 23, "小年")
            };
            foreach (var lf in lunarFestivals)
            {
                var d = LunarToSolar(y, lf.M, lf.D);
                if (d.HasValue) list.Add((d.Value, lf.Name));
            }
            var eve = ChineseEveDate(y);
            if (eve.HasValue) list.Add((eve.Value, "除夕"));

            // 清明
            list.Add((SolarTermDate(y, 6), "清明节"));

            // 母亲节：5月第二个周日；父亲节：6月第三个周日；感恩节：11月第四个周四
            list.Add((NthWeekday(y, 5, DayOfWeek.Sunday, 2), "母亲节"));
            list.Add((NthWeekday(y, 6, DayOfWeek.Sunday, 3), "父亲节"));
            list.Add((NthWeekday(y, 11, DayOfWeek.Thursday, 4), "感恩节"));
        }
        return list;
    }

    private static DateTime NthWeekday(int year, int month, DayOfWeek dow, int n)
    {
        var d = new DateTime(year, month, 1);
        int add = ((int)dow - (int)d.DayOfWeek + 7) % 7;
        return d.AddDays(add + 7 * (n - 1));
    }

    public static CalendarSnapshot Get(DateTime today)
    {
        today = today.Date;
        var snap = new CalendarSnapshot();
        var culture = CultureInfo.GetCultureInfo("zh-CN");
        string[] week = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
        snap.DayText = week[(int)today.DayOfWeek];
        snap.FullDate = $"{today.Month}月{today.Day}日 {snap.DayText}";

        // 农历
        try
        {
            var lunar = ToLunar(today);
            snap.LunarText = $"农历{(lunar.IsLeap ? "闰" : "")}{LunarMonthName(lunar.Month)}{LunarDayName(lunar.Day)}";
        }
        catch { snap.LunarText = "农历"; }

        // 节气
        int prevIdx = -1, prevYear = today.Year;
        DateTime prevDate = DateTime.MinValue;
        DateTime nextDate = DateTime.MaxValue;
        string nextName = "";
        for (int y = today.Year - 1; y <= today.Year + 1; y++)
        {
            for (int i = 0; i < 24; i++)
            {
                var d = SolarTermDate(y, i);
                if (d <= today && d > prevDate) { prevDate = d; prevIdx = i; prevYear = y; }
                if (d > today && d < nextDate) { nextDate = d; nextName = SolarTerms[i].Name; }
            }
        }
        if (prevIdx >= 0)
        {
            int passed = (today - prevDate).Days;
            snap.SolarTerm = SolarTerms[prevIdx].Name;
            snap.SolarTermNote = passed == 0 ? $"今日{SolarTerms[prevIdx].Name}" : $"{SolarTerms[prevIdx].Name}后 {passed} 天";
        }
        snap.NextSolarTermName = nextName;
        snap.DaysToNextSolarTerm = (int)(nextDate - today).TotalDays;

        // 节日
        var festivals = CollectFestivals(today);
        var todayFest = festivals.Where(f => f.Date == today).Select(f => f.Name).Distinct().ToList();
        snap.FestivalToday = string.Join(" · ", todayFest);
        var next = festivals.Where(f => f.Date > today).OrderBy(f => f.Date).FirstOrDefault();
        if (next.Name != null)
        {
            snap.NextFestivalName = next.Name;
            snap.DaysToNextFestival = (int)(next.Date - today).TotalDays;
        }
        return snap;
    }
}