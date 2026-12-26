shader_type canvas_item;
render_mode blend_mix;

instance uniform vec2 flipbook_size;
instance uniform float frame_count;
instance uniform float flipbook_speed;
instance uniform float flipbook_offset;
uniform sampler2D lut : repeat_disable;

varying vec4 tint;

void vertex() {
	tint = COLOR;
	// The trail's offset advances both the clock and the starting tile.
	float clock_phase = TIME * flipbook_speed + flipbook_offset;
	float phase = frame_count * flipbook_offset + frame_count * clock_phase;
	float tile = mod(floor(0.99 * phase), flipbook_size.x * flipbook_size.y);
	float row = floor((tile + 0.5) / flipbook_size.x);
	UV = (UV + vec2(tile - row * flipbook_size.x, row)) / flipbook_size;
}

void fragment() {
	vec4 texel = texture(TEXTURE, UV);
	float opacity = tint.a * texel.a;
	vec3 rgb = vec3(0.0);
	if (opacity != 0.0) {
		rgb = tint.rgb * textureLod(lut, texel.rr, 0.0).rgb;
	}
	COLOR = vec4(rgb, opacity);
}
