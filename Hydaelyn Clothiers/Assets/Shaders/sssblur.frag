#version 450

// subsurfaceblur.shpk: what makes skin soft.
//
// The light pass gives skin the same hard cosine it gives everything else.
// Afterwards the game blurs the DIFFUSE LIGHT buffer -- light only, before any
// albedo -- wherever the surface's shader type has a subsurface width, across
// the surface and in the colours of the type's profile: red travels furthest
// under skin, so the edge of a shadow picks up a warm fringe. The pass runs
// twice, across and then down, and each run is
//
//   centre * kernel[0] + the sum over eight offsets, taken both ways, of
//   kernel[i].rgb * sample(uv -+ kernel[i].a * step)
//
// from a row of g_SamplerSubsurfaceKernel (scene.glsl), which is Jimenez's
// separable subsurface scattering as published. Two guards keep it on the
// surface: a sample from another shader type is not taken, and one at another
// depth is pulled back toward the centre by how far away it is.
//
// Here the buffer being blurred is one the skin and eye shader fills in a pass
// of its own before the scene (character_colored.frag, SSS_LIGHT), and reads
// back from when it draws the surface.

#include "scene.glsl"

// rgb: diffuse light; a: the surface's shader type id plus one, zero where
// nothing that scatters was drawn
layout(set = 1, binding = 0) uniform texture2D tex_Light;
// r: how far from the eye, in metres
layout(set = 1, binding = 1) uniform texture2D tex_Depth;
layout(set = 1, binding = 2) uniform sampler PointSampler;

layout(set = 1, binding = 3) uniform SssBlur {
// x: the projection's vertical scale (m_ProjectionMatrix[1][1])
// zw: which way this pass runs -- (1, 0) across, (0, 1) down
    vec4 u_Blur;
};

layout(location = 0) out vec4 fsout_Light;

// The game scales its step by the projection's HORIZONTAL term, which is the
// vertical one over the aspect ratio -- so the blur it draws is narrower on a
// wider screen. This pane can be any shape, so the step is taken at the shape
// the game is played at, sixteen by nine, and the scattering is the width on
// the skin that it is there.
const float GAME_ASPECT = 16.0 / 9.0;

vec4 lightAt(vec2 uv){
    return textureLod(sampler2D(tex_Light, PointSampler), uv, 0.0);
}

void main(){
    ivec2 at = ivec2(gl_FragCoord.xy);
    vec4 centre = texelFetch(sampler2D(tex_Light, PointSampler), at, 0);
    fsout_Light = centre;

    int id = int(centre.a + 0.5) - 1;
    if (id < 0) return;

    //   ld_structured r1.xy, <type>, l(4)       profile, SubSurfaceWidth
    //   ge r0.w, l(0.0), r1.y ; if_nz: the light as it stands
    ShaderType type = shaderType(id);
    if (type.subSurfaceWidth <= 0.0) return;

    vec2  size  = vec2(textureSize(sampler2D(tex_Light, PointSampler), 0));
    vec2  uv    = gl_FragCoord.xy / size;
    float depth = texelFetch(sampler2D(tex_Depth, PointSampler), at, 0).r;

    //   mul r1.y, SubSurfaceWidth, cb1[22].x        * the projection scale
    //   mul r1.w, r1.y, l(0.01) ; div r1.w, r1.w, -<view z>
    //   min r1.w, r1.w, l(0.027778)
    //   div r3.x, cb1[22].x, cb1[23].y              across: * P00 / P11
    float scale = type.subSurfaceWidth * u_Blur.x / GAME_ASPECT;
    float reach = min(scale * 0.01 / max(depth, 0.01), 0.027778);
    vec2  aspect = vec2(size.y / size.x, 1.0);
    vec2  along = u_Blur.zw * aspect * reach;

    //   sample kernel at column 13: the centre's weight
    vec3 sum = centre.rgb * sssKernel(13, type.profile).rgb;

    for (int i = 14; i <= 21; ++i){
        // rgb: this offset's weight in each colour; a: how far out it is
        vec4 kernel = sssKernel(i, type.profile);
        vec3 pair = vec3(0.0);

        for (int side = -1; side <= 1; side += 2){
            vec2 sampleUV = uv + float(side) * kernel.a * along;
            vec4 there = lightAt(sampleUV);
            vec3 taken = centre.rgb;

            //   ieq r3.z, <the sample's type>, <this type>
            if (int(there.a + 0.5) - 1 == id){
                //   mul r1.w, r1.y, l(30.0)
                //   add r1.x, <sample depth>, -<depth> ; mul_sat r1.x, |r1.x|, r1.w
                //   mad r7.xyz, r1.xxxx, (centre - sample), sample
                float thereDepth = textureLod(sampler2D(tex_Depth, PointSampler), sampleUV, 0.0).r;
                float away = clamp(abs(thereDepth - depth) * 30.0 * scale, 0.0, 1.0);
                taken = mix(there.rgb, centre.rgb, away);
            }
            pair += taken;
        }
        sum += kernel.rgb * pair;
    }

    // How much of the blur is kept is the type's SubSurfacePower. (A type with
    // a UseSubSurfaceRate scales it by the G-buffer's third channel as well;
    // none of the types drawn into this buffer has one.)
    //
    //   mad o0.xyzw, <power>, (blurred - centre), centre
    fsout_Light = vec4(mix(centre.rgb, sum, type.subSurfacePower), centre.a);
}
