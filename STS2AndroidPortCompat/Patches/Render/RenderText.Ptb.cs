#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Ptb = new()
    {
        ["tab.mobile"] = "Celular",
        ["tab.performance"] = "Desempenho",

        ["group.backgrounds"] = "Fundos",
        ["group.combat"] = "Efeitos de combate",
        ["group.menus"] = "Menus e telas",

        ["preset.potato"] = "Batata",
        ["preset.low"] = "Baixa",
        ["preset.balanced"] = "Equilibrada",
        ["preset.default"] = "Padrão",
        ["preset.custom"] = "Personalizada",

        ["value.animated"] = "Animado",
        ["value.frozen"] = "Congelado",
        ["value.flattened"] = "Uma imagem",
        ["value.full"] = "Total",
        ["value.half"] = "Metade",
        ["value.third"] = "Um terço",
        ["value.default"] = "Padrão",
        ["value.reduced"] = "Reduzidos",
        ["value.disabled"] = "Desativados",

        ["impact.format"] = "Impacto — GPU: {0}, CPU: {1}",
        ["impact.low"] = "baixo",
        ["impact.medium"] = "médio",
        ["impact.high"] = "alto",

        ["render_graphics_preset"] = "Qualidade gráfica",
        ["render_graphics_preset.desc"] = "Define todas as opções abaixo de uma vez. Mostra Personalizada quando suas opções não correspondem a nenhuma predefinição.",

        ["render_bg_particles"] = "Ocultar partículas do fundo",
        ["render_bg_particles.desc"] = "Remove poeira flutuante, brasas e partículas parecidas atrás dos combates e na cena inicial ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Animação do fundo",
        ["render_bg_animation.desc"] = "Congelado para o fundo; Uma imagem também o desenha como uma única imagem. Fundos que participam do combate ({encounters:KAISER_CRAB_BOSS.title}) continuam animados.",
        ["render_scenery_effects"] = "Simplificar efeitos de cenário",
        ["render_scenery_effects.desc"] = "Oculta areia caindo ({monsters:THE_INSATIABLE.name}), cachoeiras ({monsters:WATERFALL_GIANT.name}) e chuva ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Efeitos de ataque",
        ["render_attack_effects.desc"] = "Reduzidos: golpes grandes mais fracos ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), sem explosões de moedas ({monsters:GREMLIN_MERC.name}) nem respingos de gosma. Desativados: nenhum deles.",
        ["render_fullscreen_effects"] = "Ocultar efeitos em tela cheia",
        ["render_fullscreen_effects.desc"] = "Remove o flash roxo ({powers:DOOM_POWER.title}), o desfoque radial e as ondas de grito de alguns chefes e elites.",
        ["render_character_effects"] = "Menos animações de personagens",
        ["render_character_effects.desc"] = "Oculta as espadas ({characters:REGENT.title}), a lâmina orbitando ({cards:SOVEREIGN_BLADE.title}) e a animação de fortalecimento ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Ocultar loja atrás dos itens",
        ["render_hide_shop_behind_items.desc"] = "Com a lista de itens aberta, para de desenhar a sala e o mercador atrás dela.",
        ["render_simple_menu_backdrop"] = "Fundo liso nos submenus",
        ["render_simple_menu_backdrop.desc"] = "Mostra uma cor escura lisa atrás dos submenus do menu principal, em vez do menu animado e desfocado.",
        ["render_portrait_animation_rate"] = "Animação do retrato na seleção de personagem",
        ["render_portrait_animation_rate.desc"] = "Anima o retrato grande do personagem com menos frequência, ou não anima.",
        ["render_timeline_effects"] = "Simplificar: {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Para as estrelas em movimento e oculta o confete de desbloqueio e o pulso das novas épocas.",
        ["render_hide_card_glow"] = "Ocultar brilho de cartas raras",
        ["render_hide_card_glow.desc"] = "Remove o brilho e as faíscas ao redor das cartas raras e incomuns.",
        ["render_instant_run_history"] = "Páginas instantâneas: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Troca de página sem a animação de deslizar.",
    };
}
