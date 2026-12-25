#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Kor = new()
    {
        ["tab.mobile"] = "모바일",
        ["tab.performance"] = "성능",

        ["group.backgrounds"] = "배경",
        ["group.combat"] = "전투 효과",
        ["group.menus"] = "메뉴와 화면",

        ["preset.potato"] = "감자",
        ["preset.low"] = "낮음",
        ["preset.balanced"] = "균형",
        ["preset.default"] = "기본",
        ["preset.custom"] = "사용자 지정",

        ["value.animated"] = "움직임",
        ["value.frozen"] = "정지",
        ["value.flattened"] = "한 장 그림",
        ["value.full"] = "전체",
        ["value.half"] = "절반",
        ["value.third"] = "3분의 1",
        ["value.default"] = "기본",
        ["value.reduced"] = "약하게",
        ["value.disabled"] = "끔",

        ["impact.format"] = "부하 — GPU: {0}, CPU: {1}",
        ["impact.low"] = "낮음",
        ["impact.medium"] = "보통",
        ["impact.high"] = "높음",

        ["render_graphics_preset"] = "그래픽 품질",
        ["render_graphics_preset.desc"] = "아래 모든 옵션을 한 번에 설정합니다. 어떤 프리셋과도 맞지 않으면 사용자 지정으로 표시됩니다.",

        ["render_bg_particles"] = "배경 입자 숨기기",
        ["render_bg_particles.desc"] = "전투 배경과 시작 장면({ancients:NEOW.title})에 떠다니는 먼지, 불씨 등의 입자를 없앱니다.",
        ["render_bg_animation"] = "배경 애니메이션",
        ["render_bg_animation.desc"] = "정지는 배경을 멈추고, 한 장 그림은 배경을 이미지 한 장으로 그립니다. 전투에 참여하는 배경({encounters:KAISER_CRAB_BOSS.title})은 계속 움직입니다.",
        ["render_scenery_effects"] = "배경 효과 단순화",
        ["render_scenery_effects.desc"] = "떨어지는 모래({monsters:THE_INSATIABLE.name}), 폭포({monsters:WATERFALL_GIANT.name}), 비({events:SLIPPERY_BRIDGE.title})를 숨깁니다.",

        ["render_attack_effects"] = "공격 효과",
        ["render_attack_effects.desc"] = "약하게: 큰 베기({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title})가 흐려지고, 동전 폭발({monsters:GREMLIN_MERC.name})과 슬라임 튀김이 사라집니다. 끔: 모두 사라집니다.",
        ["render_fullscreen_effects"] = "전체 화면 효과 숨기기",
        ["render_fullscreen_effects.desc"] = "보라색 섬광({powers:DOOM_POWER.title}), 방사형 흐림, 일부 보스와 정예의 비명 파동을 없앱니다.",
        ["render_character_effects"] = "캐릭터 애니메이션 줄이기",
        ["render_character_effects.desc"] = "검({characters:REGENT.title}), 공전하는 칼날({cards:SOVEREIGN_BLADE.title}), 강화 애니메이션({characters:DEFECT.title})을 숨깁니다.",

        ["render_hide_shop_behind_items"] = "상품 뒤의 상점 숨기기",
        ["render_hide_shop_behind_items.desc"] = "상품 목록이 열려 있는 동안 뒤의 방과 상인을 그리지 않습니다.",
        ["render_simple_menu_backdrop"] = "하위 메뉴 단색 배경",
        ["render_simple_menu_backdrop.desc"] = "메인 메뉴의 하위 메뉴 뒤에 흐릿한 움직이는 메뉴 대신 단색의 어두운 배경을 표시합니다.",
        ["render_portrait_animation_rate"] = "캐릭터 선택 초상화 애니메이션",
        ["render_portrait_animation_rate.desc"] = "큰 캐릭터 초상화를 낮은 속도로 움직이거나 멈춥니다.",
        ["render_timeline_effects"] = "{main_menu_ui:TIMELINE} 단순화",
        ["render_timeline_effects.desc"] = "움직이는 별을 멈추고 해금 색종이와 새 역사의 맥동을 숨깁니다.",
        ["render_hide_card_glow"] = "희귀 카드 광채 숨기기",
        ["render_hide_card_glow.desc"] = "희귀 카드와 특별 카드 주변의 빛과 반짝임을 없앱니다.",
        ["render_instant_run_history"] = "즉시 페이지 전환: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "슬라이드 애니메이션 없이 페이지를 넘깁니다.",
    };
}
