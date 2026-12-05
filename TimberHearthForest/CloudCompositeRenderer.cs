using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace TimberHearthForest
{
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class CloudCompositeRenderer : MonoBehaviour
    {
        public Material blurMaterial;
        public Material compositeMaterial;

        [Range(0.25f, 1f)]
        public float resolutionScale = 0.5f;

        private Material cloudMaterial;

        private MeshRenderer meshRenderer;
        private MeshFilter meshFilter;

        private class CameraData
        {
            public CommandBuffer cmd;

            public RenderTexture cloudRenderTexture;
            public int cloudTextureWidth;
            public int cloudTextureHeight;

            public RenderTexture blurRenderTexture;
            public int blurTextureWidth;
            public int blurTextureHeight;

            public DepthTextureMode originalDepthTextureMode;
        }

        private readonly Dictionary<Camera, CameraData> cameraData = new Dictionary<Camera, CameraData>();

        private void OnEnable()
        {
            meshRenderer = GetComponent<MeshRenderer>();
            meshRenderer.enabled = false;

            cloudMaterial = meshRenderer.sharedMaterial;

            meshFilter = GetComponent<MeshFilter>();

            Camera.onPreRender += RenderClouds;
        }

        private void RenderClouds(Camera camera)
        {
            cloudMaterial = meshRenderer.sharedMaterial;
            if (cloudMaterial == null || blurMaterial == null || compositeMaterial == null) return;

            // Check for an existing CameraData for this camera
            if (!cameraData.TryGetValue(camera, out CameraData camData))
            {
                // Create a new CameraData for this camera
                camData = new CameraData();

                camData.cmd = new CommandBuffer();
                camData.cmd.name = "Volumetric Clouds";

                camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, camData.cmd);

                camData.originalDepthTextureMode = camera.depthTextureMode;
                camera.depthTextureMode |= DepthTextureMode.Depth;

                // Add the new CameraData to cameraData
                cameraData.Add(camera, camData);
            }

            EnsureRenderTexture(camera, camData);
            EnsureBlurRenderTexture(camera, camData);

            camData.cmd.Clear();

            camData.cmd.SetRenderTarget(camData.cloudRenderTexture);
            camData.cmd.ClearRenderTarget(false, true, Color.clear);

            /*camData.cmd.SetViewProjectionMatrices(
                camera.worldToCameraMatrix,
                camera.projectionMatrix
            );*/

            camData.cmd.DrawMesh(
                meshFilter.sharedMesh,
                transform.localToWorldMatrix,
                cloudMaterial
            );

            camData.cmd.Blit(
                camData.cloudRenderTexture,
                camData.blurRenderTexture,
                blurMaterial
            );

            compositeMaterial.SetTexture("_MainTex", camData.blurRenderTexture);

            camData.cmd.Blit(
                camData.blurRenderTexture,
                BuiltinRenderTextureType.CameraTarget,
                compositeMaterial
            );
        }

        private void EnsureRenderTexture(Camera camera, CameraData camData)
        {
            int width = Mathf.Max(1, Mathf.RoundToInt(camera.pixelWidth * resolutionScale));
            int height = Mathf.Max(1, Mathf.RoundToInt(camera.pixelHeight * resolutionScale));

            if (camData.cloudRenderTexture != null && camData.cloudTextureWidth == width && camData.cloudTextureHeight == height) return;

            ReleaseRenderTexture(camData);

            camData.cloudTextureWidth = width;
            camData.cloudTextureHeight = height;

            camData.cloudRenderTexture = new RenderTexture(
                width,
                height,
                0,
                RenderTextureFormat.ARGBHalf,
                RenderTextureReadWrite.Linear
            );

            camData.cloudRenderTexture.filterMode = FilterMode.Bilinear;
            camData.cloudRenderTexture.wrapMode = TextureWrapMode.Clamp;

            camData.cloudRenderTexture.Create();
        }

        private void EnsureBlurRenderTexture(Camera camera, CameraData camData)
        {
            int width = Mathf.Max(1, Mathf.RoundToInt(camera.pixelWidth));
            int height = Mathf.Max(1, Mathf.RoundToInt(camera.pixelHeight));

            if (camData.blurRenderTexture != null && camData.blurTextureWidth == width && camData.blurTextureHeight == height) return;

            ReleaseBlurRenderTexture(camData);

            camData.blurTextureWidth = width;
            camData.blurTextureHeight = height;

            camData.blurRenderTexture = new RenderTexture(
                width,
                height,
                0,
                RenderTextureFormat.ARGBHalf,
                RenderTextureReadWrite.Linear
            );

            camData.blurRenderTexture.filterMode = FilterMode.Bilinear;
            camData.blurRenderTexture.wrapMode = TextureWrapMode.Clamp;

            camData.blurRenderTexture.Create();
        }

        private void ReleaseRenderTexture(CameraData camData)
        {
            if (camData.cloudRenderTexture == null) return;

            camData.cloudRenderTexture.Release();

            if (Application.isPlaying) Destroy(camData.cloudRenderTexture);
            else DestroyImmediate(camData.cloudRenderTexture);

            camData.cloudRenderTexture = null;
        }

        private void ReleaseBlurRenderTexture(CameraData camData)
        {
            if (camData.blurRenderTexture == null) return;

            camData.blurRenderTexture.Release();

            if (Application.isPlaying) Destroy(camData.blurRenderTexture);
            else DestroyImmediate(camData.blurRenderTexture);

            camData.blurRenderTexture = null;
        }

        private void OnDisable()
        {
            Camera.onPreRender -= RenderClouds;

            foreach (var kvp in cameraData)
            {
                Camera cam = kvp.Key;
                CameraData camData = kvp.Value;

                if (cam != null && camData.cmd != null)
                {
                    cam.RemoveCommandBuffer(
                        CameraEvent.AfterForwardAlpha,
                        camData.cmd
                    );

                    if ((camData.originalDepthTextureMode & DepthTextureMode.Depth) == 0)
                    {
                        cam.depthTextureMode &= ~DepthTextureMode.Depth;
                    }

                    camData.cmd.Release();
                    camData.cmd = null;
                }

                ReleaseRenderTexture(camData);
                ReleaseBlurRenderTexture(camData);
            }

            cameraData.Clear();
        }
    }
}
