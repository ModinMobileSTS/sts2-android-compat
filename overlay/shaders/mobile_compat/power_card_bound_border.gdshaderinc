uniform vec4 main_st;
uniform vec2 mask_erosion;
uniform sampler2D mask : repeat_disable;

varying vec4 tint;
varying vec2 drift;

void vertex() {
	tint = COLOR;
	drift = fract(TIME * main_st.zw);
}

void fragment() {
	// Sweep a repeating grain around a diamond instead of evaluating atan.
	vec2 p = UV - 0.5;
	float arc = 0.25 - 0.25 * p.x / max(abs(p.x) + abs(p.y), 0.0001);
	vec2 grain = vec2(2.0 * length(p), p.y < 0.0 ? -arc : arc);
	vec3 light = texture(TEXTURE, grain * main_st.xy + drift).rgb;
	float edge = texture(mask, UV).a * tint.a;
	COLOR = vec4(tint.rgb * light, smoothstep(0.0, mask_erosion.y, edge - mask_erosion.x));
}
