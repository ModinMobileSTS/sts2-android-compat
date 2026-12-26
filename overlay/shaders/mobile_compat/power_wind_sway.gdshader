shader_type canvas_item;

uniform float speed = 1.0;
uniform float minStrength : hint_range(0.0, 1.0) = 0.05;
uniform float maxStrength : hint_range(0.0, 1.0) = 0.01;
uniform float strengthScale = 100.0;
uniform float interval = 3.5;
uniform float detail = 1.0;
uniform float distortion : hint_range(0.0, 1.0);
uniform float heightOffset : hint_range(0.0, 1.0);
uniform float offset = 0.0;

void vertex() {
	float phase = offset + TIME * speed;
	// Most leaves and hanging ornaments use a single frequency.
	float sway;
	if (detail == 1.0) {
		sway = 1.41421356 * sin(phase + 0.78539816);
	} else {
		sway = sin(phase) + cos(detail * phase);
	}

	// Some ornaments deliberately cap the gust below its baseline.
	float span = maxStrength - minStrength;
	float gust = min(maxStrength, minStrength + span * span * (1.0 + sin(phase / interval)));
	float free_end = max(1.0 - heightOffset - UV.y, 0.0);
	VERTEX.x += free_end * strengthScale * gust * sway;
}
