uniform vec4 blink_st;
uniform vec2 blink_smoothstep;
uniform sampler2D lut : repeat_disable;
uniform vec4 distortion_st;
uniform float distortion_offset;
uniform float distortion_intensity;
uniform vec2 smoothstep_factors;

varying vec4 tint;
varying float halo;
varying vec2 drift;

void vertex() {
	// Two flashes per cycle, with the second one weaker. The stock blink
	// scale is zero along X, so the entire frame shares one palette lookup.
	float phase = TAU * (UV.x * blink_st.x + TIME * blink_st.z);
	float charge = 0.58 - 0.16 * cos(phase * 2.0) + 0.075 * sin(phase);
	float flash = smoothstep(0.0, blink_smoothstep.y, charge - blink_smoothstep.x);
	vec4 light = textureLod(lut, vec2(flash, 0.0), 0.0);
	tint = vec4(COLOR.rgb * light.rgb, COLOR.a);
	halo = flash * light.a;
	drift = fract(TIME * distortion_st.zw);
}

void fragment() {
	// Keep the card matte stationary as the electrical filaments contract.
	vec2 p = UV - 0.5;
	vec2 field = vec2(2.0 * length(p), 0.5 * (p.x - p.y));
	float jitter = texture(TEXTURE, field * distortion_st.xy + drift).b;
	vec2 pull = (p + (2.0 * jitter - 1.0) * distortion_offset) * distortion_intensity;
	vec2 filaments = texture(TEXTURE, UV - jitter * pull).rg;
	float matte = smoothstep(0.0, smoothstep_factors.y, texture(TEXTURE, UV).a - smoothstep_factors.x);
	COLOR = vec4(tint.rgb, tint.a * matte * max(filaments.r, halo * filaments.g));
}
