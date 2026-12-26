shader_type canvas_item;
render_mode unshaded;

uniform float amount : hint_range(0.0, 1.0) = 1.0;
uniform float brightness : hint_range(0.0, 2.0) = 1.0;
uniform float contrast : hint_range(0.0, 3.0) = 1.0;

varying vec4 modulation;
varying vec3 grade;

void vertex() {
    modulation = COLOR;
    float gain = brightness * contrast;
    grade = vec3(gain * (1.0 - amount), gain * amount, (brightness - gain) * 0.5);
}

void fragment() {
    // Grade the opaque viewport on its normal draw, before any menu fade.
    vec3 source = texture(TEXTURE, UV).rgb;
    float gray = dot(source, vec3(0.2126, 0.7152, 0.0722));
    vec3 result = source * grade.x + (gray * grade.y + grade.z);
    COLOR = modulation * vec4(clamp(result, 0.0, 1.0), 1.0);
}
