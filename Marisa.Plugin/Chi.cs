using Marisa.Database;
using Marisa.Database.Entity.Plugin;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.Util;
using Microsoft.Extensions.DependencyInjection;

namespace Marisa.Plugin;

[MarisaPluginDoc("解决**中午吃什么**这一人生 N 大难题之一")]
[MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger))]
public class Chi : MarisaPluginBase
{
    private const int Times = 5;
    public const string DefaultPlaceName = "西工大";
    public const double NoveltyProbability = 0.05;

    private static readonly string[] StrongLeadingPrefixes =
    [
        "今天中午", "今天晚上", "今天早上", "明天中午", "明天晚上", "明天早上",
        "今天", "今晚", "今早", "明天", "明早", "明晚",
        "早上", "早晨", "早饭", "早餐", "上午",
        "中午", "午饭", "午餐", "下午茶", "下午",
        "晚上", "晚饭", "晚餐", "夜宵", "宵夜",
        "待会儿", "待会", "一会儿", "一会", "等下", "等会", "现在",
        "帮我选", "随机", "来点", "去", "在"
    ];

    private static readonly string[] ExplicitCommandPrefixes =
    [
        "chi", "吃啥", "吃什么"
    ];

    private static readonly char[] SentenceBreakChars =
    [
        '，', ',', '。', '.', '；', ';', '、', '\n', '\r'
    ];

    public static readonly string[] DefaultNormalMeals =
    [
        // ================== 【正常/经典家常炒菜（下饭神菜）】 ==================
        "糖醋里脊（酸甜口YYDS）",
        "麻婆豆腐",
        "地三鲜（东北菜的灵魂）",
        "回锅肉",
        "辣子鸡丁",
        "蒜苔炒肉",
        "干锅土豆片",
        "铁板日本豆腐",
        "鱼香茄子",
        "西红柿鸡蛋（永远的经典）",
        "葱爆羊肉",
        "木须肉",
        "青椒炒肉丝",
        "干煸四季豆",
        "溜肉段",
        "爆炒肥肠（爱的人爱死）",
        "金汤肥牛",

        // ================== 【正常/下馆子与聚餐类】 ==================
        "东门外苍蝇馆子",
        "外婆印象",
        "绿茶餐厅",
        "东北铁锅炖（记得多加贴饼子）",
        "新疆炒米粉（微辣也是辣！）",
        "随便找家日料吃吃",
        "酸菜鱼（多吃鱼变聪明）",
        "农家小炒肉",
        "水煮肉片",
        "烤鱼",
        "潮汕牛肉火锅",
        "毛血旺",
        "串串香",
        "冒菜（一个人的火锅）",
        "北京烤鸭",
        "椰子鸡火锅（清淡养生）",
        "牛蛙火锅/干锅牛蛙",
        "猪肚鸡",

        // ================== 【正常/食堂与外卖快餐盖饭】 ==================
        "盖浇饭",
        "牛肉饭",
        "麻辣拌",
        "水果捞",
        "炒面or炒饭",
        "喝粥吃饼",
        "清真食堂烤肉饭",
        "麻辣香锅",
        "食堂自选菜（称重刺客）",
        "铁板烧",
        "食堂阿姨手抖特供打饭（看阿姨心情）",
        "鱼香肉丝盖饭",
        "宫保鸡丁盖饭",
        "咖喱鸡肉饭",
        "照烧鸡排饭",
        "台湾卤肉饭",
        "日式蛋包饭",
        "脆皮五花肉饭",
        "蜜汁叉烧饭",
        "排骨米饭",
        "黄焖排骨/黄焖猪脚",
        "滑蛋虾仁饭",
        "木桶饭",
        "石锅拌饭",
        "烤肉拌饭",
        "烧鸭饭",
        "白切鸡饭",

        // ================== 【正常/面、粉、米线】 ==================
        "二楼食堂的面",
        "重庆小面",
        "老碗面",
        "清真兰州拉面",
        "牛阿达拉面（先喝汤！）",
        "鸡汤刀削面",
        "油泼刀削面",
        "炸酱刀削面",
        "炒刀削面",
        "阿香米线",
        "宽窄巷",
        "哥妹俩土豆粉",
        "魏家凉皮",
        "黄焖鸡米饭",
        "池奈",
        "沙县大酒店（点个鸭腿犒劳自己）",
        "螺蛳粉（在宿舍吃记得开窗通风）",
        "隆江猪脚饭（终极浪漫）",
        "广式煲仔饭",
        "葱油拌面",
        "四川担担面",
        "武汉热干面",
        "鸭血粉丝汤",
        "砂锅米线",
        "新疆拌面/拉条子",
        "干炒牛河",
        "云南过桥米线",
        "桂林米粉",
        "锡纸花甲粉",
        "肥肠面",
        "猪肝面",
        "西红柿鸡蛋面",
        "朝鲜冷面（夏天吃绝了）",

        // ================== 【正常/包子点心与碳水小吃】 ==================
        "红油抄手/馄饨",
        "小笼包（小心烫嘴）",
        "生煎包",
        "锅贴/煎饺",
        "水饺（韭菜鸡蛋还是猪肉大葱？）",
        "广东肠粉",
        "虾饺与广式早茶",
        "肉夹馍套餐（三秦套餐走起）",
        "杂粮煎饼（多加脆薄脆）",
        "烧麦（纯碳水包碳水，快乐翻倍）",

        // ================== 【正常/西餐、洋快餐与异国料理】 ==================
        "开封菜（疯狂星期四限定）",
        "麦当劳（今天我是麦门信徒）",
        "必胜客",
        "那家汉堡很厚的汉堡店",
        "汉堡王",
        "萨莉亚（意大利沙县大酒店）",
        "赛百味（假装今天吃得很健康）",
        "达美乐（外卖员竞速测试）",
        "经典意大利肉酱面",
        "墨西哥塔可饼（Taco）",
        "猪排盖饭（Katsudon）",
        "鳗鱼饭",
        "寿司拼盘",
        "咖喱乌冬面",
        "冬阴功汤",
        "泰式菠萝炒饭",
        "越南河粉（Pho）",
        "披萨（芝士就是力量）",
        "原切牛排",

        // ================== 【正常/小摊与走街串巷】 ==================
        "西门小摊的炒面",
        "孜然夹馍",
        "烤！面！筋！",
        "纯淀粉烤肠（吃不饱，记得再来一次）",
        "炸鸡柳（吃不饱，记得再来一次）",
        "炸串夹/拌馍",
        "烤冷面（加卫龙加金针菇）",
        "鸡蛋灌饼",
        "正宗长沙臭豆腐（大概率不正宗）",
        "关东煮（汤底年份成谜）",
        "章鱼小丸子（基本全是面糊子）",
        "掉渣饼",
        "煎饼果子（加两个蛋）",
        "正宗陕西肉夹馍",
        "淮南牛肉汤",
        "烤红薯（冬天必备）",
        "糖炒栗子",
        "铁板鱿鱼",
        "钵钵鸡",
        "盐酥鸡/鸡排",

        // ================== 【正常/轻食、杂食与凑合】 ==================
        "海底捞火锅（工作日限定）",
        "呷哺呷哺",
        "大白印象城烤肉",
        "汉城烧烤",
        "三汁焖锅",
        "烤肉拌饭店",
        "买个泡面得了",
        "韩国拌饭",
        "饺满天下！",
        "去便利店（罗森/711/全家）买个便当凑合",
        "吃草（轻食沙拉，今天减肥！）",
        "去蹭朋友/室友的饭（需要极度厚脸皮）",
        "日式寿喜锅",
        "韩式部队锅",
        "水煮菜配粗粮（极致自律）",
        "全麦面包配无糖豆浆",
        "凉拌菜配白粥",
        "燕麦片泡牛奶"
    ];

    public static readonly string[] NoveltyMeals =
    [
        "西北风（富含负氧离子，零卡零糖）",
        "辟谷（今天修仙，先不吃了）",
        "吃土（月底限定豪华套餐）",
        "老板/导师画的饼（又大又圆，就是有点噎人）",
        "看吃播（赛博意念进食法）",
        "Error 404: 饭 Not Found，建议先喝杯水",
        "吃空气（高逼格极简主义分子料理）",
        "薛定谔的饭：只要我不饿，我就吃过了",
        "要不试试踩个雷？踩完记得回来加到列表里",
        "今天算卦说宜随缘，出门右转第一家店！"
    ];

    private readonly Dictionary<long, (DateTime, int)> _cache = new();
    private readonly object _dataLock = new();
    private readonly Dictionary<string, HashSet<string>> _globalData = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _scopedData = new(StringComparer.OrdinalIgnoreCase);
    private bool _defaultPlaceInitialized;

    public Chi()
    {
        lock (_dataLock)
        {
            using var realm = BotDbContext.OpenRealm();
            foreach (var i in realm.All<Meal>())
            {
                AddStoredMealLocked(i.Place, i.Name);
            }
        }
    }

    public static string GetScopeKey(Message message)
    {
        return message.GroupInfo is not null
            ? $"g:{message.GroupInfo.Id}"
            : $"u:{message.Sender.Id}";
    }

    private static string EncodeScopedPlace(string scopeKey, string place) => $"{scopeKey}:{place}";

    private static bool TryDecodeScopedPlace(string storedPlace, out string scopeKey, out string place)
    {
        if (storedPlace.Length > 2 && (storedPlace.StartsWith("g:", StringComparison.Ordinal) || storedPlace.StartsWith("u:", StringComparison.Ordinal)))
        {
            var secondColon = storedPlace.IndexOf(':', 2);
            if (secondColon > 2 && secondColon + 1 < storedPlace.Length)
            {
                scopeKey = storedPlace[..secondColon];
                place = storedPlace[(secondColon + 1)..];
                return true;
            }
        }

        scopeKey = string.Empty;
        place = storedPlace;
        return false;
    }

    private bool Zuo(long id)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(id, out var value))
            {
                var (time, cnt) = value;
                if (DateTime.Now - time < TimeSpan.FromMinutes(5))
                {
                    if (cnt >= Times) return true;

                    _cache[id] = (DateTime.Now, cnt + 1);
                    return false;
                }

                _cache[id] = (DateTime.Now, 1);
                return false;
            }

            _cache[id] = (DateTime.Now, 1);
            return false;
        }
    }

    private void EnsureDefaultPlaceConfiguredLocked()
    {
        if (_defaultPlaceInitialized) return;

        if (_globalData.TryGetValue(DefaultPlaceName, out var meals))
        {
            meals.UnionWith(DefaultNormalMeals);
        }
        else
        {
            _globalData[DefaultPlaceName] = DefaultNormalMeals.ToHashSet();
        }

        _defaultPlaceInitialized = true;
    }

    private void AddStoredMealLocked(string storedPlace, string meal)
    {
        if (string.IsNullOrWhiteSpace(storedPlace) || string.IsNullOrWhiteSpace(meal)) return;

        if (TryDecodeScopedPlace(storedPlace, out var scopeKey, out var place))
        {
            AddScopedMealLocked(scopeKey, place, meal);
        }
        else
        {
            AddGlobalMealLocked(storedPlace, meal);
        }
    }

    private void AddGlobalMealLocked(string place, string meal)
    {
        if (_globalData.TryGetValue(place, out var value))
        {
            value.Add(meal);
        }
        else
        {
            _globalData[place] = [meal];
        }
    }

    private void AddScopedMealLocked(string scopeKey, string place, string meal)
    {
        if (!_scopedData.TryGetValue(scopeKey, out var places))
        {
            places = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            _scopedData[scopeKey] = places;
        }

        if (places.TryGetValue(place, out var meals))
        {
            meals.Add(meal);
        }
        else
        {
            places[place] = [meal];
        }
    }

    private HashSet<string> GetAvailablePlacesLocked(string scopeKey)
    {
        EnsureDefaultPlaceConfiguredLocked();

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _globalData)
        {
            if (kv.Value.Count > 0) result.Add(kv.Key);
        }

        if (_scopedData.TryGetValue(scopeKey, out var groupPlaces))
        {
            foreach (var kv in groupPlaces)
            {
                if (kv.Value.Count > 0) result.Add(kv.Key);
            }
        }

        return result;
    }

    public string PickMeal(string scopeKey, string place, Random? rng = null)
    {
        var random = rng ?? Random.Shared;

        lock (_dataLock)
        {
            EnsureDefaultPlaceConfiguredLocked();

            if (!string.IsNullOrWhiteSpace(place))
            {
                var candidates = new List<string>();
                var hasScoped = _scopedData.TryGetValue(scopeKey, out var scopedPlaces) &&
                                scopedPlaces.TryGetValue(place, out var scopedMeals) &&
                                scopedMeals.Count > 0;
                if (hasScoped)
                {
                    candidates.AddRange(scopedPlaces![place]);
                }

                var hasGlobal = _globalData.TryGetValue(place, out var globalMeals) && globalMeals.Count > 0;
                if (hasGlobal)
                {
                    candidates.AddRange(globalMeals!);
                }

                if (candidates.Count > 0)
                {
                    var distinct = candidates.Distinct().ToList();
                    if (place.Equals(DefaultPlaceName, StringComparison.OrdinalIgnoreCase) &&
                        NoveltyMeals.Length > 0 &&
                        random.NextDouble() < NoveltyProbability)
                    {
                        return NoveltyMeals[random.Next(NoveltyMeals.Length)];
                    }

                    return distinct[random.Next(distinct.Count)];
                }
            }

            var pool = new List<string>();
            if (_scopedData.TryGetValue(scopeKey, out var allScoped))
            {
                pool.AddRange(allScoped.Values.SelectMany(x => x));
            }
            pool.AddRange(_globalData.Values.SelectMany(x => x));

            var uniquePool = pool.Distinct().ToList();
            if (uniquePool.Count == 0)
            {
                return "还没有可选的，先用 addmeal 给本群加点吃的吧～";
            }

            if (NoveltyMeals.Length > 0 && random.NextDouble() < NoveltyProbability)
            {
                return NoveltyMeals[random.Next(NoveltyMeals.Length)];
            }

            return uniquePool[random.Next(uniquePool.Count)];
        }
    }

    private string ChiSha(long id, string scopeKey, string place)
    {
        if (Zuo(id))
        {
            return "5 分钟内问太多次啦，选择困难症也得歇会儿～就按刚才抽到的去吃吧，ZE！";
        }

        return PickMeal(scopeKey, place);
    }

    public static bool TryParseQuery(string rawText, IReadOnlySet<string>? knownPlaces, out string place)
    {
        place = string.Empty;
        var text = rawText.Trim().TrimEnd('?', '？', '!', '！', '呀', '啊', '呢', '吧').Trim();
        if (string.IsNullOrEmpty(text)) return false;

        // 禁止带句子标点的长闲聊误触发
        if (text.IndexOfAny(SentenceBreakChars) >= 0) return false;

        // 1. 显式强前导命令：chi / 吃啥 / 吃什么（可选空格 + 地点）
        foreach (var cmd in ExplicitCommandPrefixes)
        {
            if (text.Equals(cmd, StringComparison.OrdinalIgnoreCase))
            {
                place = string.Empty;
                return true;
            }

            if (text.StartsWith(cmd, StringComparison.OrdinalIgnoreCase) &&
                text.Length > cmd.Length &&
                char.IsWhiteSpace(text[cmd.Length]))
            {
                place = text[(cmd.Length + 1)..].Trim();
                return place.Length <= 16;
            }
        }

        // 2. 以“吃什么”/“吃啥”结尾时，必须以强前导词开头，或前缀精准命中本群已知地点
        string? prefix = null;
        if (text.EndsWith("吃什么", StringComparison.OrdinalIgnoreCase))
        {
            prefix = text[..^3].Trim();
        }
        else if (text.EndsWith("吃啥", StringComparison.OrdinalIgnoreCase))
        {
            prefix = text[..^2].Trim();
        }

        if (prefix is null) return false;
        if (prefix.Length == 0)
        {
            place = string.Empty;
            return true;
        }

        if (text.Length > 16) return false;

        // 2a. 精确命中本群/默认已知地点（如“西工大吃啥”）
        if (knownPlaces is not null && knownPlaces.Contains(prefix))
        {
            place = prefix;
            return true;
        }

        // 2b. 强前导词开头（如“中午吃什么”、“今天晚上去西工大吃啥”）
        var remaining = prefix;
        var matchedStrongPrefix = false;
        var progress = true;
        while (progress && remaining.Length > 0)
        {
            progress = false;
            foreach (var lead in StrongLeadingPrefixes)
            {
                if (!remaining.StartsWith(lead, StringComparison.OrdinalIgnoreCase)) continue;
                remaining = remaining[lead.Length..].TrimStart();
                matchedStrongPrefix = true;
                progress = true;
                break;
            }
        }

        if (!matchedStrongPrefix) return false;

        place = remaining;
        return true;
    }

    private bool MatchesQuery(Message message, out string place)
    {
        place = string.Empty;
        if (!message.IsPlainText()) return false;

        var scopeKey = GetScopeKey(message);
        HashSet<string> knownPlaces;
        lock (_dataLock)
        {
            knownPlaces = GetAvailablePlacesLocked(scopeKey);
        }

        return TryParseQuery(message.Command.ToString(), knownPlaces, out place);
    }

    [MarisaPluginTrigger(typeof(Chi), nameof(Trigger))]
    private MarisaPluginTaskState Proc(Message message)
    {
        if (!MatchesQuery(message, out var place))
        {
            return MarisaPluginTaskState.NoResponse;
        }

        var sender = message.Sender.Id;
        var scopeKey = GetScopeKey(message);

        message.Reply(ChiSha(sender, scopeKey, place));

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("现有可用的地点")]
    [MarisaPluginCommand(true, "listplace")]
    private MarisaPluginTaskState Place(Message message)
    {
        var scopeKey = GetScopeKey(message);
        List<string> places;

        lock (_dataLock)
        {
            places = GetAvailablePlacesLocked(scopeKey).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var reply = "现有可用的地点：\n" + string.Join("\n", places);
        message.Reply(reply);

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("添加吃啥的可选项", "`地点`")]
    [MarisaPluginCommand("addmeal")]
    private MarisaPluginTaskState Add(Message message)
    {
        var place = message.Command.Trim().ToString();

        if (string.IsNullOrWhiteSpace(place))
        {
            message.Reply("请给出要添加的地点名，例如：addmeal 食堂");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (place.Any(char.IsPunctuation) || place.Contains(':'))
        {
            message.Reply("地点名里不要带标点符号哦～");
            return MarisaPluginTaskState.CompletedTask;
        }

        var scopeKey = GetScopeKey(message);
        var storedPlace = EncodeScopedPlace(scopeKey, place);

        message.Reply("吃什么？");

        DialogManager.TryAddDialog((message.GroupInfo?.Id, message.Sender.Id), next =>
        {
            var meal = next.Command.Trim().ToString();
            if (string.IsNullOrWhiteSpace(meal))
            {
                next.Reply("菜品名不能为空哦，这次先取消啦。");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            lock (_dataLock)
            {
                EnsureDefaultPlaceConfiguredLocked();
                AddScopedMealLocked(scopeKey, place, meal);
                using var realm = BotDbContext.OpenRealm();
                realm.Write(() => realm.AddWithAutoId(new Meal(storedPlace, meal)));
            }
            next.Reply($"{place} 已添加菜品 {meal}");

            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        }, this);

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("删除吃啥的可选项", "`地点`")]
    [MarisaPluginCommand("delmeal")]
    private MarisaPluginTaskState DeleteMeal(Message message)
    {
        var commanders = ConfigurationManager.Configuration.Commander;

        if (!commanders.Contains(message.Sender.Id))
        {
            message.Reply("你没资格啊，你没资格。正因如此，你没资格。");
            return MarisaPluginTaskState.CompletedTask;
        }

        var place = message.Command.Trim().ToString();
        var scopeKey = GetScopeKey(message);
        var storedPlace = EncodeScopedPlace(scopeKey, place);
        List<string> currentMeals;

        lock (_dataLock)
        {
            EnsureDefaultPlaceConfiguredLocked();

            var found = new HashSet<string>();
            if (_scopedData.TryGetValue(scopeKey, out var scopedPlaces) && scopedPlaces.TryGetValue(place, out var scopedMeals))
            {
                found.UnionWith(scopedMeals);
            }
            if (_globalData.TryGetValue(place, out var globalMeals))
            {
                found.UnionWith(globalMeals);
            }

            if (found.Count == 0)
            {
                message.Reply("无");
                return MarisaPluginTaskState.CompletedTask;
            }

            currentMeals = found.ToList();
        }

        message.Reply($"删什么？ \n{string.Join('\n', currentMeals)}");

        DialogManager.TryAddDialog((message.GroupInfo?.Id, message.Sender.Id), next =>
        {
            var meal = next.Command.Trim().ToString();
            var removedScoped = false;
            lock (_dataLock)
            {
                if (_scopedData.TryGetValue(scopeKey, out var scopedPlaces) &&
                    scopedPlaces.TryGetValue(place, out var scopedMeals))
                {
                    removedScoped = scopedMeals.Remove(meal);
                }

                if (!removedScoped && _globalData.TryGetValue(place, out var globalMeals))
                {
                    globalMeals.Remove(meal);
                }

                using var realm = BotDbContext.OpenRealm();
                var targetPlace = removedScoped ? storedPlace : place;
                realm.Write(() => realm.RemoveRange(realm.All<Meal>().Where(x => x.Place == targetPlace && x.Name == meal)));
            }
            next.Reply($"{place} 已删除菜品 {meal}");

            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        }, this);

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("删除吃啥的地点", "`地点`")]
    [MarisaPluginCommand("delplace")]
    private MarisaPluginTaskState DeletePlace(Message message)
    {
        var commanders = ConfigurationManager.Configuration.Commander;

        if (!commanders.Contains(message.Sender.Id))
        {
            message.Reply("你没资格啊，你没资格。正因如此，你没资格。");
            return MarisaPluginTaskState.CompletedTask;
        }

        var place = message.Command.Trim().ToString();
        var scopeKey = GetScopeKey(message);
        var storedPlace = EncodeScopedPlace(scopeKey, place);
        var removedScoped = false;

        lock (_dataLock)
        {
            EnsureDefaultPlaceConfiguredLocked();

            if (_scopedData.TryGetValue(scopeKey, out var scopedPlaces) && scopedPlaces.Remove(place))
            {
                removedScoped = true;
            }
            else if (_globalData.ContainsKey(place))
            {
                _globalData[place] = [];
            }
            else
            {
                message.Reply("无");
                return MarisaPluginTaskState.CompletedTask;
            }

            using var realm = BotDbContext.OpenRealm();
            var targetPlace = removedScoped ? storedPlace : place;
            realm.Write(() => realm.RemoveRange(realm.All<Meal>().Where(x => x.Place == targetPlace)));
        }
        message.Reply("删完了");
        return MarisaPluginTaskState.CompletedTask;
    }

    public static MarisaPluginTrigger.PluginTrigger Trigger => (message, serviceProvider) =>
    {
        if (!message.IsPlainText()) return false;

        var chi = serviceProvider.GetServices<MarisaPluginBase>().OfType<Chi>().FirstOrDefault();
        if (chi is not null)
        {
            return chi.MatchesQuery(message, out _);
        }

        return TryParseQuery(message.Command.ToString(), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DefaultPlaceName }, out _);
    };
}
