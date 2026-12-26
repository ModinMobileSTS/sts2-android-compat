shader_type canvas_item;
render_mode blend_add;

uniform sampler2D Noise1Texture : repeat_enable;
uniform vec2 Noise1Panning;
uniform vec2 Noise1Scaling;
uniform vec2 Noise2Panning;
uniform vec2 Noise2Scaling;
uniform vec4 OuterColor : source_color;
uniform vec4 light_uv = vec4(1.0, 1.0, 0.0, 0.0);
uniform bool use_art_alpha = false;

varying vec4 water_uv;
varying float light_y;

void vertex() {
	// Coverage vanishes outside 0.14..0.74. Leave a guard on both
	// edges and move the full sprite UV with the centered quad. Its
	// local half-height is independent of the uploaded texture size.
	if (!use_art_alpha) {
		UV.y = mix(0.125, 0.75, UV.y);
		VERTEX.y = (2.0 * UV.y - 1.0) * abs(VERTEX.y);
	}
	// Both moving fields use the same water texture in these layers.
	vec2 local_uv = UV * light_uv.xy + light_uv.zw;
	light_y = local_uv.y;
	water_uv.xy = local_uv * Noise1Scaling + fract(TIME * Noise1Panning);
	water_uv.zw = local_uv * Noise2Scaling + fract(TIME * Noise2Panning);
}

void fragment() {
	// Pure reflection groups draw directly through the original mask alpha.
	// Mixed groups still use the light sprite's blue-channel falloff.
	float coverage = use_art_alpha ? COLOR.a : COLOR.b;
	coverage *= 1.0 - smoothstep(0.1, 0.3, abs(light_y - 0.44));
	if (coverage > 0.0) {
		float ripple = textureLod(Noise1Texture, water_uv.xy, 0.0).b * textureLod(Noise1Texture, water_uv.zw, 0.0).b;
		coverage *= smoothstep(0.285, 0.99, ripple);
	}
	COLOR = vec4(OuterColor.rgb, coverage);
}
