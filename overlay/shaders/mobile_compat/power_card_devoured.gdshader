shader_type canvas_item;
render_mode blend_premul_alpha;

uniform float edge_intensity : hint_range(0.0, 1.0) = 0.8;
uniform float pulse_speed : hint_range(0.1, 4.0) = 0.7;
uniform float void_width : hint_range(0.0, 0.5) = 0.175;
uniform float noise_scale : hint_range(1.0, 20.0) = 5.0;
uniform float void_stretch : hint_range(1.0, 6.0) = 3.0;
uniform vec4 void_color : source_color = vec4(0.08, 0.0, 0.12, 1.0);
uniform vec4 void_edge_color : source_color = vec4(0.25, 0.02, 0.35, 1.0);
uniform float corner_radius : hint_range(0.0, 0.15) = 0.055;

varying vec2 tide;
varying float pulse;

void vertex() {
	float t = pulse_speed * TIME;
	tide = vec2(sin(t * 0.61), cos(t * 0.73)) * 0.4;
	pulse = edge_intensity * (0.8 + 0.2 * cos(t * 1.3));
}

void fragment() {
	vec2 inset = 0.5 - abs(UV - 0.5);
	float depth = min(inset.x, inset.y);
	vec2 corner = max(vec2(corner_radius) - inset, vec2(0.0));
	float inside = max(depth, corner_radius) - length(corner);
	float clip = smoothstep(0.0, 0.003, inside);

	// Fold two moving creases along each edge into tapering fingers.
	// Cross-coupling makes the opposing sides move out of phase.
	vec2 along = (UV * void_stretch + UV.yx) * noise_scale;
	vec2 coarse = abs(fract(along + tide) - 0.5);
	vec2 fine = abs(fract(along * 2.7 - tide.yx + coarse) - 0.5);
	vec2 fingers = (0.12 * coarse + 0.065 * fine).yx;
	float reach = max(fingers.x - inset.x, fingers.y - inset.y);
	float shade = smoothstep(0.0, 0.1, reach + 0.86 * void_width);
	float alpha = pulse * shade * clip;
	vec3 dye = mix(void_color.rgb, void_edge_color.rgb, smoothstep(0.0, 0.08, inside));
	COLOR = vec4(dye * alpha, alpha);
}
