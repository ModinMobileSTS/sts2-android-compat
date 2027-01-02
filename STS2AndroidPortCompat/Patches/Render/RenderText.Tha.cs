#nullable enable
using System.Collections.Generic;

namespace STS2Mobile.Patches.Render;

public static partial class RenderText
{
    private static readonly Dictionary<string, string> Tha = new()
    {
        ["tab.mobile"] = "มือถือ",
        ["tab.performance"] = "ประสิทธิภาพ",

        ["group.backgrounds"] = "พื้นหลัง",
        ["group.combat"] = "เอฟเฟกต์การต่อสู้",
        ["group.menus"] = "เมนูและหน้าจอ",

        ["preset.potato"] = "มันฝรั่ง",
        ["preset.low"] = "ต่ำ",
        ["preset.balanced"] = "สมดุล",
        ["preset.default"] = "ค่าเริ่มต้น",
        ["preset.custom"] = "กำหนดเอง",

        ["value.animated"] = "เคลื่อนไหว",
        ["value.frozen"] = "หยุดนิ่ง",
        ["value.flattened"] = "ภาพเดียว",
        ["value.full"] = "เต็ม",
        ["value.half"] = "ครึ่งหนึ่ง",
        ["value.third"] = "หนึ่งในสาม",
        ["value.default"] = "ค่าเริ่มต้น",
        ["value.reduced"] = "ลดลง",
        ["value.disabled"] = "ปิด",

        ["impact.format"] = "ผลกระทบ — GPU: {0}, CPU: {1}",
        ["impact.low"] = "ต่ำ",
        ["impact.medium"] = "กลาง",
        ["impact.high"] = "สูง",

        ["render_graphics_preset"] = "คุณภาพกราฟิก",
        ["render_graphics_preset.desc"] = "ตั้งค่าตัวเลือกด้านล่างทั้งหมดในครั้งเดียว หากไม่ตรงกับค่าที่ตั้งไว้ใดเลยจะแสดงเป็นกำหนดเอง",

        ["render_bg_particles"] = "ซ่อนอนุภาคพื้นหลัง",
        ["render_bg_particles.desc"] = "เอาฝุ่น ประกายไฟ และอนุภาคลอยอื่นๆ ที่ฉากหลังการต่อสู้และฉากเปิดเรื่อง ({ancients:NEOW.title}) ออก",
        ["render_bg_animation"] = "แอนิเมชันพื้นหลัง",
        ["render_bg_animation.desc"] = "หยุดนิ่งจะหยุดพื้นหลัง ส่วนภาพเดียวจะวาดพื้นหลังเป็นภาพเดียวด้วย พื้นหลังที่มีส่วนในการต่อสู้ ({encounters:KAISER_CRAB_BOSS.title}) ยังคงเคลื่อนไหว",
        ["render_scenery_effects"] = "ลดเอฟเฟกต์ฉากหลัง",
        ["render_scenery_effects.desc"] = "ซ่อนทรายที่ร่วงลงมา ({monsters:THE_INSATIABLE.name}) น้ำตก ({monsters:WATERFALL_GIANT.name}) และฝน ({events:SLIPPERY_BRIDGE.title})",

        ["render_attack_effects"] = "เอฟเฟกต์การโจมตี",
        ["render_attack_effects.desc"] = "ลดลง: รอยฟันใหญ่ ({cards:PERFECTED_STRIKE.title}, {cards:SOVEREIGN_BLADE.title}) จางลง ไม่มีเหรียญระเบิด ({monsters:GREMLIN_MERC.name}) หรือเมือกกระเซ็น ปิด: ไม่มีทั้งหมด",
        ["render_fullscreen_effects"] = "ซ่อนเอฟเฟกต์เต็มจอ",
        ["render_fullscreen_effects.desc"] = "เอาแสงวาบสีม่วง ({powers:DOOM_POWER.title}) ภาพเบลอแบบรัศมี และคลื่นเสียงกรีดร้องของบอสและอีลีทบางตัวออก",
        ["render_character_effects"] = "ลดแอนิเมชันตัวละคร",
        ["render_character_effects.desc"] = "ซ่อนดาบ ({characters:REGENT.title}) ใบมีดที่โคจรรอบตัว ({cards:SOVEREIGN_BLADE.title}) และแอนิเมชันเพิ่มพลัง ({characters:DEFECT.title})",

        ["render_hide_shop_behind_items"] = "ซ่อนร้านค้าหลังสินค้า",
        ["render_hide_shop_behind_items.desc"] = "ขณะเปิดรายการสินค้า จะไม่วาดห้องและพ่อค้าที่อยู่ด้านหลัง",
        ["render_simple_menu_backdrop"] = "พื้นหลังเมนูย่อยแบบเรียบ",
        ["render_simple_menu_backdrop.desc"] = "แสดงสีเข้มเรียบๆ หลังเมนูย่อยของเมนูหลัก แทนเมนูเคลื่อนไหวที่เบลอ",
        ["render_portrait_animation_rate"] = "แอนิเมชันภาพตัวละครตอนเลือก",
        ["render_portrait_animation_rate.desc"] = "เล่นแอนิเมชันภาพตัวละครใหญ่ด้วยอัตราที่ต่ำลง หรือไม่เล่นเลย",
        ["render_timeline_effects"] = "ลดเอฟเฟกต์{main_menu_ui:TIMELINE}",
        ["render_timeline_effects.desc"] = "หยุดดาวที่เคลื่อนไหว ซ่อนกระดาษสีตอนปลดล็อกและการเต้นของศักราชใหม่",
        ["render_hide_card_glow"] = "ซ่อนแสงเรืองการ์ดหายาก",
        ["render_hide_card_glow.desc"] = "เอาแสงเรืองและประกายรอบการ์ดหายากและการ์ดไม่ธรรมดาออก",
        ["render_instant_run_history"] = "เปลี่ยนหน้าทันที: {main_menu_ui:RUN_HISTORY.title}",
        ["render_instant_run_history.desc"] = "เปลี่ยนหน้าโดยไม่มีแอนิเมชันเลื่อน",
    };
}
