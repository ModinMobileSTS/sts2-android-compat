shader_type canvas_item;
render_mode blend_mix;

uniform vec4 distortion_st;
uniform float distortion_intensity;
uniform sampler2D vine_lut : repeat_disable;

varying vec4 tint;
varying float phase;

void vertex() {
	tint = COLOR;
	vec2 wind = UV * distortion_st.xy + vec2(distortion_st.z, TIME * distortion_st.w);
	phase = wind.x + 3.0 * wind.y;
}

void fragment() {
	// The packed green mask keeps the roots pinned. Combine its blue grain
	// with a travelling wave instead of fetching the same sheet for wind.
	vec2 stem = texture(TEXTURE, UV).gb;
	float sway = stem.y + abs(fract(phase) - 0.5) - 0.25;
	vec2 shift = vec2(stem.x * distortion_intensity * sway, 0.0);
	vec2 vine = texture(TEXTURE, UV + shift).ra;
	COLOR = vec4(texture(vine_lut, vec2(vine.x)).rgb, vine.y) * tint;
}
