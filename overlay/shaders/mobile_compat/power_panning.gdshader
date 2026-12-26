shader_type canvas_item;
render_mode blend_mix;

uniform vec2 pivot_offset = vec2(0.0);
uniform sampler2D lut : hint_default_white, repeat_disable;
uniform sampler2D mask : hint_default_white;
uniform sampler2D erosion_over_lifetime : hint_default_black;
uniform float erosion_offset = 1.0;
uniform float energy = 1.0;
uniform vec2 initial_offset_multiplier;
uniform vec4 main_st = vec4(1.0, 1.0, 0.0, 0.0);
uniform float use_red_channel_as_alpha : hint_range(0.0, 1.0, 1.0) = 0.0;

varying vec4 tint;
varying vec2 mask_uv;
varying vec2 erosion;

void vertex() {
	tint = vec4(COLOR.rgb * energy, COLOR.a);
	VERTEX += pivot_offset / TEXTURE_PIXEL_SIZE;
	mask_uv = UV;
	vec2 offset = initial_offset_multiplier * INSTANCE_CUSTOM.z / main_st.xy;
	UV = UV * main_st.xy + fract(main_st.zw * TIME + offset);
	vec2 age = vec2(INSTANCE_CUSTOM.y / INSTANCE_CUSTOM.w);
	erosion = vec2(textureLod(erosion_over_lifetime, age, 0.0).r, 1.0 / erosion_offset);
}

void fragment() {
	vec4 texel = texture(TEXTURE, UV);
	float density = mix(texel.a, texel.r, use_red_channel_as_alpha);
	float coverage = smoothstep(0.0, 1.0, (density - erosion.x) * erosion.y);
	float opacity = tint.a * coverage * texture(mask, mask_uv).r;
	vec3 rgb = vec3(0.0);
	if (opacity != 0.0) {
		rgb = tint.rgb * textureLod(lut, texel.rr, 0.0).rgb;
	}
	COLOR = vec4(rgb, opacity);
}
