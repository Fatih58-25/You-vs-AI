// Holograms: the character only as flickering blue light. Lines run through it, slices jump sideways, edges glow.
Shader "Characters/Hologram"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        [HDR] _Color ("Colour", Color) = (0.25,0.65,1.6,1)
        _Strength ("Strength", Range(0,3)) = 1
        _Glitch ("Glitch", Range(0,1)) = 0.5
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" }
        // Only the front, otherwise eyes and teeth shine through the face
        Pass { ZWrite On ColorMask 0 Cull Back
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "HologramGlitch.cginc"
            float4 vert (appdata_base v) : SV_POSITION { return UnityWorldToClipPos(glitch(mul(unity_ObjectToWorld, v.vertex).xyz)); }
            fixed4 frag () : SV_Target { return 0; }
            ENDCG
        }
        Pass
        {
            Blend SrcAlpha One ZWrite Off Cull Back
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "HologramGlitch.cginc"
            sampler2D _MainTex; float4 _MainTex_ST; half4 _Color; half _Strength;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 world : TEXCOORD1; float3 normal : TEXCOORD2; };
            v2f vert (appdata_base v)
            {
                v2f o;
                o.world = glitch(mul(unity_ObjectToWorld, v.vertex).xyz);
                o.pos = UnityWorldToClipPos(o.world);
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                half light = dot(tex2D(_MainTex, i.uv).rgb, half3(0.3, 0.59, 0.11));
                half edge = pow(1 - saturate(dot(normalize(i.normal), normalize(_WorldSpaceCameraPos - i.world))), 2.2);
                half lines_ = 0.62 + 0.38 * sin(i.world.y * 260 - _Time.y * 14);
                half band = smoothstep(0.93, 1, sin(i.world.y * 2.2 - _Time.y * 2.6));
                half flicker = 0.75 + 0.25 * hash1(floor(_Time.y * 17));
                half a = (light * 0.55 + 0.12 + edge * 1.1 + band * 0.6) * lines_ * flicker * _Strength;
                return fixed4(_Color.rgb, saturate(a) * _Color.a);
            }
            ENDCG
        }
    }
}
