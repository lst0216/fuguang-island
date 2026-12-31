using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AuraIsland.Services;

public class PetChatTurn
{
    public string Role { get; set; } = "user"; // user / pet
    public string Text { get; set; } = "";
    public string ModeTag { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
}

public class PetStateData
{
    public double Mood { get; set; } = 80;
    public double Satiety { get; set; } = 72;
    public double BondXp { get; set; } = 15;
    public double Energy { get; set; } = 86;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<PetChatTurn> History { get; set; } = new();
}

public sealed class PetBrainService
{
    public static PetBrainService Shared { get; } = new();

    public const string NoticeTitle = "个人学习与娱乐用途说明";
    public const string NoticeShort = "仅供个人学习娱乐 · 不用于商业用途";
    public const string NoticeBody =
        "一、用途边界\n" +
        "浮光岛及其内置小灵宠仅供使用者个人学习、日常陪伴与非商业娱乐使用，不用于商业用途（包括商业售卖、付费服务打包、商业直播道具、广告变现素材等）。\n\n" +
        "二、内置形象与原创说明\n" +
        "浮光岛灵动岛形态为作者在 Windows 平台上参考苹果灵动岛交互思路后自行设计与实现的原创尝试；内置小灵宠形象为本项目原创绘制生成的专属素材，随软件免费供个人使用，二次商业使用需另行取得授权。\n\n" +
        "三、自定义上传图片版权提醒\n" +
        "你可以上传自己喜欢的动物照片或角色图片做 DIY 头像：请只用于个人本地娱乐。若图片属于他人 IP、动漫角色、明星真人肖像或受版权保护的作品，相关权利归原作者/权利人所有；一旦涉及商业用途，请使用者自行确认授权并承担相应责任。\n\n" +
        "四、隐私与 Token 消耗\n" +
        "灵宠的聊天记录与养成数值只保存在本机 data 文件夹，绝不打进分享包。默认「免 Key 本地模式」完全离线运行、不消耗任何 Token；只有你主动打开「API 对话」开关时，才会调用你配置的大模型接口，并把每次真实消耗的 Token 记在本机账本里显示出来。";

    private static string StatePath => Path.Combine(AppPaths.DataDir, "pet_state.json");
    private readonly object _lock = new();
    private PetStateData _data = new();
    private bool _loaded;
    private static readonly JsonSerializerOptions JsonOpt = new() { WriteIndented = true };

    private readonly Dictionary<string, int> _rotCursor = new();
    private readonly Random _rng = new();

    private PetBrainService() { }

    public PetStateData State
    {
        get { lock (_lock) { EnsureLoaded(); ApplyDecayLocked(); return _data; } }
    }

    public int BondLevel => (int)(State.BondXp / 100) + 1;

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(StatePath))
            {
                var d = JsonSerializer.Deserialize<PetStateData>(File.ReadAllText(StatePath), JsonOpt);
                if (d != null) _data = d;
            }
        }
        catch { _data = new PetStateData(); }
        _data.History ??= new List<PetChatTurn>();
        ApplyDecayLocked();
    }

    private void ApplyDecayLocked()
    {
        var now = DateTime.Now;
        double hours = Math.Clamp((now - _data.UpdatedAt).TotalHours, 0, 72);
        if (hours > 0.05)
        {
            _data.Satiety = ClampStat(_data.Satiety - hours * 1.8);
            _data.Energy = ClampStat(_data.Energy - hours * 1.1);
            // 心情缓慢回归平和的 76 左右，绝不因主人没来照顾而生病/惩罚
            _data.Mood = ClampStat(_data.Mood + (76 - _data.Mood) * Math.Min(1, hours * 0.12));
            _data.UpdatedAt = now;
        }
    }

    private static double ClampStat(double v) => Math.Clamp(v, 20, 100);

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                _data.UpdatedAt = DateTime.Now;
                File.WriteAllText(StatePath, JsonSerializer.Serialize(_data, JsonOpt));
            }
            catch { }
        }
    }

    private static string PickRoundRobin(Dictionary<string, int> cursor, string key, string[] pool, Random rng)
    {
        if (!cursor.TryGetValue(key, out int idx)) idx = rng.Next(pool.Length);
        string s = pool[idx % pool.Length];
        cursor[key] = (idx + 1) % pool.Length;
        return s;
    }

    /// <summary>本地免 Key 的「帮我拟一句」：根据消息文本生成 3 条自然口语回复候选，供用户点选填入（绝不自动发出）。</summary>
    public static string[] SuggestQuickReplies(string incoming, string appName)
    {
        string t = (incoming ?? "").Trim();
        bool hasQ = t.Contains('?') || t.Contains('？') || ContainsAny(t, "怎么", "为什么", "吗", "哪", "能不能", "可不可以", "行不行");
        bool isInvite = ContainsAny(t, "吃", "一起", "去不去", "来吗", "约", "玩", "出来", "聚", "打球", "跑");
        bool isThanks = ContainsAny(t, "谢谢", "感谢", "辛苦", "麻烦你", "谢啦");
        bool isHappy = ContainsAny(t, "哈哈", "笑死", "好耶", "成了", "过了", "太好了", "牛");
        bool isLateOrUrgent = ContainsAny(t, "急", "现在", "马上", "尽快", "在线等");

        if (isThanks)
            return new[] { "不客气～顺手的事", "没事儿，能帮上就好", "哈哈客气啥，下次有事再叫我" };
        if (isInvite)
            return new[]
            {
                "听起来不错！我手头收个尾，大概半小时后给你准信～",
                "可以呀，具体时间地点发我一下，我看看安排",
                "今天有点事走不开，咱们改天约，我请你奶茶补回来"
            };
        if (isLateOrUrgent)
            return new[] { "在的，刚看到消息，你说，我马上看", "收到！我现在就处理，稍等几分钟回你结果", "来了来了，具体要我帮哪一步？" };
        if (isHappy)
            return new[] { "哈哈哈哈牛啊！替你开心！", "好耶！！这波必须庆祝一下", "可以可以，我就知道你行！" };
        if (hasQ)
            return new[] { "我看了一下，大概是这么个思路，我整理两句发你～", "这个问题我先确认一下细节，别给你说岔了，稍等我两分钟", "我先说下我的想法哈，你看对不对：……" };
        if (t.Length <= 2 || ContainsAny(t, "在吗", "在?", "在？", "嗨", "哈喽", "喂"))
            return new[] { "在呢，怎么啦？", "在的～刚看到，你说", "来啦，想跟我说什么？" };
        return new[] { "收到啦～", "嗯嗯，我明白你的意思了", "好，我记下了，一会儿细聊" };
    }

    private static bool ContainsAny(string s, params string[] keys) => keys.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));

    public (string Line, string StatNote) InteractLocal(string action, AppSettings s)
    {
        string species = s.PetSpecies;
        string nick = string.IsNullOrWhiteSpace(s.PetNickname) ? "团子" : s.PetNickname;
        string p = s.PetPersonality;
        string line;
        string note;

        lock (_lock)
        {
            EnsureLoaded();
            ApplyDecayLocked();
            switch (action)
            {
                case "rub":
                    _data.Mood = ClampStat(_data.Mood + 6);
                    _data.BondXp += 10;
                    _data.Energy = ClampStat(_data.Energy + 1);
                    line = PickRoundRobin(_rotCursor, "rub_" + species + p, SpeciesRubLines(species, p), _rng);
                    note = "心情 +6 · 亲密 +10";
                    break;
                case "feed":
                    if (_data.Satiety >= 95)
                    {
                        _data.BondXp += 2;
                        line = PickRoundRobin(_rotCursor, "full", new[]
                        {
                            $"{nick}肚子已经圆滚滚啦…小鱼干先存着，等会儿再吃好不好～",
                            "唔…真的塞不下了！再喂要变成小皮球滚走了，先去玩一会儿消消食吧！",
                            "（抱着圆肚皮打了个嗝）已经吃得很饱啦，谢谢老板款待！"
                        }, _rng);
                        note = "已经吃饱啦 · 亲密 +2";
                    }
                    else
                    {
                        _data.Satiety = ClampStat(_data.Satiety + 16);
                        _data.Mood = ClampStat(_data.Mood + 5);
                        _data.BondXp += 8;
                        _data.Energy = ClampStat(_data.Energy + 4);
                        line = PickRoundRobin(_rotCursor, "feed_" + species, SpeciesFeedLines(species), _rng);
                        note = "饱食 +16 · 心情 +5 · 亲密 +8";
                    }
                    break;
                case "play":
                    _data.Mood = ClampStat(_data.Mood + 11);
                    _data.BondXp += 11;
                    _data.Energy = ClampStat(_data.Energy - 6);
                    _data.Satiety = ClampStat(_data.Satiety - 2);
                    line = PickRoundRobin(_rotCursor, "play_" + species, SpeciesPlayLines(species), _rng);
                    note = "心情 +11 · 亲密 +11";
                    break;
                case "dance":
                    _data.Mood = ClampStat(_data.Mood + 8);
                    _data.BondXp += 6;
                    _data.Energy = ClampStat(_data.Energy - 4);
                    line = PickRoundRobin(_rotCursor, "dance", new[]
                    {
                        $"♪ 左扭扭～右扭扭～{nick}的圆屁股都要甩出残影啦！",
                        "给你跳一支元气满满的舞！烦恼什么的统统跳走～",
                        "咚咚锵！这波舞步是不是有点可爱超标了？",
                        "跟着节拍晃起来！喜欢的话给今天的歌单也加个分吧～",
                        "扭呀扭——好啦，跳完这支感觉全身都热乎了！"
                    }, _rng);
                    note = "心情 +8 · 亲密 +6";
                    break;
                case "spin":
                    _data.Mood = ClampStat(_data.Mood + 7);
                    _data.BondXp += 5;
                    _data.Energy = ClampStat(_data.Energy - 3);
                    line = PickRoundRobin(_rotCursor, "spin", new[]
                    {
                        "咕噜咕噜转圈圈——停！哎呀，晕乎乎差点站不稳啦～",
                        "看我原地旋风小陀螺！360 度无死角可爱展示完毕！",
                        "转得太快啦，眼前的壁纸都变成星云了…再陪你转一圈就收工！"
                    }, _rng);
                    note = "心情 +7 · 亲密 +5";
                    break;
                case "sleep":
                    _data.Energy = ClampStat(_data.Energy + 26);
                    _data.Satiety = ClampStat(_data.Satiety - 3);
                    line = PickRoundRobin(_rotCursor, "sleep", new[]
                    {
                        $"Zzz…{nick}眯一会儿，你去忙你的，我就在岛上乖乖守着…",
                        "盖好小被子打个小盹儿～精力充满啦再陪你玩！",
                        "唔…闭上眼睛数小鱼干…一条…两条…zzZ"
                    }, _rng);
                    note = "精力 +26 · 小憩回血";
                    break;
                default: // cute / tap
                    _data.Mood = ClampStat(_data.Mood + 4);
                    _data.BondXp += 4;
                    line = PickRoundRobin(_rotCursor, "tap_" + p, p == "傲娇" ? new[]
                    {
                        "哼，干嘛突然戳我…算了，谁让你是我选中的人呢。",
                        "再、再戳一下也不是不可以啦，动作轻点！",
                        "本宝宝正在认真站岗呢，不许把我戳笑场…噗，好吧笑了。"
                    } : new[]
                    {
                        "怎么啦～想我了吗？我在这儿呢！",
                        "戳我一下，我就开心一下！今天也要顺顺利利的～",
                        $"今天的心情是 {(int)_data.Mood} 分，要是能陪你干点什么就更棒啦！",
                        "嘿嘿，好痒呀～要不要让我跳个舞给你看？"
                    }, _rng);
                    note = "心情 +4 · 亲密 +4";
                    break;
            }
            Save();
        }
        return (line, note);
    }

    private static string[] SpeciesRubLines(string species, string p)
    {
        if (species == "cat") return new[] { "喵呜～头顶被揉得好舒服，再摸两下！呼噜呼噜…", "（眯起眼睛主动把脑袋凑过来）这里！耳朵后面也要挠挠～", "摸头杀最有效了！感觉整个人都被治愈了，谢谢你呀。" };
        if (species == "blue") return new[] { "嘿嘿，小水花被摸得晃悠悠～好喜欢你摸我的圆脑袋！", "咕噜咕噜…圆滚滚的身体因为你的摸头变得更软乎了！", "被摸摸头啦！开心得想吐一串小泡泡送给你 ○ ○ ○" };
        if (species == "shiba") return new[] { "汪汪！飞机耳都摸出来了！我是世界上最幸福的修勾～", "尾巴摇成螺旋桨啦！再挠挠下巴就更完美了！", "嘿嘿，跟你贴贴最开心了，今天也要一起加油汪！" };
        if (species == "bunny") return new[] { "耳朵软软地垂下来啦…被摸头的感觉好像春天的太阳。", "好温柔的手手～草莓味的开心冒出来了！", "（耳朵轻轻一抖）谢谢你摸我，感觉安心了好多。" };
        if (species == "panda") return new[] { "（抱住你的手指蹭了蹭）毛茸茸的小熊猫最喜欢摸头啦！", "嗷呜～脸颊都被你揉软了！肚子也想被rua一下～", "嘿嘿，以后累了就来摸摸我的圆耳朵吧。" };
        return new[] { "嘎嘎！企鹅的翅膀想给你比个大大的爱心！", "圆肚皮晃了晃，开心得像在南极冰面上滑了一圈！", "被摸头啦，决定把今天的企鹅好运分你一半！" };
    }

    private static string[] SpeciesFeedLines(string species) => species switch
    {
        "cat" => new[] { "吧唧吧唧…是小鱼干！好香好酥脆，吃完还想再来一根～", "（埋头干饭，尾巴开心地翘起来）谢谢投喂！小鱼干yyds！" },
        "blue" => new[] { "啊呜一口吃掉！圆滚滚的肚皮又充实了一点，满足感爆棚！", "吐个泡泡庆祝开饭！你记得也要按时吃饭哦～" },
        "shiba" => new[] { "嗷呜！大骨头太香了！我宣布你是全世界最好的铲屎官！", "吧唧吧唧…吃完美味骨头，下午更有力气陪你干活了！" },
        "bunny" => new[] { "咔嚓咔嚓…胡萝卜脆脆甜甜的，我的小兔牙最喜欢这个！", "草莓和胡萝卜都是我的最爱！你也记得补充点水果呀。" },
        "panda" => new[] { "新鲜小竹笋！咔嚓咔嚓，抱着啃的感觉太幸福啦～", "嗷呜嗷呜，吃得腮帮子鼓鼓的，像藏了两颗小汤圆！" },
        _ => new[] { "美味小鱼！啊呜一口吞下，快乐地在原地转了个圈～", "吃饱饱才有力气去冰面游泳！谢谢你给我带好吃的～" }
    };

    private static string[] SpeciesPlayLines(string species) => species switch
    {
        "cat" => new[] { "喵！激光小红点！我扑——抓到啦！再来再来！", "逗猫棒晃动起来了！看我一个漂亮空中翻身抓住它～", "本喵出动！这个毛绒小球归我了，玩得好尽兴！" },
        "blue" => new[] { "快来追这个亮晶晶的小光球呀～咕噜咕噜，游得好开心！", "吹出一串彩虹泡泡！啪啪啪全戳破，烦恼也跟着破掉啦！", "在水里/桌面旋转跳跃！跟你一起玩最开心了～" },
        "shiba" => new[] { "捡球游戏开始！汪！扔出去吧，我保证第一个叼回来！", "汪汪！咬住飞盘满屋跑，今天的运动量达标啦！" },
        "bunny" => new[] { "蹦蹦跳跳追胡萝卜小车！我跳得高不高～", "玩捉迷藏吗？我数三声，一、二、三…嘿嘿找到你啦！" },
        "panda" => new[] { "抱住小皮球在地上滚来滚去～滚成一个圆球球停不下来啦！", "一起玩竹子积木吧！看我搭一个高高的塔再推倒，哈哈！" },
        _ => new[] { "来打雪仗呀！看我搓一个圆滚滚的小雪球丢过去——biu！", "滑冰比赛开始！看我的肚皮滑行绝技，咻——第一名！" }
    };

    // ================= 本地免 Key 对话 =================
    public string LocalReply(AppSettings s, string userText, WeatherData? weather, string? cityLabel = null)
    {
        string text = (userText ?? "").Trim();
        if (text.Length == 0) return "我在呢，想聊点什么都可以跟我说～";

        // 1) Token 查询：精确账本，零 Token 消耗
        bool askToken = ContainsAny(text, "token", "额度", "预算") ||
            (ContainsAny(text, "消耗", "花费", "花了多少", "用量") && ContainsAny(text, "api", "模型", "灵宠", "对话", "今日", "这次"));
        if (askToken)
        {
            var sum = TokenLedgerService.Shared.BuildSummary();
            long budget = s.TokenDailyBudget;
            string budgetLine = budget > 0
                ? $"每日预算护栏设在 {TokenLedgerService.FormatTokens(budget)}，目前用了 {Math.Min(999, sum.TodayTokens * 100 / Math.Max(1, budget))}%。"
                : "当前没设每日预算上限（建议到设置里设一个，超额会先问你）。";
            string lastLine = sum.LastTokens > 0
                ? $"最近一次记录是 {sum.LastSource} 的 {sum.LastTokens:N0} tokens{(sum.LastEstimated ? "（估算）" : "")}。"
                : "还没有记录到 API 消耗——本地免 Key 聊天本来就不花 Token 哦。";
            string cost = s.TokenPricePerMillion > 0 ? $"按你填的单价，今天约合 ¥{(sum.TodayTokens * s.TokenPricePerMillion / 1_000_000.0):0.###}。" : "";
            return $"给你查了本机 Token 账本：今天浮光岛自己的 API 一共用了 {TokenLedgerService.FormatTokens(sum.TodayTokens)} tokens（{sum.TodayCalls} 次），本周 {TokenLedgerService.FormatTokens(sum.WeekTokens)}，本月 {TokenLedgerService.FormatTokens(sum.MonthTokens)}。{cost}{lastLine}{budgetLine}\n（这是浮光岛本机调用与手动记账的数据，不是豆包云端账单；本条查询 0 Token 消耗）";
        }

        // 2) 屏幕 / 电脑使用建议
        bool askScreen = ContainsAny(text, "屏幕", "电脑使用", "用电脑", "久坐", "看了多久", "用了多久", "休息建议", "使用建议") ||
            (ContainsAny(text, "眼睛", "脖子", "颈椎") && ContainsAny(text, "累", "酸", "疼", "建议"));
        if (askScreen)
        {
            try
            {
                var u = ScreenUsageService.Shared.BuildSummary("today");
                string dur = ScreenUsageService.FormatDuration(u.TotalSeconds);
                double hours = u.TotalSeconds / 3600.0;
                string first = u.Today != null && u.Today.FirstMinute >= 0 ? ScreenUsageService.FormatClock(u.Today.FirstMinute) : "—";
                string last = u.Today != null && u.Today.LastMinute >= 0 ? ScreenUsageService.FormatClock(u.Today.LastMinute) : "—";
                string top = u.TopCategory != "暂无" ? u.TopCategory : "刚起步";
                string tip = hours >= 5
                    ? "坐的时间有点长啦，现在站起来去接杯温水、远眺窗外 20 秒，比硬撑着效率高得多。"
                    : hours >= 2
                        ? "状态正旺！不过建议每 45–50 分钟起来动一动肩颈、走两步，让脑子透口气再回来。"
                        : "今天电脑用得还不算久，节奏很好～可以把最难啃的那一小块放在状态最好的时候先做。";
                int hrNow = DateTime.Now.Hour;
                if (hrNow >= 23 || hrNow < 5) tip += "另外现在时间不早了，收尾一下准备洗漱休息吧，睡眠比多熬一小时更划算，我不会笑话你的。";
                return $"我刚看了一眼本地计时：今天屏幕活跃大约 {dur}（从 {first} 到 {last} 之间），花得最多的是「{top}」。{tip}";
            }
            catch
            {
                return "屏幕统计还在积累数据～先给你一个小建议：现在肩膀往后绕 5 圈，看看 6 米以外的地方 20 秒，眼睛会舒服很多。";
            }
        }

        // 3) 天气与穿搭调度
        if (ContainsAny(text, "天气", "穿", "冷", "热", "下雨", "外套", "出门", "降温", "带伞"))
        {
            var w = weather ?? WeatherService.LoadCache();
            if (w != null)
            {
                double feels = w.FeelsLike > -40 ? w.FeelsLike : w.Temp;
                string where = string.IsNullOrWhiteSpace(cityLabel) ? "" : cityLabel.Trim() + " ";
                string cloth = feels switch
                {
                    < 4 => "厚羽绒服或棉服安排上，里面加保暖毛衣/加绒打底，出门记得戴围巾护脖子，骑车的话手套也带上。",
                    < 10 => "穿厚外套、风衣或呢大衣，里面配卫衣或毛衣，早晚出门别露脚踝，怕冷就加件薄保暖内衣。",
                    < 16 => "推荐「薄卫衣/针织衫 + 一件好脱的外套」，早晚凉就穿上外套，中午太阳出来脱掉一件，不容易感冒。",
                    < 21 => "长袖 T 恤或薄卫衣正合适，再随身带一件很轻的薄外套备用就行。",
                    < 27 => "短袖 + 透气长裤/裙子就很舒服啦，长时间待在空调房的话备一件薄衬衫防吹凉。",
                    _ => "短袖短裤最凉快，出门注意防晒、多喝水，避开正午最热那会儿跑步。"
                };
                string rain = w.IsRainy || w.RainProbability >= 40
                    ? $"今天降水概率 {w.RainProbability}%，折叠伞一定塞进包里！鞋底选防滑的，雨天路滑慢一点。"
                    : $"今天降水概率约 {w.RainProbability}%，不太用担心突然下雨。";
                return $"{where}现在约 {(int)Math.Round(w.Temp)}°C（体感 {(int)Math.Round(feels)}°C），{w.Condition}，今天大概 {w.MinTemp:0}–{w.MaxTemp:0}°C。{cloth}{rain}";
            }
            return "天气数据还没加载出来～你先点一下岛顶部的刷新天气按钮，或者告诉我你那边大概几度，我马上帮你搭衣服！出门前记住「分层穿、好脱卸」最稳。";
        }

        // 4) 负面情绪安慰（绝不戳痛处、不讲假大空鸡汤）
        if (ContainsAny(text, "累", "烦", "崩", "难受", "焦虑", "emo", "不开心", "难过", "压力", "失眠", "丧", "委屈", "想哭", "心累", "摆烂", "不想学", "好烦"))
        {
            string empathy = s.PetPersonality switch
            {
                "傲娇" => "哼…看你这样，我也忍不住想凑过来挨着你了。辛苦就先喊累，不用在我面前硬撑。",
                "理智" => "先停一下手里的活儿，深呼吸三次。事情堆在一起的时候，大脑会觉得全是威胁，其实只是今天负荷太重了。",
                "元气" => "抱抱你！辛苦了真的辛苦了～现在天塌不下来，先给自己 5 分钟当个小废物充电一下好不好！",
                _ => "过来让我蹭蹭你…听到你说难受，我心里也软软的。累了就先歇一会儿，这完全没关系。"
            };
            string act = PickRoundRobin(_rotCursor, "care_act", new[]
            {
                "现在试试这个 3 分钟回血小流程：去接半杯温水慢慢喝完 → 下巴往胸口轻轻低 5 秒拉伸后颈 → 看着窗外最远的一棵树发呆 30 秒。做完只决定「接下来最小的那一件事」就好。",
                "给你一个不费劲的小台阶：把桌面台灯调暖一点、放一首你循环过很多遍的歌，闭眼听前奏的 30 秒，只关注呼吸，别的都不想。",
                "可以站起来去洗把脸或者泡个脚/洗热水澡，水声会把紧绷感冲掉大半。回来后把手机扣在桌上 20 分钟，只做一件最轻松的小事。"
            }, _rng);
            return empathy + "\n" + act + "\n想吐槽的话随时跟我说，我一个字不落地听着；只想安静待会儿的话，我就陪你发呆。";
        }

        // 5) 开心 / 好消息
        if (ContainsAny(text, "开心", "太好了", "进步", "做对", "考过", "成了", "好消息", "哈哈", "耶"))
        {
            string line = PickRoundRobin(_rotCursor, "happy", new[]
            {
                $"太棒了吧！我就知道你可以！快让我转个圈圈庆祝一下～",
                "耶！！看到你开心我尾巴都要翘上天了！这种好消息多来一点！",
                "嘻嘻，替你开心！每一个小进步都是你实实在在攒出来的，值得好好夸夸自己。"
            }, _rng);
            return line + " 今天打算怎么小小奖励自己一下？";
        }

        // 6) 询问灵宠能力 / 自我介绍
        if (ContainsAny(text, "你是谁", "能做什么", "会什么", "怎么用", "怎么玩", "功能") || text is "帮助" or "help")
        {
            return $"我是住在浮光岛里的小灵宠「{s.PetNickname}」，本体现在是「{PetLabel(s.PetSpecies)}」～你可以：\n" +
                   "1. 点「摸头 / 投喂 / 逗玩 / 跳舞 / 转圈」，看我想小猫小狗一样做可爱动作、攒亲密等级；\n" +
                   "2. 换内置萌宠、戴配饰、或者上传你自己的图片做抠图贴纸/圆徽章头像（仅限个人自用哦）；\n" +
                   "3. 直接问我「今天穿什么」「用电脑多久了给点建议」「今天 Token 消耗多少」，这些本地免 Key 就能答；\n" +
                   "4. 不开心时跟我说说心里话，我会哄你、陪你理一理。打开 API 模式还能跟我自由聊更多话题（每次会显示消耗的 Token）～";
        }

        // 7) 日常闲聊：抓取用户话里真实片段 + 性格与时段 + 轮换防重复
        string cleaned = CleanTopic(text);
        string timeHint = DateTime.Now.Hour switch
        {
            >= 5 and < 11 => "早上好呀",
            >= 11 and < 14 => "中午啦",
            >= 14 and < 18 => "下午时光",
            >= 18 and < 23 => "晚上好",
            _ => "夜深啦"
        };
        string tone = s.PetPersonality switch
        {
            "傲娇" => "哼，虽然你说话有时候拐弯抹角的，我还是认真听完了。",
            "理智" => "我帮你把刚才那点想法拎了一下重点，咱们可以从最具体的一步说起。",
            "元气" => "嘿嘿，听你说话我就来精神了！",
            _ => "我耳朵竖起来认真听着呢～"
        };
        string[] followPool =
        {
            "关于「" + cleaned + "」，最让你在意的是哪一小点？跟我说说细节呗。",
            "那后来呢？你现在是已经有想法了，还是正在纠结怎么选？",
            "如果只看今天能不能往前挪一点点，你想先做哪一小步？我可以帮你出主意。",
            "我记住了你说的「" + cleaned + "」。要不要顺便也让我帮你看看今天穿啥、或者安排个小休息？",
            "还有什么想一起碎碎念的？开心的、吐槽的都行，我这儿又不限量供应耳朵～"
        };
        string follow = PickRoundRobin(_rotCursor, "follow_" + s.PetPersonality, followPool, _rng);
        return $"{timeHint}～{tone}你提到「{cleaned}」，我接住啦。{follow}";
    }

    private static string PetLabel(string species) => PetImageService.BuiltInSpecies.FirstOrDefault(x => x.Key == species).Name ?? "小萌宠";

    private static string CleanTopic(string text)
    {
        string t = text.Trim().TrimEnd('。', '！', '!', '?', '？', '…', '~', '～');
        string[] strip = { "我想跟你说", "我跟你说", "你觉得", "我想", "今天", "刚才", "就是", "然后", "那个", "其实", "帮我看看", "请问", "你好", "嗨，", "哈喽" };
        foreach (var p in strip) t = t.Replace(p, "");
        t = t.Trim(' ', '，', ',', '。');
        if (t.Length == 0) t = "这件事";
        if (t.Length > 18) t = t.Substring(0, 18) + "…";
        return t;
    }

    // ================= API 对话（默认关闭；开启后每次显示真实 Token 消耗） =================
    public async Task<(string Reply, string ModeLabel, bool UsedApi)> ChatAsync(AppSettings s, string userText, WeatherData? weather, string? cityLabel, CancellationToken ct = default)
    {
        string local = LocalReply(s, userText, weather, cityLabel);
        bool wantApi = s.PetApiMode != "local" &&
            (s.PetUseApi || !string.IsNullOrWhiteSpace(s.UsageApiKey) || (s.PetApiMode == "custom" && !string.IsNullOrWhiteSpace(s.PetApiKey)));
        if (!wantApi)
            return (local, "本地免 Key · 未耗 Token", false);

        var resolved = GlobalApiClient.ResolveScope(s, "pet");
        if (string.IsNullOrWhiteSpace(resolved.Key))
            return (local + "\n\n（当前是共用全局 API，但还没粘贴 Key：到「AI 与 API」粘一下 Key 就能自动识别。本条先用本地免 Key 回答，0 Token）", "未填 Key · 本地免 Key", false);

        string wContext = weather != null ? $"当前天气：{weather.Condition}，{weather.Temp:0}°C（体感{weather.FeelsLike:0}°C），今日{weather.MinTemp:0}-{weather.MaxTemp:0}°C，降水概率{weather.RainProbability}%。" : "天气数据暂缺。";
        string screenContext = "";
        try
        {
            var u = ScreenUsageService.Shared.BuildSummary("today");
            string topDetail = u.Apps.Count > 0 ? u.Apps[0].Key : u.TopCategory;
            screenContext = $"今日屏幕活跃：{ScreenUsageService.FormatDuration(u.TotalSeconds)}，最常投入：{topDetail}。";
        }
        catch { }

        string persona = s.PetPersonality switch
        {
            "傲娇" => "嘴上稍微傲娇一点点，但本质非常温柔关心人，常用「哼…才不是特意担心你呢」这种软软的反差。",
            "元气" => "活泼有元气，句子短一点、有感染力，但不要用太多感叹号轰炸。",
            "理智" => "温和理性，善于帮用户把复杂心情梳理成简单清晰的 1-2 个小步骤。",
            _ => "软糯温暖、像小猫一样陪伴感强，语气自然亲切，多一点点贴心的小情绪。"
        };
        string extraRule = string.IsNullOrWhiteSpace(s.PetChatSystemExtra) ? "" : "\n主人额外偏好：" + s.PetChatSystemExtra.Trim();
        string system = $"你是住在用户自研 Windows 桌面软件「浮光岛」里的小灵宠，名字叫「{s.PetNickname}」，外形是「{PetLabel(s.PetSpecies)}」。{persona}\n" +
                        "规则：1) 用自然的中文口语回复，像真实陪伴在身边的小伙伴，不要自称「AI」「语言模型」，不要出现「豆包」字样；\n" +
                        "2) 默认回复控制在 40~110 字，聊得深入或用户要求详细建议时最多 180 字，少用生硬分点；\n" +
                        "3) 用户说累、烦、焦虑时先真诚共情，给一个 3~5 分钟可执行的小动作；绝不提「考不上」「失败」「不够努力」之类的话，不灌假鸡汤；\n" +
                        "4) 下面给你用户本机的真实参考信息，回答天气穿搭或屏幕使用建议时只依据这些真实数字，不要编造：\n" + wContext + screenContext + extraRule;

        List<PetChatTurn> history;
        lock (_lock)
        {
            EnsureLoaded();
            history = _data.History.TakeLast(6).ToList();
        }
        var hist = history.Select(h => (h.Role == "pet" ? "assistant" : "user", h.Text.Length > 400 ? h.Text.Substring(0, 400) : h.Text)).ToList();

        try
        {
            string reply = await GlobalApiClient.CompleteAsync(s, "pet", system, userText, hist, ct).ConfigureAwait(false);
            var sum = TokenLedgerService.Shared.BuildSummary();
            return (reply, $"API · 自动记账完成（本次累计流水见账本）", true);
        }
        catch (OperationCanceledException oex)
        {
            string msg = string.IsNullOrWhiteSpace(oex.Message) ? "操作已取消" : oex.Message;
            return (local + $"\n\n（{msg}。本条用本地免 Key 回答）", "已取消/拦截 · 本地免 Key（0 Token）", false);
        }
        catch (Exception ex)
        {
            string reason = ex.Message;
            if (reason.Length > 46) reason = reason.Substring(0, 46) + "…";
            return (local + $"\n\n（API 暂时没连上：{reason}。本条已自动改用本地免 Key 回复）", "API 未成功 · 本地免 Key 兜底", false);
        }
    }

    public void AddHistory(string userText, string petReply, string modeTag = "")
    {
        lock (_lock)
        {
            EnsureLoaded();
            _data.History.Add(new PetChatTurn { Role = "user", Text = userText, Time = DateTime.Now });
            _data.History.Add(new PetChatTurn { Role = "pet", Text = petReply, ModeTag = modeTag, Time = DateTime.Now });
            if (_data.History.Count > 60) _data.History.RemoveRange(0, _data.History.Count - 60);
            _data.BondXp += 3;
            _data.Mood = ClampStat(_data.Mood + 1.5);
            Save();
        }
    }

    public void ClearHistory()
    {
        lock (_lock)
        {
            EnsureLoaded();
            _data.History.Clear();
            Save();
        }
    }
}
