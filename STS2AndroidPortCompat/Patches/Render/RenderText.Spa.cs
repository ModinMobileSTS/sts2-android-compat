#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Spa = new()
    {
        ["tab.mobile"] = "Móvil",
        ["tab.performance"] = "Rendimiento",

        ["group.backgrounds"] = "Fondos",
        ["group.combat"] = "Efectos de combate",
        ["group.menus"] = "Menús y pantallas",

        ["preset.potato"] = "Patata",
        ["preset.low"] = "Baja",
        ["preset.balanced"] = "Equilibrada",
        ["preset.default"] = "Original",
        ["preset.custom"] = "Personalizada",

        ["value.animated"] = "Animado",
        ["value.frozen"] = "Congelado",
        ["value.flattened"] = "Una imagen",
        ["value.full"] = "Completa",
        ["value.half"] = "Mitad",
        ["value.third"] = "Un tercio",
        ["value.default"] = "Original",
        ["value.reduced"] = "Reducidos",
        ["value.disabled"] = "Desactivados",

        ["impact.format"] = "Impacto — GPU: {0}, CPU: {1}",
        ["impact.low"] = "bajo",
        ["impact.medium"] = "medio",
        ["impact.high"] = "alto",

        ["render_graphics_preset"] = "Calidad gráfica",
        ["render_graphics_preset.desc"] = "Ajusta de una vez todas las opciones de abajo. Muestra Personalizada si tus opciones no coinciden con ningún ajuste.",

        ["render_bg_particles"] = "Ocultar partículas del fondo",
        ["render_bg_particles.desc"] = "Elimina el polvo flotante, las brasas y partículas similares tras los combates y en la escena inicial ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Animación del fondo",
        ["render_bg_animation.desc"] = "Congelado detiene el fondo; Una imagen además lo dibuja como una sola imagen. Los fondos que participan en el combate ({encounters:KAISER_CRAB_BOSS.title}) siguen animados.",
        ["render_scenery_effects"] = "Simplificar efectos del escenario",
        ["render_scenery_effects.desc"] = "Oculta la arena que cae ({monsters:THE_INSATIABLE.name}), las cascadas ({monsters:WATERFALL_GIANT.name}) y la lluvia ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Efectos de ataque",
        ["render_attack_effects.desc"] = "Reducidos: tajos grandes más tenues ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), sin ráfagas de monedas ({monsters:GREMLIN_MERC.name}) ni salpicaduras de moco. Desactivados: ninguno de ellos.",
        ["render_fullscreen_effects"] = "Ocultar efectos a pantalla completa",
        ["render_fullscreen_effects.desc"] = "Elimina el destello morado ({powers:DOOM_POWER.title}), el desenfoque radial y las ondas de grito de algunos jefes y élites.",
        ["render_character_effects"] = "Menos animaciones de personajes",
        ["render_character_effects.desc"] = "Oculta las espadas ({characters:REGENT.title}), la hoja orbitante ({cards:SOVEREIGN_BLADE.title}) y la animación de mejora ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Ocultar la tienda tras los objetos",
        ["render_hide_shop_behind_items.desc"] = "Con la lista de objetos abierta, deja de dibujar la sala y al mercader que hay detrás.",
        ["render_simple_menu_backdrop"] = "Fondo liso en submenús",
        ["render_simple_menu_backdrop.desc"] = "Muestra un color oscuro liso tras los submenús del menú principal en lugar del menú animado y desenfocado.",
        ["render_portrait_animation_rate"] = "Animación del retrato al elegir personaje",
        ["render_portrait_animation_rate.desc"] = "Anima el retrato grande del personaje con menos frecuencia, o no lo anima.",
        ["render_timeline_effects"] = "Simplificar: {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Detiene las estrellas en movimiento y oculta el confeti de desbloqueo y el pulso de las nuevas épocas.",
        ["render_hide_card_glow"] = "Ocultar brillo de cartas raras",
        ["render_hide_card_glow.desc"] = "Elimina el brillo y las chispas alrededor de las cartas raras y poco comunes.",
        ["render_instant_run_history"] = "Páginas instantáneas: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Cambia de página sin la animación de deslizamiento.",
    };
}
