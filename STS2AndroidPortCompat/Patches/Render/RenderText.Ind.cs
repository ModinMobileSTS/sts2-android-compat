#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Ind = new()
    {
        ["tab.mobile"] = "Seluler",
        ["tab.performance"] = "Performa",

        ["group.backgrounds"] = "Latar",
        ["group.combat"] = "Efek pertarungan",
        ["group.menus"] = "Menu dan layar",

        ["preset.potato"] = "Kentang",
        ["preset.low"] = "Rendah",
        ["preset.balanced"] = "Seimbang",
        ["preset.default"] = "Default",
        ["preset.custom"] = "Kustom",

        ["value.animated"] = "Animasi",
        ["value.frozen"] = "Beku",
        ["value.flattened"] = "Satu gambar",
        ["value.full"] = "Penuh",
        ["value.half"] = "Setengah",
        ["value.third"] = "Sepertiga",
        ["value.default"] = "Default",
        ["value.reduced"] = "Dikurangi",
        ["value.disabled"] = "Nonaktif",

        ["impact.format"] = "Dampak — GPU: {0}, CPU: {1}",
        ["impact.low"] = "rendah",
        ["impact.medium"] = "sedang",
        ["impact.high"] = "tinggi",

        ["render_graphics_preset"] = "Kualitas grafis",
        ["render_graphics_preset.desc"] = "Mengatur semua opsi di bawah sekaligus. Menampilkan Kustom jika opsimu tidak cocok dengan preset mana pun.",

        ["render_bg_particles"] = "Sembunyikan partikel latar",
        ["render_bg_particles.desc"] = "Menghapus debu melayang, bara, dan partikel serupa di belakang pertarungan dan di adegan awal ({ancients:NEOW.title}).",
        ["render_bg_animation"] = "Animasi latar",
        ["render_bg_animation.desc"] = "Beku menghentikan latar; Satu gambar juga menggambarnya sebagai satu gambar. Latar yang ikut dalam pertarungan ({encounters:KAISER_CRAB_BOSS.title}) tetap beranimasi.",
        ["render_scenery_effects"] = "Sederhanakan efek pemandangan",
        ["render_scenery_effects.desc"] = "Menyembunyikan pasir yang jatuh ({monsters:THE_INSATIABLE.name}), air terjun ({monsters:WATERFALL_GIANT.name}), dan hujan ({events:SLIPPERY_BRIDGE.title}).",

        ["render_attack_effects"] = "Efek serangan",
        ["render_attack_effects.desc"] = "Dikurangi: tebasan besar lebih pudar ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}), tanpa ledakan koin ({monsters:GREMLIN_MERC.name}) atau cipratan lendir. Nonaktif: tanpa semuanya.",
        ["render_fullscreen_effects"] = "Sembunyikan efek layar penuh",
        ["render_fullscreen_effects.desc"] = "Menghapus kilatan ungu ({powers:DOOM_POWER.title}), blur radial, dan gelombang teriakan beberapa bos dan elite.",
        ["render_character_effects"] = "Kurangi animasi karakter",
        ["render_character_effects.desc"] = "Menyembunyikan pedang ({characters:REGENT.title}), bilah yang mengorbit ({cards:SOVEREIGN_BLADE.title}), dan animasi penguatan ({characters:DEFECT.title}).",

        ["render_hide_shop_behind_items"] = "Sembunyikan toko di balik item",
        ["render_hide_shop_behind_items.desc"] = "Saat daftar item terbuka, berhenti menggambar ruangan dan pedagang di belakangnya.",
        ["render_simple_menu_backdrop"] = "Latar submenu polos",
        ["render_simple_menu_backdrop.desc"] = "Menampilkan warna gelap polos di belakang submenu menu utama, bukan menu beranimasi yang buram.",
        ["render_portrait_animation_rate"] = "Animasi potret pemilihan karakter",
        ["render_portrait_animation_rate.desc"] = "Menganimasikan potret karakter besar dengan laju lebih rendah, atau tidak sama sekali.",
        ["render_timeline_effects"] = "Sederhanakan: {main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "Menghentikan bintang yang bergerak, serta menyembunyikan konfeti pembukaan dan denyut zaman baru.",
        ["render_hide_card_glow"] = "Sembunyikan cahaya kartu langka",
        ["render_hide_card_glow.desc"] = "Menghapus cahaya dan percikan di sekitar kartu langka dan tidak biasa.",
        ["render_instant_run_history"] = "Halaman instan: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "Berganti halaman tanpa animasi geser.",
    };
}
