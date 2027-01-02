// The light, as the game computes it.
//
// The game lights no surface in the shader that draws it. Every character
// material writes a G-buffer; directionallighting.shpk (and its point and spot
// siblings) turns that into two buffers of light, diffuse and specular, with
// no albedo in either; and each material is then drawn a second time to
// compose those with its own colours. What a surface gets from the light pass
// depends only on what it wrote and on its shader type's record in
// g_ShaderTypeParameter (scene.glsl).
//
// So the light pass is one piece of code for every surface, and it is one
// here: directionalLight below is directionallighting.shpk's pixel shader,
// branch for branch, for the app's single light. Each material shader fills in
// a LitSurface -- what it would have written to the G-buffer -- and composes
// the result the way its own second pass does.
//
// Needs scene.glsl; scenelight.glsl must follow it.

const float PI = 3.14159265;

// ---------------------------------------------------------------------------
// The app's stand-ins for what the game takes from the zone
// ---------------------------------------------------------------------------
//
// A light's colour, and how bright its highlights are against the surface
// under them, are the light's own in the game (g_LightParam.m_DiffuseColor and
// m_SpecularColor). There is one light here and these are its two colours.
//
// They are the same colour. The highlights were half as bright again while
// each material ran its own tone curve, which flattened them; under the
// game's curve that extra half put a wet shine on every skin, and without it
// a highlight on gear lands about where it used to.
const vec3 LIGHT_COLOR    = vec3(1.0, 0.947, 0.888);
const vec3 LIGHT_SPECULAR = LIGHT_COLOR;

// What the game reads out of the zone's ambient probe (g_AmbientParam, nine
// spherical-harmonic coefficients evaluated along the normal) before a
// material scales it. The composites take 0.6 of it for gear and hair and 0.75
// for skin and eyes; this is the value that leaves gear's share where it was.
const vec3 AMBIENT_LIGHT = vec3(0.154, 0.203, 0.33) / 0.6;

const float AMBIENT_GEAR = 0.6;
const float AMBIENT_SKIN = 0.75;

// g_AmbientParam's reflection scale. One, for the same reason the light's two
// colours are equal: the quarter this once added is what the game's tone
// curve now gives a reflection on its own.
const float REFLECTION_SCALE = 1.0;

// What reflections reflect. The game samples its zone's reflection probes
// (g_SamplerReflectionArray, a cube array picked per location); there is no zone
// here, so this is a plain studio instead: a bright overhead, a paler band round
// the horizon, a dark floor. The contrast between them is what reads as metal --
// a mirror in a room of one colour just looks like paint.
const vec3 STUDIO_ZENITH  = vec3(0.80, 0.82, 0.86);
const vec3 STUDIO_HORIZON = vec3(0.50, 0.49, 0.47);
const vec3 STUDIO_FLOOR   = vec3(0.05, 0.045, 0.04);

const vec3 LUMA = vec3(0.298910, 0.586610, 0.114480);

float luminance(vec3 c){ return dot(c, LUMA); }

float pow5(float x){
    float x2 = x * x;
    return x2 * x2 * x;
}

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
vec3 studioRadiance(vec3 dirVS, float roughness){
    vec3  upVS = normalize(mat3(u_WorldView) * vec3(0.0, 1.0, 0.0));
    float t    = dot(dirVS, upVS);
    float blur = 1.0 - (1.0 - roughness) * (1.0 - roughness);
    float edge = mix(0.03, 1.0, blur);
    vec3 sky = mix(STUDIO_HORIZON, STUDIO_ZENITH, clamp(t, 0.0, 1.0));
    return mix(STUDIO_FLOOR, sky, smoothstep(-edge, edge, t));
}

// ---------------------------------------------------------------------------
// The G-buffer, as one surface's worth
// ---------------------------------------------------------------------------

struct LitSurface {
    vec3  N;            // o0.xyz: the shading normal, view space
    vec3  V;            // toward the eye
    vec3  albedo;       // o2.xyz, squared back out of its root
    float specular;     // o1.x: the light pass asks only whether it is above zero
    float roughness;    // o1.y
    float channelZ;     // o1.z: metalness, or thickness where the type scatters
    vec3  strand;       // o4.xyz: the way a strand of hair runs, for hair
};

struct LightBuffers {
    vec3 diffuse;       // o0: light on the surface, no albedo in it
    vec3 specular;      // o1
};

// What the composites derive from the type record before they use the buffers,
// the same way the light pass does:
//
//   lt r5.xz, l(0), (SubSurfaceWidth, BackScatterPower)
//   lt r3.w, l(0), FurLength ; or r3.w, r5.z, r3.w
//   lt r2.w, l(0), UseSubSurfaceRate
//   movc ...                               metalness is the third channel
//                                          unless the type scatters or uses it
//                                          for a subsurface rate
float metalnessOf(ShaderType t, float channelZ){
    bool scatters = t.furLength > 0.0 || t.backScatterPower > 0.0;
    return (scatters || t.useSubSurfaceRate > 0.0) ? 0.0 : channelZ;
}

float thicknessOf(ShaderType t, float channelZ){
    bool scatters = t.furLength > 0.0 || t.backScatterPower > 0.0;
    return scatters ? channelZ : 1.0;
}

// Whether a type's diffuse light goes through the subsurface blur
// (subsurfaceblur.shpk leaves a pixel alone where the width is not above zero)
bool scattersUnderSurface(ShaderType t){
    return t.subSurfaceWidth > 0.0;
}

// The fast inverse trigonometry the hair model was published with, which the
// game's copy keeps:
//
//   mad r8.w, x, l(-0.156583), l(1.570796) ; sqrt(1 - x) ; ...
float acosFast(float x){
    float a = abs(x);
    float r = (-0.156583 * a + 1.570796) * sqrt(1.0 - a);
    return (x >= 0.0) ? r : PI - r;
}

float asinFast(float x){ return 1.570796 - acosFast(x); }

//   mul x, x ; mul l(-0.5) ; div B^2 ; mul l(1.442695) ; exp ; div (2.506628 B)
float hairLobe(float B, float theta){
    return exp(-0.5 * theta * theta / (B * B)) / (2.506628 * B);
}

//   (1 - x)^5 * 0.953479 + 0.046521        Schlick's Fresnel, for hair's index
float hairFresnel(float cosTheta){
    return pow5(1.0 - cosTheta) * 0.953479 + 0.046521;
}

// The hair lobes. This is the model Unreal published in 2016 (Karis,
// "Physically Based Hair Shading in Unreal"), which the game's light pass
// carries almost untouched -- the same three lobes, the same fitted constants
// (1.19 and 0.36, exp(-3.65 c - 3.98), exp(17 c - 16.78), 0.046521) -- with
// its fixed shifts and widths replaced by the type record's:
//
//   R    the highlight off the strand's surface, at the primary shift
//   TT   light carried through the strand, seen against the light
//   TRT  light that goes in, reflects off the far wall and comes back out,
//        which is where a highlight picks up the hair's own colour
//
// `strand` is the direction the hair runs. `thin` is one less the G-buffer's
// third channel (the mask's blue: how thick the hair is here), and scales what
// comes through from behind.
vec3 hairLobes(ShaderType t, vec3 strand, vec3 V, vec3 L, vec3 albedo, float roughness, float thin){
    float backlit = t.backScatterPower * thin;

    //   dp3_sat r5.x, strand, V ; dp3 r5.z, V, L ; dp3 r7.y, strand, L
    float sinThetaV = clamp(dot(strand, V), 0.0, 1.0);
    float VoL       = dot(V, L);
    float sinThetaL = dot(strand, L);

    float cosThetaD = cos(0.5 * abs(asinFast(sinThetaV) - asinFast(sinThetaL)));

    vec3  Lp = L - sinThetaL * strand;
    vec3  Vp = V - sinThetaV * strand;
    float cosPhi     = dot(Lp, Vp) * inversesqrt(dot(Lp, Lp) * dot(Vp, Vp) + 0.0001);
    float cosHalfPhi = sqrt(clamp(0.5 + 0.5 * cosPhi, 0.0, 1.0));

    float nPrime = 1.19 / cosThetaD + 0.36 * cosThetaD;

    // The three widths. The first is the roughness squared, as published; the
    // other two were that value halved and doubled, and are the roughness
    // carried toward one by the record's two rates instead:
    //
    //   mad r7.zw, HairRoughnessOffsetRate.xy, (1 - roughness), roughness
    //   mul r7.zw, r7.zzzw, r7.zzzw
    float B0 = roughness * roughness;
    vec2  B12 = mix(vec2(roughness), vec2(1.0), t.hairRoughnessOffsetRate);
    B12 *= B12;

    float sum = sinThetaL + sinThetaV;

    // R
    float sa = sin(t.hairSpecularShift.x);
    float ca = cos(t.hairSpecularShift.x);
    float shift = 2.0 * sa * (ca * cosHalfPhi * sqrt(1.0 - sinThetaV * sinThetaV) + sa * sinThetaV);
    float Mp = hairLobe(B0 * 1.414214 * cosHalfPhi, sum - shift);
    float Np = 0.25 * cosHalfPhi;
    float Fp = hairFresnel(sqrt(clamp(0.5 + 0.5 * VoL, 0.0, 1.0)));
    vec3 S = vec3(Mp * Np * Fp * mix(1.0, backlit, clamp(-VoL, 0.0, 1.0)));

    // TT
    {
        float a = 1.0 / nPrime;
        float h = cosHalfPhi * (1.0 + a * (0.6 - 0.8 * cosPhi));
        float f = min(pow5(1.0 - cosThetaD * sqrt(max(1.0 - h * h, 0.0))), 1.0) * 0.953479 + 0.046521;
        float FpTT = (1.0 - f) * (1.0 - f);
        vec3  Tp = min(pow(abs(albedo), vec3(0.5 * sqrt(1.0 - (h * a) * (h * a)) / cosThetaD)), vec3(1.0));
        float NpTT = exp(-3.65 * cosPhi - 3.98);
        S += hairLobe(B12.x, sum - t.hairSpecularShift.y) * NpTT * FpTT * Tp * backlit;
    }

    // TRT
    {
        float f = min(pow5(1.0 - cosThetaD * 0.5), 1.0) * 0.953479 + 0.046521;
        float FpTRT = (1.0 - f) * (1.0 - f) * f;
        vec3  Tp = min(pow(abs(albedo), vec3(0.8 / cosThetaD)), vec3(1.0));
        float NpTRT = exp(17.0 * cosPhi - 16.78);
        S += hairLobe(B12.y, sum - t.hairSpecularShift.z) * NpTRT * FpTRT * Tp;
    }

    //   min r4.yzw, -S, l(0) ; mov r4.yzw, -r4.yyzw
    return max(S, vec3(0.0));
}

// directionallighting.shpk, for one light and one surface.
//
// Left out: shadows, which this renderer has none of; the light's distance
// fade; and wetness, which only moves roughness and which nothing here is.
// The occlusion the game multiplies in is one for every character type:
//
//   ushr r0.y, typeId, l(5) ; ieq r0.y, r0.y, l(1)     ids 32 to 63
//   mad r0.x, r0.y, (1 - occlusion), occlusion
//
// The light's colours are not in here either: what comes back is what the two
// light buffers hold before `mul r0.xyz, r0.yzwy, cb2[2]` and its twin.
LightBuffers directionalLight(ShaderType t, LitSurface s, vec3 lightDir){
    bool hair   = t.lightingType == LIGHTING_HAIR;
    bool legacy = t.lightingType == LIGHTING_LEGACY;
    bool halfLit = t.lightingType == LIGHTING_HALF;

    // The legacy type throws the albedo away and lights a white dielectric of
    // nothing; its own composite does the rest
    //
    //   mov r10.xyz, l(1,1,1,0) ; mov r9.xyz, l(1,1,1,0) ; mov r4.x, l(1.0)
    float thickness = legacy ? 1.0 : thicknessOf(t, s.channelZ);
    float metalness = legacy ? 0.0 : metalnessOf(t, s.channelZ);
    vec3  F0        = legacy ? vec3(1.0) : mix(vec3(0.04), s.albedo, metalness);

    // The half type is how eyes are lit: the highlight is found for a light
    // halfway between the real one and the eye, so there is always a catchlight
    // to see, and the occlusion is never allowed to put it out.
    //
    //   mad r12.xyz, V, 1, -L ; mad r12.xyz, r12, l(0.5), L ; normalize
    //   max r13.x, occlusion, l(0.04)
    //   movc r12.xyz, r8.xxxx, r12.xyzx, L
    vec3  L = halfLit ? normalize(mix(lightDir, s.V, 0.5)) : lightDir;
    float NdotLtrue = clamp(dot(s.N, lightDir), 0.0, 1.0);
    float NdotL     = halfLit ? clamp(dot(s.N, L), 0.0, 1.0) : NdotLtrue;

    LightBuffers light;
    light.specular = vec3(0.0);

    if (s.specular > 0.0 && NdotL > 0.0){
        vec3 term;
        if (legacy){
            // Phong, its exponent the gloss the G-buffer's roughness was made
            // from (roughness = exp2(-gloss / 15)), with a fade at the
            // terminator
            //
            //   max/min l(0.002), l(0.99) ; log ; mul l(-15.0)
            //   dp3_sat R, L ; log/mul/exp
            //   (1 - NdotL)^2 * -3 + 3 ; min l(1.0)
            float power = -15.0 * log2(clamp(s.roughness, 0.002, 0.99));
            vec3  R = reflect(-s.V, s.N);
            float fade = min(3.0 - 3.0 * (1.0 - NdotL) * (1.0 - NdotL), 1.0);
            term = vec3(pow(clamp(dot(R, L), 0.000001, 1.0), power) * fade);
        } else if (hair){
            term = hairLobes(t, normalize(s.strand), s.V, L,
                    s.albedo * t.hairScatterColorShift, s.roughness, 1.0 - thickness);
        } else {
            // GGX over alpha = roughness^2, Smith-Schlick with k = (r + 1)^2 / 8,
            // Schlick's Fresnel on V.H
            //
            //   mul r2.y, r2.w, r2.w ; max l(0.001)
            //   a^2 / (pi * (NdotH^2 (a^2 - 1) + 1)^2)
            //   NdotL / (NdotL (1 - k) + k) * |NdotV| / (|NdotV| (1 - k) + k)
            //   F0 + (1 - F0) * (1 - saturate(V.H))^5
            vec3  H = normalize(s.V + L);
            float NdotH = clamp(dot(s.N, H), 0.0, 1.0);
            float NdotV = abs(dot(s.N, s.V));
            vec3  F = F0 + (vec3(1.0) - F0) * pow5(1.0 - clamp(dot(s.V, H), 0.0, 1.0));

            float a  = max(s.roughness * s.roughness, 0.001);
            float d  = NdotH * NdotH * (a * a - 1.0) + 1.0;
            float D  = a * a / (PI * d * d);
            float k  = (s.roughness + 1.0) * (s.roughness + 1.0) * 0.125;
            float G  = (NdotL / (NdotL * (1.0 - k) + k)) * (NdotV / (NdotV * (1.0 - k) + k));
            float DG = D * G;

            if (scattersUnderSurface(t)){
                // A surface that scatters under itself has a second, tighter
                // lobe under the first: alpha squared again, 15% of the whole.
                // It is the thin wet sheen over skin's broad highlight.
                //
                //   max r6.w, a^2, l(0.001)
                //   add r5.z, a, l(1.0) ; ... * 0.125          k from a, not r
                //   mad r3.w, r3.w, l(-0.15), l(1.0)
                //   mad r3.w, r3.w, (D1 G1 - D2 G2), D2 G2
                float a2 = max(a * a, 0.001);
                float d2 = NdotH * NdotH * (a2 * a2 - 1.0) + 1.0;
                float D2 = a2 * a2 / (PI * d2 * d2);
                float k2 = (a + 1.0) * (a + 1.0) * 0.125;
                float G2 = (NdotL / (NdotL * (1.0 - k2) + k2)) * (NdotV / (NdotV * (1.0 - k2) + k2));
                DG = mix(D2 * G2, DG, 0.85);
            }

            float facing = NdotL * NdotV;
            term = (facing > 0.0) ? F * DG / (4.0 * facing) : vec3(0.0);
        }

        // The pi a light's colour leaves out of its units, and the cosine; the
        // legacy type has both folded into its fade
        //
        //   mul r0.z, NdotL, l(3.141593) ; (1.0 for the legacy type)
        //   min r2.xyz, r2.xyzx, l(100.0)
        light.specular = min(term * (legacy ? 1.0 : NdotL * PI), vec3(100.0));
    }

    // The diffuse buffer is the cosine and nothing else -- no wrap, for skin
    // or for anything. What softens skin comes afterwards (the subsurface
    // blur), and what lights its far side is this: where the type scatters and
    // the surface is thin, light from behind comes through, coloured by the
    // type's subsurface profile.
    //
    //   mul r1.w, thickness, l(4.0) ; mul r1.w, r1.w, -r1.w
    //   three kernel colours * exp(r1.w * (40.07, 10.30, 1.585))
    //   dp3 L, -N ; add_sat l(0.3)
    //   mad r0.yzw, that, BackScatterPower, NdotL
    light.diffuse = vec3(NdotLtrue);
    if (thickness < 1.0){
        float dd = -(4.0 * thickness) * (4.0 * thickness);
        vec3 profile = sssKernel(28, t.profile).rgb * exp2(dd * 40.074863)
        + sssKernel(29, t.profile).rgb * exp2(dd * 10.304965)
        + sssKernel(30, t.profile).rgb * exp2(dd * 1.585379);
        light.diffuse += profile * clamp(dot(L, -s.N) + 0.3, 0.0, 1.0) * t.backScatterPower;
    }

    return light;
}

// ---------------------------------------------------------------------------
// What every composite does with its surroundings
// ---------------------------------------------------------------------------

// The reflection of the surroundings, against a Fresnel that allows for
// roughness -- a rough surface never reaches full reflectance, even edge-on --
// and dimmed where the light does not reach, down to 35%:
//
//   max r9.xyz, F0, (1 - roughness) ; add r9.xyz, -F0, r9.xyzx
//   mad F0, r9.xyzx, (1 - |NdotV|)^5, F0
//   mul <the probe>
//   mul r6.xyz, <diffuse light>, l(0.333333) ; dp3 with l(1,1,1)
//   mul_sat l(3.0) ; mad l(0.65), l(0.35)
// What a reflection sees along a direction: the studio here, a creator
// scene's probe and sky when one is chosen (scenelight.glsl defines it).
vec3 reflectedRadiance(vec3 dirVS, float roughness);

vec3 surroundings(vec3 F0, float roughness, vec3 N, vec3 V, vec3 diffuseLight){
    float edgeOn = pow5(1.0 - min(abs(dot(N, V)), 1.0));
    vec3  reflectance = F0 + (max(vec3(1.0 - roughness), F0) - F0) * edgeOn;
    float reached = 0.35 + 0.65 * clamp(diffuseLight.r + diffuseLight.g + diffuseLight.b, 0.0, 1.0);
    return reflectance * reflectedRadiance(reflect(-V, N), roughness) * reached * REFLECTION_SCALE;
}

// The sheen a composite adds to its albedo: a rim that grows toward a glancing
// view, coloured by the albedo's hue with its brightness divided out.
//
//   div r7.xyz, albedo, lum(albedo) + 0.001
//   mad r7.xyz, tint, r7 - 1, l(1.0)        mix(1, hue, tint)
//   mul r7.xyz, rate, r7.xyzx
//   pow(1 - saturate(NdotV), max(aperture, 0.01))
vec3 sheenOf(vec3 albedo, vec3 rateTintAperture, vec3 N, vec3 V){
    vec3  hue  = albedo / (luminance(albedo) + 0.001);
    vec3  tint = mix(vec3(1.0), hue, rateTintAperture.y);
    float edge = pow(1.0 - clamp(dot(N, V), 0.0, 1.0), max(rateTintAperture.z, 0.01));
    return rateTintAperture.x * tint * edge;
}
