#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Deu = new()
    {
        ["tab.mobile"] = "Mobil",
        ["tab.performance"] = "Leistung",

        ["group.backgrounds"] = "Hintergründe",
        ["group.combat"] = "Kampfeffekte",
        ["group.menus"] = "Menüs und Bildschirme",

        ["preset.potato"] = "Kartoffel",
        ["preset.low"] = "Niedrig",
        ["preset.balanced"] = "Ausgewogen",
        ["preset.default"] = "Standard",
        ["preset.custom"] = "Eigene",

        ["value.animated"] = "Animiert",
        ["value.frozen"] = "Eingefroren",
        ["value.flattened"] = "Ein Bild",
        ["value.full"] = "Voll",
        ["value.half"] = "Halb",
        ["value.third"] = "Drittel",
        ["value.default"] = "Standard",
        ["value.reduced"] = "Reduziert",
        ["value.disabled"] = "Aus",

        ["impact.format"] = "Auslastung — GPU: {0}, CPU: {1}",
        ["impact.low"] = "niedrig",
        ["impact.medium"] = "mittel",
        ["impact.high"] = "hoch",

        ["render_graphics_preset"] = "Grafikqualität",
        ["render_graphics_preset.desc"] = "Stellt alle Optionen unten auf einmal ein. Zeigt „Eigene“, wenn deine Optionen zu keiner Voreinstellung passen.",

        ["render_bg_particles"] = "Hintergrundpartikel ausblenden",
        ["render_bg_particles.desc"] = "Entfernt schwebenden Staub, Glut und ähnliche Partikel hinter Kämpfen und in der Eröffnungsszene ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Hintergrundanimation",
        ["render_bg_animation.desc"] = "„Eingefroren“ hält den Hintergrund an, „Ein Bild“ zeichnet ihn zusätzlich als einzelnes Bild. Hintergründe, die am Kampf beteiligt sind ({encounters:KAISER_CRAB_BOSS.title}), bleiben animiert.",
        ["render_scenery_effects"] = "Umgebungseffekte vereinfachen",
        ["render_scenery_effects.desc"] = "Blendet fallenden Sand ({monsters:THE_INSATIABLE.name}), Wasserfälle ({monsters:WATERFALL_GIANT.name}) und Regen ({events:SLIPPERY_BRIDGE.title}) aus.",

        ["render_attack_effects"] = "Angriffseffekte",
        ["render_attack_effects.desc"] = "„Reduziert“: blassere große Schnitte ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), keine Münzexplosionen ({monsters:GREMLIN_MERC.name}) oder Schleimspritzer. „Aus“: keine davon.",
        ["render_fullscreen_effects"] = "Vollbildeffekte ausblenden",
        ["render_fullscreen_effects.desc"] = "Entfernt den violetten Blitz ({powers:DOOM_POWER.title}), die radiale Unschärfe und die Schreiwellen mancher Bosse und Elite-Gegner.",
        ["render_character_effects"] = "Weniger Charakteranimationen",
        ["render_character_effects.desc"] = "Blendet die Schwerter ({characters:REGENT.title}), die kreisende Klinge ({cards:SOVEREIGN_BLADE.title}) und die Verstärkungsanimation ({characters:DEFECT.title}) aus.",

        ["render_hide_shop_behind_items"] = "Laden hinter Waren ausblenden",
        ["render_hide_shop_behind_items.desc"] = "Zeichnet bei geöffneter Warenliste den Raum und den Händler dahinter nicht mehr.",
        ["render_simple_menu_backdrop"] = "Schlichter Untermenü-Hintergrund",
        ["render_simple_menu_backdrop.desc"] = "Zeigt hinter Untermenüs des Hauptmenüs eine einfarbige dunkle Fläche statt des unscharfen animierten Menüs.",
        ["render_portrait_animation_rate"] = "Porträtanimation bei Charakterwahl",
        ["render_portrait_animation_rate.desc"] = "Animiert das große Charakterporträt langsamer oder gar nicht.",
        ["render_timeline_effects"] = "{main_menu_ui:TIMELINE} vereinfachen",
        ["render_timeline_effects.desc"] = "Hält die bewegten Sterne an und blendet Freischalt-Konfetti und das Pulsieren neuer Epochen aus.",
        ["render_hide_card_glow"] = "Leuchten seltener Karten ausblenden",
        ["render_hide_card_glow.desc"] = "Entfernt Leuchten und Funken um seltene und ungewöhnliche Karten.",
        ["render_instant_run_history"] = "Sofortige Seiten: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Wechselt Seiten ohne Wischanimation.",
    };
}
