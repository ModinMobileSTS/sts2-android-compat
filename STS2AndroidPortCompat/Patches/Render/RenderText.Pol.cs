#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Pol = new()
    {
        ["tab.mobile"] = "Mobilne",
        ["tab.performance"] = "Wydajność",

        ["group.backgrounds"] = "Tła",
        ["group.combat"] = "Efekty w walce",
        ["group.menus"] = "Menu i ekrany",

        ["preset.potato"] = "Ziemniak",
        ["preset.low"] = "Niska",
        ["preset.balanced"] = "Zrównoważona",
        ["preset.default"] = "Domyślna",
        ["preset.custom"] = "Własna",

        ["value.animated"] = "Animowane",
        ["value.frozen"] = "Zatrzymane",
        ["value.flattened"] = "Jeden obraz",
        ["value.full"] = "Pełna",
        ["value.half"] = "Połowa",
        ["value.third"] = "Jedna trzecia",
        ["value.default"] = "Domyślne",
        ["value.reduced"] = "Osłabione",
        ["value.disabled"] = "Wyłączone",

        ["impact.format"] = "Obciążenie — GPU: {0}, CPU: {1}",
        ["impact.low"] = "niskie",
        ["impact.medium"] = "średnie",
        ["impact.high"] = "wysokie",

        ["render_graphics_preset"] = "Jakość grafiki",
        ["render_graphics_preset.desc"] = "Ustawia wszystkie poniższe opcje naraz. Gdy opcje nie pasują do żadnego zestawu, pokazuje „Własna”.",

        ["render_bg_particles"] = "Ukryj cząsteczki w tle",
        ["render_bg_particles.desc"] = "Usuwa unoszący się pył, żar i podobne cząsteczki za walkami i w scenie otwierającej ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Animacja tła",
        ["render_bg_animation.desc"] = "„Zatrzymane” zatrzymuje tło, „Jeden obraz” dodatkowo rysuje je jako pojedynczy obraz. Tła biorące udział w walce ({encounters:KAISER_CRAB_BOSS.title}) pozostają animowane.",
        ["render_scenery_effects"] = "Uprość efekty otoczenia",
        ["render_scenery_effects.desc"] = "Ukrywa spadający piasek ({monsters:THE_INSATIABLE.name}), wodospady ({monsters:WATERFALL_GIANT.name}) i deszcz ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Efekty ataków",
        ["render_attack_effects.desc"] = "„Osłabione”: bledsze wielkie cięcia ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), bez wybuchów monet ({monsters:GREMLIN_MERC.name}) i bryzgów szlamu. „Wyłączone”: żadnych z nich.",
        ["render_fullscreen_effects"] = "Ukryj efekty na cały ekran",
        ["render_fullscreen_effects.desc"] = "Usuwa fioletowy błysk ({powers:DOOM_POWER.title}), rozmycie promieniste i fale krzyku niektórych bossów i elit.",
        ["render_character_effects"] = "Mniej animacji postaci",
        ["render_character_effects.desc"] = "Ukrywa miecze ({characters:REGENT.title}), krążące ostrze ({cards:SOVEREIGN_BLADE.title}) i animację wzmocnienia ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Ukryj sklep za towarami",
        ["render_hide_shop_behind_items.desc"] = "Gdy lista towarów jest otwarta, przestaje rysować pomieszczenie i kupca za nią.",
        ["render_simple_menu_backdrop"] = "Proste tło podmenu",
        ["render_simple_menu_backdrop.desc"] = "Za podmenu menu głównego pokazuje jednolity ciemny kolor zamiast rozmytego animowanego menu.",
        ["render_portrait_animation_rate"] = "Animacja portretu przy wyborze postaci",
        ["render_portrait_animation_rate.desc"] = "Animuje duży portret postaci rzadziej lub wcale.",
        ["render_timeline_effects"] = "Uprość: {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Zatrzymuje ruchome gwiazdy i ukrywa konfetti odblokowań oraz pulsowanie nowych epok.",
        ["render_hide_card_glow"] = "Ukryj poświatę rzadkich kart",
        ["render_hide_card_glow.desc"] = "Usuwa blask i iskry wokół kart rzadkich i niepospolitych.",
        ["render_instant_run_history"] = "Natychmiastowe strony: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Zmienia strony bez animacji przesuwania.",
    };
}
