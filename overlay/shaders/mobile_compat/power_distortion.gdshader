shader_type canvas_item;
render_mode blend_add, unshaded;

uniform float distortion_base_intensity = 0.05;
varying float pulse;

void vertex() {
    pulse = COLOR.a * min(0.28, 4.0 * abs(distortion_base_intensity));
}

void fragment() {
    // The emitter supplies the original expanding ring and its fade curve.
    float rim = texture(TEXTURE, UV).r;
    COLOR = vec4(0.92, 0.94, 1.0, pulse * rim);
}
