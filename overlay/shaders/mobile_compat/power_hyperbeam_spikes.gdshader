shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset;
uniform vec2 texture_tiling = vec2(1.0);
uniform float initial_offset = 0.0;
uniform sampler2D offset_curve;
uniform sampler2D mask_texture;

varying vec4 tint;
varying vec2 spike_uv;

void vertex() {
	tint = COLOR;
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	float age = INSTANCE_CUSTOM.y / max(INSTANCE_CUSTOM.w, 0.0001);
	float sweep = textureLod(offset_curve, vec2(age, 0.5), 0.0).r;
	spike_uv = texture_tiling * UV + vec2(INSTANCE_CUSTOM.z, initial_offset + sweep);
}

void fragment() {
	float falloff = texture(mask_texture, UV).r;
	float spikes = texture(TEXTURE, spike_uv).r;
	float opacity = smoothstep(0.35, 0.65, spikes * falloff * tint.a);
	COLOR = vec4(tint.rgb, opacity);
}
