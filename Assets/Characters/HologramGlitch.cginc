half _Glitch;
float hash1 (float n) { return frac(sin(n * 91.17) * 4375.85); }
// Now and then a few slices of the body jump sideways
float3 glitch (float3 p)
{
    float beat = floor(_Time.y * 11);
    float on = step(0.72, hash1(beat)) * _Glitch;
    float slice = floor(p.y * 9 + beat);
    p.x += (hash1(slice + beat) - 0.5) * 0.35 * on * step(0.6, hash1(slice * 3.1 + beat));
    p.z += (hash1(slice * 1.7 + beat) - 0.5) * 0.2 * on * step(0.6, hash1(slice * 3.1 + beat));
    return p;
}
