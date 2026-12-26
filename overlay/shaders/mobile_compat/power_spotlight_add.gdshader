shader_type canvas_item;
render_mode blend_add;

uniform vec2 source_pos;
uniform float angle_offset;
uniform float invert : hint_range(0.0, 1.0, 0.1);
uniform vec2 angle_parameters;
uniform vec2 erosion;

varying vec4 light_tint;
varying vec2 cone;

void vertex() {
	light_tint = COLOR;
	// Project the quad onto the spotlight axis. The narrow beam is linear in slope.
	float heading = TAU * (angle_parameters.x - angle_offset);
	vec2 axis = vec2(cos(heading), sin(heading));
	vec2 p = UV - source_pos;
	cone = vec2(dot(p, vec2(-axis.y, axis.x)), dot(p, axis) * (TAU * angle_parameters.y));
}

void fragment() {
	float edge = min(abs(cone.x) / max(cone.y, 0.00001), 1.0);
	float value = mix(edge, 1.0 - edge, invert);
	float light = smoothstep(erosion.x, erosion.x + erosion.y, value);
	COLOR = vec4(light_tint.rgb * light, light_tint.a);
}
