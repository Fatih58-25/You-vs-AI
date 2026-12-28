// Monsters: normal look, but can vanish into thin air (_Dissolve 0 = solid, 1 = gone).
Shader "Characters/Monster Dissolve"
{
    Properties
    {
        _MainTex ("Albedo (A = cutout)", 2D) = "white" {}
        _BumpMap ("Normal", 2D) = "bump" {}
        _SpecGlossMap ("Specular (A = smoothness)", 2D) = "black" {}
        _Smoothness ("Smoothness Scale", Range(0,1)) = 0.65
        _Cutoff ("Cutoff", Range(0,1)) = 0
        _Dissolve ("Dissolve", Range(0,1)) = 0
        [HDR] _EdgeColor ("Edge Colour", Color) = (0.55,0.65,0.75,1)
    }
    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" }
        Cull Off
        CGPROGRAM
        #pragma surface surf StandardSpecular fullforwardshadows addshadow vertex:vert
        #pragma target 3.0
        sampler2D _MainTex, _BumpMap, _SpecGlossMap;
        half _Smoothness, _Cutoff, _Dissolve;
        half4 _EdgeColor;
        struct Input { float2 uv_MainTex; };

        float hash (float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
        float noise (float2 p)
        {
            float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
            return lerp(lerp(hash(i), hash(i + float2(1,0)), f.x), lerp(hash(i + float2(0,1)), hash(i + float2(1,1)), f.x), f.y);
        }

        void vert (inout appdata_full v)
        {
            // The body frays and drifts apart while it vanishes
            float n = noise(v.texcoord.xy * 30 + _Time.y * 2);
            v.vertex.xyz += v.normal * _Dissolve * _Dissolve * n * 0.12;
        }

        void surf (Input i, inout SurfaceOutputStandardSpecular o)
        {
            fixed4 c = tex2D(_MainTex, i.uv_MainTex);
            clip(c.a - _Cutoff);
            float n = noise(i.uv_MainTex * 45) * 0.65 + noise(i.uv_MainTex * 140) * 0.35;
            float left = n * 0.98 + 0.01 - _Dissolve;
            clip(left);
            fixed4 s = tex2D(_SpecGlossMap, i.uv_MainTex);
            o.Albedo = c.rgb;
            o.Specular = max(s.rgb, 0.03);
            o.Smoothness = s.a * _Smoothness;
            o.Normal = UnpackNormal(tex2D(_BumpMap, i.uv_MainTex));
            o.Emission = _EdgeColor.rgb * smoothstep(0.08, 0, left) * step(0.001, _Dissolve);
        }
        ENDCG
    }
    FallBack "Transparent/Cutout/Diffuse"
}
