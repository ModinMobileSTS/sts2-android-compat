#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Fra = new()
    {
        ["tab.mobile"] = "Mobile",
        ["tab.performance"] = "Performances",

        ["group.backgrounds"] = "Arrière-plans",
        ["group.combat"] = "Effets de combat",
        ["group.menus"] = "Menus et écrans",

        ["preset.potato"] = "Patate",
        ["preset.low"] = "Bas",
        ["preset.balanced"] = "Équilibré",
        ["preset.default"] = "Par défaut",
        ["preset.custom"] = "Perso",

        ["value.animated"] = "Animé",
        ["value.frozen"] = "Figé",
        ["value.flattened"] = "Une image",
        ["value.full"] = "Complet",
        ["value.half"] = "Moitié",
        ["value.third"] = "Tiers",
        ["value.default"] = "Par défaut",
        ["value.reduced"] = "Réduit",
        ["value.disabled"] = "Désactivé",

        ["impact.format"] = "Impact — GPU : {0}, CPU : {1}",
        ["impact.low"] = "faible",
        ["impact.medium"] = "moyen",
        ["impact.high"] = "élevé",

        ["render_graphics_preset"] = "Qualité graphique",
        ["render_graphics_preset.desc"] = "Règle toutes les options ci-dessous d'un coup. Affiche Perso si vos options ne correspondent à aucun préréglage.",

        ["render_bg_particles"] = "Masquer les particules d'arrière-plan",
        ["render_bg_particles.desc"] = "Supprime la poussière, les braises et autres particules flottantes derrière les combats et dans la scène d'ouverture ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Animation de l'arrière-plan",
        ["render_bg_animation.desc"] = "Figé arrête l'arrière-plan ; Une image le dessine en plus comme une seule image. Les arrière-plans qui participent au combat ({encounters:KAISER_CRAB_BOSS.title}) restent animés.",
        ["render_scenery_effects"] = "Simplifier les effets de décor",
        ["render_scenery_effects.desc"] = "Masque le sable qui tombe ({monsters:THE_INSATIABLE.name}), les cascades ({monsters:WATERFALL_GIANT.name}) et la pluie ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Effets d'attaque",
        ["render_attack_effects.desc"] = "Réduit : grandes entailles plus pâles ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), sans explosions de pièces ({monsters:GREMLIN_MERC.name}) ni éclaboussures de gelée. Désactivé : aucun de ces effets.",
        ["render_fullscreen_effects"] = "Masquer les effets plein écran",
        ["render_fullscreen_effects.desc"] = "Supprime l'éclair violet ({powers:DOOM_POWER.title}), le flou radial et les ondes de cri de certains boss et élites.",
        ["render_character_effects"] = "Moins d'animations de personnage",
        ["render_character_effects.desc"] = "Masque les épées ({characters:REGENT.title}), la lame en orbite ({cards:SOVEREIGN_BLADE.title}) et l'animation de renforcement ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Masquer la boutique derrière les articles",
        ["render_hide_shop_behind_items.desc"] = "Tant que la liste d'articles est ouverte, ne dessine plus la pièce ni le marchand derrière.",
        ["render_simple_menu_backdrop"] = "Fond uni des sous-menus",
        ["render_simple_menu_backdrop.desc"] = "Affiche un fond sombre uni derrière les sous-menus du menu principal au lieu du menu animé flou.",
        ["render_portrait_animation_rate"] = "Animation du portrait à la sélection",
        ["render_portrait_animation_rate.desc"] = "Anime le grand portrait du personnage plus lentement, ou pas du tout.",
        ["render_timeline_effects"] = "Simplifier : {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Arrête les étoiles en mouvement et masque les confettis de déverrouillage et la pulsation des nouvelles ères.",
        ["render_hide_card_glow"] = "Masquer l'éclat des cartes rares",
        ["render_hide_card_glow.desc"] = "Supprime la lueur et les étincelles autour des cartes rares et peu communes.",
        ["render_instant_run_history"] = "Pages instantanées : {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Change de page sans animation de glissement.",
    };
}
