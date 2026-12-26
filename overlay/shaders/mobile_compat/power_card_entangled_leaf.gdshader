shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform vec2 rotation_offset = vec2(0.0);
uniform vec4 rotation_st;
uniform sampler2D lut : repeat_disable;
uniform float rotation_range;

varying vec4 tint;

void vertex() {
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	tint = COLOR;
	// Move texture coordinates around each leaf's stem. Keep independent
	// phases for the emitters and avoid both noise and trig per fragment.
	vec2 phase = UV * rotation_st.xy + vec2(INSTANCE_CUSTOM.z, TIME * rotation_st.w);
	float angle = rotation_range * (0.55 * sin(TAU * (phase.x + 2.0 * phase.y))
		+ 0.25 * sin(TAU * (3.0 * phase.x - 5.0 * phase.y)));
	vec2 axis = vec2(cos(angle), sin(angle));
	vec2 local = UV - rotation_offset;
	UV = rotation_offset + vec2(dot(local, axis), dot(local, vec2(-axis.y, axis.x)));
}

void fragment() {
	vec2 leaf = texture(TEXTURE, UV).ra;
	COLOR = vec4(texture(lut, vec2(leaf.x)).rgb, leaf.y) * tint;
}
