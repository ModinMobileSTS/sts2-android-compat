#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Ita = new()
    {
        ["tab.mobile"] = "Mobile",
        ["tab.performance"] = "Prestazioni",

        ["group.backgrounds"] = "Sfondi",
        ["group.combat"] = "Effetti di combattimento",
        ["group.menus"] = "Menu e schermate",

        ["preset.potato"] = "Patata",
        ["preset.low"] = "Basso",
        ["preset.balanced"] = "Bilanciato",
        ["preset.default"] = "Predefinito",
        ["preset.custom"] = "Personalizzato",

        ["value.animated"] = "Animato",
        ["value.frozen"] = "Fermo",
        ["value.flattened"] = "Immagine unica",
        ["value.full"] = "Pieno",
        ["value.half"] = "Metà",
        ["value.third"] = "Un terzo",
        ["value.default"] = "Predefinito",
        ["value.reduced"] = "Ridotto",
        ["value.disabled"] = "Disattivato",

        ["impact.format"] = "Impatto — GPU: {0}, CPU: {1}",
        ["impact.low"] = "basso",
        ["impact.medium"] = "medio",
        ["impact.high"] = "alto",

        ["render_graphics_preset"] = "Qualità grafica",
        ["render_graphics_preset.desc"] = "Imposta tutte le opzioni qui sotto in una volta. Mostra Personalizzato se le opzioni non corrispondono a nessun preset.",

        ["render_bg_particles"] = "Nascondi particelle di sfondo",
        ["render_bg_particles.desc"] = "Rimuove polvere, braci e particelle simili dietro i combattimenti e nella scena iniziale ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Animazione dello sfondo",
        ["render_bg_animation.desc"] = "Fermo blocca lo sfondo; Immagine unica lo disegna anche come una sola immagine. Gli sfondi che partecipano al combattimento ({encounters:KAISER_CRAB_BOSS.title}) restano animati.",
        ["render_scenery_effects"] = "Semplifica effetti dell'ambiente",
        ["render_scenery_effects.desc"] = "Nasconde la sabbia che cade ({monsters:THE_INSATIABLE.name}), le cascate ({monsters:WATERFALL_GIANT.name}) e la pioggia ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Effetti di attacco",
        ["render_attack_effects.desc"] = "Ridotto: grandi fendenti più tenui ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), senza esplosioni di monete ({monsters:GREMLIN_MERC.name}) né schizzi di melma. Disattivato: nessuno di questi.",
        ["render_fullscreen_effects"] = "Nascondi effetti a schermo intero",
        ["render_fullscreen_effects.desc"] = "Rimuove il lampo viola ({powers:DOOM_POWER.title}), la sfocatura radiale e le onde di urlo di alcuni boss ed élite.",
        ["render_character_effects"] = "Meno animazioni dei personaggi",
        ["render_character_effects.desc"] = "Nasconde le spade ({characters:REGENT.title}), la lama orbitante ({cards:SOVEREIGN_BLADE.title}) e l'animazione di potenziamento ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Nascondi negozio dietro gli articoli",
        ["render_hide_shop_behind_items.desc"] = "Con l'elenco degli articoli aperto, non disegna più la stanza e il mercante dietro.",
        ["render_simple_menu_backdrop"] = "Sfondo semplice dei sottomenu",
        ["render_simple_menu_backdrop.desc"] = "Mostra un colore scuro uniforme dietro i sottomenu del menu principale invece del menu animato sfocato.",
        ["render_portrait_animation_rate"] = "Animazione ritratto nella selezione",
        ["render_portrait_animation_rate.desc"] = "Anima il grande ritratto del personaggio più lentamente, o per niente.",
        ["render_timeline_effects"] = "Semplifica: {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Ferma le stelle in movimento e nasconde i coriandoli di sblocco e la pulsazione delle nuove epoche.",
        ["render_hide_card_glow"] = "Nascondi bagliore carte rare",
        ["render_hide_card_glow.desc"] = "Rimuove bagliore e scintille attorno alle carte rare e non comuni.",
        ["render_instant_run_history"] = "Pagine istantanee: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Cambia pagina senza l'animazione di scorrimento.",
    };
}
