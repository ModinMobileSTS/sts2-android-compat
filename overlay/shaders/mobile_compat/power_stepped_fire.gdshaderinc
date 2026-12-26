uniform vec4 OuterColor : source_color = vec4(1.0, 0.0, 0.0, 1.0);
uniform vec4 InnerColor : source_color = vec4(1.0, 0.85, 0.0, 1.0);
uniform vec2 OuterStep = vec2(0.1, 0.2);
uniform vec2 InnerColorStep = vec2(0.3, 0.4);
uniform vec2 GlobalOffset = vec2(0.0);

uniform sampler2D Noise1Texture : hint_default_white, repeat_enable;
uniform sampler2D Noise2Texture : hint_default_white, repeat_enable;
uniform vec2 Noise1Scaling = vec2(1.0);
uniform vec2 Noise2Scaling = vec2(1.0);
uniform vec2 Noise1Panning = vec2(1.0);
uniform vec2 Noise2Panning = vec2(1.0);
uniform float Noise1Strength = 1.0;
uniform float Noise2Strength = 1.0;
uniform sampler2D NoiseMask : hint_default_white, repeat_disable;
uniform vec2 NoiseMaskScale = vec2(1.0);
uniform vec2 NoiseMaskOffset;
uniform bool InvertNoiseMask = true;

uniform sampler2D DistortionMask : hint_default_white, repeat_disable;
uniform vec2 DistortionMaskScale = vec2(1.0);
uniform vec2 DistortionMaskOffset;
uniform vec2 Distortion1Scale = vec2(1.0);
uniform vec2 Distortion2Scale = vec2(1.0);
uniform vec2 Distortion1Panning = vec2(1.0);
uniform vec2 Distortion2Panning = vec2(1.0);
uniform float Distortion1Strength = 0.02;
uniform float Distortion2Strength = 0.02;

varying vec4 flow_uv;
varying vec2 mask_uv;
varying flat vec2 gain_cutoff;
varying flat vec2 ramp_scale;

vec2 sway(vec2 phase) {
	return 0.25 + abs(fract(phase) - 0.5);
}

void vertex() {
	// Rest-site instances randomize the phase, not the placement of either mask.
	flow_uv = vec4(UV * Noise1Scaling + fract(TIME * Noise1Panning + GlobalOffset),
	               UV * Noise2Scaling + fract(TIME * Noise2Panning + GlobalOffset));
	vec2 pivot = vec2(0.0, 0.04);
	mask_uv = (UV - pivot) * NoiseMaskScale + pivot + NoiseMaskOffset;

	vec2 bend = sway(TIME * Distortion1Panning + GlobalOffset + UV * Distortion1Scale * 0.25) * Distortion1Strength;
	bend += sway(TIME * Distortion2Panning + GlobalOffset + UV * Distortion2Scale * 0.25) * Distortion2Strength;
	UV += bend * textureLod(DistortionMask, UV * DistortionMaskScale + DistortionMaskOffset, 0.0).rg;

	float gain = Noise1Strength * Noise2Strength;
	gain_cutoff = vec2(gain, OuterStep.x / (1.0 + max(gain, 0.0)));
	// Descending ramps are intentional. Some sand plumes have a hard step.
	vec2 width = vec2(OuterStep.y - OuterStep.x, InnerColorStep.y - InnerColorStep.x);
	ramp_scale = mix(vec2(-1.0), vec2(1.0), step(vec2(0.0), width)) / max(abs(width), vec2(0.0001));
}

void fragment() {
	float shape = texture(TEXTURE, UV).b;
	COLOR = vec4(0.0);
	if (shape > gain_cutoff.y) {
		float a = textureLod(Noise1Texture, flow_uv.xy, 0.0).b;
		float b = textureLod(Noise2Texture, flow_uv.zw, 0.0).b;
		float mask = textureLod(NoiseMask, mask_uv, 0.0).b;
		float light = shape * (a * b * gain_cutoff.x + (InvertNoiseMask ? 1.0 - mask : mask));
#ifdef DARK_CORE
		// Only the colour band runs backwards. Coverage still grows with light.
		vec2 bands = smoothstep(vec2(0.0), vec2(1.0), (vec2(light, 1.0 - light) - vec2(OuterStep.x, InnerColorStep.x)) * ramp_scale);
		COLOR = vec4(OuterColor.rgb * (InnerColor.rgb + bands.y), bands.x);
#else
		vec2 bands = smoothstep(vec2(0.0), vec2(1.0), (light - vec2(OuterStep.x, InnerColorStep.x)) * ramp_scale);
		COLOR = vec4(OuterColor.rgb + InnerColor.rgb * bands.y, bands.x);
#endif
	}
}
