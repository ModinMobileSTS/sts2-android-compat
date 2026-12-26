shader_type canvas_item;
render_mode blend_mix;

uniform float distortion_strength = 0.05;
uniform vec2 distortion_tiling;
uniform vec2 distortion_offset_speed;

varying vec4 tint;
varying float phase;

void vertex() {
	tint = COLOR;
	vec2 drift = fract(TIME * distortion_offset_speed + INSTANCE_CUSTOM.x);
	phase = dot(UV * distortion_tiling + drift, vec2(1.0, 3.0));
}

void fragment() {
	// A rounded triangular wave bends the streak across its width, not along its flight.
	float wave = abs(fract(phase) - 0.5) - 0.25;
	float bend = wave * (2.0 - 4.0 * abs(wave));
	float mask = texture(TEXTURE, UV + vec2(distortion_strength * bend, 0.0)).a;
	COLOR = vec4(tint.rgb, tint.a * mask);
}
