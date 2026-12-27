// Main menu background: shifted slices, split colours, red streaks on the left and blue ones on the right.
Shader "UI/MenuGlitch"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Amount ("Amount", Range(0,1)) = 0.12
        _Seed ("Seed", Float) = 0
        _Red ("Left Colour", Color) = (0.85,0.10,0.10,1)
        _Blue ("Right Colour", Color) = (0.15,0.65,0.85,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" "CanUseSpriteAtlas"="False" }
        Cull Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            fixed4 _Color, _Red, _Blue;
            float _Amount, _Seed;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }

            float hash (float2 p)
            {
                p = frac(p * float2(123.34, 456.21) + _Seed * 0.137);
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float side = smoothstep(0.08, 0.45, abs(uv.x - 0.5)); // the middle with the menu stays calm

                // Slices of different height jump sideways
                float slice = floor(uv.y * 26.0 + hash(float2(floor(uv.y * 7.0), 3.0)) * 4.0);
                float jump = hash(float2(slice, 1.0));
                float moved = step(1.0 - _Amount * 0.45, jump);
                float shift = (hash(float2(slice, 2.0)) - 0.5) * 0.14 * moved * _Amount;
                uv.x += shift;

                // Colours drift apart
                float split = (0.0008 + 0.010 * _Amount * _Amount) * (0.4 + moved);
                fixed3 col;
                col.r = tex2D(_MainTex, uv + float2(split, 0)).r;
                col.g = tex2D(_MainTex, uv).g;
                col.b = tex2D(_MainTex, uv - float2(split, 0)).b;

                // Thin streaks like in the picture
                float row = floor(uv.y * 260.0);
                float on = step(1.0 - (0.012 + 0.07 * _Amount), hash(float2(row, 5.0)));
                float start = hash(float2(row, 6.0));
                float size = 0.05 + 0.25 * hash(float2(row, 7.0));
                float x = uv.x < 0.5 ? uv.x * 2.0 : (1.0 - uv.x) * 2.0; // 0 = outer edge
                float inside = smoothstep(0.0, 0.02, x - start * 0.5) * smoothstep(0.0, 0.10, start * 0.5 + size - x);
                float grain = 0.45 + 0.55 * hash(float2(row, floor(uv.x * 420.0)));
                col += (uv.x < 0.5 ? _Red.rgb : _Blue.rgb) * on * inside * grain * side * (0.35 + 0.5 * _Amount);

                // Fine scan lines
                col *= 1.0 - 0.07 * side * step(0.5, frac(i.uv.y * 270.0));

                return fixed4(col, 1.0) * i.color;
            }
            ENDCG
        }
    }
}
