shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform vec4 distortion_st;
uniform vec2 distortion_initial_offset;
uniform vec2 distortion_dir;
uniform float distortion_strength;
uniform sampler2D lut : repeat_disable;

varying vec2 flow_uv;
varying vec3 shade;
varying vec3 sheen;
varying float opacity;

void vertex() {
    VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
    flow_uv = UV * distortion_st.xy + fract(distortion_initial_offset + TIME * distortion_st.zw);
    // The serpent ramp is linear. Interpolate its ends after deformation.
    shade = COLOR.rgb * textureLod(lut, vec2(0.0, 0.5), 0.0).rgb;
    sheen = COLOR.rgb * textureLod(lut, vec2(1.0, 0.5), 0.0).rgb;
    opacity = COLOR.a;
}

void fragment() {
    float wave = texture(TEXTURE, flow_uv).g * 2.0 - 1.0;
    float flex = texture(TEXTURE, UV).b * distortion_strength;
    vec4 skin = texture(TEXTURE, UV + distortion_dir * (wave * flex));
    COLOR = vec4(mix(shade, sheen, skin.r), skin.a * opacity);
}
