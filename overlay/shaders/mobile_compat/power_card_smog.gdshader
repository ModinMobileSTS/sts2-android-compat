shader_type canvas_item;
render_mode blend_mix;

uniform vec4 main_st;
uniform vec4 secondary_st;
uniform float secondary_smoke_influence : hint_range(0.0, 1.0, 0.1);
uniform vec2 erosion_factors;
uniform sampler2D lut : repeat_disable;
uniform sampler2D mask : repeat_disable;

varying vec4 tint;
varying vec2 flow;
varying float contrast;

void vertex() {
	// Fold the two winds into a single rotating sheet, retaining their
	// weighted scroll speed and the softer contrast of blended noise.
	vec4 wind = mix(main_st, secondary_st, secondary_smoke_influence);
	flow = vec2(UV.y, 1.0 - UV.x) * wind.xy + vec2(fract(TIME * wind.z), wind.w);
	contrast = length(vec2(secondary_smoke_influence, 1.0 - secondary_smoke_influence));
	tint = COLOR;
}

void fragment() {
	vec2 opacity = texture(mask, UV).rg;
	float smoke = mix(0.5, texture(TEXTURE, flow).r, contrast);
	float density = smoothstep(0.0, erosion_factors.y, smoke * opacity.r - erosion_factors.x);
	vec3 pigment = texture(lut, vec2(density)).rgb;
	COLOR = vec4(pigment * tint.rgb, opacity.g + density * tint.a);
}
