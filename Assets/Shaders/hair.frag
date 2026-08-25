#version 450

// Hair fragment shading, compiled twice by the renderer with different defines:
//
//   HAIR_CORE — the near-opaque strand cores. Renders into the main color target
//               with depth writes so hair occludes correctly, discarding anything
//               below the core threshold.
//
//   OIT_PASS  — the semi-transparent remainder (strand edges and soft tips).
//               Renders into the weighted-blended OIT targets with depth testing
//               but no depth writes, discarding what the core pass already drew.
//
// The shading itself is identical to the HAIR branch of the standard shader.
// Weighted Blended OIT reference: McGuire & Bavoil, JCGT 2013.

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 2) in vec2 fs_UV2_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;

// charTexLayout. Hair has no diffuse texture in the game data at all -- only a
// normal and a mask -- so binding 0 is present for the layout and unread.
layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;   // b: highlight influence, a: alpha
layout(set = 1, binding = 2) uniform texture2D tex_Mask;     // r: spec, g: roughness, b: sss, a: light
layout(set = 1, binding = 3) uniform sampler SharedSampler;

layout(set = 1, binding = 4) uniform CharParams {
    vec4 diffuseMul;
    vec4 emissiveMul;
    vec4 secondary;
    vec4 misc;      // x: alpha multiplier, y: allow translucency, z: has diffuse, w: metalness
    vec4 roles;     // x: bonus colour role
    vec4 flags;     // x: this mesh has usable UV2
} charParams;

layout(set = 3, binding = 0) uniform CharacterPalette {
    vec4 colors[6]; // 0 skin, 1 hair, 2 hair highlight, 3 eye, 4 lip, 5 tattoo
} palette;

#ifdef OIT_PASS
layout(location = 0) out vec4 fsout_Accum;
layout(location = 1) out float fsout_Revealage;
#else
layout(location = 0) out vec4 fsout_Color;
#endif

const vec3 LIGHT_VECTOR_TO_SOURCE = normalize(-vec3(10.5, 10.8, -10.6));
const vec3 LIGHT_COLOR         = vec3(1.0, 0.947, 0.888);
const vec3 AMBIENT_LIGHT_COLOR = vec3(0.154, 0.203, 0.33);

// Fragments at or above this alpha draw in the depth-writing core pass;
// everything below it accumulates through the OIT pass instead.
const float CORE_ALPHA_THRESHOLD = 1;

// How far back a back-facing hair fragment is pushed to break depth ties with
// a coincident front face. Depth is [0,1] with 0 nearest, so this is a very
// small fraction of the range: large enough to win the comparison reliably,
// small enough not to visibly reorder anything genuinely separate.
const float BACKFACE_DEPTH_NUDGE = 2e-6;

void main(){
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS);
    vec4 maskSample   = texture(sampler2D(tex_Mask,   SharedSampler), fs_UV_VS);

    // Some hair meshes address their cutout through UV2 rather than UV1, and
    // nothing in the game data says which: hair materials declare no shader
    // keys and there are no UV2-suffixed samplers to key off. Two tests, and
    // both are load bearing.
    //
    // flags.x is decided once per mesh from its vertices (see GetGeometry) and
    // rules out meshes with no usable second set at all. The per-fragment test
    // then covers what a mesh-wide answer cannot: a fragment whose interpolated
    // UV2.x is zero has nothing to address with, whatever the rest of the mesh
    // does. Faces are exactly that -- the eyelash and eyebrow mesh carries
    // UV2 = (0, something) throughout, so it has to fall back to UV1 or it
    // samples an empty column and disappears.
    //
    // This reads the alpha from the normal map directly. It used to come from
    // the baked diffuse's alpha channel, which the bake had copied out of this
    // very texture.
    vec2 alphaUV = (charParams.flags.x > 0.5) ? fs_UV2_VS : fs_UV_VS;
    float outAlpha = texture(sampler2D(tex_Normal, SharedSampler), alphaUV).a;
    // No alpha multiplier here. Unlike the skin and tattoo branches, the hair
    // mapper applies none -- it takes normal.Alpha through the translucency
    // test alone.
    if (charParams.misc.y < 0.5) outAlpha = (outAlpha < 1.0) ? 0.0 : 1.0;

#ifdef HAIR_CORE
    if (outAlpha < CORE_ALPHA_THRESHOLD) discard;

    // Parts of these hair meshes carry the same card twice with opposite
    // winding. Back-face culling used to pick one of each pair; drawing
    // double-sided sends both to the depth test at identical depth, and which
    // one wins comes down to rasterisation order and float noise -- it settles
    // when nothing moves and flickers the moment the camera or an animation
    // does.
    //
    // Nudging back faces fractionally further away breaks the tie the same way
    // every frame, so the front face wins wherever a pair exists and the back
    // face still draws wherever it is the only card there. This costs early-Z
    // for the hair core pass, which is a few thousand fragments.
    gl_FragDepth = gl_FragCoord.z + (gl_FrontFacing ? 0.0 : BACKFACE_DEPTH_NUDGE);
#endif
#ifdef OIT_PASS
    if (outAlpha >= CORE_ALPHA_THRESHOLD) discard;  // already drawn by the core pass
    if (outAlpha < 0.003) discard;                  // nothing worth accumulating
#endif

    // --- Hair colour, from the player's palette (ModelTexture's Hair branch) ---
    float bonusInfluence = normalSample.b;
    float lightInfluence = maskSample.a * maskSample.a;

    vec3 hairColor  = palette.colors[1].rgb;
    int  bonusRole  = int(charParams.roles.x + 0.5);
    vec3 bonusColor = (bonusRole <= 0) ? hairColor
                                       : palette.colors[clamp(bonusRole - 1, 0, 5)].rgb;

    vec3 baseColor = mix(hairColor, bonusColor, bonusInfluence);
    baseColor *= charParams.diffuseMul.rgb;
    baseColor *= lightInfluence;

    // The mapper's second occlusion multiply and its specular reshaping both sit
    // inside `if (!GeneratePbrMaps)`, and this app bakes with pbrMaps = true, so
    // neither runs. Specular is the raw mask channel.
    vec3  specColorMap  = vec3(maskSample.r);
    float roughCombined = clamp(maskSample.g, 0.0, 1.0);
    vec3  emissive      = charParams.emissiveMul.rgb;

    // --- Shading (unchanged; only its inputs moved to the live path) ---
    vec3 N = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);
    T = normalize(T - N * dot(N, T));
    mat3 TBN = mat3(T, B, N);
    vec3 n_ts = vec3(normalSample.xy * 2.0 - 1.0,
                     sqrt(max(1.0 - dot(normalSample.xy * 2.0 - 1.0,
                                        normalSample.xy * 2.0 - 1.0), 0.0)));
    N = normalize(TBN * n_ts);

    vec3 V = normalize(-fs_Position_VS);
    vec3 L = LIGHT_VECTOR_TO_SOURCE;
    vec3 H = normalize(L + V);
    // Two-sided lighting. Hair draws with culling off, so a card can be seen
    // from either side, and its normal only describes one of them.
    //
    // Flipping the normal on back faces is the obvious fix and the wrong one:
    // gl_FrontFacing is constant per primitive, so on a curved shell -- where
    // neighbouring triangles face opposite ways -- it makes shading jump at
    // every triangle edge and the hair breaks into hard-edged patches. Taking
    // the magnitude instead lights both sides identically and stays continuous
    // straight across the facing boundary.
    float NdotL = abs(dot(N,L));
    float NdotH = abs(dot(N,H));

    float roughHair     = max(roughCombined, 0.60);
    float shininessHair = mix(64.0, 128.0, clamp(1.0 - roughHair, 0.0, 1.0));
    float specBP        = pow(NdotH, shininessHair);
    vec3  specularTerm  = specBP * specColorMap * 0.02;

    vec3 diffuseTerm = NdotL * baseColor;
    vec3 ambient     = AMBIENT_LIGHT_COLOR * baseColor;

    vec3 lightingLinear = ambient + (diffuseTerm * LIGHT_COLOR) + (specularTerm * LIGHT_COLOR) + emissive;

    // Tone map + gamma (identical to the standard shader). The accumulation
    // deliberately happens on the encoded color: every pass in this renderer
    // blends in gamma space on a UNorm target, and mixing spaces would make
    // the composited fringes visibly darker than the core they extend.
    float maxWhite = 2.5;
    vec3 conv = lightingLinear * (1.0 + (lightingLinear / vec3(maxWhite * maxWhite)));
    vec3 toneMapped = conv / (1.0 + lightingLinear);
    bvec3 cutoff = lessThan(toneMapped, vec3(0.0031308));
    vec3 higher = vec3(1.055) * pow(toneMapped, vec3(1.0/2.4)) - vec3(0.055);
    vec3 lower  = toneMapped * vec3(12.92);
    vec3 finalSRGB = mix(higher, lower, cutoff);

#ifdef HAIR_CORE
    fsout_Color = vec4(finalSRGB, 1.0);
#endif
#ifdef OIT_PASS
    // Depth-based weight (McGuire & Bavoil eq. 10 variant). Nearer fragments
    // and more opaque fragments dominate the average; gl_FragCoord.z is [0,1].
    float w = clamp(
        pow(min(1.0, outAlpha * 10.0) + 0.01, 3.0) * 1e8 *
        pow(1.0 - gl_FragCoord.z * 0.9, 3.0),
        1e-2, 3e3);

    fsout_Accum = vec4(finalSRGB * outAlpha, outAlpha) * w;
    fsout_Revealage = outAlpha;
#endif
}
