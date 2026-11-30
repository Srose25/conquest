shader_type canvas_item;

uniform float hue_shift : hint_range(0.0, 1.0) = 0.0;
uniform float saturation : hint_range(0.0, 2.0) = 1.0;
uniform vec4 flash_color : source_color = vec4(1.0);
uniform float flash_amount : hint_range(0.0, 1.0) = 0.0;

vec3 rgb_to_hsv(vec3 color) {
	vec4 k = vec4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
	vec4 p = mix(vec4(color.bg, k.wz), vec4(color.gb, k.xy), step(color.b, color.g));
	vec4 q = mix(vec4(p.xyw, color.r), vec4(color.r, p.yzx), step(p.x, color.r));
	float d = q.x - min(q.w, q.y);
	return vec3(abs(q.z + (q.w - q.y) / (6.0 * d + 0.00001)), d / (q.x + 0.00001), q.x);
}

vec3 hsv_to_rgb(vec3 color) {
	vec3 rgb = abs(fract(color.xxx + vec3(0.0, 1.0 / 3.0, 2.0 / 3.0)) * 6.0 - 3.0);
	return color.z * mix(vec3(1.0), clamp(rgb - 1.0, 0.0, 1.0), color.y);
}

void fragment() {
	vec4 base_color = texture(TEXTURE, UV);
	vec3 hsv = rgb_to_hsv(base_color.rgb);
	hsv.x = fract(hsv.x + hue_shift);
	hsv.y = clamp(hsv.y * saturation, 0.0, 1.0);
	vec3 shifted = hsv_to_rgb(hsv);
	COLOR = vec4(mix(shifted, flash_color.rgb, flash_amount), base_color.a);
}
