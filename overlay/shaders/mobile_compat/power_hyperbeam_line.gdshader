shader_type canvas_item;
render_mode blend_mix;

uniform float vpo_speed;
uniform float vpo_intensity;
uniform sampler2D main_texture : repeat_enable;
uniform float texture_panning_speed;
uniform sampler2D overlay : repeat_disable;
uniform sampler2D lut;

varying vec4 tint;
varying float flare;

void vertex() {
	tint = COLOR;
	// Sample the broad source flare along the line mesh; keep its blue-channel jitter.
	flare = textureLod(overlay, UV, 0.0).r;
	vec2 jitter_uv = UV + vec2(fract(TIME * vpo_speed), 0.0);
	float jitter = textureLod(main_texture, jitter_uv, 0.0).b;
	VERTEX.y += vpo_intensity * (2.0 * jitter - 1.0);
	UV.x += fract(TIME * texture_panning_speed);
}

void fragment() {
	vec4 beam = texture(main_texture, UV);
	vec3 radiance = texture(lut, vec2(beam.r + flare, 0.5)).rgb;
	COLOR = tint * vec4(radiance, beam.a);
}
