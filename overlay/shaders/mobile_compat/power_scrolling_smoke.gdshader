shader_type canvas_item;
render_mode blend_mix;

uniform vec4 Color : source_color = vec4(1.0);
uniform float ScrollSpeed = 0.2;
uniform float timeOffset;
uniform sampler2D smokeTex : repeat_enable;
uniform vec2 AlphaStep = vec2(0.0, 1.0);
uniform float Ovarall_Alpha = 1.0;

varying vec2 drift_uv;

void vertex() {
    drift_uv = UV + vec2(0.0, fract(ScrollSpeed * TIME + timeOffset));
}

void fragment() {
    // The Tanx embers use a vertical fade, independent of the drifting wisps.
    vec4 wisp = texture(smokeTex, drift_uv);
    float fade = UV.y * (0.46 + 0.48 * UV.y);
    float coverage = smoothstep(AlphaStep.x, AlphaStep.y, wisp.a * fade);
    COLOR = vec4(wisp.rgb * Color.rgb, Ovarall_Alpha * coverage);
}
