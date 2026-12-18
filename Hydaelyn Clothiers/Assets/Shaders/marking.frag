#version 450

// charactertattoo.shpk: the markings a face can carry -- tattoos, scars, war
// paint, an Au Ra's patterning.
//
// It is not a surface. The pack has pixel shaders for the G-buffer passes and
// for nothing else, and they write one target, the albedo:
//
//   mad r0.z, v1.w, r0.y, l(-0.001)            alpha = normal.a * vertex alpha
//   discard_nz (r0.z < 0)
//   add r1.xyz, -v1.xyzx, cb2[6].xyzx
//   mad r0.xzw, r0.xxxx, r1.xxyz, v1.xxyz      mix(vertex colour, option colour, normal.b)
//   mov o2.w, r0.y
//   mul r1.xyz, cb0[0].xyzx, cb0[0].xyzx       g_DiffuseColor squared
//   sqrt o2.xyz, r0.xyzx
//
// So a marking is blended into the colour of the skin under it and leaves the
// skin's normal, roughness and highlight exactly as they were: it is IN the
// skin. Drawn as a surface of its own, as it was here, it had a normal and a
// shine the game never gave it, laid over the skin's.
//
// A forward renderer has no albedo target to blend into, so this pass writes
// the marking to a target of its own, with how far from the eye it was drawn,
// and the skin shader mixes it into its albedo (character_colored.frag) -- the
// same arrangement as the eyelids' shadow.

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 6) in vec4 fs_Color_VS;

#include "transforms.glsl"
#include "charparams.glsl"

// rgb: the marking's albedo as the G-buffer holds it, a square root;
// a: how much of the skin's it replaces
layout(location = 0) out vec4 fsout_Marking;
// r: how far from the eye, in metres
layout(location = 1) out vec4 fsout_Depth;

void main(){
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS, charParams.hairParams.w);

    // The mesh covers the whole face and its normal map is transparent almost
    // everywhere, so this discard is what confines it to the markings
    float alpha = normalSample.a * fs_Color_VS.a;
    if (alpha < 0.001) discard;

    // The base is the vertex colour, which is white on the faces looked at,
    // carried toward the character's option colour -- the one palette slot
    // iris.shpk reads for the limbal ring -- by the normal map's blue
    vec3 albedo = mix(fs_Color_VS.rgb, palette.colors[5].rgb, normalSample.b)
    * charParams.diffuseMul.rgb;

    fsout_Marking = vec4(sqrt(max(albedo, vec3(0.0))), alpha);
    fsout_Depth   = vec4(-fs_Position_VS.z / length(u_WorldView[0].xyz), 0.0, 0.0, 1.0);
}
