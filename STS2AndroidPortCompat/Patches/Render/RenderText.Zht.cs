#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Zht = new()
    {
        ["tab.mobile"] = "行動版",
        ["tab.performance"] = "效能",

        ["group.backgrounds"] = "背景",
        ["group.combat"] = "戰鬥特效",
        ["group.menus"] = "選單與畫面",

        ["preset.potato"] = "馬鈴薯",
        ["preset.low"] = "低",
        ["preset.balanced"] = "平衡",
        ["preset.default"] = "預設",
        ["preset.custom"] = "自訂",

        ["value.animated"] = "動態",
        ["value.frozen"] = "靜止",
        ["value.flattened"] = "單張圖片",
        ["value.full"] = "完整",
        ["value.half"] = "一半",
        ["value.third"] = "三分之一",
        ["value.default"] = "預設",
        ["value.reduced"] = "減弱",
        ["value.disabled"] = "關閉",

        ["impact.format"] = "影響 — GPU：{0}，CPU：{1}",
        ["impact.low"] = "低",
        ["impact.medium"] = "中",
        ["impact.high"] = "高",

        ["render_graphics_preset"] = "圖像品質",
        ["render_graphics_preset.desc"] = "一次設定下方所有選項。選項與任何預設都不同時會顯示為自訂。",

        ["render_bg_particles"] = "隱藏背景粒子",
        ["render_bg_particles.desc"] = "移除戰鬥背景與開場場景（{ancients:NEOW.title}）中漂浮的塵埃、火星等粒子。",
        ["render_bg_animation"] = "背景動畫",
        ["render_bg_animation.desc"] = "靜止會停止背景動畫；單張圖片還會把背景繪製成一張圖。參與戰鬥的背景（{encounters:KAISER_CRAB_BOSS.title}）仍會動。",
        ["render_scenery_effects"] = "簡化場景特效",
        ["render_scenery_effects.desc"] = "隱藏落沙（{monsters:THE_INSATIABLE.name}）、瀑布（{monsters:WATERFALL_GIANT.name}）與下雨（{events:SLIPPERY_BRIDGE.title}）。",

        ["render_attack_effects"] = "攻擊特效",
        ["render_attack_effects.desc"] = "減弱：大型斬擊變淡（{cards:PERFECTED_STRIKE.title}、{cards:SOVEREIGN_BLADE.title}），沒有金幣爆散（{monsters:GREMLIN_MERC.name}）與史萊姆飛濺。關閉：全部移除。",
        ["render_fullscreen_effects"] = "隱藏全螢幕特效",
        ["render_fullscreen_effects.desc"] = "移除紫色閃光（{powers:DOOM_POWER.title}）、放射狀模糊，以及部分首領與菁英的尖嘯波。",
        ["render_character_effects"] = "減少角色動畫",
        ["render_character_effects.desc"] = "隱藏劍（{characters:REGENT.title}）、環繞的刀刃（{cards:SOVEREIGN_BLADE.title}）與充能動畫（{characters:DEFECT.title}）。",

        ["render_hide_shop_behind_items"] = "隱藏商品後方的商店",
        ["render_hide_shop_behind_items.desc"] = "商品清單開啟時，不再繪製後方的房間與商人。",
        ["render_simple_menu_backdrop"] = "子選單使用純色背景",
        ["render_simple_menu_backdrop.desc"] = "主選單的子選單後方顯示純深色，而非模糊的動態選單。",
        ["render_portrait_animation_rate"] = "角色選擇立繪動畫",
        ["render_portrait_animation_rate.desc"] = "以較低影格率播放大幅角色立繪動畫，或完全靜止。",
        ["render_timeline_effects"] = "簡化{main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "停止移動的星星，隱藏解鎖彩帶與新紀元的脈動。",
        ["render_hide_card_glow"] = "隱藏稀有卡牌光效",
        ["render_hide_card_glow.desc"] = "移除稀有與罕見卡牌周圍的光暈與閃光。",
        ["render_instant_run_history"] = "即時換頁：{main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "換頁時不顯示滑動動畫。",
    };
}
