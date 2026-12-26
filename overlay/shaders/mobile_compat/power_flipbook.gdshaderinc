uniform vec2 pivot_offset = vec2(0.0);
uniform sampler2D lut : repeat_disable;
uniform float frame_count = 9.0;
uniform vec2 flipbook_size = vec2(3.0);
uniform sampler2D flipbook_curve : repeat_disable, hint_default_black;
uniform float use_erosion_texture = 0.0;
uniform sampler2D erosion_texture : repeat_disable;
uniform sampler2D erosion_curve : hint_default_black;
uniform float erosion_offset = 0.1;
uniform float use_hue_shift = 0.0;
uniform sampler2D hue_shift_curve : repeat_disable, hint_default_black;

varying vec4 tint;
varying vec2 sheet_uv;
varying float edge;

void vertex() {
	tint = COLOR;
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	vec2 age = vec2(INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.00001));
	float progress = textureLod(flipbook_curve, age, 0.0).r;
#ifdef ROW_ATLAS
	// Choose the strip at spawn; the lifetime curve advances only its columns.
	float strip = floor(INSTANCE_CUSTOM.z * flipbook_size.y);
	float column_phase = floor(progress * flipbook_size.x) / flipbook_size.x;
	float phase = (strip + column_phase) / flipbook_size.y;
	float tile = mod(floor(phase * frame_count), flipbook_size.x * flipbook_size.y);
#else
	float phase = frame_count * INSTANCE_CUSTOM.z + frame_count * progress;
	// Frame count controls playback speed, not necessarily the number of tiles.
	float tile = mod(floor(0.99 * phase), flipbook_size.x * flipbook_size.y);
#endif
	float row = floor((tile + 0.5) / flipbook_size.x);
	sheet_uv = (UV + vec2(tile - row * flipbook_size.x, row)) / flipbook_size;
	edge = 0.0;
	if (use_erosion_texture != 0.0) {
		edge = textureLod(erosion_curve, age, 0.0).r;
	}
}

void fragment() {
	vec4 texel = texture(TEXTURE, sheet_uv);
	float opacity = texel.a * tint.a;
	if (use_erosion_texture != 0.0) {
		float mask = texture(erosion_texture, UV).r;
		opacity *= mix(1.0, smoothstep(edge, edge + erosion_offset, mask), use_erosion_texture);
	}

	// Leave empty parts of the sheet out of both dependent color lookups.
	vec3 rgb = vec3(0.0);
	if (opacity != 0.0) {
		rgb = tint.rgb * textureLod(lut, texel.rr, 0.0).rgb;
		if (use_hue_shift != 0.0) {
			float angle = TAU * textureLod(hue_shift_curve, texel.rr, 0.0).r;
			vec3 chroma = rgb - dot(rgb, vec3(1.0 / 3.0));
			vec3 tangent = (rgb.brg - rgb.gbr) * 0.57735027;
			rgb += use_hue_shift * ((cos(angle) - 1.0) * chroma + sin(angle) * tangent);
		}
	}
	COLOR = vec4(rgb, opacity);
}
