Shader "Hidden/IsoWhitebox/CapitalEntranceOverlay"
{
    Properties
    {
        _MainTex ("Mask", 2D) = "white" {}
        _IconAnimation ("Icon animation", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Overlay" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _IconAnimation;
            struct Vertex
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };
            struct Fragment
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            Fragment vert(Vertex v)
            {
                Fragment o;
                float t = _Time.y;
                float pulse = .83 + .14 * sin(t * 1.2) + .03 * sin(t * 6.1);
                v.position.z -= _IconAnimation * .28 * sin(t * 1.55);
                o.position = UnityObjectToClipPos(v.position);
                o.uv = v.uv;
                o.color = v.color;
                o.color.a *= lerp(1.0, pulse, _IconAnimation);
                o.color.rgb = lerp(o.color.rgb, saturate(o.color.rgb * (0.9 + .22 * pulse)), _IconAnimation);
                return o;
            }

            fixed4 frag(Fragment i) : SV_Target
            {
                return fixed4(i.color.rgb, i.color.a * tex2D(_MainTex, i.uv).a);
            }
            ENDCG
        }
    }
}
