// Twigs, needles, fern and grass: cut out, visible from both sides, moves a little in the wind.
Shader "Forest/Foliage"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Colour", Color) = (1,1,1,1)
        _Cutoff ("Cutoff", Range(0,1)) = 0.35
        _Wind ("Wind", Range(0,0.2)) = 0.04
    }
    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" }
        Cull Off
        CGPROGRAM
        #pragma surface surf Lambert alphatest:_Cutoff vertex:vert addshadow fullforwardshadows
        #pragma multi_compile_instancing
        #pragma target 3.0
        sampler2D _MainTex; fixed4 _Color; half _Wind;
        struct Input { float2 uv_MainTex; fixed face : VFACE; };
        void vert (inout appdata_full v)
        {
            float3 w = mul(unity_ObjectToWorld, v.vertex).xyz;
            float t = _Time.y * 1.1 + w.x * 0.35 + w.z * 0.27;
            float3 way = float3(sin(t) + 0.4 * sin(t * 2.7), 0.25 * sin(t * 1.9), cos(t * 0.8)) * _Wind * v.texcoord.y;
            v.vertex.xyz += mul((float3x3)unity_WorldToObject, way);
        }
        void surf (Input i, inout SurfaceOutput o)
        {
            fixed4 c = tex2D(_MainTex, i.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            o.Normal = fixed3(0, 0, i.face > 0 ? 1 : -1);
        }
        ENDCG
    }
}
