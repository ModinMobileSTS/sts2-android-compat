uniform vec4 bright_st;
uniform float bright_energy;

varying vec4 tint;

void vertex() {
	// The highlight moves in time across the whole chain at once.
	vec2 phase = UV * bright_st.xy + TIME * bright_st.zw;
	float glint = 0.54 + 0.17 * cos(2.0 * TAU * (phase.x + phase.y));
	tint = vec4(COLOR.rgb * mix(1.0, bright_energy, glint), COLOR.a);
}

void fragment() {
	COLOR = texture(TEXTURE, UV).rrra * tint;
}
