// The lighting of a character-creator scene, when one is chosen.
//
// The neutral modes keep the app's own single light, studio and ambient
// (lighting.glsl). A creator scene replaces each of those with what the game
// lights a character with there: the sun or moon, the scene's local lights,
// three highlight-only "fake" lights, the camera light the composites add,
// the location's spherical-harmonic ambient, and reflections from its probe
// and the sky. Every value comes from the scene's files as the client reads
// them (CreatorScenes.fs); the formulas are the light passes' and composites'
// (spotlighting, pointlighting, planelighting, directionallighting and the
// character composites), quoted where they are used.
//
// Needs scene.glsl and lighting.glsl first.

const int SCENE_LIGHTS = 16;

const int SHAPE_POINT = 1;
const int SHAPE_SPOT  = 2;
const int SHAPE_PLANE = 3;

layout(set = 0, binding = 6) uniform SceneLightBuffer {
// x: 1 when a scene lights the character; y: local lights in use;
// z: fake lights in use; w: metres per view-space unit
    vec4 u_SceneMode;
// the sun or moon: surface-to-light direction (view space), w = on
    vec4 u_SunDir;
    vec4 u_SunDiffuse;
    vec4 u_SunSpecular;
// per local light: position (view), w = shape
    vec4 u_LightPos[SCENE_LIGHTS];
// the way it shines (view), w = falloff exponent (1, 2 or 3)
    vec4 u_LightDir[SCENE_LIGHTS];
// diffuse colour, w = how much of it reaches highlights
    vec4 u_LightColor[SCENE_LIGHTS];
// cos inner, cos outer (or plane edge scale), 1/range^2 (metres), 1/falloff factor
    vec4 u_LightAtten[SCENE_LIGHTS];
// plane lights: local x axis (view), w = 1 when the cone edge is soft
    vec4 u_LightAxisX[SCENE_LIGHTS];
// plane lights: local y axis (view), w = unused
    vec4 u_LightAxisY[SCENE_LIGHTS];
// plane lights: 1/(width + 2f), 1/(height + 2f), edge sharpness
    vec4 u_LightPlane[SCENE_LIGHTS];
// the fake highlights: surface-to-light (view) and colour
    vec4 u_FakeDir[3];
    vec4 u_FakeColor[3];
// m_CameraLight.m_DiffuseSpecular: gear diffuse, gear specular, skin
// diffuse, skin specular
    vec4 u_CameraLight;
// where the camera light is (view space)
    vec4 u_CameraLightPos;
// the location's light and the sky's, per channel as (x, y, z, constant)
// irradiance coefficients in WORLD space (the shaders evaluate L1)
    vec4 u_Sh[3];
    vec4 u_SkySh[3];
// x: reflection scale, y: reflection offset, z: baked-light rate,
// w: the composites' ambient factor (0.65 + 0.35 invAmbientScale)
    vec4 u_Reflection;
    mat4 u_ViewToWorld;
};

// g_SamplerAttenuation, common/graphics/texture/-attenuation.tex
layout(set = 0, binding = 7) uniform texture2D tex_Attenuation;
// the location's reflection probe (g_SamplerReflectionArray's one layer)
layout(set = 0, binding = 8) uniform textureCube tex_Probe;
layout(set = 0, binding = 9) uniform sampler SceneLinearSampler;

bool sceneLit(){ return u_SceneMode.x > 0.5; }

vec3 toWorld(vec3 dirVS){ return normalize(mat3(u_ViewToWorld) * dirVS); }

// Light colour times what a light pass makes of one direction.
void addLight(inout LightBuffers sum, LightBuffers one, vec3 diffuse, vec3 specular){
    sum.diffuse  += one.diffuse * diffuse;
    sum.specular += one.specular * specular;
}

// The falloff every local light shares:
//
//   mul r3.x, d2, cb2[4].z ; mad r0.z, -d2, cb2[4].z, l(1) ; discard <0
//   sample r0.w, (u, 0), g_SamplerAttenuation
//   mul_sat r0.z, T(u), cb2[4].w / d^n        n by ApplyAttenuation_*
float localFalloff(float metres, vec4 atten, float exponent){
    float d2 = metres * metres;
    float u  = d2 * atten.z;
    if (u >= 1.0) return 0.0;
    float t = texture(sampler2D(tex_Attenuation, SceneLinearSampler), vec2(u, 0.5)).r;
    return clamp(t * atten.w / pow(max(metres, 1e-4), exponent), 0.0, 1.0);
}

// The scene's direct light on a surface: the sun or moon, every local light
// that reaches it, and the fake highlights. In a neutral mode, the app's own
// light.
LightBuffers sceneDirect(ShaderType t, LitSurface s, vec3 P, vec3 neutralL){
    LightBuffers sum;
    if (!sceneLit()){
        LightBuffers one = directionalLight(t, s, neutralL);
        sum.diffuse  = one.diffuse * LIGHT_COLOR;
        sum.specular = one.specular * LIGHT_SPECULAR;
        return sum;
    }
    sum.diffuse  = vec3(0.0);
    sum.specular = vec3(0.0);
    float metresPerUnit = u_SceneMode.w;

    if (u_SunDir.w > 0.5)
    addLight(sum, directionalLight(t, s, u_SunDir.xyz), u_SunDiffuse.rgb, u_SunSpecular.rgb);

    int count = int(u_SceneMode.y + 0.5);
    for (int i = 0; i < SCENE_LIGHTS; i++){
        if (i >= count) break;
        int   shape = int(u_LightPos[i].w + 0.5);
        vec4  atten = u_LightAtten[i];
        vec3  L;
        float amount;
        if (shape == SHAPE_PLANE){
            // planelighting.shpk: the point in the light's own frame, the
            // light only on its +z side, travelling along z; the distance is
            // how far along it from the plane, and the rectangle's edges fade
            //
            //   discard local.z < 0 ; t = -z / ray.z ; dist = |ray t|
            //   min(0.5 + hit k, 0.5 - hit k) * s, saturated, min, squared
            vec3 rel = (P - u_LightPos[i].xyz) * metresPerUnit;
            vec3 local = vec3(dot(rel, u_LightAxisX[i].xyz), dot(rel, u_LightAxisY[i].xyz), dot(rel, u_LightDir[i].xyz));
            if (local.z <= 0.0) continue;
            vec2 k = u_LightPlane[i].xy;
            vec2 edge = clamp(min(0.5 + local.xy * k, 0.5 - local.xy * k) * u_LightPlane[i].z, 0.0, 1.0);
            float e = min(edge.x, edge.y);
            amount = e * e * localFalloff(local.z, atten, u_LightDir[i].w);
            L = -u_LightDir[i].xyz;
        } else {
            vec3 toLight = u_LightPos[i].xyz - P;
            float dist = length(toLight);
            L = toLight / max(dist, 1e-6);
            amount = localFalloff(dist * metresPerUnit, atten, u_LightDir[i].w);
            if (shape == SHAPE_SPOT){
                // dp3 r, -L, m_Direction ; discard < m_Attenuation.y, and the
                // soft variant (ApplyConeAttenuation_Enable) ramps to .x
                float c = dot(-L, u_LightDir[i].xyz);
                if (c < atten.y) continue;
                if (u_LightAxisX[i].w > 0.5)
                amount *= clamp((c - atten.y) / max(atten.x - atten.y, 1e-5), 0.0, 1.0);
            }
        }
        if (amount <= 0.0) continue;
        vec3 colour = u_LightColor[i].rgb * amount;
        addLight(sum, directionalLight(t, s, L), colour, colour * u_LightColor[i].w);
    }

    // g_FakeSpecularParam: highlight only, through the same specular the
    // surface takes from the sun, added after the sun's colour
    //
    //   mad r1.xyz, sunSpec, cb2[3], fakeSpec * cb4[1]
    if (t.lightingType != LIGHTING_HAIR){
        int fakes = int(u_SceneMode.z + 0.5);
        for (int i = 0; i < 3; i++){
            if (i >= fakes) break;
            sum.specular += directionalLight(t, s, u_FakeDir[i].xyz).specular * u_FakeColor[i].rgb;
        }
    }
    return sum;
}

// The camera light the composites add over the light buffers: a light just
// above the eye, white, at m_CameraLight's strength -- .x / .y for gear,
// hair and eyes, .z / .w for skin, whose diffuse is softened:
//
//   mad_sat r0.z, NdotL, l(0.5), l(0.3) ; mad r0.z, r0.z, r0.z, l(0.36)
//   mul r1.yz, <occlusion>, cb4[2].zzwz
LightBuffers cameraLight(ShaderType t, LitSurface s, vec3 P, bool skin){
    LightBuffers light;
    light.diffuse  = vec3(0.0);
    light.specular = vec3(0.0);
    if (!sceneLit()) return light;
    vec3 L = normalize(u_CameraLightPos.xyz - P);
    LightBuffers one = directionalLight(t, s, L);
    float NdotL = clamp(dot(s.N, L), 0.0, 1.0);
    if (skin){
        float soft = clamp(0.5 * NdotL + 0.3, 0.0, 1.0);
        light.diffuse  = vec3(soft * soft + 0.36) * u_CameraLight.z;
        light.specular = one.specular * u_CameraLight.w;
    } else {
        light.diffuse  = vec3(NdotL) * u_CameraLight.x;
        light.specular = one.specular * u_CameraLight.y;
    }
    return light;
}

// The location's spherical-harmonic light along a direction, as the
// composites evaluate g_AmbientParam: L1, saturated per channel
//
//   dp4_sat r5.x, (N, 1), cb5[0] ... mul r5.xyz, r5.xyzx, cb5[3].wwww
vec3 shIrradiance(vec4 sh[3], vec3 nWorld){
    vec4 n = vec4(nWorld, 1.0);
    return max(vec3(dot(n, sh[0]), dot(n, sh[1]), dot(n, sh[2])), vec3(0.0));
}

// What the composites take as ambient: the scene's light along the normal,
// or the app's constant.
vec3 sceneAmbient(vec3 normalVS){
    if (!sceneLit()) return AMBIENT_LIGHT;
    return shIrradiance(u_Sh, toWorld(normalVS)) * u_Reflection.w;
}

// The radiance a reflection sees, the composites' way: the location's light
// along the reflected ray, blended toward the sky's where the location sees
// little, then through the probe -- as a ratio unless the location's light
// is baked into it:
//
//   r10 = mix(sky(R), loc(R), min(lum(sky)/(lum(loc)+0.001), 0.7))
//   probe = rgb^2 / (a + 0.0001) ; ratio = probe * scale + offset
//   r8 = mix(r10, loc(R) * ratio, a) ; r7 = mix(r10, ratio, a)
//   mix(2.356194 * r8, r7, bakeLightRate)
vec3 sceneRadiance(vec3 dirVS, float roughness){
    if (!sceneLit()) return studioRadiance(dirVS, roughness);
    vec3 R = toWorld(dirVS);
    vec3 loc = shIrradiance(u_Sh, R);
    vec3 sky = shIrradiance(u_SkySh, R);
    float w = min(luminance(sky) / (luminance(loc) + 0.001), 0.7);
    vec3 r10 = mix(sky, loc, w);
    float smooth_ = 1.0 - roughness;
    float lod = 6.0 * (1.0 - smooth_ * smooth_);
    vec4 probe = textureLod(samplerCube(tex_Probe, SceneLinearSampler), R, lod);
    vec3 ratio = probe.rgb * probe.rgb / (probe.a + 0.0001) * u_Reflection.x + u_Reflection.y;
    vec3 r8 = mix(r10, loc * ratio, probe.a);
    vec3 r7 = mix(r10, ratio, probe.a);
    return mix(2.356194 * r8, r7, u_Reflection.z);
}

vec3 reflectedRadiance(vec3 dirVS, float roughness){ return sceneRadiance(dirVS, roughness); }
