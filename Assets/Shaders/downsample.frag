#version 450

// 2x supersampling resolve: the scene renders at twice the presentation size
// and this pass box-filters each 2x2 block down to one output pixel.
// texelFetch keeps the mapping exact regardless of viewport orientation.

layout(set = 0, binding = 0) uniform texture2D tex_Scene;
layout(set = 0, binding = 1) uniform sampler PointSampler;

layout(location = 0) out vec4 fsout_Color;

void main(){
    ivec2 base = ivec2(gl_FragCoord.xy) * 2;

    vec4 sum =
        texelFetch(sampler2D(tex_Scene, PointSampler), base + ivec2(0, 0), 0) +
        texelFetch(sampler2D(tex_Scene, PointSampler), base + ivec2(1, 0), 0) +
        texelFetch(sampler2D(tex_Scene, PointSampler), base + ivec2(0, 1), 0) +
        texelFetch(sampler2D(tex_Scene, PointSampler), base + ivec2(1, 1), 0);

    // The scene's alpha channel is blending bookkeeping (OIT coverage etc.), not
    // presentation data. Emit opaque, or the UI compositor blends the viewport
    // bitmap over the window background — the source of the white edge fringing.
    fsout_Color = vec4(sum.rgb * 0.25, 1.0);
}
