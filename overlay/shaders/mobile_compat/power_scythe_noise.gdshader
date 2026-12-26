shader_type canvas_item;
render_mode blend_mix;

uniform vec2 Step;
uniform vec2 mask_scale = vec2(1.0);
uniform vec2 mask_panning = vec2(2.0, 3.0);
uniform sampler2D noise_tex : repeat_enable;

varying vec2 grain_uv;
varying vec4 tint;

void vertex() {
    tint = COLOR;
    vec2 anchor = vec2(0.275 * (mask_scale.x - 1.0), 0.0);
    grain_uv = UV * mask_scale + fract(anchor + TIME * mask_panning);
}

void fragment() {
    // Scythe, knight flames and blade sparks leave the secondary noise white.
    vec4 spark = texture(TEXTURE, UV);
    float energy = spark.r * texture(noise_tex, grain_uv).r;
    COLOR = spark * tint;
    COLOR.a = smoothstep(Step.x, Step.y, COLOR.a * energy);
}
