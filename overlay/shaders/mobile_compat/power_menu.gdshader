shader_type canvas_item;

uniform float lod : hint_range(0.0, 5.0) = 5.0;
uniform float mix_percentage : hint_range(0.0, 1.0) = 0.3;
uniform sampler2D SCREEN_TEXTURE : hint_screen_texture, filter_linear, repeat_disable;

// The owner skips this pass entirely when the menu is clear. Spread four
// linear taps as the submenu opens, without generating a screen mip pyramid.
void fragment() {
    vec2 radius = SCREEN_PIXEL_SIZE * lod;
    vec2 a = radius * vec2(0.83, 0.33);
    vec2 b = radius * vec2(-0.33, 0.83);
    vec4 sum = texture(SCREEN_TEXTURE, SCREEN_UV + a) + texture(SCREEN_TEXTURE, SCREEN_UV - a)
             + texture(SCREEN_TEXTURE, SCREEN_UV + b) + texture(SCREEN_TEXTURE, SCREEN_UV - b);
    COLOR = sum * (0.25 * (1.0 - mix_percentage));
    COLOR.a += mix_percentage;
}
