#version 450

// Weighted Blended OIT resolve: averages the accumulated transparent color and
// lays it over the opaque scene using the surviving revealage as coverage.
// Blends with (SrcAlpha, InvSrcAlpha) so untouched pixels keep the scene color.

layout(set = 0, binding = 0) uniform texture2D tex_Accum;
layout(set = 0, binding = 1) uniform texture2D tex_Revealage;
layout(set = 0, binding = 2) uniform sampler PointSampler;

layout(location = 0) out vec4 fsout_Color;

void main(){
    ivec2 coord = ivec2(gl_FragCoord.xy);

    float revealage = texelFetch(sampler2D(tex_Revealage, PointSampler), coord, 0).r;
    if (revealage >= 1.0) discard;  // no transparent coverage on this pixel

    // The accumulated colour is held the way the scene it is laid over is
    // (encoding.glsl), and like it has no upper bound to be kept under
    vec4 accum = texelFetch(sampler2D(tex_Accum, PointSampler), coord, 0);
    vec3 average = max(accum.rgb / max(accum.a, 1e-5), vec3(0.0));

    fsout_Color = vec4(average, 1.0 - revealage);
}
