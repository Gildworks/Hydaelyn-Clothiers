#version 450

// The last pass: from the scene, at twice the size it is shown at, to the
// picture.
//
// Each of the four samples under a pixel is tone mapped on its own and the
// results are averaged before they are encoded. What a pixel shows is the
// light of everything it covers, and that is a sum of light as displayed:
// averaging before the tone map lets one very bright sample outvote the other
// three, and averaging after the encoding darkens any thin bright detail.

#include "tonemap.glsl"

layout(set = 0, binding = 0) uniform texture2D tex_Scene;
layout(set = 0, binding = 1) uniform sampler PointSampler;

// The tone curve's (k, exposure, strength, blend); see tonemap.glsl
layout(set = 0, binding = 2) uniform ToneBuffer {
    vec4 u_Tone;
// x is 1 for a picture without a background: what the scene covers is
// written as alpha, for whatever the picture is laid over later
    vec4 u_Present;
};

layout(location = 0) out vec4 fsout_Color;

vec3 shown(ivec2 at){
    return min(toneMap(fromScene(texelFetch(sampler2D(tex_Scene, PointSampler), at, 0).rgb), u_Tone), vec3(1.0));
}

// The scene's colour is premultiplied by what it covers, so it is taken back
// out before the tone map, which has to see the light itself, and each sample
// counts by its coverage. The result is straight, not premultiplied: that is
// what PNG and WebP hold.
vec4 cutOut(ivec2 base){
    vec3  light = vec3(0.0);
    float cover = 0.0;
    for (int i = 0; i < 4; i++){
        vec4 at = texelFetch(sampler2D(tex_Scene, PointSampler), base + ivec2(i & 1, i >> 1), 0);
        float a = clamp(at.a, 0.0, 1.0);
        if (a <= 0.0) continue;
        light += min(toneMap(fromScene(max(at.rgb, vec3(0.0)) / a), u_Tone), vec3(1.0)) * a;
        cover += a;
    }
    if (cover <= 0.0) return vec4(0.0);
    return vec4(displayEncode(light / cover), cover * 0.25);
}

void main(){
    ivec2 base = ivec2(gl_FragCoord.xy) * 2;

    if (u_Present.x > 0.5){
        fsout_Color = cutOut(base);
        return;
    }

    vec3 sum = shown(base + ivec2(0, 0)) + shown(base + ivec2(1, 0))
    + shown(base + ivec2(0, 1)) + shown(base + ivec2(1, 1));

    // On screen the scene's alpha channel is only bookkeeping for the blending.
    // Emit opaque, or the UI compositor blends the viewport
    // bitmap over the window background.
    fsout_Color = vec4(displayEncode(sum * 0.25), 1.0);
}
