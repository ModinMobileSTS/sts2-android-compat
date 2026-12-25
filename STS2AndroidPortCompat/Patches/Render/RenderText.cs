#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// Texts of the Performance settings tab, in every language the game ships. Each language lives in its own
// RenderText.<Code>.cs file; a missing text falls back to English. Ids are the settings keys, with ".desc"
// for the explanation under the name, plus "tab.*", "group.*", "preset.*", "value.*" and "impact.*".
// Names of game things are written as {table:KEY} and replaced by the game's own text in the current language,
// so they always match the rest of the game.
public static partial class RenderText
{
    private static readonly Type? LocManager = AccessTools.TypeByName("MegaCrit.Sts2.Core.Localization.LocManager");
    private static readonly Type? LocString = AccessTools.TypeByName("MegaCrit.Sts2.Core.Localization.LocString");
    private static readonly MethodInfo? GetIfExists = LocString == null ? null : AccessTools.Method(LocString, "GetIfExists");
    private static readonly MethodInfo? GetRawText = LocString == null ? null : AccessTools.Method(LocString, "GetRawText");
    private static readonly Regex GameName = new(@"\{(\w+):([A-Za-z0-9_.]+)\}");
    private static readonly Regex Markup = new(@"\[[^\]]*\]");

    // Built on first use: static fields of the other partial files are not initialized in a fixed order
    private static Dictionary<string, Dictionary<string, string>>? _languages;

    private static Dictionary<string, Dictionary<string, string>> Languages => _languages ??= new(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = Eng,
        ["zhs"] = Zhs,
        ["zht"] = Zht,
        ["deu"] = Deu,
        ["esp"] = Esp,
        ["fra"] = Fra,
        ["ind"] = Ind,
        ["ita"] = Ita,
        ["jpn"] = Jpn,
        ["kor"] = Kor,
        ["pol"] = Pol,
        ["ptb"] = Ptb,
        ["rus"] = Rus,
        ["spa"] = Spa,
        ["tha"] = Tha,
        ["tur"] = Tur,
    };

    // The game's language code (eng, zhs, rus...)
    public static string Language
    {
        get
        {
            try
            {
                var instance = LocManager == null ? null : Traverse.Create(LocManager).Property("Instance").GetValue();
                return instance == null ? "eng" : Traverse.Create(instance).Property("Language").GetValue() as string ?? "eng";
            }
            catch
            {
                return "eng";
            }
        }
    }

    public static string Get(string id) => Find(id) ?? id;

    public static string? Description(string id) => Find(id + ".desc");

    private static string? Find(string id)
    {
        if (!(Languages.TryGetValue(Language, out var texts) && texts.TryGetValue(id, out var text))
            && !Eng.TryGetValue(id, out text))
            return null;
        return GameName.Replace(text, match => GameText(match.Groups[1].Value, match.Groups[2].Value) ?? match.Value);
    }

    // The game's own text for table/key, without its colour markup
    private static string? GameText(string table, string key)
    {
        try
        {
            var locString = GetIfExists?.Invoke(null, new object[] { table, key });
            return locString == null ? null : Markup.Replace(GetRawText?.Invoke(locString, null) as string ?? "", "").Trim();
        }
        catch
        {
            return null;
        }
    }

    private static readonly Dictionary<string, string> Eng = new()
    {
        ["tab.mobile"] = "Mobile",
        ["tab.performance"] = "Performance",

        ["group.backgrounds"] = "Backgrounds",
        ["group.combat"] = "Combat effects",
        ["group.menus"] = "Menus and screens",

        ["preset.potato"] = "Potato",
        ["preset.low"] = "Low",
        ["preset.balanced"] = "Balanced",
        ["preset.default"] = "Default",
        ["preset.custom"] = "Custom",

        ["value.animated"] = "Animated",
        ["value.frozen"] = "Frozen",
        ["value.flattened"] = "One picture",
        ["value.full"] = "Full",
        ["value.half"] = "Half",
        ["value.third"] = "Third",
        ["value.default"] = "Default",
        ["value.reduced"] = "Reduced",
        ["value.disabled"] = "Disabled",

        ["impact.format"] = "Impact — GPU: {0}, CPU: {1}",
        ["impact.low"] = "low",
        ["impact.medium"] = "medium",
        ["impact.high"] = "high",

        ["render_graphics_preset"] = "Graphics quality",
        ["render_graphics_preset.desc"] = "Sets every option below at once. Shows Custom when your options match no preset.",

        ["render_bg_particles"] = "Hide background particles",
        ["render_bg_particles.desc"] = "Removes floating dust, embers and similar particles behind fights and in the opening scene ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Background animation",
        ["render_bg_animation.desc"] = "Frozen stops the background; One picture also draws it as a single image. Backgrounds that take part in a fight ({encounters:KAISER_CRAB_BOSS.title}) stay animated.",
        ["render_scenery_effects"] = "Simplify scenery effects",
        ["render_scenery_effects.desc"] = "Hides falling sand ({monsters:THE_INSATIABLE.name}), waterfalls ({monsters:WATERFALL_GIANT.name}) and rain ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Attack effects",
        ["render_attack_effects.desc"] = "Reduced: fainter big slashes ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), no coin bursts ({monsters:GREMLIN_MERC.name}) or slime splashes. Disabled: none of them.",
        ["render_fullscreen_effects"] = "Hide full-screen effects",
        ["render_fullscreen_effects.desc"] = "Removes the purple flash ({powers:DOOM_POWER.title}), the radial blur and the scream waves of some bosses and elites.",
        ["render_character_effects"] = "Fewer character animations",
        ["render_character_effects.desc"] = "Hides the swords ({characters:REGENT.title}), the orbiting blade ({cards:SOVEREIGN_BLADE.title}) and the power-up animation ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Hide shop behind items",
        ["render_hide_shop_behind_items.desc"] = "While the item list is open, stops drawing the room and the merchant behind it.",
        ["render_simple_menu_backdrop"] = "Plain submenu backdrop",
        ["render_simple_menu_backdrop.desc"] = "Shows a plain dark colour behind main menu submenus instead of the blurred animated menu.",
        ["render_portrait_animation_rate"] = "Character select portrait animation",
        ["render_portrait_animation_rate.desc"] = "Animates the large character portrait at a lower rate, or not at all.",
        ["render_timeline_effects"] = "Simplify {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Stops the moving stars and hides the unlock confetti and the pulse of new epochs.",
        ["render_hide_card_glow"] = "Hide rare card glow",
        ["render_hide_card_glow.desc"] = "Removes the glow and sparkles around rare and uncommon cards.",
        ["render_instant_run_history"] = "Instant pages: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Switches pages without the sliding animation.",
    };

    private static readonly Dictionary<string, string> Zhs = new()
    {
        ["tab.mobile"] = "移动端",
        ["tab.performance"] = "性能",

        ["group.backgrounds"] = "背景",
        ["group.combat"] = "战斗特效",
        ["group.menus"] = "菜单与画面",

        ["preset.potato"] = "土豆",
        ["preset.low"] = "低",
        ["preset.balanced"] = "均衡",
        ["preset.default"] = "原版",
        ["preset.custom"] = "自定义",

        ["value.animated"] = "动态",
        ["value.frozen"] = "静止",
        ["value.flattened"] = "单张图",
        ["value.full"] = "完整",
        ["value.half"] = "一半",
        ["value.third"] = "三分之一",
        ["value.default"] = "原版",
        ["value.reduced"] = "减弱",
        ["value.disabled"] = "关闭",

        ["impact.format"] = "影响 — GPU：{0}，CPU：{1}",
        ["impact.low"] = "低",
        ["impact.medium"] = "中",
        ["impact.high"] = "高",

        ["render_graphics_preset"] = "画质",
        ["render_graphics_preset.desc"] = "一次设置下面的所有选项。选项与任何预设都不同时显示为自定义。",

        ["render_bg_particles"] = "隐藏背景粒子",
        ["render_bg_particles.desc"] = "去掉战斗背景和开局场景（{ancients:NEOW.title}）中漂浮的尘埃、火星等粒子。",
        ["render_bg_animation"] = "背景动画",
        ["render_bg_animation.desc"] = "静止会停止背景动画；单张图还会把背景画成一张图。参与战斗的背景（{encounters:KAISER_CRAB_BOSS.title}）仍会动。",
        ["render_scenery_effects"] = "简化场景特效",
        ["render_scenery_effects.desc"] = "隐藏落沙（{monsters:THE_INSATIABLE.name}）、瀑布（{monsters:WATERFALL_GIANT.name}）和雨（{events:SLIPPERY_BRIDGE.title}）。",

        ["render_attack_effects"] = "攻击特效",
        ["render_attack_effects.desc"] = "减弱：大斩击变淡（{cards:PERFECTED_STRIKE.title}、{cards:SOVEREIGN_BLADE.title}），没有金币爆炸（{monsters:GREMLIN_MERC.name}）和史莱姆飞溅。关闭：全部去掉。",
        ["render_fullscreen_effects"] = "隐藏全屏特效",
        ["render_fullscreen_effects.desc"] = "去掉紫色闪光（{powers:DOOM_POWER.title}）、径向模糊和部分首领与精英的尖啸波。",
        ["render_character_effects"] = "减少角色动画",
        ["render_character_effects.desc"] = "隐藏剑（{characters:REGENT.title}）、环绕的刀刃（{cards:SOVEREIGN_BLADE.title}）和充能动画（{characters:DEFECT.title}）。",

        ["render_hide_shop_behind_items"] = "隐藏商品后面的商店",
        ["render_hide_shop_behind_items.desc"] = "商品列表打开时，不再绘制后面的房间和商人。",
        ["render_simple_menu_backdrop"] = "子菜单使用纯色背景",
        ["render_simple_menu_backdrop.desc"] = "主菜单的子菜单后面显示纯深色，而不是模糊的动态菜单。",
        ["render_portrait_animation_rate"] = "角色选择立绘动画",
        ["render_portrait_animation_rate.desc"] = "以较低帧率播放大幅角色立绘动画，或完全静止。",
        ["render_timeline_effects"] = "简化{main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "停止移动的星星，隐藏解锁彩带和新纪元的脉冲。",
        ["render_hide_card_glow"] = "隐藏稀有卡牌光效",
        ["render_hide_card_glow.desc"] = "去掉稀有和罕见卡牌周围的光晕和闪光。",
        ["render_instant_run_history"] = "立即翻页：{main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "翻页时没有滑动动画。",
    };

    private static readonly Dictionary<string, string> Rus = new()
    {
        ["tab.mobile"] = "Мобильные",
        ["tab.performance"] = "Производительность",

        ["group.backgrounds"] = "Фоны",
        ["group.combat"] = "Эффекты в бою",
        ["group.menus"] = "Меню и экраны",

        ["preset.potato"] = "Картошка",
        ["preset.low"] = "Низкое",
        ["preset.balanced"] = "Сбалансированное",
        ["preset.default"] = "Стандартное",
        ["preset.custom"] = "Своё",

        ["value.animated"] = "Анимация",
        ["value.frozen"] = "Стоп-кадр",
        ["value.flattened"] = "Одна картинка",
        ["value.full"] = "Полная",
        ["value.half"] = "Половина",
        ["value.third"] = "Треть",
        ["value.default"] = "Обычные",
        ["value.reduced"] = "Ослабленные",
        ["value.disabled"] = "Выключены",

        ["impact.format"] = "Влияние — GPU: {0}, CPU: {1}",
        ["impact.low"] = "низкое",
        ["impact.medium"] = "среднее",
        ["impact.high"] = "высокое",

        ["render_graphics_preset"] = "Качество графики",
        ["render_graphics_preset.desc"] = "Задаёт все настройки ниже сразу. Если они не совпадают ни с одним пресетом, показывается «Своё».",

        ["render_bg_particles"] = "Скрыть частицы на фоне",
        ["render_bg_particles.desc"] = "Убирает летающую пыль, искры и похожие частицы за боем и в начальной сцене ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Анимация фона",
        ["render_bg_animation.desc"] = "«Стоп-кадр» останавливает фон, «Одна картинка» ещё и рисует его одним изображением. Фоны, которые участвуют в бою ({encounters:KAISER_CRAB_BOSS.title}), остаются анимированными.",
        ["render_scenery_effects"] = "Упростить эффекты окружения",
        ["render_scenery_effects.desc"] = "Скрывает падающий песок ({monsters:THE_INSATIABLE.name}), водопады ({monsters:WATERFALL_GIANT.name}) и дождь ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Эффекты атак",
        ["render_attack_effects.desc"] = "«Ослабленные»: бледнее большие разрезы ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), без взрывов монет ({monsters:GREMLIN_MERC.name}) и брызг слизи. «Выключены»: без всего этого.",
        ["render_fullscreen_effects"] = "Скрыть эффекты на весь экран",
        ["render_fullscreen_effects.desc"] = "Убирает фиолетовую вспышку ({powers:DOOM_POWER.title}), радиальное размытие и волны крика некоторых боссов и элиты.",
        ["render_character_effects"] = "Меньше анимаций персонажей",
        ["render_character_effects.desc"] = "Скрывает мечи ({characters:REGENT.title}), кружащий клинок ({cards:SOVEREIGN_BLADE.title}) и анимацию усиления ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Скрыть магазин за товарами",
        ["render_hide_shop_behind_items.desc"] = "Пока открыт список товаров, не рисует комнату и торговца за ним.",
        ["render_simple_menu_backdrop"] = "Простой фон подменю",
        ["render_simple_menu_backdrop.desc"] = "За подменю главного меню показывает тёмный цвет вместо размытого анимированного меню.",
        ["render_portrait_animation_rate"] = "Анимация портрета при выборе героя",
        ["render_portrait_animation_rate.desc"] = "Проигрывает анимацию большого портрета реже или останавливает её.",
        ["render_timeline_effects"] = "Упростить «{main_menu_ui:TIMELINE}»",
        ["render_timeline_effects.desc"] = "Останавливает звёзды, убирает конфетти при открытиях и пульсацию новых эпох.",
        ["render_hide_card_glow"] = "Скрыть сияние редких карт",
        ["render_hide_card_glow.desc"] = "Убирает свечение и искры вокруг редких и необычных карт.",
        ["render_instant_run_history"] = "Мгновенные страницы: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Листает страницы без анимации сдвига.",
    };
}
