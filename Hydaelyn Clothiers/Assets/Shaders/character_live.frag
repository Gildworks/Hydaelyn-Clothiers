#version 450

// Live colorset + tile material evaluation for Dawntrail character-family
// materials (gear). Instead of sampling pre-baked composite maps, this shader
// receives the game's own textures and colorset table and performs the same
// per-pixel evaluation the game does:
//
//   1. The index texture selects a colorset row pair (R) and blends within
//      the pair (G) — red is quantized in steps of 17, green is inverted.
//   2. The blended row supplies diffuse/specular/emissive colors, roughness,
//      metalness, and the tile material reference.
//   3. The tile material (a 64-layer array of micro-detail maps) is tiled
//      across the surface using the row's 2x2 UV transform, perturbing the
//      normal and modulating the colors.
//
// Row layout (32 half-floats), confirmed against Penumbra's ColorTableRow:
//   0-2 diffuse | 4-6 specular | 8-10 emissive | 12-14 sheen | 16 roughness
//   18 metalness | 19 anisotropy | 24 shader id | 25 tile index (x64)
//   26 tile alpha | 27 sphere map | 28-31 tile UV transform (UU UV VU VV)
//
// The game lights none of this here: character.shpk's opaque pass writes a
// G-buffer, and directionallighting.shpk plus the material's own composite pass
// light it afterwards. This shader does all three in one draw, with the app's
// single light and a stand-in for the zone's reflection probes.

layout(location = 0) in vec3 fs_Position_VS;
layout(location = 1) in vec2 fs_UV_VS;
layout(location = 3) in vec3 fs_Normal_VS;
layout(location = 4) in vec3 fs_Tangent_VS;
layout(location = 5) in vec3 fs_BiTangent_VS;
// character.shpk multiplies albedo by COLOR.g and specular by COLOR.b
layout(location = 6) in vec4 fs_Color_VS;

layout(set = 1, binding = 0) uniform texture2D tex_Diffuse;
layout(set = 1, binding = 1) uniform texture2D tex_Normal;      // xy: normal, b: opacity
layout(set = 1, binding = 2) uniform texture2D tex_Mask;        // r: spec mask, g: roughness, b: occlusion
layout(set = 1, binding = 3) uniform texture2D tex_Index;       // r: row pair, g: pair blend
layout(set = 1, binding = 4) uniform texture2DArray tex_TileNorm;
layout(set = 1, binding = 5) uniform texture2DArray tex_TileOrb;
layout(set = 1, binding = 6) uniform sampler SharedSampler;
layout(set = 1, binding = 7) uniform sampler IndexSampler;      // point: row indices must not be mip/blend filtered

layout(set = 1, binding = 8) uniform LiveParams {
    vec4 emissiveMul;   // rgb: emissive color constant (linearized)
// w: g_NormalScale 0xB5545FBB, applied to the base normal xy
    vec4 misc;          // x: alpha multiplier, y: allow translucency, z: has diffuse
// w: tile LOD bias 0x6421DD30 (cb0[19].x)
    vec4 misc2;         // x: occlusion floor 0xB61D7498 (cb0[16].y)
// y: characterglass.shpk's 0xAE4F649C (cb0[15].y), how
//    far the lit normal is pulled back to the mesh's
// z: 1 for characterlegacy.shpk in its compatibility
//    texture mode (diffuse texture + specular map)
// w: that mode's 0x15B70E35 (cb0[11].x)
    vec4 misc3;         // the packs that are seen through:
// x: which (THROUGH_ below), 0 for the rest
// y: edge-on density power 0xD62BF368 (cb0[14].z)
// z: edge-on density strength 0xD07A6A65 (cb0[14].w)
// w: vertex alpha blend 0xAD94E254 (cb0[15].x)
} liveParams;

// characterstockings.shpk: fabric over the wearer's own skin
const int THROUGH_SKIN  = 1;
// charactertransparency.shpk: the surface fades as a whole
const int THROUGH_BLEND = 2;
// characterglass.shpk: the scene behind, tinted. Compiled as its own variant
// (GLASS), because it reads that scene and no other gear material does.
const int THROUGH_GLASS = 3;

#ifdef GLASS
// The scene as it stood when the glass came to be drawn -- the game's
// g_SamplerFinalColor
layout(set = 3, binding = 0) uniform texture2D tex_Scene;
layout(set = 3, binding = 1) uniform sampler SceneSampler;
#endif

// 32 rows x 8 vec4s of colorset data
layout(set = 1, binding = 9) uniform ColorSetRows {
    vec4 rows[256];
} colorset;

layout(location = 0) out vec4 fsout_Color;

layout(set = 0, binding = 0) uniform TransformsBuffer {
    mat4 u_WorldViewProjection;
    mat4 u_WorldView;
// Direction FROM the surface TO the light, already in view space. The
// renderer decides what that means: held constant so the light rides with
// the camera, or a world direction rotated into view space every frame so
// it stays put while the camera orbits.
    vec4 u_LightDirVS;
};
const vec3 LIGHT_COLOR         = vec3(1.0, 0.947, 0.888);
const vec3 AMBIENT_LIGHT_COLOR = vec3(0.154, 0.203, 0.33);

// How bright highlights and reflections are against the surface under them is
// a LIGHTING choice, not a material one, and the game treats it that way: every
// light carries its own specular colour beside its diffuse one
// (g_LightParam.m_DiffuseColor / m_SpecularColor, the character camera light's
// m_CameraLight.m_DiffuseSpecular.xy), and every probe its own
// g_AmbientParam.reflectionScale. Those change per zone and per cutscene, so
// there is no one right value to copy; these are set by eye. Everything the
// material contributes stays the game's own numbers.
const vec3  LIGHT_SPECULAR   = LIGHT_COLOR * 1.5;
const float REFLECTION_SCALE = 1.25;

// What reflections reflect. The game samples its zone's reflection probes
// (g_SamplerReflectionArray, a cube array picked per location); there is no zone
// here, so this is a plain studio instead: a bright overhead, a paler band round
// the horizon, a dark floor. The contrast between them is what reads as metal --
// a mirror in a room of one colour just looks like paint.
const vec3 STUDIO_ZENITH  = vec3(0.80, 0.82, 0.86);
const vec3 STUDIO_HORIZON = vec3(0.50, 0.49, 0.47);
const vec3 STUDIO_FLOOR   = vec3(0.05, 0.045, 0.04);

// The studio's radiance along a view-space direction. Up is the WORLD's up,
// carried into view space like the normals are, so the room stays put while the
// camera orbits and the reflections slide across the surface.
//
// The game reads a blurrier mip of its probe the rougher the surface is:
//
//   add r1.w, -r6.w, l(1.0)
//   mad r2.w, -r1.w, r1.w, l(1.0)
//   mul r2.w, r2.w, l(6.0)          lod = 6 * (1 - (1 - roughness)^2)
//
// This room has no mips, so the same curve widens its edges instead.
vec3 studioRadiance(vec3 dirVS, vec3 upVS, float roughness){
    float t    = dot(dirVS, upVS);
    float blur = 1.0 - (1.0 - roughness) * (1.0 - roughness);
    float edge = mix(0.03, 1.0, blur);
    vec3 sky = mix(STUDIO_HORIZON, STUDIO_ZENITH, clamp(t, 0.0, 1.0));
    return mix(STUDIO_FLOOR, sky, smoothstep(-edge, edge, t));
}

vec3 fresnelSchlick(float cosTheta, vec3 F0){ return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0); }

vec3 toneMapGamma(vec3 lightingLinear){
    float maxWhite = 2.5;
    vec3 conv = lightingLinear * (1.0 + (lightingLinear / vec3(maxWhite * maxWhite)));
    vec3 toneMapped = conv / (1.0 + lightingLinear);

    bvec3 cutoff = lessThan(toneMapped, vec3(0.0031308));
    vec3 higher = vec3(1.055) * pow(toneMapped, vec3(1.0/2.4)) - vec3(0.055);
    vec3 lower  = toneMapped * vec3(12.92);
    return mix(higher, lower, cutoff);
}

#ifdef GLASS
// toneMapGamma, backwards: what light a pixel already in the picture stands
// for. The tone curve is t = L (1 + L / w^2) / (1 + L), a quadratic in L.
vec3 sceneLight(vec3 encoded){
    bvec3 cutoff = lessThan(encoded, vec3(0.04045));
    vec3 higher = pow((encoded + vec3(0.055)) / vec3(1.055), vec3(2.4));
    vec3 lower  = encoded / vec3(12.92);
    vec3 t = mix(higher, lower, cutoff);

    float w2 = 2.5 * 2.5;
    vec3 b = vec3(1.0) - t;
    return (sqrt(b * b + 4.0 * t / w2) - b) * (0.5 * w2);
}
#endif

// Pre-Dawntrail colorset tables carry no roughness or metalness slot, so those
// two values are derived differently. Specialised at pipeline creation rather
// than branched per fragment: the renderer keeps one live pipeline per variant
// and routes batches by shader pack.
layout(constant_id = 0) const int COLORSET_LEGACY = 0;


// Everything one point in the index map resolves to. Tile parameters are NOT
// here: the game never resolves them to a single row -- see evalTile.
struct RowValues {
    vec3  diffuse;
    vec3  specular;
    float specTint;   // half 7: how far a non-metal's highlight takes its albedo
    vec3  emissive;
    float diffuseScale;  // half 11
    vec3  sheen;         // halves 12-14: rate, tint, aperture
    vec2  legacy;        // characterlegacy only -- x: half 3, specular power; y: half 7, specular strength
    float rough;
    float metal;
    float aniso;
};


// Which row pair a point names, and how far between them it sits.
//
//   mad r0.x, r0.x, l(255.0), l(8.0)
//   mul r0.x, r0.x, l(0.058824)      the +8 makes the truncation round
//   ftoi / ishl by 1                 pairId, then row0 = pairId * 2
//   add r0.y, -r0.y, l(1.0)          blend = 1 - index.g
ivec2 rowPairOf(vec2 uv, out float blend){
    vec4 indexSample = texture(sampler2D(tex_Index, IndexSampler), uv);
    int pairId = clamp(int((indexSample.r * 255.0 + 8.0) * 0.058824), 0, 15);
    blend = 1.0 - indexSample.g;
    int row0 = pairId * 2;
    return ivec2(row0, min(row0 + 1, 31));
}


// The game samples the table texture at a fractional row with a linear filter,
// which interpolates between the two row texel centres -- arithmetically the
// same mix this performs against the buffer.
RowValues resolveRow(vec2 uv){
    float blend;
    ivec2 rows = rowPairOf(uv, blend);

    vec4 v0 = mix(colorset.rows[rows.x * 8 + 0], colorset.rows[rows.y * 8 + 0], blend);
    vec4 v1 = mix(colorset.rows[rows.x * 8 + 1], colorset.rows[rows.y * 8 + 1], blend);
    vec4 v2 = mix(colorset.rows[rows.x * 8 + 2], colorset.rows[rows.y * 8 + 2], blend);
    vec4 v3 = mix(colorset.rows[rows.x * 8 + 3], colorset.rows[rows.y * 8 + 3], blend);
    vec4 v4 = mix(colorset.rows[rows.x * 8 + 4], colorset.rows[rows.y * 8 + 4], blend);

    RowValues r;
    r.diffuse  = v0.rgb;
    r.specular = v1.rgb;
    // Gated like half 19 below: read out of character.shpk, and a legacy
    // table holds whatever the framework's upgrade left in this slot
    r.specTint = (COLORSET_LEGACY == 1) ? 0.0 : v1.w;
    r.emissive = v2.rgb;
    // Both gated the same way: the legacy pack has neither, and an upgraded
    // legacy table can hold a zero in half 11 that would black out the diffuse
    r.diffuseScale = (COLORSET_LEGACY == 1) ? 1.0 : v2.w;
    r.sheen        = (COLORSET_LEGACY == 1) ? vec3(0.0) : v3.xyz;
    r.legacy       = (COLORSET_LEGACY == 1) ? vec2(v0.w, v1.w) : vec2(0.0);
    r.aniso    = v4.w;

    if (COLORSET_LEGACY == 1){
        // characterlegacy.shpk converts SE's gloss to roughness outright, and
        // never involves the mask:
        //
        //   mul r0.w, r1.w, l(-0.066667)
        //   exp o1.y, r0.w                  exp2(-gloss / 15)
        //
        // The estimate that stood here, 1 - gloss/16, reaches 0.0 where this
        // reaches 0.48.
        r.rough = clamp(exp2(-v0.w * 0.0666667), 0.0, 1.0);
        r.metal = 0.0;
    } else {
        // Not roughness yet -- half 16 is one input to the soft light below
        r.rough = v4.x;
        r.metal = v4.z;
    }
    return r;
}


// Photoshop soft light, which is how the game composes roughness against the
// tile orb:
//
//   orb.g <= 0.5 : 2*b*o + b^2 * (1 - 2*o)
//   otherwise    : 2*b*(1 - o) + sqrt(b) * (2*o - 1)
float softLight(float base, float top){
    return (top <= 0.5)
    ? 2.0 * base * top + base * base * (1.0 - 2.0 * top)
    : 2.0 * base * (1.0 - top) + sqrt(base) * (2.0 * top - 1.0);
}


// What one row's tile contributes. The game evaluates this for BOTH rows of the
// pair and blends the results; it never picks a row. Choosing one was an
// approximation of exactly this, adopted because interpolating a layer INDEX is
// meaningless -- which remains true, and is why the two lookups stay separate
// right up until their outputs are mixed.
struct TileEval {
    vec3 normal;   // tangent space, rotated into the surface frame
    vec4 orb;      // recentred and faded by the tile's own strength
};


TileEval evalTile(int row, vec2 uv, vec2 duvdx, vec2 duvdy, float strengthScale){
    vec4 t6 = colorset.rows[row * 8 + 6];
    vec4 t7 = colorset.rows[row * 8 + 7];

    // The stored half is (index + 0.5) / 64, so decoding is a plain floor
    float layer    = clamp(floor(t6.y * 64.0), 0.0, 63.0);
    float strength = clamp(t6.z * strengthScale, 0.0, 1.0);

    // The transform is applied by ROWS, not columns -- mat2() in GLSL is
    // column-major, so building one from these four halves transposed it:
    //
    //   dp2 r6.x, r4.xyxx, v2.xyxx
    //   dp2 r6.y, r4.zwzz, v2.xyxx
    vec2 tileUV = vec2(dot(t7.xy, uv), dot(t7.zw, uv));

    // The tile lookup's LOD bias comes from the transform's own scale rather
    // than from the footprint:
    //
    //   dp2/sqrt |(x,z)| and |(y,w)| ; min ; * 1/128 ; log2 ; max 0 ; + cb0[19].x
    //
    // The game then lets the hardware derive the base LOD from tileUV. Doing
    // that here would reintroduce the seam this shader already solved -- the
    // transform changes discontinuously across a row boundary, so differencing
    // tileUV reports an enormous footprint for one pixel. Scaling stable
    // derivatives by 2^bias applies the same bias without the seam.
    float lx = max(length(vec2(t7.x, t7.z)), 0.000001);
    float ly = max(length(vec2(t7.y, t7.w)), 0.000001);
    float bias = max(log2(min(lx, ly) * 0.0078125), 0.0) + liveParams.misc.w;
    float grow = exp2(bias);

    vec2 tdx = vec2(dot(t7.xy, duvdx), dot(t7.zw, duvdx)) * grow;
    vec2 tdy = vec2(dot(t7.xy, duvdy), dot(t7.zw, duvdy)) * grow;

    vec2 tn = textureGrad(sampler2DArray(tex_TileNorm, SharedSampler),
            vec3(tileUV, layer), tdx, tdy).xy - 0.5;
    vec4 orb = textureGrad(sampler2DArray(tex_TileOrb, SharedSampler),
            vec3(tileUV, layer), tdx, tdy);

    // z from the UNSCALED pair against 0.25, xy scaled by the strength after --
    // so a strength of zero gives a flat normal and the blend below becomes a
    // no-op on its own, with no separate mix needed.
    float z = sqrt(max(0.25 - dot(tn, tn), 0.000001));
    vec3 n = normalize(vec3(tn * strength, z));

    // Rotated by the transform with each row divided by its own column length
    vec4 rot = vec4(t7.x / lx, t7.y / ly, t7.z / lx, t7.w / ly);

    TileEval e;
    e.normal = vec3(dot(rot.xy, n.xy), dot(rot.zw, n.xy), n.z);
    e.orb    = mix(vec4(1.0, 0.5, 1.0, 1.0), orb, strength);
    return e;
}


void main(){
    // --- Raw game texture samples ---
    vec4 normalSample = texture(sampler2D(tex_Normal, SharedSampler), fs_UV_VS);
    vec4 maskSample   = texture(sampler2D(tex_Mask,   SharedSampler), fs_UV_VS);
    vec3 diffuseTex = vec3(1.0);
    if (liveParams.misc.z > 0.5){
        diffuseTex = texture(sampler2D(tex_Diffuse, SharedSampler), fs_UV_VS).rgb;
    }

    // --- Colorset row lookup, averaged over the fragment footprint ---
    //
    // The index map names a material per texel, so it cannot be filtered:
    // averaging a texel naming row 4 with one naming row 6 yields row 5, a third
    // material neither neighbour asked for. That is why IndexSampler is point and
    // why its mip chain is decimated rather than box filtered.
    //
    // Filtering still has to happen somewhere, or minified gear degenerates into
    // per-fragment row roulette and breaks up into row-coloured speckle. The
    // baked path resolves rows at texel density and filters the resulting
    // colours; this does the same thing per fragment -- resolve at four points
    // across the footprint and average the RESULTS, never the indices.
    vec2 duv = 0.25 * fwidth(fs_UV_VS);
    RowValues r0 = resolveRow(fs_UV_VS + vec2(-duv.x, -duv.y));
    RowValues r1 = resolveRow(fs_UV_VS + vec2( duv.x, -duv.y));
    RowValues r2 = resolveRow(fs_UV_VS + vec2(-duv.x,  duv.y));
    RowValues r3 = resolveRow(fs_UV_VS + vec2( duv.x,  duv.y));

    vec3  rowDiffuse  = 0.25 * (r0.diffuse  + r1.diffuse  + r2.diffuse  + r3.diffuse);
    vec3  rowSpecular = 0.25 * (r0.specular + r1.specular + r2.specular + r3.specular);
    float rowSpecTint = 0.25 * (r0.specTint + r1.specTint + r2.specTint + r3.specTint);
    float rowDiffuseScale = 0.25 * (r0.diffuseScale + r1.diffuseScale + r2.diffuseScale + r3.diffuseScale);
    vec3  rowSheen    = 0.25 * (r0.sheen + r1.sheen + r2.sheen + r3.sheen);
    vec2  rowLegacy   = 0.25 * (r0.legacy + r1.legacy + r2.legacy + r3.legacy);
    vec3  rowEmissive = 0.25 * (r0.emissive + r1.emissive + r2.emissive + r3.emissive);
    float rowRough    = 0.25 * (r0.rough + r1.rough + r2.rough + r3.rough);
    float rowMetal    = 0.25 * (r0.metal + r1.metal + r2.metal + r3.metal);

    // --- Base normal, which the tile blend below depends on ---
    vec3 Ngeo = normalize(fs_Normal_VS);
    vec3 T = normalize(fs_Tangent_VS);
    vec3 B = normalize(fs_BiTangent_VS);
    T = normalize(T - Ngeo * dot(Ngeo, T));
    mat3 TBN = mat3(T, B, Ngeo);

    // g_NormalScale scales xy only, AFTER z is derived from the unscaled pair --
    // scaling first would change the implied slope rather than its strength.
    //
    //   add  r11.xy, r11.xyxx, l(-0.5, -0.5, 0, 0)
    //   dp2  r1.w, r11.xyxx, r11.xyxx
    //   mul  r11.xy, r11.xyxx, cb0[11].yyyy
    //   add  r1.w, -r1.w, l(0.25)
    vec2 baseNXY = normalSample.xy * 2.0 - 1.0;
    vec3 baseN = normalize(vec3(baseNXY * liveParams.emissiveMul.w,
            sqrt(max(1.0 - dot(baseNXY, baseNXY), 0.0))));

    vec3 V = normalize(-fs_Position_VS);

    // --- The row blend is VIEW DEPENDENT ---
    //
    // Where the colorset's half 19 is non-zero, the factor mixing the pair is
    // itself scaled by a Fresnel term built from the BASE normal -- so which of
    // the two rows a surface leans toward changes with viewing angle:
    //
    //   lt  r0.z, l(0.0), r0.w              half19 > 0
    //   div r0.w, l(1.0), r0.w
    //   dp3 r1.w, r13.xyzx, r6.xyzx         dot(baseN, V)
    //   add r1.w, -|r1.w|, l(1.0)
    //   log/mul/exp                         pow(1 - |NdotV|, 1 / half19)
    //   add r0.w, -r0.w, l(1.0)
    //   mul r0.w, r0.w, r0.y                blend *= that
    //
    // Nothing in this shader resembled it before.
    float centreBlend;
    ivec2 rows = rowPairOf(fs_UV_VS, centreBlend);
    // Gated to the modern pack: this term was read out of character.shpk, and
    // half 19 in a legacy table is whatever the framework's upgrade left there.
    float aniso = (COLORSET_LEGACY == 1) ? 0.0 : colorset.rows[rows.x * 8 + 4].w;
    if (aniso > 0.0){
        float ndv = abs(dot(normalize(TBN * baseN), V));
        centreBlend *= 1.0 - pow(max(1.0 - ndv, 0.0), 1.0 / aniso);
    }

    // --- Tile material, evaluated for BOTH rows ---
    //
    // The decal fades the tile out where it covers; with no decal path yet this
    // stays 1.0, which is what a material without one supplies anyway.
    //
    //   mad r1.x, -r7.w, cb4[0].w, l(1.0)
    //   mul r0.z, r1.x, r9.z              strength = tileAlpha * (1 - decal)
    vec2 duvdx = dFdx(fs_UV_VS);
    vec2 duvdy = dFdy(fs_UV_VS);
    TileEval tile0 = evalTile(rows.x, fs_UV_VS, duvdx, duvdy, 1.0);
    TileEval tile1 = evalTile(rows.y, fs_UV_VS, duvdx, duvdy, 1.0);

    vec3 tileNormal = mix(tile0.normal, tile1.normal, centreBlend);
    vec4 tileOrb    = mix(tile0.orb,    tile1.orb,    centreBlend);

    // --- Mask semantics (Dawntrail character family) ---
    float specMask  = maskSample.r;
    float occlusion = maskSample.b;

    // Roughness composes in two stages: the mask against the colorset's own
    // value, then that against the tile orb's green.
    //
    //   mad r1.y, r0.y, l(2.0), l(-1.0)     b = half16 * 2 - 1
    //   b < 0 : mask.g * (1 + b)
    //   b >= 0: mask.g + b * (1 - mask.g)
    float roughness;
    if (COLORSET_LEGACY == 1){
        // characterlegacy.shpk writes exp2(-gloss/15) straight out and never
        // consults the mask at all
        roughness = rowRough;
    } else {
        float b = rowRough * 2.0 - 1.0;
        float staged = (b < 0.0) ? maskSample.g * (1.0 + b)
        : maskSample.g + b * (1.0 - maskSample.g);
        roughness = softLight(clamp(staged, 0.0, 1.0), tileOrb.g);
    }

    // --- Composite surface values ---
    //
    // Albedo carries the mask's occlusion SQUARED and vertex colour green;
    // specular carries the mask's red squared and vertex colour blue. None of
    // those four terms was reaching this shader.
    //
    //   mad r0.z, r12.z, 1 - cb0[16].y, cb0[16].y
    //   mul r0.y, r0.z, r0.z         occlusion squared
    //   mul r0.x, r0.x, v1.y         albedo   *= vertexColor.g
    //   mul r0.x, r2.z, r0.x         albedo   *= orb.b
    //   mul r0.z, r12.x, r12.x       mask.r squared
    //   mul r1.xyw, r1.xyw, v1.zzzz  specular *= vertexColor.b
    //   mul r1.xyw, r2.wwww, r1.xyw  specular *= orb.a
    //
    // The game selects between this and a flat 1.0 by a flag read from
    // g_ShaderTypeParameter, a structured buffer keyed on the row's shader id.
    // That buffer is not available here, so the common branch is taken.
    float occTerm = mix(liveParams.misc2.x, 1.0, occlusion);
    vec3 baseColor = diffuseTex * rowDiffuse
    * (occTerm * occTerm) * tileOrb.b * fs_Color_VS.g;
    vec3 specColorMap = vec3(specMask * specMask) * rowSpecular
    * tileOrb.a * fs_Color_VS.b;

    // characterlegacy.shpk reads the same three mask channels for different
    // things -- green for the specular colour, red for its strength -- and
    // takes the whole vertex colour into albedo:
    //
    //   mul r5.xyz, r5.xyzx, r5.xyzx         mask squared
    //   mul r10.xyzw, r5.yyyx, r8.xyzw       spec colour * g^2, half 7 * r^2
    //   mul r5.xzw, r5.zzzz, v1.xxyz         b^2 * vertex colour rgb
    //
    // Its tile orb contributes red to the specular and blue to the albedo; the
    // Dawntrail orb's neutral value is 1 in both, so tileOrb serves as is.
    float legacyStrength = 0.0;
    if (COLORSET_LEGACY == 1){
        baseColor = diffuseTex * rowDiffuse * (occlusion * occlusion)
        * tileOrb.b * fs_Color_VS.rgb;
        specColorMap = rowSpecular * (maskSample.g * maskSample.g);
        legacyStrength = rowLegacy.y * (specMask * specMask) * tileOrb.r;

        // The compatibility texture mode is the pre-Dawntrail layout carried
        // over as it was: the colour is in a diffuse texture, and what is
        // bound as the mask is the old specular map. Its G-buffer pass takes
        // the albedo from the diffuse texture alone --
        //
        //   sample r4.xyz, uv, t0 (g_SamplerDiffuse) ; mul r4, r4, r4
        //   mul r4.xyz, r4.xyzx, v1.xyzx               * vertex colour
        //   mul r4.xyz, r0.xxxx, r4.xyzx               * orb
        //   mul r1.xyz, r1.xyzx, r4.xyzx               * the row's diffuse
        //
        // -- with no blue-of-the-mask in it at all, and its composite scales
        // the specular colour by the map's RED where the default mode uses
        // green:
        //
        //   sample r5.yz, uv, t6.xyzw (mask) ; mul r5.yz, r5.yyzy, r5.yyzy
        //   mul r6.xyz, r4.xyzx, r5.yyyy
        //
        // Read as the default mode, a specular map is an occlusion map that
        // is nearly black everywhere, and squaring it took the albedo to
        // nothing: the Scion Conjurer's Chausses, and the 451 other
        // materials in this mode, drew as a hole.
        if (liveParams.misc2.z > 0.5){
            baseColor    = diffuseTex * rowDiffuse * tileOrb.b * fs_Color_VS.rgb;
            specColorMap = rowSpecular * (specMask * specMask);
        }
    }
    #ifdef GLASS
    // characterglass.shpk has no diffuse texture and no occlusion in its
    // albedo, and takes the whole vertex colour, where gear takes its green
    // into albedo and its blue into specular:
    //
    //   mul r18.xyz, r6.zzzz, v1.xyzx        orb.b * vertex colour
    //   mul r2.xyzw, r10.xyzw, r18.xyzw      * the row's diffuse
    //   mul r7.xyz, r1.wwww, r7.xyzx         specular = row * mask.r^2
    //   mul r7.xyz, r6.wwww, r7.xyzx                   * orb.a
    baseColor    = rowDiffuse * tileOrb.b * fs_Color_VS.rgb;
    specColorMap = vec3(specMask * specMask) * rowSpecular * tileOrb.a;
    #endif
    vec3 emissive = rowEmissive * liveParams.emissiveMul.rgb;
    float metalness = clamp(rowMetal, 0.0, 1.0);

    // Alpha policy: opacity lives in the normal's blue channel
    float outAlpha = clamp(normalSample.b * liveParams.misc.x, 0.0, 1.0);
    if (liveParams.misc.y < 0.5){
        outAlpha = outAlpha < 1.0 ? 0.0 : 1.0;
    }

    // Reoriented normal mapping (Barre-Brisebois & Hill), which is what
    // character.shpk uses:
    //
    //   mul r6.xyz, r5.xyzx, l(-1,-1,1,0)
    //   dp3 r0.z, r11.xyzx, r6.xyzx        t = baseN + (0,0,1)
    //   mul/div by t.z ; subtract u
    //
    // The mix toward the base by tileAlpha that used to follow is gone: the
    // tile's strength is already folded into its normal's xy, so a strength of
    // zero produces a flat detail normal and this returns the base unchanged.
    vec3 t = baseN + vec3(0.0, 0.0, 1.0);
    vec3 u = tileNormal * vec3(-1.0, -1.0, 1.0);
    vec3 n_ts = normalize(t * dot(t, u) - u * t.z);
    vec3 N = normalize(TBN * n_ts);

    // characterstockings.shpk. The fabric lies over the wearer's own skin,
    // which the same mesh has already drawn (GetGeometry.skinUnder), and the
    // normal map's blue channel is how much of the fabric is there:
    //
    //   add  r9.w, -v1.w, l(1.0)
    //   mad  r9.w, cb0[15].x, r9.w, v1.w      vertex alpha, blended toward 1
    //   mul  r3.z, r3.z, r9.w                 normal.b * that
    //   mul  r11.w, r3.z, r6.w                * the tile's alpha
    //
    // At 1 it is all fabric and at 0 all skin. In between the game thickens
    // it toward a glancing view, as a sheer weave does:
    //
    //   dp3  r1.w, N, V ; min |.|, 1 ; 1 - that
    //   log / mul cb0[14].z / exp             ^ power
    //   mul  r1.w, r1.w, cb0[14].w            * strength
    //   mul_sat r2.w, r11.w, l(3.333333)
    //   mad_sat r1.w, r1.w, r2.w, r5.w        + the coverage itself
    //   (and leaves it alone when the strength is zero or less)
    //
    // The game never discards here. It was the cutout above, right for every
    // other gear material, that left a sheer panel with nothing drawn at all.
    //
    // charactertransparency.shpk's forward pass builds its alpha the same way,
    // less the tile's alpha:
    //
    //   mad  r8.z, cb0[15].x, (1 - v1.w), v1.w
    //   mul  r19.w, r3.z, r8.z
    //   (the same edge-on thickening, on cb0[14].zw)
    int  through = int(liveParams.misc3.x + 0.5);
    bool sheerOverSkin = through == THROUGH_SKIN;
    if (through == THROUGH_SKIN || through == THROUGH_BLEND || through == THROUGH_GLASS){
        float cover = normalSample.b * mix(fs_Color_VS.a, 1.0, liveParams.misc3.w);
        if (sheerOverSkin) cover *= tileOrb.a;
        cover = clamp(cover, 0.0, 1.0);
        if (cover > 0.0 && cover < 1.0 && liveParams.misc3.z > 0.0){
            float graze = pow(1.0 - min(abs(dot(N, V)), 1.0), liveParams.misc3.y)
            * liveParams.misc3.z;
            cover = clamp(graze * clamp(cover * 3.333333, 0.0, 1.0) + cover, 0.0, 1.0);
        }
        outAlpha = cover;
    }

    // --- Lighting ---
    // (V is already established above -- the row blend needs it.)
    vec3 L = normalize(u_LightDirVS.xyz);
    vec3 H = normalize(L + V);

    float NdotL = max(dot(N,L),0.0);
    // Both passes take NdotV unsigned
    float NdotV = abs(dot(N,V));
    float NdotH = max(dot(N,H),0.0);

    // The colorset's specular is a MULTIPLIER on the lit specular, in full
    // colour and unclamped -- not a reflectance, and not a scalar either.
    //
    // It is not an F0: using it as one is half of why cotton once read wet.
    // Smallclothes author specular at (1.000, 0.997, 0.902) with a mask.r of
    // 0.98, which as an F0 puts underwear somewhere near chrome. F0 is 0.04,
    // or albedo as metalness rises.
    //
    // And it is not a scalar, though the G-buffer only keeps its luminance in
    // o1.x -- which the light pass uses as nothing more than an on switch. The
    // game draws opaque gear a second time after lighting, re-reads column 1 of
    // the table, and scales every bit of specular light by it:
    //
    //   div r5.xzw, l(1.5, 0, 2.5, 3.5), width   column 1
    //   sample r3.xyzw, r5.xyxx, t7.xyzw, s3      the row's specular colour
    //   mul r4.xyz, r0.wwww, r3.xyzx              * mask and tile strength
    //   mad r3.xyz, r5.xyzx, r4.xyzx, r3.xyzx     (direct + reflected) * that
    //
    // Collapsing it to a clamped luminance is what made metallic dyes plastic.
    // They carry no metalness at all; they blacken the diffuse and put their
    // hue into specular, well above 1 -- Metallic Gold is (4.78, 3.73, 0.69)
    // against a diffuse of (0.10, 0.02, 0.00) -- so 0.04 * that is a gold F0.
    // Clamped to a grey 1.0, the same row was a black surface with a white
    // highlight.
    vec3  F0_base = mix(vec3(0.04), baseColor, metalness);

    // The highlight is directionallighting.shpk's, term for term: GGX over
    // alpha = roughness^2, Smith-Schlick with UE4's k, Schlick's Fresnel on
    // V.H, and the pi a light's colour leaves out of its units.
    //
    //   mul r2.y, r2.w, r2.w ; max 0.001        a = roughness^2
    //   a^2 / (pi * (NdotH^2 (a^2 - 1) + 1)^2)
    //   add r2.y, r2.w, l(1.0) ; * r2.y ; * 0.125    k = (roughness + 1)^2 / 8
    //   NdotL / (NdotL (1 - k) + k) * |NdotV| / (|NdotV| (1 - k) + k)
    //   F0 + (1 - F0) * (1 - saturate(V.H))^5
    //   D F G / (4 NdotL |NdotV|), then * pi * NdotL, capped at 100
    //
    // What stood here was a normalised Blinn-Phong over alpha = roughness,
    // tuned by eye before the light pass had been read. Squaring roughness
    // makes a mid-rough surface glossier than that did, and the pi makes every
    // highlight brighter. The shadowing term is what keeps silhouettes from
    // drawing a white line: it goes to zero with NdotV at the same rate as the
    // denominator does.
    float VdotH = clamp(dot(V, H), 0.0, 1.0);
    float a  = max(roughness * roughness, 0.001);
    float a2 = a * a;
    float d  = NdotH * NdotH * (a2 - 1.0) + 1.0;
    float D  = a2 / (3.14159265 * d * d);
    float k  = (roughness + 1.0) * (roughness + 1.0) * 0.125;
    float G  = (NdotL / (NdotL * (1.0 - k) + k)) * (NdotV / (NdotV * (1.0 - k) + k));
    vec3  F  = fresnelSchlick(VdotH, F0_base);
    float facing = NdotL * NdotV;
    vec3  brdf = (facing > 0.0) ? D * F * G / (4.0 * facing) : vec3(0.0);

    // The material's composite then leans a non-metal's highlight toward its
    // albedo by the row's half 7, before the specular colour scales it:
    //
    //   mul r1.z, r2.x, r11.w                   (1 - metalness) * half 7
    //   mad r4.xyz, r1.zzzz, (albedo - 1), 1
    //   mul r0.xyz, r0.xyzx, r4.xyzx
    vec3 tint = mix(vec3(1.0), baseColor, (1.0 - metalness) * rowSpecTint);
    vec3 specularTerm = min(brdf * 3.14159265 * NdotL, vec3(100.0)) * tint * specColorMap;

    // --- Metalness ---
    //
    // character.shpk gives metalness a G-buffer channel of its own, unless the
    // row's shader type puts subsurface there instead:
    //
    //   movc r0.xy, r0.xxxx, r4.xyxx, r0.ywyy   (1, mask.b) or (occlusion^2, half 18)
    //   mul  o1.z, r1.x, r0.y
    //
    // and what reads it back does the textbook thing with it. The light pass
    // takes F0 from albedo, as F0_base above does:
    //
    //   mad r9.xyz, r9.xyz, r9.xyz, l(-0.04)    albedo (stored as its sqrt) - 0.04
    //   mad r9.xyz, r4.zzzz, r9.xyz, l(0.04)    lerp(0.04, albedo, metalness)
    //
    // and the material's composite takes the same albedo away from diffuse:
    //
    //   add r2.x, -r2.x, l(1.0)
    //   mul r3.xyz, r2.xxxx, r3.xyzx            diffuse albedo *= 1 - metalness
    //
    // That second half was missing, so metal kept all of its diffuse and read
    // as paint, however it was specced.
    //
    // --- Sheen ---
    //
    // The same composite builds that diffuse from more than albedo. Half 11
    // scales it, and the row's sheen adds a rim that grows toward grazing
    // angles, coloured by the albedo's HUE with its brightness divided out:
    //
    //   sample r1.yzw, r5.wyww, t7.wxyz, s3       texel 3: rate, tint, aperture
    //   mul r10.xyz, r7.wwww, r6.xywx             base = half 11 * albedo
    //   div r11.xyz, r10.xyzx, lum(base) + 0.001
    //   mad r11.xyz, r1.zzzz, r11 - 1, 1          mix(1, base / lum, tint)
    //   mul r11.xyz, r1.yyyy, r11.xyzx            * rate
    //   pow(1 - saturate(NdotV), max(aperture, 0.01))
    //   mad r1.yzw, r11.xxyz, r1.yyyy, r10.xxyz   sheen * that + base
    //   mul r1.yzw, r5.yyyy, r1.yyzw              * (1 - metalness)
    //
    // then lights the result with the diffuse light, ambient included. On most
    // gear it is a faint velvet edge (rate 0.1, aperture 5). Dye templates
    // carry their own, and it is what a metallic dye does to cloth: the dye
    // all but blackens the albedo, so the rim -- hue-normalised, and 0.3 at
    // aperture 3 on the fabric templates -- is suddenly most of what is
    // there, and the colour sweeps in toward the edges like a gloss coat.
    // Metallic Gold's albedo of (0.10, 0.02, 0.00) gains (0.32, 0.09, 0.05)
    // at a grazing angle.
    vec3  sheenBase = baseColor * rowDiffuseScale;
    vec3  sheenHue  = sheenBase / (dot(sheenBase, vec3(0.29891, 0.58661, 0.11448)) + 0.001);
    vec3  sheenTint = mix(vec3(1.0), sheenHue, rowSheen.y);
    float sheenEdge = pow(1.0 - clamp(dot(N, V), 0.0, 1.0), max(rowSheen.z, 0.01));
    vec3 diffuseAlbedo = (sheenBase + rowSheen.x * sheenTint * sheenEdge) * (1.0 - metalness);

    // --- Reflection ---
    //
    // With its diffuse gone a metal is ALL reflection, and the one highlight
    // was the only thing here for it to reflect. The composite adds what the
    // surroundings reflect, against a Fresnel that allows for roughness -- a
    // rough surface never reaches full reflectance, even edge-on:
    //
    //   max r9.xyz, r7.xyzx, r1.wwww            max(F0, 1 - roughness)
    //   add r9.xyz, -r7.xyzx, r9.xyzx
    //   mad r7.xyz, r9.xyzx, r1.wwww, r7.xyzx   + that * (1 - |NdotV|)^5
    //   mul r7.xyz, r7.xyzx, r10.xyzx           * the probe
    //
    // dims it where the character's light doesn't reach, down to 35%:
    //
    //   mul_sat r1.w, r1.w, l(3.0)              saturate(3 * NdotL)
    //   mad r1.w, r1.w, l(0.65), l(0.35)
    //
    // and scales it by the specular colour along with the highlight.
    vec3  upVS = normalize(mat3(u_WorldView) * vec3(0.0, 1.0, 0.0));
    vec3  R = reflect(-V, N);
    float edgeOn = pow(1.0 - min(NdotV, 1.0), 5.0);
    vec3  reflectance = F0_base + (max(vec3(1.0 - roughness), F0_base) - F0_base) * edgeOn;
    float reached = 0.35 + 0.65 * clamp(3.0 * NdotL, 0.0, 1.0);
    vec3  reflection = reflectance * studioRadiance(R, upVS, roughness) * reached * specColorMap;

    // --- Legacy lighting ---
    //
    // characterlegacy.shpk's composite is a different model altogether, and
    // pre-Dawntrail gear never went through anything above. There the
    // specular colour IS the reflectance -- Schlick's form, to the 4th power:
    //
    //   mad r4.xyz, -r4.xyzx, r1.zzzz, l(1.0)   1 - S
    //   mad r4.xyz, r4.xyzx, r3.yyyy, r5.yzwy   S + (1 - S) * (1 - |NdotV|)^4
    //
    // the character's own light is Phong, with half 3 for the exponent and a
    // fade at the terminator:
    //
    //   log/mul/exp                          saturate(R.L) ^ half 3
    //   mad r3.z, r3.z, l(-3.0), l(3.0)      min(3 - 3 (1 - NdotL)^2, 1)
    //
    // and the probe is weighted by F times the square of F's own average:
    //
    //   mul r0.z, r0.z, l(0.333333) ; square  avg(F)^2
    //   mad r0.xyz, r0.zzzz, r0.xywx, r1.xyzx env * that + the lit specular
    //   mul r0.xyz, r8.xyzx, r0.xyzx          * F
    //
    // all of it then scaled by half 7 * mask.r^2 from the G-buffer. The
    // probe's mip comes from half 3 too: 6 * (1 - (1 - 8 / (half3 + 9))^2),
    // the Dawntrail curve with 8 / (half3 + 9) standing in for roughness.
    //
    // For ordinary cloth S is a few hundredths and none of this shows. A
    // metallic dye puts S far above 1 -- Metallic Red is (4.44, 0.81, 0.09)
    // -- so F avg(F)^2 is fourteen times the probe in red, and with an
    // exponent of 3 to 8 the highlight spreads over the whole lit side: cloth
    // turns into lacquer.
    if (COLORSET_LEGACY == 1){
        float power = max(rowLegacy.x, 0.0);

        // In the compatibility mode the specular map's blue can flatten the
        // highlight: where it clears a threshold the exponent drops to 1.
        //
        //   mul r0.w, r1.y (mask.b^2), cb0[11].x ; lt r0.w, r0.w, l(0.01)
        //   mad r0.x, r0.w, (power - 1), l(1.0)
        //
        // The constant is zero or absent on every one of the 452 materials
        // that use the mode, which leaves the row's own exponent in place.
        // Its second use, a term added to the reflection in the composite,
        // is not carried across for the same reason.
        if (liveParams.misc2.z > 0.5
            && maskSample.b * maskSample.b * liveParams.misc2.w >= 0.01){
            power = 1.0;
        }
        vec3  S = specColorMap;
        vec3  F = S + (1.0 - S) * pow(1.0 - min(NdotV, 1.0), 4.0);
        float avgF = (F.r + F.g + F.b) / 3.0;

        float terminator = min(3.0 - 3.0 * (1.0 - NdotL) * (1.0 - NdotL), 1.0);
        float phong = pow(clamp(dot(R, L), 0.000001, 1.0), power) * terminator;
        specularTerm = F * phong * legacyStrength;

        vec3 probe = studioRadiance(R, upVS, 8.0 / (power + 9.0)) * 0.679061 * reached * tileOrb.r;
        reflection = F * (avgF * avgF) * probe * legacyStrength;
    }

    #ifdef GLASS
    // characterglass.shpk's one colour pass. Glass is not a surface with
    // something showing through: it is a filter over the scene. The pass
    // reads the colour already drawn and puts it where the light on an
    // opaque surface would go, weighted by the coverage --
    //
    //   sample r0.yzw, uv, t2 (g_SamplerFinalColor) ; squared
    //   mad r1.xyw, r1.yyyy, r7.xyxz, r0.xxxx       the light: ambient + camera
    //   mad r0.xyz, -r0.yzwy, r0.yzwy, r1.xywx      light - scene
    //   mad r0.xyz, r1.zzzz, r0.xyzx, r9.xyzx       mix(scene, light, coverage)
    //
    // -- and multiplies the result by its diffuse colour, sheen included and
    // no metalness taken out. So a clear lens is the scene times the lens's
    // colour, which is what tints it, and a frosted one is lit as itself.
    // Over that goes the reflection of the surroundings and nothing else: the
    // pass reads no light buffers, so glass has no highlight from a light,
    // and its reflectance is a dielectric's whatever the row says --
    //
    //   max r1.w, (1 - roughness), l(0.04) ; add l(-0.04)
    //   mad r1.w, r1.w, (1 - |N.V|)^5, l(0.04)
    //   mul r1.xyz, r6.xyzx, (reflection + sphere map)   * the specular colour
    //   mad r0.xyz, r0.xyzx, r2.xyzx, r1.xyzx
    //
    // All of it on a normal eased back toward the mesh's own, so a lens does
    // not ripple with its normal map:
    //
    //   mad r4.xyz, v3.xyzx, r0.xxxx, -r0.yzwy
    //   mad r4.xyz, cb0[15].yyyy, r4.xyzx, r0.yzwy ; normalize
    //
    // NOT CARRIED ACROSS: the refraction. The game bends the lookup through a
    // thickness of mask.b * 0xC4647F37 at an index of 0x7801E004, but only for
    // row shader types that g_ShaderTypeParameter marks, and that table is
    // the client's, not a file's. 95 of the 99 glass materials use type 0
    // throughout, which every other use of the table here takes as unmarked;
    // with no thickness the two bends cancel and the lookup is straight
    // behind the pixel, as below.
    {
        vec3  Nlens  = normalize(mix(N, Ngeo, liveParams.misc2.y));
        float facing = clamp(dot(Nlens, V), 0.0, 1.0);

        vec3 lensEdge  = vec3(pow(1.0 - facing, max(rowSheen.z, 0.01)));
        vec3 lensColor = sheenBase + rowSheen.x * sheenTint * lensEdge;

        vec3 light  = AMBIENT_LIGHT_COLOR + max(dot(Nlens, L), 0.0) * LIGHT_COLOR;
        vec3 behind = sceneLight(texelFetch(sampler2D(tex_Scene, SceneSampler), ivec2(gl_FragCoord.xy), 0).rgb);

        float mirror = 0.04 + (max(1.0 - roughness, 0.04) - 0.04)
        * pow(1.0 - min(abs(dot(Nlens, V)), 1.0), 5.0);
        vec3 surroundings = mirror * studioRadiance(reflect(-V, Nlens), upVS, roughness) * specColorMap;

        fsout_Color = vec4(toneMapGamma(lensColor * mix(behind, light, outAlpha)
        + surroundings * REFLECTION_SCALE), 1.0);
        return;
    }
    #endif

    vec3 diffuseTerm = NdotL * diffuseAlbedo;
    vec3 ambient     = AMBIENT_LIGHT_COLOR * diffuseAlbedo;

    // The two halves are encoded separately because they behave differently
    // through transparency: a reflection belongs with the highlight, riding on
    // top at full strength. Emissive is still left out of the sum.
    vec3 bodySRGB = toneMapGamma(ambient + (diffuseTerm * LIGHT_COLOR));
    vec3 fullSRGB = toneMapGamma(ambient + (diffuseTerm * LIGHT_COLOR) + (specularTerm * LIGHT_SPECULAR)
    + reflection * REFLECTION_SCALE);

    // Premultiplied output; the pipeline blends One / InvSrcAlpha.
    //
    // A surface reflection is not attenuated by how transparent the material
    // is -- glass reflects the same whether it is clear or frosted -- but
    // straight alpha blending scales the whole colour, highlight included. So
    // the body fades with alpha and the highlight rides on top at full
    // strength. At alpha 1 this is exactly the old result.
    vec3 premultiplied = bodySRGB * outAlpha + (fullSRGB - bodySRGB);

    if (sheerOverSkin){
        // Over skin the highlight belongs to the fabric and thins out with it:
        // where the weave is not, the game lights skin and nothing else. And
        // the skin beneath is dimmed by the weave twice over --
        //
        //   add  r2.w, -r1.w, l(1.0)                     1 - cover
        //   mul  r8.xyz, r2.wwww, r7.xyzx                skin * (1 - cover)
        //   mad  r7.xyz, -r7.xyzx, r2.wwww, r5.xyzx      fabric - that
        //   mad  r5.xyz, r1.wwww, r7.xyzx, r8.xyzx       cover * (...) + that
        //
        // -- which is cover * fabric + (1 - cover)^2 * skin. The blend is
        // One / InvSrcAlpha, so the alpha written is whatever leaves that
        // much of the skin showing.
        float seen = (1.0 - outAlpha) * (1.0 - outAlpha);
        fsout_Color = vec4(fullSRGB * outAlpha, 1.0 - seen);
        return;
    }

    if (through == THROUGH_BLEND){
        // Here the highlight does not ride on top. The forward pass writes its
        // lit colour and its alpha and lets the blend scale all of it:
        //
        //   add     r0.w, r6.w, l(-0.043137)
        //   mul_sat r0.w, r0.w, l(21.25)
        //   mad     r0.xyz, r0.xyzx, r0.wwww, r3.xyzx    lit * that (+ emissive)
        //   mul     o0.xyzw, r0.xxxx, r6.xyzw            rgb and alpha, less fog
        //
        // The extra factor takes the last of the colour out between an alpha of
        // 23/255 and 11/255, so a nearly clear texel does not leave a film.
        float film = clamp((outAlpha - 0.043137) * 21.25, 0.0, 1.0);
        fsout_Color = vec4(fullSRGB * film * outAlpha, outAlpha);
        return;
    }

    fsout_Color = vec4(premultiplied, outAlpha);
}
