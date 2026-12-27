namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 点击检查用的词。各语言的词放在一起匹配，不看用户选的游戏语言，免得忘了切换语言时漏拦。
/// 画面文字和这里的词都先按 <see cref="ClickSafety"/> 的规则整理再比较
/// </summary>
internal static class ClickSafetyWords
{
    /// <summary>
    /// 三档都拦、关不掉的词：充值付款、抽卡、账号、不可逆的销毁。只写在这里，
    /// 前两档的词表由它加上下面两张表拼成，所以档位放得再宽也不会漏掉它们。写法与 <see cref="BlockedCjk"/> 相同
    /// </summary>
    internal static readonly string[] HardFloorCjk =
    [
        // zh-Hans。充值付款，商城的“凝取结晶”“凝取原石”，纪行
        "充值", "支付", "付款", "创世结晶", "凝取", "珍珠纪行", "珍珠之歌", "天空纪行",
        // 抽卡，千星奇域的抽取
        "祈愿", "颂愿", "纠缠之缘", "相遇之缘",
        // 账号
        "注销", "退出登录", "切换账号", "解除绑定", "账号", "账户",
        // 销毁
        "删除", "丢弃", "摧毁", "分解",

        // zh-Hant。与简中写法相同的“支付”“付款”“凝取”“分解”不重复
        "儲值", "創世結晶", "珍珠紀行", "天空紀行",
        "祈願", "頌願", "糾纏之緣", "相遇之緣",
        // 帳號類：註銷、登出（退出登录）、切換帳號、解除綁定、帳號、帳戶
        "註銷", "登出", "切換帳號", "解除綁定", "帳號", "帳戶",
        "刪除", "丟棄", "摧毀",

        // ja。与繁中写法相同的“創世結晶”“祈願”“分解”不重复，付费纪行也写作“天空紀行”。商城的充值页签写作“結晶凝結”
        "チャージ", "支払", "凝結",
        "星願", "紡がれた運命", "出会いの縁",
        // 退出登录、切换账号、解除绑定、账号
        "ログアウト", "アカウント変更", "連携解除", "アカウント",
        // 删除、丢弃（捨てる）、摧毁（処理する）
        "削除", "捨て", "処理",

        // V6 模型实测会把“刪”认成“制”。“摧毁”会认成繁体的“摧毀”，上面已有
        "制除"
    ];

    /// <summary>三档都拦的词，英文、法文、意大利文。写法与 <see cref="BlockedLatin"/> 相同</summary>
    internal static readonly string[] HardFloorLatin =
    [
        // en。充值付款、付费纪行
        "top up", "payment", "pay", "genesis crystal", "genesis crystals", "gnostic",
        // 祈愿、颂愿、纠缠之缘、相遇之缘
        "wish", "wishes", "wishing", "ode", "odes", "intertwined fate", "intertwined fates", "acquaint fate", "acquaint fates",
        // 退出登录、切换账号、解除绑定、账号（注销）
        "log out", "logout", "switch account", "unlink", "account", "accounts",
        // 删除、丢弃、摧毁、分解
        "delete", "deleted", "discard", "discarded", "destroy", "destroyed", "salvage",

        // fr。颂愿与英文写法相同
        "recharge", "recharger", "paiement", "payer", "cristal primaire", "cristaux primaires", "gnostique", "chant des perles",
        "voeu", "voeux", "pierre de la fatalite", "pierres de la fatalite", "pierre de la destinee", "pierres de la destinee",
        "deconnexion", "deconnecter", "changer de compte", "dissocier", "compte",
        "supprimer", "supprime", "jeter", "detruire", "detruit", "detruits", "demantelement", "demanteler",

        // it。与英文写法相同的“account”不重复
        "ricarica", "pagamento", "paga", "cristallo della genesi", "cristalli della genesi", "gnostico",
        "desiderio", "desideri", "odi", "destino intrecciato", "destini intrecciati", "incontro predestinato", "incontri predestinati",
        "esci", "disconnetti", "cambia account", "scollega",
        "elimina", "eliminare", "rimuovi", "rimuovere", "distruggi", "distruggere", "distrutti", "recupera", "recupero"
    ];

    /// <summary>前两档另外拦的词，简中、繁中、日文：去掉空格和标点后，文字里包含就算命中</summary>
    internal static readonly string[] BlockedCjk =
    [
        // zh-Hans
        "商城", "购买", "兑换", "赠礼", "原石", "星辉", "星尘",
        "强化", "突破", "精炼", "合成", "锻造", "升级", "培养", "命之座", "激活", "树脂",
        // 消耗稀有道具的圣遗物重塑。繁中写法相同
        "重塑",
        // 消耗圣遗物的“还圣奥迹”和消耗道具的“圣遗物定义”，按钮只写“制造”“进行定义”，靠标题认
        "还圣奥迹", "圣遗物定义",
        // 合成台的转化素材、消耗圣遗物的“圣遗物萃取”。写法已在国服和国际服各语言界面上核对
        "转化", "萃取",

        // zh-Hant。与简中写法相同的“商城”“原石”“突破”“合成”“命之座”上面已有，不重复
        "購買", "兌換", "贈禮", "星輝", "星塵",
        // “激活”在繁中客户端写作“啟用”或“啟動”
        "強化", "精煉", "鍛造", "升級", "培養", "啟用", "啟動",
        "樹脂",
        // 还圣奥迹、圣遗物定义、转化。“萃取”与简中相同
        "還聖奧跡", "聖遺物定義", "轉化",

        // ja。与简中、繁中写法相同的“原石”“強化”“突破”“合成”“鍛造”“樹脂”上面已有，不重复
        // 商城、购买、兑换、赠礼、星辉、星尘
        "ショップ", "購入", "交換", "ギフト", "スターライト", "スターダスト",
        // 精炼、升级、培养、命之座、激活。角色升级按钮写作英文“Level UP”，见 BlockedLatin
        // “精鍊”“アクティプ化”是 V6 模型实测的误认
        "精錬", "精鍊", "アップグレード", "レベルアップ", "育成", "命ノ星座", "アクティブ化", "アクティプ化", "起動", "アンロック",
        // 天赋升级的标题“天賦LvUP”和按钮“長押しでLvUP”
        "賦LvUP", "でLvUP",
        // 重塑、还圣奥迹、圣遗物定义
        "再構築", "聖遺物廻聖", "聖遺物の定義",
        // 天赋升级确认框里的“必要素材”，已在国际服核对
        "必要素材",
        // 转化、萃取
        "変転", "変換", "抽出"
    ];

    /// <summary>
    /// 前两档另外拦的词，英文、法文、意大利文：按整词匹配，可以是连续几个词。
    /// 写成小写、不带重音（œ 写成 oe），撇号和连字符写成空格，例如 "l achat"。词形变化要各写一条
    /// </summary>
    internal static readonly string[] BlockedLatin =
    [
        // en。日文客户端的升级按钮也写作“Level UP”，同在这里
        // 商城、购买、兑换、赠礼
        "shop", "purchase", "purchased", "buy", "redeem", "redeemed", "exchange", "exchanged", "gift", "gifts", "gifting",
        // 原石、星辉、星尘、树脂
        "primogem", "primogems", "starglitter", "stardust", "resin",
        // 强化、突破、精炼、合成、锻造、升级、培养、命之座、激活
        "enhance", "enhanced", "enhancement", "ascend", "ascension", "refine", "refinement",
        "craft", "crafting", "forge", "forged", "forging", "level up", "upgrade",
        "constellation", "constellations", "activate", "activated",
        // 重塑、还圣奥迹、圣遗物定义
        "reshape", "reshaping", "mystic offering", "artifact definition",
        // 转化、萃取
        "convert", "conversion", "extract", "extraction",

        // fr。与英文写法相同的“constellation(s)”“forge”上面已有，不重复
        // 商城、购买、兑换、赠礼
        "boutique", "acheter", "achat", "achete", "achetee", "achetes", "achetees", "achetez",
        "echanger", "echange", "cadeau", "cadeaux",
        // 原石、星辉、星尘、树脂
        "primo gemme", "primo gemmes", "asterie", "asteries", "astrion", "astrions", "resine", "resines",
        // 强化、突破、精炼、合成、锻造、升级、培养、激活
        "renforcer", "renforcement", "renforce", "renforcez", "elever", "elevation", "raffiner", "raffinement",
        "synthese", "synthetiser", "forger",
        "niveau superieur", "niveau sup", "ameliorer", "ameliorez", "amelioration", "activer",
        // 重塑、还圣奥迹、圣遗物定义
        "remodelage", "offrande mystique", "definition d artefact",
        // 转化、萃取。名词形式与英文相同
        "convertir", "extraire",

        // it
        // 商城、购买、兑换、赠礼
        "negozio", "acquista", "acquisto", "acquistare", "acquistato", "compra",
        "riscatta", "riscattato", "riscattare", "scambia", "scambio", "scambiare", "regalo", "regali", "regala",
        // 原石、星辉、星尘、树脂
        "primogemma", "primogemme", "luce stellare", "polvere stellare", "resina", "resine",
        // 强化、突破、精炼（migliora）、合成、锻造、升级、培养、命之座、激活
        "potenzia", "potenziamento", "potenziato", "fai ascendere", "ascensione", "migliora", "miglioramento",
        "crea", "creazione", "forgia", "forgiatura", "nuovo livello",
        "costellazione", "costellazioni", "attiva", "attivazione", "attivato",
        // 长按按钮“Tieni premuto per …”
        "per potenziare", "per far ascendere", "per attivare",
        // 重塑、还圣奥迹、圣遗物定义
        "rimodella", "rimodellazione", "offerte mistiche", "definizione dei",
        // 转化、萃取
        "converti", "conversione", "estrai", "estrazione"
    ];

    /// <summary>
    /// 上面的词里属于日常消耗的，“部分访问”放开：树脂、合成、锻造、突破、升级（天赋）。
    /// “强化”不在内：圣遗物和武器的强化会吃掉别的圣遗物和武器，而角色升级的按钮写的也是“强化”。
    /// “精炼”也不在内，意大利语写作 migliora、miglioramento
    /// </summary>
    internal static readonly string[] DailyCjk =
    [
        // zh-Hans，繁中写法相同的不重复
        "突破", "合成", "锻造", "升级", "培养", "树脂",
        // zh-Hant
        "鍛造", "升級", "培養", "樹脂",
        // ja。“必要素材”是天赋升级确认框里的字
        "アップグレード", "レベルアップ", "育成", "賦LvUP", "でLvUP", "必要素材"
    ];

    /// <summary>英文、法文、意大利文的日常消耗，写法与 <see cref="BlockedLatin"/> 相同</summary>
    internal static readonly string[] DailyLatin =
    [
        // en
        "resin", "ascend", "ascension", "craft", "crafting", "forge", "forged", "forging", "level up", "upgrade",
        // fr
        "resine", "resines", "elever", "elevation", "synthese", "synthetiser", "forger",
        "niveau superieur", "niveau sup", "ameliorer", "ameliorez", "amelioration",
        // it
        "resina", "resine", "fai ascendere", "ascensione", "per far ascendere",
        "crea", "creazione", "forgia", "forgiatura", "nuovo livello"
    ];

    /// <summary>每天会自己恢复的树脂：原粹树脂和用它合成的浓缩树脂。各语言的写法见 GameTask/I18n</summary>
    internal static readonly string[] DailyResin =
    [
        "原粹树脂", "浓缩树脂", "原粹樹脂", "濃縮樹脂", "天然樹脂",
        "original resin", "condensed resin", "resine originelle", "resine condensee", "resina primordiale", "resina condensata"
    ];

    /// <summary>用一个少一个的树脂：脆弱树脂和须臾树脂。“部分访问”也要拦</summary>
    internal static readonly string[] ScarceResin =
    [
        "脆弱树脂", "须臾树脂", "脆弱樹脂", "須臾樹脂", "刹那樹脂",
        "fragile resin", "transient resin", "resine fragile", "resine ephemere", "resina fragile", "resina effimera"
    ];

    /// <summary>
    /// 很难再得到的养成材料：智识之冕、武器原胚、异梦溶媒、祝圣之霜、启圣之尘。前两档都拦。
    /// 各语言的名称已和游戏数据（genshin-db）核对。原胚按武器种类和地区分很多种，只写它们共有的部分
    /// </summary>
    internal static readonly string[] ScarceMaterials =
    [
        // zh-Hans、zh-Hant，“原胚”写法相同
        "智识之冕", "原胚", "异梦溶媒", "祝圣之霜", "启圣之尘",
        "智識之冕", "異夢溶媒", "祝聖之霜", "啟聖之塵",
        // ja
        "知恵の冠", "の原型", "異夢の溶媒", "祈聖のエリクシル", "聖啓の塵",
        // en
        "crown of insight", "billet", "billets", "dream solvent", "sanctifying elixir", "dust of enlightenment",
        // fr
        "couronne de la sagesse", "base d epee", "base d arc", "base de catalyseur", "base de lance",
        "solvant de reve", "elixir sanctifiant", "poussiere d illumination",
        // it
        "corona della saggezza", "billetta", "solvente dei sogni", "elisir santificatore", "polvere dell illuminazione"
    ];

    /// <summary>
    /// 提交任务道具的界面才有的按钮，简中、繁中写法相同。整段文字正好是它才算，“提交订单”这样的不算。
    /// 不写“放入”，强化界面的“快捷放入”也有；其他语言的写法没查实，不写，那里照常拦
    /// </summary>
    internal static readonly string[] Deliver = ["交付", "提交"];

    /// <summary>问要不要消耗的句子里会有的词，简中、繁中。有它们的不是道具说明</summary>
    internal static readonly string[] Prompt =
    [
        "是否", "确认", "确定", "消耗", "花费", "扣除", "失去", "无法", "将",
        "確認", "確定", "花費", "無法", "將"
    ];

    /// <summary>道具类型的结尾，例如“角色与武器培养素材”“武器突破素材”。简中、繁中写法相同</summary>
    internal const string MaterialType = "素材";

    /// <summary>简中、繁中、日文里按下去就会生效的按钮，它们自己不说明后果，要看整个界面。整段文字相同才算</summary>
    internal static readonly string[] ConfirmCjk =
    [
        // zh-Hans
        "确认", "确定", "同意", "继续", "是",
        // zh-Hant。“同意”“是”与简中相同
        "確認", "確定", "繼續",
        // ja。“確認”“同意”与上面相同；“OK”见 ConfirmLatin
        "決定", "続ける", "はい"
    ];

    /// <summary>只有一个字的按钮。图标也常被认成一个字，所以别的单个字都不当按钮的名称</summary>
    internal static readonly string[] OneCharButtons = ["是", "否"];

    /// <summary>英文、法文、意大利文里按下去就会生效的按钮。写法与 <see cref="BlockedLatin"/> 相同，整段文字相同才算</summary>
    internal static readonly string[] ConfirmLatin =
    [
        // 各语言通用
        "ok",
        // en
        "confirm", "confirm selection", "accept", "agree", "continue", "yes",
        // fr
        "confirmer", "confirmer la selection", "accepter", "continuer", "oui",
        // it
        "conferma", "conferma la selezione", "conferma selezione", "accetta", "continua", "si"
    ];
}
