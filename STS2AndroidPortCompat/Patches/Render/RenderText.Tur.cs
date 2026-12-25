#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Tur = new()
    {
        ["tab.mobile"] = "Mobil",
        ["tab.performance"] = "Performans",

        ["group.backgrounds"] = "Arka Planlar",
        ["group.combat"] = "Savaş Efektleri",
        ["group.menus"] = "Menüler ve Ekranlar",

        ["preset.potato"] = "Patates",
        ["preset.low"] = "Düşük",
        ["preset.balanced"] = "Dengeli",
        ["preset.default"] = "Varsayılan",
        ["preset.custom"] = "Özel",

        ["value.animated"] = "Hareketli",
        ["value.frozen"] = "Donuk",
        ["value.flattened"] = "Tek resim",
        ["value.full"] = "Tam",
        ["value.half"] = "Yarım",
        ["value.third"] = "Üçte bir",
        ["value.default"] = "Varsayılan",
        ["value.reduced"] = "Azaltılmış",
        ["value.disabled"] = "Kapalı",

        ["impact.format"] = "Etki — GPU: {0}, CPU: {1}",
        ["impact.low"] = "düşük",
        ["impact.medium"] = "orta",
        ["impact.high"] = "yüksek",

        ["render_graphics_preset"] = "Grafik Kalitesi",
        ["render_graphics_preset.desc"] = "Aşağıdaki tüm seçenekleri tek seferde ayarlar. Seçenekler hiçbir ön ayarla uyuşmuyorsa Özel gösterilir.",

        ["render_bg_particles"] = "Arka Plan Parçacıklarını Gizle",
        ["render_bg_particles.desc"] = "Savaşların arkasındaki ve açılış sahnesindeki ({ancients:NEOW.title}) uçuşan toz, kor ve benzeri parçacıkları kaldırır.",
        ["render_bg_animation"] = "Arka Plan Animasyonu",
        ["render_bg_animation.desc"] = "Donuk arka planı durdurur; Tek resim onu ayrıca tek bir görüntü olarak çizer. Savaşa katılan arka planlar ({encounters:KAISER_CRAB_BOSS.title}) hareketli kalır.",
        ["render_scenery_effects"] = "Manzara Efektlerini Sadeleştir",
        ["render_scenery_effects.desc"] = "Düşen kumu ({monsters:THE_INSATIABLE.name}), şelaleleri ({monsters:WATERFALL_GIANT.name}) ve yağmuru ({events:SLIPPERY_BRIDGE.title}) gizler.",

        ["render_attack_effects"] = "Saldırı Efektleri",
        ["render_attack_effects.desc"] = "Azaltılmış: büyük kesikler ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}) solar, bozuk para patlaması ({monsters:GREMLIN_MERC.name}) ve balçık sıçraması olmaz. Kapalı: hiçbiri olmaz.",
        ["render_fullscreen_effects"] = "Tam Ekran Efektlerini Gizle",
        ["render_fullscreen_effects.desc"] = "Mor parıltıyı ({powers:DOOM_POWER.title}), dairesel bulanıklığı ve bazı patron ile elitlerin çığlık dalgalarını kaldırır.",
        ["render_character_effects"] = "Daha Az Karakter Animasyonu",
        ["render_character_effects.desc"] = "Kılıçları ({characters:REGENT.title}), dönen bıçağı ({cards:SOVEREIGN_BLADE.title}) ve güçlenme animasyonunu ({characters:DEFECT.title}) gizler.",

        ["render_hide_shop_behind_items"] = "Eşyaların Arkasındaki Dükkanı Gizle",
        ["render_hide_shop_behind_items.desc"] = "Eşya listesi açıkken arkadaki odayı ve tüccarı çizmez.",
        ["render_simple_menu_backdrop"] = "Sade Alt Menü Arka Planı",
        ["render_simple_menu_backdrop.desc"] = "Ana menünün alt menülerinin arkasında bulanık hareketli menü yerine düz koyu bir renk gösterir.",
        ["render_portrait_animation_rate"] = "Karakter Seçimi Portre Animasyonu",
        ["render_portrait_animation_rate.desc"] = "Büyük karakter portresini daha düşük hızda animasyonlu gösterir ya da hiç göstermez.",
        ["render_timeline_effects"] = "Sadeleştir: {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Hareket eden yıldızları durdurur; kilit açma konfetisini ve yeni çağların nabzını gizler.",
        ["render_hide_card_glow"] = "Nadir Kart Parıltısını Gizle",
        ["render_hide_card_glow.desc"] = "Nadir ve sıradışı kartların etrafındaki parıltıyı ve kıvılcımları kaldırır.",
        ["render_instant_run_history"] = "Anında Sayfalar: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Sayfaları kayma animasyonu olmadan değiştirir.",
    };
}
