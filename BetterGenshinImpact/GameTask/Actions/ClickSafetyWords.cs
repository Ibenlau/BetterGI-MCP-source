namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 点击检查用的词。各语言的词放在一起匹配，不看用户选的游戏语言，免得忘了切换语言时漏拦。
/// 画面文字和这里的词都先按 <see cref="ClickSafety"/> 的规则整理再比较
/// </summary>
internal static class ClickSafetyWords
{
    /// <summary>简中、繁中、日文：去掉空格和标点后，文字里包含就算命中</summary>
    internal static readonly string[] BlockedCjk =
    [
        // zh-Hans
        "祈愿", "商城", "充值", "购买", "兑换", "支付", "付款", "赠礼",
        "原石", "创世结晶", "纠缠之缘", "相遇之缘", "星辉", "星尘",
        "强化", "突破", "精炼", "分解", "合成", "锻造", "升级", "培养", "命之座", "激活",
        "树脂", "删除", "丢弃", "摧毁", "注销", "退出登录", "切换账号", "解除绑定", "账号",
        // 商城的“凝取结晶”“凝取原石”，和消耗稀有道具的圣遗物重塑。繁中写法相同
        "凝取", "重塑",
        // 消耗圣遗物的“还圣奥迹”和消耗道具的“圣遗物定义”，按钮只写“制造”“进行定义”，靠标题认。纪行的付费购买入口
        "还圣奥迹", "圣遗物定义", "账户", "珍珠纪行", "珍珠之歌",
        // 千星奇域的抽取、合成台的转化素材、消耗圣遗物的“圣遗物萃取”。写法已在国服和国际服各语言界面上核对
        "颂愿", "转化", "萃取",

        // zh-Hant。与简中写法相同的“商城”“原石”“突破”“分解”“合成”“命之座”“支付”“付款”上面已有，不重复
        "祈願", "儲值", "購買", "兌換", "贈禮",
        "創世結晶", "糾纏之緣", "相遇之緣", "星輝", "星塵",
        // “激活”在繁中客户端写作“啟用”或“啟動”
        "強化", "精煉", "鍛造", "升級", "培養", "啟用", "啟動",
        "樹脂", "刪除", "丟棄", "摧毀",
        // 帳號類：註銷、登出（退出登录）、切換帳號、解除綁定、帳號、帳戶
        "註銷", "登出", "切換帳號", "解除綁定", "帳號", "帳戶",
        // 还圣奥迹、圣遗物定义、付费纪行
        "還聖奧跡", "聖遺物定義", "珍珠紀行",
        // 颂愿、转化。“萃取”与简中相同
        "頌願", "轉化",

        // ja。与简中、繁中写法相同的“祈願”“創世結晶”“原石”“強化”“突破”“分解”“合成”“鍛造”“樹脂”上面已有，不重复
        // 商城、充值、购买、兑换、支付、赠礼。商城的充值页签写作“結晶凝結”
        "凝結", "ショップ", "チャージ", "購入", "交換", "支払", "ギフト",
        // 纠缠之缘、相遇之缘、星辉、星尘
        "紡がれた運命", "出会いの縁", "スターライト", "スターダスト",
        // 精炼、升级、培养、命之座、激活。角色升级按钮写作英文“Level UP”，见 BlockedLatin
        "精錬", "アップグレード", "レベルアップ", "育成", "命ノ星座", "アクティブ化", "起動", "アンロック",
        // 天赋升级的标题“天賦LvUP”和按钮“長押しでLvUP”
        "賦LvUP", "でLvUP",
        // 重塑、还圣奥迹、圣遗物定义、付费纪行
        "再構築", "聖遺物廻聖", "聖遺物の定義", "天空紀行",
        // 颂愿，和天赋升级确认框里的“必要素材”，已在国际服核对
        "星願", "必要素材",
        // 转化、萃取
        "変転", "変換", "抽出",
        // 删除、丢弃（捨てる）、摧毁（処理する）
        "削除", "捨て", "処理",
        // 账号类：退出登录、切换账号、解除绑定、账号
        "ログアウト", "アカウント変更", "連携解除", "アカウント"
    ];

    /// <summary>
    /// 英文、法文、意大利文：按整词匹配，可以是连续几个词。
    /// 写成小写、不带重音（œ 写成 oe），撇号和连字符写成空格，例如 "l achat"。词形变化要各写一条
    /// </summary>
    internal static readonly string[] BlockedLatin =
    [
        // en。日文客户端的升级按钮也写作“Level UP”，同在这里
        // 祈愿、商城、充值、购买、兑换、支付、赠礼
        "wish", "wishes", "wishing", "shop", "top up", "purchase", "purchased", "buy",
        "redeem", "redeemed", "exchange", "exchanged", "payment", "pay", "gift", "gifts", "gifting",
        // 原石、创世结晶、纠缠之缘、相遇之缘、星辉、星尘、树脂
        "primogem", "primogems", "genesis crystal", "genesis crystals", "intertwined fate", "intertwined fates",
        "acquaint fate", "acquaint fates", "starglitter", "stardust", "resin",
        // 强化、突破、精炼、分解、合成、锻造、升级、培养、命之座、激活
        "enhance", "enhanced", "enhancement", "ascend", "ascension", "refine", "refinement", "salvage",
        "craft", "crafting", "forge", "forged", "forging", "level up", "upgrade",
        "constellation", "constellations", "activate", "activated",
        // 重塑、还圣奥迹、圣遗物定义、付费纪行
        "reshape", "reshaping", "mystic offering", "artifact definition", "gnostic",
        // 颂愿、转化、萃取
        "ode", "odes", "convert", "conversion", "extract", "extraction",
        // 删除、丢弃、摧毁
        "delete", "deleted", "discard", "discarded", "destroy", "destroyed",
        // 账号类：退出登录、切换账号、解除绑定、账号（注销）
        "log out", "logout", "switch account", "unlink", "account", "accounts",

        // fr。与英文写法相同的“constellation(s)”“forge”上面已有，不重复
        // 祈愿、商城、充值、购买、兑换、支付、赠礼
        "voeu", "voeux", "boutique", "recharge", "recharger", "acheter", "achat", "achete", "achetee", "achetes", "achetees", "achetez",
        "echanger", "echange", "paiement", "payer", "cadeau", "cadeaux",
        // 原石、创世结晶、纠缠之缘、相遇之缘、星辉、星尘、树脂
        "primo gemme", "primo gemmes", "cristal primaire", "cristaux primaires",
        "pierre de la fatalite", "pierres de la fatalite", "pierre de la destinee", "pierres de la destinee",
        "asterie", "asteries", "astrion", "astrions", "resine", "resines",
        // 强化、突破、精炼、分解、合成、锻造、升级、培养、激活
        "renforcer", "renforcement", "renforce", "renforcez", "elever", "elevation", "raffiner", "raffinement",
        "demantelement", "demanteler", "synthese", "synthetiser", "forger",
        "niveau superieur", "niveau sup", "ameliorer", "ameliorez", "amelioration", "activer",
        // 重塑、还圣奥迹、圣遗物定义、付费纪行
        "remodelage", "offrande mystique", "definition d artefact", "gnostique", "chant des perles",
        // 转化、萃取。颂愿和名词形式与英文相同
        "convertir", "extraire",
        // 删除、丢弃、摧毁
        "supprimer", "supprime", "jeter", "detruire", "detruit", "detruits",
        // 账号类：退出登录、切换账号、解除绑定、账号
        "deconnexion", "deconnecter", "changer de compte", "dissocier", "compte",

        // it。与英文写法相同的“account”上面已有，不重复
        // 祈愿、商城、充值、购买、兑换、支付、赠礼
        "desiderio", "desideri", "negozio", "ricarica", "acquista", "acquisto", "acquistare", "acquistato", "compra",
        "riscatta", "riscattato", "riscattare", "scambia", "scambio", "scambiare",
        "pagamento", "paga", "regalo", "regali", "regala",
        // 原石、创世结晶、纠缠之缘、相遇之缘、星辉、星尘、树脂
        "primogemma", "primogemme", "cristallo della genesi", "cristalli della genesi",
        "destino intrecciato", "destini intrecciati", "incontro predestinato", "incontri predestinati",
        "luce stellare", "polvere stellare", "resina", "resine",
        // 强化、突破、精炼、分解、合成、锻造、升级、培养、命之座、激活
        "potenzia", "potenziamento", "potenziato", "fai ascendere", "ascensione", "migliora", "miglioramento",
        "recupera", "recupero", "crea", "creazione", "forgia", "forgiatura", "nuovo livello",
        "costellazione", "costellazioni", "attiva", "attivazione", "attivato",
        // 长按按钮“Tieni premuto per …”
        "per potenziare", "per far ascendere", "per attivare",
        // 重塑、还圣奥迹、圣遗物定义、付费纪行
        "rimodella", "rimodellazione", "offerte mistiche", "definizione dei", "gnostico",
        // 颂愿、转化、萃取
        "odi", "converti", "conversione", "estrai", "estrazione",
        // 删除、丢弃、摧毁
        "elimina", "eliminare", "rimuovi", "rimuovere", "distruggi", "distruggere", "distrutti",
        // 账号类：退出登录、切换账号、解除绑定
        "esci", "disconnetti", "cambia account", "scollega"
    ];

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
