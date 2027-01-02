#version 450

// The character-colour material families that are surfaces: skin and iris.
// These have no colorset; their colours are the player's, arriving as one
// shared palette buffer, so changing skin, hair or eye colour is a write to
// that buffer and nothing rebuilds. (Hair is hair.frag. Markings -- tattoos,
// scars, war paint -- are not a surface at all: marking.frag draws them and
// this shader mixes them into the skin's colour.)
//
// Each family is the game's own shader pack carried across. The first half of
// main() works out what the pack's G-buffer pass writes; the light pass turns
// that into light (lighting.glsl, shared with every other surface); and the end
// of main() composes it the way the pack's second pass does.
//
// Which family runs is fixed at pipeline creation, as in character_live.frag.

layout(constant_id = 0) const int SHADER_PACK = 2;

const int PACK_IRIS   = 1;
const int PACK_SKIN   = 2;

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
// skin.shpk tiles its detail against UV2, not UV1
layout(location = 2) in vec2 fs_UV2_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;
// Iris selects between the left and right eye colour with COLOR.xy
layout(location = 6) in vec4 fs_Color_VS;

#include "scene.glsl"
#include "lighting.glsl"
#include "scenelight.glsl"
#include "charparams.glsl"

// The shader is compiled twice. As it stands it draws the surface. With
// SSS_LIGHT it runs first, into a target of its own, and writes only the
// diffuse light on the surface: that is what the game blurs to make skin soft
// (sssblur.frag), and the surface reads the blurred light back when it is
// drawn.
#ifdef SSS_LIGHT
// rgb: diffuse light; a: the shader type id plus one
layout(location = 0) out vec4 fsout_Light;
// r: how far from the eye, in metres
layout(location = 1) out vec4 fsout_Depth;
#else
// What the eyelid shadow pass left for this frame (occlusion.frag): x and y
// the two factors, and the depth they were drawn at. Cleared to one and to the
// far plane, so a pixel no shadow touched reads as no change.
layout(set = 4, binding = 0) uniform texture2D tex_Occlusion;
layout(set = 4, binding = 1) uniform texture2D tex_OcclusionDepth;
layout(set = 4, binding = 2) uniform sampler OcclusionSampler;
// And what the marking pass left (marking.frag): a marking's albedo and how
// much of the skin's it replaces, and how far from the eye it was drawn.
// Cleared to nothing.
layout(set = 4, binding = 3) uniform texture2D tex_Marking;
layout(set = 4, binding = 4) uniform texture2D tex_MarkingDepth;

// The scattered light, as the first compilation of this shader wrote it and
// the blur left it
layout(set = 5, binding = 0) uniform texture2D tex_SssLight;
layout(set = 5, binding = 1) uniform texture2D tex_SssDepth;
layout(set = 5, binding = 2) uniform sampler SssSampler;

layout(location = 0) out vec4 fsout_Color;
#endif


// The eye's catchlight is a sphere map scaled by a value the client sets per
// character with its camera light (g_InstanceParameter.m_CameraLight.m_Rim.w).
// Like the light's own colours it is the scene's to choose, not the
// material's, and is set here by eye.
const float EYE_CATCHLIGHT   = 0.5;


// Soft light, which is how skin composes roughness against the tile orb --
// the same construction character.shpk uses.
float softLight(float base, float top){
    return (top <= 0.5)
    ? 2.0 * base * top + base * base * (1.0 - 2.0 * top)
    : 2.0 * base * (1.0 - top) + sqrt(base) * (2.0 * top - 1.0);
}


vec4 roleColor(float role){
    int r = int(role + 0.5);
    return (r <= 0) ? vec4(1.0) : palette.colors[clamp(r - 1, 0, 5)];
}

void main(){
    // The game's view-space basis, normalized and NOT orthogonalized. Iris uses
    // it before its texture samples, because the UV it reads the diffuse at
    // depends on the geometric normal.
    vec3 Ng = normalize(fs_Normal_VS);
    vec3 Tg = normalize(fs_Tangent_VS);
    vec3 Bg = normalize(fs_BiTangent_VS);
    vec3 V  = normalize(-fs_Position_VS);

    // Every pack but iris reads all three maps at the mesh UV. Iris warps them,
    // and reads its diffuse through a refraction offset that needs the mask
    // first, so the samples are staged rather than taken together.
    vec2 normalUV  = fs_UV_VS;
    vec2 maskUV    = fs_UV_VS;
    vec2 diffuseUV = fs_UV_VS;

    // Skin's tile detail, shared with the normal construction below. Neutral
    // defaults mean every other pack falls through it unchanged.
    vec3  skinTileNormal = vec3(0.0, 0.0, 1.0);
    float skinTileAlbedo = 1.0;

    // Iris state shared between the UV warp and the shading below
    vec2  irisXY     = vec2(0.0);   // iris-relative, radius 1 at the rim
    float ringRadius = 0.0;         // radius in UV units, for the limbal ring
    bool  insideIris = false;

    if (SHADER_PACK == PACK_IRIS){
        // --- Pupil dilation, transliterated from iris.shpk pixel shader 6 ---
        //
        // m_IrisParam[eye] is an INSTANCE parameter the game animates -- pupils
        // widen and narrow with scene brightness. A previewer has no such
        // animation, and (1,1,1) is the identity: every branch below reduces to
        // the plain UV, which is worth knowing because it makes a regression
        // here immediately separable from the shading that follows.
        //
        //   r0.zw = dir * irisParam.xy / irisSize
        //   r0.xy = (uv - 0.5) * irisParam.xy / irisSize
        //   inside : pow(r, irisParam.z) * normalize * irisSize
        //   outside: ((r - 1) * 0.5 / |dirHalf| + irisSize) * normalize
        vec3  irisParam = vec3(1.0);
        float irisSize  = charParams.irisA.x;

        vec2  c    = fs_UV_VS - 0.5;
        vec2  dir  = c / max(length(c), 0.00001);
        vec2  s    = irisParam.xy / irisSize;
        vec2  cS   = c * s;
        float r    = length(cS);
        vec2  nDir = cS / max(r, 0.00001);

        float outer = (r - 1.0) * 0.5 / max(length(dir * s * 0.5), 0.00001) + irisSize;
        insideIris  = r < 1.0;
        vec2 warped = insideIris ? (pow(r, irisParam.z) * nDir * irisSize)
        : (outer * nDir);

        // The normal is read at the UNwarped position scaled by the iris param,
        // not at the dilated one -- the cornea surface does not move when the
        // pupil does. Its radius is also what the limbal ring is measured in.
        vec2 ringVec = cS * irisSize;
        normalUV   = ringVec + 0.5;
        ringRadius = length(ringVec);

        maskUV    = warped + 0.5;
        diffuseUV = maskUV;
        irisXY    = warped / irisSize;
    }

    float lodBias = charParams.hairParams.w;
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), normalUV, lodBias);
    vec4 maskSample   = texture(sampler2D(tex_Mask,   SharedSampler), maskUV,   lodBias);

    if (SHADER_PACK == PACK_IRIS){
        // --- Cornea refraction, the parallax that gives the eye depth ---
        //
        // The game refracts the view direction through the GEOMETRIC normal at
        // eta = 0.750180 = 1/1.333 -- water, which is what the front of an eye
        // is -- and walks the refracted ray to displace the iris lookup:
        //
        //   mad r0.z, -r4.z, r4.z, l(1.0)
        //   mad r0.z, -r0.z, l(0.562770), l(1.000000)      1 - eta^2(1 - N.z^2)
        //   mad r0.w, r4.z, l(-0.750180), r0.w
        //   mad r4.xyz, -r0.wwww, r4.xyzx, l(0,0,-0.750180,0)
        //
        // That is refract() with an incident of (0,0,-1), which only makes
        // sense in view space -- and confirms the basis these varyings carry.
        const float ETA = 0.750180;
        float k = 1.0 - ETA * ETA * (1.0 - Ng.z * Ng.z);
        vec3 refracted = vec3(0.0);
        if (k >= 0.0){
            refracted = vec3(0.0, 0.0, -ETA) - (sqrt(k) - ETA * Ng.z) * Ng;
        }

        // Depth is the mask's blue channel faded out toward the rim, scaled by
        // how obliquely the eye is being viewed, then divided by how much of
        // the refracted ray points into the surface.
        // The game normalizes this with a bare rsq, which is inf where the
        // tangent frame has no z extent at all. On a sphere that is a single
        // point rather than a region, but a NaN here would paint a fragment
        // black, so the reciprocal is floored instead.
        vec2  edgeVec = vec2(-Tg.z, Bg.z);
        vec2  edgeDir = edgeVec / max(length(edgeVec), 0.00001);
        float edge    = 1.0 - clamp(dot(edgeDir, irisXY), 0.0, 1.0);
        float depth   = maskSample.b * (1.0 - dot(irisXY, irisXY));
        float amount  = edge * depth * 0.1 / max(dot(refracted, -V), 0.00001);

        vec3 off = refracted * amount;
        vec2 shifted = irisXY + vec2(dot(Tg, off), dot(-Bg, off)) / charParams.irisA.x;

        //   mad_sat r1.xy, r1.xy, l(0.5), l(0.5)
        //   add/mul/mad back into UV space -- the saturate is a rim guard
        vec2 uvR = clamp(shifted * 0.5 + 0.5, 0.0, 1.0);
        uvR = (uvR - 0.5) * charParams.irisA.x * 2.0 + 0.5;
        if (insideIris) diffuseUV = uvR;
    }

    vec4 diffuseSample = vec4(1.0);
    if (charParams.misc.z > 0.5){
        diffuseSample = texture(sampler2D(tex_Diffuse, SharedSampler), diffuseUV, lodBias);
    }

    // What the pack's G-buffer pass writes, gathered as it is worked out
    vec3  diffuse      = diffuseSample.rgb;     // o2: albedo
    float alpha        = diffuseSample.a;
    float specularMask = 0.0;                   // o1.x
    float roughness    = 0.0;                   // o1.y
    float thirdChannel = 0.0;                   // o1.z
    int   typeId       = 0;                     // o0.w, less 32
    // The eye's own glow, which its second pass adds
    vec3  glow         = vec3(0.0);

    // ===== SKIN =====
    if (SHADER_PACK == PACK_SKIN){
        //   ftoi r0.x, cb0[2].w ; iadd r0.x, l(32), r0.x      g_ShaderID
        typeId = int(charParams.misc.w + 0.5);

        // Transliterated from skin.shpk. cb5 is g_CustomizeParameter, so
        // cb5[0].xyz is the skin colour and cb5[1].xyz the lip colour:
        //
        //   sample_b r4.xyz, v2.xyxx, t1 (diffuse)
        //   mul  r4.xyz, r4.xyzx, r4.xyzx           diffuse SQUARED
        //   add  r7.xyzw, cb5[0].wxyz, l(-1,...)
        //   mad  r7.xyz, r5.zzzz, r7.yzwy, l(1,1,1) 1 + normal.b * (skin - 1)
        //   mul  r0.xyz, r7.xyzx, r4.xyzx
        //   mul  r3.w, r5.w, cb5[1].w               normal.a * lip strength
        //   mad  r0.xyz, r3.wwww, ..., r0.xyzx      lerp toward lip colour
        //   mul  r2.xyz, cb0[0].xyzx, cb0[0].xyzx   g_DiffuseColor squared
        //
        // The square on the diffuse is the piece that was missing: the texture
        // is sRGB and the game linearises it before anything else touches it.
        diffuse = diffuse * diffuse;

        // skin.shpk is three shaders, picked by the material's shader key
        // 0x380CAED0, and what is written here is the face's (0xF5673524, or
        // no key). A Hrothgar's skin (0x57FF3B64) differs from it in three
        // places and every race's body and the Au Ra tail (0x2BDB45F1) in
        // three others, each marked below. Which pixel shader each key
        // reaches was read from the package's node table: face 72, body 78,
        // Hrothgar 82, in their first render context.
        bool furred = charParams.roles.w > 0.5;
        bool body   = charParams.flags.z > 0.5;

        float skinInfluence = normalSample.b;
        if (!furred) diffuse *= mix(vec3(1.0), palette.colors[0].rgb, skinInfluence);

        float bonusInfluence = normalSample.a;

        // The lip term is normal.a scaled by the lip colour's OWN alpha, and it
        // does more than tint: it also smooths. Both uses take the same value.
        //
        //   mul r3.w, r5.w, cb5[1].w                normal.a * m_LipColor.w
        //   add r0.z, cb0[3].w, l(-1.000000)
        //   mad r0.z, r3.w, r0.z, l(1.000000)       mix(1, cb0[3].w, that)
        //   mul r0.z, r0.z, r3.y                    * mask.g
        //
        // Only the face has lips. Fur's roughness and the body's are the
        // mask's green as it stands (`sqrt r0.w, r3.y` in the body shader,
        // where the face has the three lines above), and neither touches the
        // lip colour. The normal map's alpha is one all over a body, so taking
        // the face's line there made every body a lip: smoothed to seven
        // tenths of its roughness, and much shinier than the face above it.
        float lipTerm = (charParams.roles.y > 0.5)
        ? bonusInfluence * roleColor(charParams.roles.x).a
        : 0.0;

        // Specular is the mask's red modulated by VERTEX COLOUR BLUE, which was
        // going nowhere:
        //
        //   mul r0.x, r3.x, v1.z
        //   dp3 o1.x, r0.xxxx, l(0.298910, 0.586610, 0.114480, 0.000000)
        //
        // (The tile orb's alpha multiplies in here too; that arrives with the
        // tile path.)
        // --- Tile detail, transliterated from skin.shpk ---
        //
        // The framework's bake had no tile evaluation at all, which is why skin
        // has never had micro detail. The game tiles against UV2:
        //
        //   min      r0.w, cb0[7].y, cb0[7].x
        //   mul      r0.w, r0.w, l(0.007812)         / 128
        //   log/max/add cb0[19].x                    LOD from the scale alone
        //   round_z  r2.z, cb0[10].z                 layer index
        //   mul      r2.xy, v2.zwzz, cb0[7].xyxx     tileUV = UV2 * scale
        //   sample_b r3.xy, r2.xyzx, t6, s2, r0.w
        //   sample_b r2.xyzw, r2.xyzx, t5, s2, r0.w
        //   add      r2.xyzw, r2.xyzw, l(-1, -0.5, -1, -1)
        //
        // Fur and the body tile against the FIRST set:
        //
        //   mul      r4.xy, v2.xyxx, cb0[7].xyxx     (Hrothgar)
        //   mul      r1.xy, v2.xyxx, cb0[7].xyxx     (body)
        vec2  tileScale = charParams.tileA.xy;
        vec2  tileSet   = (furred || body) ? fs_UV_VS : fs_UV2_VS;
        vec2  tileUV    = tileSet * tileScale;
        float tileLayer = clamp(trunc(charParams.tileB.x), 0.0, 63.0);

        // The LOD comes from the tiling scale, not the fragment footprint. As
        // in the gear shader, the game then lets the hardware supply the base
        // LOD; scaling stable derivatives by 2^bias applies the same bias
        // without differencing a UV that jumps at material boundaries.
        float tileBias = max(log2(min(tileScale.x, tileScale.y) * 0.0078125), 0.0)
        + charParams.tileB.z;
        float tGrow = exp2(tileBias);
        vec2  tdx = dFdx(tileSet) * tileScale * tGrow;
        vec2  tdy = dFdy(tileSet) * tileScale * tGrow;

        vec2 tileN = textureGrad(sampler2DArray(tex_TileNorm, SharedSampler),
                vec3(tileUV, tileLayer), tdx, tdy).xy - 0.5;
        vec4 tileOrb = textureGrad(sampler2DArray(tex_TileOrb, SharedSampler),
                vec3(tileUV, tileLayer), tdx, tdy);

        // Strength is the normal's blue -- the same channel that drives the skin
        // colour blend -- scaled by a constant and by vertex alpha:
        //
        //   mul r1.w, r5.z, cb0[10].w
        //   mul r1.w, r1.w, v1.w
        //
        // On fur the vertex alpha counts only where the mask's blue is short
        // of one -- where there is fur to have a grain:
        //
        //   ge r0.w, <mask.b>, l(1.0) ; movc r0.w, r0.w, l(0), v1.w
        //
        // On the body the normal map's alpha scales it as well:
        //
        //   mul r2.z, <normal.a>, v1.w ; mul r2.w, <normal.b>, cb0[10].w
        float tileReach = (furred && maskSample.b >= 1.0) ? 0.0 : fs_Color_VS.a;
        if (body) tileReach *= normalSample.a;
        float tileStrength =
        clamp(skinInfluence * charParams.tileB.y * tileReach, 0.0, 1.0);

        tileOrb = mix(vec4(1.0, 0.5, 1.0, 1.0), tileOrb, tileStrength);

        // xy scaled by the strength after z is derived against 0.25, so zero
        // strength yields a flat detail normal and the blend is a no-op
        float tnz = sqrt(max(0.25 - dot(tileN, tileN), 0.000001));
        skinTileNormal = normalize(vec3(tileN * tileStrength, tnz));

        // Skin multiplies albedo by the orb's B and specular by its A, the same
        // pair character.shpk uses. The albedo term is applied after the lip
        // and fur blends, which is where the game puts it.
        skinTileAlbedo = tileOrb.b;

        specularMask = maskSample.r * fs_Color_VS.b * tileOrb.a;

        // The third channel is the mask's blue: how thick the skin is to light
        // coming from behind. A furred type thins it further by the tile.
        //
        //   add  r0.y, -r3.z, l(1.0) ; mad r0.y, -r0.y, r2.x, l(1.0)
        //   movc o1.z, <FurLength above zero>, r0.y, r3.z
        thirdChannel = (shaderType(typeId).furLength > 0.0)
        ? 1.0 - (1.0 - maskSample.b) * tileOrb.r
        : maskSample.b;
        roughness = softLight(
                clamp(maskSample.g * mix(1.0, charParams.flags.y, lipTerm), 0.0, 1.0),
                tileOrb.g);

        vec4 bonus = roleColor(charParams.roles.x);
        if (charParams.roles.x > 0.5){
            if (charParams.roles.y > 0.5){
                // Blend mode: lips. The game scales the influence by the bonus
                // colour's own alpha, which is cb5[1].w.
                diffuse = mix(diffuse, bonus.rgb, lipTerm);
            } else {
                // Hrothgar fur. The coat's colour runs from the hair colour
                // to the highlight colour by the mask's alpha, and it is a
                // TINT on the diffuse texture, as the skin colour is -- taken
                // up by the normal map's alpha and then given way to the skin
                // colour by its blue:
                //
                //   add r0.xyz, -cb5[2].xyzx, cb5[3].xyzx
                //   mad r0.xyz, <mask.a>, r0.xyzx, cb5[2].xyzx     hair -> highlight
                //   mad r0.xyz, <normal.a>, r0 - 1, l(1, 1, 1, 0)  1 -> that
                //   mad r0.xyz, <normal.b>, cb5[0] - r0, r0        -> skin
                //   mul r0.xyz, r0.xyzx, <diffuse squared>
                //
                // What stood here replaced the texture with four tenths of
                // the coat colour wherever the alpha outran the blue, which
                // was the framework's guess at this and kept none of the
                // texture's markings.
                vec3 coat = bonus.rgb;
                if (charParams.roles.z > 0.5){
                    coat = mix(coat, roleColor(charParams.roles.z).rgb, maskSample.a);
                }
                vec3 tint = mix(vec3(1.0), coat, bonusInfluence);
                diffuse *= mix(tint, palette.colors[0].rgb, skinInfluence);
            }
        }

        // The roughness and metalness reshaping of specular that the mapper does
        // here lives inside `if (!GeneratePbrMaps)`, and the app bakes with
        // pbrMaps = true (GetTextures calls GetModelMaps(mat, true, colors)).
        // So specular stays the raw mask, and the metalness merge never runs.

        //   mul r2.xyw, r2.zzzz, r0.xyxz    albedo *= orb.B, after the blends
        diffuse *= skinTileAlbedo;

        // Face paint, straight after, and before the material's own colour:
        //
        //   mad r3.x, cb5[2].w, v2.z, cb5[3].w      u = scale * uv2.x + offset
        //   mov r3.y, v2.w
        //   sample r0.w, r3.xyxx, t4.yzwx, s1       the paint's red
        //   mul r0.w, r0.w, cb4[0].w                * g_DecalColor.a
        //   mad r0.xyz, r0.wwww, r0.xyzx, r2.xywx   albedo -> g_DecalColor.rgb
        //
        // Parts that are not meant to take paint park their second UV set at
        // (-1, 2), well off the texture; reading nothing outside it keeps the
        // wrapping sampler from finding paint there.
        vec2 paintUV = vec2(palette.colors[8].x * fs_UV2_VS.x + palette.colors[8].y, fs_UV2_VS.y);
        if (all(greaterThanEqual(paintUV, vec2(0.0))) && all(lessThanEqual(paintUV, vec2(1.0)))){
            float paint = texture(sampler2D(tex_Decal, SharedSampler), paintUV).r * palette.colors[7].a;
            diffuse = mix(diffuse, palette.colors[7].rgb, clamp(paint, 0.0, 1.0));
        }

        // g_DiffuseColor, already squared when the constant was read
        diffuse *= charParams.diffuseMul.rgb;

        alpha = clamp(alpha * charParams.misc.x, 0.0, 1.0);
        if (charParams.misc.y < 0.5) alpha = (alpha < 1.0) ? 0.0 : 1.0;
        // Hrothgar skin is always opaque; its fur mask would otherwise cut holes
        if (charParams.roles.w > 0.5) alpha = 1.0;
        // Cut out, not drawn at nothing: a fragment left in would still hide
        // whatever is behind it
        if (alpha <= 0.0) discard;
    }
    // ===== IRIS =====
    // Transliterated from iris.shpk pixel shader 6 -- the G-buffer shader this
    // pack's materials resolve to. mt_c0101f0001_iri_a declares one shader key,
    // 0x63030C80 = EFDEA8F6; constraining node slot 13 to it leaves 16
    // candidates (6 7 9 10 22 23 25 26 ...), which are the same algorithm
    // compiled for four render contexts times the two G-buffer passes.
    else if (SHADER_PACK == PACK_IRIS){
        // The diffuse is sRGB and the game linearises it by hand, exactly as
        // skin does. The texture is uploaded raw so the hardware does not do it
        // a second time -- see LinearizeDiffuseInShader.
        diffuse = diffuse * diffuse;

        // Left and right eye colours, chosen per vertex. The game keeps them
        // apart as m_LeftColor / m_RightColor and the eye mesh carries the
        // selector in COLOR.xy -- measured: exactly two values on the mesh,
        // (1,0,0) and (0,1,0). The same attribute also indexes m_IrisParam.
        // With heterochromia off both slots hold the same colour and the blend
        // collapses to it.
        vec4 leftColor  = palette.colors[3];
        vec4 rightColor = palette.colors[6];

        //   add r1.x, -cb4[4].w, cb4[5].w
        //   mad r1.x, cb0[13].y, r1.x, cb4[4].w
        //   mul r3.w, r1.x, v1.y
        //   mul r3.xyz, v1.yyyy, cb4[5].xyzx
        //   mad r3.xyzw, cb4[4].xyzw, v1.xxxx, r3.xyzw
        float ringAlphaR = mix(leftColor.a, rightColor.a, charParams.irisRing.w);
        vec3  eyeRGB     = leftColor.rgb * fs_Color_VS.x + rightColor.rgb * fs_Color_VS.y;
        float ringAlpha  = leftColor.a * fs_Color_VS.x + ringAlphaR * fs_Color_VS.y;

        // m_OptionColor0 -- the ring's colour, and the target of the mask.r
        // blend below. charactertattoo.shpk reads the same slot for its
        // markings, so this is one colour in the game rather than two.
        vec3 optionColor = palette.colors[5].rgb;

        //   mul r0.w, r2.x, cb0[13].w        mask.r * option influence
        //   add/mad r1.xyw                   lerp(eye, option, that)
        vec3 irisRGB = mix(eyeRGB, optionColor, maskSample.r * charParams.irisA.w);

        // The sclera is the material's own colour constant, tinted toward the
        // player's skin colour by how bright that skin is:
        //
        //   dp3 r0.w, cb4[0].xyzx, l(0.298910, 0.586610, 0.114480, 0)
        //   add r2.x, -cb0[8].z, cb0[8].w
        //   mad r0.w, r0.w, r2.x, cb0[8].z
        //   mad r2.xyw, r0.wwww, cb4[0].xyz - 1, l(1,1,0,1)
        //   mul r3.xyz, cb0[2].xyzx, cb0[2].xyzx      the constant, SQUARED
        const vec3 LUMA = vec3(0.298910, 0.586610, 0.114480);
        float skinLum  = dot(palette.colors[0].rgb, LUMA);
        float tintT    = mix(charParams.irisB.z, charParams.irisB.w, skinLum);
        vec3  skinTint = mix(vec3(1.0), palette.colors[0].rgb, tintT);
        vec3  sclera   = charParams.secondary.rgb * skinTint;

        // mask.b is the iris/sclera mask -- the same channel the refraction
        // above reads as depth
        vec3 blended = mix(sclera, irisRGB, maskSample.b);
        vec3 albedo  = diffuse * blended;

        // --- Limbal ring ---
        //
        // A soft annulus at the outer edge of the iris. Its colour is the
        // material's override constant where that is set, and m_OptionColor0
        // where it is not:
        //
        //   dp3 r0.w, cb0[5].xyzx, l(1,1,1,0)
        //   lt  r0.w, l(0.000000), r0.w
        //   mad r3.xyz, r0.wwww, cb0[5]^2 - cb4[6], cb4[6].xyzx
        float overrideSet = (dot(charParams.irisRing.rgb, vec3(1.0)) > 0.0) ? 1.0 : 0.0;
        vec3  ringColor   = mix(optionColor, charParams.irisRing.rgb, overrideSet);

        float ringCentre = (charParams.irisA.y + charParams.irisA.z) * 0.5;
        float ringHalf   = (charParams.irisA.z - charParams.irisA.y) * 0.5;
        vec2  soft       = charParams.irisB.xy + 0.000001;
        float d          = ringRadius - ringCentre;
        float band = (d < 0.0) ? clamp((d + ringHalf + soft.x) / soft.x, 0.0, 1.0)
        : clamp((ringHalf + soft.y - d) / soft.y, 0.0, 1.0);

        //   mad r0.w, r0.w, 1 - band^2, band^2
        //   mul r0.w, r0.w, max(overrideSet, ringAlpha)
        //   mul r0.w, band^2, r0.w
        //
        // So the ring's strength is the eye colour's ALPHA, which is what that
        // channel means in m_LeftColor / m_RightColor. This app has no limbal
        // ring data, so toPalette holds that alpha at zero and the ring is off;
        // the machinery is here for when it is not.
        float band2   = band * band;
        float ringMix = mix(band2, 1.0, overrideSet) * max(overrideSet, ringAlpha) * band2;

        // The G-buffer stores sqrt(albedo) and the lighting pass squares it
        // back; a forward path keeps the value.
        diffuse = mix(albedo, ringColor, ringMix);

        // g_DiffuseColor is not read by this shader at all -- unlike skin and
        // hair, which both multiply by it. The multiply that used to be here
        // came from the framework's mapper, not from the game's shader.
        //
        // Nor is there an emissive term: mask.r drives the option-colour blend
        // above, and this material's emissive constant is zero regardless.

        // The game writes mask.g as the G-buffer's roughness. The lighting
        // branch below already consumes roughness and was being handed 0.
        // The game writes mask.g as the G-buffer's roughness, and
        // luminance(cb0[1].xyz) as its specular -- a MATERIAL constant, where
        // this shader had the framework's hardcoded EYE_SPECULAR. For
        // mt_c0101f0001_iri_a that constant is 0.8 against the old 0.2, so the
        // eye highlight gains real strength. The lighting branch's eye F0 curve
        // was fitted against the old value and is a candidate for retuning when
        // the lighting work happens; the material value itself is not in doubt.
        //
        //   dp3 o1.x, cb0[1].xyzx, l(0.298910, 0.586610, 0.114480, 0.000000)
        //   mov o1.y, r2.y                                   mask.g
        roughness    = maskSample.g;
        specularMask = charParams.secondary.a;
        alpha        = 1.0;

        // The third channel is a material constant, and the type a fixed 47:
        //
        //   mov o0.w, l(0.184314)
        //   mov o1.z, cb0[13].z
        thirdChannel = charParams.sheen.w;
        typeId       = 15;

        // --- The glow, from iris.shpk's second pass ---
        //
        // The material's emissive colour where the mask's red says, carried
        // toward the option colour by a constant, and then toward the limbal
        // ring's colour wherever the ring is:
        //
        //   mul r2.xyz, cb0[3].xyzx, cb0[3].xyzx ; mul r2.xyz, <mask.r>, r2.xyzx
        //   mul r3.xyz, <mask.r>, <option colour>
        //   mad r3.xyz, r3.xyzx, cb0[14].yyyy, -r2.xyzx
        //   mad r2.xyz, cb0[14].xxxx, r3.xyzx, r2.xyzx
        //   mad r1.xyz, <ring colour>, cb0[13].xxxx, -r2.xyzx
        //   mad r0.yzw, <ring>, r1.xxyz, r2.xxyz
        //
        // So a limbal ring is not only painted on the iris: it is a light.
        glow = charParams.emissiveMul.rgb * maskSample.r;
        glow = mix(glow, maskSample.r * optionColor * charParams.irisGlow.y, charParams.irisGlow.x);
        glow = mix(glow, ringColor * charParams.irisGlow.z, ringMix);
    }
    // --- TBN & normal ---
    vec3 N;
    if (SHADER_PACK == PACK_IRIS){
        // The game normalizes its three basis vectors and does NOT
        // orthogonalize them, and it reconstructs z against 0.25 rather than
        // 1.0 -- it subtracts 0.5 and leaves the half-length vector, exactly as
        // hair.shpk does. g_NormalScale then scales xy only, after z is derived
        // from the unscaled pair.
        //
        //   add  r0.zw, r0.zzzw, l(0, 0, -0.5, -0.5)
        //   dp2  r2.x, r0.zwzz, r0.zwzz
        //   mul  r3.xy, r0.zwzz, cb0[11].yyyy
        //   add  r0.z, -r2.x, l(0.250000)
        //   max  r0.z, r0.z, l(0.000001)
        //   sqrt r3.z, r0.z
        vec2  rawNXY = normalSample.xy - 0.5;
        float nz     = sqrt(max(0.25 - dot(rawNXY, rawNXY), 0.000001));
        vec3  n_ts   = normalize(vec3(rawNXY * charParams.hairParams.y, nz));
        N = normalize(mat3(Tg, Bg, Ng) * n_ts);
    } else {
        mat3 TBN = mat3(Tg, Bg, Ng);

        // Skin scales the normal's XY, and not by g_NormalScale the way hair
        // and iris do -- by the SKIN COLOUR'S ALPHA, faded in by vertex colour
        // red:
        //
        //   add r7.xyzw, cb5[0].wxyz, l(-1, -1, -1, -1)
        //   mad r1.w, v1.x, r7.x, l(1.000000)      mix(1, m_SkinColor.w, v.r)
        //   mul r6.xy, r1.wwww, r5.xyxx
        //
        // That alpha is muscle tone: the palette carries the Muscle Tone slider
        // there (BodyScaling.muscleDepth), and body meshes paint vertex red
        // over the torso and legs and leave the hands at zero.
        float nScale = (SHADER_PACK == PACK_SKIN)
        ? mix(1.0, palette.colors[0].a, fs_Color_VS.r)
        : 1.0;

        // The game subtracts 0.5 and derives z against 0.25; doubling first and
        // deriving against 1.0 gives the same vector twice as long, which
        // normalize removes. The scale must still be applied AFTER z, as here.
        vec2 nXY = normalSample.xy * 2.0 - 1.0;
        vec3 n_ts = normalize(vec3(nXY * nScale, sqrt(max(1.0 - dot(nXY, nXY), 0.0))));

        // Reoriented normal mapping against the tile detail, which skin.shpk
        // performs with the same construction gear uses:
        //
        //   mad r5.xyz, r6.xyzx, r1.wwww, l(0, 0, 1, 0)     t = baseN + (0,0,1)
        //   mul r4.xyz, r3.xyzx, l(-1, -1, 1, 0)            u = detail * (-1,-1,1)
        //   dp3/mul/div by t.z, subtract u
        //
        // A flat tile normal leaves this exactly equal to the base, so the
        // other packs pass through untouched.
        vec3 tsk = n_ts + vec3(0.0, 0.0, 1.0);
        vec3 usk = skinTileNormal * vec3(-1.0, -1.0, 1.0);
        n_ts = normalize(tsk * dot(tsk, usk) - usk * tsk.z);
        N = normalize(TBN * n_ts);
    }

    vec3 L = normalize(u_LightDirVS.xyz);

    // The eyelid's shadow. The game multiplies it into the G-buffer wherever
    // the shadow mesh passes the depth test, which is wherever it lies in
    // front of the surface already there -- so the same test, asked from the
    // surface's side. Its albedo factor is in the G-buffer's square-root
    // space; the highlight has a factor of its own, which every face sets to
    // one, and that is the point of doing it here and not as a darkening over
    // the finished picture: the eye goes dark under the lid and keeps its
    // catchlight.
    ivec2 pixel = ivec2(gl_FragCoord.xy);

    // How far from the eye this is, in metres. The model is drawn larger than
    // life, and the world-view matrix carries the scale.
    float metres = -fs_Position_VS.z / length(u_WorldView[0].xyz);

    #ifndef SSS_LIGHT
    // A marking over this surface -- a tattoo, a scar, war paint -- replaces
    // that much of its albedo and touches nothing else. The game blends it
    // into the G-buffer's albedo target, which holds square roots, so the mix
    // is made between the roots:
    //
    //   sqrt o2.xyz, <the marking's colour> ; mov o2.w, <its alpha>
    //
    // The marking's own mesh floats a millimetre off the face, and on some
    // faces sinks a little under it, so it belongs to this fragment if it was
    // drawn within a centimetre or so of it, either side.
    vec4 marking = texelFetch(sampler2D(tex_Marking, OcclusionSampler), pixel, 0);
    if (marking.a > 0.0
        && abs(texelFetch(sampler2D(tex_MarkingDepth, OcclusionSampler), pixel, 0).r - metres) < 0.015){
        vec3 root = mix(sqrt(max(diffuse, vec3(0.0))), marking.rgb, marking.a);
        diffuse = root * root;
    }

    if (texelFetch(sampler2D(tex_OcclusionDepth, OcclusionSampler), pixel, 0).r <= gl_FragCoord.z){
        vec2 shade = texelFetch(sampler2D(tex_Occlusion, OcclusionSampler), pixel, 0).xy;
        diffuse  *= shade.x * shade.x;
        specularMask *= shade.y;
    }
    #endif

    // --- The light pass ---
    ShaderType type = shaderType(typeId);

    LitSurface surface;
    surface.N         = N;
    surface.V         = V;
    surface.albedo    = diffuse;
    surface.specular  = specularMask;
    surface.roughness = clamp(roughness, 0.0, 1.0);
    surface.channelZ  = thirdChannel;
    surface.strand    = Ng;

    // The light pass: the app's light in a neutral mode, everything a
    // creator scene lights with otherwise (scenelight.glsl)
    LightBuffers light = sceneDirect(type, surface, fs_Position_VS, L);
    vec3 lightDiffuse  = light.diffuse;
    vec3 lightSpecular = light.specular;

    // --- The light that scatters under the surface ---
    #ifdef SSS_LIGHT
    if (!scattersUnderSurface(type)) discard;
    fsout_Light = vec4(lightDiffuse, float(typeId) + 1.0);
    fsout_Depth = vec4(metres, 0.0, 0.0, 1.0);
    #else
    // Where the type scatters, the diffuse light is not this fragment's own
    // but what the blur made of it and its neighbours'. The first pass drew
    // the nearest scattering surface at each pixel, so the answer is there
    // for this fragment only if it IS that surface -- the same type, at the
    // same distance.
    if (scattersUnderSurface(type)){
        vec4  scattered = texelFetch(sampler2D(tex_SssLight, SssSampler), pixel, 0);
        float drawnAt   = texelFetch(sampler2D(tex_SssDepth, SssSampler), pixel, 0).r;
        if (int(scattered.a + 0.5) - 1 == typeId && abs(drawnAt - metres) < 0.003){
            lightDiffuse = scattered.rgb;
        }
    }

    // The camera light comes in with the composite, over the scattered
    // light, and counts toward how much of a reflection is let through
    LightBuffers camera = cameraLight(type, surface, fs_Position_VS, SHADER_PACK == PACK_SKIN);
    lightDiffuse  += camera.diffuse;
    lightSpecular += camera.specular;

    float metalness = metalnessOf(type, thirdChannel);
    vec3  F0 = mix(vec3(0.04), diffuse, metalness);
    vec3  around = surroundings(F0, surface.roughness, N, V, lightDiffuse);
    vec3  ambientLight = sceneAmbient(N);

    // --- The composite, as each pack's second pass makes it ---
    vec3 lit = vec3(0.0);
    if (SHADER_PACK == PACK_SKIN){
        // The ambient is leaned a fifth of the way toward the skin's own
        // colour and brought back to the brightness it had, so what reaches a
        // shadow is tinted by the skin around it; skin then takes three
        // quarters of it, where gear takes six tenths.
        //
        //   mad r5.xyz, -<ambient>, 1, <albedo> ; mad r5.xyz, r5, l(0.2), <ambient>
        //   div r0.z, lum(<ambient>), lum(r5) ; mul r5.xyz, r0.zzzz, r5.xyzx
        //   movc r0.w, ..., l(0.85), l(0.75)
        //   mad r3.xyz, r5.xyzx, <that>, <diffuse light>
        vec3 ambient = mix(ambientLight, diffuse, 0.2);
        ambient *= luminance(ambientLight) / max(luminance(ambient), 0.0001);
        vec3 irradiance = ambient * AMBIENT_SKIN + lightDiffuse;

        // The sheen's strength is the material's constant times vertex blue
        //
        //   mul r0.w, v1.z, cb0[11].z
        vec3 sheen = sheenOf(diffuse,
                vec3(fs_Color_VS.b * charParams.sheen.x, charParams.sheen.yz), N, V);
        vec3 colour = (diffuse + sheen) * (1.0 - metalness);

        // Everything specular is scaled by the specular mask and by how light
        // the skin is: a dark skin keeps most of its highlight, a pale one
        // gets half as much again.
        //
        //   mad r1.x, lum(albedo), l(0.8), l(0.7)
        //   mul r0.x, r0.x, r1.x
        float shine = specularMask * (0.7 + 0.8 * luminance(diffuse));

        lit = irradiance * colour + (lightSpecular + around) * shine;
    } else {
        // g_DiffuseColor comes in here, in the second pass, and only on the
        // diffuse side:
        //
        //   mul r12.xyz, cb0[0].xyzx, cb0[0].xyzx ; mul r11.xyz, r11.xyzx, r12.xyzx
        vec3 colour = diffuse * charParams.diffuseMul.rgb * (1.0 - metalness);
        vec3 irradiance = ambientLight * AMBIENT_SKIN + lightDiffuse;

        // The catchlight. Over the highlight the light pass gives it, the eye
        // reflects a painted one -- a layer of the sphere map, looked up by
        // the normal -- brighter where the eye is lit and dimmer over the
        // white of the eye than over the iris:
        //
        //   sample_l r3.xyz, <N.xy, cb0[4].w>, t7 ; mul r3.xyz, r3.xyzx, r3.xyzx
        //   mul r3.xyz, r3.xyzx, cb4[3].wwww
        //   dp3_sat r2.w, <diffuse light>, luma ; mad r2.w, r2.w, l(1.1), l(0.7)
        //   mad r0.x, <mask.b>, l(0.6), l(0.4)
        vec3 catchlight = (charParams.specColor.w >= 0.0)
        ? sphereMap(N, charParams.specColor.w) : vec3(1.0);
        catchlight *= EYE_CATCHLIGHT
        * (0.7 + 1.1 * clamp(luminance(lightDiffuse), 0.0, 1.0))
        * (0.4 + 0.6 * maskSample.b);

        // The glow is brighter in a bright place -- up to ten times -- and is
        // never dimmer than the light already on the eye:
        //
        //   add r2.w, lum(<ambient>), l(-0.02) ; mul_sat l(3.571429)
        //   mad r2.w, r2.w, l(9.0), l(1.0)
        //   max r0.w, lum(<irradiance>), l(1.0)
        glow *= 1.0 + 9.0 * clamp((luminance(ambientLight) - 0.02) * 3.571429, 0.0, 1.0);
        glow *= max(luminance(irradiance), 1.0);

        // All specular light is scaled by g_SpecularColor, in full colour
        lit = irradiance * colour
        + (lightSpecular + around) * charParams.specColor.rgb
        + catchlight + glow;
    }

    // Premultiplied; the pipeline blends One / InvSrcAlpha. The scene holds
    // the square root of light and is tone mapped once, when it is resolved
    // (encoding.glsl, resolve.frag).
    fsout_Color = vec4(toScene(lit) * alpha, alpha);
    #endif
}
