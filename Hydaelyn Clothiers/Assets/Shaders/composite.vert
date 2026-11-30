#version 450

// Fullscreen triangle generated from the vertex index alone — no buffers.
// Indices 0/1/2 produce clip-space positions covering the whole target.
void main(){
    vec2 pos = vec2(float((gl_VertexIndex << 1) & 2), float(gl_VertexIndex & 2));
    gl_Position = vec4(pos * 2.0 - 1.0, 0.0, 1.0);
}
