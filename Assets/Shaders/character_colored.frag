#version 450

// Live shading for the character-colour material families: skin, iris and
// tattoo. These have no colorset. What the CPU bake did for them was composite
// the player's chosen colours into the diffuse map, texel by texel, and that is
// all this shader does instead -- with the colours arriving as uniforms.
//
// The consequence worth the work: changing skin, hair or eye colour is a write
// to one shared uniform buffer. Nothing rebuilds, nothing re-uploads.
//
// The maths below is a transcription of the corresponding branches of the
// framework's ModelTexture.GetShaderMapper, followed by the same lighting the
// baked path applies. It is deliberately faithful rather than improved: any
// difference from the baked output is a porting bug, not a choice.
//
// Which family runs is fixed at pipeline creation, as in character_live.frag.

layout(constant_id = 0) const int SHADER_PACK = 2;

const int PACK_IRIS   = 1;
const int PACK_SKIN   = 2;
const int PACK_TATTOO = 4;

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;

// Raw game textures. Skin and iris carry a diffuse; tattoo does not.
layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;
layout(set = 1, binding = 2) uniform texture2D tex_Mask;
layout(set = 1, binding = 3) uniform sampler SharedSampler;

layout(set = 1, binding = 4) uniform CharParams {
    vec4 diffuseMul;    // material's diffuse colour constant, linearised
    vec4 emissiveMul;   // material's emissive colour constant, linearised
    vec4 secondary;     // iris: the sclera colour constant, linearised
    // x: alpha multiplier, y: allow translucency, z: has diffuse, w: metalness const
    vec4 misc;
    // x: bonus colour role, y: bonus blends (1) or replaces (0),
    // z: second bonus role, w: is hrothgar
    vec4 roles;
    // x: this mesh has usable UV2 (hair alpha addressing)
    vec4 flags;
} charParams;

// The player's palette, shared by every character material and rewritten in
// place when a colour changes. Roles index into it; a role of 0 means the
// material does not use a bonus colour at all.
layout(set = 3, binding = 0) uniform CharacterPalette {
    vec4 colors[6];     // 0 skin, 1 hair, 2 hair highlight, 3 eye, 4 lip, 5 tattoo
} palette;

layout(location = 0) out vec4 fsout_Color;

const vec3 LIGHT_VECTOR_TO_SOURCE = normalize(-vec3(10.5, 10.8, -10.6));
const vec3 LIGHT_COLOR         = vec3(1.0, 0.947, 0.888);
const vec3 AMBIENT_LIGHT_COLOR = vec3(0.154, 0.203, 0.33);

// ModelTexture's shared tuning constants
const float METAL_FLOOR      = 0.1;
const float METAL_MULTIPLIER = 1.5;
const vec3  SKIN_SPEC_MUL    = vec3(METAL_FLOOR);
const vec3  EYE_SPECULAR     = vec3(METAL_FLOOR * 2.0);
const vec3  BODY_FUR_MUL     = vec3(0.4);
// sRGB 56,24,8 linearised, the framework's mole colour
const vec3  MOLE_COLOR       = vec3(0.04828, 0.00886, 0.00098);

vec3 fresnelSchlick(float cosTheta, vec3 F0){ return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0); }

vec3 toneMapGamma(vec3 lightingLinear){
    float maxWhite = 2.5;
    vec3 conv = lightingLinear * (1.0 + (lightingLinear / vec3(maxWhite * maxWhite)));
    vec3 toneMapped = conv / (1.0 + lightingLinear);

    bvec3 cutoff = lessThan(toneMapped, vec3(0.0031308));
    vec3 higher = vec3(1.055) * pow(toneMapped, vec3(1.0 / 2.4)) - vec3(0.055);
    vec3 lower  = toneMapped * vec3(12.92);
    return mix(higher, lower, cutoff);
}

vec4 roleColor(float role){
    int r = int(role + 0.5);
    return (r <= 0) ? vec4(1.0) : palette.colors[clamp(r - 1, 0, 5)];
}

void main(){
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS);
    vec4 maskSample   = texture(sampler2D(tex_Mask,   SharedSampler), fs_UV_VS);

    vec4 diffuseSample = vec4(1.0);
    if (charParams.misc.z > 0.5){
        diffuseSample = texture(sampler2D(tex_Diffuse, SharedSampler), fs_UV_VS);
    }

    vec3  diffuse   = diffuseSample.rgb;
    float alpha     = diffuseSample.a;
    vec3  specular  = vec3(1.0);
    vec3  emissive  = vec3(0.0);
    float roughness = 0.0;
    float metalness = 0.0;
    float occlusion = 1.0;

    // ===== SKIN =====
    if (SHADER_PACK == PACK_SKIN){
        metalness = charParams.misc.w;

        float skinInfluence = normalSample.b;
        diffuse *= mix(vec3(1.0), palette.colors[0].rgb, skinInfluence);

        float specMask = maskSample.r;
        specular = vec3(specMask);
        roughness = maskSample.g;

        float bonusInfluence = normalSample.a;
        vec4 bonus = roleColor(charParams.roles.x);
        if (charParams.roles.x > 0.5){
            if (charParams.roles.y > 0.5){
                // Blend mode: lips. The bonus colour's own alpha scales it.
                diffuse = mix(diffuse, bonus.rgb, bonusInfluence * bonus.a);
            } else {
                // Replace mode: hrothgar fur, optionally two-toned
                vec3 furColor = bonus.rgb;
                if (charParams.roles.z > 0.5){
                    furColor = mix(furColor, roleColor(charParams.roles.z).rgb, maskSample.a);
                }
                furColor *= BODY_FUR_MUL;
                float delta = clamp(bonusInfluence - skinInfluence, 0.0, 1.0);
                diffuse = mix(diffuse, furColor, delta);
            }
        }

        // The roughness and metalness reshaping of specular that the mapper does
        // here lives inside `if (!GeneratePbrMaps)`, and the app bakes with
        // pbrMaps = true (GetTextures calls GetModelMaps(mat, true, colors)).
        // So specular stays the raw mask, and the metalness merge never runs.

        alpha = clamp(alpha*charParams.misc.x, 0.0, 1.0);
        if (charParams.misc.y < 0.5) alpha = (alpha < 1.0) ? 0.0 : 1.0;
        // Hrothgar skin is always opaque; its fur mask would otherwise cut holes
        if (charParams.roles.w > 0.5) alpha = 1.0;

        emissive = charParams.emissiveMul.rgb;
    }
    // ===== IRIS =====
    else if (SHADER_PACK == PACK_IRIS){
        vec3 irisColor   = palette.colors[3].rgb;
        vec3 scleraColor = charParams.secondary.rgb;

        float colorInfluence = maskSample.b;
        diffuse = mix(diffuse * scleraColor, diffuse * irisColor, colorInfluence);
        diffuse *= charParams.diffuseMul.rgb;

        emissive = vec3(maskSample.r) * charParams.emissiveMul.rgb;
        specular = EYE_SPECULAR;
        alpha = 1.0;
    }
    // ===== TATTOO =====
    else {
        float tattooInfluence = normalSample.b;
        vec4 bonus = roleColor(charParams.roles.x);
        diffuse = mix(MOLE_COLOR, bonus.rgb, tattooInfluence);
        diffuse *= charParams.diffuseMul.rgb;

        alpha = normalSample.a * charParams.misc.x;
        if (charParams.misc.y < 0.5) alpha = (alpha < 1.0) ? 0.0 : 1.0;
    }

    // --- TBN & normal. The mappers flatten the normal's blue to 1, so the
    // reconstruction below matches what the baked path fed the lighting. ---
    vec3 N = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);
    T = normalize(T - N * dot(N, T));
    mat3 TBN = mat3(T, B, N);
    vec2 nXY = normalSample.xy * 2.0 - 1.0;
    vec3 n_ts = vec3(nXY, sqrt(max(1.0 - dot(nXY, nXY), 0.0)));
    N = normalize(TBN * n_ts);

    vec3 V = normalize(-fs_Position_VS);
    vec3 L = LIGHT_VECTOR_TO_SOURCE;
    vec3 H = normalize(L + V);

    float NdotL = max(dot(N, L), 0.0);
    float NdotH = max(dot(N, H), 0.0);

    vec3 baseColor = diffuse;
    float roughCombined = clamp(roughness, 0.0, 1.0);

    // Body and surface reflection are accumulated apart, because they behave
    // differently through transparency -- see the composition at the end.
    vec3 bodyLinear = vec3(0.0);
    vec3 specLinear = vec3(0.0);

    // --- Lighting, matching the baked path's branches for these packs ---
    if (SHADER_PACK == PACK_IRIS){
        float roughEye = clamp(mix(roughCombined, 0.15, 0.5), 0.10, 0.22);
        float shininessEye = mix(160.0, 300.0, clamp(1.0 - roughEye, 0.0, 1.0));

        float specStrength = clamp(max(max(specular.r, specular.g), specular.b), 0.0, 1.0);
        vec3  F0_eye_base = mix(vec3(0.05), vec3(5.0), specStrength);
        vec3  F0_eye      = mix(F0_eye_base, specular, specStrength * 0.3);
        vec3  F_eye       = fresnelSchlick(max(dot(H, V), 0.0), F0_eye);

        vec3 specularTerm = pow(NdotH, shininessEye) * F_eye * 1.2;
        vec3 diffuseTerm  = NdotL * baseColor;
        vec3 ambient      = AMBIENT_LIGHT_COLOR * baseColor * 0.5;
        bodyLinear = ambient + (diffuseTerm * LIGHT_COLOR) + emissive;
        specLinear = specularTerm * LIGHT_COLOR;
    } else {
        // Skin and tattoo both use the wrapped-diffuse skin model; tattoo rides
        // on skin geometry and reads wrong under anything harder.
        float roughSkin = max(roughCombined, 0.55);
        float shininessSkin = mix(8.0, 128.0, clamp(1.0 - roughSkin, 0.0, 1.0));
        vec3  specTint = clamp(specular, 0.0, 1.0);

        float wrap = 1.0;
        float diffuseWrap = max((dot(N, L) + wrap) / (1.0 + wrap), 0.0);
        diffuseWrap = diffuseWrap * diffuseWrap;

        vec3 specularTerm = pow(NdotH, shininessSkin) * specTint * 0.025;
        vec3 diffuseTerm  = diffuseWrap * baseColor;
        vec3 ambient      = AMBIENT_LIGHT_COLOR * baseColor;
        bodyLinear = ambient + (diffuseTerm * LIGHT_COLOR) + emissive;
        specLinear = specularTerm * LIGHT_COLOR;
    }

    vec3 bodySRGB = toneMapGamma(bodyLinear);
    vec3 fullSRGB = toneMapGamma(bodyLinear + specLinear);

    // Premultiplied output; the pipeline blends One / InvSrcAlpha.
    //
    // A surface reflection is not attenuated by how transparent the material
    // is, but straight alpha blending scales the whole colour, highlight
    // included. So the body fades with alpha and the highlight rides on top at
    // full strength. At alpha 1 this is exactly the old result, which is most
    // of what these packs are.
    vec3 premultiplied = bodySRGB * alpha + (fullSRGB - bodySRGB);

    fsout_Color = vec4(premultiplied, alpha);
}
