#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Jpn = new()
    {
        ["tab.mobile"] = "モバイル",
        ["tab.performance"] = "パフォーマンス",

        ["group.backgrounds"] = "背景",
        ["group.combat"] = "戦闘エフェクト",
        ["group.menus"] = "メニューと画面",

        ["preset.potato"] = "ポテト",
        ["preset.low"] = "低",
        ["preset.balanced"] = "バランス",
        ["preset.default"] = "標準",
        ["preset.custom"] = "カスタム",

        ["value.animated"] = "アニメ",
        ["value.frozen"] = "静止",
        ["value.flattened"] = "1枚絵",
        ["value.full"] = "フル",
        ["value.half"] = "半分",
        ["value.third"] = "3分の1",
        ["value.default"] = "標準",
        ["value.reduced"] = "軽減",
        ["value.disabled"] = "オフ",

        ["impact.format"] = "負荷 — GPU: {0}、CPU: {1}",
        ["impact.low"] = "低",
        ["impact.medium"] = "中",
        ["impact.high"] = "高",

        ["render_graphics_preset"] = "グラフィック品質",
        ["render_graphics_preset.desc"] = "下のすべての項目をまとめて設定する。どのプリセットとも一致しないときはカスタムと表示される。",

        ["render_bg_particles"] = "背景のパーティクルを隠す",
        ["render_bg_particles.desc"] = "戦闘の背景やオープニング（{ancients:NEOW.title}）に漂う塵や火の粉などを消す。",
        ["render_bg_animation"] = "背景アニメーション",
        ["render_bg_animation.desc"] = "静止は背景の動きを止め、1枚絵はさらに1枚の画像として描画する。戦闘に関わる背景（{encounters:KAISER_CRAB_BOSS.title}）は動き続ける。",
        ["render_scenery_effects"] = "背景演出を簡略化",
        ["render_scenery_effects.desc"] = "落ちる砂（{monsters:THE_INSATIABLE.name}）、滝（{monsters:WATERFALL_GIANT.name}）、雨（{events:SLIPPERY_BRIDGE.title}）を隠す。",

        ["render_attack_effects"] = "攻撃エフェクト",
        ["render_attack_effects.desc"] = "軽減: 大きな斬撃（{cards:PERFECTED_STRIKE.title}、{cards:SOVEREIGN_BLADE.title}）が薄くなり、コインの炸裂（{monsters:GREMLIN_MERC.name}）やスライムの飛沫が出なくなる。オフ: すべて消える。",
        ["render_fullscreen_effects"] = "全画面エフェクトを隠す",
        ["render_fullscreen_effects.desc"] = "紫の閃光（{powers:DOOM_POWER.title}）、放射状のブラー、一部のボスやエリートの叫びの波を消す。",
        ["render_character_effects"] = "キャラのアニメを減らす",
        ["render_character_effects.desc"] = "剣（{characters:REGENT.title}）、周回する刃（{cards:SOVEREIGN_BLADE.title}）、強化アニメ（{characters:DEFECT.title}）を隠す。",

        ["render_hide_shop_behind_items"] = "商品の後ろの店を隠す",
        ["render_hide_shop_behind_items.desc"] = "商品リストを開いている間、後ろの部屋と商人を描画しない。",
        ["render_simple_menu_backdrop"] = "サブメニューの背景を単色に",
        ["render_simple_menu_backdrop.desc"] = "メインメニューのサブメニューの後ろに、ぼかしたアニメ付きメニューではなく単色の暗い背景を表示する。",
        ["render_portrait_animation_rate"] = "キャラ選択の立ち絵アニメ",
        ["render_portrait_animation_rate.desc"] = "大きな立ち絵のアニメを低いレートで動かすか、止める。",
        ["render_timeline_effects"] = "{main_menu_ui:TIMELINE}を簡略化",
        ["render_timeline_effects.desc"] = "動く星を止め、解放の紙吹雪と新しい断章の脈動を隠す。",
        ["render_hide_card_glow"] = "レアカードの輝きを隠す",
        ["render_hide_card_glow.desc"] = "レアとアンコモンのカードの周りの光とキラキラを消す。",
        ["render_instant_run_history"] = "ページ即時切り替え: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "スライドのアニメーションなしでページを切り替える。",
    };
}
