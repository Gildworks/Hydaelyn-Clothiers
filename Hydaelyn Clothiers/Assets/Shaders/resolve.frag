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

layout(location = 0) out vec4 fsout_Color;

vec3 shown(ivec2 at){
    return min(toneMap(fromScene(texelFetch(sampler2D(tex_Scene, PointSampler), at, 0).rgb)), vec3(1.0));
}

void main(){
    ivec2 base = ivec2(gl_FragCoord.xy) * 2;

    vec3 sum = shown(base + ivec2(0, 0)) + shown(base + ivec2(1, 0))
    + shown(base + ivec2(0, 1)) + shown(base + ivec2(1, 1));

    // The scene's alpha channel is blending bookkeeping (OIT coverage etc.), not
    // presentation data. Emit opaque, or the UI compositor blends the viewport
    // bitmap over the window background.
    fsout_Color = vec4(displayEncode(sum * 0.25), 1.0);
}
