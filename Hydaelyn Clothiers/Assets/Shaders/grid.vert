#version 450

// Ground plane grid: two triangles lying on y = 0, sized to run past the far
// plane so the grid appears to continue to the horizon. No vertex buffer --
// the quad comes from the vertex index alone.

layout(set = 0, binding = 0) uniform GridBuffer {
    mat4 u_ViewProjection;
    vec4 u_LineColor;
// x = spacing between lines, y = distance the fade starts,
// z = distance the grid is gone by, w = half-extent of the plane
    vec4 u_Params;
};

layout(location = 0) out vec3 fs_WorldPos;

const vec2 QUAD[6] = vec2[6](
        vec2(-1.0, -1.0), vec2( 1.0, -1.0), vec2( 1.0,  1.0),
        vec2(-1.0, -1.0), vec2( 1.0,  1.0), vec2(-1.0,  1.0)
);

void main(){
    vec2 p = QUAD[gl_VertexIndex] * u_Params.w;
    vec3 world = vec3(p.x, 0.0, p.y);
    fs_WorldPos = world;
    gl_Position = u_ViewProjection * vec4(world, 1.0);
}
