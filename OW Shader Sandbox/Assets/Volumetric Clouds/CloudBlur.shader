
Shader "Hidden/CloudBlur"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BlurRadius ("Blur Radius", Float) = 1.0
    }

    SubShader
    {
        Pass
        {
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            CGPROGRAM

            #pragma vertex vert_img
            #pragma fragment frag

            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            float _BlurRadius;

            float4 frag(v2f_img i) : SV_Target
            {
                float2 offset = _MainTex_TexelSize.xy * _BlurRadius;

                // Apply a Gaussian blur to help remove the grain from the low resolution clouds
                float4 blurredCol = 0;

                blurredCol += tex2D(_MainTex, i.uv + offset * float2(-1.0, -1.0)) * 1.0;
                blurredCol += tex2D(_MainTex, i.uv + offset * float2( 0.0, -1.0)) * 2.0;
                blurredCol += tex2D(_MainTex, i.uv + offset * float2( 1.0, -1.0)) * 1.0;

                blurredCol += tex2D(_MainTex, i.uv + offset * float2(-1.0,  0.0)) * 2.0;
                blurredCol += tex2D(_MainTex, i.uv) * 4.0;
                blurredCol += tex2D(_MainTex, i.uv + offset * float2( 1.0,  0.0)) * 2.0;

                blurredCol += tex2D(_MainTex, i.uv + offset * float2(-1.0,  1.0)) * 1.0;
                blurredCol += tex2D(_MainTex, i.uv + offset * float2( 0.0,  1.0)) * 2.0;
                blurredCol += tex2D(_MainTex, i.uv + offset * float2( 1.0,  1.0)) * 1.0;

                return blurredCol / 16.0;
            }

            ENDCG
        }
    }
}
