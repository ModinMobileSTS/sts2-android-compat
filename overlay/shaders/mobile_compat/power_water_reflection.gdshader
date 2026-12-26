shader_type canvas_item;

uniform sampler2D noise : repeat_enable;
uniform sampler2D mask;
uniform float speed : hint_range(0.002, 0.5) = 0.1;
uniform float strength : hint_range(0.002, 0.5) = 0.1;

varying vec2 ripple_uv;
varying float reach;

void vertex() {
	ripple_uv = UV - vec2(fract(TIME * speed));
	reach = 0.5 * strength;
}

void fragment() {
	// The mask can be different artwork from the layer being displaced.
	// Move the lookup, not the color, so there's only one layer fetch.
	vec2 sample_uv = UV;
	if (texture(mask, UV).a > 0.1) {
		float trough = 1.0 - textureLod(noise, ripple_uv, 0.0).r;
		sample_uv -= vec2(trough * reach);
	}
	COLOR = textureLod(TEXTURE, sample_uv, 0.0);
}
