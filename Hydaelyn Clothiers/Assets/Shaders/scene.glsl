// Set 0 as a fragment shader sees it: the transforms and the light, and what
// the game's lighting reads that is not in any material.

#include "transforms.glsl"
#include "encoding.glsl"

// g_ShaderTypeParameter: one record of lighting parameters per shader type,
// loaded from common/graphics/chara_shader_param.spm. A surface names its
// record by the type id its material writes into the G-buffer -- 32 plus
// g_ShaderID for skin and hair, 32 plus the colorset row's shader id for gear,
// a fixed 47 for the iris -- and this holds the records from 32 up, so the
// index here is that id less 32.
//
// Each record is four vec4s, in the order of the client's struct:
//
//   uint  LightingType            float SheenRate
//   uint  SubSurfaceProfileID     float SheenTintRate
//   float SubSurfaceWidth         float SheenAperture
//   float BackScatterPower        float UseSubSurfaceRate
//
//   float HairScatterColorShift   float FurLength
//   float3 HairSpecularShift      float2 HairRoughnessOffsetRate
//                                 float SubSurfacePower
layout(set = 0, binding = 1) uniform ShaderTypes {
    vec4 u_ShaderTypes[128];
};

// g_SamplerSubsurfaceKernel, common/graphics/texture/-sss_kernel_ssst.tex: a
// row per subsurface profile. The game addresses it at texel corners with a
// point sampler, which is a fetch by column and row.
layout(set = 0, binding = 2) uniform texture2D tex_SssKernel;
layout(set = 0, binding = 3) uniform sampler KernelSampler;

// g_SamplerSphereMap, chara/common/texture/sphere_d_array.tex: reflections
// painted as if seen in a ball, one to a layer, looked up by which way the
// surface faces the eye.
layout(set = 0, binding = 4) uniform texture2DArray tex_SphereMap;
layout(set = 0, binding = 5) uniform sampler SphereSampler;

const int LIGHTING_DEFAULT = 0;
const int LIGHTING_HAIR    = 1;
const int LIGHTING_LEGACY  = 2;
const int LIGHTING_HALF    = 3;

struct ShaderType {
    int   lightingType;
    int   profile;
    float subSurfaceWidth;
    float backScatterPower;
    float sheenRate;
    float sheenTintRate;
    float sheenAperture;
    float useSubSurfaceRate;
    float hairScatterColorShift;
    vec3  hairSpecularShift;        // radians: primary, back scatter, secondary
    float furLength;
    vec2  hairRoughnessOffsetRate;  // back scatter, secondary
    float subSurfacePower;
};

ShaderType shaderType(int id){
    int at = clamp(id, 0, 31) * 4;
    vec4 a = u_ShaderTypes[at];
    vec4 b = u_ShaderTypes[at + 1];
    vec4 c = u_ShaderTypes[at + 2];
    vec4 d = u_ShaderTypes[at + 3];

    ShaderType t;
    t.lightingType            = int(a.x + 0.5);
    t.profile                 = int(a.y + 0.5);
    t.subSurfaceWidth         = a.z;
    t.backScatterPower        = a.w;
    t.sheenRate               = b.x;
    t.sheenTintRate           = b.y;
    t.sheenAperture           = b.z;
    t.useSubSurfaceRate       = b.w;
    t.hairScatterColorShift   = c.x;
    t.hairSpecularShift       = c.yzw;
    t.furLength               = d.x;
    t.hairRoughnessOffsetRate = d.yz;
    t.subSurfacePower         = d.w;
    return t;
}

vec4 sssKernel(int column, int profile){
    return texelFetch(sampler2D(tex_SssKernel, KernelSampler), ivec2(column, profile), 0);
}

// One layer of the sphere map, along a view-space normal.
//
//   mad r3.xy, N.xyxx, l(0.5, -0.5, 0, 0), l(0.5, 0.5, 0, 0)
//   sample_l r3.xyz, r3.xyzx, t7.xyzw, s2, l(0.0)
//   mul r3.xyz, r3.xyzx, r3.xyzx
//
// The game's view space has +Y up and this renderer's has it DOWN (the
// camera's up vector is inverted to cancel Vulkan's clip space), so the flip
// the game applies to y is already in the normal here.
vec3 sphereMap(vec3 normalVS, float layer){
    vec2 uv = normalVS.xy * 0.5 + 0.5;
    vec3 texel = textureLod(sampler2DArray(tex_SphereMap, SphereSampler), vec3(uv, layer), 0.0).rgb;
    return texel * texel;
}
