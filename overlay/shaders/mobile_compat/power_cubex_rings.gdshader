shader_type canvas_item;
render_mode blend_add;

uniform vec4 AddColor : source_color = vec4(0.0, 0.483333, 1.0, 1.0);
uniform vec2 NoisePanSpeed = vec2(0.0);
uniform vec2 NoiseScale = vec2(10.0);
uniform sampler2D NoiseTexture : repeat_enable;
uniform float NoiseStrength = 0.01;
uniform vec2 TexturePanSpeed = vec2(1.0);
uniform vec2 TextureOffset;
uniform vec2 SidesMaskStep = vec2(0.1, 0.3);
uniform sampler2D Sides_Mask;
uniform vec2 TopBottomMaskStep = vec2(0.5, 0.7);
uniform vec2 TopBottomMaskOffset;
uniform sampler2D TopBottomMask;

varying vec2 band_uv;

void vertex() {
    vec2 flow = UV * NoiseScale + fract(NoisePanSpeed * NoiseScale * TIME);
    band_uv = UV + TextureOffset + fract(TexturePanSpeed * TIME);
    band_uv += textureLod(NoiseTexture, flow, 0.0).rg * NoiseStrength;
}

void fragment() {
    // The same side profile bends the rings and softens their ends.
    vec2 bend = texture(Sides_Mask, UV).rg;
    float edge = texture(TopBottomMask, UV + TopBottomMaskOffset).r;
    float sides = smoothstep(SidesMaskStep.x, SidesMaskStep.y, bend.r);
    float caps = smoothstep(TopBottomMaskStep.x, TopBottomMaskStep.y, edge);
    vec4 band = texture(TEXTURE, band_uv - vec2(0.0, 0.075 * bend.g));
    COLOR = vec4(band.rgb + AddColor.rgb, band.a * sides * caps);
}
