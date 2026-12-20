#version 450

// Vertex stage shared by every character pass: baked gear, live colorset gear,
// and both hair passes. Skins the vertex against the bone palette, then hands
// the fragment stage view-space position and a view-space TBN basis.
//
// The vertex FORMAT (the layout(location) inputs below) is the full XIV vertex
// and matches HCVertex field-for-field, so the declarations stay even where
// this stage does not consume them -- the pipeline's vertex layout is built
// from that same order.
//
// The OUTPUTS are only what some fragment shader actually reads: color2, UV3
// and handedness are interpolated for nothing, so they are not passed on.
//
// What is passed on is what the game's own vertex shaders pass (skin.shpk vs0,
// hair.shpk vs14 and character.shpk vs19 agree): the two UV sets, a view-space
// normal, tangent and binormal, the view-space position, the vertex colour
// with its rgb SQUARED, and the model's tangent attribute as a flow direction.
// The game builds its tangent as handedness * cross(binormal, normal); the
// tangent this stage is handed is that same product, made when the model was
// loaded, so it is already square to the normal.

#include "transforms.glsl"

layout(set = 2, binding = 0) uniform BoneTransforms {
    mat4 u_Bones[256];
};

layout(location = 0)  in vec3  in_Position_OS;
layout(location = 1)  in vec3  in_Normal_OS;
layout(location = 2)  in vec4  in_Color;
layout(location = 3)  in vec4  in_Color2;
layout(location = 4)  in vec2  in_UV;
layout(location = 5)  in vec2  in_UV2;
layout(location = 6)  in vec2  in_UV3;
layout(location = 7)  in vec3  in_Tangent_OS;
layout(location = 8)  in vec3  in_BiTangent_OS;
layout(location = 9)  in vec3  in_FlowDirection;
layout(location = 10) in float in_Handedness;
layout(location = 11) in vec4  in_BoneIndices;
layout(location = 12) in vec4  in_BoneWeights;
// The second four of the eight influences the model format allows
layout(location = 13) in vec4  in_BoneIndices2;
layout(location = 14) in vec4  in_BoneWeights2;

layout(location = 0) out vec3 fs_Position_VS;
layout(location = 1) out vec2 fs_UV_VS;
layout(location = 2) out vec2 fs_UV2_VS;
layout(location = 3) out vec3 fs_Normal_VS;
layout(location = 4) out vec3 fs_Tangent_VS;
layout(location = 5) out vec3 fs_BiTangent_VS;
// rgb squared, alpha as authored
layout(location = 6) out vec4 fs_Color_VS;
// The direction a strand of hair runs in, view space and not normalised: zero
// on a mesh that has none
layout(location = 7) out vec3 fs_Flow_VS;

void main() {
    // Linear blend skinning against the bone palette. Meshes with no skinning
    // arrive weighted entirely to an identity bone, so this path is universal.
    mat4 skinMatrix =
    in_BoneWeights.x * u_Bones[int(in_BoneIndices.x)]
    + in_BoneWeights.y * u_Bones[int(in_BoneIndices.y)]
    + in_BoneWeights.z * u_Bones[int(in_BoneIndices.z)]
    + in_BoneWeights.w * u_Bones[int(in_BoneIndices.w)]
    + in_BoneWeights2.x * u_Bones[int(in_BoneIndices2.x)]
    + in_BoneWeights2.y * u_Bones[int(in_BoneIndices2.y)]
    + in_BoneWeights2.z * u_Bones[int(in_BoneIndices2.z)]
    + in_BoneWeights2.w * u_Bones[int(in_BoneIndices2.w)];

    // w = 0 for directions so the bone translation does not apply to them
    vec4 skinnedPosition  = skinMatrix * vec4(in_Position_OS,  1.0);
    vec4 skinnedNormal    = skinMatrix * vec4(in_Normal_OS,    0.0);
    vec4 skinnedTangent   = skinMatrix * vec4(in_Tangent_OS,   0.0);
    vec4 skinnedBiTangent = skinMatrix * vec4(in_BiTangent_OS, 0.0);

    gl_Position = u_WorldViewProjection * skinnedPosition;

    vec4 position_VS = u_WorldView * skinnedPosition;
    fs_Position_VS = position_VS.xyz;

    mat3 viewModelMatrix3x3 = mat3(u_WorldView);
    fs_Normal_VS    = normalize(viewModelMatrix3x3 * skinnedNormal.xyz);
    fs_Tangent_VS   = normalize(viewModelMatrix3x3 * skinnedTangent.xyz);
    fs_BiTangent_VS = normalize(viewModelMatrix3x3 * skinnedBiTangent.xyz);

    fs_UV_VS  = in_UV;
    fs_UV2_VS = in_UV2;

    // The game squares vertex colour on the way in, and every pixel shader of
    // its reads the squared value:
    //
    //   mul o1.xyz, v1.xyzx, v1.xyzx
    //   mov o1.w, v1.w
    //
    // It is where a mesh keeps its painted shading -- the creases of a coat,
    // the shadow under a fringe -- and unsquared that shading was half as deep
    // as it is meant to be.
    fs_Color_VS = vec4(in_Color.rgb * in_Color.rgb, in_Color.a);

    fs_Flow_VS = viewModelMatrix3x3 * (skinMatrix * vec4(in_FlowDirection, 0.0)).xyz;
}
