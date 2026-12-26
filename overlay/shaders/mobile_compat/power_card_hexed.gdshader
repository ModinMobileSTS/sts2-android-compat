shader_type canvas_item;
render_mode blend_mix;

uniform vec4 noise_st = vec4(1.0, 1.0, 0.0, 0.0);
uniform vec2 noise_smoothstep = vec2(0.0, 1.0);
uniform vec4 main_color : source_color;
uniform vec4 bright_color : source_color;
uniform vec4 border_color : source_color;

varying vec4 tint;
varying vec2 scroll;

void vertex() {
	tint = COLOR;
	scroll = fract(TIME * noise_st.zw);
}

void fragment() {
	// R selects the glyph fill, B supplies grain and A cuts the silhouette.
	vec4 glyph = texture(TEXTURE, UV);
	vec2 p = UV - 0.5;
	vec2 pulse = vec2(2.0 * length(p), p.x - p.y) * noise_st.xy + scroll;
	vec2 wave = abs(fract(pulse) - 0.5);
	float light = glyph.b + 0.65 * (wave.x - wave.y);
	float shine = smoothstep(0.0, noise_smoothstep.y, light - noise_smoothstep.x);
	vec3 fill = mix(main_color.rgb, bright_color.rgb, shine);
	COLOR = vec4(mix(border_color.rgb, fill, glyph.r), glyph.a) * tint;
}
